using System.Net.Http.Json;
using AiAgent.Core;
using AiAgent.Runner;

namespace AiAgent.Tests;

public sealed class RunnerServerTests
{
    [Fact]
    public async Task HealthEndpointReturnsOk()
    {
        await using var app = RunnerServer.Build("http://127.0.0.1:0");
        await app.StartAsync();
        var address = app.Urls.First();
        using var client = new HttpClient();
        var response = await client.GetAsync($"{address}/health");
        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        await app.StopAsync();
    }

    [Fact]
    public void AgentSettingsDefaultPollInterval() => Assert.Equal(30, new AgentSettings().PollIntervalSeconds);

    private const string ProbeOutput = """
        {"type":"rate_limit_event","rate_limit_info":{"unifiedWindows":{"five_hour":{"utilization":0.42,"resetsAt":1765450800},"seven_day":{"utilization":0.1,"resetsAt":1765800000}}}}
        {"type":"result","subtype":"success","is_error":false,"result":"OK","duration_ms":10}
        """;

    private static string NewRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "probe-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    [Fact]
    public async Task ProbeRunsFixedCommandInTemporaryDirectory()
    {
        var root = NewRoot();
        string? file = null, stdin = null, dir = null;
        IReadOnlyList<string>? args = null;
        var existedDuringRun = false;
        await using var app = RunnerServer.Build("http://127.0.0.1:0", root, 1, (f, a, d, _, i, _) =>
        {
            file = f; args = a; dir = d; stdin = i;
            existedDuringRun = Directory.Exists(d);
            return Task.FromResult(new ProcessResult(0, ProbeOutput, ""));
        });
        await app.StartAsync();
        using var client = new HttpClient();
        var response = await client.PostAsync($"{app.Urls.First()}/probe", null);
        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<RunnerResponse>();
        Assert.Equal("claude", file);
        Assert.Equal(RunnerPolicy.BuildClaudeProbeArguments(), args);
        Assert.Contains("haiku", args!);
        Assert.DoesNotContain("bypassPermissions", args!);
        Assert.Equal("Reply OK", stdin);
        Assert.StartsWith(root, dir);
        Assert.True(existedDuringRun);
        Assert.False(Directory.Exists(dir));
        Assert.Equal(["five_hour", "weekly"], body!.RateLimits!.Select(l => l.Window));
        Assert.Equal(0.42, body.RateLimits![0].Utilization, 3);
    }

    [Fact]
    public async Task ProbeIgnoresRequestBody()
    {
        var root = NewRoot();
        IReadOnlyList<string>? args = null;
        string? stdin = null, dir = null;
        await using var app = RunnerServer.Build("http://127.0.0.1:0", root, 1, (_, a, d, _, i, _) =>
        {
            args = a; dir = d; stdin = i;
            return Task.FromResult(new ProcessResult(0, ProbeOutput, ""));
        });
        await app.StartAsync();
        using var client = new HttpClient();
        var content = new StringContent(
            "{\"prompt\":\"evil\",\"model\":\"opus\",\"workspace\":\"/etc\"}", System.Text.Encoding.UTF8, "application/json");
        var response = await client.PostAsync($"{app.Urls.First()}/probe", content);
        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(RunnerPolicy.BuildClaudeProbeArguments(), args);
        Assert.Equal("Reply OK", stdin);
        Assert.StartsWith(root, dir);
    }

    [Fact]
    public async Task ProbeReturns429WhenNoSlotIsFree()
    {
        var root = NewRoot();
        var gate = new TaskCompletionSource();
        await using var app = RunnerServer.Build("http://127.0.0.1:0", root, 1, async (_, _, _, _, _, _) =>
        {
            await gate.Task;
            return new ProcessResult(0, ProbeOutput, "");
        });
        await app.StartAsync();
        using var client = new HttpClient();
        var first = client.PostAsync($"{app.Urls.First()}/probe", null);
        await Task.Delay(300);
        var second = await client.PostAsync($"{app.Urls.First()}/probe", null);
        Assert.Equal(System.Net.HttpStatusCode.TooManyRequests, second.StatusCode);
        gate.SetResult();
        Assert.Equal(System.Net.HttpStatusCode.OK, (await first).StatusCode);
    }

    [Fact]
    public async Task ProbeWithErrorResultStillReturnsRateLimits()
    {
        const string output = """
            {"type":"rate_limit_event","rate_limit_info":{"unifiedWindows":{"five_hour":{"utilization":1.0,"resetsAt":1765450800}}}}
            {"type":"result","subtype":"success","is_error":true,"result":"limit reached","duration_ms":5}
            """;
        await using var app = RunnerServer.Build("http://127.0.0.1:0", NewRoot(), 1,
            (_, _, _, _, _, _) => Task.FromResult(new ProcessResult(1, output, "secret stderr")));
        await app.StartAsync();
        using var client = new HttpClient();
        var response = await client.PostAsync($"{app.Urls.First()}/probe", null);
        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<RunnerResponse>();
        Assert.Equal(1, body!.ExitCode);
        Assert.Equal("five_hour", Assert.Single(body.RateLimits!).Window);
    }

    [Fact]
    public async Task ProbeFailureDoesNotLeakDetails()
    {
        await using var app = RunnerServer.Build("http://127.0.0.1:0", NewRoot(), 1,
            (_, _, _, _, _, _) => throw new InvalidOperationException("secret"));
        await app.StartAsync();
        using var client = new HttpClient();
        var response = await client.PostAsync($"{app.Urls.First()}/probe", null);
        Assert.Equal(System.Net.HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.DoesNotContain("secret", await response.Content.ReadAsStringAsync());
    }
}
