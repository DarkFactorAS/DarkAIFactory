using System.Text.RegularExpressions;

namespace AiAgent.Core;

/// <summary>
/// Cleans an error message before it is stored for the dashboard (DFAI-268): first line only, tokens, URLs and
/// file paths removed, at most <see cref="MaxLength"/> characters. Stack trace lines are dropped by the first-line rule.
/// </summary>
public static partial class ErrorMessageSanitizer
{
    public const int MaxLength = 300;

    // Any URL is replaced, so credentials in user:pass@host or in a query string never survive.
    [GeneratedRegex(@"[A-Za-z][A-Za-z0-9+.\-]*://\S+")]
    private static partial Regex Url();

    [GeneratedRegex(@"(?i)\b(bearer|basic|token)\s+[A-Za-z0-9._~+/=\-]{8,}")]
    private static partial Regex AuthHeader();

    // Well known token prefixes (GitHub, Anthropic/OpenAI style keys, Slack, Atlassian).
    [GeneratedRegex(@"\b(?:gh[pousr]_|github_pat_|sk-|xox[a-z]-|ATATT|AKIA)[A-Za-z0-9_\-]{8,}")]
    private static partial Regex KnownToken();

    [GeneratedRegex(@"(?i)\b(token|api[_-]?key|secret|password|passwd|authorization)\s*[=:]\s*(?:(?:bearer|basic)\s+)?\S+")]
    private static partial Regex KeyValueSecret();

    // Long unbroken base64/hex looking strings.
    [GeneratedRegex(@"\b[A-Za-z0-9_\-+/=]{32,}\b")]
    private static partial Regex LongOpaque();

    [GeneratedRegex(@"(?:[A-Za-z]:\\|\\\\)[^\s'""]+|(?<![\w:])/(?:[\w.\-@~+]+/)+[\w.\-@~+]*")]
    private static partial Regex FilePath();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    public static string? Clean(string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return null;
        }

        var line = message.Replace("\r", "").Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? "";
        line = Url().Replace(line, "[url]");
        line = AuthHeader().Replace(line, "$1 [removed]");
        line = KeyValueSecret().Replace(line, "$1=[removed]");
        line = KnownToken().Replace(line, "[removed]");
        line = LongOpaque().Replace(line, "[removed]");
        line = FilePath().Replace(line, "[path]");
        line = Whitespace().Replace(line, " ").Trim();
        if (line.Length > MaxLength)
        {
            line = line[..MaxLength];
        }

        return line.Length == 0 ? null : line;
    }
}
