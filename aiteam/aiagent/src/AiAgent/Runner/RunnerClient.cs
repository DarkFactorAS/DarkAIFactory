using System.Net;
using System.Net.Http.Json;

namespace AiAgent.Runner;

/// <summary>Orchestrator-side client for the runner container.</summary>
public interface IRunnerClient
{
    Task<RunnerResponse> RunAsync(RunnerRequest request, CancellationToken cancellationToken);
}

/// <summary>Measures the provider rate limits through the runner's <c>POST /probe</c>.</summary>
public interface IRunnerProbeClient
{
    Task<RunnerResponse> ProbeAsync(CancellationToken ct);
}

public sealed class RunnerClient : IRunnerClient, IRunnerProbeClient, IDisposable
{
    private readonly HttpClient _httpClient;

    public RunnerClient(Uri? runnerUrl = null, HttpMessageHandler? handler = null)
    {
        _httpClient = handler is null ? new HttpClient() : new HttpClient(handler);
        _httpClient.BaseAddress = runnerUrl ?? new Uri(
            Environment.GetEnvironmentVariable("AIAGENT_RUNNER_URL") ?? "http://aiagent-runner:8080");
        _httpClient.Timeout = Timeout.InfiniteTimeSpan;
    }

    public async Task<RunnerResponse> RunAsync(RunnerRequest request, CancellationToken cancellationToken)
    {
        using var response = await _httpClient.PostAsJsonAsync("/run", request, cancellationToken);
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            throw new RunnerBusyException("The runner has no free job slot; retry in the next cycle.");
        }

        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            throw new InvalidOperationException(
                $"The runner returned status {(int)response.StatusCode}. " +
                (body.Length <= 2_000 ? body : body[..2_000] + "..."));
        }

        var result = await response.Content.ReadFromJsonAsync<RunnerResponse>(cancellationToken: cancellationToken)
            ?? throw new InvalidOperationException("The runner returned no response.");
        // Every LLM call adds its usage to the agent run of the current async flow (no-op outside a run).
        AiAgent.Metrics.AgentRunRecorder.AddUsageToCurrent(result);
        // Quota utilization reported by the provider feeds the dashboard's usage panel.
        AiAgent.Metrics.LlmRateLimits.Report(request.Provider, result.RateLimits);
        return result;
    }

    /// <summary>Calls <c>POST /probe</c> with a 90 s timeout. The caller reports the result; nothing is recorded here.</summary>
    public async Task<RunnerResponse> ProbeAsync(CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        using var content = new ByteArrayContent([]);
        using var response = await _httpClient.PostAsync("/probe", content, timeout.Token);
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
        {
            throw new RunnerBusyException("The runner has no free job slot.");
        }

        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"The runner returned status {(int)response.StatusCode}.");
        }

        return await response.Content.ReadFromJsonAsync<RunnerResponse>(cancellationToken: timeout.Token)
            ?? throw new InvalidOperationException("The runner returned no response.");
    }

    public async Task<bool> IsHealthyAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var response = await _httpClient.GetAsync("/health", cancellationToken);
            return response.IsSuccessStatusCode;
        }
        catch (HttpRequestException)
        {
            return false;
        }
    }

    public void Dispose() => _httpClient.Dispose();
}
