using dbmigration.Repository;
using DFCommonLib.Config;
using DFCommonLib.DataAccess;
using DFCommonLib.Logger;
using DFCommonLib.Utils;
using AiTeam.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

Directory.SetCurrentDirectory(AppContext.BaseDirectory);
// DOTNET_ENVIRONMENT wins (Compose, local runs); the Infrastructure docker deploy sets only
// ASPNETCORE_ENVIRONMENT (staging/production), so fall back to it before defaulting to production.
var environmentName = (Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT") is { Length: > 0 } dotnetEnv
    ? dotnetEnv
    : Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") is { Length: > 0 } aspnetEnv
        ? aspnetEnv
        : Environments.Production).ToLowerInvariant();
var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
{
    Args = args,
    EnvironmentName = environmentName
});
builder.Services.AddSingleton<IConfigurationHelper, ConfigurationHelper<AppSettings>>();
builder.Services.AddSingleton(AppVersion.FromEntryAssembly());
new DFServices(builder.Services)
    .SetupLogger()
    .SetupMySql()
    .LogToConsole(DFLogLevel.INFO);
builder.Services.AddTransient<IStartupDatabasePatcher, AiDatabasePatcher>();

using var host = builder.Build();
var version = host.Services.GetRequiredService<AppVersion>().Value;
DFLogger.LogOutput(DFLogLevel.INFO, "Startup", $"DB migration version {version}.");
DFLogger.LogOutput(
    DFLogLevel.INFO,
    "Startup",
    $"Loading configuration for environment '{builder.Environment.EnvironmentName}': " +
    $"Config/appsettings.{builder.Environment.EnvironmentName}.json");
var settings = host.Services.GetRequiredService<IConfigurationHelper>().Settings;
DFLogger.LogOutput(
    DFLogLevel.INFO,
    "Migration",
    $"Connecting to database '{settings.DatabaseConnection.Database}' " +
    $"at {settings.DatabaseConnection.Server}:{settings.DatabaseConnection.Port}.");
using var scope = host.Services.CreateScope();
var patcher = scope.ServiceProvider.GetRequiredService<IStartupDatabasePatcher>();
patcher.WaitForConnection();
MigrationHistory.Initialize(scope.ServiceProvider.GetRequiredService<IDbConnectionFactory>());
if (!patcher.RunPatcher())
{
    DFLogger.LogOutput(DFLogLevel.ERROR, "Migration", "Database migration failed");
    Environment.ExitCode = 1;
    return;
}

DFLogger.LogOutput(DFLogLevel.INFO, "Migration", "Database migration completed successfully");
