using AiTeam.Configuration;
using DFCommonLib.Logger;
using System.Net.Http.Json;
using System.Text.Json;

namespace AiDashboard.Tasks;

public sealed record AiLabelsRequest(List<string>? Labels);

public interface IAiLabelsStore
{
    void Save(IReadOnlyList<string> labels);
}

public sealed class AiLabelsStore(IntegrationSettingsRepository repository) : IAiLabelsStore
{
    public void Save(IReadOnlyList<string> labels) => repository.SaveDashboardAiLabels(labels);
}

public sealed record ActiveStatusesRequest(List<string>? Statuses);

public interface IActiveStatusesStore
{
    void Save(IReadOnlyList<string> statuses);
}

public sealed class ActiveStatusesStore(IntegrationSettingsRepository repository) : IActiveStatusesStore
{
    public void Save(IReadOnlyList<string> statuses) => repository.SaveDashboardActiveStatuses(statuses);
}

public sealed record StatusOrderRequest(List<string>? Statuses);

public interface IStatusOrderStore
{
    void Save(IReadOnlyList<string> statuses);
}

public sealed class StatusOrderStore(IntegrationSettingsRepository repository) : IStatusOrderStore
{
    public void Save(IReadOnlyList<string> statuses) => repository.SaveDashboardStatusOrder(statuses);
}

public sealed record CardLabelsRequest(List<string>? Labels);

public interface ICardLabelsStore
{
    void Save(IReadOnlyList<string> labels);
}

public sealed class CardLabelsStore(IntegrationSettingsRepository repository) : ICardLabelsStore
{
    public void Save(IReadOnlyList<string> labels) => repository.SaveDashboardCardLabels(labels);
}

public sealed record TeamNameRequest(string? TeamName);

public interface ITeamNameStore
{
    void Save(string teamName);
}

public sealed class TeamNameStore(IntegrationSettingsRepository repository) : ITeamNameStore
{
    public void Save(string teamName) => repository.SaveDashboardTeamName(teamName);
}

public sealed record WaitingAlertMinutesRequest(int? WaitingAlertMinutes);

public interface IWaitingAlertMinutesStore
{
    void Save(int minutes);
}

public sealed class WaitingAlertMinutesStore(IntegrationSettingsRepository repository) : IWaitingAlertMinutesStore
{
    public void Save(int minutes) => repository.SaveDashboardWaitingAlertMinutes(minutes);
}

public sealed record StuckTaskMinutesRequest(int? StuckTaskMinutes);

public interface IStuckTaskMinutesStore
{
    void Save(int minutes);
}

public sealed class StuckTaskMinutesStore(IntegrationSettingsRepository repository) : IStuckTaskMinutesStore
{
    public void Save(int minutes) => repository.SaveDashboardStuckTaskMinutes(minutes);
}

public sealed record CopilotReviewTimeoutMinutesRequest(int? CopilotReviewTimeoutMinutes);

public interface ICopilotReviewTimeoutMinutesStore
{
    void Save(int minutes);
}

public sealed class CopilotReviewTimeoutMinutesStore(IntegrationSettingsRepository repository) : ICopilotReviewTimeoutMinutesStore
{
    public void Save(int minutes) => repository.SaveCopilotReviewTimeoutMinutes(minutes);
}

public sealed record SpeechLanguageRequest(string? SpeechLanguage);

public interface ISpeechLanguageStore
{
    void Save(string language);
}

public sealed class SpeechLanguageStore(IntegrationSettingsRepository repository) : ISpeechLanguageStore
{
    public void Save(string language) => repository.SaveDashboardSpeechLanguage(language);
}

// Read/write of the single setting Dashboard.AiLabels (client 'aidashboard').
public static class DashboardSettingsEndpoints
{
    public const int MaxLabels = 20;
    public const int MaxLabelLength = 255;

    // Shared across requests so persisting and publishing labels happen atomically.
    private static readonly object SaveLock = new();

    public static void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/settings/ai-labels", Get);
        app.MapPut("/api/settings/ai-labels", Put).RequireAuthorization();
        app.MapGet("/api/settings/active-statuses", GetStatuses);
        app.MapPut("/api/settings/active-statuses", PutStatuses).RequireAuthorization();
        app.MapGet("/api/settings/status-order", GetStatusOrder);
        app.MapPut("/api/settings/status-order", async (HttpContext context, IntegrationSettings settings) =>
        {
            StatusOrderRequest? request;
            try
            {
                request = await context.Request.ReadFromJsonAsync<StatusOrderRequest>();
            }
            catch (JsonException)
            {
                return Results.BadRequest(new { error = "statuses is required." });
            }

            var store = context.RequestServices.GetRequiredService<IStatusOrderStore>();
            return PutStatusOrder(settings, store, request);
        }).RequireAuthorization();
        app.MapGet("/api/settings/card-labels", GetCardLabels);
        app.MapPut("/api/settings/card-labels", PutCardLabels).RequireAuthorization();
        app.MapGet("/api/settings/waiting-alert-minutes", GetWaitingAlertMinutes);
        app.MapPut("/api/settings/waiting-alert-minutes", async (HttpContext context, IntegrationSettings settings) =>
        {
            WaitingAlertMinutesRequest? request;
            try
            {
                request = await context.Request.ReadFromJsonAsync<WaitingAlertMinutesRequest>();
            }
            catch (JsonException)
            {
                return Results.BadRequest(new { error = "waitingAlertMinutes must be a whole number of at least 1." });
            }

            var store = context.RequestServices.GetRequiredService<IWaitingAlertMinutesStore>();
            return PutWaitingAlertMinutes(settings, store, request);
        }).RequireAuthorization();
        app.MapGet("/api/settings/stuck-task-minutes", GetStuckTaskMinutes);
        app.MapPut("/api/settings/stuck-task-minutes", async (HttpContext context, IntegrationSettings settings) =>
        {
            StuckTaskMinutesRequest? request;
            try
            {
                request = await context.Request.ReadFromJsonAsync<StuckTaskMinutesRequest>();
            }
            catch (JsonException)
            {
                return Results.BadRequest(new { error = "stuckTaskMinutes must be a whole number of at least 1." });
            }

            var store = context.RequestServices.GetRequiredService<IStuckTaskMinutesStore>();
            return PutStuckTaskMinutes(settings, store, request);
        }).RequireAuthorization();
        app.MapGet("/api/settings/copilot-review-timeout-minutes", GetCopilotReviewTimeoutMinutes);
        app.MapPut("/api/settings/copilot-review-timeout-minutes", async (HttpContext context, IntegrationSettings settings) =>
        {
            CopilotReviewTimeoutMinutesRequest? request;
            try
            {
                request = await context.Request.ReadFromJsonAsync<CopilotReviewTimeoutMinutesRequest>();
            }
            catch (JsonException)
            {
                return Results.BadRequest(new { error = "copilotReviewTimeoutMinutes must be a whole number of 0 or more." });
            }

            var store = context.RequestServices.GetRequiredService<ICopilotReviewTimeoutMinutesStore>();
            return PutCopilotReviewTimeoutMinutes(settings, store, request);
        }).RequireAuthorization();
        app.MapGet("/api/settings/speech-language", GetSpeechLanguage);
        app.MapPut("/api/settings/speech-language", async (HttpContext context, IntegrationSettings settings) =>
        {
            SpeechLanguageRequest? request;
            try
            {
                request = await context.Request.ReadFromJsonAsync<SpeechLanguageRequest>();
            }
            catch (JsonException)
            {
                return Results.BadRequest(new { error = SpeechLanguageError });
            }

            var store = context.RequestServices.GetRequiredService<ISpeechLanguageStore>();
            return PutSpeechLanguage(settings, store, request);
        }).RequireAuthorization();
        app.MapGet("/api/settings/team-name", GetTeamName);
        app.MapPut("/api/settings/team-name", async (HttpContext context, IntegrationSettings settings) =>
        {
            TeamNameRequest? request;
            try
            {
                request = await context.Request.ReadFromJsonAsync<TeamNameRequest>();
            }
            catch (JsonException)
            {
                return Results.BadRequest(new { error = "teamName is required." });
            }

            var store = context.RequestServices.GetRequiredService<ITeamNameStore>();
            return PutTeamName(settings, store, request);
        }).RequireAuthorization();
    }

    public const int MaxTeamNameLength = 100;

    public static IResult GetWaitingAlertMinutes(IntegrationSettings settings) =>
        Results.Ok(new { waitingAlertMinutes = settings.Dashboard.WaitingAlertMinutes });

    public static IResult PutWaitingAlertMinutes(
        IntegrationSettings settings, IWaitingAlertMinutesStore store, WaitingAlertMinutesRequest? request)
    {
        if (request?.WaitingAlertMinutes is not { } minutes || minutes < 1)
        {
            return Results.BadRequest(new { error = "waitingAlertMinutes must be a whole number of at least 1." });
        }

        lock (SaveLock)
        {
            try
            {
                store.Save(minutes);
            }
            catch (Exception ex)
            {
                DashboardLog.LogOutput(DFLogLevel.ERROR, "Settings", $"Saving waitingAlertMinutes failed ({ex.GetType().Name}).");
                return Results.Json(new { error = "Unable to save waitingAlertMinutes." },
                    statusCode: StatusCodes.Status500InternalServerError);
            }

            settings.Dashboard.WaitingAlertMinutes = minutes;
        }

        return Results.Ok(new { waitingAlertMinutes = minutes });
    }

    private static string SpeechLanguageError =>
        $"speechLanguage must be one of: {string.Join(", ", DashboardSettings.SupportedSpeechLanguages)}.";

    public static IResult GetSpeechLanguage(IntegrationSettings settings) =>
        Results.Ok(new { speechLanguage = settings.Dashboard.SpeechLanguage });

    public static IResult PutSpeechLanguage(
        IntegrationSettings settings, ISpeechLanguageStore store, SpeechLanguageRequest? request)
    {
        var requested = request?.SpeechLanguage?.Trim();
        var canonical = requested is null
            ? null
            : DashboardSettings.SupportedSpeechLanguages.FirstOrDefault(l =>
                string.Equals(l, requested, StringComparison.OrdinalIgnoreCase));
        if (canonical is null)
        {
            return Results.BadRequest(new { error = SpeechLanguageError });
        }

        lock (SaveLock)
        {
            try
            {
                store.Save(canonical);
            }
            catch (Exception ex)
            {
                DashboardLog.LogOutput(DFLogLevel.ERROR, "Settings", $"Saving speechLanguage failed ({ex.GetType().Name}).");
                return Results.Json(new { error = "Unable to save speechLanguage." },
                    statusCode: StatusCodes.Status500InternalServerError);
            }

            settings.Dashboard.SpeechLanguage = canonical;
        }

        return Results.Ok(new { speechLanguage = canonical });
    }

    public static IResult GetCopilotReviewTimeoutMinutes(IntegrationSettings settings) =>
        Results.Ok(new { copilotReviewTimeoutMinutes = settings.GitHub.CopilotReviewTimeoutMinutes });

    public static IResult PutCopilotReviewTimeoutMinutes(
        IntegrationSettings settings, ICopilotReviewTimeoutMinutesStore store, CopilotReviewTimeoutMinutesRequest? request)
    {
        if (request?.CopilotReviewTimeoutMinutes is not { } minutes || minutes < 0)
        {
            return Results.BadRequest(new { error = "copilotReviewTimeoutMinutes must be a whole number of 0 or more." });
        }

        lock (SaveLock)
        {
            try
            {
                store.Save(minutes);
            }
            catch (Exception ex)
            {
                DashboardLog.LogOutput(DFLogLevel.ERROR, "Settings", $"Saving copilotReviewTimeoutMinutes failed ({ex.GetType().Name}).");
                return Results.Json(new { error = "Unable to save copilotReviewTimeoutMinutes." },
                    statusCode: StatusCodes.Status500InternalServerError);
            }

            settings.GitHub.CopilotReviewTimeoutMinutes = minutes;
        }

        return Results.Ok(new { copilotReviewTimeoutMinutes = minutes });
    }

    public static IResult GetStuckTaskMinutes(IntegrationSettings settings) =>
        Results.Ok(new { stuckTaskMinutes = settings.Dashboard.StuckTaskMinutes });

    public static IResult PutStuckTaskMinutes(
        IntegrationSettings settings, IStuckTaskMinutesStore store, StuckTaskMinutesRequest? request)
    {
        if (request?.StuckTaskMinutes is not { } minutes || minutes < 1)
        {
            return Results.BadRequest(new { error = "stuckTaskMinutes must be a whole number of at least 1." });
        }

        lock (SaveLock)
        {
            try
            {
                store.Save(minutes);
            }
            catch (Exception ex)
            {
                DashboardLog.LogOutput(DFLogLevel.ERROR, "Settings", $"Saving stuckTaskMinutes failed ({ex.GetType().Name}).");
                return Results.Json(new { error = "Unable to save stuckTaskMinutes." },
                    statusCode: StatusCodes.Status500InternalServerError);
            }

            settings.Dashboard.StuckTaskMinutes = minutes;
        }

        return Results.Ok(new { stuckTaskMinutes = minutes });
    }

    public static IResult GetTeamName(IntegrationSettings settings) =>
        Results.Ok(new { teamName = settings.Dashboard.TeamName });

    public static IResult PutTeamName(IntegrationSettings settings, ITeamNameStore store, TeamNameRequest? request)
    {
        if (request?.TeamName is null)
        {
            return Results.BadRequest(new { error = "teamName is required." });
        }

        var teamName = request.TeamName.Trim();
        if (teamName.Length > MaxTeamNameLength || teamName.Any(char.IsControl))
        {
            return Results.BadRequest(new
            {
                error = $"The team name must be at most {MaxTeamNameLength} characters and contain no control characters."
            });
        }

        lock (SaveLock)
        {
            try
            {
                store.Save(teamName);
            }
            catch (Exception ex)
            {
                DashboardLog.LogOutput(DFLogLevel.ERROR, "Settings", $"Saving team name failed ({ex.GetType().Name}).");
                return Results.Json(new { error = "Unable to save the team name." },
                    statusCode: StatusCodes.Status500InternalServerError);
            }

            settings.Dashboard.TeamName = teamName;
        }

        return Results.Ok(new { teamName });
    }

    public static IResult GetCardLabels(IntegrationSettings settings) =>
        Results.Ok(new { labels = settings.Dashboard.CardLabels });

    public static IResult PutCardLabels(IntegrationSettings settings, ICardLabelsStore store, CardLabelsRequest? request)
    {
        if (request?.Labels is null)
        {
            return Results.BadRequest(new { error = "labels is required." });
        }

        var labels = IntegrationSettingsRepository.NormalizeAiLabels(request.Labels.Select(l => l ?? string.Empty));
        if (labels.Count > MaxLabels)
        {
            return Results.BadRequest(new { error = $"At most {MaxLabels} labels are allowed." });
        }

        if (request.Labels.Any(l => l is not null && (l.Length > MaxLabelLength || l.Trim().Any(c => char.IsWhiteSpace(c) || c == ','))))
        {
            return Results.BadRequest(new
            {
                error = $"Each label must be at most {MaxLabelLength} characters and contain no whitespace or commas."
            });
        }

        lock (SaveLock)
        {
            try
            {
                store.Save(labels);
            }
            catch (Exception ex)
            {
                DashboardLog.LogOutput(DFLogLevel.ERROR, "Settings", $"Saving card labels failed ({ex.GetType().Name}).");
                return Results.Json(new { error = "Unable to save the card labels." },
                    statusCode: StatusCodes.Status500InternalServerError);
            }

            settings.Dashboard.CardLabels = labels;
        }

        return Results.Ok(new { labels });
    }

    public const int MaxStatuses = 20;
    public const int MaxStatusLength = 255;

    public const int MaxStatusOrderEntries = 50;

    public static IResult GetStatusOrder(IntegrationSettings settings) =>
        Results.Ok(new { statuses = settings.Dashboard.StatusOrder });

    public static IResult PutStatusOrder(
        IntegrationSettings settings, IStatusOrderStore store, StatusOrderRequest? request)
    {
        if (request?.Statuses is null)
        {
            return Results.BadRequest(new { error = "statuses is required." });
        }

        if (request.Statuses.Any(s => s is not null && (s.Trim().Length > MaxStatusLength || s.Contains(','))))
        {
            return Results.BadRequest(new
            {
                error = $"Each status must be at most {MaxStatusLength} characters and contain no commas."
            });
        }

        var trimmed = request.Statuses.Select(s => (s ?? string.Empty).Trim()).Where(s => s.Length > 0).ToArray();
        if (trimmed.Length > MaxStatusOrderEntries)
        {
            return Results.BadRequest(new { error = $"At most {MaxStatusOrderEntries} statuses are allowed." });
        }

        if (trimmed.Distinct(StringComparer.OrdinalIgnoreCase).Count() != trimmed.Length)
        {
            return Results.BadRequest(new { error = "Statuses must be unique (case-insensitive)." });
        }

        IReadOnlyList<string> statuses = trimmed;
        lock (SaveLock)
        {
            try
            {
                store.Save(statuses);
            }
            catch (Exception ex)
            {
                DashboardLog.LogOutput(DFLogLevel.ERROR, "Settings", $"Saving status order failed ({ex.GetType().Name}).");
                return Results.Json(new { error = "Unable to save the status order." },
                    statusCode: StatusCodes.Status500InternalServerError);
            }

            settings.Dashboard.StatusOrder = statuses;
        }

        return Results.Ok(new { statuses });
    }

    public static IResult GetStatuses(IntegrationSettings settings) =>
        Results.Ok(new { statuses = settings.Dashboard.ActiveStatuses });

    public static IResult PutStatuses(
        IntegrationSettings settings, IActiveStatusesStore store, ActiveStatusesRequest? request)
    {
        if (request?.Statuses is null)
        {
            return Results.BadRequest(new { error = "statuses is required." });
        }

        if (request.Statuses.Any(s => s is not null && (s.Trim().Length > MaxStatusLength || s.Contains(','))))
        {
            return Results.BadRequest(new
            {
                error = $"Each status must be at most {MaxStatusLength} characters and contain no commas."
            });
        }

        var statuses = IntegrationSettingsRepository.NormalizeStatuses(request.Statuses.Select(s => s ?? string.Empty));
        if (statuses.Count > MaxStatuses)
        {
            return Results.BadRequest(new { error = $"At most {MaxStatuses} statuses are allowed." });
        }

        lock (SaveLock)
        {
            try
            {
                store.Save(statuses);
            }
            catch (Exception ex)
            {
                DashboardLog.LogOutput(DFLogLevel.ERROR, "Settings", $"Saving active statuses failed ({ex.GetType().Name}).");
                return Results.Json(new { error = "Unable to save the statuses." },
                    statusCode: StatusCodes.Status500InternalServerError);
            }

            settings.Dashboard.ActiveStatuses = statuses;
        }

        return Results.Ok(new { statuses });
    }

    public static IResult Get(IntegrationSettings settings) =>
        Results.Ok(new { labels = settings.Dashboard.AiLabels });

    public static IResult Put(IntegrationSettings settings, IAiLabelsStore store, AiLabelsRequest? request)
    {
        if (request?.Labels is null)
        {
            return Results.BadRequest(new { error = "labels is required." });
        }

        var labels = IntegrationSettingsRepository.NormalizeAiLabels(request.Labels.Select(l => l ?? string.Empty));
        if (labels.Count > MaxLabels)
        {
            return Results.BadRequest(new { error = $"At most {MaxLabels} labels are allowed." });
        }

        if (request.Labels.Any(l => l is not null && (l.Length > MaxLabelLength || l.Trim().Any(c => char.IsWhiteSpace(c) || c == ','))))
        {
            return Results.BadRequest(new
            {
                error = $"Each label must be at most {MaxLabelLength} characters and contain no whitespace or commas."
            });
        }

        lock (SaveLock)
        {
            try
            {
                store.Save(labels);
            }
            catch (Exception ex)
            {
                DashboardLog.LogOutput(DFLogLevel.ERROR, "Settings", $"Saving AI labels failed ({ex.GetType().Name}).");
                return Results.Json(new { error = "Unable to save the AI labels." },
                    statusCode: StatusCodes.Status500InternalServerError);
            }

            settings.Dashboard.AiLabels = labels;
        }

        return Results.Ok(new { labels });
    }
}
