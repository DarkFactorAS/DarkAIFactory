using AiDashboard.Agents;
using AiDashboard.Usage;
using Microsoft.AspNetCore.Http;

namespace AiDashboard.Tests;

public sealed class UsageTests
{
    private static readonly DateTime Now = new(2026, 12, 11, 12, 30, 0, DateTimeKind.Utc);

    private static UsageEntry Run(TimeSpan age, long input = 1000, long output = 0) =>
        new(Now - age, input, output, 0, 0);

    [Fact]
    public void FiveHourBlock_StartsAtTheHourOfFirstActivity()
    {
        var entries = new[] { Run(TimeSpan.FromHours(2)), Run(TimeSpan.FromMinutes(10)) };
        var meter = UsageMeters.Estimate(UsageMeters.FiveHour, Now, entries, null, null);

        Assert.Equal("none", meter.Basis);
        Assert.Null(meter.Percent);
        Assert.Equal(new DateTime(2026, 12, 11, 10, 0, 0, DateTimeKind.Utc), meter.WindowStart);
        Assert.Equal(new DateTime(2026, 12, 11, 15, 0, 0, DateTimeKind.Utc), meter.ResetsAt);
        Assert.Equal(2, meter.Tokens.Calls);
    }

    [Fact]
    public void FreshMeasurement_IsShownAsMeasured()
    {
        var measured = new MeasuredWindow(UsageMeters.FiveHour, 0.4, Now.AddHours(2), Now.AddMinutes(-1));
        var meter = UsageMeters.Estimate(UsageMeters.FiveHour, Now, [Run(TimeSpan.FromHours(1))], measured, 10_000);

        Assert.Equal("measured", meter.Basis);
        Assert.Equal(40, meter.Percent!.Value, 3);
        Assert.True(meter.ResetKnown);
    }

    [Fact]
    public void UsageSinceMeasurement_IsAddedFromBudget()
    {
        var measured = new MeasuredWindow(UsageMeters.FiveHour, 0.4, Now.AddHours(2), Now.AddMinutes(-30));
        var entries = new[] { Run(TimeSpan.FromMinutes(5), input: 1000) };
        var meter = UsageMeters.Estimate(UsageMeters.FiveHour, Now, entries, measured, 10_000);

        Assert.Equal("estimate", meter.Basis);
        Assert.Equal(50, meter.Percent!.Value, 3);
    }

    [Fact]
    public void WeeklyReset_RollsForwardByWeeks()
    {
        var measured = new MeasuredWindow(UsageMeters.Weekly, 0.2, Now.AddDays(-1), Now.AddDays(-2));
        var meter = UsageMeters.Estimate(UsageMeters.Weekly, Now, [], measured, null);

        Assert.Equal(Now.AddDays(6), meter.ResetsAt);
        Assert.Equal("none", meter.Basis);
    }

    [Fact]
    public void Calibrate_DerivesBudgetAndSmooths()
    {
        var entries = new[] { Run(TimeSpan.FromHours(1), input: 2000) };
        var measured = new MeasuredWindow(UsageMeters.FiveHour, 0.2, Now.AddHours(3), Now);

        Assert.Equal(10_000, UsageMeters.Calibrate(entries, measured, null)!.Value, 3);
        Assert.Equal(0.7 * 20_000 + 0.3 * 10_000, UsageMeters.Calibrate(entries, measured, 20_000)!.Value, 3);
        Assert.Equal(5, UsageMeters.Calibrate(entries, measured with { Utilization = 0.01 }, 5));
    }

    [Fact]
    public void CopilotQuota_ParsesPremiumInteractions()
    {
        const string json = """
            {"quota_reset_date":"2027-01-01","quota_snapshots":{"premium_interactions":
              {"entitlement":300,"remaining":225,"percent_remaining":75.0,"unlimited":false}}}
            """;
        var quota = CopilotQuotaSource.Parse(json, Now)!;

        Assert.Equal(25, quota.PercentUsed!.Value, 3);
        Assert.Equal(new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc), quota.ResetsAt);

        var usage = UsageEndpoints.CopilotUsage([Run(TimeSpan.FromDays(1))], quota, Now);
        var meter = Assert.Single(usage.Meters);
        Assert.Equal("measured", meter.Basis);
        Assert.Equal(75, meter.Used);
        Assert.Equal(300, meter.Entitlement);
        Assert.Equal(1, meter.Tokens.Calls);
    }

    [Fact]
    public void CopilotWithoutQuota_ShowsRunsThisMonth()
    {
        var usage = UsageEndpoints.CopilotUsage([Run(TimeSpan.FromDays(1)), Run(TimeSpan.FromDays(20))], null, Now);
        var meter = Assert.Single(usage.Meters);

        Assert.Equal("none", meter.Basis);
        Assert.Equal(1, meter.Tokens.Calls);
        Assert.NotNull(usage.Note);
    }

    [Fact]
    public void CopilotWindow_IsTheCalendarMonth()
    {
        var quota = new CopilotQuota(false, 300, 150, 50, null, Now);
        var meter = Assert.Single(UsageEndpoints.CopilotUsage([], quota, Now).Meters);

        Assert.Equal(new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc), meter.WindowStart);
        Assert.Equal(new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc), meter.ResetsAt);
        Assert.True(meter.ResetKnown);
    }

    [Fact]
    public void CopilotQuota_MissingSnapshot_IsNull() =>
        Assert.Null(CopilotQuotaSource.Parse("{\"login\":\"x\"}", Now));

    private sealed class FakeUsage : ILlmUsageRepository
    {
        public IReadOnlyList<UsageEntry> ListRuns(string provider, DateTime since) => [];
        public IReadOnlyList<StoredRateLimit> ListRateLimits(string provider) => [];
        public void SaveBudget(string provider, string window, double budget, DateTime calibratedAt) { }
    }

    private sealed class FakeQuota : ICopilotQuotaSource
    {
        public int Calls;

        public Task<CopilotQuota?> GetAsync(CancellationToken cancellationToken, bool forceRefresh = false)
        {
            Calls++;
            return Task.FromResult<CopilotQuota?>(null);
        }
    }

    private sealed class FakeProviders(params string[] disabled) : ILlmProviderRepository
    {
        public IReadOnlyList<LlmProviderItem> List() =>
            [new("claude", false, disabled.Contains("claude"), Now), new("copilot", false, disabled.Contains("copilot"), Now)];

        public LlmProviderItem? Find(string provider) => null;
        public LlmProviderItem? SetPaused(string provider, bool paused) => null;
        public LlmProviderItem? SetDisabled(string provider, bool disabled) => null;
        public LlmProviderItem? SetAutoPaused(string provider, string reason, DateTime? resetsAt) => null;
        public LlmProviderItem? ResumeAutoPause(string provider, DateTime suppressedUntil) => null;
    }

    private static async Task<(string[] Names, FakeQuota Quota)> Call(params string[] disabled)
    {
        var quota = new FakeQuota();
        var result = await UsageEndpoints.HandleAsync(new UsageService(new FakeUsage(), quota, new FakeProviders(disabled)), CancellationToken.None);
        var value = Assert.IsAssignableFrom<IValueHttpResult>(result).Value;
        return (Assert.IsType<ProviderUsage[]>(value).Select(p => p.Provider).ToArray(), quota);
    }

    [Fact]
    public async Task UsageService_LeavesOutDisabledProviders()
    {
        var quota = new FakeQuota();
        var service = new UsageService(new FakeUsage(), quota, new FakeProviders("copilot"));
        var result = await service.GetAsync(CancellationToken.None);
        Assert.Equal(["Claude"], result.Select(p => p.Provider).ToArray());
        Assert.Equal(0, quota.Calls);
    }

    private sealed class StateProviders : ILlmProviderRepository
    {
        public static readonly DateTime Resets = new(2026, 3, 3, 0, 0, 0, DateTimeKind.Utc);
        public IReadOnlyList<LlmProviderItem> List() =>
            [new("claude", true, false, Now, true, "five_hour at 91%", Now, Resets, null)];
        public LlmProviderItem? Find(string provider) => null;
        public LlmProviderItem? SetPaused(string provider, bool paused) => null;
        public LlmProviderItem? SetDisabled(string provider, bool disabled) => null;
        public LlmProviderItem? SetAutoPaused(string provider, string reason, DateTime? resetsAt) => null;
        public LlmProviderItem? ResumeAutoPause(string provider, DateTime suppressedUntil) => null;
    }

    [Fact]
    public async Task UsageService_FillsPauseState_MissingRowIsFalse()
    {
        var result = await new UsageService(new FakeUsage(), new FakeQuota(), new StateProviders()).GetAsync(CancellationToken.None);
        var claude = result.Single(p => p.Provider == "Claude");
        Assert.True(claude.Paused);
        Assert.True(claude.AutoPaused);
        Assert.Equal("five_hour at 91%", claude.AutoPauseReason);
        Assert.Equal(StateProviders.Resets, claude.AutoPauseResetsAt);
        var copilot = result.Single(p => p.Provider == "Copilot");
        Assert.False(copilot.Paused);
        Assert.False(copilot.AutoPaused);
        Assert.Null(copilot.AutoPauseReason);
        Assert.Null(copilot.AutoPauseResetsAt);
    }

    [Fact]
    public async Task Usage_NoneDisabled_ReturnsBoth()
    {
        var (names, quota) = await Call();
        Assert.Equal(["Claude", "Copilot"], names);
        Assert.Equal(1, quota.Calls);
    }

    [Fact]
    public async Task Usage_CopilotDisabled_OnlyClaudeAndQuotaNotFetched()
    {
        var (names, quota) = await Call("copilot");
        Assert.Equal(["Claude"], names);
        Assert.Equal(0, quota.Calls);
    }

    [Fact]
    public async Task Usage_ClaudeDisabled_OnlyCopilot()
    {
        var (names, _) = await Call("claude");
        Assert.Equal(["Copilot"], names);
    }

    [Fact]
    public async Task Usage_BothDisabled_Empty()
    {
        var (names, quota) = await Call("claude", "copilot");
        Assert.Empty(names);
        Assert.Equal(0, quota.Calls);
    }
}
