using System.Security.Cryptography;
using System.Text;
using AiAgent.GitHub;

namespace AiAgent.Tests;

public sealed class GitRunnerTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "gitrunner-test-" + Guid.NewGuid().ToString("N"));
    private string MetadataRoot => Path.Combine(root, "meta");
    private string Work => Path.Combine(root, "work");

    public GitRunnerTests()
    {
        Directory.CreateDirectory(Work);
    }

    public void Dispose()
    {
        try { Directory.Delete(root, recursive: true); } catch (IOException) { }
    }

    private string MetadataFor(string checkout)
    {
        var normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(checkout));
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)))[..32].ToLowerInvariant();
        return Path.Combine(MetadataRoot, hash);
    }

    private async Task<GitRunner> RunnerWithMetadataAsync()
    {
        var runner = new GitRunner("secret", MetadataRoot);
        Directory.CreateDirectory(MetadataFor(Work));
        // Initialise the trusted metadata directory the same way a clone would leave it (no remotes involved).
        var init = new System.Diagnostics.ProcessStartInfo("git") { RedirectStandardError = true, RedirectStandardOutput = true };
        init.ArgumentList.Add("init");
        init.ArgumentList.Add("--quiet");
        init.ArgumentList.Add("--bare");
        init.ArgumentList.Add(MetadataFor(Work));
        using var process = System.Diagnostics.Process.Start(init)!;
        await process.WaitForExitAsync();
        Assert.Equal(0, process.ExitCode);
        return runner;
    }

    [Fact]
    public async Task ThrowsWhenNoTrustedMetadataExists()
    {
        var runner = new GitRunner("secret", MetadataRoot);
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            runner.RunAsync(Work, ["status"], false, CancellationToken.None));
        Assert.Contains("No trusted Git metadata", exception.Message);
    }

    [Fact]
    public async Task RunsGitAgainstTheTrustedMetadata()
    {
        var runner = await RunnerWithMetadataAsync();
        var result = await runner.RunAsync(Work, ["rev-parse", "--is-inside-work-tree"], true, CancellationToken.None);
        Assert.Equal(0, result.ExitCode);
        Assert.Equal("true", result.StandardOutput.Trim());
    }

    [Fact]
    public async Task FailingCommandThrowsWithDetails()
    {
        var runner = await RunnerWithMetadataAsync();
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            runner.RunAsync(Work, ["rev-parse", "--verify", "refs/heads/missing"], false, CancellationToken.None));
        Assert.Contains("Git rev-parse failed", exception.Message);
    }

    [Fact]
    public async Task ExitCodeOneIsReturnedWhenAllowed()
    {
        var runner = await RunnerWithMetadataAsync();
        await File.WriteAllTextAsync(Path.Combine(Work, "a.txt"), "a");
        await File.WriteAllTextAsync(Path.Combine(Work, "b.txt"), "b");
        var result = await runner.RunAsync(
            Work, ["diff", "--no-index", "--quiet", "a.txt", "b.txt"], false, CancellationToken.None,
            allowExitCodeOne: true);
        Assert.Equal(1, result.ExitCode);
    }

    [Fact]
    public async Task CloneUsesSeparateMetadataAndReplacesStaleDirectory()
    {
        var runner = new GitRunner("secret", MetadataRoot);
        var target = Path.Combine(Work, "checkout");
        Directory.CreateDirectory(MetadataFor(target));
        await File.WriteAllTextAsync(Path.Combine(MetadataFor(target), "stale"), "x");

        // The file protocol is not allowed, so the clone fails without any network access.
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            runner.RunAsync(Work, ["clone", "--quiet", "--", Path.Combine(root, "nothing"), target], true,
                CancellationToken.None));
        Assert.False(File.Exists(Path.Combine(MetadataFor(target), "stale")));
    }
}
