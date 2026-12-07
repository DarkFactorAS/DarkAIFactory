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
`infrastructure-docker-ci.yml@v1.8` workflow from `DarkFactorAS/Infrastructure`.

### Security scanning (Snyk)

`.github/workflows/snyk.yml` runs `snyk test --all-projects` (open-source
dependencies, fails on high severity and above). It runs once per day and is
skipped when `main` has no commits in the last 24 hours. To run it manually, open
Actions → Snyk → Run workflow; manual runs always scan. It requires the
repository secret `SNYK_TOKEN`; the run fails with a clear error if it is missing.

A CodeQL workflow (`codeql.yml`) scans C# and the workflow files on pull
requests, pushes to `main` and weekly. Results appear under Security > Code
scanning. Pull requests from forks have no NuGet secrets, so the C# restore may
fail there.

### Docker Compose

`aiteam/docker-compose.yml` runs `aiteam-dbmigration`, `aiagent` with `aiagent-runner`,
`aidashboard`, `adminer` and the MariaDB database. Export `NUGET_USERNAME` and `NUGET_TOKEN` (see
`aiteam/.env.example`) and start everything with
`docker compose -f aiteam/docker-compose.yml up -d --build --remove-orphans`.
Log the runner in to Claude Code with `./login_claude.sh` (Windows: `login_claude.cmd`).
The GitHub token stored in the `settings` table needs Contents: write and
Pull requests: write on the target repository (see [aiagent](aiteam/aiagent/README.md)).

### AI auto-approve

`.github/workflows/ai-approve.yml` uses GitHub's built-in CLI and REST API to
approve a pull request targeting `main` or `develop` only after Copilot submits a
review on the current head with no inline comments. It does not check out or run
pull request code. The workflow requires an `ai-approval` environment configured
with deployment branch restrictions for `main` and `develop`, containing:

- Secret `GH_TOKEN`: fine-grained PAT of a dedicated bot account (not the PR
  author) with Pull requests: write. Store it in the protected environment, not
  as a repository secret.
- Variable `GH_USERNAME`: the bot account's login.
- Optionally, branch protection requiring the bot's approval.

## Deployment

The [Deploy - Production](.github/workflows/deploy.yml) workflow deploys
aiteam-dbmigration, AITechLead (`aiteam/aimanager`), AIWorker, AIClaudeWorker
(`aiteam/aiclaudeworker`), AIReviewWorker (`aiteam/aireviewworker`), AiAgent (`aiteam/aiagent`) and AIJiraManager
(`aiteam/aijiramanager`) using the reusable
`infrastructure-server-deploy.yml` workflow, pinned to `v1.8`. It runs only via
manual `workflow_dispatch` and deploys only to `production`. The jobs run in
order: aiteam-dbmigration, then AITechLead, then AIWorker, then AIClaudeWorker, then AIReviewWorker, then AiAgent, then AIJiraManager. Deployments are serialized.

The [AI dashboard](.github/workflows/aidashboard-deploy.yml) keeps its own
separate deployment workflow, pinned to Infrastructure `v1.9`. That tag no
longer has `infrastructure-server-deploy.yml` (removed in `v1.8`), so the
dashboard builds its image with `infrastructure-docker-build-image.yml` and
runs it with `infrastructure-docker-deploy.yml` on the
`self-hosted-<environment>` runner. A merged pull request deploys to `staging`,
a manual run deploys to the chosen environment (`staging` by default), and a
published release deploys to `production`. For now the dashboard container is started
with `restart_automatically: false` (no Docker restart policy) while this
deploy is being tested; remove that line to go back to `unless-stopped`.

Database migrations have their own manual workflow,
[AI Team DB Migration - Deploy](.github/workflows/aiteam-dbmigration-deploy.yml),
because a schema change affects the agent workers as well as the dashboard. Run
it before deploying any app that needs the new schema; the dashboard deploy no
longer runs it. You choose `staging` or `production` when starting it. The
workflow generates a migration-only config under
`${CONFIG_SERVER_PATH}/aiteam/dbmigration` containing only database settings,
then runs the migrator in the foreground and reports its exit status.

The dashboard mounts `${CONFIG_SERVER_PATH}/aiteam/aidashboard` at `/app/Config`;
[AI Dashboard - Deploy Config](.github/workflows/aidashboard-deploy-config.yml)
must have written that config first. Both workflows need the
`CONFIG_SERVER_PATH` variable and, if their config is encrypted, the
`CONFIG_ENCRYPTIONKEY` secret.

### Required GitHub setup

- A self-hosted Linux runner with Docker and access to the private reusable
  Infrastructure workflow.
- A GitHub environment named `production` (and `staging` for the dashboard),
  with any desired approval rules.
- Secrets `NUGET_USERNAME` and `NUGET_TOKEN`.
- Database settings for all three clients: variables `DATABASE_SERVER`,
  `DATABASE_PORT`, `DATABASE_NAME`, and secrets `DATABASE_USERNAME`,
  `DATABASE_PASSWORD`, available to each environment.
- Repository variables `AIDASHBOARD_STAGING_PORT` and
  `AIDASHBOARD_PRODUCTION_PORT`, containing distinct numeric host ports
  (1-65535). These are repository variables because reusable-workflow inputs
  cannot read the called job's environment variables.

The agents pass `external_port: 0` because they have no HTTP listener; the
Infrastructure workflow nevertheless publishes an unused ephemeral port.
All three clients require the same configured database for Jira/GitHub settings.
Run dbmigration against that database before deploying any client. The AI Team
deploy workflow does this by deploying aiteam-dbmigration first; the dashboard
relies on the separate migration workflow; Compose handles it locally.
Clients no longer create tables.

### Deployment blockers

**These entrypoints are not yet working deployments.** They intentionally use
the existing Infrastructure workflow unchanged; compatibility must be addressed
there before running them:

- Infrastructure unconditionally substitutes database values in
  `<project_path>/Config/appsettings.<environment>.json`. This repository instead keeps ignored runtime JSON under
  [aiteam/config](aiteam/config), with lowercase `production`, `development`, and
  `acceptance` filenames. The expected staging/production files
  do not exist at the Infrastructure paths.
- Images deliberately exclude runtime configuration. Infrastructure must
  support read-only configuration mounts for database credentials rather than
  baking Jira/GitHub credentials into images. Jira/GitHub credentials live in
  the shared database, not in images.
- Infrastructure sets only `ASPNETCORE_ENVIRONMENT` to lowercase `staging` or
  `production`. Agents select configuration using `DOTNET_ENVIRONMENT`, and
  the web app selects the ASP.NET Core environment filename. Environment names
  and config filenames are lowercase in all three apps, matching Infrastructure.
- Infrastructure does not join the Compose database network. All three
  client containers need network access to the configured MariaDB host;
  `aiteam_database` is only resolvable on its Docker network.
- Infrastructure starts detached containers without checking application
  readiness. Successful startup must be verified before promoting to production.

The dashboard now has a [Dockerfile](aiteam/aidashboard/Dockerfile) using the
same NuGet BuildKit secrets as the agents. It requires a runtime config mount
at `/app/Config` (the shared `aiteam/config` folder) and database access, just like local deployment.
