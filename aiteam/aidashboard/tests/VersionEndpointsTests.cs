using System.Net;
using System.Text.Json;
using AiDashboard.Auth;
using AiDashboard.Tasks;
using AiTeam.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace AiDashboard.Tests;

public sealed class VersionEndpointsTests
{
    private static async Task<(WebApplication App, HttpClient Client)> StartAsync(AppVersion version)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddDashboardAuthentication(null);
        builder.Services.AddSingleton(version);
        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        VersionEndpoints.Map(app);
        await app.StartAsync();
        return (app, new HttpClient { BaseAddress = new Uri(app.Urls.First()) });
    }

    [Theory]
    [InlineData("abc1234", "abc1234")]
    [InlineData(null, "dev")]
    public async Task Get_ReturnsVersionWithoutLogin(string? informational, string expected)
    {
        var (app, client) = await StartAsync(new AppVersion(informational, null));
        await using var _ = app;
        using var __ = client;

        var response = await client.GetAsync("/api/version");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var root = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(expected, root.GetProperty("version").GetString());
    }
}
