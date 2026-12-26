using AiDashboard.Agents;
using AiDashboard.Usage;
using Microsoft.Extensions.DependencyInjection;

namespace AiDashboard.Tests;

public sealed class ProviderAutoPauseServiceTests
{
    private static readonly DateTime Now = new(2026, 3, 1, 12, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Resets = new(2026, 3, 5, 0, 0, 0, DateTimeKind.Utc);

    private sealed class FakeUsage(params ProviderUsage[] items) : IUsageService
    {
        public Task<IReadOnlyList<ProviderUsage>> GetAsync(CancellationToken cancellationToken, bool forceRefresh = false) =>
            Task.FromResult<IReadOnlyList<ProviderUsage>>(items);
    }

    private sealed class FakeRepo(params LlmProviderItem[] rows) : ILlmProviderRepository
    {
        public List<(string Provider, string Reason, DateTime? ResetsAt)> Paused { get; } = [];
        public int SetPausedCalls;
        public IReadOnlyList<LlmProviderItem> List() => rows;
        public LlmProviderItem? Find(string provider) => rows.FirstOrDefault(r => r.Provider == provider);
        public LlmProviderItem? SetPaused(string provider, bool paused) { SetPausedCalls++; return null; }
        public LlmProviderItem? SetDisabled(string provider, bool disabled) => null;
        public LlmProviderItem? SetAutoPaused(string provider, string reason, DateTime? resetsAt)
        {
            Paused.Add((provider, reason, resetsAt));
            return null;
        }
        public LlmProviderItem? ResumeAutoPause(string provider, DateTime suppressedUntil) => null;
    }

    private static UsageMeter Meter(string window, double? percent, string basis = "measured") =>
        new(window, percent, basis, null, Resets, true, null, new UsageTokens(0, 0, 0));

    private static ProviderUsage Claude(params UsageMeter[] meters) => new("Claude", meters, null);

    private static LlmProviderItem Row(string name = "Claude", bool paused = false, bool disabled = false,
        bool autoPaused = false, DateTime? suppressedUntil = null) =>
        new(name, paused, disabled, Now, autoPaused, null, null, null, suppressedUntil);

    private static ProviderAutoPauseService Service() =>
        new(new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(), new AutoPauseOptions(true, 90, 60, 1));

    private static async Task<FakeRepo> Run(ProviderUsage usage, LlmProviderItem row)
    {
        var repo = new FakeRepo(row);
        await Service().CheckOnceAsync(new FakeUsage(usage), repo, Now, CancellationToken.None);
        Assert.Equal(0, repo.SetPausedCalls);
        return repo;
    }

    [Fact]
    public async Task WeeklyOverThreshold_Pauses()
    {
        var repo = await Run(Claude(Meter("five_hour", 10), Meter("weekly", 93)), Row());
        Assert.Equal(("Claude", "Claude weekly 93%", (DateTime?)Resets), Assert.Single(repo.Paused));
    }

    [Fact]
    public async Task BelowThreshold_NoPause() =>
        Assert.Empty((await Run(Claude(Meter("weekly", 89.9), Meter("five_hour", 89.9)), Row())).Paused);

    [Fact]
    public async Task NullPercentOrNoneBasis_NoPause()
    {
        Assert.Empty((await Run(Claude(Meter("weekly", null)), Row())).Paused);
        Assert.Empty((await Run(Claude(Meter("weekly", 99, "none")), Row())).Paused);
    }

    [Fact]
    public async Task PausedDisabledOrAutoPaused_NoCall()
    {
        var usage = Claude(Meter("weekly", 99));
        Assert.Empty((await Run(usage, Row(paused: true))).Paused);
        Assert.Empty((await Run(usage, Row(disabled: true))).Paused);
        Assert.Empty((await Run(usage, Row(autoPaused: true))).Paused);
    }

    [Fact]
    public async Task MissingRow_NoCall() =>
        Assert.Empty((await Run(Claude(Meter("weekly", 99)), Row("Other"))).Paused);

    [Fact]
    public async Task Suppression_FutureSkips_PastRepauses()
    {
        var usage = Claude(Meter("weekly", 95));
        Assert.Empty((await Run(usage, Row(suppressedUntil: Now.AddMinutes(5)))).Paused);
        Assert.Single((await Run(usage, Row(suppressedUntil: Now.AddMinutes(-5)))).Paused);
    }

    [Fact]
    public async Task TwoBars_HigherChosen()
    {
        var repo = await Run(Claude(Meter("five_hour", 91), Meter("weekly", 96)), Row());
        Assert.Equal("Claude weekly 96%", Assert.Single(repo.Paused).Reason);
        repo = await Run(Claude(Meter("five_hour", 97.4), Meter("weekly", 92)), Row());
        Assert.Equal("Claude 5-hour 97%", Assert.Single(repo.Paused).Reason);
    }

    [Fact]
    public async Task CopilotMonthly_Pauses_UnlimitedDoesNot()
    {
        var row = Row("Copilot");
        var repo = await Run(new ProviderUsage("Copilot", [Meter("monthly", 95)], null), row);
        Assert.Equal("Copilot monthly 95%", Assert.Single(repo.Paused).Reason);
        repo = await Run(new ProviderUsage("Copilot", [Meter("monthly", 100, "none")], null, "Unlimited premium requests"), row);
        Assert.Empty(repo.Paused);
    }
}
