using AiTeam.Tasks;

namespace AiDashboard.Tests;

public class SubtaskProgressTests
{
    private static ActiveAiSubtask S(string key, bool done = false, TaskStepCategory? category = null) =>
        new("A-1", "s", key, key, done) { Category = category };

    [Fact]
    public void NoSubtasksIsZero() => Assert.Equal(0, SubtaskProgress.Calculate([]));

    [Theory]
    [InlineData("Backlog", 0)]
    [InlineData("ToDo", 0)]
    [InlineData("Selected", 25)]
    [InlineData("InProgress", 50)]
    [InlineData("InReview", 75)]
    [InlineData("Done", 100)]
    public void EachStepWeight(string key, int expected) =>
        Assert.Equal(expected, SubtaskProgress.Calculate([S(key)]));

    [Fact]
    public void MixedRoundsHalfUp() =>
        Assert.Equal(88, SubtaskProgress.Calculate([S("Done", true), S("InReview")]));

    [Fact]
    public void SingleSelectedIsQuarter() => Assert.Equal(25, SubtaskProgress.Calculate([S("Selected")]));

    [Theory]
    [InlineData(TaskStepCategory.ToDo, 0)]
    [InlineData(TaskStepCategory.InProgress, 50)]
    [InlineData(TaskStepCategory.Done, 100)]
    public void UnknownStepFallsBackToCategory(TaskStepCategory category, int expected) =>
        Assert.Equal(expected, SubtaskProgress.Calculate([S("Renamed", false, category)]));

    [Fact]
    public void CodeReviewIsWeightedLikeInReview() =>
        Assert.Equal(75, SubtaskProgress.Calculate([S("CodeReview", false, TaskStepCategory.InProgress)]));

    [Fact]
    public void DoneFlagCountsAsHundred() =>
        Assert.Equal(100, SubtaskProgress.Calculate([S("weird", true)]));

    [Fact]
    public void KeysAreCaseInsensitiveAndTrimmed() =>
        Assert.Equal(75, SubtaskProgress.Calculate([S("  inREVIEW ")]));

    [Fact]
    public void FallsBackToStatusNameWhenKeyEmpty() =>
        Assert.Equal(50, SubtaskProgress.Calculate([new ActiveAiSubtask("A-1", "s", "InProgress", "", false)]));
}
