using DFCommonLib.Logger;

namespace AiAgent.Core;

/// <summary>
/// Logging that prefixes each message with the program tag and, when set, the name of the agent running in
/// the current async flow: <c>[aiagent][AgentName] message</c>. Outside an agent scope the line is
/// <c>[aiagent] message</c>. The whole formatted line is passed through <see cref="LogRedactor"/> before it
/// reaches DFLogger (console and MySQL).
/// </summary>
public static class AgentLog
{
    /// <summary>Program tag that starts every agent log line.</summary>
    public const string ProgramTag = "aiagent";

    private static readonly AsyncLocal<string?> CurrentName = new();

    /// <summary>The agent name of the current async flow, or null outside an agent scope.</summary>
    public static string? Current => CurrentName.Value;

    /// <summary>Sets the agent name for the current async flow until the returned scope is disposed.</summary>
    public static IDisposable BeginScope(string? agentName)
    {
        var previous = CurrentName.Value;
        CurrentName.Value = agentName;
        return new Scope(previous);
    }

    public static void LogOutput(DFLogLevel level, string group, string message) =>
        DFLogger.LogOutput(level, group, Prepare(CurrentName.Value, message));

    /// <summary>Logs a line for an explicitly given agent name instead of the current async scope.</summary>
    internal static void LogOutputFor(string? name, DFLogLevel level, string group, string message) =>
        DFLogger.LogOutput(level, group, Prepare(name, message));

    internal static string Prepare(string? name, string message) =>
        LogRedactor.Redact(Format(name, message));

    internal static string Format(string? name, string message) =>
        string.IsNullOrWhiteSpace(name)
            ? $"[{ProgramTag}] {message}"
            : $"[{ProgramTag}][{name}] {message}";

    private sealed class Scope(string? previous) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            CurrentName.Value = previous;
        }
    }
}
