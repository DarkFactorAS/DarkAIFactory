using System.Net.Http.Headers;
using System.Text.Json;
using AiTeam.Configuration;

namespace AiDashboard.Usage;

/// <summary>Copilot premium-request quota for the month (null fields when GitHub did not report them).</summary>
public sealed record CopilotQuota(
    bool Unlimited, long? Entitlement, long? Remaining, double? PercentUsed, DateTime? ResetsAt, DateTime MeasuredAt);

public interface ICopilotQuotaSource
{
    /// <summary>The quota of the agents' Copilot account, or null when unknown (no token or GitHub refused).</summary>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <param name="forceRefresh">Bypass the cache, at most once per 30 seconds (inside that window the cached value is returned).</param>
    Task<CopilotQuota?> GetAsync(CancellationToken cancellationToken, bool forceRefresh = false);
}

/// <summary>
/// Reads the premium-request quota of the agents' Copilot account (<c>GitHub.AgentGitHubToken</c>, the token the
/// Copilot CLI runs with) from GitHub's <c>copilot_internal/user</c> endpoint, the same one the Copilot CLI and
/// editors use for their usage display. It is not a documented API, so any failure just means "no measurement".
/// The answer is cached for five minutes, failures for one. A forced refresh skips the cache, but never calls GitHub
/// more often than every 30 seconds.
/// </summary>
public sealed class CopilotQuotaSource(IntegrationSettings settings, IHttpClientFactory httpClientFactory) : ICopilotQuotaSource
{
    private static readonly TimeSpan CacheFor = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(1);
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly TimeSpan MinForcedInterval = TimeSpan.FromSeconds(30);
    private static (CopilotQuota? Quota, DateTime Until, string Token) _cache;
    private static DateTime _lastFetchAt = DateTime.MinValue;

    /// <summary>Clock hook for tests.</summary>
    internal static Func<DateTime> UtcNow { get; set; } = () => DateTime.UtcNow;

    /// <summary>Clears the static cache and clock (tests).</summary>
    internal static void ResetForTests()
    {
        _cache = default;
        _lastFetchAt = DateTime.MinValue;
        UtcNow = () => DateTime.UtcNow;
    }

    public async Task<CopilotQuota?> GetAsync(CancellationToken cancellationToken, bool forceRefresh = false)
    {
        var token = settings.GitHub.AgentGitHubToken.Trim();
        if (token.Length == 0)
        {
            return null;
        }

        await Gate.WaitAsync(cancellationToken);
        try
        {
            var now = UtcNow();
            var force = forceRefresh && now - _lastFetchAt >= MinForcedInterval;
            if (!force && _cache.Token == token && now < _cache.Until)
            {
                return _cache.Quota;
            }

            CopilotQuota? quota = null;
            _lastFetchAt = now;
            try
            {
                using var client = httpClientFactory.CreateClient();
                client.Timeout = TimeSpan.FromSeconds(10);
                using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.github.com/copilot_internal/user");
                request.Headers.Authorization = new AuthenticationHeaderValue("token", token);
                request.Headers.UserAgent.ParseAdd("aidashboard");
                request.Headers.Accept.ParseAdd("application/json");
                using var response = await client.SendAsync(request, cancellationToken);
                if (response.IsSuccessStatusCode)
                {
                    quota = Parse(await response.Content.ReadAsStringAsync(cancellationToken), now);
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException &&
                                       !cancellationToken.IsCancellationRequested)
            {
                quota = null;
            }

            _cache = (quota, now + (quota is null ? RetryAfter : CacheFor), token);
            return quota;
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>Parses the <c>quota_snapshots.premium_interactions</c> part; null when it is missing.</summary>
    public static CopilotQuota? Parse(string json, DateTime measuredAt)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("quota_snapshots", out var snapshots) || snapshots.ValueKind != JsonValueKind.Object ||
            !snapshots.TryGetProperty("premium_interactions", out var premium) || premium.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var unlimited = premium.TryGetProperty("unlimited", out var u) && u.ValueKind == JsonValueKind.True;
        var entitlement = Number(premium, "entitlement");
        var remaining = Number(premium, "remaining");
        double? percentUsed = premium.TryGetProperty("percent_remaining", out var pr) && pr.ValueKind == JsonValueKind.Number
            ? Math.Clamp(100 - pr.GetDouble(), 0, 100)
            : entitlement is > 0 && remaining is not null
                ? Math.Clamp(100.0 * (entitlement.Value - remaining.Value) / entitlement.Value, 0, 100)
                : null;

        DateTime? resetsAt = null;
        foreach (var name in new[] { "quota_reset_date_utc", "quota_reset_date" })
        {
            if (root.TryGetProperty(name, out var r) && r.ValueKind == JsonValueKind.String &&
                DateTime.TryParse(r.GetString(), System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal,
                    out var parsed))
            {
                resetsAt = DateTime.SpecifyKind(parsed, DateTimeKind.Utc);
                break;
            }
        }

        return new CopilotQuota(unlimited, entitlement, remaining, unlimited ? null : percentUsed, resetsAt, measuredAt);

        static long? Number(JsonElement element, string name) =>
            element.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number
                ? (long)Math.Round(v.GetDouble())
                : null;
    }
}
