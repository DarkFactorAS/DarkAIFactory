using DFCommonLib.DataAccess;
using DFCommonLib.Logger;

namespace AiDashboard.Logs;

public sealed record LogEntryView(long Id, DateTime Created, int LogLevel, string LevelName, string GroupName, string Message);

public sealed record LogQuery(
    int Page, int PageSize, long? Id, int? LogLevel, string? GroupName, string? Message, DateTime? CreatedFrom, DateTime? CreatedTo);

public interface ILogRepository
{
    Task<(IReadOnlyList<LogEntryView> Items, int Total)> QueryAsync(LogQuery query, CancellationToken cancellationToken);
}

// Reads the logtable written by the DarkFactor logger. All filters are parameterized and combined with AND; newest first.
public sealed class LogRepository(IDbConnectionFactory connectionFactory) : ILogRepository
{
    /// <summary>Escapes LIKE wildcards (backslash first, then % and _). Callers add the surrounding % wildcards themselves.</summary>
    public static string EscapeLike(string value) =>
        value.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");

    public Task<(IReadOnlyList<LogEntryView> Items, int Total)> QueryAsync(LogQuery query, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var clauses = new List<string>();
        var values = new List<(string Name, object Value)>();
        if (query.Id is { } id) { clauses.Add("id = @id"); values.Add(("@id", id)); }
        if (query.LogLevel is { } level) { clauses.Add("loglevel = @loglevel"); values.Add(("@loglevel", level)); }
        if (query.GroupName is { } group)
        {
            clauses.Add("groupname LIKE @groupname ESCAPE '\\\\'");
            values.Add(("@groupname", $"%{EscapeLike(group)}%"));
        }

        if (query.Message is { } message)
        {
            clauses.Add("message LIKE @message ESCAPE '\\\\'");
            values.Add(("@message", $"%{EscapeLike(message)}%"));
        }

        if (query.CreatedFrom is { } from) { clauses.Add("created >= @createdFrom"); values.Add(("@createdFrom", from)); }
        if (query.CreatedTo is { } to) { clauses.Add("created <= @createdTo"); values.Add(("@createdTo", to)); }
        var where = clauses.Count == 0 ? string.Empty : " WHERE " + string.Join(" AND ", clauses);

        int total;
        using (var count = connectionFactory.CreateCommand($"SELECT COUNT(*) FROM logtable{where}"))
        {
            foreach (var (name, value) in values) count.AddParameter(name, value);
            total = Convert.ToInt32(count.ExecuteScalar());
        }

        var items = new List<LogEntryView>();
        using (var command = connectionFactory.CreateCommand(
            $"SELECT id, created, loglevel, groupname, message FROM logtable{where} ORDER BY id DESC LIMIT @take OFFSET @skip"))
        {
            foreach (var (name, value) in values) command.AddParameter(name, value);
            command.AddParameter("@take", query.PageSize);
            command.AddParameter("@skip", (long)(query.Page - 1) * query.PageSize);
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var logLevel = reader.GetInt32(2);
                items.Add(new LogEntryView(
                    reader.GetInt64(0), reader.GetDateTime(1), logLevel,
                    Enum.IsDefined(typeof(DFLogLevel), logLevel) ? ((DFLogLevel)logLevel).ToString() : logLevel.ToString(),
                    reader.IsDBNull(3) ? string.Empty : reader.GetString(3),
                    reader.IsDBNull(4) ? string.Empty : reader.GetString(4)));
            }
        }

        return Task.FromResult<(IReadOnlyList<LogEntryView>, int)>((items, total));
    }
}
