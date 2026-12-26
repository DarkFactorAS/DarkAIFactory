using AiTeam.Tasks;

namespace AiDashboard.Tasks;

/// <summary>
/// Read-only version endpoint. Public (anonymous) because the app has an authenticated fallback policy
/// and the version must be readable without logging in.
/// </summary>
public static class VersionEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/api/version", Get).AllowAnonymous();
    }

    public static IResult Get(AppVersion version) => Results.Ok(new { version = version.Value });
}
