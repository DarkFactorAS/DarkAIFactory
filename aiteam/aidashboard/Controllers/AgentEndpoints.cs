using System.Data.Common;
using AiDashboard.Agents;
using DFCommonLib.Logger;

namespace AiDashboard.Tasks;

public sealed record AgentCapabilityRequest(string? Capability, bool Enabled);

public sealed record AgentRequest(
    string? Name, string? Role, string? Behavior, string? LlmProvider, string? LlmModel, bool? Enabled,
    List<AgentCapabilityRequest>? Capabilities, List<string>? Projects, string? Container = null,
    int? PollIntervalSeconds = null, bool? AllProjects = null);

public sealed record AgentEnabledRequest(bool? Enabled);

public sealed record AgentOrderRequest(List<long>? Ids);

public static class AgentEndpoints
{
    public const int MaxNameLength = 255;
    public const int MaxBehaviorLength = 8000;
    public const int MaxModelLength = 255;
    public const int MinPollIntervalSeconds = 5;
    public const int MaxPollIntervalSeconds = 86400;
    private const int MySqlDuplicateKeyError = 1062;
    public static readonly string[] LlmProviders = ["Claude", "Copilot"];
    public static readonly string[] Containers = ["aiagent-1", "aiagent-2", "aiagent-3"];
    public static readonly string[] Capabilities = ["ScrumMaster", "Planning", "Builder", "Review", "Merge", "Jira"];

    public static void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/agents", List);
        app.MapGet("/api/agents/projects", ListProjects);
        app.MapGet("/api/agents/models", ListModels);
        app.MapGet("/api/agents/metrics", Metrics);
        app.MapGet("/api/agents/{id:long}", Get);
        app.MapPost("/api/agents", Create).RequireAuthorization();
        app.MapPut("/api/agents/order", Reorder).RequireAuthorization();
        app.MapPut("/api/agents/{id:long}", Update).RequireAuthorization();
        app.MapPatch("/api/agents/{id:long}/enabled", SetEnabled).RequireAuthorization();
        app.MapDelete("/api/agents/{id:long}", Delete).RequireAuthorization();
    }

    public static IResult List(IAgentDefinitionRepository repository) =>
        Guard(() => Results.Ok(repository.List()));

    public static IResult ListProjects(IAgentDefinitionRepository repository) =>
        Guard(() => Results.Ok(repository.ListProjectKeys().Order(StringComparer.Ordinal).ToList()));

    public static IResult ListModels(IAgentDefinitionRepository repository, long? agentId = null) =>
        Guard(() => Results.Ok(repository.ListModels(agentId)));

    public static IResult Metrics(IAgentMetricsRepository repository) =>
        Guard(() => Results.Ok(repository.List()));

    public static IResult Get(IAgentDefinitionRepository repository, long id) =>
        Guard(() => repository.Find(id) is { } agent ? Results.Ok(agent) : Results.NotFound());

    public static IResult Create(IAgentDefinitionRepository repository, AgentRequest? request) =>
        Guard(() =>
        {
            var (agent, error) = Validate(repository, request, null);
            if (agent is null)
            {
                return Results.BadRequest(new { error });
            }

            var created = repository.Create(agent);
            return Results.Created($"/api/agents/{created.Id}", created);
        });

    public static IResult Update(IAgentDefinitionRepository repository, long id, AgentRequest? request) =>
        Guard(() =>
        {
            var existing = repository.Find(id);
            if (existing is null)
            {
                return Results.NotFound();
            }

            var (agent, error) = Validate(repository, request, id);
            if (agent is null)
            {
                return Results.BadRequest(new { error });
            }

            if (request!.Enabled is null)
            {
                agent = agent with { Enabled = existing.Enabled };
            }

            return repository.Update(id, agent) is { } updated ? Results.Ok(updated) : Results.NotFound();
        });

    public static IResult SetEnabled(IAgentDefinitionRepository repository, long id, AgentEnabledRequest? request)
    {
        if (request?.Enabled is not { } enabled)
        {
            return Results.BadRequest(new { error = "enabled is required and must be true or false." });
        }

        return Guard(() => repository.SetEnabled(id, enabled) && repository.Find(id) is { } agent
            ? Results.Ok(agent)
            : Results.NotFound());
    }

    public static async Task<IResult> Reorder(
        IAgentDefinitionRepository repository, AgentOrderRequest? request, CancellationToken cancellationToken)
    {
        if (request?.Ids is not { } ids)
        {
            return Results.BadRequest(new { error = "ids is required and must be a list of agent ids." });
        }

        var duplicate = ids.GroupBy(i => i).FirstOrDefault(g => g.Count() > 1);
        if (duplicate is not null)
        {
            return Results.BadRequest(new { error = $"Duplicate agent id {duplicate.Key}." });
        }

        try
        {
            var known = repository.List().Select(a => a.Id).ToHashSet();
            var unknown = ids.FirstOrDefault(i => !known.Contains(i), -1);
            if (ids.Any(i => !known.Contains(i)))
            {
                return Results.BadRequest(new { error = $"Unknown agent id {unknown}." });
            }

            await repository.ReorderAsync(ids, cancellationToken);
            return Results.NoContent();
        }
        catch (ArgumentException ex)
        {
            // The repository re-checks inside its transaction (agents may be deleted concurrently).
            return Results.BadRequest(new { error = ex.Message });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Results.StatusCode(StatusCodes.Status499ClientClosedRequest);
        }
        catch (Exception ex)
        {
            DashboardLog.LogOutput(DFLogLevel.ERROR, "Agents", $"Agent reorder failed ({ex.GetType().Name}): {ex.Message}");
            return Results.Json(new { error = "Unable to process the agent request." },
                statusCode: StatusCodes.Status500InternalServerError);
        }
    }

    public static IResult Delete(IAgentDefinitionRepository repository, long id) =>
        Guard(() => repository.SoftDelete(id) ? Results.NoContent() : Results.NotFound());

    public static (AgentWrite? Agent, string? Error) Validate(
        IAgentDefinitionRepository repository, AgentRequest? request, long? excludeId)
    {
        if (request is null)
        {
            return (null, "A request body is required.");
        }

        var name = request.Name?.Trim();
        if (string.IsNullOrEmpty(name) || name.Length > MaxNameLength)
        {
            return (null, $"name is required and must be at most {MaxNameLength} characters.");
        }

        var role = request.Role?.Trim();
        if (string.IsNullOrEmpty(role))
        {
            return (null, "role is required.");
        }

        var behavior = request.Behavior?.Trim();
        if (string.IsNullOrEmpty(behavior) || behavior.Length > MaxBehaviorLength)
        {
            return (null, $"behavior is required and must be at most {MaxBehaviorLength} characters.");
        }

        var provider = LlmProviders.FirstOrDefault(
            p => string.Equals(p, request.LlmProvider?.Trim(), StringComparison.OrdinalIgnoreCase));
        if (provider is null)
        {
            return (null, "llmProvider must be Claude or Copilot.");
        }

        var model = request.LlmModel?.Trim();
        if (model is { Length: > MaxModelLength })
        {
            return (null, $"llmModel must be at most {MaxModelLength} characters.");
        }

        // An empty model, or the provider's default model, is stored as NULL ("Default"), so the agent follows
        // the default row in llm_models. Otherwise the model must be listed for the provider; the agent's current
        // model is also accepted so an agent with an unlisted model can still be edited.
        if (!string.IsNullOrEmpty(model))
        {
            var models = repository.ListModels()
                .Where(m => string.Equals(m.LlmProvider, provider, StringComparison.OrdinalIgnoreCase))
                .ToList();
            var listed = models.FirstOrDefault(m => string.Equals(m.Model, model, StringComparison.Ordinal));
            if (listed is { IsDefault: true })
            {
                model = null;
            }
            else if (listed is null)
            {
                var current = excludeId is { } id ? repository.Find(id) : null;
                if (current is null ||
                    !string.Equals(current.LlmProvider, provider, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(current.LlmModel?.Trim(), model, StringComparison.Ordinal))
                {
                    return (null, $"llmModel '{model}' is not a known {provider} model.");
                }
            }
        }

        string? container = null;
        if (!string.IsNullOrWhiteSpace(request.Container))
        {
            container = Containers.FirstOrDefault(
                c => string.Equals(c, request.Container.Trim(), StringComparison.OrdinalIgnoreCase));
            if (container is null)
            {
                return (null, $"container must be one of {string.Join(", ", Containers)}.");
            }
        }

        if (request.PollIntervalSeconds is < MinPollIntervalSeconds or > MaxPollIntervalSeconds)
        {
            return (null,
                $"pollIntervalSeconds must be between {MinPollIntervalSeconds} and {MaxPollIntervalSeconds} seconds.");
        }

        var enabledByCapability = new Dictionary<string, bool>();
        foreach (var item in request.Capabilities ?? [])
        {
            var capability = Capabilities.FirstOrDefault(
                c => string.Equals(c, item?.Capability?.Trim(), StringComparison.OrdinalIgnoreCase));
            if (capability is null)
            {
                return (null, "capability must be one of ScrumMaster, Planning, Builder, Review, Merge or Jira.");
            }

            if (!enabledByCapability.TryAdd(capability, item!.Enabled))
            {
                return (null, $"capability {capability} is listed more than once.");
            }
        }

        var allProjects = request.AllProjects ?? false;
        var requested = new List<string>();
        foreach (var project in allProjects ? [] : request.Projects ?? [])
        {
            if (string.IsNullOrWhiteSpace(project))
            {
                return (null, "project keys must not be empty.");
            }

            if (!requested.Contains(project.Trim(), StringComparer.OrdinalIgnoreCase))
            {
                requested.Add(project.Trim());
            }
        }

        if (repository.NameExists(name, excludeId))
        {
            return (null, $"An agent named '{name}' already exists.");
        }

        if (allProjects)
        {
            return (new AgentWrite(
                name, role, behavior, provider, string.IsNullOrEmpty(model) ? null : model,
                request.Enabled ?? false,
                Capabilities.Select(c => new AgentCapabilityView(c, enabledByCapability.GetValueOrDefault(c))).ToArray(),
                [], container, request.PollIntervalSeconds, true), null);
        }

        var known = repository.ExistingProjectKeys(requested)
            .ToDictionary(k => k, k => k, StringComparer.OrdinalIgnoreCase);
        var unknown = requested.Where(k => !known.ContainsKey(k)).ToArray();
        if (unknown.Length > 0)
        {
            return (null, $"Unknown project key(s): {string.Join(", ", unknown)}.");
        }

        return (new AgentWrite(
            name, role, behavior, provider, string.IsNullOrEmpty(model) ? null : model,
            request.Enabled ?? false,
            Capabilities.Select(c => new AgentCapabilityView(c, enabledByCapability.GetValueOrDefault(c))).ToArray(),
            requested.Select(k => known[k]).ToArray(), container, request.PollIntervalSeconds, false), null);
    }

    private static IResult Guard(Func<IResult> action)
    {
        try
        {
            return action();
        }
        catch (Exception ex) when (IsDuplicateKey(ex))
        {
            // The database unique index on active agent names is the final authority:
            // concurrent creates/renames can both pass the pre-check in Validate.
            return Results.BadRequest(new { error = "An agent with that name already exists." });
        }
        catch (Exception ex)
        {
            DashboardLog.LogOutput(DFLogLevel.ERROR, "Agents", $"Agent request failed ({ex.GetType().Name}): {ex.Message}");
            return Results.Json(new { error = "Unable to process the agent request." },
                statusCode: StatusCodes.Status500InternalServerError);
        }
    }

    private static bool IsDuplicateKey(Exception ex)
    {
        for (var current = ex; current is not null; current = current.InnerException)
        {
            if (current is DbException db &&
                (current.GetType().GetProperty("Number")?.GetValue(current) is int number
                    ? number == MySqlDuplicateKeyError
                    : db.Message.Contains("Duplicate entry", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }

        return false;
    }
}
