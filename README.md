# DarkAIFactory

DarkAIFactory is DarkFactor's AI automation project. This repository currently
contains the Jira-driven AiAgent, a dashboard and the database migration tool.

## Projects

- **AiAgent** — scaffold of the new agent (`aiteam/aiagent`): an orchestrator
  (`aiagent`) and a sandbox runner (`aiagent-runner`, `--runner-server`). Stage 1
  has no workflow yet. See [the AiAgent README](aiteam/aiagent/README.md).
- **aidashboard** — a minimal ASP.NET Core application.
  See [the aidashboard README](aiteam/aidashboard/README.md).
- **dbmigration** — a one-shot executable that creates and upgrades the shared
  database before clients start. See [the migration README](aiteam/aiteam-dbmigration/README.md).

## Architecture / Dataflow

```mermaid
flowchart LR
    subgraph EXT["External systems"]
        Jira[("Jira")]
        GH[("GitHub<br/>repository + PR")]
        CCLI[["Claude Code CLI"]]
        DB[("MariaDB<br/>agent_tasks, agent_* tables,<br/>settings, manager_projects")]
    end

    subgraph SYS["DarkAIFactory services"]
        MIG["dbmigration<br/>(one-shot)"]
        DASH["aidashboard"]
        AG["aiagent<br/>(aiteam/aiagent)"]
        RUN["aiagent-runner<br/>(sandbox)"]
    end

    MIG -->|"create/upgrade schema (migrations)"| DB
    DASH <-->|"read: agent_tasks, settings, workflow labels / write: create/update agent_tasks"| DB
    DASH <-->|"read: issue stats and active AI tasks / write: user comments"| Jira
    DB -->|"credentials, settings, agent definitions, plans"| AG
    AG <-->|"intake, plans, labels, comments, status changes"| Jira
    AG -->|"clone, push branch, create PR, read review comments"| GH
    AG -->|"run plan / implement / review"| RUN
    RUN -->|"repo + prompt"| CCLI
    CCLI -->|"plan / code changes"| RUN
```

Notes:

- Jira, GitHub, Claude Code CLI and MariaDB are external; the other nodes are
  services in this repository.
- Arrows show the direction of the data; the label is its content. Run
  dbmigration before starting any other service.

## Agent skills

Shared agent skills are provided by the `.agents/skills` Git submodule. Clone
this repository with submodules:

```sh
git clone --recurse-submodules https://github.com/DarkFactorAS/DarkAIFactory.git
```

For an existing checkout, initialize or update submodules with:

```sh
git submodule update --init --recursive
```

## CI

Pushes to `main` and pull requests run the aiagent and aidashboard .NET and Docker
workflows in [.github/workflows](.github/workflows). The aiagent .NET workflow
also builds/tests dbmigration. Docker CI uses the shared
`infrastructure-docker-ci.yml@v1.10` workflow from `DarkFactorAS/Infrastructure`.

### Unit test coverage

The target is 90% line coverage. CI only reports coverage (job summary and the
`coverage-aiagent` / `coverage-aidashboard` artifacts); there is no threshold or gate.
The baseline is in [docs/coverage-baseline.md](docs/coverage-baseline.md).

.NET (run from the repository root):

```sh
dotnet test aiteam/aiagent/tests/AiAgent.Tests/AiAgent.Tests.csproj --settings aiteam/coverlet.runsettings --collect:"XPlat Code Coverage"
dotnet tool install -g dotnet-reportgenerator-globaltool
reportgenerator -reports:"**/coverage.cobertura.xml" -targetdir:coverage-report -reporttypes:"Html;MarkdownSummaryGithub"
```

Use the same `dotnet test` command with `aiteam/aidashboard/tests/aidashboard.Tests.csproj` or
`aiteam/aiteam-dbmigration/tests/aiteam-dbmigration.Tests/aiteam-dbmigration.Tests.csproj`.

JavaScript (`aiteam/aidashboard`): `npm run test:coverage` writes `coverage/coverage-summary.json`
and a Cobertura report to `coverage/`.

Excluded (see `aiteam/coverlet.runsettings`): SQL code (`Repositories/*.cs`,
`aiteam-dbmigration/Repository/*.cs`, `Metrics/AgentRunRepository.cs`, `shared/*Repository.cs`),
which is not measured or targeted, and `Program.cs` (host bootstrapping), plus generated code.
`aiteam/shared` code is counted inside the AiAgent and aidashboard assemblies.

### Security scanning (Snyk)

`.github/workflows/snyk.yml` runs `snyk test --all-projects` (open-source
dependencies, fails on high severity and above). It runs once per day and is
skipped when `main` has no commits in the last 24 hours. To run it manually, open
Actions → Snyk → Run workflow; manual runs always scan. It requires the
repository secret `SNYK_TOKEN`; the run fails with a clear error if it is missing.

A CodeQL workflow (`codeql.yml`) scans C# and the workflow files on pull
requests targeting `main`/`master`, in merge groups and on a weekly schedule.
Results appear under Security > Code scanning. Pull requests from forks have no NuGet secrets, so the C# restore may
fail there.

### Docker Compose

`aiteam/docker-compose.yml` runs `aiteam-dbmigration`, `aiagent` with `aiagent-runner`,
`aidashboard`, `adminer` and the MariaDB database. Export `NUGET_USERNAME` and `NUGET_TOKEN` (see
`aiteam/.env.example`) and start everything with
`docker compose -f aiteam/docker-compose.yml up -d --build --remove-orphans`.
Log the runner in to Claude Code with `./login_claude.sh` (Windows: `login_claude.cmd`).
`aiagent`, `aiagent-runner`, `aidashboard` and the database restart automatically (`unless-stopped`);
`aiteam-dbmigration` and `adminer` do not.
The GitHub token stored in the `settings` table needs Contents: write and
Pull requests: write on the target repository (see [aiagent](aiteam/aiagent/README.md)).

## Deployment

Each service has its own deploy workflow, and
[AI Team - Deploy](.github/workflows/aiteam-deploy.yml) deploys everything in order:
config, database migration, then aiagent and the dashboard.

[AiAgent - Deploy](.github/workflows/aiagent-deploy.yml) builds the `runner` and
`orchestrator` targets of the aiagent Dockerfile and runs `aiagent-runner-<environment>`
and `AIAGENT_INSTANCES` orchestrator containers (`aiagent-<environment>-<n>`) on the
`self-hosted-<environment>` runner. It does not use the Infrastructure docker workflows,
which cannot build a Docker target or start containers with volumes, a network or a
command. A manual run deploys to the chosen environment (`staging` by default), and a
published release deploys to `production`. It waits for the runner's `/health` and checks
that the orchestrators keep running. The orchestrator config comes from
[AI Team - Deploy Config](.github/workflows/aiteam-deploy-config.yml); the runner needs a
one-time Claude Code login per environment. See [aiagent](aiteam/aiagent/README.md#deploy).

The aiagent containers use `--restart unless-stopped`, like the dashboard, so they come back after
crashes and after a host or Docker daemon reboot. The dashboard's "Pause agents" pauses them in place
(the processes keep running) until "Resume". There is no retry cap; crash loops show up in the
dashboard's 90-second heartbeat liveness and in the deploy verification.

The [AI dashboard](.github/workflows/aidashboard-deploy.yml) deployment workflow is pinned to Infrastructure `v1.10`. That tag no
longer has `infrastructure-server-deploy.yml` (removed in `v1.8`), so the
dashboard builds its image with `infrastructure-docker-build-image.yml` and
runs it with `infrastructure-docker-deploy.yml` on the
`self-hosted-<environment>` runner. A manual run deploys to the chosen
environment (`staging` by default), and a
published release deploys to `production`. The dashboard container uses the
deployment workflow's default restart policy, `unless-stopped`. This is not
Docker's own default, which is `no` when no restart policy is specified.

Database migrations have their own manual workflow,
[AI Team DB Migration - Deploy](.github/workflows/aiteam-dbmigration-deploy.yml),
because a schema change affects the agent workers as well as the dashboard. Run
it before deploying any app that needs the new schema; the dashboard deploy no
longer runs it. You choose `staging` or `production` when starting it. The
workflow runs the migrator in the foreground, with the migration-only config
(database settings only) from `${CONFIG_SERVER_PATH}/aiteam/dbmigration`, and
reports its exit status.

All configuration is written by one workflow,
[AI Team - Deploy Config](.github/workflows/aiteam-deploy-config.yml), which
generates `${CONFIG_SERVER_PATH}/aiteam/dbmigration`, `aiteam/aiagent` and
`aiteam/aidashboard` from the component templates. Run it per environment before
the first deploy and after a template change (a template change on `master`
deploys it to `staging`), then rerun the affected deploy. The migrator, the
aiagent orchestrators and the dashboard each mount their directory read-only at
`/app/Config`; the migration and aiagent deploys stop early if their config is
missing. All of these
workflows need the
`CONFIG_SERVER_PATH` variable and, if their config is encrypted, the
`CONFIG_ENCRYPTIONKEY` secret.

### Required GitHub setup

- A self-hosted Linux runner with Docker and access to the private reusable
  Infrastructure workflow.
- GitHub environments named `staging` and `production`, with any desired
  approval rules, each with a `self-hosted-<environment>` runner.
- Secrets `NUGET_USERNAME` and `NUGET_TOKEN`.
- Database settings for all three clients: variables `DATABASE_SERVER`,
  `DATABASE_PORT`, `DATABASE_NAME`, and secrets `DATABASE_USERNAME`,
  `DATABASE_PASSWORD`, available to each environment.
- Repository variables `AIDASHBOARD_STAGING_PORT` and
  `AIDASHBOARD_PRODUCTION_PORT`, containing distinct numeric host ports
  (1-65535). These are repository variables because reusable-workflow inputs
  cannot read the called job's environment variables.

All three clients require the same configured database for Jira/GitHub settings.
Run dbmigration against that database (`aiteam-dbmigration-deploy.yml`) before deploying
any client that needs a new schema; Compose handles it locally. Clients no longer create tables.

### Known limitations

- The deployed containers do not join the Compose database network:
  `aiteam_database` is only resolvable there. Set `DATABASE_SERVER` to a host the
  containers can reach from their Docker network.
- The dashboard deploy starts its container detached without checking that the
  application is ready. Verify startup before promoting to production.

The dashboard [Dockerfile](aiteam/aidashboard/Dockerfile) and the aiagent
[Dockerfile](aiteam/aiagent/Dockerfile) use the same NuGet BuildKit secrets. Images
contain no runtime configuration: it is mounted read-only at `/app/Config`.
