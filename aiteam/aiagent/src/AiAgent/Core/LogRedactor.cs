using System.Text.RegularExpressions;

namespace AiAgent.Core;

/// <summary>
/// Central, thread-safe secret masking for log lines and error messages.
/// Masks registered secret values and well-known token shapes.
/// </summary>
public static class LogRedactor
{
    private const int MinSecretLength = 8;
    private const string Mask = "***";

    private static readonly object Gate = new();
    private const int MaxSecrets = 64;
    // Insertion-ordered (oldest first) and bounded by MaxSecrets.
    private static readonly List<string> Secrets = new();
    private static string[] sortedSecrets = [];

    private const RegexOptions Opts = RegexOptions.Compiled | RegexOptions.CultureInvariant;

    private static readonly Regex GitHubToken = new("(?:ghp|gho|ghu|ghs|ghr)_[A-Za-z0-9]{20,}", Opts);
    private static readonly Regex GitHubPat = new("github_pat_[A-Za-z0-9_]{20,}", Opts);
    private static readonly Regex AnthropicKey = new("sk-ant-[A-Za-z0-9_-]{10,}", Opts);
    private static readonly Regex BearerToken = new("Bearer\\s+[A-Za-z0-9._~+/=-]+", Opts | RegexOptions.IgnoreCase);
    private static readonly Regex UrlCredentials = new("([a-zA-Z][a-zA-Z0-9+.-]*://)[^/\\s:@]+:[^/\\s@]+@", Opts);
    private static readonly Regex UrlTokenOnly = new("([a-zA-Z][a-zA-Z0-9+.-]*://)[^/\\s:@]{20,}@", Opts);

    public static void RegisterSecret(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length < MinSecretLength)
        {
            return;
        }

        lock (Gate)
        {
            if (Secrets.Count > 0 && Secrets[^1] == value)
            {
                return;
            }

            // Move to most-recent position so rotated-out secrets age out first.
            Secrets.Remove(value);
            Secrets.Add(value);

            // Bound memory: drop the oldest secrets (e.g. rotated credentials).
            if (Secrets.Count > MaxSecrets)
            {
                Secrets.RemoveRange(0, Secrets.Count - MaxSecrets);
            }

            sortedSecrets = Secrets.OrderByDescending(s => s.Length).ToArray();
        }
    }

    public static string Redact(string? text)
    {
        if (text is null)
        {
            return string.Empty;
        }

        string[] secrets;
        lock (Gate)
        {
            secrets = sortedSecrets;
        }

        foreach (var secret in secrets)
        {
            text = text.Replace(secret, Mask, StringComparison.Ordinal);
        }

        text = GitHubToken.Replace(text, Mask);
        text = GitHubPat.Replace(text, Mask);
        text = AnthropicKey.Replace(text, Mask);
        text = BearerToken.Replace(text, "Bearer " + Mask);
        text = UrlCredentials.Replace(text, "$1***@");
        text = UrlTokenOnly.Replace(text, "$1***@");
        return text;
    }

    internal static void ResetForTests()
    {
        lock (Gate)
        {
            Secrets.Clear();
            sortedSecrets = [];
        }
    }
}
