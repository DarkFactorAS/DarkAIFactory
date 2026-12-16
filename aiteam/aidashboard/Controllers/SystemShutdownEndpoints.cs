using AiDashboard.Shutdown;
using DFCommonLib.Logger;

namespace AiDashboard.Tasks;

/// <summary>
/// Shutdown mode: GET reports the latest request and the live agent instances (public); POST records a new request
/// (login required). The dashboard only writes the request to the database; it never touches Docker.
/// </summary>
public static class SystemShutdownEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/system/shutdown", Get);
        app.MapPost("/api/system/shutdown", Request).RequireAuthorization();
    }

    public static IResult Get(ISystemShutdownRepository repository)
    {
        try
        {
            var latest = repository.GetLatest();
            var instances = repository.GetLiveInstances();
            var stopped = latest is { State: "requested" } &&
                !instances.Any(i => Utc(i.StartedAt) < Utc(latest.RequestedAt));
            return Results.Ok(new
            {
                shutdown = latest is null ? null : ToJson(latest),
                instances = instances.Select(i => new
                {
                    instance = i.Instance,
                    startedAt = Iso(i.StartedAt),
                    heartbeatAt = Iso(i.HeartbeatAt),
                    state = i.State
                }),
                agentsStopped = stopped
            });
        }
        catch (Exception ex)
        {
            return Failed("Reading the shutdown state", ex, "Unable to read the shutdown state.");
        }
    }

    public static IResult Request(ISystemShutdownRepository repository, HttpContext context)
    {
        try
        {
            var created = repository.Request(context.User.Identity?.Name);
            return created is null
                ? Results.Conflict(new { error = "A shutdown is already in progress." })
                : Results.Json(ToJson(created), statusCode: StatusCodes.Status201Created);
        }
        catch (Exception ex)
        {
            return Failed("Requesting a shutdown", ex, "Unable to request a shutdown.");
        }
    }

    private static object ToJson(SystemShutdownView view) => new
    {
        id = view.Id,
        requestedAt = Iso(view.RequestedAt),
        requestedBy = view.RequestedBy,
        state = view.State,
        restartedAt = view.RestartedAt is { } at ? Iso(at) : null
    };

    private static DateTime Utc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);

    private static string Iso(DateTime value) => Utc(value).ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'");

    private static IResult Failed(string action, Exception ex, string message)
    {
        DFLogger.LogOutput(DFLogLevel.ERROR, "Shutdown", $"{action} failed ({ex.GetType().Name}).");
        return Results.Json(new { error = message }, statusCode: StatusCodes.Status500InternalServerError);
    }
}
