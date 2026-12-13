using AiAgent.Capabilities.Builder;
using Xunit;

namespace AiAgent.Tests;

public sealed class BuilderOutputTests
{
    [Fact]
    public void Parse_NeedsApprovalWithQuestion_ReturnsOutcomeAndQuestion()
    {
        var output = BuilderOutput.Parse("{\"outcome\":\"needs_approval\",\"question\":\" Drop the table? \"}");
        Assert.Equal(BuilderOutcome.NeedsApproval, output.Outcome);
        Assert.Equal("Drop the table?", output.Question);
    }

    [Theory]
    [InlineData("{\"outcome\":\"needs_approval\"}")]
    [InlineData("{\"outcome\":\"needs_approval\",\"question\":null}")]
    [InlineData("{\"outcome\":\"needs_approval\",\"question\":\"   \"}")]
    [InlineData("{\"outcome\":\"needs_approval\",\"question\":\"\"}")]
    public void Parse_NeedsApprovalWithoutQuestion_IsFailure(string text)
    {
        Assert.Equal(BuilderOutcome.Failed, BuilderOutput.Parse(text).Outcome);
    }

    [Theory]
    [InlineData("Implemented everything.")]
    [InlineData("{\"outcome\":\"success\"}")]
    [InlineData("{ not json }")]
    public void Parse_OtherOutput_IsUnchanged(string text)
    {
        var output = BuilderOutput.Parse(text);
        Assert.Equal(BuilderOutcome.Completed, output.Outcome);
        Assert.Equal(text, output.Text);
    }

    [Fact]
    public void ImplementationPrompt_MentionsNeedsApprovalAndQuestion()
    {
        var prompt = PromptBuilder.BuildImplementationPrompt(new BuilderIssue("DFAI-1", "T", "D"), "Plan");
        Assert.Contains("needs_approval", prompt);
        Assert.Contains("question", prompt);
    }
}
