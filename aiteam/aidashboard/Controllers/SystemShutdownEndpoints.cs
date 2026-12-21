using AiDashboard.Shutdown;
using DFCommonLib.Logger;

namespace AiDashboard.Tasks;

/// <summary>
/// Shutdown is a persistent pause: GET reports the latest request, the latest pause and the live agent instances (public); POST records a new request
/// (login required). The dashboard only writes the request to the database; it never touches Docker.
/// </summary>
public static class SystemShutdownEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/system/shutdown", Get);
        app.MapPost("/api/system/shutdown", Request).RequireAuthorization();
        app.MapPost("/api/system/resume", Resume).RequireAuthorization();
    }

    public static IResult Get(ISystemShutdownRepository repository)
    {
        try
        {
            var latest = repository.GetLatest();
            var instances = repository.GetLiveInstances();
            var pause = repository.GetLatestPause();
            var paused = pause is { ResumedAt: null } && instances.All(i => i.State == "Paused");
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
                pause = pause is null ? null : PauseJson(pause),
                agentsPaused = paused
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
                ? Results.Conflict(new { error = "Agents are already paused." })
                : Results.Json(ToJson(created), statusCode: StatusCodes.Status201Created);
        }
        catch (Exception ex)
        {
            return Failed("Requesting a shutdown", ex, "Unable to request a shutdown.");
        }
    }

    public static IResult Resume(ISystemShutdownRepository repository, HttpContext context)
    {
        try
        {
            var resumed = repository.Resume(context.User.Identity?.Name);
            return resumed is null
                ? Results.Conflict(new { error = "Agents are not paused." })
                : Results.Ok(PauseJson(resumed));
        }
        catch (Exception ex)
        {
            return Failed("Resuming the agents", ex, "Unable to resume the agents.");
        }
    }

    private static object PauseJson(SystemPauseView view) => new
    {
        id = view.Id,
        pausedAt = Iso(view.PausedAt),
        pausedBy = view.PausedBy,
        resumedAt = view.ResumedAt is { } at ? Iso(at) : null,
        resumedBy = view.ResumedBy
    };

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
        DashboardLog.LogOutput(DFLogLevel.ERROR, "Shutdown", $"{action} failed ({ex.GetType().Name}).");
        return Results.Json(new { error = message }, statusCode: StatusCodes.Status500InternalServerError);
    }
}
