using System.Text.Json;
using AiDashboard.Agents;
using AiDashboard.Auth;
using AiDashboard.Projects;
using AiDashboard.Rules;
using AiDashboard.Stats;
using AiDashboard.Tasks;
using AiTeam.Configuration;
using DFCommonLib.Config;
using DFCommonLib.Logger;
using DFCommonLib.Utils;

const string Html = "<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\"><title>DarkAIFactory - AI Team workflow</title></head><body><h1 style=\"text-align:center\">DarkAIFactory - AI Team workflow</h1></body></html>";

Directory.SetCurrentDirectory(AppContext.BaseDirectory);
var builder = WebApplication.CreateBuilder(args);
// Load the dashboard's Config/appsettings.<Environment>.json into host configuration so settings
// such as DataProtection:KeysPath are honoured; environment variables and command-line args are
// re-added afterwards so they keep overriding the file.
builder.Configuration
    .AddJsonFile(
        Path.Combine(AppContext.BaseDirectory, "Config", $"appsettings.{builder.Environment.EnvironmentName.ToLowerInvariant()}.json"),
        optional: true,
        reloadOnChange: false)
    .AddEnvironmentVariables()
    .AddCommandLine(args);
builder.UseDashboardHttps();
builder.Services.AddDashboardAuthentication(builder.Configuration["DataProtection:KeysPath"]);
builder.Services.AddSingleton<IConfigurationHelper, ConfigurationHelper<DashboardAppSettings>>();
builder.Services.AddDashboardAccountLogin();
new DFServices(builder.Services)
    .SetupLogger()
    .SetupMySql()
    .LogToConsole(DFLogLevel.INFO)
    .LogToMySQL(DFLogLevel.INFO);

builder.Services.AddScoped<IntegrationSettingsRepository>();
builder.Services.AddSingleton(services =>
{
    using var scope = services.CreateScope();
    return scope.ServiceProvider.GetRequiredService<IntegrationSettingsRepository>().Load("aidashboard");
});

builder.Services.AddScoped<IAiLabelsStore, AiLabelsStore>();
builder.Services.AddScoped<IActiveStatusesStore, ActiveStatusesStore>();
builder.Services.AddScoped<ICardLabelsStore, CardLabelsStore>();
builder.Services.AddScoped<ITeamNameStore, TeamNameStore>();
builder.Services.AddScoped<WorkflowLabelRepository>();
builder.Services.AddScoped<IAgentTaskRepository, AgentTaskRepository>();
builder.Services.AddScoped<IAgentDefinitionRepository, AgentDefinitionRepository>();
builder.Services.AddScoped<IAgentMetricsRepository, AgentMetricsRepository>();
builder.Services.AddScoped<ICompletedTaskRepository, CompletedTaskRepository>();
builder.Services.AddScoped<IReviewCommentCountRepository, ReviewCommentCountRepository>();
builder.Services.AddScoped<IManagerProjectRepository, ManagerProjectRepository>();
builder.Services.AddScoped<ICapabilityRuleRepository, CapabilityRuleRepository>();
builder.Services.AddHttpClient();
builder.Services.AddScoped<IActiveAiTaskService>(services =>
{
    var httpClient = services.GetRequiredService<IHttpClientFactory>().CreateClient();
    return new ActiveAiTaskService(
        services.GetRequiredService<IntegrationSettings>(),
        httpClient,
        services.GetRequiredService<IAgentDefinitionRepository>().ListProjectKeys);
});

builder.Services.AddScoped<IJiraCommentClient>(services => new JiraCommentClient(
    services.GetRequiredService<IntegrationSettings>(),
    services.GetRequiredService<IHttpClientFactory>().CreateClient()));

builder.Services.AddScoped<IJiraIssueEditClient>(services => new JiraIssueEditClient(
    services.GetRequiredService<IntegrationSettings>(),
    services.GetRequiredService<IHttpClientFactory>().CreateClient()));

builder.Services.AddScoped<IJiraLabelClient>(services => new JiraLabelClient(
    services.GetRequiredService<IntegrationSettings>(),
    services.GetRequiredService<IHttpClientFactory>().CreateClient()));
builder.Services.AddScoped<IApprovalLabelSource, WorkflowApprovalLabelSource>();

builder.Services.AddScoped<IJiraSolvedClient>(services =>
{
    var repository = services.GetRequiredService<WorkflowLabelRepository>();
    return new JiraSolvedClient(
        services.GetRequiredService<IntegrationSettings>(),
        repository.Load);
});

builder.Services.AddScoped<IJiraDoneIssueClient>(services =>
    new JiraDoneIssueClient(services.GetRequiredService<IntegrationSettings>()));

var app = builder.Build();
// Static files (the SPA shell and its assets) are public; they hold no data. They must run
// before authorization, or the fallback policy would block them for logged-out users.
app.UseDefaultFiles();
app.UseStaticFiles();
app.UseSession();
app.UseAuthentication();
app.UseAuthorization();

var appSettings = app.Services.GetRequiredService<IConfigurationHelper>().Settings;
DFLogger.LogOutput(
    DFLogLevel.INFO,
    "Startup",
    $"Loading configuration for environment '{builder.Environment.EnvironmentName.ToLowerInvariant()}': " +
    $"Config/appsettings.{builder.Environment.EnvironmentName.ToLowerInvariant()}.json");
DFLogger.LogOutput(
    DFLogLevel.INFO,
    "Startup",
    $"Connecting to database '{appSettings.DatabaseConnection.Database}' " +
    $"at {appSettings.DatabaseConnection.Server}:{appSettings.DatabaseConnection.Port}.");

// Load credentials server-side only; never expose them in page responses.
_ = app.Services.GetRequiredService<IntegrationSettings>();

app.MapGet("/api/health", () => Results.Ok(new { status = "healthy" })).AllowAnonymous();
AuthEndpoints.Map(app);
// Valid projects come from the manager_projects table; projectKey is the first one (default for new tasks).
app.MapGet("/api/tasks/config", JiraApprovalEndpoint.ConfigAsync);

app.MapGet("/api/tasks/active-ai", async (
    IActiveAiTaskService service, IReviewCommentCountRepository reviewCounts, IntegrationSettings settings,
    CancellationToken cancellationToken) =>
{
    try
    {
        var tasks = await service.GetActiveAsync(cancellationToken);
        return Results.Ok(ActiveAiTaskReviewCounts.Enrich(tasks, settings.Jira.JiraInReviewStatus, reviewCounts));
    }
    catch (Exception ex) when (
        ex is HttpRequestException or InvalidOperationException or InvalidDataException or
            JsonException or KeyNotFoundException ||
        ex is OperationCanceledException && !cancellationToken.IsCancellationRequested)
    {
        DFLogger.LogOutput(DFLogLevel.ERROR, "ActiveAiTasks", ex.Message);
        return Results.Problem("Unable to load active AI tasks.", statusCode: StatusCodes.Status502BadGateway);
    }
});

app.MapGet("/api/stats/solved-by-project", SolvedByProjectEndpoint.HandleAsync);
app.MapGet("/api/tasks/completed", CompletedTasksEndpoint.HandleAsync);
AgentTaskEndpoints.Map(app);
AgentEndpoints.Map(app);
JiraCommentEndpoint.Map(app);
JiraEditEndpoint.Map(app);
JiraApprovalEndpoint.Map(app);
JiraMergeEndpoint.Map(app);
JiraRetryEndpoint.Map(app);
JiraWontFixEndpoint.Map(app);
JiraCloseEndpoint.Map(app);
JiraStartEndpoint.Map(app);
DashboardSettingsEndpoints.Map(app);
ManagerProjectEndpoints.Map(app);
CapabilityRuleEndpoints.Map(app);

// SPA fallback (public: the app shows its login page); unknown /api routes stay 404.
app.MapFallback(context =>
{
    if (context.Request.Path.StartsWithSegments("/api"))
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        return Task.CompletedTask;
    }

    var index = app.Environment.WebRootFileProvider.GetFileInfo("index.html");
    if (!index.Exists)
    {
        context.Response.ContentType = "text/html";
        return context.Response.WriteAsync(Html);
    }

    context.Response.ContentType = "text/html";
    return context.Response.SendFileAsync(index);
}).AllowAnonymous();

app.Run();
