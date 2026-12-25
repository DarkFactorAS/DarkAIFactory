using AiAgent.Capabilities.Jira;
using AiAgent.Capabilities.Builder;
using AiAgent.Capabilities.Planning;
using AiAgent.Capabilities.Merge;
using AiAgent.Capabilities.Review;
using AiAgent.Capabilities.ScrumMaster;
using AiAgent.Core;
using AiAgent.GitHub;
using AiAgent.Metrics;
using AiAgent.Repositories;
using AiAgent.Runner;
using AiTeam.Tasks;
using DFCommonLib.Config;
using DFCommonLib.Logger;
using DFCommonLib.Utils;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using System.Runtime.InteropServices;
using AiAgent.Providers;

if (args is ["--runner-server"])
{
    await RunnerServer.RunAsync();
    return;
}

Directory.SetCurrentDirectory(AppContext.BaseDirectory);
var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddSingleton<IConfigurationHelper, ConfigurationHelper<AgentSettings>>();
builder.Services.AddSingleton(AppVersion.FromEntryAssembly());
new DFServices(builder.Services).SetupLogger().SetupMySql().LogToConsole(DFLogLevel.INFO).LogToMySQL(DFLogLevel.WARNING);
builder.Services.AddScoped<IntegrationSettingsRepository>();
builder.Services.AddScoped<ILlmProviderRepository, LlmProviderRepository>();
builder.Services.AddSingleton<IAgentRunRepository>(services =>
    new AgentRunRepository(services.GetRequiredService<DFCommonLib.DataAccess.IDbConnectionFactory>()));
builder.Services.AddSingleton<IAgentRunRecorder>(services =>
    new AgentRunRecorder(services.GetRequiredService<IAgentRunRepository>()));
builder.Services.AddSingleton<IAgentCapability>(services =>
{
    var factory = services.GetRequiredService<DFCommonLib.DataAccess.IDbConnectionFactory>();
    var pullRequests = new AgentPullRequestRepository(factory);
    return new BuilderCapability(
        () => BuilderSettings.Load(
            new IntegrationSettingsRepository(factory).Load("aiagent"),
            new WorkflowLabelRepository(factory).Load("aiagent")),
        () => new ManagerProjectRepository(factory).GetProjects(),
        new AgentPlanRepository(factory),
        _ => new BuilderTaskTracker(new TaskStore(factory)),
        (url, settings) => new GitHubCore(
            new GitRunner(settings.GitHubRepositoryToken), url, settings.GitHubRepositoryToken, pullRequests),
        new RunnerClient(),
        RunnerPolicy.WorkspaceRoot,
        services.GetRequiredService<IAgentRunRecorder>());
});
using var host = builder.Build();
var appSettings = host.Services.GetRequiredService<IConfigurationHelper>().Settings as AgentSettings
    ?? throw new InvalidOperationException("Expected typed agent JSON settings.");
AgentLog.LogOutput(
    DFLogLevel.INFO,
    "Startup",
    $"AiAgent orchestrator started for environment '{builder.Environment.EnvironmentName}', version {host.Services.GetRequiredService<AppVersion>().Value}.");

using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, eventArgs) =>
{
    eventArgs.Cancel = true;
    cancellation.Cancel();
};
using var sigtermRegistration = OperatingSystem.IsWindows()
    ? null
    : PosixSignalRegistration.Create(PosixSignal.SIGTERM, context =>
    {
        context.Cancel = true;
        cancellation.Cancel();
    });

var connectionFactory = host.Services.GetRequiredService<DFCommonLib.DataAccess.IDbConnectionFactory>();
LlmRateLimits.Repository = new LlmRateLimitRepository(connectionFactory);
var agentRepository = new AgentRepository(connectionFactory);
var runRecorder = host.Services.GetRequiredService<IAgentRunRecorder>();
var pollSeconds = Math.Max(5, appSettings.PollIntervalSeconds);
var taskStore = new TaskStore(connectionFactory);
// Tasks and their flow live in the database. Jira is an optional mirror: without Jira settings it does nothing.
var jiraCapability = new JiraCapability(
    () => JiraCapabilityConfig.TryFrom(new IntegrationSettingsRepository(connectionFactory).Load("aiagent", pollSeconds)),
    config => new JiraClient(config),
    taskStore,
    runRecorder,
    () => new ManagerProjectRepository(connectionFactory).GetProjects()
        .Where(project => project.HasJira)
        .ToDictionary(project => project.ProjectKey, project => project.JiraProjectKey!.Trim(), StringComparer.OrdinalIgnoreCase));
// Project websites are loaded once and reused for a short time, so closing many tasks in one batch
// does not reload every manager_projects row per task.
var websiteCacheLock = new object();
var websiteCacheTtl = TimeSpan.FromSeconds(Math.Max(1, pollSeconds));
var websiteCacheLoadedAt = DateTime.MinValue;
Dictionary<string, string?> websiteCacheData = new(StringComparer.OrdinalIgnoreCase);
Func<string, string?> resolveWebsiteCached = key =>
{
    lock (websiteCacheLock)
    {
        if (DateTime.UtcNow - websiteCacheLoadedAt > websiteCacheTtl)
        {
            var loaded = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            foreach (var project in new ManagerProjectRepository(connectionFactory).GetProjects())
            {
                loaded.TryAdd(project.ProjectKey, project.WebsiteUrl);
            }
            websiteCacheData = loaded;
            websiteCacheLoadedAt = DateTime.UtcNow;
        }
        return websiteCacheData.TryGetValue(key, out var url) ? url : null;
    }
};
var scrumMasterCapability = new ScrumMasterCapability(
    () => ScrumMasterConfig.From(
        taskStore.GetSteps(),
        new IntegrationSettingsRepository(connectionFactory).Load("aiagent", pollSeconds),
        new WorkflowLabelRepository(connectionFactory).Load("aiagent")),
    new DbTaskTracker(taskStore),
    new AgentPullRequestRepository(connectionFactory),
    new GitHubMergeChecker(),
    key => new ManagerProjectRepository(connectionFactory).GetProjects()
        .Where(project => string.Equals(project.ProjectKey, key, StringComparison.OrdinalIgnoreCase))
        .Select(project => Uri.TryCreate(project.TargetRepositoryUrl, UriKind.Absolute, out var url) ? url : null)
        .FirstOrDefault(),
    runRecorder,
    new GitHubPullRequestCleaner(),
    resolveWebsite: key => resolveWebsiteCached(key));
if (JiraCapabilityConfig.TryFrom(new IntegrationSettingsRepository(connectionFactory).Load("aiagent", pollSeconds)) is null)
{
    AgentLog.LogOutput(DFLogLevel.INFO, "Startup", "Jira is not configured; tasks are kept in the database only.");
}
using var runnerClient = new RunnerClient();
var capabilities = host.Services.GetServices<IAgentCapability>().Append(new PlanningCapability(
    () => new IntegrationSettingsRepository(connectionFactory).Load("aiagent", pollSeconds),
    () => new WorkflowLabelRepository(connectionFactory).Load(PlanningCapability.AgentName),
    () => new ManagerProjectRepository(connectionFactory).GetProjects(),
    new AgentPlanRepository(connectionFactory),
    _ => new PlanningTaskTracker(taskStore),
    new RunnerPlanningRunner(runnerClient, new AgentPullRequestRepository(connectionFactory)),
    runRecorder))
    .Append(scrumMasterCapability)
    .Append(jiraCapability);
var reviewSettings = new IntegrationSettingsRepository(connectionFactory).Load("aiagent", pollSeconds);
if (string.IsNullOrWhiteSpace(reviewSettings.GitHub.GitHubRepositoryToken))
{
    AgentLog.LogOutput(
        DFLogLevel.WARNING,
        "Startup",
        "GitHub.GitHubRepositoryToken is not set; the Review capability is not registered.");
}
else
{
    string? Env(string name) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } value ? value : null;
    var repositoryToken = reviewSettings.GitHub.GitHubRepositoryToken.Trim();
    var reviewLabels = new WorkflowLabelRepository(connectionFactory).Load("aiagent");
    var gitHubOptions = new ReviewOptions(
        repositoryToken,
        Env("AIAGENT_REVIEWER_LOGIN") ?? "copilot-pull-request-reviewer",
        MaxAttempts: 3,
        CopilotToken: reviewSettings.GitHub.AgentGitHubToken,
        WorkspaceRoot: RunnerPolicy.WorkspaceRoot)
    {
        RunnerTimeout = TimeSpan.FromMinutes(Math.Max(1, appSettings.RunnerTimeoutMinutes)),
        MergeMethod = Env("AIAGENT_MERGE_METHOD") ?? "squash",
        // A value without any prefix (only commas or spaces) falls back to the defaults instead of protecting nothing.
        AgentCodePaths = Env("AIAGENT_AGENT_CODE_PATHS")?.Split(
                ',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) is { Length: > 0 } paths
            ? paths
            : AutoMergePolicy.DefaultAgentCodePaths,
        MergeRequestedLabel = reviewLabels.GetOrDefault("MergeRequestedLabel", "aiagent-merge-requested"),
        FailureLabel = reviewLabels.GetOrDefault("FailureLabel", "aiagent-failed"),
        // A red build on a tracked pull request is diagnosed always; AIAGENT_CI_FIX=off stops the agent editing code for it.
        FixCiFailures = !string.Equals(Env("AIAGENT_CI_FIX"), "off", StringComparison.OrdinalIgnoreCase),
        CiFixMaxAttempts = int.TryParse(Env("AIAGENT_CI_FIX_ATTEMPTS"), out var ciAttempts) && ciAttempts is >= 1 and <= 10
            ? ciAttempts
            : CiFailurePolicy.DefaultMaxAttempts
    };
    // Project settings are loaded once and reused for a short time, so a review cycle with many
    // tracked pull requests does not query manager_projects once per pull request.
    var autoMergeKeys = new CachedAutoMergeKeys(
        () => new ManagerProjectRepository(connectionFactory).GetProjects()
            .Where(project => project.AutoMerge)
            .Select(project => project.ProjectKey)
            .ToHashSet(StringComparer.OrdinalIgnoreCase),
        TimeSpan.FromSeconds(Math.Max(1, pollSeconds)));
    var reviewDisabledKeys = new CachedAutoMergeKeys(
        () => new ManagerProjectRepository(connectionFactory).GetProjects()
            .Where(project => !project.ReviewEnabled)
            .Select(project => project.ProjectKey)
            .ToHashSet(StringComparer.OrdinalIgnoreCase),
        TimeSpan.FromSeconds(Math.Max(1, pollSeconds)));
    var subTaskReviewEnabledKeys = new CachedAutoMergeKeys(
        () => new ManagerProjectRepository(connectionFactory).GetProjects()
            .Where(project => project.ReviewEnabled && project.SubTaskReviewEnabled)
            .Select(project => project.ProjectKey)
            .ToHashSet(StringComparer.OrdinalIgnoreCase),
        TimeSpan.FromSeconds(Math.Max(1, pollSeconds)));
    capabilities = capabilities.Append(new ReviewCapability(
        gitHubOptions,
        new AgentPullRequestRepository(connectionFactory),
        new AgentReviewAttemptRepository(connectionFactory),
        new GitRunner(repositoryToken),
        runnerClient,
        createTaskTracker: () => new DbTaskTracker(taskStore),
        recorder: runRecorder,
        plans: new AgentPlanRepository(connectionFactory),
        isAutoMergeEnabled: key => autoMergeKeys.Get().Contains(key),
        isReviewEnabled: key => !reviewDisabledKeys.Get().Contains(key),
        isSubTaskReviewEnabled: key => subTaskReviewEnabledKeys.Get().Contains(key),
        copilotReviewTimeout: () => TimeSpan.FromMinutes(
            new IntegrationSettingsRepository(connectionFactory).Load("aiagent", pollSeconds).GitHub.CopilotReviewTimeoutMinutes)));
    capabilities = capabilities.Append(new MergeCapability(
        gitHubOptions,
        new AgentPullRequestRepository(connectionFactory),
        new AgentReviewAttemptRepository(connectionFactory),
        new GitRunner(repositoryToken),
        runnerClient,
        createTaskTracker: () => new DbTaskTracker(taskStore),
        recorder: runRecorder));
}
var agentsPerInstance = AgentsPerInstancePolicy.Resolve(
    appSettings.AgentsPerInstance, Environment.GetEnvironmentVariable("AIAGENT_AGENTS_PER_INSTANCE"), out var agentsPerInstanceWarning);
if (agentsPerInstanceWarning is not null)
{
    AgentLog.LogOutput(DFLogLevel.WARNING, "Startup", agentsPerInstanceWarning);
}
var agentHost = new AgentHost(
    agentRepository,
    capabilities,
    new AgentClaimLock(connectionFactory),
    TimeSpan.FromSeconds(pollSeconds),
    new AgentStatusRepository(connectionFactory),
    ownership: new AgentOwnershipLock(connectionFactory),
    maxAgents: agentsPerInstance,
    rules: new CapabilityRuleRepository(connectionFactory),
    shutdown: new ShutdownRepository(connectionFactory));
AgentLog.LogOutput(DFLogLevel.INFO, "Startup",
    $"This instance runs up to {agentsPerInstance} agent(s) not owned by another instance.");
AgentLog.LogOutput(DFLogLevel.WARNING, "Startup",
    "AIAGENT_RUNNER_MAX_JOBS on the runner should be at least AIAGENT_INSTANCES x AIAGENT_AGENTS_PER_INSTANCE.");
var probeWorker = new ProbeRequestWorker(
    new ProbeRequestRepository(connectionFactory),
    runnerClient,
    () =>
    {
        try
        {
            return new ShutdownRepository(connectionFactory).IsPaused();
        }
        catch
        {
            // Fail closed: if the pause state cannot be read, treat the worker as paused so no new work starts.
            return true;
        }
    },
    AgentHost.ResolveInstanceName(null));
await Task.WhenAll(agentHost.RunAsync(cancellation.Token), probeWorker.RunAsync(cancellation.Token));

/// <summary>Caches a set of project keys (auto-merge on, or review off) for a short time to avoid one query per pull request.</summary>
internal sealed class CachedAutoMergeKeys(Func<HashSet<string>> load, TimeSpan lifetime)
{
    private readonly object gate = new();
    private HashSet<string> keys = new(StringComparer.OrdinalIgnoreCase);
    private DateTime loadedAtUtc = DateTime.MinValue;

    public HashSet<string> Get()
    {
        lock (gate)
        {
            if (DateTime.UtcNow - loadedAtUtc >= lifetime)
            {
                try
                {
                    keys = load();
                }
                catch (Exception ex)
                {
                    // Cache the empty default for the lifetime so an outage neither repeats the query for every
                    // pull request nor logs per pull request. Empty means auto-merge off (fail closed) and no
                    // project review-disabled (fail open).
                    keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    AgentLog.LogOutput(
                        DFLogLevel.WARNING,
                        "Startup",
                        $"Loading project settings failed; using defaults until the next refresh: {ex.Message}");
                }
                loadedAtUtc = DateTime.UtcNow;
            }
            return keys;
        }
    }
}
