using System.Text.Json;
using System.Text.Json.Nodes;
using AiAgent.Core;

namespace AiAgent.Capabilities.ScrumMaster;

/// <summary>Closes a pull request on GitHub and deletes the branch the agent created for it.</summary>
public interface IPullRequestCleaner
{
    /// <summary>
    /// Closes the pull request when it is open and deletes its head branch when that is safe. Idempotent: an
    /// already closed pull request or an already deleted branch is a success. Returns a one-line description.
    /// </summary>
    Task<string> CloseAndDeleteBranchAsync(string token, AgentPullRequestRecord pullRequest, CancellationToken cancellationToken);
}

/// <summary>GitHub REST implementation of <see cref="IPullRequestCleaner"/>.</summary>
public sealed class GitHubPullRequestCleaner(HttpMessageHandler? handler = null, Uri? apiUrl = null) : IPullRequestCleaner
{
    public async Task<string> CloseAndDeleteBranchAsync(
        string token, AgentPullRequestRecord pullRequest, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            throw new InvalidOperationException("GitHub.GitHubRepositoryToken is not set; cannot close pull requests.");
        }

        var repositoryUrl = new Uri(pullRequest.RepositoryUrl);
        var parts = repositoryUrl.AbsolutePath.Trim('/').Split('/');
        if (parts.Length != 2 || !string.Equals(repositoryUrl.Host, "github.com", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"The stored repository URL \"{repositoryUrl}\" is not in the form https://github.com/owner/repository.");
        }

        var owner = Uri.EscapeDataString(parts[0]);
        var name = Uri.EscapeDataString(parts[1].EndsWith(".git", StringComparison.OrdinalIgnoreCase) ? parts[1][..^4] : parts[1]);
        var repo = $"/repos/{owner}/{name}";
        using var http = handler is null ? new HttpClient() : new HttpClient(handler);
        http.BaseAddress = apiUrl ?? new Uri("https://api.github.com");
        http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        http.DefaultRequestHeaders.UserAgent.ParseAdd("DarkFactor-AiAgent/1.0");

        var number = pullRequest.PullRequestNumber;
        var pr = await SendAsync(http, HttpMethod.Get, $"{repo}/pulls/{number}", null, cancellationToken)
            ?? throw new InvalidOperationException($"Pull request #{number} was not found.");
        if (pr["merged"]?.GetValue<bool>() == true)
        {
            return $"#{number} is merged and was left alone.";
        }

        var actions = new List<string>();
        if (string.Equals(pr["state"]?.GetValue<string>(), "open", StringComparison.OrdinalIgnoreCase))
        {
            await SendAsync(http, HttpMethod.Patch, $"{repo}/pulls/{number}", new JsonObject { ["state"] = "closed" }, cancellationToken);
            actions.Add($"closed #{number}");
        }
        else
        {
            actions.Add($"#{number} was already closed");
        }

        var head = pr["head"]?["ref"]?.GetValue<string>();
        var headRepo = pr["head"]?["repo"]?["full_name"]?.GetValue<string>();
        var baseRepo = pr["base"]?["repo"]?["full_name"]?.GetValue<string>();
        var baseRef = pr["base"]?["ref"]?.GetValue<string>();
        var skip = BranchSkipReason(head, headRepo, baseRepo, baseRef);
        if (skip is null)
        {
            var defaultBranch = (await SendAsync(http, HttpMethod.Get, repo, null, cancellationToken))?["default_branch"]?.GetValue<string>();
            if (string.Equals(defaultBranch, head, StringComparison.Ordinal))
            {
                skip = "it is the default branch";
            }
        }

        if (skip is null)
        {
            var encoded = Uri.EscapeDataString(head!);
            // Other open pull requests that use the branch as base (a parent's integration branch) or as head.
            var dependants = await SendAsync(http, HttpMethod.Get,
                $"{repo}/pulls?state=open&base={encoded}&per_page=5", null, cancellationToken) as JsonArray;
            if (dependants?.Count > 0)
            {
                skip = "other open pull requests are based on it";
            }
            else
            {
                // Page through every open PR with this head so none beyond the first page is missed.
                const int pageSize = 100;
                for (var page = 1; skip is null; page++)
                {
                    var sharing = await SendAsync(http, HttpMethod.Get,
                        $"{repo}/pulls?state=open&head={owner}:{encoded}&per_page={pageSize}&page={page}", null, cancellationToken) as JsonArray;
                    if (sharing is null)
                    {
                        break;
                    }

                    if (sharing.Any(other => other?["number"]?.GetValue<long>() != number))
                    {
                        skip = "another open pull request uses it";
                    }
                    else if (sharing.Count < pageSize)
                    {
                        break;
                    }
                }
            }
        }

        if (skip is null)
        {
            // 404 and 422 "Reference does not exist" (already gone) count as deleted; other failures throw.
            await SendAsync(http, HttpMethod.Delete, $"{repo}/git/refs/heads/{EscapePath(head!)}", null, cancellationToken);
            actions.Add($"deleted branch `{head}`");
        }
        else
        {
            actions.Add($"kept branch `{head}` because {skip}");
        }

        return string.Join(", ", actions) + ".";
    }

    /// <summary>Why the head branch must not be deleted, or null when it may be.</summary>
    internal static string? BranchSkipReason(string? head, string? headRepo, string? baseRepo, string? baseRef)
    {
        if (string.IsNullOrWhiteSpace(head))
        {
            return "its name is unknown";
        }

        if (!string.Equals(headRepo, baseRepo, StringComparison.OrdinalIgnoreCase))
        {
            return "it lives in a fork or the repository is gone";
        }

        return string.Equals(head, baseRef, StringComparison.Ordinal) ? "it is the base branch" : null;
    }

    private static string EscapePath(string value) => string.Join('/', value.Split('/').Select(Uri.EscapeDataString));

    private static async Task<JsonNode?> SendAsync(
        HttpClient http, HttpMethod method, string path, JsonObject? body, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = new StringContent(body.ToJsonString(), System.Text.Encoding.UTF8, "application/json");
        }

        using var response = await http.SendAsync(request, cancellationToken);
        if (method == HttpMethod.Delete)
        {
            if ((int)response.StatusCode == 404)
            {
                return null;
            }

            // GitHub reports a missing ref as 422 "Reference does not exist"; other 422s are real failures.
            if ((int)response.StatusCode == 422)
            {
                var error = await response.Content.ReadAsStringAsync(cancellationToken);
                if (error.Contains("Reference does not exist", StringComparison.OrdinalIgnoreCase))
                {
                    return null;
                }
            }
        }

        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(
                $"GitHub {method} {path} failed with status {(int)response.StatusCode}. " +
                "Verify that GitHub.GitHubRepositoryToken has Pull requests: write and Contents: write permission.");
        }

        var text = await response.Content.ReadAsStringAsync(cancellationToken);
        return string.IsNullOrWhiteSpace(text) ? null : JsonNode.Parse(text);
    }
}
