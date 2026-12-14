using System.Data.Common;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using AiDashboard.Agents;
using AiDashboard.Tasks;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace AiDashboard.Tests;

public sealed class LlmModelEndpointsTests
{
    private sealed class DuplicateException() : DbException("Duplicate entry 'x' for key 'uq_llm_models_provider_model'");

    private sealed class FakeRepository : ILlmModelRepository
    {
        public List<LlmModelItem> Rows { get; } = [];
        public List<(long Id, string Provider, string Model, string Name)> Agents { get; } = [];
        public bool ThrowDuplicate { get; set; }
        private long _next = 1;

        public FakeRepository()
        {
            Rows.Add(new(_next++, "Claude", "Default", "claude-a", true, 0, "active", []));
            Rows.Add(new(_next++, "Claude", "Opus", "claude-b", false, 10, "active", []));
            Rows.Add(new(_next++, "Copilot", "Default", "", true, 0, "active", []));
        }

        private LlmModelItem WithAgents(LlmModelItem r) => r with { Agents = AgentsUsing(r.Provider, r.Model) };

        public IReadOnlyList<LlmModelItem> List() => Rows.Select(WithAgents).ToList();
        public LlmModelItem? Find(long id) => Rows.Where(r => r.Id == id).Select(WithAgents).FirstOrDefault();

        public IReadOnlyList<LlmModelAgentRef> AgentsUsing(string provider, string model) =>
            Agents.Where(a => a.Provider == provider && a.Model == model)
                .Select(a => new LlmModelAgentRef(a.Id, a.Name)).ToList();

        public LlmModelItem Create(LlmModelWrite m)
        {
            if (ThrowDuplicate) throw new DuplicateException();
            var first = Rows.All(r => r.Provider != m.Provider);
            var row = new LlmModelItem(_next++, m.Provider, m.Name, m.Model, first, m.SortOrder, m.Status, []);
            Rows.Add(row);
            return row;
        }

        public LlmModelItem? Update(long id, LlmModelWrite m)
        {
            if (ThrowDuplicate) throw new DuplicateException();
            var i = Rows.FindIndex(r => r.Id == id);
            if (i < 0) return null;
            Rows[i] = Rows[i] with { Provider = m.Provider, Name = m.Name, Model = m.Model, SortOrder = m.SortOrder, Status = m.Status };
            return Find(id);
        }

        public bool Delete(long id) => Rows.RemoveAll(r => r.Id == id) > 0;

        public bool SetDefault(long id)
        {
            var row = Rows.FirstOrDefault(r => r.Id == id && r.Status == "active");
            if (row is null) return false;
            for (var i = 0; i < Rows.Count; i++)
            {
                if (Rows[i].Provider == row.Provider) Rows[i] = Rows[i] with { IsDefault = Rows[i].Id == id };
            }
            return true;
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
        builder.Services.AddSingleton<ILlmModelRepository>(repo);
        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        LlmModelEndpoints.Map(app);
        await app.StartAsync();
        return (app, new HttpClient { BaseAddress = new Uri(app.Urls.First()) }, repo);
    }

    private static HttpRequestMessage Send(HttpMethod method, string url, bool auth = true, object? body = null)
    {
        var message = new HttpRequestMessage(method, url);
        if (body is not null) message.Content = JsonContent.Create(body);
        if (auth) message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", TestAuthHandler.Token);
        return message;
    }

    private static object Body(string? provider, string? name, string? model, string? status = null, int? sort = null) =>
        new { provider, name, model, status, sortOrder = sort };

    [Theory]
    [InlineData("GET", "/api/llm-models")]
    [InlineData("POST", "/api/llm-models")]
    [InlineData("PUT", "/api/llm-models/1")]
    [InlineData("DELETE", "/api/llm-models/1")]
    [InlineData("POST", "/api/llm-models/1/default")]
    public async Task EndpointsRequireLogin(string method, string url)
    {
        var (app, client, repo) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var response = await client.SendAsync(Send(new HttpMethod(method), url, false, new { }));
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(3, repo.Rows.Count);
    }

    [Fact]
    public async Task ListIncludesAgentsAndCount()
    {
        var (app, client, repo) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        repo.Agents.Add((7, "Claude", "claude-b", "Builder"));
        var json = await (await client.SendAsync(Send(HttpMethod.Get, "/api/llm-models"))).Content.ReadFromJsonAsync<JsonElement>();
        var opus = json.EnumerateArray().Single(e => e.GetProperty("name").GetString() == "Opus");
        Assert.Equal(1, opus.GetProperty("agentCount").GetInt32());
        Assert.Equal("Builder", opus.GetProperty("agents")[0].GetProperty("name").GetString());
    }

    [Theory]
    [InlineData("Gemini", "n", "m")]
    [InlineData(null, "n", "m")]
    [InlineData("Claude", "", "m")]
    [InlineData("Claude", "n", " ")]
    [InlineData("Claude", null, "m")]
    public async Task CreateValidatesInput(string? provider, string? name, string? model)
    {
        var (app, client, repo) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var response = await client.SendAsync(Send(HttpMethod.Post, "/api/llm-models", body: Body(provider, name, model)));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(3, repo.Rows.Count);
    }

    [Fact]
    public async Task CreateRejectsInvalidStatus()
    {
        var (app, client, _) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var response = await client.SendAsync(Send(HttpMethod.Post, "/api/llm-models", body: Body("Claude", "n", "m", "bogus")));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task CreateReturns201AndIsNotDefaultWhenProviderHasRows()
    {
        var (app, client, _) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var response = await client.SendAsync(Send(HttpMethod.Post, "/api/llm-models", body: Body("claude", "New", "claude-new")));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Claude", json.GetProperty("provider").GetString());
        Assert.False(json.GetProperty("isDefault").GetBoolean());
        Assert.Equal("active", json.GetProperty("status").GetString());
    }

    [Fact]
    public async Task FirstRowOfProviderBecomesDefault()
    {
        var (app, client, repo) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        repo.Rows.RemoveAll(r => r.Provider == "Copilot");
        var response = await client.SendAsync(Send(HttpMethod.Post, "/api/llm-models", body: Body("Copilot", "GPT", "gpt-5")));
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(json.GetProperty("isDefault").GetBoolean());
    }

    [Fact]
    public async Task CreateDuplicateReturns409()
    {
        var (app, client, repo) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        repo.ThrowDuplicate = true;
        var response = await client.SendAsync(Send(HttpMethod.Post, "/api/llm-models", body: Body("Claude", "Opus", "x")));
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task UpdateDuplicateReturns409()
    {
        var (app, client, repo) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        repo.ThrowDuplicate = true;
        var response = await client.SendAsync(Send(HttpMethod.Put, "/api/llm-models/2", body: Body("Claude", "Default", "claude-b")));
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task UpdateMissingReturns404()
    {
        var (app, client, _) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var response = await client.SendAsync(Send(HttpMethod.Put, "/api/llm-models/99", body: Body("Claude", "n", "m")));
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task UpdateValidatesInput()
    {
        var (app, client, _) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var response = await client.SendAsync(Send(HttpMethod.Put, "/api/llm-models/2", body: Body("Claude", "", "m")));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task ChangingModelWhileAgentsUseItReturns409WithAgents()
    {
        var (app, client, repo) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        repo.Agents.Add((7, "Claude", "claude-b", "Builder"));
        var response = await client.SendAsync(Send(HttpMethod.Put, "/api/llm-models/2", body: Body("Claude", "Opus", "claude-changed")));
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Builder", json.GetProperty("agents")[0].GetProperty("name").GetString());
        Assert.Equal("claude-b", repo.Rows[1].Model);
    }

    [Fact]
    public async Task ChangingModelWithoutAgentsIsAllowed()
    {
        var (app, client, repo) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var response = await client.SendAsync(Send(HttpMethod.Put, "/api/llm-models/2", body: Body("Claude", "Opus", "claude-changed")));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("claude-changed", repo.Rows[1].Model);
    }

    [Fact]
    public async Task ChangingNameStatusAndSortOrderIsAllowedWhileAgentsUseIt()
    {
        var (app, client, repo) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        repo.Agents.Add((7, "Claude", "claude-b", "Builder"));
        var response = await client.SendAsync(Send(HttpMethod.Put, "/api/llm-models/2", body: Body("Claude", "Renamed", "claude-b", "inactive", 99)));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Renamed", json.GetProperty("name").GetString());
        Assert.Equal("inactive", json.GetProperty("status").GetString());
        Assert.Equal(99, json.GetProperty("sortOrder").GetInt32());
        Assert.Equal("Builder", json.GetProperty("agents")[0].GetProperty("name").GetString());
    }

    [Theory]
    [InlineData("inactive")]
    public async Task DefaultCannotBeDeactivated(string status)
    {
        var (app, client, repo) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var response = await client.SendAsync(Send(HttpMethod.Put, "/api/llm-models/1", body: Body("Claude", "Default", "claude-a", status)));
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("default", await response.Content.ReadAsStringAsync());
        Assert.Equal("active", repo.Rows[0].Status);
    }

    [Theory]
    [InlineData("/api/llm-models/2", "PUT")]
    [InlineData("/api/llm-models", "POST")]
    public async Task PausedStatusReturns400(string url, string method)
    {
        var (app, client, repo) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var response = await client.SendAsync(Send(new HttpMethod(method), url, body: Body("Claude", "Other", "claude-x", "paused")));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("active", repo.Rows[1].Status);
    }

    [Fact]
    public async Task DeleteWorks()
    {
        var (app, client, repo) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var response = await client.SendAsync(Send(HttpMethod.Delete, "/api/llm-models/2"));
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.DoesNotContain(repo.Rows, r => r.Id == 2);
    }

    [Fact]
    public async Task DeleteMissingReturns404()
    {
        var (app, client, _) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(Send(HttpMethod.Delete, "/api/llm-models/99"))).StatusCode);
    }

    [Fact]
    public async Task DeleteDefaultReturns409()
    {
        var (app, client, repo) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var response = await client.SendAsync(Send(HttpMethod.Delete, "/api/llm-models/1"));
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("default", await response.Content.ReadAsStringAsync());
        Assert.Contains(repo.Rows, r => r.Id == 1);
    }

    [Fact]
    public async Task DeleteUsedByAgentsReturns409WithAgents()
    {
        var (app, client, repo) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        repo.Agents.Add((7, "Claude", "claude-b", "Builder"));
        var response = await client.SendAsync(Send(HttpMethod.Delete, "/api/llm-models/2"));
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Builder", json.GetProperty("agents")[0].GetProperty("name").GetString());
        Assert.Contains(repo.Rows, r => r.Id == 2);
    }

    [Fact]
    public async Task DeleteIgnoresAgentsOfOtherProvider()
    {
        var (app, client, repo) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        repo.Agents.Add((7, "Copilot", "claude-b", "Builder"));
        Assert.Equal(HttpStatusCode.NoContent, (await client.SendAsync(Send(HttpMethod.Delete, "/api/llm-models/2"))).StatusCode);
    }

    [Fact]
    public async Task SetDefaultSwitchesDefaultWithinProvider()
    {
        var (app, client, repo) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var response = await client.SendAsync(Send(HttpMethod.Post, "/api/llm-models/2/default"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(repo.Rows[0].IsDefault);
        Assert.True(repo.Rows[1].IsDefault);
        Assert.True(repo.Rows[2].IsDefault); // other provider untouched
    }

    [Theory]
    [InlineData("paused")]
    [InlineData("inactive")]
    public async Task SetDefaultRequiresActive(string status)
    {
        var (app, client, repo) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        repo.Rows[1] = repo.Rows[1] with { Status = status };
        var response = await client.SendAsync(Send(HttpMethod.Post, "/api/llm-models/2/default"));
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.True(repo.Rows[0].IsDefault);
    }

    [Fact]
    public async Task SetDefaultMissingReturns404()
    {
        var (app, client, _) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(Send(HttpMethod.Post, "/api/llm-models/99/default"))).StatusCode);
    }
}
