using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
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

    [Fact]
    public async Task Production_PlainHttpOnHttpsPort_RedirectsToHttps()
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
            var redirect = await plain.GetAsync($"http://localhost:{port}/ping?x=1");

            Assert.Equal(HttpStatusCode.TemporaryRedirect, redirect.StatusCode);
            Assert.Equal(new Uri($"https://localhost:{port}/ping?x=1"), redirect.Headers.Location);

            using var handler = new HttpClientHandler
            {
                ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator,
            };
            using var secure = new HttpClient(handler);
            Assert.Equal("pong", await secure.GetStringAsync(redirect.Headers.Location));
        }
        finally
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }

    [Fact]
    public async Task Production_PlainHttpWithOversizedRequestHead_IsRejected()
    {
        var port = FreePort();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "production" });
        builder.Configuration[DashboardHttps.PortKey] = port.ToString();
        builder.UseDashboardHttps();
        var app = builder.Build();
        await app.StartAsync();
        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, port);
            var request = $"GET /{new string('a', 8 * 1024)} HTTP/1.1\r\nHost: localhost:{port}\r\n\r\n";
            await client.GetStream().WriteAsync(Encoding.ASCII.GetBytes(request));

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var response = new byte["HTTP/1.1 400 Bad Request".Length];
            var offset = 0;
            while (offset < response.Length)
            {
                var read = await client.GetStream().ReadAsync(response.AsMemory(offset), timeout.Token);
                if (read == 0)
                {
                    break;
                }
                offset += read;
            }

            Assert.Equal("HTTP/1.1 400 Bad Request", Encoding.ASCII.GetString(response, 0, offset));
        }
        finally
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }

    [Fact]
    public async Task Production_PlainHttpStalledRequestHead_IsClosed()
    {
        var port = FreePort();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "production" });
        builder.Configuration[DashboardHttps.PortKey] = port.ToString();
        builder.UseDashboardHttps();
        var app = builder.Build();
        await app.StartAsync();
        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, port);
            await client.GetStream().WriteAsync("G"u8.ToArray());

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var response = new byte[1];
            try
            {
                Assert.Equal(0, await client.GetStream().ReadAsync(response, timeout.Token));
            }
            catch (IOException exception) when (
                exception.InnerException is SocketException { SocketErrorCode: SocketError.ConnectionReset })
            {
            }
        }
        finally
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }

    [Theory]
    [InlineData("GET / HTTP/1.1\r\nHost: localhost:8281", "https://localhost:8281/")]
    [InlineData("GET /tasks?id=2 HTTP/1.1\r\nhost: 10.0.0.5:8281", "https://10.0.0.5:8281/tasks?id=2")]
    [InlineData("GET //evil.example/ HTTP/1.1\r\nHost: localhost:8281", "https://localhost:8281/")]
    [InlineData("GET / HTTP/1.1\r\nHost: evil.example/x", null)]
    [InlineData("GET / HTTP/1.1", null)]
    [InlineData("GET /bad\rX-Injected:\n HTTP/1.1\r\nHost: localhost:8281", null)]
    [InlineData("GET /bad\u0001path HTTP/1.1\r\nHost: localhost:8281", null)]
    [InlineData("GET /bad\u007fpath HTTP/1.1\r\nHost: localhost:8281", null)]
    [InlineData("garbage", null)]
    public void PlainHttpRedirect_BuildLocation(string head, string? expected) =>
        Assert.Equal(expected, PlainHttpRedirect.BuildLocation(head));

    [Fact]
    public void SelfSignedCertificate_HasPrivateKey_AndCoversLocalhost()
    {
        using var certificate = DashboardHttps.CreateSelfSignedCertificate();

        Assert.True(certificate.HasPrivateKey);
        Assert.True(certificate.MatchesHostname("localhost"));
        Assert.True(certificate.NotAfter > DateTime.Now.AddMonths(11));
    }
}
