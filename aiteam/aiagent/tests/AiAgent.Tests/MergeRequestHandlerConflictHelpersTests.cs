using AiAgent.Capabilities.Merge;

namespace AiAgent.Tests;

public sealed class MergeRequestHandlerConflictHelpersTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "mr-helpers-" + Guid.NewGuid().ToString("N"));

    public MergeRequestHandlerConflictHelpersTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public void FindChangesOutsideConflictsReportsAddedRemovedAndModifiedPaths()
    {
        var before = new Dictionary<string, string> { ["a"] = "1", ["b"] = "1", ["c"] = "1", ["same"] = "1", ["conflict"] = "1" };
        var after = new Dictionary<string, string> { ["a"] = "2", ["c"] = "1", ["d"] = "1", ["same"] = "1", ["conflict"] = "2" };

        var result = MergeRequestHandler.FindChangesOutsideConflicts(before, after, ["conflict"]);

        Assert.Equal(["a", "b", "d"], result);
    }

    [Fact]
    public void FindConflictMarkersDetectsMarkersAndSkipsCleanAndMissingFiles()
    {
        File.WriteAllText(Path.Combine(_root, "marked.txt"), "x\n<<<<<<< HEAD\ny\n=======\nz\n>>>>>>> main\n");
        File.WriteAllText(Path.Combine(_root, "clean.txt"), "x\ny\n");

        var result = MergeRequestHandler.FindConflictMarkers(_root, ["marked.txt", "clean.txt", "missing.txt"]);

        Assert.Equal(["marked.txt"], result);
    }

    [Fact]
    public void FindConflictMarkersTreatsPathsOutsideWorkspaceAsMarked()
    {
        var result = MergeRequestHandler.FindConflictMarkers(_root, ["../escape.txt"]);

        Assert.Equal(["../escape.txt"], result);
    }
}
