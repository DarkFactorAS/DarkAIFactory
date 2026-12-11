using AiAgent.Runner;

namespace AiAgent.Tests;

public sealed class RateLimitParsingTests
{
    private static readonly DateTime Now = new(2026, 12, 11, 10, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void UnifiedWindows_AreMappedToFiveHourAndWeekly()
    {
        const string stdout = """
            {"type":"system","subtype":"init"}
            {"type":"rate_limit_event","rate_limit_info":{"unifiedWindows":{"five_hour":{"utilization":0.42,"resetsAt":1765450800},"seven_day":{"utilization":0.1,"resetsAt":1765800000}}}}
            {"type":"result","result":"ok"}
            """;
        var limits = RunnerPolicy.ParseClaudeRateLimits(stdout, Now)!;

        Assert.Equal(["five_hour", "weekly"], limits.Select(l => l.Window));
        Assert.Equal(0.42, limits[0].Utilization, 3);
        Assert.Equal(DateTime.UnixEpoch.AddSeconds(1765450800), limits[0].ResetsAt);
        Assert.Equal(Now, limits[1].MeasuredAt);
    }

    [Fact]
    public void FlatShape_LatestValueWins()
    {
        const string stdout = """
            {"type":"rate_limit_event","rate_limit_info":{"rateLimitType":"five_hour","utilization":0.2,"resetsAt":1765450800}}
            {"type":"rate_limit_event","rate_limit_info":{"rateLimitType":"five_hour","utilization":0.3,"resetsAt":1765450800}}
            {"type":"rate_limit_event","rate_limit_info":{"rateLimitType":"overage","utilization":0.9}}
            """;
        var limit = Assert.Single(RunnerPolicy.ParseClaudeRateLimits(stdout, Now)!);
        Assert.Equal("five_hour", limit.Window);
        Assert.Equal(0.3, limit.Utilization, 3);
    }

    [Fact]
    public void NoEvents_ReturnsNull() =>
        Assert.Null(RunnerPolicy.ParseClaudeRateLimits("{\"type\":\"result\"}\nnot json rate_limit_event", Now));
}
