using AiDashboard.Agents;

namespace AiDashboard.Tasks;

public sealed record TaskPullRequestDto(
    long PrNumber, string? PrUrl, string? RepositoryUrl, string RepositoryName, string? MergeCommitSha,
    string? CommitUrl, string State);

/// <summary>Maps stored pull request rows to links. Only github.com links are ever produced.</summary>
public static class TaskPullRequestLinks
{
    public static TaskPullRequestDto ToDto(TaskPullRequestRow row)
    {
        if (ParseGitHub(row.RepositoryUrl) is not var (owner, repo))
        {
            return new TaskPullRequestDto(row.PrNumber, null, null, row.RepositoryUrl, null, null, row.State);
        }

        var repositoryUrl = $"https://github.com/{owner}/{repo}";
        var prUrl = row.PrUrl is not null &&
            row.PrUrl.StartsWith(repositoryUrl + "/pull/", StringComparison.OrdinalIgnoreCase)
            ? row.PrUrl
            : null;

        string? sha = null;
        string? commitUrl = null;
        if (row.State == "Merged" && row.MergeBaseRef == "main" && IsSha(row.MergeCommitSha))
        {
            sha = row.MergeCommitSha!.ToLowerInvariant();
            commitUrl = repositoryUrl + "/commit/" + sha;
        }

        return new TaskPullRequestDto(row.PrNumber, prUrl, repositoryUrl, $"{owner}/{repo}", sha, commitUrl, row.State);
    }

    private static (string Owner, string Repo)? ParseGitHub(string? raw)
    {
        var url = raw?.Trim() ?? string.Empty;
        if (url.EndsWith('/'))
        {
            url = url[..^1];
        }

        if (url.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
        {
            url = url[..^4];
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps ||
            !string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase) ||
            !uri.IsDefaultPort || !string.IsNullOrEmpty(uri.UserInfo) ||
            !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
        {
            return null;
        }

        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.None).Skip(1).ToArray();
        return segments.Length == 2 && segments.All(s => s.Length > 0)
            ? (segments[0], segments[1])
            : null;
    }

    private static bool IsSha(string? value) =>
        value is { Length: 40 } && value.All(Uri.IsHexDigit);
}
