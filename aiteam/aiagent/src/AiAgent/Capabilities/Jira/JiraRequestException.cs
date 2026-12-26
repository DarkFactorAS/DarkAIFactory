using System.Net;

namespace AiAgent.Capabilities.Jira;

/// <summary>
/// Thrown when Jira answers a request with a non-success status. The message carries Jira's own explanation
/// (already redacted and length-limited) so callers and logs show why the request was rejected.
/// </summary>
public sealed class JiraRequestException : HttpRequestException
{
    /// <summary>Creates the exception for a failed Jira operation.</summary>
    /// <param name="operation">Short operation name, for example "create" or "transition".</param>
    /// <param name="key">Project key or issue key the operation targeted.</param>
    /// <param name="statusCode">HTTP status returned by Jira.</param>
    /// <param name="details">Jira's explanation, or an empty string when none is available.</param>
    public JiraRequestException(string operation, string key, HttpStatusCode statusCode, string details)
        : base(BuildMessage(operation, key, statusCode, details), null, statusCode)
    {
        Operation = operation;
        Key = key;
        Details = details;
    }

    /// <summary>Short name of the failed operation.</summary>
    public string Operation { get; }

    /// <summary>Project key or issue key the operation targeted.</summary>
    public string Key { get; }

    /// <summary>Jira's explanation of the failure; empty when none was available.</summary>
    public string Details { get; }

    private static string BuildMessage(string operation, string key, HttpStatusCode statusCode, string details)
    {
        var message = $"Jira {operation} for {key} failed with {(int)statusCode} ({statusCode})";
        return string.IsNullOrEmpty(details) ? message : $"{message}: {details}";
    }
}
