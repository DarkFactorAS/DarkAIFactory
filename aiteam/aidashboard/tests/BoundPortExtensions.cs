using Microsoft.AspNetCore.Builder;

namespace AiDashboard.Tests;

internal static class BoundPortExtensions
{
    /// <summary>
    /// Returns the port a started app listens on for the given scheme. Tests bind port 0 and read the port
    /// back, because picking a free port up front lets a parallel test take it before the app binds.
    /// </summary>
    public static int BoundPort(this WebApplication app, string scheme) =>
        app.Urls.Select(url => new Uri(url)).Single(uri => uri.Scheme == scheme).Port;
}
