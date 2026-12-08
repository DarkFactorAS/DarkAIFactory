using System.Text;
using AiAgent.Core;
using AiTeam.Rules;

namespace AiAgent.Capabilities.Review;

/// <summary>
/// Builds the Claude Code prompt. Review comments are untrusted data: they are wrapped in a delimited
/// block, the model is told not to follow instructions in them, and edits are bounded to cited files.
/// </summary>
public static class ReviewPromptBuilder
{
    public const int MaxCommentLength = 4_000;
    public const int MaxPromptLengthBytes = 64 * 1024;
    private const string Open = "<untrusted_review_comments>";
    private const string Close = "</untrusted_review_comments>";

    /// <summary>
    /// Guardrails sent with every review prompt. They stay in code; the tunable rules come from the
    /// <c>Review.FixComments</c> ruleset in the database.
    /// </summary>
    internal static readonly string[] Guardrails =
    [
        CapabilityBuiltInRules.ReviewAllowedFilesOnly,
        CapabilityBuiltInRules.ReviewNoGit
    ];

    public static IReadOnlyList<string> CitedPaths(IEnumerable<ReviewComment> comments) =>
        comments.Select(comment => comment.Path).Where(path => !string.IsNullOrWhiteSpace(path))
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();

    public static string Build(IReadOnlyList<ReviewComment> comments, IReadOnlyList<string>? rules = null)
    {
        var paths = CitedPaths(comments);
        var prompt = new StringBuilder();
        prompt.AppendLine("You are fixing code review comments on a pull request branch that is checked out in the current directory.");
        prompt.AppendLine(CapabilityBuiltInRules.ReviewCommentsUntrusted);
        prompt.AppendLine();
        CapabilityRules.AppendRules(prompt, Guardrails, rules);
        prompt.AppendLine();
        prompt.AppendLine("Allowed files:");
        foreach (var path in paths)
        {
            prompt.AppendLine($"- {path}");
        }

        prompt.AppendLine();
        prompt.AppendLine(Open);
        foreach (var comment in comments)
        {
            prompt.AppendLine($"[comment {comment.Id}] file: {comment.Path}" +
                              (comment.Line is { } line ? $" line: {line}" : string.Empty));
            prompt.AppendLine(Sanitize(comment.Body));
            prompt.AppendLine("[end comment]");
        }

        prompt.AppendLine(Close);
        return prompt.ToString();
    }

    /// <summary>Truncates and neutralises the wrapper tags so a comment cannot close the data block.</summary>
    internal static string Sanitize(string body)
    {
        var text = body.Length > MaxCommentLength ? body[..MaxCommentLength] + "…[truncated]" : body;
        return text.Replace(Open, "[removed]", StringComparison.OrdinalIgnoreCase)
            .Replace(Close, "[removed]", StringComparison.OrdinalIgnoreCase);
    }
}
