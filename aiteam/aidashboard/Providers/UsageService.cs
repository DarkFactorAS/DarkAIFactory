using AiDashboard.Agents;

namespace AiDashboard.Usage;

/// <summary>Calculates the quota meters per enabled LLM provider.</summary>
public interface IUsageService
{
    Task<IReadOnlyList<ProviderUsage>> GetAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Builds the usage meters served by <c>GET /api/usage</c>. Providers disabled in <c>llm_providers</c> are left out
/// and their quota is not fetched. Reusable outside the HTTP handler.
/// </summary>
public sealed class UsageService(
    ILlmUsageRepository repository, ICopilotQuotaSource copilot, ILlmProviderRepository providers) : IUsageService
{
    public async Task<IReadOnlyList<ProviderUsage>> GetAsync(CancellationToken cancellationToken)
    {
        var disabled = providers.List()
            .Where(p => p.Disabled)
            .Select(p => p.Provider)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var now = DateTime.UtcNow;
        var result = new List<ProviderUsage>();
        if (!disabled.Contains(UsageEndpoints.Claude))
        {
            result.Add(UsageEndpoints.ClaudeUsage(repository, now));
        }

        if (!disabled.Contains(UsageEndpoints.Copilot))
        {
            var quota = await copilot.GetAsync(cancellationToken);
            var copilotRuns = repository.ListRuns(UsageEndpoints.Copilot, now.AddDays(-32));
            result.Add(UsageEndpoints.CopilotUsage(copilotRuns, quota, now));
        }

        return result;
    }
}
