using AiDashboard;
using System.Text.Json;
using AiDashboard.Agents;
using AiDashboard.Auth;
using AiDashboard.Jira;
using AiDashboard.Logs;
using AiDashboard.Projects;
using AiDashboard.Templates;
using AiDashboard.Rules;
using AiDashboard.Stats;
using AiDashboard.Tasks;
using AiDashboard.Usage;
using AiTeam.Configuration;
using AiTeam.Tasks;
using DFCommonLib.Config;
using DFCommonLib.Logger;
using DFCommonLib.Utils;

const string Html = "<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\"><title>DF-AIFactory - AI Team workflow</title></head><body><h1 style=\"text-align:center\">DF-AIFactory - AI Team workflow</h1></body></html>";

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
builder.AddDashboardForwardedHeaders();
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
builder.Services.AddScoped<IStatusOrderStore, StatusOrderStore>();
builder.Services.AddScoped<ICardLabelsStore, CardLabelsStore>();
builder.Services.AddScoped<ITeamNameStore, TeamNameStore>();
builder.Services.AddScoped<IWaitingAlertMinutesStore, WaitingAlertMinutesStore>();
builder.Services.AddScoped<IStuckTaskMinutesStore, StuckTaskMinutesStore>();
builder.Services.AddScoped<ICopilotReviewTimeoutMinutesStore, CopilotReviewTimeoutMinutesStore>();
builder.Services.AddScoped<ISpeechLanguageStore, SpeechLanguageStore>();
builder.Services.AddScoped<WorkflowLabelRepository>();
builder.Services.AddScoped<IAgentDefinitionRepository, AgentDefinitionRepository>();
builder.Services.AddScoped<IAgentMetricsRepository, AgentMetricsRepository>();
builder.Services.AddScoped<ILlmModelRepository, LlmModelRepository>();
builder.Services.AddScoped<ILlmProviderRepository, LlmProviderRepository>();
builder.Services.AddScoped<ICompletedTaskRepository, CompletedTaskRepository>();
builder.Services.AddScoped<ITaskPullRequestRepository, TaskPullRequestRepository>();
builder.Services.AddScoped<IReviewCommentCountRepository, ReviewCommentCountRepository>();
builder.Services.AddScoped<IManagerProjectRepository, ManagerProjectRepository>();
builder.Services.AddScoped<ILogRepository, LogRepository>();
builder.Services.AddScoped<ITaskTemplateRepository, TaskTemplateRepository>();
builder.Services.AddScoped<ICapabilityRuleRepository, CapabilityRuleRepository>();
builder.Services.AddScoped<AiDashboard.Shutdown.ISystemShutdownRepository, AiDashboard.Shutdown.SystemShutdownRepository>();
builder.Services.AddHttpClient();
builder.Services.AddScoped<ILlmUsageRepository, LlmUsageRepository>();
builder.Services.AddScoped<IProbeRequestRepository, ProbeRequestRepository>();
builder.Services.AddScoped<IUsageService, UsageService>();
builder.Services.AddScoped<ICopilotQuotaSource, CopilotQuotaSource>();
builder.Services.AddSingleton(AutoPauseOptions.From(builder.Configuration));
builder.Services.AddSingleton(AppVersion.FromEntryAssembly());
builder.Services.AddHostedService<AiDashboard.Usage.ProviderAutoPauseService>();
builder.Services.AddScoped<ITaskStore, TaskStore>();
builder.Services.AddScoped<IActiveAiTaskService>(services => new ActiveAiTaskService(
    services.GetRequiredService<ITaskStore>(),
    services.GetRequiredService<IntegrationSettings>(),
    services.GetRequiredService<IAgentDefinitionRepository>().ListProjectKeys,
    services.GetRequiredService<IAgentDefinitionRepository>().List));
builder.Services.AddScoped<IApprovalLabelSource, WorkflowApprovalLabelSource>();
// Jira is optional: the board shows Jira issues only when the shared Jira settings are complete.
builder.Services.AddScoped<IJiraBoardClient>(services =>
{
    var jira = services.GetRequiredService<IntegrationSettings>().Jira;
    return jira.IsConfigured
        ? new JiraBoardClient(jira, services.GetRequiredService<IHttpClientFactory>().CreateClient())
        : new DisabledJiraBoardClient();
});
builder.Services.AddScoped<ISolvedTaskSource>(services => new TaskSolvedSource(
    services.GetRequiredService<ITaskStore>(),
    services.GetRequiredService<IntegrationSettings>().Dashboard,
    services.GetRequiredService<WorkflowLabelRepository>().Load));
builder.Services.AddScoped<IDoneTaskSource>(services => new TaskDoneSource(services.GetRequiredService<ITaskStore>()));
builder.Services.AddScoped<ICompletedDaySource>(services => new TaskDoneSource(services.GetRequiredService<ITaskStore>()));

var app = builder.Build();
app.UseDashboardForwardedHeaders();
// Static files (the SPA shell and its assets) are public; they hold no data. They must run
// before authorization, or the fallback policy would block them for logged-out users.
app.UseDefaultFiles();
app.UseStaticFiles();
app.UseSession();
app.UseAuthentication();
app.UseAuthorization();

var appSettings = app.Services.GetRequiredService<IConfigurationHelper>().Settings;
DashboardLog.LogOutput(
    DFLogLevel.INFO,
    "Startup",
    $"Loading configuration for environment '{builder.Environment.EnvironmentName.ToLowerInvariant()}': " +
    $"Config/appsettings.{builder.Environment.EnvironmentName.ToLowerInvariant()}.json");
DashboardLog.LogOutput(
    DFLogLevel.INFO,
    "Startup",
    $"Connecting to database '{appSettings.DatabaseConnection.Database}' " +
    $"at {appSettings.DatabaseConnection.Server}:{appSettings.DatabaseConnection.Port}.");
var version = app.Services.GetRequiredService<AppVersion>();
DashboardLog.LogOutput(DFLogLevel.INFO, "Startup", $"AI Dashboard version {version}.");

// Load credentials server-side only; never expose them in page responses.
_ = app.Services.GetRequiredService<IntegrationSettings>();

app.MapGet("/api/health", () => Results.Ok(new { status = "healthy" })).AllowAnonymous();
AuthEndpoints.Map(app);

app.MapGet("/api/tasks/active-ai", async (
    IActiveAiTaskService service, IReviewCommentCountRepository reviewCounts, IntegrationSettings settings,
    HttpContext context, CancellationToken cancellationToken, string? exclude = null) =>
{
    try
    {
        // ?exclude=A,B: projects switched off in the panel's project filter.
        var excluded = string.IsNullOrWhiteSpace(exclude)
            ? null
            : exclude.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var tasks = await service.GetActiveAsync(cancellationToken, excluded);
        // The list is capped; the total of all matching tasks travels in a header (the body stays a bare array).
        context.Response.Headers["X-Total-Count"] =
            (tasks.Count < ActiveAiTaskService.MaxTasks
                ? tasks.Count
                : await service.CountActiveAsync(cancellationToken, excluded)).ToString(
                System.Globalization.CultureInfo.InvariantCulture);
        return Results.Ok(ActiveAiTaskReviewCounts.Enrich(tasks, TaskFlowSteps.InReview, reviewCounts));
    }
    catch (Exception ex) when (
        ex is HttpRequestException or InvalidOperationException or InvalidDataException or
            JsonException or KeyNotFoundException ||
        ex is OperationCanceledException && !cancellationToken.IsCancellationRequested)
    {
        DashboardLog.LogOutput(DFLogLevel.ERROR, "ActiveAiTasks", ex.Message);
        return Results.Problem("Unable to load active AI tasks.", statusCode: StatusCodes.Status502BadGateway);
    }
});

app.MapGet("/api/stats/solved-by-project", SolvedByProjectEndpoint.HandleAsync);
app.MapGet("/api/tasks/completed", CompletedTasksEndpoint.HandleAsync);
app.MapGet("/api/tasks/completed/detail", CompletedTasksEndpoint.HandleDetailAsync);
AgentTaskEndpoints.Map(app);
AgentEndpoints.Map(app);
LlmModelEndpoints.Map(app);
LlmProviderEndpoints.Map(app);
TaskActionEndpoints.Map(app);
TaskFlowEndpoints.Map(app);
JiraBoardEndpoints.Map(app);
DashboardSettingsEndpoints.Map(app);
ManagerProjectEndpoints.Map(app);
LogEndpoints.Map(app);
TaskTemplateEndpoints.Map(app);
CapabilityRuleEndpoints.Map(app);
SystemShutdownEndpoints.Map(app);
VersionEndpoints.Map(app);
UsageEndpoints.Map(app);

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
