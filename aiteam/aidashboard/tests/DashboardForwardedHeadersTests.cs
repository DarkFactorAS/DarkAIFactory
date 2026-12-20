using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using AiDashboard.Auth;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace AiDashboard.Tests;

public sealed class DashboardForwardedHeadersTests
{
    private sealed class OkLogin : IDashboardLogin
    {
        public Task<DashboardLoginResult> LoginAsync(string username, string password, CancellationToken cancellationToken) =>
            Task.FromResult(new DashboardLoginResult(DashboardLoginStatus.Ok, username, 1));
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static async Task<HttpResponseMessage> LoginOverHttpAsync(bool trustAll, bool sendForwardedProto, string host = "127.0.0.1")
    {
        var httpsPort = FreePort();
        var httpPort = FreePort();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "production" });
        builder.Configuration[DashboardHttps.PortKey] = httpsPort.ToString();
        builder.Configuration[DashboardHttps.HttpPortKey] = httpPort.ToString();
        if (trustAll)
        {
            builder.Configuration[DashboardForwardedHeaders.TrustAllKey] = "true";
        }

        builder.UseDashboardHttps();
        builder.AddDashboardForwardedHeaders();
        builder.Services.AddDashboardAuthentication();
        builder.Services.AddSingleton<IDashboardLogin>(new OkLogin());
        var app = builder.Build();
        app.UseDashboardForwardedHeaders();
        app.UseAuthentication();
        app.UseAuthorization();
        AuthEndpoints.Map(app);
        await app.StartAsync();
        try
        {
            using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
            using var request = new HttpRequestMessage(HttpMethod.Post, $"http://{host}:{httpPort}/api/auth/login")
            {
                Content = JsonContent.Create(new { username = "thor", password = "secret12" }),
            };
            if (sendForwardedProto)
            {
                request.Headers.Add("X-Forwarded-Proto", "https");
            }

            return await client.SendAsync(request);
        }
        finally
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }

    private static string? NonLoopbackAddress() =>
        System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Select(a => a.Address)
            .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a))
            ?.ToString();

    private static bool HasAuthCookie(HttpResponseMessage response) =>
        response.Headers.TryGetValues("Set-Cookie", out var cookies) &&
        cookies.Any(c => c.StartsWith(DashboardAuthentication.CookieName + "=", StringComparison.Ordinal));

    [Fact]
    public async Task HttpPort_LoginWithForwardedProtoHttps_AndTrustAll_Succeeds()
    {
        using var response = await LoginOverHttpAsync(trustAll: true, sendForwardedProto: true);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains(response.Headers.GetValues("Set-Cookie"),
            c => c.StartsWith(DashboardAuthentication.CookieName + "=", StringComparison.Ordinal) &&
                 c.Contains("secure", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task HttpPort_LoginWithForwardedProto_WithoutTrustAll_IsRefused()
    {
        // The existing Http:Port setup always trusts loopback senders, so connect from a non-loopback
        // address to exercise the "no TrustAll" path. Without such an interface the case cannot be built.
        var host = NonLoopbackAddress();
        if (host is null)
        {
            return;
        }

        using var response = await LoginOverHttpAsync(trustAll: false, sendForwardedProto: true, host);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.False(HasAuthCookie(response));
    }

    [Fact]
    public async Task HttpPort_LoginWithoutForwardedProto_IsRefused()
    {
        using var response = await LoginOverHttpAsync(trustAll: true, sendForwardedProto: false);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }
}
