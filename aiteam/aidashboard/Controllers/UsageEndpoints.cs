using System.Data.Common;
using AiDashboard.Agents;
using DFCommonLib.Logger;

namespace AiDashboard.Usage;

/// <summary>
/// <c>GET /api/usage</c>: quota meters for Claude (5-hour and weekly window) and Copilot (monthly premium requests).
/// Claude: tokens from agent_runs, utilization from the rate_limit_event the runner reports (llm_rate_limits), with
/// estimates in between from a budget calibrated against earlier measurements. Copilot: the premium-request quota
/// GitHub reports for the agents' token. Providers disabled in <c>llm_providers</c> are left out of the answer and
/// their quota is not fetched; if all are disabled the array is empty.
/// <c>POST /api/usage/measure</c> (login required) is the "Measure now" button: it queues a Claude probe (unless
/// Claude is disabled), refreshes Copilot live (at most every 30 seconds) and answers with the usage and the probe;
/// <c>GET /api/usage/measure/{id}</c> (login required) reports the probe so the browser can poll it.
/// </summary>
public static class UsageEndpoints
{
    public const string Claude = "Claude";
    public const string Copilot = "Copilot";
    public const string Monthly = "monthly";
    private static readonly TimeSpan History = TimeSpan.FromDays(8);

    public static void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/usage", HandleAsync);
        app.MapPost("/api/usage/measure", MeasureAsync).RequireAuthorization();
        app.MapGet("/api/usage/measure/{id:long}", GetProbe).RequireAuthorization();
    }

    public static async Task<IResult> MeasureAsync(
        IUsageService usage, IProbeRequestRepository probes, ILlmProviderRepository providers,
        HttpContext context, CancellationToken cancellationToken)
    {
        try
        {
            var claudeDisabled = providers.List()
                .Any(p => p.Disabled && string.Equals(p.Provider, Claude, StringComparison.OrdinalIgnoreCase));
            var probe = claudeDisabled ? null : probes.RequestClaude(context.User.Identity?.Name);
            var result = await usage.GetAsync(cancellationToken, forceRefresh: true);
            return Results.Ok(new { usage = result.ToArray(), claudeProbe = probe is null ? null : ProbeJson(probe) });
        }
        catch (Exception ex) when (ex is DbException or InvalidOperationException)
        {
            DashboardLog.LogOutput(DFLogLevel.ERROR, "Usage", ex.Message);
            return Results.Problem("Unable to measure usage.", statusCode: StatusCodes.Status502BadGateway);
        }
    }

    public static IResult GetProbe(long id, IProbeRequestRepository probes)
    {
        try
        {
            var probe = probes.Get(id);
            return probe is null ? Results.NotFound() : Results.Ok(ProbeJson(probe));
        }
        catch (Exception ex) when (ex is DbException or InvalidOperationException)
        {
            DashboardLog.LogOutput(DFLogLevel.ERROR, "Usage", ex.Message);
            return Results.Problem("Unable to load the probe.", statusCode: StatusCodes.Status502BadGateway);
        }
    }

    private static object ProbeJson(ProbeRequestView probe) => new
    {
        id = probe.Id,
        status = probe.Status,
        error = probe.Error,
        requestedAt = Iso(probe.RequestedAt),
        completedAt = probe.CompletedAt is { } at ? Iso(at) : null
    };

    private static string Iso(DateTime value) =>
        DateTime.SpecifyKind(value, DateTimeKind.Utc).ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'");

    public static async Task<IResult> HandleAsync(IUsageService usage, CancellationToken cancellationToken)
    {
        try
        {
            var result = await usage.GetAsync(cancellationToken);
            return Results.Ok(result.ToArray());
        }
        catch (Exception ex) when (ex is DbException or InvalidOperationException)
        {
            DashboardLog.LogOutput(DFLogLevel.ERROR, "Usage", ex.Message);
            return Results.Problem("Unable to load usage.", statusCode: StatusCodes.Status502BadGateway);
        }
    }

    public static ProviderUsage ClaudeUsage(ILlmUsageRepository repository, DateTime now)
    {
        var entries = repository.ListRuns(Claude, now - History);
        var stored = repository.ListRateLimits(Claude);
        var meters = UsageMeters.Windows.Select(window =>
        {
            var row = stored.FirstOrDefault(s => s.Measured.Window == window);
            var budget = row?.Budget;
            // Recalibrate once per new measurement.
            if (row is not null && (row.CalibratedAt is null || row.Measured.MeasuredAt > row.CalibratedAt))
            {
                var next = UsageMeters.Calibrate(entries, row.Measured, budget);
                if (next is { } value && value != budget)
                {
                    budget = value;
                    repository.SaveBudget(Claude, window, value, row.Measured.MeasuredAt);
                }
            }

            return UsageMeters.Estimate(window, now, entries, row?.Measured, budget);
        }).ToList();
        return new ProviderUsage(Claude, meters, entries.Count > 0 ? entries[^1].At : null);
    }

    public static ProviderUsage CopilotUsage(IReadOnlyList<UsageEntry> runs, CopilotQuota? quota, DateTime now)
    {
        // The Copilot quota resets on the 1st of every month (UTC): the window is always the calendar month.
        var start = new DateTime(now.Year, now.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        var resetsAt = start.AddMonths(1);
        var tokens = UsageMeters.Sum(runs, start, now);
        var lastActivity = runs.Count > 0 ? runs[^1].At : (DateTime?)null;

        if (quota is null)
        {
            return new ProviderUsage(Copilot,
                [new UsageMeter(Monthly, null, "none", start, resetsAt, false, null, tokens)],
                lastActivity, "No quota from GitHub");
        }

        long? used = quota.Entitlement is { } e && quota.Remaining is { } left ? Math.Max(0, e - left) : null;
        return new ProviderUsage(Copilot,
            [new UsageMeter(Monthly, quota.PercentUsed, quota.Unlimited ? "none" : "measured", start, resetsAt,
                true, quota.MeasuredAt, tokens, used, quota.Entitlement)],
            lastActivity, quota.Unlimited ? "Unlimited premium requests" : null);
    }
}
