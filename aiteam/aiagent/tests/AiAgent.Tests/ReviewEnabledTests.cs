using AiAgent.Repositories;
using Xunit;

namespace AiAgent.Tests;

public class ReviewEnabledTests
{
    [Theory]
    [InlineData("", true)]
    [InlineData("true", true)]
    [InlineData("abc", true)]
    [InlineData("false", false)]
    [InlineData(" FALSE ", false)]
    public void ParseReviewEnabled_OnlyFalseDisables(string value, bool expected) =>
        Assert.Equal(expected, IntegrationSettingsRepository.ParseReviewEnabled(value));

    private static Dictionary<(string, string), string> Required() => new()
    {
        [("shared", "GitHub.AgentGitHubToken")] = "t",
        [("aiagent", "GitHub.GitHubRepositoryToken")] = "r"
    };

    [Fact]
    public void FromValues_MissingRow_ReviewEnabled()
    {
        var settings = IntegrationSettingsRepository.FromValues("aiagent", Required());
        Assert.True(settings.GitHub.ReviewEnabled);
    }

    [Fact]
    public void FromValues_FalseRow_ReviewDisabled()
    {
        var values = Required();
        values[("shared", "GitHub.ReviewEnabled")] = "false";
        Assert.False(IntegrationSettingsRepository.FromValues("aiagent", values).GitHub.ReviewEnabled);
    }

    [Fact]
    public void CachedReviewEnabled_LoadsOncePerLifetime()
    {
        var calls = 0;
        var cache = new CachedReviewEnabled(() => { calls++; return false; }, TimeSpan.FromMilliseconds(200));
        Assert.False(cache.Get());
        Assert.False(cache.Get());
        Assert.Equal(1, calls);
        Thread.Sleep(300);
        Assert.False(cache.Get());
        Assert.Equal(2, calls);
    }

    [Fact]
    public void CachedReviewEnabled_LoadThrows_ReturnsTrue()
    {
        var calls = 0;
        var cache = new CachedReviewEnabled(() => { calls++; throw new InvalidOperationException("db"); },
            TimeSpan.FromMinutes(1));
        Assert.True(cache.Get());
        Assert.True(cache.Get());
        Assert.Equal(1, calls);
    }
}
