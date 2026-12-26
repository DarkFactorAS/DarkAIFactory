using AiDashboard.Agents;
using DFCommonLib.Logger;

namespace AiDashboard.Usage;

/// <summary>
/// Pauses a provider (auto_paused, never <c>paused</c>) once one of its quota bars reaches the configured percentage.
/// It never resumes; the auto-resume endpoint lifts the pause and sets a suppression window.
/// </summary>
public sealed class ProviderAutoPauseService(IServiceScopeFactory scopeFactory, AutoPauseOptions options) : BackgroundService
{
    private const string Category = "AutoPause";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Enabled)
        {
            DashboardLog.LogOutput(DFLogLevel.INFO, Category, "Provider auto-pause is disabled");
            return;
        }

        var interval = TimeSpan.FromSeconds(Math.Max(1, options.IntervalSeconds));
        using var timer = new PeriodicTimer(interval);
        try
        {
            do
            {
                try
                {
                    using var scope = scopeFactory.CreateScope();
                    var usage = scope.ServiceProvider.GetRequiredService<IUsageService>();
                    var providers = scope.ServiceProvider.GetRequiredService<ILlmProviderRepository>();
                    await CheckOnceAsync(usage, providers, DateTime.UtcNow, stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    DashboardLog.LogOutput(DFLogLevel.ERROR, Category, ex.Message);
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException)
        {
        }
    }

    public async Task CheckOnceAsync(IUsageService usage, ILlmProviderRepository providers, DateTime now, CancellationToken ct)
    {
        var all = await usage.GetAsync(ct);
        foreach (var item in all)
        {
            var row = providers.Find(item.Provider);
            if (!IsEligible(row, now))
            {
                continue;
            }

            var meter = item.Meters
                .Where(m => m.Percent.HasValue && m.Basis != "none" && m.Percent.Value >= options.PauseAtPercent)
                .OrderByDescending(m => m.Percent!.Value)
                .FirstOrDefault();
            if (meter is null)
            {
                continue;
            }

            var reason = $"{item.Provider} {Label(meter.Window)} {Math.Round(meter.Percent!.Value, MidpointRounding.AwayFromZero)}%";
            // Re-check right before writing so a manual resume that landed since the first read wins.
            // SetAutoPaused clears the suppression window, so it must not run against a freshly resumed row.
            if (!IsEligible(providers.Find(item.Provider), now))
            {
                continue;
            }

            // Only log a pause when the write actually produced an auto-paused row.
            var updated = providers.SetAutoPaused(item.Provider, reason, meter.ResetsAt);
            if (updated is null || !updated.AutoPaused)
            {
                continue;
            }

            DashboardLog.LogOutput(DFLogLevel.INFO, Category,
                $"Provider '{item.Provider}' auto-paused: {reason}; bar resets {meter.ResetsAt?.ToString("o") ?? "unknown"}");
        }
    }

    private static bool IsEligible(LlmProviderItem? row, DateTime now) =>
        row is not null && !row.Disabled && !row.Paused && !row.AutoPaused
        && !(row.AutoPauseSuppressedUntil.HasValue && row.AutoPauseSuppressedUntil.Value > now);

    private static string Label(string window) => window switch
    {
        UsageMeters.FiveHour => "5-hour",
        UsageMeters.Weekly => "weekly",
        "monthly" => "monthly",
        _ => window,
    };
}
