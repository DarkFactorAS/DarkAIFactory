# Database access with DFCommonLib: setup and usage

This is a handoff for a Claude task in another project that should connect to and use its database the same way as
DarkAIFactory. You do not need access to that repository: the templates below are complete.
[Source files](#source-files-in-darkaifactory) lists where each part comes from.

## The rules

1. Use the `DarkFactor.Common.Lib` NuGet package (namespace `DFCommonLib`) for all database access. Do not add Entity
   Framework, Dapper or another MySQL driver. The database is MariaDB/MySQL.
2. Connection settings come from `Config/appsettings.<environment>.json`, section `DatabaseConnection`.
3. `DFServices.SetupMySql()` registers the connection factory. Classes receive `IDbConnectionFactory` by constructor
   injection and never build a connection string.
4. SQL is handwritten, always with parameters, and lives only in repository classes behind an interface.
5. A separate migration program owns the schema. It runs before the applications, which never create or alter tables.

```text
appsettings.<env>.json --> IConfigurationHelper --> IDbConnectionFactory --> repositories --> MariaDB
                                                             |
                                              migration program (IDBPatcher) --> tables + `version` history
```

## 1. Package

The package is in DarkFactor's private GitHub feed. Add it to the `.csproj`:

```xml
<PackageReference Include="DarkFactor.Common.Lib" Version="1.11.0" />
```

`NuGet.config` next to the project or solution:

```xml
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources>
    <clear />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
    <add key="DarkFactorAS" value="https://nuget.pkg.github.com/DarkFactorAS/index.json" />
  </packageSources>
  <packageSourceCredentials>
    <DarkFactorAS>
      <add key="Username" value="%NUGET_USERNAME%" />
      <add key="ClearTextPassword" value="%NUGET_TOKEN%" />
    </DarkFactorAS>
  </packageSourceCredentials>
</configuration>
```

`NUGET_USERNAME` and `NUGET_TOKEN` (a GitHub token with `read:packages`) are environment variables. In a Docker build,
pass them as build secrets, not as `ARG` or `ENV`:

```dockerfile
RUN --mount=type=secret,id=nuget_username,env=NUGET_USERNAME \
    --mount=type=secret,id=nuget_token,env=NUGET_TOKEN \
    dotnet restore
```

Version 1.11.0 supports .NET 9, 10 and 11.

## 2. Configuration

`Config/appsettings.development.json`:

```json
{
  "AppName": "MyApp",
  "EnableLogging": true,
  "DatabaseConnection": {
    "Server": "localhost",
    "Port": 3306,
    "Database": "myapp",
    "Username": "myapp",
    "Password": "",
    "SslMode": "Preferred"
  }
}
```

| Where the program runs | `Server` |
| --- | --- |
| On the host | `localhost`, with the port the database publishes |
| In the same Compose project as the database | The database's service name, with its internal port (3306) |
| In a container, with the database on the host | `host.docker.internal` |

- The file is read from `Config/` below the **current directory**, so call
  `Directory.SetCurrentDirectory(AppContext.BaseDirectory)` first and copy the file to the output directory.
- The file name uses the environment name exactly. Use lowercase names (`development`, `production`) for both the
  file and `DOTNET_ENVIRONMENT`; Linux is case-sensitive. A missing file is an error.
- This file is the only source. Environment variables such as `DatabaseConnection__Password` have no effect.
- The values are read once. Restart the program after a change.
- Commit only `appsettings.<environment>.json.example` without credentials, and add `appsettings.*.json` to
  `.gitignore` and `.dockerignore`. In containers, mount the directory read-only at `/app/Config`.
- For your own settings, derive a class from `AppSettings` and register `ConfigurationHelper<MySettings>`.

**Encrypted configuration (optional).** With `"IsConfigEncrypted": true`, the library decrypts the string values with
the key in the environment variable `<AppName>_EncryptionKey` (here `MyApp_EncryptionKey`). Create the file with the
dotnet tool `dfconfig-encrypt` from the package `DFCommonLib.ConfigEncryptor`. Never commit the key.

## 3. Migration program

A console program that waits for the database, applies the patches that are missing and exits. Exit code 0 means
success.

```csharp
// File: Migration/Program.cs
using DFCommonLib.Config;
using DFCommonLib.DataAccess;
using DFCommonLib.Logger;
using DFCommonLib.Utils;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

Directory.SetCurrentDirectory(AppContext.BaseDirectory);
var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddSingleton<IConfigurationHelper, ConfigurationHelper<AppSettings>>();
new DFServices(builder.Services).SetupLogger().SetupMySql().LogToConsole(DFLogLevel.INFO);
builder.Services.AddTransient<IStartupDatabasePatcher, AppDatabasePatcher>();

using var host = builder.Build();
using var scope = host.Services.CreateScope();
var patcher = scope.ServiceProvider.GetRequiredService<IStartupDatabasePatcher>();
patcher.WaitForConnection(); // up to 60 attempts; returns without an error if the database never answers
MigrationHistory.Initialize(scope.ServiceProvider.GetRequiredService<IDbConnectionFactory>());
if (!patcher.RunPatcher())
{
    DFLogger.LogOutput(DFLogLevel.ERROR, "Migration", "Database migration failed");
    return 1;
}

DFLogger.LogOutput(DFLogLevel.INFO, "Migration", "Database migration completed successfully");
return 0;
```

```csharp
// File: Migration/AppDatabasePatcher.cs
using DFCommonLib.DataAccess;

public class AppDatabasePatcher(IDBPatcher dbPatcher) : StartupDatabasePatcher(dbPatcher)
{
    public override bool RunPatcher()
    {
        // The base class creates `logtable` (system "StartupDatabasePatcher", patch 1).
        return base.RunPatcher() && RunItems();
    }

    private bool RunItems()
    {
        const string system = "Items";
        // Append only: the position is the patch ID. Never edit, reorder or remove a patch that has been deployed.
        string[] patches =
        [
            """
            CREATE TABLE IF NOT EXISTS `items` (
                `id` BIGINT NOT NULL AUTO_INCREMENT,
                `name` VARCHAR(255) NOT NULL,
                `enabled` BOOLEAN NOT NULL DEFAULT TRUE,
                `due_at` DATETIME NULL,
                PRIMARY KEY (`id`),
                UNIQUE KEY `uq_items_name` (`name`)
            )
            """,
            "ALTER TABLE `items` ADD COLUMN IF NOT EXISTS `note` VARCHAR(255) NULL"
        ];

        for (var i = 0; i < patches.Length; i++)
        {
            _dbPatcher.Patch(system, i + 1, patches[i]);
            // Patch() also returns false when the patch was applied earlier, so check Successful() instead.
            if (!_dbPatcher.Successful())
            {
                return false;
            }
        }

        return true;
    }
}
```

The library records applied patches in the table `version`. It creates that table with `patchId` alone as the primary
key, so patch 1 of a second system collides with patch 1 of the first. Create the table with the right key before the
patcher runs:

```csharp
// File: Migration/MigrationHistory.cs
using DFCommonLib.DataAccess;

public static class MigrationHistory
{
    public static void Initialize(IDbConnectionFactory connectionFactory)
    {
        using var command = connectionFactory.CreateCommand(
            """
            CREATE TABLE IF NOT EXISTS `version` (
                `system` VARCHAR(50) NOT NULL DEFAULT '',
                `patchId` INT NOT NULL,
                `created` DATETIME NOT NULL,
                PRIMARY KEY (`system`, `patchId`)
            )
            """);
        command.ExecuteNonQuery();
    }
}
```

This does not repair an existing `version` table. If the library already created one, run this once:
``ALTER TABLE `version` DROP PRIMARY KEY, ADD PRIMARY KEY (`system`, `patchId`)``.

- **Make every patch safe to run twice** (`IF NOT EXISTS`, `INSERT IGNORE`). The patch and its history row are not
  saved atomically.
- **Use one statement per patch.** DDL cannot be rolled back, so a patch that fails halfway stays half applied.
- **A failed patch logs its SQL but not the database error.** Run the SQL by hand to see the reason. Because the SQL is
  logged, never put credentials in a patch.

In Compose, the applications wait for the migration:

```yaml
services:
  dbmigration:
    build: ./Migration
    restart: "no"
    depends_on:
      database:
        condition: service_healthy
    volumes:
      - ./config:/app/Config:ro
  app:
    build: ./App
    depends_on:
      dbmigration:
        condition: service_completed_successfully
    volumes:
      - ./config:/app/Config:ro
  database:
    image: mariadb:11
    environment:
      MARIADB_ROOT_PASSWORD: ${MARIADB_ROOT_PASSWORD:?Set MARIADB_ROOT_PASSWORD}
      MARIADB_DATABASE: myapp
      MARIADB_USER: myapp
      MARIADB_PASSWORD: ${MARIADB_PASSWORD:?Set MARIADB_PASSWORD}
    volumes:
      - database_data:/var/lib/mysql
    healthcheck:
      test: ["CMD", "healthcheck.sh", "--connect", "--innodb_initialized"]
      interval: 10s
      timeout: 5s
      retries: 5
      start_period: 30s
volumes:
  database_data:
```

## 4. Register the database in the application

The same registration works with `Host.CreateApplicationBuilder` and `WebApplication.CreateBuilder`:

```csharp
// File: App/Program.cs
using DFCommonLib.Config;
using DFCommonLib.Logger;
using DFCommonLib.Utils;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

Directory.SetCurrentDirectory(AppContext.BaseDirectory);
var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddSingleton<IConfigurationHelper, ConfigurationHelper<AppSettings>>();
new DFServices(builder.Services).SetupLogger().SetupMySql().LogToConsole(DFLogLevel.INFO);
builder.Services.AddScoped<IItemRepository, ItemRepository>();

using var host = builder.Build();
using var scope = host.Services.CreateScope();
var items = scope.ServiceProvider.GetRequiredService<IItemRepository>();
DFLogger.LogOutput(DFLogLevel.INFO, "Startup", $"{items.List().Count} item(s) in the database.");
```

`IDbConnectionFactory` is registered as scoped, so register repositories as scoped too. In a web application each
request has a scope. In background work, create one with `CreateScope()`.

## 5. Write a repository

```csharp
// File: App/ItemRepository.cs
using System.Data;
using DFCommonLib.DataAccess;

public sealed record Item(long Id, string Name, bool Enabled, DateTime? DueAt);

public interface IItemRepository
{
    IReadOnlyList<Item> List();
    Item? Find(long id);
    long Add(string name, bool enabled, DateTime? dueAt);
    void Rename(IReadOnlyDictionary<long, string> names);
}

public sealed class ItemRepository(IDbConnectionFactory connectionFactory) : IItemRepository
{
    public IReadOnlyList<Item> List()
    {
        var result = new List<Item>();
        using var command = connectionFactory.CreateCommand(
            "SELECT `id`, `name`, `enabled`, `due_at` FROM `items` ORDER BY `name`");
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            result.Add(Read(reader));
        }

        return result;
    }

    public Item? Find(long id)
    {
        using var command = connectionFactory.CreateCommand(
            "SELECT `id`, `name`, `enabled`, `due_at` FROM `items` WHERE `id` = @id");
        command.AddParameter("@id", id);
        using var reader = command.ExecuteReader();
        return reader.Read() ? Read(reader) : null;
    }

    public long Add(string name, bool enabled, DateTime? dueAt)
    {
        // LAST_INSERT_ID() belongs to the connection, so it must be in the same command as the INSERT.
        using var command = connectionFactory.CreateCommand(
            "INSERT INTO `items` (`name`, `enabled`, `due_at`) VALUES (@name, @enabled, @due_at); " +
            "SELECT LAST_INSERT_ID();");
        command.AddParameter("@name", name);
        command.AddParameter("@enabled", enabled ? 1 : 0);
        command.AddParameter("@due_at", (object?)dueAt ?? DBNull.Value, DbType.DateTime, ParameterDirection.Input);
        return Convert.ToInt64(command.ExecuteScalar());
    }

    // Several statements that must succeed together: one connection and one transaction.
    public void Rename(IReadOnlyDictionary<long, string> names)
    {
        using var connection = connectionFactory.CreateConnection(); // already open; do not call Open()
        using var transaction = connection.BeginTransaction();
        try
        {
            foreach (var (id, name) in names)
            {
                using var command = connectionFactory.CreateCommand(
                    "UPDATE `items` SET `name` = @name WHERE `id` = @id", connection);
                command.AddParameter("@name", name);
                command.AddParameter("@id", id);
                command.ExecuteNonQuery();
            }

            transaction.Commit();
        }
        catch
        {
            transaction.Rollback();
            throw;
        }
    }

    private static Item Read(IDataReader reader) =>
        new(reader.GetInt64(0), reader.GetString(1), Convert.ToInt64(reader.GetValue(2)) != 0,
            reader.IsDBNull(3) ? null : reader.GetDateTime(3));
}
```

### Connections

- `CreateCommand(sql)` opens its own connection, and disposing the command closes it. Always use `using`.
- `CreateCommand(sql, connection)` uses your connection and leaves it open. Use it for transactions.
- Two `CreateCommand(sql)` calls use two connections, so they never share a transaction, `LAST_INSERT_ID()` or
  `GET_LOCK()`.
- The API is synchronous. There is no async version, so do not wrap calls in fake async methods.

### Pitfalls

| Pitfall | Do this |
| --- | --- |
| `AddParameter(name, dateTime)` binds a `DATE`, so the time of day is lost | Pass the type: `AddParameter(name, value, DbType.DateTime, ParameterDirection.Input)` |
| `AddParameter(name, bool)` sends the text `True`/`False`, which MariaDB rejects for `BOOLEAN` | Pass `value ? 1 : 0` |
| `ExecuteScalar<int>()` casts without converting, so `COUNT(*)` (a `long`) throws | `Convert.ToInt32(command.ExecuteScalar())` |
| `reader.GetString(i)` and similar throw on `NULL` | Check `reader.IsDBNull(i)` first |
| Calling `Open()` on a connection from `CreateConnection()` throws | It is already open |
| `IBluDbCommand.Prepare()` and `BindByName` throw `NotImplementedException` | Do not use them |
| Values concatenated into SQL | Always use parameters. For `IN (...)`, generate one parameter name per value |

Store times in UTC (`DateTime.UtcNow`). The driver returns them with `DateTimeKind.Unspecified`.

## 6. Verify

1. Run the migration twice against an empty database. Both runs must return exit code 0, and the second must apply no
   patches.
2. Check the history: ``SELECT * FROM `version` ORDER BY `system`, `patchId` ``.
3. Test repositories against a real MariaDB, not only mocks. Include a time of day, a `false`, a `NULL` and a
   transaction that rolls back; mocks do not reveal the pitfalls above.

## Troubleshooting

| Symptom | Likely cause and fix |
| --- | --- |
| `appsettings.<environment>.json` not found | Wrong `DOTNET_ENVIRONMENT`, different letter case, file not copied to the output, or `SetCurrentDirectory` missing. |
| "DB connection returned NULL" | The `DatabaseConnection` section is missing from the file. |
| Migration waits a minute, then throws a connection error | Wrong server, port or credentials. `WaitForConnection` hides the reason; the next call shows it. |
| Cannot connect from a container to `localhost` | `localhost` is the container itself. Use the service name or `host.docker.internal`. |
| Patch 1 of a new system fails with a duplicate key | The `version` table has the library's original primary key. See section 3. |
| "Encryption key is not configured" | Set `<AppName>_EncryptionKey`. |
| `dotnet restore` returns 401 | `NUGET_USERNAME` or `NUGET_TOKEN` is missing or lacks `read:packages`. |

## Checklist for the new project

1. Add `NuGet.config` and the package reference.
2. Add `appsettings.<environment>.json.example` and ignore the real files in Git and Docker.
3. Create the migration program with `MigrationHistory` and the first patches.
4. Register `IConfigurationHelper` and `SetupMySql()` in each application.
5. Write repositories behind interfaces.
6. Make the applications wait for the migration in Compose and in deployment.
7. Verify against a real MariaDB.

## Source files in DarkAIFactory

| File | Contains |
| --- | --- |
| `aiteam/config/` | Example configuration for each environment, and its README |
| `aiteam/aiteam-dbmigration/src/aiteam-dbmigration/Program.cs` | Migration program |
| `aiteam/aiteam-dbmigration/src/aiteam-dbmigration/Repository/AiDatabasePatcher.cs` | Runs the patches of every system in order |
| `aiteam/aiteam-dbmigration/src/aiteam-dbmigration/Repository/MigrationHistory.cs` | `version` table, including the primary key upgrade |
| `aiteam/aidashboard/Program.cs` | Registration in a web application |
| `aiteam/aiagent/src/AiAgent/Metrics/AgentRunRepository.cs` | Insert with `LAST_INSERT_ID()` and `DbType.DateTime` |
| `aiteam/aidashboard/Repositories/` | Repositories, including transactions |
| `aiteam/aiagent/src/AiAgent/Repositories/MySqlNamedLock.cs` | `GET_LOCK` on a dedicated connection |
| `aiteam/docker-compose.yml` | Database, migration and application order |
