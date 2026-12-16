using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using AiDashboard.Agents;
using AiDashboard.Tasks;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace AiDashboard.Tests;

public sealed class AgentEndpointsTests
{
    private sealed class FakeRepository : IAgentDefinitionRepository
    {
        public List<(AgentView View, bool Deleted)> Rows { get; } = [];
        public string[] Projects { get; set; } = ["DFAI", "OTHER"];
        public List<LlmModelView> Models { get; } =
        [
            new("Claude", "Default (Sonnet 5.5)", "claude-sonnet-5-5", true),
            new("Claude", "Opus 5.5", "claude-opus-5-5", false),
            new("Copilot", "Default", "", true),
            new("Copilot", "GPT-5", "gpt-5", false),
            new("Claude", "Paused", "claude-paused", false, "paused"),
            new("Claude", "Inactive", "claude-inactive", false, "inactive"),
        ];

        public IReadOnlyList<LlmModelView> ListModels(long? includeAgentId = null)
        {
            var current = includeAgentId is { } id ? Find(id) : null;
            return Models.Where(m => m.Status == "active" ||
                (current is not null && m.LlmProvider == current.LlmProvider && m.Model == current.LlmModel)).ToList();
        }

        public IReadOnlyList<AgentView> List() => Rows.Where(r => !r.Deleted).Select(r => r.View).ToList();
        public AgentView? Find(long id) => List().FirstOrDefault(a => a.Id == id);
        public bool NameExists(string name, long? excludeId) =>
            List().Any(a => a.Name == name && a.Id != excludeId);
        public IReadOnlyList<string> ListProjectKeys() => Projects;
        public IReadOnlyDictionary<string, string> ListJiraProjectKeys() => ListProjectKeys().ToDictionary(k => k, k => k);
        public IReadOnlyList<string> ListBuilderProjectKeys() => Projects;
        public IReadOnlyList<string> ExistingProjectKeys(IReadOnlyCollection<string> keys) =>
            Projects.Where(p => keys.Contains(p, StringComparer.OrdinalIgnoreCase)).ToList();

        public AgentView Create(AgentWrite w)
        {
            var view = ToView(Rows.Count + 1, w);
            Rows.Add((view, false));
            return view;
        }

        public AgentView? Update(long id, AgentWrite w)
        {
            var index = Rows.FindIndex(r => r.View.Id == id && !r.Deleted);
            if (index < 0) return null;
            Rows[index] = (ToView(id, w), false);
            return Rows[index].View;
        }

        public bool SetEnabled(long id, bool enabled)
        {
            var index = Rows.FindIndex(r => r.View.Id == id && !r.Deleted);
            if (index < 0) return false;
            Rows[index] = (Rows[index].View with { Enabled = enabled }, false);
            return true;
        }

        public Task ReorderAsync(IReadOnlyList<long> ids, CancellationToken cancellationToken = default)
        {
            var active = Rows.Where(r => !r.Deleted).Select(r => r.View.Id).ToList();
            var order = ids.Concat(active.Where(id => !ids.Contains(id))).ToList();
            for (var i = 0; i < order.Count; i++)
            {
                var index = Rows.FindIndex(r => r.View.Id == order[i] && !r.Deleted);
                Rows[index] = (Rows[index].View with { SortOrder = i }, false);
            }

            Rows.Sort((a, b) => (a.View.SortOrder ?? int.MaxValue).CompareTo(b.View.SortOrder ?? int.MaxValue));
            return Task.CompletedTask;
        }
        public bool SoftDelete(long id)
        {
            var index = Rows.FindIndex(r => r.View.Id == id && !r.Deleted);
            if (index < 0) return false;
            Rows[index] = (Rows[index].View with { Enabled = false }, true);
            return true;
        }

        private static AgentView ToView(long id, AgentWrite w) => new(
            id, w.Name, w.Role, w.Behavior, w.LlmProvider, w.LlmModel, w.Enabled, DateTime.UtcNow, DateTime.UtcNow,
            w.Capabilities, w.Projects, null, w.Container, w.PollIntervalSeconds ?? 30, null, w.AllProjects);
    }

    private static int Status(IResult result) => ((IStatusCodeHttpResult)result).StatusCode!.Value;
    private static object? Value(IResult result) => ((IValueHttpResult)result).Value;
    private static string Error(IResult result) =>
        (string)Value(result)!.GetType().GetProperty("error")!.GetValue(Value(result))!;

    private static AgentRequest Valid(string name = "Agent") =>
        new(name, "Role", "Behavior", "Claude", null, null, null, ["DFAI"]);

    [Fact]
    public void Create_NormalisesAndWritesAllCapabilities()
    {
        var repository = new FakeRepository();
        var request = Valid(" Dev ") with
        {
            LlmProvider = "copilot", LlmModel = " ",
            Capabilities = [new("builder", true)], Projects = ["dfai", "DFAI"]
        };
        var result = AgentEndpoints.Create(repository, request);

        Assert.Equal(201, Status(result));
        var agent = (AgentView)Value(result)!;
        Assert.Equal("Dev", agent.Name);
        Assert.Equal("Copilot", agent.LlmProvider);
        Assert.Null(agent.LlmModel);
        Assert.False(agent.Enabled);
        Assert.Equal(AgentEndpoints.Capabilities.Length, agent.Capabilities.Count);
        Assert.Single(agent.Capabilities, c => c.Enabled && c.Capability == "Builder");
        Assert.Equal(["DFAI"], agent.Projects);
    }

    public static TheoryData<AgentRequest?, string> InvalidRequests => new()
    {
        { null, "request body" },
        { Valid() with { Name = "  " }, "name is required" },
        { Valid() with { Name = new string('x', 256) }, "name is required" },
        { Valid() with { Role = null }, "role is required" },
        { Valid() with { Behavior = "" }, "behavior is required" },
        { Valid() with { Behavior = new string('x', 8001) }, "at most 8000" },
        { Valid() with { LlmProvider = "OpenAI" }, "Claude or Copilot" },
        { Valid() with { LlmProvider = null }, "Claude or Copilot" },
        { Valid() with { LlmModel = new string('x', 256) }, "llmModel" },
        { Valid() with { LlmModel = "gpt-5" }, "not a known Claude model" },
        { Valid() with { LlmModel = "unknown" }, "not a known Claude model" },
        { Valid() with { Container = "aiagent-9" }, "container" },
        { Valid() with { Capabilities = [new("Deploy", true)] }, "capability must be" },
        { Valid() with { Capabilities = [new("Jira", true), new("jira", false)] }, "more than once" },
        { Valid() with { Projects = ["NOPE"] }, "Unknown project key(s): NOPE" },
        { Valid() with { Projects = [" "] }, "must not be empty" },
    };

    [Theory]
    [MemberData(nameof(InvalidRequests))]
    public void Create_RejectsInvalidInput(AgentRequest? request, string message)
    {
        var repository = new FakeRepository();
        var result = AgentEndpoints.Create(repository, request);

        Assert.Equal(400, Status(result));
        Assert.Contains(message, Error(result));
        Assert.Empty(repository.Rows);
    }

    [Fact]
    public void Create_AllProjects_IgnoresRequestedProjects()
    {
        var repository = new FakeRepository();
        var result = AgentEndpoints.Create(repository, Valid() with { AllProjects = true, Projects = ["UNKNOWN"] });

        Assert.Equal(201, Status(result));
        var agent = (AgentView)Value(result)!;
        Assert.True(agent.AllProjects);
        Assert.Empty(agent.Projects);
    }

    [Fact]
    public void Create_WithoutAllProjects_KeepsProjectValidation()
    {
        var repository = new FakeRepository();
        Assert.Equal(400, Status(AgentEndpoints.Create(repository, Valid() with { Projects = ["UNKNOWN"] })));
        var agent = (AgentView)Value(AgentEndpoints.Create(repository, Valid()))!;
        Assert.False(agent.AllProjects);
        Assert.Equal(["DFAI"], agent.Projects);
    }

    [Fact]
    public void Update_AllProjects_PassesFlagAndEmptyProjects()
    {
        var repository = new FakeRepository();
        AgentEndpoints.Create(repository, Valid("A"));
        var result = AgentEndpoints.Update(repository, 1, Valid("A") with { AllProjects = true });

        Assert.Equal(200, Status(result));
        var agent = (AgentView)Value(result)!;
        Assert.True(agent.AllProjects);
        Assert.Empty(agent.Projects);
    }

    [Fact]
    public void ListModels_ReturnsModelsFromRepository()
    {
        var repository = new FakeRepository();
        var result = AgentEndpoints.ListModels(repository);

        Assert.Equal(200, Status(result));
        Assert.Equal(repository.Models.Where(m => m.Status == "active").ToList(), Value(result));
    }

    private static void AddAgentWithModel(FakeRepository repository, string model) =>
        repository.Rows.Add((new AgentView(1, "A", "Role", "Behavior", "Claude", model, false,
            DateTime.UtcNow, DateTime.UtcNow, [], ["DFAI"], null), false));

    [Fact]
    public void Create_RejectsPausedAndInactiveModels()
    {
        var repository = new FakeRepository();
        Assert.Equal(400, Status(AgentEndpoints.Create(repository, Valid() with { LlmModel = "claude-paused" })));
        Assert.Equal(400, Status(AgentEndpoints.Create(repository, Valid() with { LlmModel = "claude-inactive" })));
    }

    [Fact]
    public void Update_AllowsUnchangedPausedModelButNotNewOne()
    {
        var repository = new FakeRepository();
        AddAgentWithModel(repository, "claude-paused");

        Assert.Equal(200, Status(AgentEndpoints.Update(repository, 1, Valid("A") with { LlmModel = "claude-paused" })));
        Assert.Equal(400, Status(AgentEndpoints.Update(repository, 1, Valid("A") with { LlmModel = "claude-inactive" })));
        Assert.Equal(200, Status(AgentEndpoints.Update(repository, 1, Valid("A") with { LlmModel = null })));
    }

    [Fact]
    public void ListModels_IncludesCurrentModelOfEditedAgentEvenWhenPaused()
    {
        var repository = new FakeRepository();
        AddAgentWithModel(repository, "claude-paused");

        var other = (IReadOnlyList<LlmModelView>)Value(AgentEndpoints.ListModels(repository))!;
        var edited = (IReadOnlyList<LlmModelView>)Value(AgentEndpoints.ListModels(repository, 1))!;

        Assert.DoesNotContain(other, m => m.Model == "claude-paused");
        Assert.Contains(edited, m => m.Model == "claude-paused");
        Assert.DoesNotContain(edited, m => m.Model == "claude-inactive");
    }

    [Fact]
    public void Create_StoresListedModelAndDefaultAsNull()
    {
        var repository = new FakeRepository();
        var opus = (AgentView)Value(AgentEndpoints.Create(repository, Valid("A") with { LlmModel = "claude-opus-5-5" }))!;
        var byDefaultValue = (AgentView)Value(AgentEndpoints.Create(repository, Valid("B") with { LlmModel = "claude-sonnet-5-5" }))!;

        Assert.Equal("claude-opus-5-5", opus.LlmModel);
        Assert.Null(byDefaultValue.LlmModel);
    }

    [Fact]
    public void Create_WithoutPollInterval_Succeeds_AndDefaultsTo30()
    {
        var repository = new FakeRepository();
        var result = AgentEndpoints.Create(repository, Valid());
        Assert.Equal(201, Status(result));
        Assert.Equal(30, ((AgentView)Value(result)!).PollIntervalSeconds);
    }

    [Theory]
    [InlineData(5)]
    [InlineData(86400)]
    public void CreateAndUpdate_AcceptPollIntervalBounds(int seconds)
    {
        var repository = new FakeRepository();
        var created = AgentEndpoints.Create(repository, Valid("A") with { PollIntervalSeconds = seconds });
        Assert.Equal(201, Status(created));
        Assert.Equal(seconds, ((AgentView)Value(created)!).PollIntervalSeconds);
        var updated = AgentEndpoints.Update(repository, 1, Valid("A") with { PollIntervalSeconds = seconds });
        Assert.Equal(200, Status(updated));
        Assert.Equal(seconds, ((AgentView)Value(updated)!).PollIntervalSeconds);
    }

    [Theory]
    [InlineData(4)]
    [InlineData(86401)]
    [InlineData(0)]
    [InlineData(-1)]
    public void CreateAndUpdate_RejectPollIntervalOutOfRange(int seconds)
    {
        var repository = new FakeRepository();
        var create = AgentEndpoints.Create(repository, Valid("A") with { PollIntervalSeconds = seconds });
        Assert.Equal(400, Status(create));
        Assert.Contains("pollIntervalSeconds", Error(create));
        AgentEndpoints.Create(repository, Valid("A"));
        Assert.Equal(400, Status(AgentEndpoints.Update(repository, 1, Valid("A") with { PollIntervalSeconds = seconds })));
    }

    [Fact]
    public async Task Get_ReturnsPollIntervalSeconds()
    {
        var (app, client, repository) = await StartAsync();
        await using var _ = app;
        AgentEndpoints.Create(repository, Valid("A") with { PollIntervalSeconds = 120 });
        var json = await client.GetStringAsync("/api/agents/1");
        Assert.Contains("\"pollIntervalSeconds\":120", json);
    }

    [Fact]
    public void Update_KeepsUnlistedCurrentModel()
    {
        var repository = new FakeRepository();
        repository.Rows.Add((new AgentView(1, "A", "Role", "Behavior", "Copilot", "legacy-model", false,
            DateTime.UtcNow, DateTime.UtcNow, [], ["DFAI"], null), false));

        var result = AgentEndpoints.Update(repository, 1,
            Valid("A") with { LlmProvider = "Copilot", LlmModel = "legacy-model" });

        Assert.Equal(200, Status(result));
        Assert.Equal("legacy-model", ((AgentView)Value(result)!).LlmModel);
        Assert.Equal(400, Status(AgentEndpoints.Update(repository, 1,
            Valid("A") with { LlmProvider = "Copilot", LlmModel = "other-model" })));
    }

    [Fact]
    public void Update_RejectsUnlistedCurrentModelWhenProviderChanges()
    {
        var repository = new FakeRepository();
        repository.Rows.Add((new AgentView(1, "A", "Role", "Behavior", "Claude", "legacy-model", false,
            DateTime.UtcNow, DateTime.UtcNow, [], ["DFAI"], null), false));

        var result = AgentEndpoints.Update(repository, 1,
            Valid("A") with { LlmProvider = "Copilot", LlmModel = "legacy-model" });

        Assert.Equal(400, Status(result));
        Assert.Contains("not a known Copilot model", Error(result));
    }

    [Fact]
    public void Create_AcceptsBehaviorOfExactlyMaxLength()
    {
        var result = AgentEndpoints.Create(new FakeRepository(), Valid() with { Behavior = new string('x', 8000) });
        Assert.Equal(201, Status(result));
    }

    [Fact]
    public void DuplicateName_IsRejectedButDeletedNameCanBeReused()
    {
        var repository = new FakeRepository();
        AgentEndpoints.Create(repository, Valid("A"));
        var duplicate = AgentEndpoints.Create(repository, Valid("A"));
        Assert.Equal(400, Status(duplicate));
        Assert.Contains("already exists", Error(duplicate));

        Assert.Equal(204, Status(AgentEndpoints.Delete(repository, 1)));
        Assert.Equal(201, Status(AgentEndpoints.Create(repository, Valid("A"))));
    }

    [Fact]
    public void Update_ReplacesFieldsKeepsEnabledAndAllowsOwnName()
    {
        var repository = new FakeRepository();
        AgentEndpoints.Create(repository, Valid("A") with { Enabled = true });
        var result = AgentEndpoints.Update(repository, 1, Valid("A") with { Role = "New" });

        Assert.Equal(200, Status(result));
        var agent = (AgentView)Value(result)!;
        Assert.Equal("New", agent.Role);
        Assert.True(agent.Enabled);
    }

    [Fact]
    public void Update_RejectsNameOfAnotherAgentAndMissingAgents()
    {
        var repository = new FakeRepository();
        AgentEndpoints.Create(repository, Valid("A"));
        AgentEndpoints.Create(repository, Valid("B"));

        Assert.Equal(400, Status(AgentEndpoints.Update(repository, 2, Valid("A"))));
        Assert.Equal(404, Status(AgentEndpoints.Update(repository, 99, Valid("Z"))));
        AgentEndpoints.Delete(repository, 1);
        Assert.Equal(404, Status(AgentEndpoints.Update(repository, 1, Valid("Z"))));
    }

    [Fact]
    public void SetEnabled_TogglesAndValidates()
    {
        var repository = new FakeRepository();
        AgentEndpoints.Create(repository, Valid());

        Assert.Equal(200, Status(AgentEndpoints.SetEnabled(repository, 1, new AgentEnabledRequest(true))));
        Assert.True(repository.Find(1)!.Enabled);
        Assert.Equal(400, Status(AgentEndpoints.SetEnabled(repository, 1, new AgentEnabledRequest(null))));
        Assert.Equal(400, Status(AgentEndpoints.SetEnabled(repository, 1, null)));
        Assert.Equal(404, Status(AgentEndpoints.SetEnabled(repository, 5, new AgentEnabledRequest(true))));
    }

    [Fact]
    public void Delete_HidesAgentFromReadsButKeepsRow()
    {
        var repository = new FakeRepository();
        AgentEndpoints.Create(repository, Valid());

        Assert.Equal(204, Status(AgentEndpoints.Delete(repository, 1)));
        Assert.Equal(404, Status(AgentEndpoints.Get(repository, 1)));
        Assert.Empty((IReadOnlyList<AgentView>)Value(AgentEndpoints.List(repository))!);
        Assert.Single(repository.Rows);
        Assert.Equal(404, Status(AgentEndpoints.Delete(repository, 1)));
    }

    [Fact]
    public void RepositoryFailure_Returns500WithoutDetails()
    {
        var result = AgentEndpoints.Get(new ThrowingRepository(), 1);
        Assert.Equal(500, Status(result));
        Assert.DoesNotContain("secret", Error(result));
    }

    private sealed class ThrowingRepository : IAgentDefinitionRepository
    {
        public IReadOnlyList<AgentView> List() => throw new InvalidOperationException("secret");
        public IReadOnlyList<LlmModelView> ListModels(long? includeAgentId = null) => throw new InvalidOperationException("secret");
        public AgentView? Find(long id) => throw new InvalidOperationException("secret");
        public bool NameExists(string name, long? excludeId) => throw new InvalidOperationException("secret");
        public IReadOnlyList<string> ExistingProjectKeys(IReadOnlyCollection<string> keys) => [];
        public IReadOnlyList<string> ListProjectKeys() => [];
        public IReadOnlyDictionary<string, string> ListJiraProjectKeys() => ListProjectKeys().ToDictionary(k => k, k => k);
        public IReadOnlyList<string> ListBuilderProjectKeys() => [];
        public AgentView Create(AgentWrite agent) => throw new InvalidOperationException("secret");
        public AgentView? Update(long id, AgentWrite agent) => throw new InvalidOperationException("secret");
        public bool SetEnabled(long id, bool enabled) => throw new InvalidOperationException("secret");
        public Task ReorderAsync(IReadOnlyList<long> ids, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public bool SoftDelete(long id) => throw new InvalidOperationException("secret");
    }

    private sealed class NoMetrics : IAgentMetricsRepository
    {
        public IReadOnlyList<AgentMetrics> List() => [];
    }

    // Integration tests: real Kestrel host on a random port with the real write authentication.
    private const string Token = TestAuthHandler.Token;

    private static async Task<(WebApplication App, HttpClient Client, FakeRepository Repository)> StartAsync()
    {
        var repository = new FakeRepository();
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddAuthentication(TestAuthHandler.SchemeName)
            .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(
                TestAuthHandler.SchemeName, _ => { });
        builder.Services.AddAuthorization();
        builder.Services.AddSingleton<IAgentDefinitionRepository>(repository);
        builder.Services.AddSingleton<IAgentMetricsRepository, NoMetrics>();
        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        AgentEndpoints.Map(app);
        await app.StartAsync();
        var address = app.Urls.First();
        return (app, new HttpClient { BaseAddress = new Uri(address) }, repository);
    }

    private static HttpRequestMessage Request(HttpMethod method, string url, string? token, object? body = null)
    {
        var message = new HttpRequestMessage(method, url);
        if (token is not null)
        {
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        if (body is not null)
        {
            message.Content = JsonContent.Create(body);
        }

        return message;
    }

    [Theory]
    [InlineData("POST", "/api/agents")]
    [InlineData("PUT", "/api/agents/1")]
    [InlineData("PATCH", "/api/agents/1/enabled")]
    [InlineData("DELETE", "/api/agents/1")]
    public async Task Writes_RequireValidToken(string method, string url)
    {
        var (app, client, repository) = await StartAsync();
        await using var _ = app;
        using var __ = client;
        AgentEndpoints.Create(repository, Valid());
        object body = method == "PATCH" ? new { enabled = true } : new { name = "X" };

        foreach (var token in new string?[] { null, "wrong", "" })
        {
            using var response = await client.SendAsync(Request(new HttpMethod(method), url, token, body));
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        Assert.Single(repository.Rows);
        Assert.False(repository.Rows[0].Deleted);
        Assert.False(repository.Find(1)!.Enabled);
    }

    private static async Task<HttpClient> StartWithThreeAgentsAsync(List<WebApplication> apps)
    {
        var (app, client, repository) = await StartAsync();
        apps.Add(app);
        foreach (var name in new[] { "A", "B", "C" })
        {
            AgentEndpoints.Create(repository, Valid(name));
        }

        return client;
    }

    [Fact]
    public async Task Reorder_PersistsOrderAndShowsSortOrderInListAndGet()
    {
        var apps = new List<WebApplication>();
        var client = await StartWithThreeAgentsAsync(apps);
        await using var app = apps[0];
        using var _ = client;

        using var response = await client.SendAsync(
            Request(HttpMethod.Put, "/api/agents/order", Token, new { ids = new long[] { 3, 1 } }));
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);

        var list = await client.GetFromJsonAsync<System.Text.Json.JsonElement>("/api/agents");
        Assert.Equal([3L, 1L, 2L], list.EnumerateArray().Select(a => a.GetProperty("id").GetInt64()).ToArray());
        Assert.Equal([0, 1, 2], list.EnumerateArray().Select(a => a.GetProperty("sortOrder").GetInt32()).ToArray());
        var one = await client.GetFromJsonAsync<System.Text.Json.JsonElement>("/api/agents/1");
        Assert.Equal(1, one.GetProperty("sortOrder").GetInt32());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("wrong")]
    public async Task Reorder_WithoutValidToken_IsRejectedAndChangesNothing(string? token)
    {
        var apps = new List<WebApplication>();
        var client = await StartWithThreeAgentsAsync(apps);
        await using var app = apps[0];
        using var _ = client;

        using var response = await client.SendAsync(
            Request(HttpMethod.Put, "/api/agents/order", token, new { ids = new long[] { 3, 1 } }));
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        var one = await client.GetFromJsonAsync<System.Text.Json.JsonElement>("/api/agents/1");
        Assert.Equal(System.Text.Json.JsonValueKind.Null, one.GetProperty("sortOrder").ValueKind);
    }

    [Theory]
    [InlineData("[1, 99]", "Unknown agent id 99")]
    [InlineData("[2, 1, 2]", "Duplicate agent id 2")]
    public async Task Reorder_RejectsUnknownAndDuplicateIds(string ids, string message)
    {
        var apps = new List<WebApplication>();
        var client = await StartWithThreeAgentsAsync(apps);
        await using var app = apps[0];
        using var _ = client;

        using var request = Request(HttpMethod.Put, "/api/agents/order", Token);
        request.Content = new StringContent("{\"ids\":" + ids + "}", System.Text.Encoding.UTF8, "application/json");
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(message, await response.Content.ReadAsStringAsync());
        var one = await client.GetFromJsonAsync<System.Text.Json.JsonElement>("/api/agents/1");
        Assert.Equal(System.Text.Json.JsonValueKind.Null, one.GetProperty("sortOrder").ValueKind);
    }

    [Fact]
    public async Task FullLifecycle_WorksOverHttp()
    {
        var (app, client, repository) = await StartAsync();
        await using var _ = app;
        using var __ = client;

        using var anonymousList = await client.GetAsync("/api/agents");
        Assert.Equal(HttpStatusCode.OK, anonymousList.StatusCode);

        var body = new
        {
            name = "Dev", role = "Role", behavior = "B", llmProvider = "Claude",
            capabilities = new[] { new { capability = "Jira", enabled = true } }, projects = new[] { "DFAI" }
        };
        using var created = await client.SendAsync(Request(HttpMethod.Post, "/api/agents", Token, body));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal("/api/agents/1", created.Headers.Location!.ToString());
        var json = await created.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
        Assert.Equal("Dev", json.GetProperty("name").GetString());
        Assert.Equal("Claude", json.GetProperty("llmProvider").GetString());
        Assert.Equal(JsonValueKindNull, json.GetProperty("status").ValueKind.ToString());

        using var bad = await client.SendAsync(Request(HttpMethod.Post, "/api/agents", Token, new { name = "" }));
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.Contains("error", await bad.Content.ReadAsStringAsync());

        using var updated = await client.SendAsync(Request(
            HttpMethod.Put, "/api/agents/1", Token, new { name = "Dev2", role = "R", behavior = "B", llmProvider = "Copilot" }));
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);

        using var patched = await client.SendAsync(
            Request(HttpMethod.Patch, "/api/agents/1/enabled", Token, new { enabled = true }));
        Assert.Equal(HttpStatusCode.OK, patched.StatusCode);
        Assert.True(repository.Find(1)!.Enabled);

        using var get = await client.GetAsync("/api/agents/1");
        Assert.Equal(HttpStatusCode.OK, get.StatusCode);

        using var deleted = await client.SendAsync(Request(HttpMethod.Delete, "/api/agents/1", Token));
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        using var gone = await client.GetAsync("/api/agents/1");
        Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
        Assert.Single(repository.Rows);
    }

    private const string JsonValueKindNull = "Null";

    [Fact]
    public async Task ListProjects_ReturnsSortedKeysWithoutToken()
    {
        var (app, client, repository) = await StartAsync();
        await using var _ = app;
        repository.Projects = ["ZED", "ABC", "MID"];
        var response = await client.SendAsync(Request(HttpMethod.Get, "/api/agents/projects", null));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(["ABC", "MID", "ZED"], await response.Content.ReadFromJsonAsync<string[]>());
    }

    [Fact]
    public async Task List_IncludesStatusFieldsUsedByTheUi()
    {
        var (app, client, repository) = await StartAsync();
        await using var _ = app;
        var heartbeat = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        repository.Rows.Add((new AgentView(1, "A", "R", "B", "Claude", null, true, DateTime.UtcNow, DateTime.UtcNow,
            [], ["DFAI"], new AgentStatusView("Running", "DFAI-1", "Builder", heartbeat)), false));
        var json = await client.GetStringAsync("/api/agents");
        Assert.Contains("\"currentIssueKey\":\"DFAI-1\"", json);
        Assert.Contains("\"state\":\"Running\"", json);
        Assert.Contains("\"heartbeatAt\"", json);
    }

    [Fact]
    public async Task List_IncludesLastErrorWhenPresent()
    {
        var (app, client, repository) = await StartAsync();
        await using var _ = app;
        var at = DateTime.UtcNow.AddMinutes(-5);
        var error = AgentLastErrorView.From(at, "Builder", "DFAI-7", "boom", DateTime.UtcNow);
        repository.Rows.Add((new AgentView(1, "A", "R", "B", "Claude", null, true, DateTime.UtcNow, DateTime.UtcNow,
            [], ["DFAI"], new AgentStatusView("Idle", null, null, DateTime.UtcNow, error)), false));
        var json = await client.GetStringAsync("/api/agents");
        Assert.Contains("\"lastError\":{", json);
        Assert.Contains("\"capability\":\"Builder\"", json);
        Assert.Contains("\"issueKey\":\"DFAI-7\"", json);
        Assert.Contains("\"message\":\"boom\"", json);
    }

    [Fact]
    public async Task List_LastErrorIsNullWhenAbsent()
    {
        var (app, client, repository) = await StartAsync();
        await using var _ = app;
        repository.Rows.Add((new AgentView(1, "A", "R", "B", "Claude", null, true, DateTime.UtcNow, DateTime.UtcNow,
            [], ["DFAI"], new AgentStatusView("Idle", null, null, DateTime.UtcNow)), false));
        var json = await client.GetStringAsync("/api/agents");
        Assert.Contains("\"lastError\":null", json);
    }

    [Fact]
    public void LastError_ExpiresAfter24Hours()
    {
        var now = new DateTime(2026, 1, 2, 12, 0, 0, DateTimeKind.Utc);
        Assert.Null(AgentLastErrorView.From(null, "Builder", "DFAI-1", "x", now));
        Assert.Null(AgentLastErrorView.From(now.AddHours(-24).AddSeconds(-1), "Builder", "DFAI-1", "x", now));
        var kept = AgentLastErrorView.From(now.AddHours(-23), "Builder", "DFAI-1", "x", now);
        Assert.NotNull(kept);
        Assert.Equal(DateTimeKind.Utc, kept!.At.Kind);
    }

    [Fact]
    public void LastError_MessageIsFirstLineAndAtMost300Characters()
    {
        var now = DateTime.UtcNow;
        var error = AgentLastErrorView.From(now, "Review", null, "first line\nat Foo.Bar() in /src/x.cs:12", now);
        Assert.Equal("first line", error!.Message);
        var long300 = AgentLastErrorView.From(now, "Review", null, new string('a', 500), now);
        Assert.Equal(300, long300!.Message!.Length);
        Assert.Null(AgentLastErrorView.From(now, "Review", null, "  ", now)!.Message);
    }
}
