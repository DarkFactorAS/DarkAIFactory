using System.Text.Json;
using System.Text.Json.Nodes;

namespace AiAgent.Capabilities.Builder;

/// <summary>The outcome the builder model reports in its structured output.</summary>
internal enum BuilderOutcome
{
    /// <summary>Any output that is not a recognised structured outcome; handled exactly as before.</summary>
    Completed,

    /// <summary>The model needs human approval and supplied a non-empty question.</summary>
    NeedsApproval,

    /// <summary>The model reported <c>needs_approval</c> without a usable question; treated as a normal failure.</summary>
    Failed
}

/// <summary>Parsed builder output: the outcome, the approval question and the original text.</summary>
internal sealed record BuilderOutput(BuilderOutcome Outcome, string? Question, string Text)
{
    internal const string NeedsApprovalOutcome = "needs_approval";

    internal const string MissingQuestionMessage =
        "The builder reported needs_approval without a non-empty question.";

    public static BuilderOutput Parse(string text)
    {
        var node = TryParseObject(text);
        if (node is not null &&
            node.TryGetPropertyValue("outcome", out var outcome) &&
            outcome is JsonValue value && value.TryGetValue<string>(out var name) &&
            string.Equals(name.Trim(), NeedsApprovalOutcome, StringComparison.OrdinalIgnoreCase))
        {
            string? question = null;
            if (node.TryGetPropertyValue("question", out var q) && q is JsonValue qv)
            {
                qv.TryGetValue<string>(out question);
            }

            return string.IsNullOrWhiteSpace(question)
                ? new BuilderOutput(BuilderOutcome.Failed, null, text)
                : new BuilderOutput(BuilderOutcome.NeedsApproval, question.Trim(), text);
        }

        return new BuilderOutput(BuilderOutcome.Completed, null, text);
    }

    private static JsonObject? TryParseObject(string text)
    {
        var trimmed = text.Trim();
        var start = trimmed.IndexOf('{');
        var end = trimmed.LastIndexOf('}');
        if (start < 0 || end <= start)
        {
            return null;
        }

        try
        {
            return JsonNode.Parse(trimmed[start..(end + 1)]) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
