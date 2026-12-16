using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using AiDashboard.Tasks;
using AiDashboard.Templates;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace AiDashboard.Tests;

public sealed class TaskTemplateEndpointsTests
{
    private sealed class FakeRepository : ITaskTemplateRepository
    {
        public List<TaskTemplateView> Items { get; } = [new(1, "Bug", "Fix it", "task")];

        public IReadOnlyList<TaskTemplateView> List() => Items.ToList();

        private bool Taken(string name, long exceptId) =>
            Items.Any(t => t.Id != exceptId && string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));

        public TemplateWriteResult Create(string name, string description, string mode)
        {
            if (Taken(name, 0)) return new(TemplateWriteStatus.Duplicate);
            var item = new TaskTemplateView(Items.Max(t => t.Id) + 1, name, description, mode);
            Items.Add(item);
            return new(TemplateWriteStatus.Ok, item);
        }

        public TemplateWriteResult Update(long id, string name, string description, string mode)
        {
            var existing = Items.FirstOrDefault(t => t.Id == id);
            if (existing is null) return new(TemplateWriteStatus.NotFound);
            if (Taken(name, id)) return new(TemplateWriteStatus.Duplicate);
            var updated = new TaskTemplateView(id, name, description, mode);
            Items[Items.IndexOf(existing)] = updated;
            return new(TemplateWriteStatus.Ok, updated);
        }

        public TemplateWriteResult Delete(long id)
        {
            var existing = Items.FirstOrDefault(t => t.Id == id);
            if (existing is null) return new(TemplateWriteStatus.NotFound);
            Items.Remove(existing);
            return new(TemplateWriteStatus.Ok);
        }
    }

    private static async Task<(WebApplication App, HttpClient Client, FakeRepository Repo)> StartAsync()
    {
        var repo = new FakeRepository();
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddAuthentication(TestAuthHandler.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(TestAuthHandler.SchemeName, _ => { });
        builder.Services.AddAuthorization();
        builder.Services.AddSingleton<ITaskTemplateRepository>(repo);
        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        TaskTemplateEndpoints.Map(app);
        await app.StartAsync();
        return (app, new HttpClient { BaseAddress = new Uri(app.Urls.First()) }, repo);
    }

    private static HttpRequestMessage Send(HttpMethod method, string url, bool auth, object? body = null)
    {
        var message = new HttpRequestMessage(method, url);
        if (body is not null) message.Content = JsonContent.Create(body);
        if (auth) message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", TestAuthHandler.Token);
        return message;
    }

    private static object Body(string name = "Idea", string description = "Do it", string? mode = "task") =>
        new { name, description, mode };

    [Fact]
    public async Task GetWorksWithoutLogin()
    {
        var (app, client, _) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var json = await client.GetFromJsonAsync<JsonElement>("/api/task-templates");
        Assert.Equal("Bug", json[0].GetProperty("name").GetString());
        Assert.Equal("task", json[0].GetProperty("mode").GetString());
    }

    [Theory]
    [InlineData("POST", "/api/task-templates")]
    [InlineData("PUT", "/api/task-templates/1")]
    [InlineData("DELETE", "/api/task-templates/1")]
    public async Task WritesNeedLogin(string method, string url)
    {
        var (app, client, repo) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var response = await client.SendAsync(Send(new HttpMethod(method), url, false, Body()));
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Single(repo.Items);
    }

    [Fact]
    public async Task CreateReturns201WithLocationAndNormalisedMode()
    {
        var (app, client, repo) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var response = await client.SendAsync(Send(HttpMethod.Post, "/api/task-templates", true, Body("  Idea ", " Do it ", "SPARRING")));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal("/api/task-templates/2", response.Headers.Location?.ToString());
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Idea", json.GetProperty("name").GetString());
        Assert.Equal("sparring", json.GetProperty("mode").GetString());
        Assert.Equal(2, repo.Items.Count);
    }

    [Fact]
    public async Task UpdateReturns200()
    {
        var (app, client, repo) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var response = await client.SendAsync(Send(HttpMethod.Put, "/api/task-templates/1", true, Body("Renamed", "New", "Task")));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Renamed", repo.Items[0].Name);
        Assert.Equal("task", repo.Items[0].Mode);
    }

    [Fact]
    public async Task DeleteReturns204()
    {
        var (app, client, repo) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var response = await client.SendAsync(Send(HttpMethod.Delete, "/api/task-templates/1", true));
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Empty(repo.Items);
    }

    [Fact]
    public async Task InvalidInputReturns400()
    {
        var (app, client, repo) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        object[] bodies =
        [
            Body(name: " "), Body(name: new string('a', 256)),
            Body(description: " "), Body(description: new string('a', 20001)),
            Body(mode: "chat"), Body(mode: null)
        ];
        foreach (var body in bodies)
        {
            foreach (var method in new[] { HttpMethod.Post, HttpMethod.Put })
            {
                var url = method == HttpMethod.Post ? "/api/task-templates" : "/api/task-templates/1";
                var response = await client.SendAsync(Send(method, url, true, body));
                Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            }
        }

        var missing = await client.SendAsync(Send(HttpMethod.Post, "/api/task-templates", true));
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        Assert.Single(repo.Items);
    }

    [Fact]
    public async Task DuplicateNameIgnoringCaseReturns409()
    {
        var (app, client, repo) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var create = await client.SendAsync(Send(HttpMethod.Post, "/api/task-templates", true, Body("BUG")));
        Assert.Equal(HttpStatusCode.Conflict, create.StatusCode);
        repo.Create("Other", "x", "task");
        var update = await client.SendAsync(Send(HttpMethod.Put, "/api/task-templates/2", true, Body("bug")));
        Assert.Equal(HttpStatusCode.Conflict, update.StatusCode);
    }

    [Fact]
    public async Task UnknownIdReturns404()
    {
        var (app, client, _) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var put = await client.SendAsync(Send(HttpMethod.Put, "/api/task-templates/99", true, Body()));
        Assert.Equal(HttpStatusCode.NotFound, put.StatusCode);
        var delete = await client.SendAsync(Send(HttpMethod.Delete, "/api/task-templates/99", true));
        Assert.Equal(HttpStatusCode.NotFound, delete.StatusCode);
    }
}
