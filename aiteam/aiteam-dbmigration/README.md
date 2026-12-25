# aiteam-dbmigration

Standalone .NET 11 executable that creates/upgrades the database used by
aiagent and aidashboard. Clients only read/write data; none creates
tables or applies migrations.

## Configuration and local execution

Copy the appropriate template from the shared `../config/` directory to the same filename
without `.example`, preserving any existing runtime config. Set
`DatabaseConnection` once for all clients and dbmigration.
See [App configuration](../config/README.md) for environments and credentials.

From the repository root:

```sh
dotnet build aiteam/aiteam-dbmigration/src/aiteam-dbmigration/aiteam-dbmigration.csproj --configuration Debug
DOTNET_ENVIRONMENT=development dotnet run --project aiteam/aiteam-dbmigration/src/aiteam-dbmigration/aiteam-dbmigration.csproj
dotnet test aiteam/aiteam-dbmigration/tests/aiteam-dbmigration.Tests/aiteam-dbmigration.Tests.csproj
```

VS Code provides **build aiteam-dbmigration**, **run aiteam-dbmigration** and **test aiteam-dbmigration**
tasks. The run task uses `DOTNET_ENVIRONMENT` from the process environment. When it is
not set, the program falls back to `ASPNETCORE_ENVIRONMENT` (set by the Infrastructure
docker deploy) and then to `production`.

The program prints the environment and database name/host/port without
credentials, waits for the connection, applies migrations and exits. Success
returns exit code 0; a reported patch failure returns 1 and exceptions also fail
the process. Do not start clients unless migration completed successfully.

## Tables and upgrade compatibility

Existing migration systems and IDs are retained; new upgrades append patches:

| System | ID | Operation |
| --- | --- | --- |
| `StartupDatabasePatcher` | 1 | Base logging table (`logtable`) |
| `StartupDatabasePatcher` | 2 | `manager_projects` |
| `StartupDatabasePatcher` | 3 | `manager_plans` |
| `StartupDatabasePatcher` | 4 | Nullable plan fingerprint (`requirements_hash`) and Jira source timestamp (`source_updated`) |
| `StartupDatabasePatcher` | 5 | `pull_requests` (Jira key, repository, PR number, unique PR URL), written by the retired aiworker; dropped by `LegacyAgentCleanup` 2 |
| `IntegrationSettings` | 1 | `settings` with shared/client scope constraint |
| `IntegrationSettings` | 2 | Default settings rows (empty credentials) |
| `IntegrationSettings` | 10 | Scope constraint allows the `aiclaudeworker` client (`GitHub.GitHubRepositoryToken`, `Claude.AnthropicApiKey`, `Claude.AgentModel`) |
| `IntegrationSettings` | 11 | `aiclaudeworker` rows (empty credentials, model `claude-sonnet-5-5`) |
| `IntegrationSettings` | 12 | Removes the obsolete `shared` / `Jira.JiraJql` row |
| `WorkflowLabels` | 4 | `aiclaudeworker` labels, equal to the `aiworker` defaults |
| `WorkflowLabels` | 5-6 | `aiagent-*` labels; 6 adds `aiagent` `MergeRequestedLabel` = `aiagent-merge-requested` (insert only, existing rows unchanged) |
| `AgentTasks` | 1 | `agent_tasks` (`CREATE TABLE IF NOT EXISTS`; project key, title, description, status New/Created/Failed, Jira key, created/updated), used by the dashboard task API |
| `ReviewCommentAttempts` | 1 | `review_comment_attempts` (`CREATE TABLE IF NOT EXISTS`; used by the retired review worker; dropped by `LegacyAgentCleanup` 1) |
| `LegacyAgentCleanup` | 1-3 | `DROP TABLE IF EXISTS` for `review_comment_attempts`, `pull_requests` and `manager_plans` (tables used only by the retired agents) |
| `LegacyAgentCleanup` | 4 | Deletes `workflow_labels` rows of `aimanager`, `aiworker` and `aiclaudeworker` |
| `LegacyAgentCleanup` | 5-6 | Deletes `settings` rows of the clients `aimanager`, `aiworker`, `aiclaudeworker`, `aibuildpage` and the unused `aidashboard` rows `Jira.JiraPickupLabel`, `Jira.JiraAnalyzedLabel`, `GitHub.GitHubRepositoryToken`, `GitHub.AgentModel` |
| `LegacyAgentCleanup` | 7 | Replaces `ck_settings_scope`: `shared` (non client-scoped names), `aidashboard` (`Dashboard.AiLabels`, `Dashboard.ActiveStatuses`, `Dashboard.CardLabels`, `Dashboard.TeamName`), `aiagent` (`GitHub.GitHubRepositoryToken`, `Claude.AnthropicApiKey`) |
| `AgentTables` | 18 | DFAI-251: replaces `ck_settings_scope` again so `aidashboard` may also have `Dashboard.TeamName` (the dashboard team name); run before deploying the new dashboard |
| `AgentTables` | 19 | DFAI-268: adds the nullable columns `last_error_at` (UTC), `last_error_capability`, `last_error_issue_key` and `last_error_message` (cleaned, max 300 characters) to `agent_status` (`ADD COLUMN IF NOT EXISTS`); run before deploying the new aiagent and dashboard |
| `AgentTables` | 20 | DFAI-269: adds pull-request lifecycle state (`Open`, `Merged`, `Closed`), a nullable state-updated timestamp, and a state index to `agent_pull_requests`; existing rows default to `Open` and are corrected on their next check |
| `AgentTables` | 21 | DFAI-272: adds `human_gated` (`TINYINT(1) NOT NULL DEFAULT 1`) and `human_gated_reason` (`VARCHAR(32) NULL`) to `agent_plans` (`ADD COLUMN IF NOT EXISTS`); existing plans become gated, so they are never merged automatically; run before deploying the new aiagent |
| `AgentTables` | 22 | `llm_rate_limits` (`CREATE TABLE IF NOT EXISTS`; primary key `provider` + `window_name`, `utilization`, nullable `resets_at`, `measured_at`, nullable `budget` and `calibrated_at`; the weighted-token budget the dashboard calibrates from it, all times UTC) |
| `AgentTables` | 23 | Adds the nullable `agent_pull_requests.auto_merge_blocked` (`VARCHAR(300) NULL`, `ADD COLUMN IF NOT EXISTS`): why a ready pull request was not merged automatically; written by aiagent each review cycle and shown next to the Merge button in the dashboard |
| `AgentTables` | 24 | DFAI-467: adds `agent_definitions.poll_interval_seconds` (`INT NOT NULL DEFAULT 30`, existing rows get 30) with `CHECK (poll_interval_seconds BETWEEN 5 AND 86400)` (`ADD COLUMN/CONSTRAINT IF NOT EXISTS`); run before deploying the new aiagent |
| `AgentTables` | 25-26 | DFAI-506: adds the nullable `agent_definitions.sort_order` (`INT NULL`, `ADD COLUMN IF NOT EXISTS`) for the manual agent order on the dashboard Agents page; existing rows are backfilled 0, 1, 2, ... by name, id, only where `sort_order` is `NULL`; run before deploying the new dashboard |
| `AgentTables` | 27 | DFAI-611: `system_shutdown` (`CREATE TABLE IF NOT EXISTS`; `requested_at`, `requested_by`, `state` ENUM('requested','restarted'), `restarted_at`): shutdown requests for shutdown mode; timestamps are written with the database clock (`NOW(6)`) |
| `AgentTables` | 28 | DFAI-611: `agent_instances` (`CREATE TABLE IF NOT EXISTS`; primary key `instance`, `started_at`, `heartbeat_at`, `state` ENUM('Running','ShuttingDown','Stopped')): the running aiagent instances and their heartbeat; timestamps are written with the database clock (`NOW(6)`) |
| `AgentTables` | 29 | DFAI-664: `system_pause` (`CREATE TABLE IF NOT EXISTS`; `id`, `paused_at`, `paused_by`, `resumed_at`, `resumed_by`): the persistent pause set by the dashboard Shutdown, separate from `system_shutdown`. An active pause is the row with the highest `id` where `resumed_at IS NULL`; timestamps are written with the database clock (`NOW(6)`) |
| `AgentTables` | 30 | DFAI-664: `agent_instances.state` ENUM extended to `('Running','ShuttingDown','Stopped','Paused')` (`MODIFY`, re-runnable; existing rows are preserved) |
| `AgentTables` | 31 | DFAI-732: `llm_probe_requests` (`CREATE TABLE IF NOT EXISTS`; id, provider, requested_at, requested_by, claimed_by, claimed_at, completed_at, status ENUM('pending','running','done','failed','busy'), error VARCHAR(300); index (status, requested_at)): "Measure now" Claude probe requests written by the dashboard and claimed by aiagent; times UTC; run before deploying the new aiagent and dashboard |
| `AgentTables` | 32 | DFAI-742: adds the nullable `agent_pull_requests.merge_commit_sha` (`CHAR(40) NULL`) and `merge_base_ref` (`VARCHAR(255) NULL`) (`ADD COLUMN IF NOT EXISTS`): the merge commit and base branch of a merged pull request, filled by the aiagent ScrumMaster backfill and shown read-only in the dashboard task view; run before deploying the new aiagent and dashboard |
| `LegacyAgentCleanup` | 8 | Removes the legacy labels `ai-manager-planned`, `ai-analyzed`, `ai-agent-picked` from `Dashboard.AiLabels`; if nothing is left, uses the `aiagent` labels from `workflow_labels` |
| `LlmModels` | 1 | `llm_models` (`CREATE TABLE IF NOT EXISTS`; `llm_provider` ENUM('Claude','Copilot'), `name` for the dropdown, `model` value, `is_default`, `sort_order`; unique per provider and model, and per provider and name) |
| `LlmModels` | 2 | Seed models (`INSERT IGNORE`): Claude `Default (Sonnet 5.5)` = `claude-sonnet-5-5` (default), Opus 5.5, Haiku 5.5, Fable 5.2; Copilot `Default` = empty (CLI default), GPT-5, Claude Sonnet 4.5 |
| `LlmModels` | 3 | DFAI-474: adds `llm_models.status` (`ENUM('active','inactive','paused') NOT NULL DEFAULT 'active'` (`paused` stays in the enum for compatibility but is no longer used; pausing is per provider in `llm_providers`), `ADD COLUMN IF NOT EXISTS`, so it can run twice); existing rows become `active` |
| `LlmModels` | 4 | Seeds the same models again with an explicit `status` of `active` (`INSERT IGNORE`; edited rows are kept) |
| `LlmProviders` | 1 | `llm_providers` (`CREATE TABLE IF NOT EXISTS`; primary key `provider` ENUM('Claude','Copilot'), `paused` BOOLEAN default FALSE, `updated_at`): the provider-level pause read by aiAgent and the dashboard |
| `LlmProviders` | 2 | Seeds one unpaused row per provider (`INSERT IGNORE`; existing rows and their paused state are kept) |
| `LlmProviders` | 3 | Adds `llm_providers.disabled` (`BOOLEAN NOT NULL DEFAULT FALSE`, `ADD COLUMN IF NOT EXISTS`, so it can run twice); stored next to `paused`, which it does not replace; existing rows keep their `paused` value. aiAgent skips agents whose provider is disabled (disabled takes priority over paused), and the dashboard reads and sets the flag (`/api/llm-providers`, `/api/llm-providers/disabled`); run before deploying the new aiagent and dashboard |
| `LlmProviders` | 4-8 | Auto-pause columns on `llm_providers`, one `ADD COLUMN IF NOT EXISTS` patch each (safe to run twice): `auto_paused` (`BOOLEAN NOT NULL DEFAULT FALSE`), `auto_pause_reason` (`VARCHAR(255) NULL`, e.g. "Claude weekly 93%"), `auto_paused_at` (`DATETIME NULL`), `auto_pause_resets_at` (`DATETIME NULL`, the ResetsAt of the bar that triggered the pause), `auto_pause_suppressed_until` (`DATETIME NULL`, set when a user chooses to run anyway until the bar resets). Existing rows get `auto_paused = FALSE` and NULL elsewhere. Live consumers: the aidashboard `ProviderAutoPauseService` starts with the dashboard and sets these fields, and aiAgent skips agents whose provider is `auto_paused`, so applying this migration and deploying the new dashboard and aiagent changes behavior (providers can be paused automatically); `auto_paused` is never mixed with the manual `paused`; run before deploying the new aiagent and dashboard |
| `CapabilityRules` | 1 | `capability_rulesets` (`CREATE TABLE IF NOT EXISTS`; `name` primary key, `capability` ENUM('Jira','Planning','Builder','Review'), `description`, `enabled`) |
| `CapabilityRules` | 2 | `capability_rules` (`CREATE TABLE IF NOT EXISTS`; `ruleset` foreign key to `capability_rulesets.name` with cascade, `rule_key` unique per ruleset, `sort_order`, `rule_text`, `enabled`) |
| `CapabilityRules` | 3-4 | Seed rulesets `Planning.Triage`, `Builder.Implement`, `Review.FixComments`, `Review.MergeConflict` and their prompt rules, taken from the text aiagent used to hard-code (`INSERT IGNORE`; edited, disabled or deleted rows are kept); run before deploying the new aiagent |
| `TaskTracker` | 1-2 | `task_flow_steps` (step key, name, sort order, category `ToDo`/`InProgress`/`Done`, `is_initial`, `is_system`, `jira_status`, `auto_advance_to`/`auto_advance_when`) and the seeded flow `Backlog`, `ToDo`, `Selected` (initial), `InProgress`, `CodeReview`, `InReview`, `Done`; `jira_status` comes from the old `Jira.*Status` settings when present |
| `TaskTracker` | 3-5 | `task_flags` (flag key + readable name) seeded with the aiagent flags and the `workflow_labels[aiagent]` values |
| `TaskTracker` | 6-8 | `agent_tasks`: `task_key`, `flow_step`, `issue_type`, `parent_task_id`, `priority`, `correlation_id`, `jira_synced_hash`, MEDIUMTEXT description; drops the old status check; unique task key and indexes |
| `TaskTracker` | 9-16 | `task_key_counters` (seeded from every known key), task keys for existing rows (the Jira key, else the next number), flow step for existing rows (PRs all merged → `Done`, a PR open → `InReview`, Jira-linked → `Backlog`, else `Selected`), status `Created`, and the Jira mirror hash of Jira-linked rows so the mirror does not overwrite them |
| `TaskTracker` | 17-19 | `agent_task_flags`, `agent_task_comments`, `agent_task_links` |
| `MergeCapability` | 1-4 | Adds `Merge` to the capability ENUMs of `agent_capabilities`, `agent_status`, `agent_runs` and `capability_rulesets` (runs last, after `TaskTracker` redefines them) |
| `MergeCapability` | 5-6 | Renames the ruleset `Review.MergeConflict` to `Merge.MergeConflict` (capability `Merge`; the rules follow through `ON UPDATE CASCADE`, edits survive) and enables `Merge` for every agent that has `Review`, with the same enabled state; run before deploying the new aiagent |
| `ManagerProjectAutoMerge` | 1 | DFAI-353: adds `manager_projects.auto_merge` (`BOOLEAN NOT NULL DEFAULT FALSE`, `ADD COLUMN IF NOT EXISTS`); replaces the `AIAGENT_AUTO_MERGE` environment variable, so automatic merge is off for every project until enabled in the dashboard; run before deploying the new aiagent and dashboard |
| `TaskModeFlags` | 1 | DFAI-318: registers `aiagent-tech-discussion` (Tech discussion) and `aiagent-create-tasks` (Create AI tasks requested) as system flags in `task_flags`; rows the task store had auto-registered become system flags and get the name and description unless edited in the dashboard |
| `TaskModeFlags` | 2 | DFAI-318: registers the sparring flags `aiagent-sparring`, `aiagent-sparring-ready` (no more questions, Approve Plan shown) and `aiagent-sparring-approved` as system flags, with the same upsert rules as patch 1; run before deploying the new aiagent and dashboard |
| `TaskTracker` | 20-24 | Adds `ScrumMaster` to the capability ENUMs (`agent_capabilities`, `agent_status`, `agent_runs`, `capability_rulesets`) and gives every agent with the Jira capability a ScrumMaster row with the same enabled state |
| `TaskTracker` | 25-26 | `agent_task_comments.author_type` (`Agent`, `User`, `System`) and `reply_to_id` (the answered comment, `ON DELETE SET NULL`); earlier dashboard notes become `System` |
| `TaskTemplates` | 1 | `task_templates` (`CREATE TABLE IF NOT EXISTS`; DFAI-600): global task templates shared by all projects (`id`, `name` unique ignoring case, `description` MEDIUMTEXT, `mode` ENUM('task','sparring') default `task`, `created_at`, `updated_at`) |
| `IntegrationSettingsReviewEnabled` | 1 | DFAI-685: seeds the global setting `settings('shared','GitHub.ReviewEnabled','true')` (`ON DUPLICATE KEY UPDATE` keeps an existing value, so an existing `false` stays; `false` = review never blocks merge); `ck_settings_scope` is unchanged |
| `IntegrationSettingsCopilotReviewTimeout` | 1 | DFAI-749: seeds the global setting `settings('shared','GitHub.CopilotReviewTimeoutMinutes','15')` (minutes a sub-task PR may wait in InReview without any Copilot review before it is merged anyway; `0` = off; `ON DUPLICATE KEY UPDATE` keeps an existing value); `ck_settings_scope` is unchanged |
| `ManagerProjectReviewEnabled` | 2 | DFAI-727: adds `manager_projects.review_enabled` (`BOOLEAN NOT NULL DEFAULT TRUE`, `ADD COLUMN IF NOT EXISTS`); copies the global `GitHub.ReviewEnabled` setting into every project (only a stored `false`, trimmed and case-insensitive, turns review off) and retains the global row for existing consumers; runs after `IntegrationSettingsReviewEnabled` |
| `ManagerProjectSubTaskReviewEnabled` | 1 | DFAI-756: adds `manager_projects.subtask_review_enabled` (`BOOLEAN NOT NULL DEFAULT FALSE`, `ADD COLUMN IF NOT EXISTS`); GitHub review blocks merge for sub-task PRs only when this and `review_enabled` are on; runs after `ManagerProjectReviewEnabled` |

Existing databases reuse their migration history. Already applied patches are
skipped; configured values, mappings and plans are preserved. Back up the database
before upgrades. Patch 4 uses `ADD COLUMN IF NOT EXISTS` so it can recover from a
failed history write without losing plans. Existing rows have null freshness
metadata.

### Removing the legacy agents (DFAI-215)

`LegacyAgentCleanup` permanently deletes the history of the retired agents
(`manager_plans`, `pull_requests`, `review_comment_attempts`, and their labels and settings
rows). `manager_projects`, `agent_tasks`, all `agent_*` tables and `logtable` are kept.
Existing patches are never edited because fresh databases replay them in order; the cleanup
is a forward-only system whose patches are all idempotent.

> The retired agents are no longer deployed: the old `aiteam-deploy.yml` workflow was removed.
> Each remaining service has its own deploy workflow: `aiteam-dbmigration-deploy.yml`,
> `aidashboard-deploy.yml` and `aiagent-deploy.yml` (with `aiteam-deploy-config.yml` for all
> their configuration).

Rollout:

1. Stop any old agent that is still running.
2. Back up the database.
3. Deploy the aidashboard and aiagent versions that no longer read the legacy labels
3. Run dbmigration against the target database with `aiteam-dbmigration-deploy.yml`.
4. Deploy the aidashboard and aiagent versions that no longer read the legacy labels
   and clients with `aidashboard-deploy.yml` and `aiagent-deploy.yml`.
Before applying patches, dbmigration upgrades the library's
`version` table primary key from `patchId` alone to (`system`, `patchId`), retaining
existing rows and allowing both migration systems to use their original IDs.
Settings creation and seeding can recover from a previous failed history write
without overwriting existing setting values.
Run one migration process at a time; do not run it concurrently
with older clients that still perform startup migrations.

## Docker and Compose

Configure `aiteam/config/appsettings.production.json` (or the selected
environment) before running:

```sh
docker compose --env-file aiteam/.env -f aiteam/docker-compose.yml run --build --rm aiteam-dbmigration
```

Populate the empty credential settings after the initial migration, then start
the agents. Normal Compose startup also runs the one-shot `aiteam-dbmigration` service
after MariaDB is healthy; both agents wait for its successful completion.
`AITEAM_CONFIG_PATH` overrides the shared read-only `/app/Config` mount for all services.
For upgrades, explicitly rerun the command above before restarting clients.

The Docker build uses the same private NuGet feed and BuildKit secrets as the
clients:

```sh
docker build . -f aiteam/aiteam-dbmigration/Dockerfile -t aiteam-dbmigration \
  --secret id=nuget_username,env=NUGET_USERNAME \
  --secret id=nuget_token,env=NUGET_TOKEN
```

For deployments outside Compose, run this image or executable once with database
access and the config mounted before deploying any client. Use a migration
database account with DDL permissions; clients no longer need table-creation
permissions.
