using System.Text.Json;
using AiAgent.Core;

namespace AiAgent.Capabilities.ScrumMaster;

public interface IPullRequestMergeChecker
{
    Task<bool> IsMergedAsync(string token, AgentPullRequestRecord pullRequest, CancellationToken cancellationToken);

    Task<PullRequestMergeCommit?> GetMergeCommitAsync(
        string token, AgentPullRequestRecord pullRequest, CancellationToken cancellationToken) =>
        Task.FromResult<PullRequestMergeCommit?>(null);
}

/// <summary>The merge commit SHA and base branch of a pull request.</summary>
public sealed record PullRequestMergeCommit(string? Sha, string? BaseRef);

/// <summary>Asks GitHub whether a pull request has been merged.</summary>
public sealed class GitHubMergeChecker(HttpMessageHandler? handler = null) : IPullRequestMergeChecker
{
    public async Task<bool> IsMergedAsync(
        string token, AgentPullRequestRecord pullRequest, CancellationToken cancellationToken)
    {
        using var document = await GetPullRequestAsync(token, pullRequest, false, cancellationToken);
        return document!.RootElement.TryGetProperty("merged", out var merged) && merged.ValueKind == JsonValueKind.True;
    }

    public async Task<PullRequestMergeCommit?> GetMergeCommitAsync(
        string token, AgentPullRequestRecord pullRequest, CancellationToken cancellationToken)
    {
        using var document = await GetPullRequestAsync(token, pullRequest, true, cancellationToken);
        if (document is null)
        {
            return null;
        }

        var root = document.RootElement;
        string? sha = null;
        if (root.TryGetProperty("merge_commit_sha", out var shaElement) && shaElement.ValueKind == JsonValueKind.String)
        {
            var value = shaElement.GetString();
            if (value is { Length: 40 } && value.All(Uri.IsHexDigit))
            {
                sha = value;
            }
        }

        string? baseRef = null;
        if (root.TryGetProperty("base", out var baseElement) && baseElement.ValueKind == JsonValueKind.Object &&
            baseElement.TryGetProperty("ref", out var refElement) && refElement.ValueKind == JsonValueKind.String)
        {
            baseRef = refElement.GetString();
        }

        return new PullRequestMergeCommit(sha, baseRef);
    }

    private async Task<JsonDocument?> GetPullRequestAsync(
        string token, AgentPullRequestRecord pullRequest, bool notFoundAsNull, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            throw new InvalidOperationException("GitHub.GitHubRepositoryToken is not set; cannot check pull requests.");
        }

        var repositoryUrl = new Uri(pullRequest.RepositoryUrl);
        var parts = repositoryUrl.AbsolutePath.Trim('/').Split('/');
        if (parts.Length != 2 || !string.Equals(repositoryUrl.Host, "github.com", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"The stored repository URL \"{repositoryUrl}\" is not in the form https://github.com/owner/repository.");
        }

        var name = parts[1].EndsWith(".git", StringComparison.OrdinalIgnoreCase) ? parts[1][..^4] : parts[1];
        using var httpClient = handler is null ? new HttpClient() : new HttpClient(handler);
        httpClient.BaseAddress = new Uri("https://api.github.com");
        httpClient.DefaultRequestHeaders.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        httpClient.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("DarkFactor-AiAgent/1.0");
        using var response = await httpClient.GetAsync(
            $"/repos/{Uri.EscapeDataString(parts[0])}/{Uri.EscapeDataString(name)}/pulls/{pullRequest.PullRequestNumber}",
            cancellationToken);
        if (notFoundAsNull && response.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }

        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(
                $"Reading pull request {pullRequest.PullRequestNumber} failed with status {(int)response.StatusCode}. " +
                "Verify that GitHub.GitHubRepositoryToken has the Pull requests: read permission.");
        }

        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
    }
}
