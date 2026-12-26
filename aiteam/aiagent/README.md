# AiAgent (aiagent)

Scaffold for the new agent (DFAI-154, stage 1). It replaces the removed legacy agents.

## Layout

- `src/AiAgent` – `Program.cs` (orchestrator; `--runner-server` starts the runner) and the
  folders `Core`, `GitHub`, `Capabilities`, `LanguageModel`, `Runner`, `Providers`,
  `Repositories`, `Metrics`. `Core` and `Repositories` hold code copied from `aiteam/shared`
  (namespaces `AiAgent.Core` / `AiAgent.Repositories`); `aiteam/shared` itself is not modified.
- `tests/AiAgent.Tests` – xUnit tests: `dotnet test aiteam/aiagent/tests/AiAgent.Tests/AiAgent.Tests.csproj`.
- `Dockerfile` – multi-stage, shared `base` layer (.NET SDK 11 + 10.0, Node, Python, Claude Code CLI,
  Copilot CLI) with targets `orchestrator` and `runner`.

## .NET SDKs in the agent image

The image is based on `mcr.microsoft.com/dotnet/sdk:11.0`, so SDK 11 is the default (DFAI-683).
It also contains the latest .NET 10.0 SDK, installed with `dotnet-install.sh --channel 10.0` into
`/usr/share/dotnet`, including the `Microsoft.NETCore.App` and `Microsoft.AspNetCore.App` 10.0 runtimes.
No other workloads are installed.

Without a `global.json`, `dotnet` uses the highest SDK (11). Projects that target `net10.0` build fine
with SDK 11 and run on the 10.0 runtime. To force SDK 10, a repository pins it in `global.json`:

```json
{ "sdk": { "version": "10.0.100", "rollForward": "latestFeature" } }
```

Docker caches the install layer. New 10.0 patch releases only arrive when the `sdk:11.0` base image
changes or the image is rebuilt with `docker build --no-cache`.

## Compose

- `aiagent` – orchestrator; mounts `/app/Config` and `aiagent_workspaces`; starts after
  `aiteam-dbmigration` completed and `aiagent-runner` is healthy. Runs as `AIAGENT_INSTANCES` containers (default 3).
  Each container takes up to `AIAGENT_AGENTS_PER_INSTANCE` (1-3, default 1; also `AgentsPerInstance` in the
  config, the env var wins) enabled, non-deleted agents from `agent_definitions`, separate from the container
  count, by holding a MariaDB named lock `aiagent-agent-<id>`, so two containers never run the same
  agent. The lock is released when the agent is disabled or the container stops, and a waiting container takes the
  agent over on its next cycle. Containers without a free agent idle.
  While a capability (Planning, Builder, Review, Merge, Jira mirror) works on a task, it holds a named lock: task claims
  use `aiagent-issue-<hash>` and the Jira mirror uses `jira-mirror-<key>`. Other agents
  log "Another worker is already processing ..." and skip it. Each aiagent lock uses its own database connection,
  and releasing it runs `RELEASE_LOCK` on that connection and then closes it, so the next agent can claim the work.
  `aiagent-runner` stays a single container with `AIAGENT_RUNNER_MAX_JOBS` slots (default 3); set it to at least
  `AIAGENT_INSTANCES` × `AIAGENT_AGENTS_PER_INSTANCE`.
- `aiagent-runner` – runs `--runner-server` (`/health` on 8080); mounts `aiagent_workspaces` and
  `aiteam_aiagent_claude_config`, no `/app/Config`, only `NUGET_USERNAME`/`NUGET_TOKEN` (read-only
  package access); on the `aiagent-runner` network.
- Both: `cap_drop: ALL`, `no-new-privileges`, `init: true`, `HOME=/tmp`.

Claude Code login for the runner: `./login_claude.sh` (Windows: `login_claude.cmd`); on a deployed server
without Compose: `./login_claude_docker.sh [staging|production]` (see Log in to Claude Code).

Locally, configuration is read from `aiteam/config/appsettings.<Environment>.json`. When deployed, the container mounts the file that `aiteam-deploy-config.yml` generates under `$CONFIG_SERVER_PATH/aiteam/aiagent` (see Deploy), not the shared `aiteam/config` directory. The appsettings `PollIntervalSeconds` (also in `ConfigTemplates/appsettings.production.json` and `appsettings.staging.json`; JSON has no comments, so it is documented here) only controls how often the host scans for new, enabled, deleted or changed agents (including changed agent poll intervals). It is not the agent's polling interval.

### Per-agent poll interval

- Set through the agent API (the `pollIntervalSeconds` field) or directly in the database. The dashboard agent
  config page (`AgentEditor`) does not yet expose this field.
- Stored in seconds in `agent_definitions.poll_interval_seconds`.
- Default is 30 s, set in the database by the migration (`aiteam-dbmigration`).
- Limits: 5 s to 24 h (5-86400 s), also enforced by a database CHECK constraint.
- A change is not immediate: the running loop only receives the new value when `AgentHost` next scans the database
  (every appsettings `PollIntervalSeconds`), and the agent then uses it for its following wait. No restart is needed.

CI: `.github/workflows/aiagent-ci-*.yml`; deploy: `.github/workflows/aiagent-deploy.yml`.

## Deploy

`aiagent-deploy.yml` deploys to `staging` or `production` (manual run, default `staging`; a published release
deploys to `production`) on the `self-hosted-<environment>` runner. Run `aiteam-dbmigration-deploy.yml` first
when the schema changes. The workflow:

1. Builds the `runner` and `orchestrator` targets and pushes them to GHCR as
   `aiagent-runner-image` and `aiagent-image`, tagged with the commit SHA and `latest`.
2. Checks that `$CONFIG_SERVER_PATH/aiteam/aiagent/appsettings.<environment>.json` exists.
3. Stops the old containers (orchestrators first, found by the `darkfactor.aiagent.*` labels), starts
   `aiagent-runner-<environment>` and waits for `/health`, then starts `aiagent-<environment>-1..N`.

The containers use `--restart unless-stopped`: Docker restarts them after a crash and after a host or Docker daemon
reboot. There is no retry cap, so crash loops show up in the dashboard's 90-second heartbeat liveness and in the
deploy verification (which fails on a non-running container or a non-zero `RestartCount`). The dashboard's Pause only
pauses the containers in place until Resume; it never makes the process exit.

The config is deployed by `aiteam-deploy-config.yml` (AI Team - Deploy Config, which also writes the dbmigration
and dashboard config; manual run per environment; a change to
`ConfigTemplates/` on `master` deploys to `staging`). It writes `appsettings.<environment>.json` from
`ConfigTemplates/` to `$CONFIG_SERVER_PATH/aiteam/aiagent`, with database settings from the environment's
variables and secrets, like dbmigration. Run it before the first deploy to an environment; after a config change,
rerun `aiagent-deploy.yml` so the orchestrators load it.

Per environment it uses the network `aiagent-<environment>` (the runner has the alias `aiagent-runner`) and
the volumes `aiteam_aiagent_workspaces_<environment>` and `aiteam_aiagent_claude_config_<environment>`.
Only the orchestrators mount the config. Optional variables: `AIAGENT_INSTANCES` (default 3),
`AIAGENT_AGENTS_PER_INSTANCE`, and `AIAGENT_RUNNER_MAX_JOBS` (default 3). Automatic merge is a per-project setting (`manager_projects.auto_merge`, edited in the dashboard).

### Log in to Claude Code

Once per environment, on the server, store the runner's Claude Code login in its volume and restart the runner.
`./login_claude_docker.sh [staging|production]` (plain Docker, default `staging`) stops the runner, empties the
volume, runs `claude auth login` with the runner's image and starts the runner again. By hand:

```sh
ENV=production   # or staging
docker run --rm -it --entrypoint claude \
  --env HOME=/tmp --env CLAUDE_CONFIG_DIR=/claude-config \
  --volume aiteam_aiagent_claude_config_$ENV:/claude-config \
  ghcr.io/darkfactoras/darkaifactory/aiagent-runner-image:latest auth login
docker restart aiagent-runner-$ENV
```

CI: `.github/workflows/aiagent-ci-docker.yml` and `.github/workflows/aiteam-ci-dotnet.yml`; deploy: job `aiagent` in `aiteam-deploy.yml`.


## Logging

Every log line written through `AgentLog` starts with `[aiagent]`. Startup and host-wide lines use only that
prefix (`[aiagent] ...`). Lines written while an agent runs use `[aiagent][AgentName] ...` (the agent's name in the
database), so concurrent agents can be told apart.

The agent logs to the console at INFO and to the `logtable` table in MySQL at WARNING (WARNING and ERROR lines only).
If MySQL is unreachable, DarkFactor.Common.Lib catches the failed write and prints one `[EXCEPTION][DFLogger]` line
to the console; the agent keeps running and does not retry in a loop. The `--runner-server` process does not set up the
logger and writes nothing to `logtable`.

## Shutdown

An operator can request a graceful shutdown of all containers from the dashboard. The request is recorded in
`system_shutdown` (history) and as a pause in `system_pause`. Each container registers itself in `agent_instances` at
startup and, every scan cycle, writes a heartbeat and reads the pause: the latest `system_pause` row (highest `id`)
with `resumed_at IS NULL` is an active pause. The pause applies to every instance, including instances started
after it (reboot or crash). A container that owns no agents sees it too.

**Shutdown no longer exits the containers.** On a pause the container stops picking up new work and starts no new agent
loops, but keeps running, scanning and heartbeating. Runs in progress may finish within a grace period of 10 minutes;
after that they are cancelled. The instance state is `ShuttingDown` while runs are still active and `Paused` once all
loops have completed (also for an instance that starts during an active pause). The dashboard currently has no
resume operation, so nothing sets `system_pause.resumed_at` and a pause stays active until `resumed_at` is set
manually in the database. Once it is set, the containers claim agents again in the same process, without a restart.
The process only exits on SIGTERM
(for example `docker stop`), which writes the state `Stopped`. A crash keeps its non-zero exit code. The states are
`Running`, `ShuttingDown`, `Paused` and `Stopped`.

## Tasks, flow and flags (database)

Tasks live in the database; Jira is optional. The TaskTracker migration (`aiteam-dbmigration`) creates:

- `agent_tasks`: the tasks, with a key per project (`DFAI-12`, from `task_key_counters`), title, description,
  `flow_step`, issue type (`Task`, `Sub-task`, `Epic`), parent task and `jira_key` (set by the Jira mirror).
- `task_flow_steps`: the flow. Each step has a key, a readable name, a sort order, a category (`ToDo`, `InProgress`,
  `Done`), whether new tasks start there (`is_initial`), the Jira status it maps to (`jira_status`, optional) and an
  optional automatic move (`auto_advance_to` when `auto_advance_when` is `BlockersDone` or `PullRequestsMerged`).
  Seeded steps: `Backlog`, `ToDo`, `Selected` (initial), `InProgress`, `CodeReview`, `InReview`, `Done`. These system
  steps can be renamed in the dashboard but not deleted; the agents refer to them by key.
- `task_flags` (key + readable name) and `agent_task_flags`: the former Jira labels (`aiagent-picked`,
  `aiagent-failed`, ...) are flags on the task. The flag keys are the old label names, so `workflow_labels` still
  applies. A flag that is not registered yet is registered when it is first set.
- `agent_task_comments` and `agent_task_links` ("blocks" links between tasks).

Existing rows are migrated: tasks with a Jira key keep it as task key; tasks with open pull requests go to `InReview`,
tasks whose pull requests are all merged to `Done`, other Jira-linked tasks to `Backlog`, the rest to `Selected`.

## ScrumMaster capability (`Capabilities/ScrumMaster`)

Moves tasks between flow steps. Per cycle, for each of the agent's projects:

1. Recovers pull requests whose tracking failed (flag `aiagent-pr-tracking-pending`).
2. Applies every automatic move of `task_flow_steps`: a step with `auto_advance_when = BlockersDone` moves its tasks to
   `auto_advance_to` once all blocking tasks are in a Done step (seeded: `ToDo`/`Backlog` → `Selected`); a step with
   `PullRequestsMerged` moves them once all `agent_pull_requests` rows of the task are merged (seeded: `InReview` →
   `Done`). Rows already stored as `Merged` are not checked on GitHub again; a `Closed` row still blocks the move.
   For `BlockersDone`, tasks with the ignored or failed flag stay where they are. A task moves at most once per cycle.

**Won't Fix cleanup.** For Done tasks flagged `aiagent-wontfix` (dashboard button), the ScrumMaster closes the task's open pull requests and deletes their head branches (`WontFixCleanup`, `GitHubPullRequestCleaner`). Merged pull requests, fork/base/default branches and branches still used by other open pull requests are left alone. The result is posted as a task comment and the task gets `aiagent-wontfix-cleaned`; on failure it gets `aiagent-wontfix-cleanup-failed` and is retried each cycle. The token needs Pull requests: write and Contents: write.

The migration enables ScrumMaster for every agent that had the Jira capability. Tasks can also be moved by hand in
the dashboard (`POST /api/tasks/{key}/move`).

## Jira capability (`Capabilities/Jira`, optional mirror)

The Jira capability only mirrors tasks to Jira; Jira is never read. It does nothing (and logs it once) unless the
shared settings `Jira.JiraBaseUrl` (https), `Jira.JiraEmail` and `Jira.JiraApiToken` are set. When configured, per
cycle and project (at most 25 tasks):

- A task without `jira_key` gets a Jira issue (`Jira.JiraTaskIssueType`, sub-tasks `Jira.JiraSubtaskIssueType` once
  the parent has its Jira key); the flags become labels.
- A task whose title, description, flags or step changed (hash in `jira_synced_hash`) is updated, and moved to the
  `jira_status` of its flow step when that is set.
- New task comments are posted as Jira comments (`author: text`).
- A Jira 4xx rejection (except 429) is logged once with Jira's error details, and the task is skipped until it
  changes or the agent restarts (the memory is in-process only). Other failures (5xx, 429, network) are retried every
  cycle. For team-managed Jira projects, set `Jira.JiraSubtaskIssueType` to `Subtask`.

### Pull request state (`agent_pull_requests.state`, DFAI-269)

Each tracked pull request has a `state` column: `Open` (default, also for rows that existed before the column was added),
`Merged` or `Closed`, plus `state_updated`. Only `Open` rows are polled on GitHub. Terminal rows stay in the table
so the issue can still be closed and merge requests still see them, but they are never fetched again:

- The Review capability marks a row `Merged` or `Closed` when GitHub reports the pull request MERGED or CLOSED (the
  state comes from the same GraphQL read it already makes, so there are no extra calls).
- A merge confirmed by `MergeRequestHandler` marks every row of the issue `Merged`.
- `PullRequestCloser` marks an open row `Merged` when the REST merge check says so, and treats stored `Merged` rows as
  merged without calling GitHub.
- `MarkState` only moves `Open` rows, so a terminal state is never overwritten. Recording a pull request
  (`Record`, including tracking recovery) inserts it as `Open` and keeps the state of an existing row.
- A closed pull request that is reopened on GitHub is not tracked again (not supported).
- The ScrumMaster merge commit backfill reads up to 20 merged `agent_pull_requests` rows without `merge_commit_sha` per
  cycle (round-robin by id, github.com only), asks GitHub for `merge_commit_sha` and `base.ref`, and stores them in
  `merge_commit_sha` / `merge_base_ref`. It covers all merge paths including the merge queue; failures are logged and
  retried later.

## Planning capability

`src/AiAgent/Capabilities/Planning` holds the planner (`AgentPlanner`, `TriageResult`, prompts). For every task in the `Selected` step of the agent's projects it runs the
runner in `plan` mode and applies one of the six triage decisions: `clarify` (questions as task comment and
the clarification label), `analysis_only` (analysis comment, transition to the analysis status), `small`,
`needs_approval` (approval label until a human adds the approved label), `split` (full plan proposed on the
parent, sub-tasks created with dependency links after approval, at most 10) and `create_tasks` (see below).

- `create_tasks`: the title or description explicitly asks for tasks to be created. Up to 20 top-level tasks are
  created in the same project, in dependency order with "blocks" links; no approval is needed. Each task carries a
  correlation id and its key is checkpointed in `agent_plans` right after creation, so a failed run resumes (after
  removing `aiagent-failed`) without duplicates. The new tasks start in `Backlog` until a human starts them; the
  source task gets a comment listing them and is moved to `Done`.

- Tech discussion: when a person comments in the dashboard's Tech discussion mode, the task gets the flag
  `aiagent-tech-discussion` (`TechDiscussion.cs`). The tech lead replies in the thread (read-only, no code changes, the task
  does not move) and removes the flag; when it has no questions left, the model ends its reply with the internal marker
  `[NO_MORE_QUESTIONS]`. `TechDiscussion.FormatReply` strips that marker, so it is never posted to Jira; the thread
  shows a `**No more questions.**` notice instead. The dashboard's
  **Create AI tasks** button sets `aiagent-create-tasks` and adds a comment asking for the `create_tasks` triage from the
  discussion so far; it is never triggered automatically. This is a best-effort request: the planning capability does
  not read the `aiagent-create-tasks` flag, so only the comment influences the triage and the model still makes the
  final triage decision.

- Sparring (`SparringFlags` in `shared/TaskStore.cs`, `SparringPrompts.cs`): a task created in the dashboard's Sparring
  mode has `aiagent-sparring` and starts in `Backlog`. Planning never triages it; it discusses it like a tech
  discussion, starting with a reply to the description, and challenges the solution until every sub-task could be
  written without open questions. A reply that ends with the no-more-questions marker sets `aiagent-sparring-ready`
  (the dashboard then shows **Approve Plan**); a later reply with questions removes it. Once a person approves
  (`aiagent-sparring-approved`, task moved to `Selected`), Planning runs the read-only runner once more with the
  sub-task prompt and creates the sub-tasks through the approved split path: each sub-task's plan is its self-contained
  description, so it skips triage and is released to the builder as its dependencies finish. Invalid output sets
  `aiagent-failed` with a comment, like any planning failure. Later cycles only release sub-tasks.
  Duplicates are avoided like `create_tasks`: before the first sub-task is created, the list of sub-tasks is stored on
  the main task (`agent_plans`, marker `[triage:sparring_subtasks]`) with a correlation id per sub-task, and every
  created key is recorded there right away. A rerun after a failure resumes from that list without asking the model
  again, finds a sub-task that was created but not yet recorded by its correlation id, and completes its set-up
  (plan, comment, links) only where it is missing. If the main task's title or description changes after sub-tasks
  exist, the run fails with a request to reconcile them instead of creating a second set.

- `split` completion: when every sub-task is `Done`, the planner creates the parent-to-default pull request, comments its
  URL on the parent and moves the parent to `InReview` (skipped if it is already `InReview` or `Done`; a failed
  pull request creation leaves the parent unchanged, a rejected transition is logged as a warning). The parent
  is then closed by the normal merge flow.

- The plan is stored in `agent_plans` together with the requirements fingerprint (`requirements_hash`:
  SHA-256 of summary, description and repository URL). A stored plan is reused until the title or
  description changes. `human_gated` / `human_gated_reason` record that the issue ever needed approval or
  clarification (see Automatic merge); it is never reset.
- The triage prompt contains the task's conversation (the newest 30 comments, each at most 2000 characters, with author
  and time; comments of people are marked as such), so answers to clarification questions are used. A person's answer
  in the dashboard removes the clarification flag, and the task is planned again with that answer.
- Comments written by an agent carry the agent's name (`agent_task_comments.author`, `author_type = Agent`).
- After the plan is posted as task comments the task gets the `aiagent-planned` and `aiagent-analyzed`
  flags (workflow_labels `PlannedLabel`/`AnalyzedLabel`); the Builder only takes tasks with `aiagent-analyzed`.
  Tasks with the `aiagent-picked`, `aiagent-failed` or `aiagent-ignored` flag are not planned. A planning
  failure adds `aiagent-failed` and a task comment.
- `ClarificationLabel`, `ApprovalLabel` and `ApprovedLabel` are read from workflow_labels for `aiagent` when
  present and default to `aiagent-needs-clarification`, `aiagent-awaiting-approval` and `aiagent-approved`.

## Builder capability (`Capabilities/Builder`)

For each assigned project key it picks
planned issues (`aiagent-analyzed`, not `aiagent-picked`), requires a posted stored plan in `agent_plans`
whose `requirements_hash` matches the current issue (the Builder prefers its own plan, but accepts a posted
plan with a matching hash made by any agent), claims the issue, branches (sub-tasks branch off and
target the parent's `aiagent/parent/<KEY>` branch), runs the runner in `implement` mode, pushes, opens the PR through `GitHubCore`
(recorded in `agent_pull_requests`) and moves the issue to the In Review status. Failures add
`aiagent-failed` and a recovery comment. Settings are read from the `aiagent` client and the `aiagent` workflow labels.

### Runner modes

`POST /run` accepts the modes `plan` (read-only), `implement`, `review` and `merge`. `merge` resolves merge conflicts: the
workspace has the base branch merged into the head branch with conflict markers left in the conflicted files, and the
prompt (`Capabilities/Merge/MergeConflictPromptBuilder`) names the issue key, base and head branch and the conflicted
files, asks the LLM to resolve the markers keeping the intent of both sides and to edit only those files. `merge` has
the same write permissions as `review` (pushes and `gh` stay denied) and is validated like it.

### Runner probe

`POST /probe` (no body, no parameters; anything sent is ignored) measures the Claude rate limits. It runs `claude` with
the fixed prompt `Reply OK`, model `haiku`, `--max-turns 1` and every tool denied, in an empty temporary directory
under the workspace root, with a 60 second timeout (504 on timeout). It returns the same JSON shape as `/run`, including
`rateLimits` from Claude's `rate_limit_event`, also when Claude reports an error. It takes a job slot (429 when none is
free) and costs a little Claude quota per call.

### Probe request worker (`Metrics/ProbeRequestWorker`)

Every orchestrator replica runs a `ProbeRequestWorker` next to the agent host. Every 5 seconds it first expires stale
requests (`pending` or `running` for more than 5 minutes become `failed`, "No answer within 5 minutes."), then, unless
the system is paused or shut down (the whole tick is skipped), claims the oldest `pending` Claude row of
`llm_probe_requests` with one atomic `UPDATE ... ORDER BY requested_at, id LIMIT 1`, so only one of the replicas gets it.
The claimer calls the runner's `/probe` and stores the rate limits under provider `claude`. The row ends as `done`,
`busy` (runner has no free slot), or `failed` (error text of at most 300 characters; no data in the reply, or any other
error). Database errors are logged as WARNING and never stop the loop.

### Build and test validation (Builder, Review and merge)

After the LLM run in `implement`, `review` and `merge` mode, aiagent-runner works out what to validate from the files the
LLM changed; there is no build or test command to configure. The runner has no access to the checkout's Git
metadata, so it compares a file snapshot (size and modification time) taken before the run with one taken after it,
ignoring `bin`, `obj`, `.git`, `node_modules`, `.vs`, `.idea` and `TestResults`.

- Each changed file belongs to the project(s) in the nearest folder at or above it that holds a
  `.csproj`/`.fsproj`/`.vbproj`. Each of those projects is built with `dotnet build <project>`.
- Every test project (`IsTestProject=true` or a `Microsoft.NET.Test.Sdk` package reference) that is one of
  those projects, or references one of them directly or through other projects, is run with
  `dotnet test <project>`.
- If no changed file belongs to a project (for example documentation only), validation is skipped and the runner
  output says so.

A failing build or test makes the runner return a non-zero exit code, and the run fails.

## Review capability (`Capabilities/Review`)

Dashboard-requested merges are handled by the separate Merge capability (see "Dashboard merge requests" below); an agent needs both Review (comments, auto merge) and Merge (merge button) enabled.

`manager_projects.review_enabled` (per project, default on, edited in the dashboard Projects editor; an unknown project or a failed lookup counts as on) controls whether the review
blocks the merge. ON (default): a pull request is ready only with review threads, reviewer approval or a closer-look
comment, with no unresolved threads and no failed fixes. OFF: the Copilot review request, comment scanning, fixing and the
closer-look label still run, but missing threads or approval, a closer-look comment, unresolved threads and failed fixes
never block readiness or the automatic merge, so a pull request may merge before the review arrives. Draft, merge queue,
mergeable state, behind base, red builds, parent-task PRs, agent-code paths and the human-gated check still block.
Auto merge versus Merge button still follows the project's `auto_merge` setting (sub-task PRs always auto-merge).

`manager_projects.subtask_review_enabled` (per project, default off, editable only when `review_enabled` is on; an unknown
project or a failed lookup counts as off) controls whether the review blocks the automatic merge of sub-task pull requests
(base branch `aiagent/parent/<KEY>`). OFF: review comments and approval never block the merge of a sub-task PR. ON: the
sub-task PR behaves as described above, and the Copilot review timeout (no review after N minutes in InReview skips the
review requirement) applies only in this case. `review_enabled` now only governs main-task pull requests.

Registered only when `GitHub.GitHubRepositoryToken` is set. For each open pull
request in `agent_pull_requests` in the agent's projects, whichever agent opened it (so a Review-only agent fixes
the pull requests of a Builder agent), it collects unresolved, current inline comments by `AIAGENT_REVIEWER_LOGIN`
(default `copilot-pull-request-reviewer`) that are not handled yet, clones the head branch and fixes the comments
**one at a time**: one runner call in `review` mode with only that comment (the runner builds and tests the affected projects),
a check that only the comment's file changed, then a separate commit and push (never forced). The commit subject
says what was fixed and where (`DFAI-166: The HttpClient is never disposed (src/Worker/Client.cs:42)`); the body
quotes the comment. A failing comment is reset and the next one is tried; a failed push stops the remaining
comments until the next cycle.

- Attempts are recorded in `agent_review_attempts` (at most 3 per comment). A runner call that exceeds
  `RunnerTimeoutMinutes` (appsettings, default `30`) counts as a failed attempt; an agent shutdown or a busy
  runner does not.
- If the runner makes no changes for a comment, that is not an error: the comment is recorded as `Resolved` and
  the agent posts one reply in that thread (GraphQL `addPullRequestReviewThreadReply`) saying it did not find
  any fix; if the reply fails only a warning is logged. The thread is then resolved on GitHub, unless the pull
  request belongs to a master task that has sub-tasks (a stored `split` plan in `agent_plans`): that thread is
  left open for a human to close. Sub-task pull requests are not master tasks, so their threads are resolved.
  If the sub-task lookup fails the thread is left open.
  The reply is by another author than the reviewer, so it is never picked up as an actionable comment.
- After a fix is pushed the review thread is resolved (GraphQL `resolveReviewThread`) once all of its comments
  were pushed (or found to need no change, see above) in that run; threads with a failed or retried comment stay open. If resolving fails
  (for example missing permission) only a warning is logged. The token therefore needs Contents: write and
  Pull requests: write.
- Each scan logs how many comments are actionable, already handled and marked failed (warning), and which other
  reviewers were ignored. When a pull request has no unresolved review threads (outdated ones included) and no
  fix failed, `... is ready to be merged` is logged.
- Review stuck: while a pull request has unresolved comments the agent gave up on (status `Failed`, or attempts used
  up, for example because the fix needed changes outside the commented file), the task gets the flag
  `aiagent-review-stuck` and a task comment naming the pull request. The parent task of a sub-task gets the flag
  too, while any of its sub-tasks has it. The flag counts as "waiting for the user" (dashboard badge "Review stuck",
  waiting alert) and is removed automatically once no given-up comment is left unresolved (fix it or resolve the
  thread on GitHub) or the pull request is merged or closed. Flags are synced once per cycle, after all pull requests
  were scanned, so a task with several pull requests is judged on all of them.
- Red builds (CI): when a pull request has no actionable review comments left and its checks have finished, the
  agent reads why the head is red (`ReviewGitHubClient.GetCiFailureReportAsync`): the failed check runs with their
  annotations and output summary, the end of the GitHub Actions job log (error lines plus the last lines, timestamps
  and colour codes removed) and failing commit statuses. `CiFailurePolicy` then decides:
  - a check that concluded `failure` and does not also fail on the base branch is a code error: the agent clones the
    head and makes one runner call in `review` mode with the CI output in an `<untrusted_ci_output>` block. Allowed
    files are the pull request's changed files plus the annotated files, never `.github/` or `UserSettings/`; the
    runner builds and tests as for a comment, and the fix is one commit (`<KEY>: Fix failing CI check(s) ...` with the
    diagnosis) pushed to the head branch. At most `AIAGENT_CI_FIX_ATTEMPTS` (default 2) attempts per pull request,
    counted in `agent_review_attempts` under `github_comment_id = -1`; after that the task is flagged review stuck with
    the diagnosis until the checks are green.
  - `cancelled`, `timed_out`, `startup_failure` or `action_required` on a GitHub Actions job: the failed jobs are
    re-run once (only on the run's first attempt).
  - anything else (the check also fails on the base branch, a failing external commit status, a failure that was
    already re-run, no editable file, or `AIAGENT_CI_FIX=off`): the agent posts one pull-request comment per head
    commit that says why the build is red and why it is not fixing it (marker `<!-- aiagent-ci-diagnosis:<sha> -->`).
  Reading logs needs Actions: read and re-running needs Actions: write on the token; without them the agent still
  names the failed checks and hands the build over.
- Automatic merge (opt-in per project: `manager_projects.auto_merge`, off by default, set in the dashboard Projects settings): a ready pull request is merged when it is not a draft, GitHub
  reports `mergeable_state` `clean` (checks and branch protection are never bypassed), every check run and commit
  status on the head is green (success/skipped/neutral), and, while the project's review setting is on, it has at least one
  review thread or the reviewer (`ReviewerLogin`) recommended approval (review body or PR comment containing
  `Approval recommended`, not older than the latest non-merge commit). A pull request without threads or approval whose
  comments say "Needs a closer look" is marked ready (`aiagent-ready-to-merge`, shown as Force Merge on the dashboard,
  DFAI-647) but is never merged automatically while the project's review setting is on. When the project's review setting is off, the
  review threads, approval and closer-look comment are not required and do not block the automatic merge (see
  "Review capability" above). A branch behind its base is updated through GitHub's update-branch API (no force
  push) and merged in a later cycle once the builds are green again. It is never merged when its head branch is a parent branch (`aiagent/parent/<KEY>`, a task with
  sub-tasks) or when it changes agent code (path prefixes from `AIAGENT_AGENT_CODE_PATHS`, comma separated, default
  `aiteam/aiagent/,aiteam/shared/,aiteam/config/,aiteam/aiteam-dbmigration/,aiteam/dbmigration/,aiteam/aiworker/,`
  `aiteam/aireviewworker/,aiteam/aimanager/,aiteam/aijiramanager/,aiteam/docker-compose.yml,.agents/,AGENTS.md,CLAUDE.md,.github/`;
  the dashboard `aiteam/aidashboard/` is not agent code; the deploy workflow passes `vars.AIAGENT_AGENT_CODE_PATHS`);
  the reason is logged and stored in `agent_pull_requests.auto_merge_blocked`, which the dashboard shows next to the
  Merge button. `AIAGENT_MERGE_METHOD` is `squash` (default),
  `merge` or `rebase`. The merge is pinned to the checked head SHA. The agent leaves a separate Jira comment on the task
  saying the pull request was merged (or added to the merge queue) automatically (DFAI-360). The ScrumMaster then moves the task to Done.
  An automatic enqueue also adds `aiagent-auto-merge-enqueued` as a historical marker; it is not a manual merge request
  or a live indication that the PR remains in the queue. If the manual request label is configured to that value, the
  marker is not added.
  DFAI-272: it is also never merged automatically when its task needed human approval (the planner added the
  approval label, including held small plans and split proposals) or clarification during triage. This is recorded in the
  sticky `agent_plans.human_gated` flag (never cleared, even after a re-triage; sub-tasks of an approved split inherit it).
  Issues without a plan row, with an unreadable flag, or planned before the flag existed (migration `AgentTables` 21 sets
  existing rows to gated) fail closed. Dashboard merge requests are not affected.
  DFAI-372: when a ready pull request (Merge button shown) cannot be merged automatically, the agent also adds a Jira
  comment with the reason (the same text as `agent_pull_requests.auto_merge_blocked`) and points to the dashboard Merge button.
  It is posted only when the reason first appears or changes, not every cycle; a Jira failure is only logged.
  Sub-task pull requests (base branch `aiagent/parent/<KEY>`) are the exception: they are merged automatically as soon as they are ready, whatever the project's auto-merge setting, human-gating or agent-code paths say; all other readiness checks (not a draft, review resolved or approved, clean, green builds, branch up to date) still apply. The final check happens when the parent task's own pull request is merged, which is never merged automatically.

  **Review timeout (sub-task PRs only).** A sub-task PR whose task has been in `InReview` for longer than `GitHub.CopilotReviewTimeoutMinutes` (default 15, `0` = off; editable on the dashboard Config page and applied on the next poll without a restart) is merged (or added to the merge queue) without the review requirement when all of these hold: the project's review setting is on, there are no review threads at all, the configured reviewer (Copilot) has left no review, conversation comment or inline comment, and every other check still passes (not a draft, builds green, clean, branch up to date). Any error while checking is logged as a warning and the usual rules apply. After the merge, two comments are posted once: on the sub-task ("... was merged automatically (<method>) because the code review timed out: Copilot did not review or comment within N minutes." or the merge-queue variant) and on its parent task ("Sub-task KEY (PR #n) was merged; the code review timed out after N minutes." or the queue variant). A failed comment is logged and never undoes the merge.
- Dashboard merge requests (`Capabilities/Merge`, `MergeCapability` and `MergeRequestHandler`; formerly part of Review): each cycle the Merge capability searches the agent's
  projects for tasks with the `MergeRequestedLabel` flag (default `aiagent-merge-requested`, set by the
  dashboard). For every open `agent_pull_requests` row of such an issue: a head branch behind its base (`aiagent/parent/<KEY>`
  for sub-tasks, otherwise the default branch) is cloned and `origin/<base>` is merged into it. On conflicts the
  runner runs in `merge` mode with the conflicted files (build/test validation runs in the runner); the request fails
  when conflict markers remain or validation fails. The merge commit is pushed without force; when the head already
  contains the base nothing is pushed. After a push the request stays for later cycles until the checks finish. The pull
  request is merged (`AIAGENT_MERGE_METHOD`, pinned to the checked head SHA) only when it is not a draft,
  `mergeable_state` is `clean` and every check run and status is green; pending checks are retried next cycle. This
  human-triggered merge does not need the project's auto-merge setting and ignores the parent-branch and `AIAGENT_AGENT_CODE_PATHS`
  exclusions, but never bypasses branch protection or force-pushes.
  **Merge queue:** when the base branch requires GitHub's merge queue (`isMergeQueueEnabled`), a direct merge is
  refused, so the pull request is handed to the queue instead (GraphQL `enqueuePullRequest`, pinned to the checked head
  SHA) and `blocked`/`has_hooks` count as acceptable states. The request stays pending (label kept) while the PR is
  queued and is never enqueued twice; once GitHub reports every pull request as `MERGED` the label is removed. A PR the
  queue removed again ends with `aiagent-failed` and the dequeue reason. `AIAGENT_MERGE_METHOD` is ignored for queued
  pull requests (the queue settings decide). The token needs Contents and Pull requests write access. The automatic
  merge uses the same rule (it enqueues and skips PRs already queued). On any failure (no open pull request, unresolved
  conflict, failed validation or push, red checks, GitHub merge error) the `FailureLabel` is added, the merge-requested
  flag removed and one task comment with the reason (no secrets) is posted. On success the merge-requested label is
  removed and the ScrumMaster (`PullRequestCloser`) moves the task to Done. Each request is one `agent_runs` row (Merge capability). The automatic merge (project setting `auto_merge`) stays in the Review capability and shares the GitHub and Git helpers.

## Capability prompt rules (`capability_rules`)

The tunable rules each capability sends to the LLM are stored in the database, not in the prompt builders. A
capability that sends more than one kind of prompt has one ruleset per prompt:

| Ruleset | Capability | Prompt |
| --- | --- | --- |
| `Planning.Triage` | Planning | triage (`plan` mode) |
| `Builder.Implement` | Builder | implementation (`implement` mode) |
| `Review.FixComments` | Review | fixing review comments (`review` mode) |
| `Merge.MergeConflict` | Merge | resolving merge conflicts of a requested merge (`merge` mode) |

- `capability_rulesets` (`name`, `capability`, `description`, `enabled`) and `capability_rules` (`ruleset`,
  `rule_key`, `sort_order`, `rule_text`, `enabled`) are created and seeded by dbmigration `CapabilityRules` with the
  text that used to be hard-coded. Seeds are insert only, so rules edited, disabled or deleted in the database stay
  that way.
- `AgentLoop` loads the enabled rules of enabled rulesets once per agent cycle (`CapabilityRuleRepository`) and hands
  them to the capabilities on `AgentContext.Rules`; an edit takes effect on the next cycle without a restart. If the
  rules cannot be read the cycle fails and is retried, so a prompt is never sent with its rules silently missing. An
  empty or disabled ruleset sends no tunable rules.
- Rules are written as a `Rules:` list in the prompt, sorted by `sort_order` then `id`; a multi-line rule stays one
  bullet. The dashboard limits each ruleset to a 16 KiB UTF-8 prompt budget, including disabled rules and formatting.
  If older or externally edited data exceeds this budget, the agent logs a warning and omits the remaining configured
  rules; built-in guardrails are unaffected.
- **Guardrails stay in code** and are always written first: untrusted-data handling, "modify only the allowed /
  conflicted files", no Git commands, no pushes or pull requests, no credentials. A database edit cannot remove
  them. So do the triage decision JSON contract and the per-issue sub-task branch lines.
- The built-in rules are listed in `aiteam/shared/CapabilityBuiltInRules.cs` (linked into aiagent and compiled by aidashboard,
  which shows them read-only under "Built into the agent"), grouped like the rulesets: guardrails (exact prompt text, which the
  prompt builders and the runner take from that file), the fixed triage format, text generated per task, and checks enforced in
  code. `CapabilityBuiltInRulesTests` fails when a listed guardrail is not sent word for word, so update the file when a prompt
  guardrail or an enforced check changes. The Dockerfile copies the file to `/shared/`.

## Run recording (`Metrics`, table `agent_runs`)

Every unit of work of a capability writes exactly one `agent_runs` row (`AgentRunRecorder`): the row is inserted when
the work starts and finished in a `finally` block with the outcome (`Succeeded`/`Failed`) and a failure reason, so an
exception is recorded as `Failed`. A database failure of the recorder is logged and never breaks the work. Polling
cycles with no work write no row. A busy runner discards the row because the work is retried next cycle.

| Capability | Unit of work | Succeeded | Failed |
| --- | --- | --- | --- |
| ScrumMaster | one recovery or automatic move | the action completed | an exception |
| Jira | one task mirrored to Jira | the issue was created or updated | an exception |
| Planning | one issue whose plan is generated (row starts when the LLM is called) | triage posted and saved in `agent_plans` | exception, invalid triage JSON, plan discarded or a failed post |
| Builder | one task | pull request opened and build/tests passed | `aiagent-failed` flag, failed tests or nothing to commit |
| Review | one pull request fix | the fix was pushed | the fix was discarded or failed, or the attempt limit was reached |

Usage is added by `RunnerClient` to the run of the current async flow, so several LLM calls accumulate into one row.

* **Claude** runs with `--output-format stream-json --verbose` (permission flags unchanged). The runner counts the
  `tool_use` blocks and reads `input_tokens`, `output_tokens`, `cache_read_input_tokens`,
  `cache_creation_input_tokens`, `total_cost_usd`, `num_turns` and `duration_ms` from the final `result` event.
  Malformed lines are skipped; the plain result text is still returned.
* **Copilot**: LLM time is the process time; tokens, cache tokens, cost, tool calls and turns stay `NULL`. Copilot CLI
  1.0.112 (the version installed in the runner image) has no option that prints usage in non-interactive `--silent`
  mode (`copilot --help` lists no output-format or usage flag), so nothing is parsed. Recheck after a CLI upgrade.

## Error reporting (DFAI-268)

The dashboard shows an error icon for an agent, its provider and the issue involved. `agent_status` has
`last_error_at` (UTC), `last_error_capability`, `last_error_issue_key` and `last_error_message`, separate from `state`
because the next Idle write would overwrite it. They are written through `IAgentStatusWriter.RecordError` in two
cases: a capability throws in `AgentLoop` (with the issue claimed by that run, if any), and a unit of work recorded by
`AgentRunRecorder` ends with an explicit failure (`Fail` or an exception other than cancellation). Capabilities report
through the one helper `AgentContext.ReportError`. The message goes through `ErrorMessageSanitizer`: first line only, at
most 300 characters, URLs, tokens and file paths removed. `ClearError` runs after a capability completes a cycle without
reporting a failure. The dashboard hides errors older than 24 hours. Requires dbmigration `AgentTables` 19.

## Unit test coverage

See [Unit test coverage](../../README.md#unit-test-coverage) in the root README.
