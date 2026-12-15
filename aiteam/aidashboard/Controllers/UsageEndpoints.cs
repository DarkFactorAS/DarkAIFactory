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
/// </summary>
public static class UsageEndpoints
{
    public const string Claude = "Claude";
    public const string Copilot = "Copilot";
    public const string Monthly = "monthly";
    private static readonly TimeSpan History = TimeSpan.FromDays(8);

    public static void Map(IEndpointRouteBuilder app) => app.MapGet("/api/usage", HandleAsync);

    public static async Task<IResult> HandleAsync(
        ILlmUsageRepository repository, ICopilotQuotaSource copilot, ILlmProviderRepository providers,
        CancellationToken cancellationToken)
    {
        try
        {
            var disabled = providers.List()
                .Where(p => p.Disabled)
                .Select(p => p.Provider)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var now = DateTime.UtcNow;
            var result = new List<ProviderUsage>();
            if (!disabled.Contains(Claude))
            {
                result.Add(ClaudeUsage(repository, now));
            }

            if (!disabled.Contains(Copilot))
            {
                var quota = await copilot.GetAsync(cancellationToken);
                var copilotRuns = repository.ListRuns(Copilot, now.AddDays(-32));
                result.Add(CopilotUsage(copilotRuns, quota, now));
            }

            return Results.Ok(result.ToArray());
        }
        catch (Exception ex) when (ex is DbException or InvalidOperationException)
        {
            DFLogger.LogOutput(DFLogLevel.ERROR, "Usage", ex.Message);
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
