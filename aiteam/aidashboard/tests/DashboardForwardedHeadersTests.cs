using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using AiDashboard.Auth;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace AiDashboard.Tests;

public sealed class DashboardForwardedHeadersTests
{
    private sealed class OkLogin : IDashboardLogin
    {
        public Task<DashboardLoginResult> LoginAsync(string username, string password, CancellationToken cancellationToken) =>
            Task.FromResult(new DashboardLoginResult(DashboardLoginStatus.Ok, username, 1));
    }

    private sealed class RemoteAddressStartupFilter(IPAddress address) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, nextMiddleware) =>
            {
                context.Connection.RemoteIpAddress = address;
                return nextMiddleware();
            });
            next(app);
        };
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static async Task<HttpResponseMessage> LoginOverHttpAsync(bool trustAll, bool sendForwardedProto, IPAddress? remoteAddress = null)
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

        if (remoteAddress is not null)
        {
            // Registered first so it runs before the host's forwarded-header processing: simulates a
            // non-loopback sender deterministically, without needing a real network interface.
            builder.Services.AddTransient<IStartupFilter>(_ => new RemoteAddressStartupFilter(remoteAddress));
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
            using var request = new HttpRequestMessage(HttpMethod.Post, $"http://127.0.0.1:{httpPort}/api/auth/login")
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
        // Simulate a non-loopback sender so the "no TrustAll" path is exercised in every environment.
        using var response = await LoginOverHttpAsync(trustAll: false, sendForwardedProto: true, IPAddress.Parse("203.0.113.10"));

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
