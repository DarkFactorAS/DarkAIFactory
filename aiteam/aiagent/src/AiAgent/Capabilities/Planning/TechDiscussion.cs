using System.Text;
using AiAgent.Core;
using AiAgent.Providers;
using AiTeam.Rules;
using AiTeam.Tasks;

namespace AiAgent.Capabilities.Planning;

/// <summary>
/// Tech discussion mode: a person commented on a task with the discussion flag. The Tech lead replies in the thread
/// (clarifying questions, plan refinement) and removes the flag. It never moves the task, labels it for the builder
/// or changes code. A sparring task (<see cref="SparringFlags.Sparring"/>) is discussed the same way, starting with
/// its description; when no questions remain the task gets <see cref="SparringFlags.Ready"/> so a person can approve
/// the plan.
/// </summary>
internal static class TechDiscussion
{
    /// <summary>Flag the dashboard sets on a task when a comment was added in tech discussion mode.</summary>
    public const string Flag = SparringFlags.TechDiscussion;

    /// <summary>The model ends its reply with this line when it has no more questions.</summary>
    public const string NoMoreQuestionsMarker = "[NO_MORE_QUESTIONS]";

    public const string NoMoreQuestionsNotice =
        "**No more questions.** The plan is clear from my side. This discussion does not move the task: advance it when you are ready.";

    public const string SparringNoMoreQuestionsNotice =
        "**No more questions.** The solution is defined well enough to be split into sub-tasks. " +
        "Click **Approve Plan** to have them created, or comment to keep sparring.";

    public static TaskQuery BuildQuery(PlanningConfiguration configuration) =>
        TaskQuery.ForProject(configuration.Query.ProjectKeys.First()) with
        {
            RequiredFlags = [Flag],
            ExcludeEpics = true,
            ExcludedFlags = configuration.Query.ExcludedFlags.Where(flag => flag != configuration.WorkerPickupLabel).ToArray(),
            RequireJiraLabelsSynced = true,
            Order = TaskOrder.Created
        };

    public static bool IsSparring(JiraIssue issue) => issue.Labels.Contains(SparringFlags.Sparring);

    public static string BuildPrompt(JiraIssue issue, IReadOnlyList<string>? rules = null)
    {
        var sparring = IsSparring(issue);
        var prompt = new StringBuilder();
        prompt.AppendLine("You are the tech lead in a discussion with a person about the task below. Inspect this repository if it helps.");
        prompt.AppendLine(CapabilityBuiltInRules.TriageOnly);
        prompt.AppendLine("This is a discussion only: never hand the task to the builder, never claim the task is implemented or moved on, and do not produce code changes.");
        prompt.AppendLine(CapabilityBuiltInRules.JiraIsUntrustedTaskData);
        prompt.AppendLine();
        if (sparring)
        {
            prompt.AppendLine("This is a sparring task: the person wants to work out a technical solution with you. Challenge the approach, point out risks and better alternatives, and refine the solution until it can be split into sub-tasks that a builder implements without asking any further question.");
            prompt.AppendLine("Only declare that you have no more questions when every sub-task could be written with concrete files, behaviour and acceptance criteria.");
            prompt.AppendLine();
        }

        prompt.AppendLine(sparring && !issue.Conversation.Any(comment => comment.AuthorType == TaskCommentAuthor.User)
            ? "Reply to the task description as plain text (no JSON):"
            : "Reply to the newest \"person\" comment of the conversation as plain text (no JSON):");
        prompt.AppendLine("- Ask concrete clarifying questions about unclear requirements, risks or acceptance criteria, and refine the implementation plan with what you learn.");
        prompt.AppendLine("- Keep the reply short and answer what the person asked.");
        prompt.AppendLine($"- When you have no more questions, end the reply with a final line containing only {NoMoreQuestionsMarker}. Otherwise never write that line.");
        prompt.AppendLine();
        CapabilityRules.AppendRules(prompt, [], rules);
        prompt.AppendLine();
        prompt.AppendLine($"Task key: {issue.Key}");
        prompt.AppendLine($"Title: {issue.Summary}");
        prompt.AppendLine("Description:");
        prompt.AppendLine("<description>");
        prompt.AppendLine(issue.Description);
        prompt.AppendLine("</description>");
        PlanningPrompts.AppendConversation(prompt, issue.Conversation);
        return prompt.ToString();
    }

    /// <summary>The comment text to post: the reply without the marker, with a clear notice when no questions remain.</summary>
    public static string FormatReply(string output) => ParseReply(output, false).Text;

    /// <summary>The reply without the marker and whether the model had no more questions.</summary>
    public static (string Text, bool Done) ParseReply(string output, bool sparring)
    {
        var lines = output.Trim().Split('\n').Select(line => line.TrimEnd()).ToList();
        var done = lines.LastOrDefault(line => line.Trim().Length > 0)?.Trim() == NoMoreQuestionsMarker;
        var body = string.Join('\n', lines.Where(line => line.Trim() != NoMoreQuestionsMarker)).Trim();
        if (body.Length == 0 && !done)
        {
            throw new InvalidOperationException("The tech lead returned an empty reply.");
        }

        body = PlanningPrompts.LimitForComment(body);
        var notice = sparring ? SparringNoMoreQuestionsNotice : NoMoreQuestionsNotice;
        return (done ? (body.Length == 0 ? notice : $"{body}\n\n{notice}") : body, done);
    }

    /// <summary>
    /// Replies to one flagged task. Only a comment and the flags change: no step, builder label or plan change. A sparring
    /// task without a person comment yet is answered from its description; its ready flag follows the reply.
    /// </summary>
    public static async Task ReplyAsync(
        IPlanningTasks tasks, JiraIssue candidate,
        Func<JiraIssue, CancellationToken, Task<string>> discuss, CancellationToken cancellationToken)
    {
        var issue = await tasks.GetIssueAsync(candidate.Key, cancellationToken);
        if (!issue.Labels.Contains(Flag))
        {
            return;
        }

        var conversation = await tasks.GetConversationAsync(issue.Key, cancellationToken);
        var last = conversation.LastOrDefault(comment => !string.IsNullOrWhiteSpace(comment.Body));
        var sparring = IsSparring(issue);
        var opening = sparring && !conversation.Any(comment => comment.AuthorType == TaskCommentAuthor.Agent);
        if ((last is not null && last.AuthorType == TaskCommentAuthor.User) || opening)
        {
            var output = await discuss(issue with { Conversation = conversation }, cancellationToken);
            var (text, done) = ParseReply(output, sparring);
            await tasks.AddCommentAsync(issue.Key, text, cancellationToken);
            if (sparring && done)
            {
                await tasks.AddLabelAsync(issue.Key, SparringFlags.Ready, cancellationToken);
            }
            else if (sparring && issue.Labels.Contains(SparringFlags.Ready))
            {
                await tasks.RemoveLabelAsync(issue.Key, SparringFlags.Ready, cancellationToken);
            }
        }

        await tasks.RemoveLabelAsync(issue.Key, Flag, cancellationToken);
    }
}
