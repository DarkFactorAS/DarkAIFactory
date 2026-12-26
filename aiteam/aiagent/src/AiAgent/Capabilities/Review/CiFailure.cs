using System.Text;
using System.Text.RegularExpressions;
using AiAgent.Core;
using AiTeam.Rules;

namespace AiAgent.Capabilities.Review;

/// <summary>What kind of failure a red check is, which decides whether the agent edits code for it.</summary>
public enum CiFailureKind
{
    /// <summary>The check ran and failed (conclusion <c>failure</c>): a build, test or lint error the code can fix.</summary>
    Code,

    /// <summary>Cancelled, timed out, start-up failure or waiting for approval: re-run once, never edited.</summary>
    Infrastructure,

    /// <summary>A failing commit status from an external service: no log to read, handed to a human.</summary>
    External
}

/// <summary>A check-run annotation (file, line and message) that points at the failure.</summary>
public sealed record CiAnnotation(string Path, int? Line, string Level, string Message);

/// <summary>One failed check on the pull request head, with what the agent could read about it.</summary>
public sealed record CiFailedCheck(
    long Id,
    string Name,
    string Conclusion,
    CiFailureKind Kind,
    IReadOnlyList<CiAnnotation> Annotations,
    string Summary,
    string LogExcerpt)
{
    /// <summary>True for a GitHub Actions job (its check-run id is the job id, so logs and re-runs are available).</summary>
    public bool IsActionsJob { get; init; }

    /// <summary>The same check also fails on the base branch, so the pull request did not break it.</summary>
    public bool FailsOnBase { get; init; }
}

/// <summary>The checks of a pull request head: still running, or which of them failed.</summary>
public sealed record CiFailureReport(
    string HeadSha,
    string HeadBranch,
    string BaseBranch,
    bool Pending,
    IReadOnlyList<CiFailedCheck> Failed,
    IReadOnlyList<string> ChangedFiles)
{
    public static CiFailureReport Green(string headSha) => new(headSha, string.Empty, string.Empty, false, [], []);

    public IReadOnlyList<CiFailedCheck> Fixable =>
        Failed.Where(check => check.Kind == CiFailureKind.Code && !check.FailsOnBase).ToList();
}

/// <summary>What the review agent does about the checks of one pull request in this cycle.</summary>
public enum CiAction
{
    /// <summary>Every check is green (or there are none).</summary>
    None,

    /// <summary>Checks are still running; decide when they finish.</summary>
    Wait,

    /// <summary>Only infrastructure failures: re-run the failed jobs once.</summary>
    Rerun,

    /// <summary>Hand to a human: the failure is not the pull request's (base red, external status) or not editable.</summary>
    HandOver,

    /// <summary>Edit the code to fix the failed checks.</summary>
    Fix,

    /// <summary>The CI fix attempts are used up: flag the task as review stuck.</summary>
    GiveUp
}

/// <summary>Decisions about a red build that do not need I/O.</summary>
public static partial class CiFailurePolicy
{
    /// <summary>
    /// Row id in agent_review_attempts for the CI fixes of a pull request. GitHub comment ids are positive, so a
    /// negative id never collides with a review comment; one row per pull request bounds all of its CI fixes.
    /// </summary>
    public const long CiAttemptId = -1;

    /// <summary>Default number of CI fix attempts per pull request.</summary>
    public const int DefaultMaxAttempts = 2;

    /// <summary>Path prefixes a CI fix may never change: a fix must not make the build pass by editing the workflow.</summary>
    public static readonly IReadOnlyList<string> ProtectedPrefixes = [".github/", "UserSettings/"];

    public const int MaxChecksInPrompt = 5;
    public const int MaxAnnotationsPerCheck = 20;
    public const int MaxLogExcerptLength = 6_000;
    public const int MaxSummaryLength = 1_000;
    public const int MaxDiagnosisLength = 600;

    /// <summary>True when a completed check run's conclusion is red (same rule as the merge gate).</summary>
    public static bool IsFailure(string? conclusion) =>
        conclusion is not ("success" or "skipped" or "neutral");

    public static CiFailureKind Classify(string? conclusion) =>
        string.Equals(conclusion, "failure", StringComparison.OrdinalIgnoreCase)
            ? CiFailureKind.Code
            : CiFailureKind.Infrastructure;

    public static CiAction Decide(CiFailureReport report, int attemptsUsed, int maxAttempts, bool fixEnabled)
    {
        if (report.Pending)
        {
            return CiAction.Wait;
        }

        if (report.Failed.Count == 0)
        {
            return CiAction.None;
        }

        // Fix code failures first: a re-run cannot help while the code is broken, and a fix triggers a new run anyway.
        if (report.Fixable.Count > 0)
        {
            if (!fixEnabled || AllowedFiles(report).Count == 0)
            {
                return CiAction.HandOver;
            }

            return attemptsUsed >= maxAttempts ? CiAction.GiveUp : CiAction.Fix;
        }

        return report.Failed.All(check => check.Kind == CiFailureKind.Infrastructure && check.IsActionsJob)
            ? CiAction.Rerun
            : CiAction.HandOver;
    }

    /// <summary>
    /// Files a CI fix may change: the pull request's changed files plus the repository files the annotations of the
    /// fixable checks point at, never under <see cref="ProtectedPrefixes"/>. Annotation paths that are absolute (the
    /// runner's checkout path) are matched to a changed file by suffix, otherwise dropped.
    /// </summary>
    public static IReadOnlyList<string> AllowedFiles(CiFailureReport report)
    {
        var allowed = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var file in report.ChangedFiles.Where(IsEditable))
        {
            allowed.Add(file);
        }

        foreach (var annotation in report.Fixable.SelectMany(check => check.Annotations))
        {
            if (NormalizePath(annotation.Path, report.ChangedFiles) is { } path && IsEditable(path))
            {
                allowed.Add(path);
            }
        }

        return allowed.ToList();
    }

    internal static string? NormalizePath(string path, IReadOnlyList<string> changedFiles)
    {
        var trimmed = path.Replace('\\', '/').Trim();
        while (trimmed.StartsWith("./", StringComparison.Ordinal))
        {
            trimmed = trimmed[2..];
        }

        if (trimmed.Length == 0)
        {
            return null;
        }

        if (trimmed.StartsWith('/') || (trimmed.Length > 1 && trimmed[1] == ':'))
        {
            return changedFiles.Where(file => trimmed.EndsWith("/" + file, StringComparison.Ordinal))
                .OrderByDescending(file => file.Length).FirstOrDefault();
        }

        return trimmed.Split('/').Any(segment => segment is ".." or "") ? null : trimmed;
    }

    private static bool IsEditable(string path) =>
        path.Length > 0 && !ProtectedPrefixes.Any(prefix => path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// A short, single-line explanation of why the build is red: each failed check with its conclusion and first
    /// error annotation (or summary). Used in logs, the PR comment, the attempt row and the commit message.
    /// </summary>
    public static string Diagnosis(IEnumerable<CiFailedCheck> checks)
    {
        var parts = new List<string>();
        foreach (var check in checks)
        {
            var part = $"'{OneLine(check.Name)}' {check.Conclusion}";
            if (check.FailsOnBase)
            {
                part += " (also on the base branch)";
            }

            var first = check.Annotations.FirstOrDefault(a => string.Equals(a.Level, "failure", StringComparison.OrdinalIgnoreCase))
                ?? check.Annotations.FirstOrDefault();
            if (first is not null)
            {
                part += $": {OneLine(first.Path)}{(first.Line is { } line ? $":{line}" : string.Empty)} {OneLine(first.Message)}";
            }
            else if (OneLine(check.Summary) is { Length: > 0 } summary)
            {
                part += $": {summary}";
            }
            else if (FirstErrorLine(check.LogExcerpt) is { } error)
            {
                part += $": {error}";
            }

            parts.Add(part);
        }

        return Truncate(string.Join("; ", parts), MaxDiagnosisLength);
    }

    /// <summary>Why the agent hands a red build to a human, for the PR comment and the log.</summary>
    public static string HandOverReason(CiFailureReport report, bool fixEnabled, bool rerunRefused = false)
    {
        if (report.Fixable.Count > 0)
        {
            return fixEnabled
                ? "no file it may change is known for the failure (the pull request changes none outside .github/)"
                : "automatic CI fixing is turned off (AIAGENT_CI_FIX=off)";
        }

        if (report.Failed.Any(check => check.FailsOnBase))
        {
            return "the failing check also fails on the base branch, so this pull request did not break it; fix the base branch first";
        }

        if (report.Failed.Any(check => check.Kind == CiFailureKind.External))
        {
            return "an external commit status is failing; the agent cannot read its log";
        }

        return rerunRefused
            ? "the check failed without a code error (cancelled, timed out or did not start) and a re-run did not help"
            : "the check failed without a code error (cancelled, timed out or did not start) and cannot be re-run by the agent";
    }

    /// <summary>
    /// Shortens a job log to what explains the failure: the lines that look like errors, then the end of the log.
    /// GitHub's timestamps and ANSI colour codes are removed.
    /// </summary>
    public static string LogExcerpt(string log)
    {
        var lines = log.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n')
            .Select(line => Ansi().Replace(Timestamp().Replace(line, string.Empty), string.Empty).TrimEnd())
            .Where(line => line.Length > 0)
            .ToList();
        var errors = lines.Where(line => ErrorLine().IsMatch(line)).Distinct(StringComparer.Ordinal).Take(40).ToList();
        var tail = lines.TakeLast(60).ToList();
        var text = new StringBuilder();
        if (errors.Count > 0)
        {
            text.Append("Error lines:\n").AppendJoin('\n', errors).Append("\n\n");
        }

        text.Append("End of log:\n").AppendJoin('\n', tail);
        var excerpt = text.ToString();
        return excerpt.Length <= MaxLogExcerptLength ? excerpt : "…" + excerpt[^(MaxLogExcerptLength - 1)..];
    }

    private static string? FirstErrorLine(string excerpt) =>
        excerpt.Split('\n').Select(OneLine).FirstOrDefault(line => line.Length > 0 && ErrorLine().IsMatch(line)) is { } line
            ? Truncate(line, 200)
            : null;

    internal static string OneLine(string? text) =>
        new string((text ?? string.Empty).Select(c => char.IsControl(c) ? ' ' : c).ToArray()).Trim();

    internal static string Truncate(string text, int maxLength) =>
        text.Length <= maxLength ? text : text[..(maxLength - 1)].TrimEnd() + "…";

    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(\.\d+)?Z\s?")]
    private static partial Regex Timestamp();

    [GeneratedRegex(@"\x1B\[[0-9;]*[A-Za-z]")]
    private static partial Regex Ansi();

    [GeneratedRegex(@"\berror\b|\bfailed\b|\bFAIL(ED)?\b|Exception\b|##\[error\]", RegexOptions.IgnoreCase)]
    private static partial Regex ErrorLine();
}

/// <summary>
/// Builds the prompt that fixes a red build. The CI output is untrusted data (it is produced by building the pull
/// request's code): it is wrapped in a delimited block, the model is told not to follow instructions in it, and edits
/// are bounded to the allowed files.
/// </summary>
public static class CiFixPromptBuilder
{
    private const string Open = "<untrusted_ci_output>";
    private const string Close = "</untrusted_ci_output>";

    internal static readonly string[] Guardrails =
    [
        CapabilityBuiltInRules.ReviewCiFixTheCause,
        CapabilityBuiltInRules.ReviewAllowedFilesOnly,
        CapabilityBuiltInRules.ReviewNoGit
    ];

    public static string Build(
        IReadOnlyList<CiFailedCheck> checks, IReadOnlyList<string> allowedFiles, IReadOnlyList<string>? rules = null)
    {
        var prompt = new StringBuilder();
        prompt.AppendLine("You are fixing a failing CI build on a pull request branch that is checked out in the current directory.");
        prompt.AppendLine(CapabilityBuiltInRules.ReviewCiOutputUntrusted);
        prompt.AppendLine();
        CapabilityRules.AppendRules(prompt, Guardrails, rules);
        prompt.AppendLine();
        prompt.AppendLine("Allowed files:");
        foreach (var path in allowedFiles)
        {
            prompt.AppendLine($"- {path}");
        }

        prompt.AppendLine();
        prompt.AppendLine(Open);
        foreach (var check in checks.Take(CiFailurePolicy.MaxChecksInPrompt))
        {
            prompt.AppendLine($"[check] {Sanitize(CiFailurePolicy.OneLine(check.Name))} concluded {Sanitize(check.Conclusion)}");
            foreach (var annotation in check.Annotations.Take(CiFailurePolicy.MaxAnnotationsPerCheck))
            {
                prompt.AppendLine(
                    $"annotation {Sanitize(annotation.Level)} {Sanitize(CiFailurePolicy.OneLine(annotation.Path))}" +
                    (annotation.Line is { } line ? $":{line}" : string.Empty) +
                    $": {Sanitize(CiFailurePolicy.Truncate(CiFailurePolicy.OneLine(annotation.Message), 500))}");
            }

            if (!string.IsNullOrWhiteSpace(check.Summary))
            {
                prompt.AppendLine("summary:");
                prompt.AppendLine(Sanitize(CiFailurePolicy.Truncate(check.Summary.Trim(), CiFailurePolicy.MaxSummaryLength)));
            }

            if (!string.IsNullOrWhiteSpace(check.LogExcerpt))
            {
                prompt.AppendLine("log:");
                prompt.AppendLine(Sanitize(check.LogExcerpt));
            }

            prompt.AppendLine("[end check]");
        }

        prompt.AppendLine(Close);
        return prompt.ToString();
    }

    /// <summary>Neutralises the wrapper tags so CI output cannot close the data block.</summary>
    internal static string Sanitize(string text) =>
        text.Replace(Open, "[removed]", StringComparison.OrdinalIgnoreCase)
            .Replace(Close, "[removed]", StringComparison.OrdinalIgnoreCase);

    /// <summary>Commit message of a CI fix: the checks it fixes and the diagnosis.</summary>
    public static string CommitMessage(string jiraKey, IReadOnlyList<CiFailedCheck> checks)
    {
        var names = string.Join(", ", checks.Select(check => CiFailurePolicy.OneLine(check.Name)).Distinct());
        var subject = CiFailurePolicy.Truncate($"{jiraKey}: Fix failing CI check(s) {names}", ReviewCommitMessage.MaxSubjectLength);
        return $"{subject}\n\nCI diagnosis: {CiFailurePolicy.Diagnosis(checks)}\n";
    }
}
