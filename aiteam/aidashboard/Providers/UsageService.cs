using AiDashboard.Agents;

namespace AiDashboard.Usage;

/// <summary>Calculates the quota meters per enabled LLM provider.</summary>
public interface IUsageService
{
    Task<IReadOnlyList<ProviderUsage>> GetAsync(CancellationToken cancellationToken, bool forceRefresh = false);
}

/// <summary>
/// Builds the usage meters served by <c>GET /api/usage</c>. Providers disabled in <c>llm_providers</c> are left out
/// and their quota is not fetched. Reusable outside the HTTP handler.
/// </summary>
public sealed class UsageService(
    ILlmUsageRepository repository, ICopilotQuotaSource copilot, ILlmProviderRepository providers) : IUsageService
{
    public async Task<IReadOnlyList<ProviderUsage>> GetAsync(CancellationToken cancellationToken, bool forceRefresh = false)
    {
        var rows = providers.List();
        var disabled = rows
            .Where(p => p.Disabled)
            .Select(p => p.Provider)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var now = DateTime.UtcNow;
        var result = new List<ProviderUsage>();
        if (!disabled.Contains(UsageEndpoints.Claude))
        {
            result.Add(WithState(UsageEndpoints.ClaudeUsage(repository, now), rows));
        }

        if (!disabled.Contains(UsageEndpoints.Copilot))
        {
            var quota = await copilot.GetAsync(cancellationToken, forceRefresh);
            var copilotRuns = repository.ListRuns(UsageEndpoints.Copilot, now.AddDays(-32));
            result.Add(WithState(UsageEndpoints.CopilotUsage(copilotRuns, quota, now), rows));
        }

        return result;
    }

    private static ProviderUsage WithState(ProviderUsage usage, IReadOnlyList<LlmProviderItem> rows)
    {
        var row = rows.FirstOrDefault(r => string.Equals(r.Provider, usage.Provider, StringComparison.OrdinalIgnoreCase));
        return row is null
            ? usage
            : usage with
            {
                Paused = row.Paused,
                AutoPaused = row.AutoPaused,
                AutoPauseReason = row.AutoPauseReason,
                AutoPauseResetsAt = row.AutoPauseResetsAt,
            };
    }
}
