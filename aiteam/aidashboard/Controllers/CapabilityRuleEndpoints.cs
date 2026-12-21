using System.Text.RegularExpressions;
using AiDashboard.Rules;
using AiTeam.Rules;
using DFCommonLib.Logger;

namespace AiDashboard.Tasks;

public sealed record CapabilityRuleRequest(string? RuleKey, int? SortOrder, string? RuleText, bool? Enabled);

public sealed record CapabilityRulesetRequest(bool? Enabled);

public sealed record CapabilityRuleOrderRequest(List<long>? RuleIds);

/// <summary>
/// Edits the aiAgent prompt rules (<c>capability_rules</c>) per ruleset. Listing is public (non-secret, like the
/// projects); writes require a session. Rulesets are fixed by aiagent and can only be enabled or disabled. The
/// security guardrails are not stored here: they stay in aiagent's code and cannot be edited.
/// </summary>
public static partial class CapabilityRuleEndpoints
{
    public const int MaxRuleTextLength = 4000;
    public const int MaxSortOrder = 100_000;
    public const int MaxRulesPerReorder = 500;

    [GeneratedRegex("^[a-z0-9][a-z0-9-]{0,63}$")]
    private static partial Regex KeyPattern();

    [GeneratedRegex(@"^[A-Za-z]+\.[A-Za-z]+$")]
    private static partial Regex RulesetPattern();

    public static void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/settings/rules", List);
        app.MapGet("/api/settings/rules/built-in", BuiltIn);
        app.MapPut("/api/settings/rulesets/{name}", SetRulesetEnabled).RequireAuthorization();
        app.MapPost("/api/settings/rulesets/{name}/rules", Create).RequireAuthorization();
        app.MapPut("/api/settings/rulesets/{name}/order", Reorder).RequireAuthorization();
        app.MapPut("/api/settings/rules/{id:long}", Update).RequireAuthorization();
        app.MapPut("/api/settings/rules/{id:long}/enabled", SetRuleEnabled).RequireAuthorization();
        app.MapDelete("/api/settings/rules/{id:long}", Delete).RequireAuthorization();
    }

    /// <summary>
    /// The rules that stay in aiagent's code (guardrails, fixed prompt format, per-task text and checks enforced in code),
    /// grouped like the editable rulesets. Read-only and public; it comes from the same shared file aiagent builds its
    /// prompts from, so it needs no database.
    /// </summary>
    public static IResult BuiltIn() => Results.Ok(CapabilityBuiltInRules.All.Select(set => new
    {
        set.Name,
        set.Capability,
        set.Description,
        Rules = set.Rules.Select(rule => new { rule.Key, Kind = rule.Kind.ToString(), rule.Text, rule.Explanation })
    }));

    public static IResult List(ICapabilityRuleRepository repository) =>
        Run("Loading rules", () => Results.Ok(repository.List()));

    public static IResult SetRulesetEnabled(ICapabilityRuleRepository repository, string name, CapabilityRulesetRequest? request)
    {
        if (!RulesetPattern().IsMatch(name))
        {
            return RulesetNotFound();
        }

        if (request?.Enabled is not { } enabled)
        {
            return Results.BadRequest(new { error = "enabled is required." });
        }

        return Run("Updating ruleset", () => repository.SetRulesetEnabled(name, enabled)
            ? Results.Ok(new { name, enabled })
            : RulesetNotFound());
    }

    public static IResult Create(ICapabilityRuleRepository repository, string name, CapabilityRuleRequest? request)
    {
        if (!RulesetPattern().IsMatch(name))
        {
            return RulesetNotFound();
        }

        return Validate(request, out var rule) ??
            Run("Creating rule", () => ToResult(repository.Create(name, rule), created: true));
    }

    /// <summary>
    /// Saves a drag-and-drop order: the rules get sort orders 10, 20, 30, ... in the order given. The list must name
    /// every rule of the ruleset once; 409 when it does not (another user added or deleted a rule), so the page reloads.
    /// </summary>
    public static IResult Reorder(ICapabilityRuleRepository repository, string name, CapabilityRuleOrderRequest? request)
    {
        if (!RulesetPattern().IsMatch(name))
        {
            return RulesetNotFound();
        }

        var ids = request?.RuleIds;
        if (ids is null || ids.Count == 0 || ids.Count > MaxRulesPerReorder || ids.Distinct().Count() != ids.Count)
        {
            return Results.BadRequest(new
            {
                error = $"ruleIds must list each rule of the ruleset once (1-{MaxRulesPerReorder} rules)."
            });
        }

        return Run("Reordering rules", () =>
        {
            var result = repository.Reorder(name, ids);
            return result.Status switch
            {
                RuleWriteStatus.NotFound => RulesetNotFound(),
                RuleWriteStatus.Mismatch => Results.Conflict(new
                {
                    error = "The rules changed since the page was loaded; reload and try again."
                }),
                _ => Results.Ok(result.Rules)
            };
        });
    }

    public static IResult Update(ICapabilityRuleRepository repository, long id, CapabilityRuleRequest? request) =>
        Validate(request, out var rule) ??
        Run("Updating rule", () => ToResult(repository.Update(id, rule)));

    /// <summary>One-click on/off for a rule; changes only <c>enabled</c>, so it cannot overwrite a concurrent text edit.</summary>
    public static IResult SetRuleEnabled(ICapabilityRuleRepository repository, long id, CapabilityRulesetRequest? request)
    {
        if (request?.Enabled is not { } enabled)
        {
            return Results.BadRequest(new { error = "enabled is required." });
        }

        return Run("Updating rule", () => repository.SetRuleEnabled(id, enabled)
            ? Results.Ok(new { id, enabled })
            : Results.NotFound(new { error = "Rule not found." }));
    }

    public static IResult Delete(ICapabilityRuleRepository repository, long id) =>
        Run("Deleting rule", () => repository.Delete(id)
            ? Results.NoContent()
            : Results.NotFound(new { error = "Rule not found." }));

    /// <summary>Trims the text, normalises line endings and rejects control characters other than newline and tab.</summary>
    internal static IResult? Validate(CapabilityRuleRequest? request, out CapabilityRuleInput rule)
    {
        var key = (request?.RuleKey ?? string.Empty).Trim().ToLowerInvariant();
        var text = (request?.RuleText ?? string.Empty).Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        var order = request?.SortOrder ?? 0;
        rule = new CapabilityRuleInput(key, order, text, request?.Enabled ?? true);
        if (!KeyPattern().IsMatch(key))
        {
            return Results.BadRequest(new
            {
                error = "The rule key must be 1-64 lowercase letters, digits or hyphens and start with a letter or digit."
            });
        }

        if (text.Length == 0 || text.Length > MaxRuleTextLength)
        {
            return Results.BadRequest(new { error = $"The rule text is required (max {MaxRuleTextLength} characters)." });
        }

        if (text.Any(c => char.IsControl(c) && c is not '\n' and not '\t'))
        {
            return Results.BadRequest(new { error = "The rule text must not contain control characters." });
        }

        if (order is < 0 or > MaxSortOrder)
        {
            return Results.BadRequest(new { error = $"The sort order must be between 0 and {MaxSortOrder}." });
        }

        return null;
    }

    private static IResult RulesetNotFound() => Results.NotFound(new { error = "Ruleset not found." });

    private static IResult ToResult(RuleWriteResult result, bool created = false) =>
        result.Status switch
        {
            RuleWriteStatus.NotFound => Results.NotFound(new { error = created ? "Ruleset not found." : "Rule not found." }),
            RuleWriteStatus.Duplicate => Results.Conflict(new { error = "A rule with this key already exists in the ruleset." }),
            RuleWriteStatus.BudgetExceeded => Results.BadRequest(new { error = $"The ruleset exceeds its {CapabilityRuleBudget.MaxPromptBytes}-byte prompt budget (including disabled rules). Shorten or delete rules and try again." }),
            _ when created => Results.Created($"/api/settings/rules/{result.Rule!.Id}", result.Rule),
            _ => Results.Ok(result.Rule)
        };

    private static IResult Run(string action, Func<IResult> work)
    {
        try
        {
            return work();
        }
        catch (Exception ex)
        {
            DashboardLog.LogOutput(DFLogLevel.ERROR, "Settings", $"{action} failed ({ex.GetType().Name}).");
            return Results.Json(new { error = $"{action} failed." }, statusCode: StatusCodes.Status500InternalServerError);
        }
    }
}
