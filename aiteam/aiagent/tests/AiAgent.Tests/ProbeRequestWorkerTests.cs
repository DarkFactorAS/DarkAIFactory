using System.Net;
using System.Text;
using AiAgent.Metrics;
using AiAgent.Runner;

namespace AiAgent.Tests;

[Collection("LlmRateLimits")]
public sealed class ProbeRequestWorkerTests : IDisposable
{
    private readonly ILlmRateLimitRepository? _previous = LlmRateLimits.Repository;
    private readonly FakeRateLimits _limits = new();

    public ProbeRequestWorkerTests() => LlmRateLimits.Repository = _limits;

    public void Dispose() => LlmRateLimits.Repository = _previous;

    private static readonly RunnerRateLimit Limit = new("five_hour", 0.4, null, DateTime.UtcNow);

    private static RunnerResponse Reply(params RunnerRateLimit[] limits) => new(0, "OK", null, null, 0, limits);

    [Fact]
    public async Task TwoWorkersOnOneRow_OnlyOneProbes()
    {
        var repo = new FakeRepo();
        repo.Rows[1] = "pending";
        var client = new FakeProbe(() => Reply(Limit));
        var a = new ProbeRequestWorker(repo, client, () => false, "a");
        var b = new ProbeRequestWorker(repo, client, () => false, "b");
        await Task.WhenAll(Task.Run(() => a.TickAsync(default)), Task.Run(() => b.TickAsync(default)));
        Assert.Equal(1, client.Calls);
        Assert.Equal("done", repo.Rows[1]);
    }

    [Fact]
    public async Task Success_SavesLimitsUnderClaude()
    {
        var repo = new FakeRepo();
        repo.Rows[1] = "pending";
        await new ProbeRequestWorker(repo, new FakeProbe(() => Reply(Limit)), () => false, "a").TickAsync(default);
        Assert.Equal("claude", _limits.Provider);
        Assert.Single(_limits.Saved!);
        Assert.Equal("done", repo.Rows[1]);
        Assert.Null(repo.Errors[1]);
    }

    [Fact]
    public async Task Busy_SetsBusy()
    {
        var repo = new FakeRepo();
        repo.Rows[1] = "pending";
        await new ProbeRequestWorker(repo, new FakeProbe(() => throw new RunnerBusyException("x")), () => false, "a").TickAsync(default);
        Assert.Equal("busy", repo.Rows[1]);
    }

    [Fact]
    public async Task OtherException_SetsFailedWithShortError()
    {
        var repo = new FakeRepo();
        repo.Rows[1] = "pending";
        await new ProbeRequestWorker(repo, new FakeProbe(() => throw new InvalidOperationException(new string('x', 500))), () => false, "a").TickAsync(default);
        Assert.Equal("failed", repo.Rows[1]);
        Assert.StartsWith("InvalidOperationException", repo.Errors[1]);
        Assert.True(repo.Errors[1]!.Length < 300);
    }

    [Fact]
    public async Task EmptyRateLimits_SetsFailed()
    {
        var repo = new FakeRepo();
        repo.Rows[1] = "pending";
        await new ProbeRequestWorker(repo, new FakeProbe(() => Reply()), () => false, "a").TickAsync(default);
        Assert.Equal("failed", repo.Rows[1]);
        Assert.Equal("No rate-limit data in the reply.", repo.Errors[1]);
        Assert.Null(_limits.Saved);
    }

    [Fact]
    public async Task Paused_ClaimsNothing()
    {
        var repo = new FakeRepo();
        repo.Rows[1] = "pending";
        var client = new FakeProbe(() => Reply(Limit));
        await new ProbeRequestWorker(repo, client, () => true, "a").TickAsync(default);
        Assert.Equal("pending", repo.Rows[1]);
        Assert.Equal(0, client.Calls);
    }

    [Fact]
    public async Task RepositoryException_DoesNotStopLoop()
    {
        var repo = new FakeRepo { ThrowOnExpire = 2 };
        repo.Rows[1] = "pending";
        var worker = new ProbeRequestWorker(repo, new FakeProbe(() => Reply(Limit)), () => false, "a", TimeSpan.FromMilliseconds(10));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var run = worker.RunAsync(cts.Token);
        while (repo.GetStatus(1) != "done" && !cts.IsCancellationRequested)
        {
            await Task.Delay(10);
        }
        cts.Cancel();
        await run;
        Assert.Equal("done", repo.Rows[1]);
    }

    [Fact]
    public async Task RunnerClient_Probe_429ThrowsBusy_200Deserializes()
    {
        using var busy = new RunnerClient(new Uri("http://runner.invalid"), new StubHandler(HttpStatusCode.TooManyRequests, ""));
        await Assert.ThrowsAsync<RunnerBusyException>(() => busy.ProbeAsync(default));

        using var error = new RunnerClient(new Uri("http://runner.invalid"), new StubHandler(HttpStatusCode.InternalServerError, "secret"));
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => error.ProbeAsync(default));
        Assert.DoesNotContain("secret", ex.Message);

        var json = "{\"exitCode\":0,\"output\":\"OK\",\"usage\":null,\"toolCalls\":null,\"llmDurationMs\":1," +
                   "\"rateLimits\":[{\"window\":\"five_hour\",\"utilization\":0.5,\"resetsAt\":null,\"measuredAt\":\"2026-01-01T00:00:00Z\"}]}";
        var handler = new StubHandler(HttpStatusCode.OK, json);
        using var ok = new RunnerClient(new Uri("http://runner.invalid"), handler);
        var response = await ok.ProbeAsync(default);
        Assert.Equal("/probe", handler.Path);
        Assert.Equal(HttpMethod.Post, handler.Method);
        Assert.Equal("five_hour", Assert.Single(response.RateLimits!).Window);
    }

    private sealed class StubHandler(HttpStatusCode status, string body) : HttpMessageHandler
    {
        public string? Path { get; private set; }
        public HttpMethod? Method { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Path = request.RequestUri!.AbsolutePath;
            Method = request.Method;
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }

    private sealed class FakeRateLimits : ILlmRateLimitRepository
    {
        public string? Provider { get; private set; }
        public IReadOnlyList<RunnerRateLimit>? Saved { get; private set; }

        public void Upsert(string provider, IReadOnlyList<RunnerRateLimit> limits)
        {
            Provider = provider;
            Saved = limits;
        }
    }

    private sealed class FakeProbe(Func<RunnerResponse> reply) : IRunnerProbeClient
    {
        private int _calls;
        public int Calls => _calls;

        public async Task<RunnerResponse> ProbeAsync(CancellationToken ct)
        {
            Interlocked.Increment(ref _calls);
            await Task.Delay(20, ct);
            return reply();
        }
    }

    private sealed class FakeRepo : IProbeRequestRepository
    {
        private readonly object _gate = new();
        public Dictionary<long, string> Rows { get; } = [];
        public Dictionary<long, string?> Errors { get; } = [];
        public int ThrowOnExpire { get; set; }

        public string? GetStatus(long id)
        {
            lock (_gate)
            {
                return Rows.TryGetValue(id, out var status) ? status : null;
            }
        }

        public long? ClaimNext(string instance)
        {
            lock (_gate)
            {
                foreach (var (id, status) in Rows.OrderBy(r => r.Key))
                {
                    if (status == "pending")
                    {
                        Rows[id] = "running";
                        return id;
                    }
                }
                return null;
            }
        }

        public void Complete(long id, string status, string? error)
        {
            lock (_gate)
            {
                if (Rows.TryGetValue(id, out var current) && current == "running")
                {
                    Rows[id] = status;
                    Errors[id] = error;
                }
            }
        }

        public int ExpireStale()
        {
            if (ThrowOnExpire > 0)
            {
                ThrowOnExpire--;
                throw new InvalidOperationException("db down");
            }
            return 0;
        }
    }
}
