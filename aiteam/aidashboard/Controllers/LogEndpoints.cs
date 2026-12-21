using System.Globalization;
using AiDashboard.Logs;
using DFCommonLib.Logger;

namespace AiDashboard.Tasks;

// Read-only log viewer API. Logs may hold sensitive data, so both routes require a login explicitly
// (the fallback policy leaves GETs public).
public static class LogEndpoints
{
    public const int DefaultPageSize = 50;
    public const int MaxPageSize = 200;
    public const int MaxPage = 1000; // bounds OFFSET to MaxPage * MaxPageSize rows
    public const int MaxTextLength = 1024;
    private static readonly string[] DateFormats = ["yyyy-MM-ddTHH:mm", "yyyy-MM-ddTHH:mm:ss", "yyyy-MM-dd HH:mm:ss"];

    public static void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/logs", Query).RequireAuthorization();
        app.MapGet("/api/logs/levels", Levels).RequireAuthorization();
    }

    public static async Task<IResult> Query(
        ILogRepository repository, CancellationToken cancellationToken,
        string? page = null, string? pageSize = null, string? id = null, string? loglevel = null,
        string? groupname = null, string? message = null, string? createdFrom = null, string? createdTo = null)
    {
        var inv = CultureInfo.InvariantCulture;
        var pageText = page?.Trim();
        var pageNumber = 1;
        if (!string.IsNullOrEmpty(pageText) && (!int.TryParse(pageText, NumberStyles.Integer, inv, out pageNumber) || pageNumber < 1 || pageNumber > MaxPage))
            return Bad($"page must be an integer between 1 and {MaxPage}.");

        var sizeText = pageSize?.Trim();
        var size = DefaultPageSize;
        if (!string.IsNullOrEmpty(sizeText))
        {
            if (!long.TryParse(sizeText, NumberStyles.Integer, inv, out var parsedSize))
                return Bad("pageSize must be an integer.");
            size = (int)Math.Clamp(parsedSize, 1, MaxPageSize);
        }

        long? idFilter = null;
        var idText = id?.Trim();
        if (!string.IsNullOrEmpty(idText))
        {
            if (!long.TryParse(idText, NumberStyles.Integer, inv, out var parsedId)) return Bad("id must be an integer.");
            idFilter = parsedId;
        }

        int? levelFilter = null;
        var levelText = loglevel?.Trim();
        if (!string.IsNullOrEmpty(levelText))
        {
            if (!int.TryParse(levelText, NumberStyles.Integer, inv, out var parsedLevel)) return Bad("loglevel must be an integer.");
            levelFilter = parsedLevel;
        }

        var group = groupname?.Trim();
        var text = message?.Trim();
        if (group is { Length: > MaxTextLength }) return Bad($"groupname must be at most {MaxTextLength} characters.");
        if (text is { Length: > MaxTextLength }) return Bad($"message must be at most {MaxTextLength} characters.");

        if (!TryParseDate(createdFrom, out var from)) return Bad("createdFrom is not a valid date.");
        if (!TryParseDate(createdTo, out var to)) return Bad("createdTo is not a valid date.");
        if (from > to) return Bad("createdFrom must not be later than createdTo.");

        try
        {
            var query = new LogQuery(
                pageNumber, size, idFilter, levelFilter,
                string.IsNullOrEmpty(group) ? null : group, string.IsNullOrEmpty(text) ? null : text, from, to);
            var (items, total) = await repository.QueryAsync(query, cancellationToken);
            return Results.Ok(new
            {
                items = items.Select(item => new
                {
                    id = item.Id,
                    created = item.Created.ToString("yyyy-MM-ddTHH:mm:ss", inv),
                    logLevel = item.LogLevel,
                    levelName = item.LevelName,
                    groupName = item.GroupName,
                    message = item.Message
                }).ToList(),
                total,
                page = pageNumber,
                pageSize = size
            });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return Results.StatusCode(StatusCodes.Status499ClientClosedRequest);
        }
        catch (Exception ex)
        {
            return Failed(ex);
        }
    }

    public static IResult Levels() =>
        Results.Ok(Enum.GetValues<DFLogLevel>().Select(level => new { value = (int)level, name = level.ToString() }).ToList());

    private static bool TryParseDate(string? raw, out DateTime? value)
    {
        value = null;
        var text = raw?.Trim();
        if (string.IsNullOrEmpty(text)) return true;
        if (!DateTime.TryParseExact(text, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)) return false;
        value = parsed;
        return true;
    }

    private static IResult Bad(string error) => Results.BadRequest(new { error });

    private static IResult Failed(Exception ex)
    {
        DashboardLog.LogOutput(DFLogLevel.ERROR, "Logs", $"Loading logs failed ({ex.GetType().Name}).");
        return Results.Json(new { error = "Loading logs failed." }, statusCode: StatusCodes.Status500InternalServerError);
    }
}
