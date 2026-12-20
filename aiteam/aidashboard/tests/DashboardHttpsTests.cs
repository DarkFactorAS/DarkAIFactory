using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using AiDashboard.Auth;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace AiDashboard.Tests;

public sealed class DashboardHttpsTests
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

    [Fact]
    public async Task Production_ServesHttpsWithSelfSignedCertificate_AndLoginSucceeds()
    {
        var port = FreePort();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "production" });
        builder.Configuration[DashboardHttps.PortKey] = port.ToString();
        builder.UseDashboardHttps();
        builder.Services.AddDashboardAuthentication();
        builder.Services.AddSingleton<IDashboardLogin>(new OkLogin());
        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        AuthEndpoints.Map(app);
        await app.StartAsync();
        try
        {
            using var handler = new HttpClientHandler
            {
                ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator,
            };
            using var client = new HttpClient(handler) { BaseAddress = new Uri($"https://127.0.0.1:{port}") };

            var response = await client.PostAsJsonAsync("/api/auth/login", new { username = "thor", password = "secret12" });

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Contains(response.Headers.GetValues("Set-Cookie"),
                c => c.StartsWith(DashboardAuthentication.CookieName + "=", StringComparison.Ordinal) &&
                     c.Contains("secure", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }

    private static HttpClient InsecureClient() => new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator,
    });

    [Fact]
    public async Task Production_WithHttpPort_ServesPlainHttpWithoutRedirect()
    {
        var httpsPort = FreePort();
        var httpPort = FreePort();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "production" });
        builder.Configuration[DashboardHttps.PortKey] = httpsPort.ToString();
        builder.Configuration[DashboardHttps.HttpPortKey] = httpPort.ToString();
        builder.UseDashboardHttps();
        var app = builder.Build();
        app.MapGet("/api/health", () => Results.Ok());
        app.MapFallback(() => Results.Content("<html>spa</html>", "text/html"));
        await app.StartAsync();
        try
        {
            using var plain = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
            var health = await plain.GetAsync($"http://127.0.0.1:{httpPort}/api/health");
            Assert.Equal(HttpStatusCode.OK, health.StatusCode);
            var spa = await plain.GetAsync($"http://127.0.0.1:{httpPort}/some/spa/route");
            Assert.Equal(HttpStatusCode.OK, spa.StatusCode);
            Assert.Contains("spa", await spa.Content.ReadAsStringAsync());

            using var secure = InsecureClient();
            var secureHealth = await secure.GetAsync($"https://127.0.0.1:{httpsPort}/api/health");
            Assert.Equal(HttpStatusCode.OK, secureHealth.StatusCode);
        }
        finally
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }

    [Fact]
    public async Task Production_WithoutHttpPort_OnlyHttpsListens()
    {
        var port = FreePort();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "production" });
        builder.Configuration[DashboardHttps.PortKey] = port.ToString();
        builder.UseDashboardHttps();
        var app = builder.Build();
        app.MapGet("/ping", () => "pong");
        await app.StartAsync();
        try
        {
            using var plain = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
            try
            {
                var response = await plain.GetAsync($"http://127.0.0.1:{port}/ping");
                Assert.Null(response.Headers.Location);
                Assert.False(response.IsSuccessStatusCode, $"Plain HTTP unexpectedly succeeded with {(int)response.StatusCode}.");
                Assert.NotEqual(HttpStatusCode.TemporaryRedirect, response.StatusCode);
            }
            catch (Exception exception) when (exception is HttpRequestException or IOException)
            {
            }
        }
        finally
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }

    [Fact]
    public void Production_HttpPortEqualsHttpsPort_FailsAtStartup()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "production" });
        builder.Configuration[DashboardHttps.PortKey] = "9443";
        builder.Configuration[DashboardHttps.HttpPortKey] = "9443";

        var exception = Assert.Throws<InvalidOperationException>(() => builder.UseDashboardHttps());
        Assert.Contains("Http:Port", exception.Message);
        Assert.Contains("Https:Port", exception.Message);
        Assert.Contains("9443", exception.Message);
    }

    [Fact]
    public void SelfSignedCertificate_HasPrivateKey_AndCoversLocalhost()
    {
        using var certificate = DashboardHttps.CreateSelfSignedCertificate();

        Assert.True(certificate.HasPrivateKey);
        Assert.True(certificate.MatchesHostname("localhost"));
        Assert.True(certificate.NotAfter > DateTime.Now.AddMonths(11));
    }
}
