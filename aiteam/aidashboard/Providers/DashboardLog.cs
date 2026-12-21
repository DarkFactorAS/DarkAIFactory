using DFCommonLib.Logger;

namespace AiDashboard;

/// <summary>Writes dashboard log rows tagged so they can be told apart from agent rows in logtable.</summary>
public static class DashboardLog
{
    public const string ProgramTag = "aidashboard";

    public static void LogOutput(DFLogLevel level, string group, string message)
        => DFLogger.LogOutput(level, group, Format(message));

    public static string Format(string message) => $"[{ProgramTag}] {message}";
}
