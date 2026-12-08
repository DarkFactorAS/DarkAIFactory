using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using AiDashboard.Rules;
using AiDashboard.Tasks;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace AiDashboard.Tests;

public sealed class CapabilityRuleEndpointsTests
{
    private sealed class FakeRepository : ICapabilityRuleRepository
    {
        public Dictionary<string, bool> Rulesets { get; } = new() { ["Review.FixComments"] = true };
        public List<(string Ruleset, CapabilityRuleView Rule)> Rules { get; } =
            [("Review.FixComments", new CapabilityRuleView(1, "smallest-change", 10, "Make the smallest change.", true))];
        public bool Throw { get; set; }
        public bool BudgetExceeded { get; set; }

        public IReadOnlyList<CapabilityRulesetView> List() => Throw
            ? throw new InvalidOperationException("Table 'capability_rules' doesn't exist")
            : Rulesets.Select(set => new CapabilityRulesetView(set.Key, "Review", "d", set.Value,
                Rules.Where(r => r.Ruleset == set.Key).Select(r => r.Rule).ToList())).ToList();

        public bool SetRulesetEnabled(string name, bool enabled)
        {
            if (!Rulesets.ContainsKey(name)) return false;
            Rulesets[name] = enabled;
            return true;
        }

        public RuleWriteResult Create(string ruleset, CapabilityRuleInput rule)
        {
            if (BudgetExceeded) return new(RuleWriteStatus.BudgetExceeded);
            if (!Rulesets.ContainsKey(ruleset)) return new(RuleWriteStatus.NotFound);
            if (Rules.Any(r => r.Ruleset == ruleset && r.Rule.RuleKey == rule.RuleKey)) return new(RuleWriteStatus.Duplicate);
            var view = new CapabilityRuleView(Rules.Max(r => r.Rule.Id) + 1, rule.RuleKey, rule.SortOrder, rule.RuleText, rule.Enabled);
            Rules.Add((ruleset, view));
            return new(RuleWriteStatus.Ok, view);
        }

        public RuleWriteResult Update(long id, CapabilityRuleInput rule)
        {
            if (BudgetExceeded) return new(RuleWriteStatus.BudgetExceeded);
            var index = Rules.FindIndex(r => r.Rule.Id == id);
            if (index < 0) return new(RuleWriteStatus.NotFound);
            var view = new CapabilityRuleView(id, rule.RuleKey, rule.SortOrder, rule.RuleText, rule.Enabled);
            Rules[index] = (Rules[index].Ruleset, view);
            return new(RuleWriteStatus.Ok, view);
        }

        public bool Delete(long id) => Rules.RemoveAll(r => r.Rule.Id == id) > 0;

        public bool SetRuleEnabled(long id, bool enabled)
        {
            var index = Rules.FindIndex(r => r.Rule.Id == id);
            if (index < 0) return false;
            Rules[index] = (Rules[index].Ruleset, Rules[index].Rule with { Enabled = enabled });
            return true;
        }

        public RuleReorderResult Reorder(string ruleset, IReadOnlyList<long> ruleIds)
        {
            if (!Rulesets.ContainsKey(ruleset)) return new(RuleWriteStatus.NotFound);
            var current = Rules.Where(r => r.Ruleset == ruleset).ToList();
            if (current.Count != ruleIds.Count || !current.Select(r => r.Rule.Id).ToHashSet().SetEquals(ruleIds))
                return new(RuleWriteStatus.Mismatch);
            var result = ruleIds.Select((id, index) =>
                current.First(r => r.Rule.Id == id).Rule with { SortOrder = (index + 1) * 10 }).ToList();
            Rules.RemoveAll(r => r.Ruleset == ruleset);
            Rules.AddRange(result.Select(rule => (ruleset, rule)));
            return new(RuleWriteStatus.Ok, result);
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
        builder.Services.AddSingleton<ICapabilityRuleRepository>(repo);
        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        CapabilityRuleEndpoints.Map(app);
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

    private static object Rule(string key, string text, int order = 20, bool enabled = true) =>
        new { ruleKey = key, sortOrder = order, ruleText = text, enabled };

    [Fact]
    public async Task GetListsRulesetsWithRulesWithoutLogin()
    {
        var (app, client, _) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var json = await client.GetFromJsonAsync<JsonElement>("/api/settings/rules");
        Assert.Equal("Review.FixComments", json[0].GetProperty("name").GetString());
        Assert.Equal("smallest-change", json[0].GetProperty("rules")[0].GetProperty("ruleKey").GetString());
    }

    [Fact]
    public async Task GetFailureIsGeneric500()
    {
        var (app, client, repo) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        repo.Throw = true;
        var response = await client.GetAsync("/api/settings/rules");
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.DoesNotContain("capability_rules", await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("POST", "/api/settings/rulesets/Review.FixComments/rules")]
    [InlineData("PUT", "/api/settings/rules/1")]
    [InlineData("DELETE", "/api/settings/rules/1")]
    [InlineData("PUT", "/api/settings/rulesets/Review.FixComments")]
    [InlineData("PUT", "/api/settings/rulesets/Review.FixComments/order")]
    [InlineData("PUT", "/api/settings/rules/1/enabled")]
    public async Task WritesWithoutSessionAreUnauthorized(string method, string url)
    {
        var (app, client, repo) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var response = await client.SendAsync(Send(new HttpMethod(method), url, false, Rule("x", "y")));
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Single(repo.Rules);
        Assert.True(repo.Rulesets["Review.FixComments"]);
    }

    [Fact]
    public async Task CreateNormalisesKeyAndText()
    {
        var (app, client, repo) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var response = await client.SendAsync(Send(HttpMethod.Post, "/api/settings/rulesets/Review.FixComments/rules", true,
            Rule(" New-Rule ", "  line one\r\nline two  ", 30, enabled: false)));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Contains(repo.Rules, r => r.Rule is { RuleKey: "new-rule", RuleText: "line one\nline two", SortOrder: 30, Enabled: false });
    }

    [Fact]
    public async Task CreateInUnknownRulesetIsNotFound()
    {
        var (app, client, _) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var response = await client.SendAsync(Send(HttpMethod.Post, "/api/settings/rulesets/Review.Other/rules", true, Rule("a", "b")));
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var invalid = await client.SendAsync(Send(HttpMethod.Post, "/api/settings/rulesets/bad%20name/rules", true, Rule("a", "b")));
        Assert.Equal(HttpStatusCode.NotFound, invalid.StatusCode);
    }

    [Fact]
    public async Task DuplicateKeyIsConflict()
    {
        var (app, client, _) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var response = await client.SendAsync(Send(HttpMethod.Post, "/api/settings/rulesets/Review.FixComments/rules", true,
            Rule("smallest-change", "Again.")));
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Theory]
    [InlineData("", "text", 0)]
    [InlineData("-lead", "text", 0)]
    [InlineData("has space", "text", 0)]
    [InlineData("key", "   ", 0)]
    [InlineData("key", "bell\u0007", 0)]
    [InlineData("key", "text", -1)]
    [InlineData("key", "text", 100001)]
    public async Task InvalidInputIsBadRequest(string key, string text, int order)
    {
        var (app, client, repo) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var post = await client.SendAsync(Send(HttpMethod.Post, "/api/settings/rulesets/Review.FixComments/rules", true,
            Rule(key, text, order)));
        Assert.Equal(HttpStatusCode.BadRequest, post.StatusCode);
        var put = await client.SendAsync(Send(HttpMethod.Put, "/api/settings/rules/1", true, Rule(key, text, order)));
        Assert.Equal(HttpStatusCode.BadRequest, put.StatusCode);
        Assert.Equal("Make the smallest change.", Assert.Single(repo.Rules).Rule.RuleText);
    }

    [Fact]
    public async Task TooLongTextIsBadRequest()
    {
        var (app, client, _) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var response = await client.SendAsync(Send(HttpMethod.Put, "/api/settings/rules/1", true,
            Rule("key", new string('x', CapabilityRuleEndpoints.MaxRuleTextLength + 1))));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task BudgetErrorIsReturnedForCreateAndUpdate()
    {
        var (app, client, repo) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        repo.BudgetExceeded = true;
        foreach (var (method, url) in new[] {
            (HttpMethod.Post, "/api/settings/rulesets/Review.FixComments/rules"),
            (HttpMethod.Put, "/api/settings/rules/1") })
        {
            var response = await client.SendAsync(Send(method, url, true, Rule("key", "text")));
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Contains("prompt budget", await response.Content.ReadAsStringAsync());
        }
    }

    [Fact]
    public async Task UpdateChangesTheRuleAndUnknownIdIsNotFound()
    {
        var (app, client, repo) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var response = await client.SendAsync(Send(HttpMethod.Put, "/api/settings/rules/1", true,
            Rule("smallest-change", "Smaller.", 5, enabled: false)));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(new CapabilityRuleView(1, "smallest-change", 5, "Smaller.", false), repo.Rules[0].Rule);
        var missing = await client.SendAsync(Send(HttpMethod.Put, "/api/settings/rules/99", true, Rule("a", "b")));
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task DeleteRemovesTheRule()
    {
        var (app, client, repo) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        Assert.Equal(HttpStatusCode.NoContent, (await client.SendAsync(Send(HttpMethod.Delete, "/api/settings/rules/1", true))).StatusCode);
        Assert.Empty(repo.Rules);
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(Send(HttpMethod.Delete, "/api/settings/rules/1", true))).StatusCode);
    }

    [Fact]
    public async Task RulesetCanBeDisabledButNotCreated()
    {
        var (app, client, repo) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var response = await client.SendAsync(Send(HttpMethod.Put, "/api/settings/rulesets/Review.FixComments", true, new { enabled = false }));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(repo.Rulesets["Review.FixComments"]);
        var unknown = await client.SendAsync(Send(HttpMethod.Put, "/api/settings/rulesets/Review.New", true, new { enabled = true }));
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.DoesNotContain("Review.New", repo.Rulesets.Keys);
        var missing = await client.SendAsync(Send(HttpMethod.Put, "/api/settings/rulesets/Review.FixComments", true, new { }));
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
    }

    private const string OrderUrl = "/api/settings/rulesets/Review.FixComments/order";

    [Fact]
    public async Task ReorderRenumbersTheRulesInTheGivenOrder()
    {
        var (app, client, repo) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        repo.Rules.Add(("Review.FixComments", new CapabilityRuleView(2, "second", 15, "Two.", true)));
        repo.Rules.Add(("Review.FixComments", new CapabilityRuleView(3, "third", 99, "Three.", false)));

        var response = await client.SendAsync(Send(HttpMethod.Put, OrderUrl, true, new { ruleIds = new[] { 3, 1, 2 } }));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal([3L, 1L, 2L], json.EnumerateArray().Select(r => r.GetProperty("id").GetInt64()));
        Assert.Equal([10, 20, 30], json.EnumerateArray().Select(r => r.GetProperty("sortOrder").GetInt32()));
        Assert.Equal(10, repo.Rules.Single(r => r.Rule.Id == 3).Rule.SortOrder);
        Assert.False(repo.Rules.Single(r => r.Rule.Id == 3).Rule.Enabled);
    }

    [Fact]
    public async Task ReorderWithStaleListIsConflictAndChangesNothing()
    {
        var (app, client, repo) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        repo.Rules.Add(("Review.FixComments", new CapabilityRuleView(2, "second", 20, "Two.", true)));

        var missing = await client.SendAsync(Send(HttpMethod.Put, OrderUrl, true, new { ruleIds = new[] { 2 } }));
        var unknown = await client.SendAsync(Send(HttpMethod.Put, OrderUrl, true, new { ruleIds = new[] { 2, 1, 7 } }));

        Assert.Equal(HttpStatusCode.Conflict, missing.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, unknown.StatusCode);
        Assert.Equal([10, 20], repo.Rules.Select(r => r.Rule.SortOrder));
    }

    [Fact]
    public async Task ReorderValidatesTheRequest()
    {
        var (app, client, _) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        Assert.Equal(HttpStatusCode.BadRequest,
            (await client.SendAsync(Send(HttpMethod.Put, OrderUrl, true, new { ruleIds = Array.Empty<long>() }))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await client.SendAsync(Send(HttpMethod.Put, OrderUrl, true, new { ruleIds = new[] { 1, 1 } }))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await client.SendAsync(Send(HttpMethod.Put, OrderUrl, true, new { }))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(Send(HttpMethod.Put,
            "/api/settings/rulesets/Review.Other/order", true, new { ruleIds = new[] { 1 } }))).StatusCode);
    }

    [Fact]
    public async Task BuiltInRulesArePublicAndGroupedLikeTheEditableRulesets()
    {
        var (app, client, _) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var json = await client.GetFromJsonAsync<JsonElement>("/api/settings/rules/built-in");

        Assert.Equal(["Planning.Triage", "Builder.Implement", "Review.FixComments", "Review.MergeConflict"],
            json.EnumerateArray().Select(set => set.GetProperty("name").GetString()));
        var review = json.EnumerateArray().Single(set => set.GetProperty("name").GetString() == "Review.FixComments");
        var allowed = review.GetProperty("rules").EnumerateArray()
            .Single(rule => rule.GetProperty("key").GetString() == "allowed-files-only");
        Assert.Equal("Guardrail", allowed.GetProperty("kind").GetString());
        Assert.Equal(AiTeam.Rules.CapabilityBuiltInRules.ReviewAllowedFilesOnly, allowed.GetProperty("text").GetString());
        Assert.False(string.IsNullOrEmpty(allowed.GetProperty("explanation").GetString()));
    }

    [Fact]
    public async Task BuiltInRulesCannotBeWritten()
    {
        var (app, client, _) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var response = await client.SendAsync(Send(HttpMethod.Put, "/api/settings/rules/built-in", true, new { }));
        Assert.NotEqual(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task RuleCanBeToggledWithoutChangingItsText()
    {
        var (app, client, repo) = await StartAsync();
        await using var _a = app;
        using var _c = client;

        var off = await client.SendAsync(Send(HttpMethod.Put, "/api/settings/rules/1/enabled", true, new { enabled = false }));
        Assert.Equal(HttpStatusCode.OK, off.StatusCode);
        Assert.Equal(new CapabilityRuleView(1, "smallest-change", 10, "Make the smallest change.", false), repo.Rules[0].Rule);

        var on = await client.SendAsync(Send(HttpMethod.Put, "/api/settings/rules/1/enabled", true, new { enabled = true }));
        Assert.Equal(HttpStatusCode.OK, on.StatusCode);
        Assert.True(repo.Rules[0].Rule.Enabled);

        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(
            Send(HttpMethod.Put, "/api/settings/rules/99/enabled", true, new { enabled = true }))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(
            Send(HttpMethod.Put, "/api/settings/rules/1/enabled", true, new { }))).StatusCode);
    }
}
