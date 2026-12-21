using AiAgent.Core;
using Xunit;

namespace AiAgent.Tests;

[Collection("LogRedactor")]
public class LogRedactorTests : IDisposable
{
    public LogRedactorTests() => LogRedactor.ResetForTests();

    public void Dispose() => LogRedactor.ResetForTests();

    [Fact]
    public void MasksGitHubToken() =>
        Assert.Equal("before *** after", LogRedactor.Redact("before ghp_abcdefghijklmnopqrstuvwxyz0123 after"));

    [Fact]
    public void MasksGitHubPat() =>
        Assert.Equal("a *** b", LogRedactor.Redact("a github_pat_11ABCDEFG_abcdefghijklmnopqrst b"));

    [Fact]
    public void MasksAnthropicKey() =>
        Assert.Equal("key=*** end", LogRedactor.Redact("key=sk-ant-api03-abcDEF_123-xyz end"));

    [Fact]
    public void MasksBearer() =>
        Assert.Equal("Authorization: Bearer *** done", LogRedactor.Redact("Authorization: bearer x done"));

    [Fact]
    public void MasksUrlCredentials() =>
        Assert.Equal("clone https://***@github.com/o/r.git failed",
            LogRedactor.Redact("clone https://user:tok@github.com/o/r.git failed"));

    [Fact]
    public void MasksLongTokenOnlyUserinfo() =>
        Assert.Equal("clone https://***@github.com/o/r.git ok",
            LogRedactor.Redact("clone https://abcdefghijklmnopqrstuvwx@github.com/o/r.git ok"));

    [Fact]
    public void KeepsShortUserinfoWithoutColon() =>
        Assert.Equal("ssh://git@github.com/o/r", LogRedactor.Redact("ssh://git@github.com/o/r"));

    [Fact]
    public void MasksRegisteredSecret()
    {
        LogRedactor.RegisterSecret("plainSecretValue123");
        Assert.Equal("x *** y", LogRedactor.Redact("x plainSecretValue123 y"));
    }

    [Fact]
    public void IgnoresNullEmptyShortSecrets()
    {
        LogRedactor.RegisterSecret(null);
        LogRedactor.RegisterSecret("");
        LogRedactor.RegisterSecret("   ");
        LogRedactor.RegisterSecret("short");
        Assert.Equal("null  short   ok", LogRedactor.Redact("null  short   ok"));
    }

    [Fact]
    public void LeavesPlainTextUnchanged() =>
        Assert.Equal("nothing to see here", LogRedactor.Redact("nothing to see here"));

    [Fact]
    public void NullReturnsEmpty() => Assert.Equal(string.Empty, LogRedactor.Redact(null));
}
