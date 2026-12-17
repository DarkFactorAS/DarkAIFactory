using AiAgent.Capabilities.Merge;
using AiAgent.Capabilities.Review;

namespace AiAgent.Tests;

public sealed class MergeConflictPromptBuilderTests
{
    [Fact]
    public void PromptContainsKeyBranchesAndFiles()
    {
        var prompt = MergeConflictPromptBuilder.Build("DFAI-1", "main", "feature/x", ["b.cs", "a.cs", "a.cs"]);
        Assert.Contains("DFAI-1", prompt);
        Assert.Contains("'main' (base)", prompt);
        Assert.Contains("'feature/x' (head)", prompt);
        Assert.Contains("- a.cs", prompt);
        Assert.Contains("- b.cs", prompt);
        Assert.Equal(1, prompt.Split("- a.cs").Length - 1);
        Assert.True(prompt.IndexOf("- a.cs", StringComparison.Ordinal) < prompt.IndexOf("- b.cs", StringComparison.Ordinal));
    }

    [Fact]
    public void PromptRequiresKeepingBothSidesAndEditingOnlyConflictedFiles()
    {
        var prompt = MergeConflictPromptBuilder.Build("K-1", "main", "head", ["a.cs"],
            ["Keep the intent of both sides.", "Resolve every conflict marker."]);
        Assert.Contains("- Keep the intent of both sides.", prompt);
        Assert.Contains("Edit ONLY the conflicted files", prompt);
        Assert.Contains("- Resolve every conflict marker.", prompt);
        Assert.Contains("no usable Git metadata", prompt);
    }

    [Fact]
    public void GuardrailsAreSentWithoutConfiguredRules()
    {
        var prompt = MergeConflictPromptBuilder.Build("K-1", "main", "head", ["a.cs"]);
        Assert.Contains("Edit ONLY the conflicted files", prompt);
        Assert.Contains("no usable Git metadata", prompt);
        Assert.DoesNotContain("intent of both sides", prompt);
    }

    [Fact]
    public void ControlCharactersInNamesAreRemoved()
    {
        var prompt = MergeConflictPromptBuilder.Build("K-1", "ma\nin", "head", ["a\r\n- evil.cs"]);
        Assert.DoesNotContain("\n- evil.cs", prompt);
        Assert.Contains("'main' (base)", prompt);
    }

    [Fact]
    public void TooManyConflictedFilesThrows()
    {
        var files = Enumerable.Range(0, MergeConflictPromptBuilder.MaxFiles + 1).Select(i => $"f{i}.cs").ToList();
        Assert.Throws<ArgumentException>(() => MergeConflictPromptBuilder.Build("K-1", "main", "head", files));
    }
}
