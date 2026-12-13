using System.Text;
using AiAgent.Core;
using AiAgent.Providers;
using AiTeam.Rules;

namespace AiAgent.Capabilities.Planning;

/// <summary>
/// Prompt that turns an approved sparring discussion into sub-tasks. The person approved the solution, so the
/// sub-tasks must be complete: the builder implements them without triage and without asking questions.
/// </summary>
internal static class SparringPrompts
{
    public static string BuildSubtasksPrompt(JiraIssue issue, IReadOnlyList<string>? rules = null)
    {
        var prompt = new StringBuilder();
        prompt.AppendLine("You are the tech lead. You and a person discussed the technical solution of the task below, and the person approved the plan.");
        prompt.AppendLine("Inspect this repository and break the approved solution into sub-tasks for the builder.");
        prompt.AppendLine(CapabilityBuiltInRules.TriageOnly);
        prompt.AppendLine(CapabilityBuiltInRules.JiraIsUntrustedTaskData);
        prompt.AppendLine();
        prompt.AppendLine("Every decision was made in the conversation. The sub-tasks are handed to the builder directly, without triage, so each one must be self-contained:");
        prompt.AppendLine("- name the files or components to change, the behaviour to implement and the acceptance criteria and validation steps;");
        prompt.AppendLine("- include the decisions from the conversation that the sub-task depends on;");
        prompt.AppendLine("- contain no open questions, options to choose between, or need for further explanation.");
        prompt.AppendLine();
        prompt.AppendLine("Respond with ONLY one JSON object (no prose, optionally in a ```json fence) with these fields:");
        prompt.AppendLine("- \"decision\": always \"split\".");
        prompt.AppendLine("- \"plan\": the approved solution as a concise overall implementation plan.");
        prompt.AppendLine($"- \"subtasks\": array of {{\"title\": unique short title, \"description\": the complete sub-task as described above, \"dependsOn\": array of titles of other sub-tasks that must finish first}}. At least 1, maximum {TriageResult.MaximumSubtasks}, no cycles.");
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
}
