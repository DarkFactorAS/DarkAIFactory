using AiDashboard.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AiDashboard.Tests;

/// <summary>
/// DashboardSettingsEndpoints.Map infers every endpoint's parameters at startup, so each store interface must be
/// registered even when a test exercises only one endpoint. Registers no-op stores for any that are missing.
/// </summary>
internal static class NoopSettingsStores
{
    public static IServiceCollection AddMissingNoopStores(this IServiceCollection services)
    {
        services.TryAddSingleton<IAiLabelsStore>(new Labels());
        services.TryAddSingleton<IStatusOrderStore>(new StatusOrder());
        services.TryAddSingleton<IActiveStatusesStore>(new ActiveStatuses());
        services.TryAddSingleton<ICardLabelsStore>(new CardLabels());
        services.TryAddSingleton<ITeamNameStore>(new TeamName());
        services.TryAddSingleton<IWaitingAlertMinutesStore>(new Minutes());
        services.TryAddSingleton<IStuckTaskMinutesStore>(new StuckMinutes());
        services.TryAddSingleton<ICopilotReviewTimeoutMinutesStore>(new CopilotTimeout());
        services.TryAddSingleton<ISpeechLanguageStore>(new SpeechLanguage());
        return services;
    }

    private sealed class Labels : IAiLabelsStore { public void Save(IReadOnlyList<string> labels) { } }
    private sealed class StatusOrder : IStatusOrderStore { public void Save(IReadOnlyList<string> statuses) { } }
    private sealed class ActiveStatuses : IActiveStatusesStore { public void Save(IReadOnlyList<string> statuses) { } }
    private sealed class CardLabels : ICardLabelsStore { public void Save(IReadOnlyList<string> labels) { } }
    private sealed class TeamName : ITeamNameStore { public void Save(string teamName) { } }
    private sealed class Minutes : IWaitingAlertMinutesStore { public void Save(int minutes) { } }
    private sealed class SpeechLanguage : ISpeechLanguageStore { public void Save(string language) { } }
    private sealed class CopilotTimeout : ICopilotReviewTimeoutMinutesStore { public void Save(int minutes) { } }
    private sealed class StuckMinutes : IStuckTaskMinutesStore { public void Save(int minutes) { } }
}
