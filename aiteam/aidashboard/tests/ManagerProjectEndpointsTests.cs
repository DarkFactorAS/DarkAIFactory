using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using AiDashboard.Projects;
using AiDashboard.Tasks;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace AiDashboard.Tests;

public sealed class ManagerProjectEndpointsTests
{
    private sealed class FakeRepository : IManagerProjectRepository
    {
        public List<ManagerProjectView> Items { get; } = [new(1, "ABC", "ABC", "https://example.com/a.git", false, true, false, "https://example.com")];
        public HashSet<long> Referenced { get; } = [];
        public bool Busy { get; set; }

        public IReadOnlyList<ManagerProjectView> List() => Items.ToList();

        public ProjectWriteResult Create(string key, string? jiraKey, string url, bool autoMerge, bool reviewEnabled, bool subTaskReviewEnabled, string? websiteUrl)
        {
            if (Items.Any(p => p.ProjectKey == key)) return new(ProjectWriteStatus.Duplicate);
            var project = new ManagerProjectView(Items.Max(p => p.Id) + 1, key, jiraKey, url, autoMerge, reviewEnabled, subTaskReviewEnabled, websiteUrl);
            Items.Add(project);
            return new(ProjectWriteStatus.Ok, project);
        }

        public ProjectWriteResult Update(long id, string key, string? jiraKey, string url, bool autoMerge, bool reviewEnabled, bool subTaskReviewEnabled, string? websiteUrl)
        {
            var existing = Items.FirstOrDefault(p => p.Id == id);
            if (existing is null) return new(ProjectWriteStatus.NotFound);
            if (existing.ProjectKey != key && Busy) return new(ProjectWriteStatus.Busy);
            if (existing.ProjectKey != key && Items.Any(p => p.ProjectKey == key)) return new(ProjectWriteStatus.Duplicate);
            var updated = new ManagerProjectView(id, key, jiraKey, url, autoMerge, reviewEnabled, subTaskReviewEnabled, websiteUrl);
            Items[Items.IndexOf(existing)] = updated;
            return new(ProjectWriteStatus.Ok, updated);
        }

        public ProjectWriteResult Rename(long id, string newKey)
        {
            var existing = Items.FirstOrDefault(p => p.Id == id);
            if (existing is null) return new(ProjectWriteStatus.NotFound);
            if (existing.ProjectKey == newKey) return new(ProjectWriteStatus.Ok, existing);
            if (Items.Any(p => p.ProjectKey == newKey)) return new(ProjectWriteStatus.Duplicate);
            var renamed = existing with { ProjectKey = newKey };
            Items[Items.IndexOf(existing)] = renamed;
            return new(ProjectWriteStatus.Ok, renamed);
        }

        public ProjectWriteResult Delete(long id)
        {
            var existing = Items.FirstOrDefault(p => p.Id == id);
            if (existing is null) return new(ProjectWriteStatus.NotFound);
            if (Referenced.Contains(id)) return new(ProjectWriteStatus.Referenced);
            Items.Remove(existing);
            return new(ProjectWriteStatus.Ok);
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
        builder.Services.AddSingleton<IManagerProjectRepository>(repo);
        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        ManagerProjectEndpoints.Map(app);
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

    private static object Body(string key, string url) => new { projectKey = key, jiraProjectKey = key, targetRepositoryUrl = url };

    [Fact]
    public async Task GetWorksWithoutLogin()
    {
        var (app, client, _) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var json = await client.GetFromJsonAsync<JsonElement>("/api/settings/projects");
        Assert.Equal("ABC", json[0].GetProperty("jiraProjectKey").GetString());
        Assert.False(json[0].GetProperty("autoMerge").GetBoolean());
        Assert.Equal("https://example.com", json[0].GetProperty("websiteUrl").GetString());
    }

    [Fact]
    public async Task ReviewEnabledFalseRoundTripsThroughCreateUpdateAndList()
    {
        var (app, client, repo) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        object Payload(string key, bool enabled) => new
        {
            projectKey = key, jiraProjectKey = key, targetRepositoryUrl = "https://example.com/r.git", reviewEnabled = enabled
        };

        var created = await client.SendAsync(Send(HttpMethod.Post, "/api/settings/projects", true, Payload("REV", false)));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.False((await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("reviewEnabled").GetBoolean());
        Assert.False(repo.Items.Single(p => p.ProjectKey == "REV").ReviewEnabled);

        var list = await client.GetFromJsonAsync<JsonElement>("/api/settings/projects");
        Assert.True(list[0].GetProperty("reviewEnabled").GetBoolean());
        Assert.False(list[1].GetProperty("reviewEnabled").GetBoolean());

        var updated = await client.SendAsync(Send(HttpMethod.Put, "/api/settings/projects/1", true, Payload("ABC", false)));
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        Assert.False((await updated.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("reviewEnabled").GetBoolean());
        Assert.False(repo.Items[0].ReviewEnabled);
    }

    [Fact]
    public async Task ReviewEnabledDefaultsToTrueWhenOmitted()
    {
        var (app, client, repo) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        repo.Items[0] = repo.Items[0] with { ReviewEnabled = false };

        var created = await client.SendAsync(Send(HttpMethod.Post, "/api/settings/projects", true, Body("NEW", "https://example.com/n.git")));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.True(repo.Items.Single(p => p.ProjectKey == "NEW").ReviewEnabled);

        var updated = await client.SendAsync(Send(HttpMethod.Put, "/api/settings/projects/1", true, Body("ABC", "https://example.com/a.git")));
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        Assert.True(repo.Items[0].ReviewEnabled);
    }

    [Fact]
    public async Task SubTaskReviewEnabledRoundTripsAndIsForcedOffWithoutMainFlag()
    {
        var (app, client, repo) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        object Payload(string key, bool review, bool sub) => new
        {
            projectKey = key, jiraProjectKey = key, targetRepositoryUrl = "https://example.com/r.git", reviewEnabled = review, subTaskReviewEnabled = sub
        };

        var created = await client.SendAsync(Send(HttpMethod.Post, "/api/settings/projects", true, Payload("SUB", true, true)));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.True((await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("subTaskReviewEnabled").GetBoolean());
        Assert.True(repo.Items.Single(p => p.ProjectKey == "SUB").SubTaskReviewEnabled);
        var list = await client.GetFromJsonAsync<JsonElement>("/api/settings/projects");
        Assert.False(list[0].GetProperty("subTaskReviewEnabled").GetBoolean());
        Assert.True(list[1].GetProperty("subTaskReviewEnabled").GetBoolean());

        var updated = await client.SendAsync(Send(HttpMethod.Put, "/api/settings/projects/1", true, Payload("ABC", true, true)));
        Assert.True((await updated.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("subTaskReviewEnabled").GetBoolean());
        Assert.True(repo.Items[0].SubTaskReviewEnabled);

        var off = await client.SendAsync(Send(HttpMethod.Put, "/api/settings/projects/1", true, Payload("ABC", false, true)));
        Assert.False((await off.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("subTaskReviewEnabled").GetBoolean());
        Assert.False(repo.Items[0].SubTaskReviewEnabled);

        var createdOff = await client.SendAsync(Send(HttpMethod.Post, "/api/settings/projects", true, Payload("OFF", false, true)));
        Assert.False((await createdOff.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("subTaskReviewEnabled").GetBoolean());
        Assert.False(repo.Items.Single(p => p.ProjectKey == "OFF").SubTaskReviewEnabled);
    }

    [Fact]
    public async Task SubTaskReviewEnabledDefaultsToFalseWhenOmitted()
    {
        var (app, client, repo) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        repo.Items[0] = repo.Items[0] with { SubTaskReviewEnabled = true };

        var created = await client.SendAsync(Send(HttpMethod.Post, "/api/settings/projects", true, Body("NEW", "https://example.com/n.git")));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.False(repo.Items.Single(p => p.ProjectKey == "NEW").SubTaskReviewEnabled);

        var updated = await client.SendAsync(Send(HttpMethod.Put, "/api/settings/projects/1", true, Body("ABC", "https://example.com/a.git")));
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        Assert.False(repo.Items[0].SubTaskReviewEnabled);
    }

    private static object WebBody(string key, string? website) => new
    {
        projectKey = key, jiraProjectKey = key, targetRepositoryUrl = "https://example.com/w.git", websiteUrl = website
    };

    [Theory]
    [InlineData("https://example.com/site", "https://example.com/site")]
    [InlineData("http://example.com", "http://example.com")]
    [InlineData("  https://example.com  ", "https://example.com")]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData(null, null)]
    public async Task CreateAndUpdateStoreTheWebsiteUrl(string? input, string? expected)
    {
        var (app, client, repo) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var created = await client.SendAsync(Send(HttpMethod.Post, "/api/settings/projects", true, WebBody("NEW", input)));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var createdJson = await created.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(expected, createdJson.GetProperty("websiteUrl").GetString());
        Assert.Equal(expected, repo.Items.Single(p => p.ProjectKey == "NEW").WebsiteUrl);

        var updated = await client.SendAsync(Send(HttpMethod.Put, "/api/settings/projects/1", true, WebBody("ABC", input)));
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        var updatedJson = await updated.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(expected, updatedJson.GetProperty("websiteUrl").GetString());
        Assert.Equal(expected, repo.Items[0].WebsiteUrl);
    }

    [Fact]
    public async Task LegacyClientsWithoutWebsiteUrlStoreNull()
    {
        var (app, client, repo) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var response = await client.SendAsync(Send(HttpMethod.Put, "/api/settings/projects/1", true,
            Body("ABC", "https://example.com/a.git")));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Null(repo.Items[0].WebsiteUrl);
    }

    [Theory]
    [InlineData("javascript:alert(1)")]
    [InlineData("ftp://x.y")]
    [InlineData("/site")]
    [InlineData("https://u:p@x.y")]
    [InlineData("https://exa mple.com")]
    public async Task InvalidWebsiteUrlIsBadRequest(string website)
    {
        var (app, client, repo) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        await AssertWebsiteRejected(client, repo, website);
    }

    [Fact]
    public async Task OverlongWebsiteUrlIsBadRequest()
    {
        var (app, client, repo) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var tooLong = "https://example.com/" + new string('a', ManagerProjectEndpoints.MaxWebsiteUrlLength);
        await AssertWebsiteRejected(client, repo, tooLong);
    }

    private static async Task AssertWebsiteRejected(HttpClient client, FakeRepository repo, string website)
    {
        var post = await client.SendAsync(Send(HttpMethod.Post, "/api/settings/projects", true, WebBody("NEW", website)));
        Assert.Equal(HttpStatusCode.BadRequest, post.StatusCode);
        var put = await client.SendAsync(Send(HttpMethod.Put, "/api/settings/projects/1", true, WebBody("ABC", website)));
        Assert.Equal(HttpStatusCode.BadRequest, put.StatusCode);
        Assert.Single(repo.Items);
        Assert.Equal("https://example.com", repo.Items[0].WebsiteUrl);
    }

    [Fact]
    public async Task CreateAndUpdateStoreTheAutoMergeSetting()
    {
        var (app, client, repo) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var created = await client.SendAsync(Send(HttpMethod.Post, "/api/settings/projects", true,
            new { projectKey = "NEW", jiraProjectKey = "NEW", targetRepositoryUrl = "https://example.com/n.git", autoMerge = true }));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Contains(repo.Items, p => p.ProjectKey == "NEW" && p.AutoMerge);

        var updated = await client.SendAsync(Send(HttpMethod.Put, "/api/settings/projects/1", true,
            new { projectKey = "ABC", jiraProjectKey = "ABC", targetRepositoryUrl = "https://example.com/a.git", autoMerge = true }));
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        Assert.True(repo.Items[0].AutoMerge);

        var omitted = await client.SendAsync(Send(HttpMethod.Put, "/api/settings/projects/1", true,
            Body("ABC", "https://example.com/a.git")));
        Assert.Equal(HttpStatusCode.OK, omitted.StatusCode);
        Assert.False(repo.Items[0].AutoMerge);
    }

    [Theory]
    [InlineData("POST", "/api/settings/projects")]
    [InlineData("PUT", "/api/settings/projects/1")]
    [InlineData("DELETE", "/api/settings/projects/1")]
    public async Task WritesWithoutSessionAreUnauthorized(string method, string url)
    {
        var (app, client, repo) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var response = await client.SendAsync(Send(new HttpMethod(method), url, false, Body("XYZ", "https://example.com/x.git")));
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Single(repo.Items);
    }

    [Fact]
    public async Task CreateNormalisesKeyAndUrl()
    {
        var (app, client, repo) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var response = await client.SendAsync(Send(HttpMethod.Post, "/api/settings/projects", true,
            Body("  xyz_1 ", " https://example.com/x.git ")));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Contains(repo.Items, p => p.ProjectKey == "XYZ_1" && p.JiraProjectKey == "XYZ_1" && p.TargetRepositoryUrl == "https://example.com/x.git");
    }

    [Theory]
    [InlineData("1ABC", "https://example.com/x.git")]
    [InlineData("", "https://example.com/x.git")]
    [InlineData("A-B", "https://example.com/x.git")]
    [InlineData("XYZ", "http://example.com/x.git")]
    [InlineData("XYZ", "https://user:pw@example.com/x.git")]
    [InlineData("XYZ", "not a url")]
    [InlineData("XYZ", "")]
    public async Task InvalidInputIsBadRequest(string key, string url)
    {
        var (app, client, repo) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var response = await client.SendAsync(Send(HttpMethod.Post, "/api/settings/projects", true, Body(key, url)));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Single(repo.Items);
        var put = await client.SendAsync(Send(HttpMethod.Put, "/api/settings/projects/1", true, Body(key, url)));
        Assert.Equal(HttpStatusCode.BadRequest, put.StatusCode);
    }

    [Fact]
    public async Task DuplicateKeyIsConflict()
    {
        var (app, client, _) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var response = await client.SendAsync(Send(HttpMethod.Post, "/api/settings/projects", true,
            Body("abc", "https://example.com/other.git")));
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task EmptyJiraKeyIsAccepted()
    {
        var (app, client, repo) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var created = await client.SendAsync(Send(HttpMethod.Post, "/api/settings/projects", true,
            new { projectKey = "NOJIRA", jiraProjectKey = "  ", targetRepositoryUrl = "https://example.com/n.git" }));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Contains(repo.Items, p => p.ProjectKey == "NOJIRA" && p.JiraProjectKey is null);

        var omitted = await client.SendAsync(Send(HttpMethod.Put, "/api/settings/projects/1", true,
            new { projectKey = "ABC", targetRepositoryUrl = "https://example.com/a.git" }));
        Assert.Equal(HttpStatusCode.OK, omitted.StatusCode);
        Assert.Null(repo.Items[0].JiraProjectKey);
    }

    [Fact]
    public async Task InvalidJiraKeyIsBadRequest()
    {
        var (app, client, repo) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var response = await client.SendAsync(Send(HttpMethod.Post, "/api/settings/projects", true,
            new { projectKey = "XYZ", jiraProjectKey = "1-bad", targetRepositoryUrl = "https://example.com/x.git" }));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Single(repo.Items);
    }

    [Fact]
    public async Task DuplicateProjectKeyIsConflictWithMessage()
    {
        var (app, client, repo) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var response = await client.SendAsync(Send(HttpMethod.Post, "/api/settings/projects", true,
            new { projectKey = "abc", jiraProjectKey = "OTHER", targetRepositoryUrl = "https://example.com/o.git" }));
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("project key already exists", await response.Content.ReadAsStringAsync());
        Assert.Single(repo.Items);
    }

    [Fact]
    public async Task ProjectKeyCanBeRenamedOnUpdate()
    {
        var (app, client, repo) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var response = await client.SendAsync(Send(HttpMethod.Put, "/api/settings/projects/1", true,
            new { projectKey = "NEW", jiraProjectKey = "ABC", targetRepositoryUrl = "https://example.com/a.git" }));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("NEW", repo.Items[0].ProjectKey);
    }

    [Fact]
    public async Task RenameReturnsNewKeyAndKeepsJiraKey()
    {
        var (app, client, repo) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var response = await client.SendAsync(Send(HttpMethod.Put, "/api/settings/projects/1", true,
            new { projectKey = " new ", jiraProjectKey = "ABC", targetRepositoryUrl = "https://example.com/a.git" }));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("NEW", json.RootElement.GetProperty("projectKey").GetString());
        Assert.Equal("ABC", json.RootElement.GetProperty("jiraProjectKey").GetString());
        Assert.Equal("NEW", repo.Items[0].ProjectKey);
    }

    [Fact]
    public async Task RenameWhileBusyIsConflictWithPauseMessage()
    {
        var (app, client, repo) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        repo.Busy = true;
        var response = await client.SendAsync(Send(HttpMethod.Put, "/api/settings/projects/1", true,
            new { projectKey = "NEW", jiraProjectKey = "ABC", targetRepositoryUrl = "https://example.com/a.git" }));
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("Pause the system and wait for running tasks to finish before renaming the project.",
            await response.Content.ReadAsStringAsync());
        Assert.Equal("ABC", repo.Items[0].ProjectKey);
    }

    [Fact]
    public async Task RenameToExistingKeyIsConflict()
    {
        var (app, client, repo) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        repo.Items.Add(new(2, "TWO", "TWO", "https://example.com/t.git", false, true, false, null));
        var response = await client.SendAsync(Send(HttpMethod.Put, "/api/settings/projects/1", true,
            new { projectKey = "TWO", jiraProjectKey = "ABC", targetRepositoryUrl = "https://example.com/a.git" }));
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("project key already exists", await response.Content.ReadAsStringAsync());
        Assert.Equal("ABC", repo.Items[0].ProjectKey);
    }

    [Fact]
    public async Task RenameToInvalidKeyIsBadRequest()
    {
        var (app, client, repo) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var response = await client.SendAsync(Send(HttpMethod.Put, "/api/settings/projects/1", true,
            new { projectKey = "1-bad", jiraProjectKey = "ABC", targetRepositoryUrl = "https://example.com/a.git" }));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("The project key must start with a letter", await response.Content.ReadAsStringAsync());
        Assert.Equal("ABC", repo.Items[0].ProjectKey);
    }

    [Fact]
    public async Task UpdateChangesUrl()
    {
        var (app, client, repo) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        repo.Referenced.Add(1);
        var response = await client.SendAsync(Send(HttpMethod.Put, "/api/settings/projects/1", true,
            Body("ABC", "https://example.com/new.git")));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("https://example.com/new.git", repo.Items[0].TargetRepositoryUrl);
    }

    [Fact]
    public async Task DeleteOfReferencedProjectIsConflict()
    {
        var (app, client, repo) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        repo.Referenced.Add(1);
        var delete = await client.SendAsync(Send(HttpMethod.Delete, "/api/settings/projects/1", true));
        Assert.Equal(HttpStatusCode.Conflict, delete.StatusCode);
        Assert.Equal("ABC", repo.Items[0].ProjectKey);
    }

    [Fact]
    public async Task DeleteRemovesUnusedProject()
    {
        var (app, client, repo) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var response = await client.SendAsync(Send(HttpMethod.Delete, "/api/settings/projects/1", true));
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Empty(repo.Items);
    }

    [Fact]
    public async Task UnknownIdIsNotFound()
    {
        var (app, client, _) = await StartAsync();
        await using var _a = app;
        using var _c = client;
        var put = await client.SendAsync(Send(HttpMethod.Put, "/api/settings/projects/99", true,
            Body("ABC", "https://example.com/a.git")));
        Assert.Equal(HttpStatusCode.NotFound, put.StatusCode);
        var delete = await client.SendAsync(Send(HttpMethod.Delete, "/api/settings/projects/99", true));
        Assert.Equal(HttpStatusCode.NotFound, delete.StatusCode);
    }
}
