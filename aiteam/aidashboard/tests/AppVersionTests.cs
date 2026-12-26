using AiTeam.Tasks;
using Xunit;

namespace AiDashboard.Tests;

public class AppVersionTests
{
    [Theory]
    [InlineData("abc1234", null, "abc1234")]
    [InlineData("abc1234+deadbeef", null, "abc1234")]
    [InlineData("1.0.0", "def5678", "def5678")]
    [InlineData(null, "def5678", "def5678")]
    [InlineData(null, "def5678+x", "def5678")]
    [InlineData(null, null, "dev")]
    [InlineData("", "", "dev")]
    [InlineData("1.0.0", "dev", "dev")]
    [InlineData("abc12345", null, "dev")]
    [InlineData("ABC1234", null, "dev")]
    public void ResolvesValue(string? assembly, string? env, string expected)
    {
        var version = new AppVersion(assembly, env);
        Assert.Equal(expected, version.Value);
        Assert.Equal(expected, version.ToString());
    }

    [Fact]
    public void CurrentIsStable() => Assert.Same(AppVersion.Current, AppVersion.Current);
}
