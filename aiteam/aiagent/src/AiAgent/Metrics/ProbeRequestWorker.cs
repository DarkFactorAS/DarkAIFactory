using AiAgent.Core;
using AiAgent.Runner;
using DFCommonLib.Logger;

namespace AiAgent.Metrics;

/// <summary>
/// Answers "measure now" requests: expires stale ones, claims one atomically, probes the runner and reports the
/// rate limits. Every orchestrator replica runs one; the atomic claim makes sure only one probes per request.
/// </summary>
public sealed class ProbeRequestWorker(
    IProbeRequestRepository repository,
    IRunnerProbeClient probeClient,
    Func<bool> isPaused,
    string instance,
    TimeSpan? interval = null)
{
    private readonly TimeSpan _interval = interval ?? TimeSpan.FromSeconds(5);

    public async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            await TickAsync(ct);
            try
            {
                await Task.Delay(_interval, ct);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    internal async Task TickAsync(CancellationToken ct)
    {
        try
        {
            repository.ExpireStale();
            if (isPaused())
            {
                return;
            }

            if (repository.ClaimNext(instance) is not { } id)
            {
                return;
            }

            var (status, error) = await ProbeAsync(ct);
            repository.Complete(id, status, error);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            AgentLog.LogOutput(DFLogLevel.WARNING, "ProbeRequest", $"Probe request tick failed: {exception.GetType().Name}: {Truncate(exception.Message, 200)}");
        }
    }

    private async Task<(string Status, string? Error)> ProbeAsync(CancellationToken ct)
    {
        try
        {
            var response = await probeClient.ProbeAsync(ct);
            if (response.RateLimits is not { Count: > 0 })
            {
                return ("failed", "No rate-limit data in the reply.");
            }

            LlmRateLimits.Report("claude", response.RateLimits);
            return ("done", null);
        }
        catch (RunnerBusyException)
        {
            return ("busy", "Runner busy.");
        }
        catch (Exception exception) when (!(exception is OperationCanceledException && ct.IsCancellationRequested))
        {
            return ("failed", $"{exception.GetType().Name}: {Truncate(exception.Message, 200)}");
        }
    }

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];
}
