# aidashboard

ASP.NET Core web project serving a React + Tailwind (Vite) dashboard shell with a
header titled "DF-AIFactory - <team name>" (default team name "AI Team workflow", see Team name below; the earlier
"DarkAIFactoy" typo from DFAI-30 was fixed in DFAI-49), centred. It also exposes `GET /api/health`,
`GET /api/tasks/active-ai`, and `GET /api/stats/solved-by-project`, which
returns `[{"project": "DFAI", "solvedCount": 3, "aiCount": 1, "nonAiCount": 2}]`
counting the tasks in a Done flow step per project (limited to the projects builders pick up: `agent_projects` of enabled, non-deleted agents with the Builder capability, joined to `manager_projects`; all `manager_projects` when no agents are defined, and all `manager_projects` when an enabled builder has `allProjects`), split into `aiCount` (tasks carrying a configured AI flag, else the pickup, analyzed or planned flag) and `nonAiCount` (the remaining tasks). A database failure returns 502 with a generic error.

All task data comes from the task store in the database (`agent_tasks`, `task_flow_steps`, `task_flags`, comments and
links; see the [aiagent README](../aiagent/README.md#tasks-flow-and-flags-database)). The dashboard never writes to Jira;
when Jira is configured, the aiagent Jira capability mirrors the changes made here. See [Jira on the board](#jira-on-the-board).

`GET /api/tasks/active-ai` returns at most 50 tasks (`key`, `summary`, `status` (readable step name), `statusKey`,
`description`, `labels` (flag keys), `flagNames`, `jiraKey`, `parentKey`) of the configured projects. Flags are not
used as a filter; the only filter is the configured active statuses (`Dashboard.ActiveStatuses`, step keys or names,
set on the Config page; an empty list means every step that is not in the Done category). The 50 most recently
updated tasks are chosen and then listed in a stable order by key (project key, then the number: DFAI-9 before DFAI-10).
The `X-Total-Count` response header carries the number of all matching tasks (not capped at 50).

AI task list sorting (DFAI-401): the **Filters** section (`filters-section`, DFAI-504) at the top of the left column, above the agent slots and always visible (also when the columns stack on narrow screens), holds the project selector, the **Sort by** select (`ai-task-sort`, logic in `js/taskSort.js`) and the **Detail** button selector (`ai-card-detail-level`, buttons `ai-card-detail-level-{level}`: Full, Medium, Small); the centre AI tasks header no longer has dropdowns. The Filters section can be collapsed with the chevron next to its title (`filters-toggle`); it is open by default, the state is kept in `localStorage` (`aidashboard.filtersCollapsed`), and the filters stay in effect while it is collapsed. The sort and detail-level state lives in `App` and is passed to the task list as props. The sort select
with two options:

- **AI task ID** (`id`, the default): ordered by project key, then the numeric part of the key (DFAI-9 before DFAI-10).
- **Status** (`status`): ordered by the configured status order (see "Status order" below; default: done, merge requested, inreview, codereview, inprogress, selected, todo, backlog), then all other statuses.
  Tasks with the same status are ordered by task ID.

The hierarchy is preserved (subtasks stay directly under their parent), but the selected sort is applied before grouping,
so sibling subtasks under the same parent are also ordered by the selected sort (for example by status). The choice is remembered in the browser's
`localStorage` (`aidashboard.aiTaskSort`); a missing or invalid value falls back to `id`.

**Backlog panel (DFAI-505):** parent (master) tasks with status `Backlog` are listed in a `Backlog` panel
(`data-testid="backlog-panel"`) in the left column directly below the agent slots, not in the center list, so each
task appears in exactly one place. The panel uses the same cards, actions, detail level, project filter and sort as
the center list; each card shows its own subtasks and subtasks are not listed separately. The panel has no height
limit of its own (it scrolls with the column). The panel heading is shown whenever at least one project is selected, even with no Backlog tasks (DFAI-654), and the panel is hidden when no project is selected. The partition is
the pure helper `splitBacklog` in `js/backlogSplit.js` (tests: `js/backlogSplit.test.js`).

**Backlog template bar (DFAI-658):** directly under the `Backlog` heading (`js/BacklogTemplateBar.jsx`) a `Templates:` label,
template dropdown and a `Create Task` button (also for sparring templates) create a task from a template. The whole line
sits in a section box like Filters and Agents (DFAI-659). The bar is shown only when at least one project is
selected in Filters, the user is logged in with edit rights, and at least one task template exists. With exactly one
selected project, `Create Task` creates the task in that project straight away; with two or more it opens a dialog to pick
one of the selected projects (Escape, backdrop click, x and Cancel close it without creating a task; a server error is
shown inside the dialog). The title, description and mode come from the template. `Created <KEY>` is shown next to the
button and the AI task list refreshes. `task` templates start in the initial flow step, so they may not appear under
Backlog; `sparring` templates start in Backlog.
Manual check: select one project and create a task from a template; select two projects and create via the dialog
(including Cancel); deselect all projects (bar hidden); log out (bar hidden); check light and dark themes.
The dashboard's task view (no title, frame or gear since DFAI-376) polls this endpoint every 30 seconds
(background refreshes keep the current list; a failed poll keeps the last list
and shows the error).
Tests: `dotnet test aiteam/aidashboard/tests/aidashboard.Tests.csproj`.

The frontend sources live in `aiteam/aidashboard` (`package.json`,
`vite.config.js`, `index.html`) with the JavaScript/JSX sources in `js/`
(`main.jsx`, `App.jsx`, `TaskEditor.jsx` (New task bar), `FlowEditor.jsx` (Flow page), `AddTextPanel.jsx`, `useApiData.js`) and the
stylesheets in `css/` (`index.css`). The Dockerfile builds them
(`npm install && npm run build`) and copies the output to `/app/wwwroot`, which
ASP.NET Core serves as static files with an SPA fallback to `index.html`
(unknown `/api/*` routes return 404). For local frontend work run
`npm install && npm run dev` in `aiteam/aidashboard` (port 5173, proxies `/api` to localhost:5000; override
with `AIDASHBOARD_DEV_PORT` and `AIDASHBOARD_API_URL`). In VS Code, the "aidashboard: Full stack" launch
configuration starts the API on 8282 and Vite on 8281 with the debugger attached.
Without a built `wwwroot`, a plain HTML fallback page with the title is served.

Build: `dotnet build aiteam/aidashboard/aidashboard.csproj`

Run: `dotnet run --project aiteam/aidashboard/aidashboard.csproj`

## Docker and deployment

Login cookies are encrypted with ASP.NET Core Data Protection keys. The image stores them in
`/app/keys` (`DataProtection__KeysPath`), and Compose mounts the named volume
`aiteam_aidashboard_keys` there, so logins (including "Remember me" for 7 days) survive container
restarts. Deleting that volume logs everyone out. For `docker run`, mount a volume at `/app/keys`.

Build from the repository root with `NUGET_USERNAME` and `NUGET_TOKEN` set:

```sh
docker build . --file aiteam/aidashboard/Dockerfile --tag aidashboard \
  --secret id=nuget_username,env=NUGET_USERNAME \
  --secret id=nuget_token,env=NUGET_TOKEN
```

The image defaults to listening on port 8080 (so a direct `docker run` should publish
`-p <host-port>:8080`); Compose overrides this to 443 via `Https__Port: 443`. The image runs as the non-root `app` user. Runtime
configuration is excluded from the image; Compose mounts the shared `aiteam/config`
directory (override with `AITEAM_CONFIG_PATH`) read-only at `/app/Config`. Create
`appsettings.<Environment>.json` there from the `.example` file as described in
[App configuration](../config/README.md), including the `AccountServer` section
used for login. The runtime JSON files are ignored by Git.
`DataProtection:KeysPath` (env `DataProtection__KeysPath`) sets the Data Protection key
folder; the Docker image uses `/app/keys`, a named Compose volume.
See [deployment setup and Infrastructure blockers](../../README.md#deployment)
before running the GitHub deployment workflow.

## Database

Configure production, development or acceptance JSON files using
[App configuration](../config/README.md). Files are copied into build/publish
output and loaded from the executable's `Config` directory. Startup selects
the executable directory as its working directory.

The app does not create tables or run migrations. Run the standalone
[dbmigration](../aiteam-dbmigration/README.md) executable against the same database
before starting this app, including in separate deployments.

On startup, the app loads the shared GitHub values and its own settings rows through the same loader as the agents.
The optional shared Jira settings (`Jira.JiraBaseUrl`, `Jira.JiraEmail`, `Jira.JiraApiToken`) are read too; missing
rows are fine. Settings are available server-side via DI, never returned by the blank page (only the Jira base URL is
returned, for issue links).

### Task actions

Reads are public; every write requires a logged-in session (see [Login](#login)). Only tasks of the configured
projects are found (404 otherwise, also for unknown keys); an invalid key returns 400. Comments written from the
dashboard carry the user name as author.

- `GET /api/tasks/config`: `projectKey` (default for new tasks), `projectKeys`, the workflow flag keys that gate the
  card buttons (`approvalLabel`, `approvedLabel`, `mergeRequestedLabel`, `readyToMergeLabel`, `failureLabel`,
  `needsCloserLookLabel`), the flow `steps` (`key`, `name`, `category`) and the `flags` (`key`, `name`).
- `GET /api/tasks/{key}/conversation`: every comment, oldest first, as `[{ id, author, authorType, created, body,
  replyToId }]`. `authorType` is `Agent` (author = the agent's name), `User` (the logged-in user's name) or `System`
  (notes the dashboard writes, e.g. "Moved from ... to ..."). `GET /api/tasks/{key}/comments` still returns the 3 newest.
- `POST /api/tasks/{key}/comments` (body `{ text, replyToId? }`, at most 10000 characters): adds a comment of the user,
  optionally as a reply to another comment of the same task (400 otherwise). When the task has the clarification flag
  (`workflow_labels[aiagent, ClarificationLabel]`, default `aiagent-needs-clarification`) the comment is the answer:
  the flag is removed and the planner plans the task again with the conversation. Returns 201
  `{ key, id, resumed, comment }`.
  The body may carry `mode`: `quick_task` (default; the hyphenated `quick-task` is accepted too) keeps the behaviour
  above. `tech_discussion` (`tech-discussion`) only stores the comment and sets the flag `aiagent-tech-discussion`
  so the Tech lead replies in the thread; the flow step and the clarification flag stay untouched (`resumed` is false).
  Any other mode returns 400. The response carries the normalised `mode`.
- `POST /api/tasks/{key}/approve-plan`: approves the plan of a sparring task (`aiagent-sparring`) whose Tech lead has no
  more questions (`aiagent-sparring-ready`, and no `aiagent-tech-discussion` comment waiting for a reply). Sets
  `aiagent-sparring-approved`, moves the task to `Selected` and adds a system comment; Planning then creates the
  sub-tasks. 409 for a task that is not sparring, still has questions or was already approved. On a sparring task
  `POST /api/tasks/{key}/comments` always uses `tech_discussion` and removes `aiagent-sparring-ready`; after approval
  it returns 409 instead.
- `POST /api/tasks/{key}/create-tasks`: manual request, from the discussion, that the Tech lead creates tasks. Sets
  the flag `aiagent-create-tasks` and adds a comment of the dashboard. The flag is only a request marker: the planner
  does not read it, so it does not force a `create_tasks` triage decision and the planner may still return a normal
  implementation plan; 409 when it was already requested or the task has
  no comment of a person yet. Never sent automatically.
- `PUT /api/tasks/{key}` (body `{ summary, description }`): overwrites title and description (summary required, one
  line, at most 255 characters; description optional, at most 32767). Any task can be edited; a changed title or
  description makes the planner plan it again.

**Task dialog** (`js/TaskDetail.jsx`, `task-detail`): clicking an AI task card or its edit icon
(pencil icon on the title line, `ai-task-chat-button`) opens the task: key, step, Jira link, title and description (with **Edit** when logged in, form
`ai-task-edit-form`, which starts with the task's active labels, `ai-task-edit-labels`, each with an × button that immediately removes the label via `DELETE /api/tasks/{key}/flags/{flag}`) and the conversation as a chat (`task-chat`). Each line shows the author, date/time and text; agent
messages are on the left (🤖), people on the right, system notes centred, and a reply shows the quoted comment. Each user/agent comment has a collapse/expand toggle (`chat-toggle`, `aria-expanded`) on its header line; collapsed it shows the header and the first line of the text (`chat-collapsed-preview`), and comments of more than 5 lines start collapsed (the state is kept across refreshes). Logged in,
each agent message has **Reply** (`chat-reply-button`) and a composer at the bottom sends comments (Ctrl/⌘+Enter). A card
whose task waits for clarification shows "Needs your answer", and the dialog says the comment is sent as the answer. The
conversation refreshes every 15 seconds; Escape or × closes the dialog. Logged out it is read-only.
The composer has a **Mode** dropdown (`task-chat-mode`, remembered in the browser under `aiagent.composer.mode`): **Quick task**
(default, the comment is the answer or instruction as before) and **Tech discussion** (a conversation with the Tech lead that never
moves the task). Known limitation: the dashboard's Send does not yet include the selected mode in its request (only `text` and
`replyToId`), so the comment is handled as Quick task until `TaskDetail.jsx` sends `mode`. In Tech discussion mode a **Create AI tasks** button (`task-create-tasks`) appears next to Send; it calls
`POST /api/tasks/{key}/create-tasks`, closes the dialog and shows a toast (the button then reads "Tasks requested" when the task is reopened).
A successful **Send**, **Approve Plan** or **Create AI tasks** closes the dialog on every task type and shows a short toast (about 4 s); the board refreshes. On an error the dialog stays open with the message and the typed text.
Task actions live in the dialog (`task-actions`, logged in, hidden while editing): the **Move to** select and the
Start, Approve, Merge, Retry, Close and Wont Fix buttons described below, each shown only when it applies. Merge is
also available on eligible cards as described below.
The panel only lists tasks of the projects selected in the global project selector.
The cards show the task, its badges, an eligible Merge button and the edit icon (far right of the title line). A task with the approval flag (`ApprovalLabel`, default `aiagent-awaiting-approval`) shows an **Awaiting approval** badge
(`ai-task-awaiting-approval-badge`) next to the status badge. Cards of tasks in the `Backlog` step have a dotted
border (`data-backlog="true"`); dotted means Backlog. All other cards have a solid border. On the compact card level, a "Requires your input" icon (`ai-task-human-input-icon`) shows when the task has the approval flag, sparring can be approved, or the task has the needs-closer-look flag (`NeedsCloserLookLabel`, default `aiagent-needs-closer-look`).

- `POST /api/tasks/{key}/move` (body `{ step }`, a step key or name): moves the task to any flow step and adds a comment
  "Moved from X to Y". The task dialog has a **Move to** select (`ai-task-move-select`).
- `PUT|DELETE /api/tasks/{key}/flags/{flag}`: sets or removes a flag (an unknown flag key is registered).
- `POST /api/tasks/{key}/approve`: adds the approved flag (`workflow_labels[aiagent, ApprovedLabel]`, default
  `aiagent-approved`) to a task with the approval flag (`ApprovalLabel`, default `aiagent-awaiting-approval`); 409
  otherwise. Adds a system comment "Approved from the AI Dashboard.". The dialog shows **Approve** when the task has the approval flag and not the approved flag.
- `POST /api/tasks/{key}/merge`: adds the merge-requested flag (default `aiagent-merge-requested`) to a task with
  `aiagent-ready-to-merge` and without `aiagent-failed`; 409 otherwise. The Merge capability performs the merge; the
  dashboard never calls GitHub. Adds a system comment "Merge requested from the AI Dashboard.". The dialog shows **Merge** (or **Force Merge**, same behaviour, plus ⚠ when the PR needs a closer look), then "Merge requested". The
  purple button only means the review is done: when the agent will not merge the pull request by itself, an ⓘ next to
  the button gives the reason (`autoMergeBlocked` in `GET /api/tasks/active-ai`, from
  `agent_pull_requests.auto_merge_blocked`), for example "automatic merge is turned off" or "it changes agent code".
- `POST /api/tasks/{key}/retry`: clears **all** flags of a task with the failure flag (409 otherwise) and adds a comment
  saying the next attempt starts on a fresh branch. The dialog shows a red **Retry** button on failed tasks.
- `POST /api/tasks/{key}/wontfix`: adds `aiagent-wontfix`, moves the task to `Done` and adds a comment. The green
  **Wont Fix** button is hidden while an agent is working on the task.
- `POST /api/tasks/{key}/close`: moves a failed task to `Done` without `aiagent-wontfix` and adds a comment; 409 when it
  has no failure flag. The dialog shows a gray **Close** button on failed tasks.
- `POST /api/tasks/{key}/start`: moves a task in `Backlog` to `Selected`; 409 when it is not in Backlog. Adds a system comment "Started from the AI Dashboard.". The dialog
  shows a blue **Start** button (`ai-task-start-button`) for Backlog tasks.

Manual check of the two modes: in Quick task mode send a comment (no Create AI tasks button, no discussion flag); switch to Tech discussion, send a comment (flag `aiagent-tech-discussion` is set, step unchanged), click Create AI tasks (flag `aiagent-create-tasks`, one comment, button disabled). The mode survives a reload.

Manual check: log in, create a task, see it on the AI task card list; open it and use Edit, the chat, Move to, Start (in
Backlog), Wont Fix; add `aiagent-failed` via `PUT /api/tasks/{key}/flags/aiagent-failed` and check Retry and Close. Logged out:
the dialog has no buttons and no Move select. Check light and dark themes.

### Jira on the board

Jira counts as configured when `Jira.JiraBaseUrl` is an absolute https URL and `Jira.JiraEmail` and `Jira.JiraApiToken`
are set. Without that, nothing below is shown and Jira is never called.

- `GET /api/tasks/config` returns `jiraBaseUrl` (null when not configured). AI task cards (directly after the task key, on the same line)
  and completed task rows of tasks with a Jira issue show a **Jira KEY** link (`jira-link`) that opens the issue in a new tab; `/api/tasks/active-ai`
  and `/api/tasks/completed` return `jiraKey`.
- `GET /api/jira/issues` (public): `{ enabled, baseUrl, issues: [{ key, summary, status, issueType, url, updated, task, projectKeys }] }`; optional `?hiddenProjects=KEY1,KEY2` (dashboard project keys, case-insensitive) leaves out Jira keys whose projects are all hidden before the 50-issue cap
  with the 50 most recently updated open issues (`statusCategory != Done`) of the configured projects that have a `jiraProjectKey`, read with the
  Jira API (read-only; projects without one are skipped). Issues connected to an AI task through `agent_tasks.jira_key` (case-insensitive, any step) are
  left out, so `task` is always null. `projectKeys` lists the dashboard projects (ordinal order, possibly several) the issue belongs to through the
  project's Jira key (matched case-insensitively against the issue key's project prefix); it is empty if none match. Jira failures return 502 with a generic message; credentials are never returned or logged.
  The **Jira issues** panel in the right column, above Completed tasks (`jira-issues-panel`) shows them with a dotted border (to tell them
  apart from AI task cards) and polls every 30 seconds. The chevron next to the title (`jira-issues-toggle`) collapses
  and expands the list; it starts collapsed, and the state is kept in `localStorage` (`aidashboard.jiraIssuesCollapsed`).
  Only issues of the projects selected in the global project selector are listed (no per-panel selector); the title
  shows "shown of total". The whole panel is hidden when it has 0 issues, also when the project filter hides all of them
  (DFAI-388); a load error still shows it. The Completed tasks panel is filtered the same way.
- `POST /api/jira/issues/{jiraKey}/import` (login): creates an AI task from an issue without one: title (the summary,
  at most 255 characters), description as plain text, and the flow step whose Jira status matches the issue's status
  (else `Backlog`). 201 `{ taskKey, jiraKey, step }`, 409 when the issue already has an AI task, 404 when the issue or
  its project is unknown or Jira is not configured.
- `POST /api/jira/issues/{jiraKey}/connect` (login, body `{ taskKey }`): connects an existing AI task without a Jira
  issue to an issue without an AI task. 409 when either side is already connected, 404 for an unknown task.
  The panel offers **Import as AI task** and a **Connect to AI task...** select (open tasks of the same project).

Import and connect only change the database: the task gets the Jira key and is marked as synced with its current
state, so the aiagent mirror does not overwrite the Jira issue right away. From the next change of the task (title,
description, flags or step) the mirror updates the issue from the task, and comments of a connected task that were never
synced are posted to the issue. One dashboard instance serializes import and connect, so an issue is not connected twice.

### Flow and flags

The **Flow** page (side menu) edits the flow steps and flags:

- `GET /api/flow/steps` (public): `[{ key, name, description, sortOrder, category, isInitial, isSystem, jiraStatus,
  autoAdvanceTo, autoAdvanceWhen }]` in flow order.
- `PUT /api/flow/steps/{key}` (login): creates or updates a step. The key starts with a letter (letters, digits, `_`,
  at most 64). `category` is `ToDo`, `InProgress` or `Done` (fixed for system steps); `autoAdvanceTo` and
  `autoAdvanceWhen` (`BlockersDone`, `PullRequestsMerged`) are set together and name another step. Making a step
  initial clears the flag on the others; the initial step cannot be un-set (make another step initial instead).
- `DELETE /api/flow/steps/{key}` (login): 409 for system steps and steps that still hold tasks.
- `GET /api/flow/flags` (public), `PUT /api/flow/flags/{key}` (login, body `{ name, description }`), `DELETE
  /api/flow/flags/{key}` (login; 409 for system flags and flags still set on a task).

`GET /api/tasks/config` also returns `approvalLabel`, `approvedLabel`, `mergeRequestedLabel`, `readyToMergeLabel` and `needsCloserLookLabel` (`aiagent-needs-closer-look`, set by the Review capability while any PR comment says "Needs a closer look"; the Merge button then becomes "Force Merge" with a ⚠ warning and behaves like Merge; the ⚠ tooltip reads "Force merge because: <reason>" using the agent's `autoMergeBlocked` reason, or "Force merge: the PR stated it needs a closer look (no further reason recorded)" when none is stored), and returns the non-secret `projectKeys` from the `manager_projects` table and `projectKey` (the first one) used as the default by task creation.
The New task form is a bar fixed at the bottom of the board's middle column (always visible whatever the window height; the content scrolls above it; Cmd/Ctrl+Enter creates the task). It has a project selector fed by `projectKeys`, defaulting to the first key (or to the only project toggled on in the global project selector); with only one project it shows the key as read-only text instead. A created task enters the flow at the initial step and appears in the AI tasks panel. `POST /api/agent-tasks` rejects a `projectKey` that is not in `manager_projects` (400).
AI labels: `GET /api/settings/ai-labels` returns `{ labels }`; `PUT /api/settings/ai-labels` (`labels`, login
required, 401 otherwise) validates (max 20 labels, 1-255 chars, no whitespace or commas; 400 otherwise), writes
only `settings[aidashboard, Dashboard.AiLabels]` and updates the running app immediately, no restart needed. An empty
list means: use the workflow pickup/analyzed labels. The "Edit AI labels" button in the "Tasks solved per project"
panel on the Analytics page uses it and redraws the graph.

Status order: `GET /api/settings/status-order` returns `{ statuses }` (the preferred display order of Jira status names,
empty = default order); `PUT /api/settings/status-order` (login required) takes `{ "statuses": [...] }`, trims entries and drops empty ones
(400 on null, entries over 255 characters or containing a comma, more than 50 entries, or case-insensitive duplicates; an empty list
resets to the default), writes only `settings[aidashboard, Dashboard.StatusOrder]` and updates the running app without a restart.

Status order editor: the order is changed with drag and drop (there are no Up/Down buttons). The default order is
done, merge requested, inreview, codereview, inprogress, selected, todo, backlog. Drag and drop is desktop-only; for keyboard
reordering focus a status and press Alt+Up / Alt+Down. Previously saved orders are kept; "Reset to default" applies the new default order.

Active statuses: `GET /api/settings/active-statuses` returns `{ statuses }`; `PUT /api/settings/active-statuses`
(`statuses`, login required, 401 otherwise) validates (max 20 statuses, 1-255 chars, no commas; spaces
are allowed; 400 otherwise), writes only `settings[aidashboard, Dashboard.ActiveStatuses]` and updates the running app
immediately. An empty list means: show every non-Done status. The editor lives on the config page; saving there bumps
`tasksVersion`/`labelsVersion` in `App.jsx`, so the task view refetches without a page reload.

Card labels: `GET /api/settings/card-labels` returns `{ labels }`; `PUT /api/settings/card-labels` (`labels`,
login required, 401 otherwise) validates like the AI labels (max 20, 1-255 chars, no whitespace or commas; 400
otherwise), writes only `settings[aidashboard, Dashboard.CardLabels]` and updates the running app immediately.
The Config page editor also has a "Labels to show on cards" field. An empty list means the defaults below.

Team name (DFAI-251): `GET /api/settings/team-name` (public) returns `{ teamName }`; `PUT /api/settings/team-name`
(`teamName`, login required, 401 otherwise) trims the value and accepts 0-100 characters without control
characters (400 with a generic error otherwise), writes only `settings[aidashboard, Dashboard.TeamName]` and updates
the running app immediately (500 with a generic error if saving fails). The name is edited in the "Team name" section at the
top of the Config page (`js/TeamNameEditor.jsx`, `data-testid="config-section-team-name"`), which is only available when
logged in. The name replaces "AI Team workflow" in the header,
the browser tab title and the login page heading, without a reload (`js/useTeamName.jsx`); an empty name restores the
default. It is always rendered as text. Requires dbmigration
`AgentTables` 18 (`ck_settings_scope`) to run before the new app is deployed.

Account button (`js/AccountMenu.jsx`, `data-testid="account-button"`) in the left side menu, directly below the hamburger and
above Agents. Below the `lg` breakpoint, where the hamburger is hidden, it is the first icon. In the expanded menu it shows the
username, or "Log in" when logged out. Logged out, it opens the login form. Logged in, it opens a popover with "Signed in as X"
and Log out. The popover opens to the right of the menu (fixed position) and closes on Escape, an outside click, scroll or resize. The Config page is hidden from logged-out users, and logging out while on Config returns to the dashboard.

### Waiting alert minutes

`GET /api/settings/waiting-alert-minutes` returns `{ "waitingAlertMinutes": n }` (default 60). `PUT` (authenticated) takes
`{ "waitingAlertMinutes": n }`, rejects values below 1 or non-integers with 400, and writes only
`settings[aidashboard, Dashboard.WaitingAlertMinutes]`. The field lives in the "Alerts" section of the Config page (`js/AlertThresholdsEditor.jsx`,
`data-testid="config-section-alerts"`), logged in only.

`GET /api/settings/stuck-task-minutes` returns `{ "stuckTaskMinutes": n }` (default 10). `PUT` (authenticated) takes
`{ "stuckTaskMinutes": n }`, rejects values below 1 or non-integers with 400, and writes only
`settings[aidashboard, Dashboard.StuckTaskMinutes]`. It is the threshold for flagging a task as taking a long time;
the field lives in the same "Alerts" section of the Config page (`js/AlertThresholdsEditor.jsx`,
`data-testid="config-section-alerts"`), logged in only.

`GET /api/settings/copilot-review-timeout-minutes` returns `{ "copilotReviewTimeoutMinutes": n }` (default 15). `PUT` (authenticated) takes
`{ "copilotReviewTimeoutMinutes": n }`, rejects negative values or non-integers with 400, and `0` turns the timeout off. It writes only
`settings[shared, GitHub.CopilotReviewTimeoutMinutes]`. The agent reads it on every merge decision, so no restart is needed; the field
lives in the same "Alerts" section of the Config page (`js/AlertThresholdsEditor.jsx`), logged in only.

`GET /api/settings/speech-language` returns `{ "speechLanguage": "nb-NO" }` (default `nb-NO`). `PUT` (authenticated) takes
`{ "speechLanguage": "en-US" }`, accepts only `nb-NO` or `en-US` (case-insensitive, stored in canonical spelling), rejects
anything else (including a missing or null value) with 400, and writes only `settings[aidashboard, Dashboard.SpeechLanguage]`.
The dashboard has a "Speech" editor on the Config page (rendered from `js/App.jsx`), and the New task bar mic reads the
setting via `getSpeechLanguage()` in `js/speech.js` to set the browser Web Speech recognition language, falling back to the
browser locale if it cannot be loaded (see [Speech to text](#speech-to-text)).

Projects (DFAI-252): the Config page has a "Projects" section (`js/ProjectsEditor.jsx`) that lists, adds, edits and
removes `manager_projects` rows. `GET /api/settings/projects` (public) returns `[{ id, projectKey, jiraProjectKey, targetRepositoryUrl, autoMerge, reviewEnabled, subTaskReviewEnabled }]` (`projectKey` is the identity, `jiraProjectKey` is optional and `null` when empty);
`POST` and `PUT` also accept `autoMerge` (boolean, default false; the Auto merge checkbox of the Projects editor): the Review capability merges pull requests automatically only for projects where it is on (sub-task pull requests into a parent branch are always merged automatically once ready).
`POST` and `PUT` also accept `reviewEnabled` (boolean, default `true`, also when omitted; the 'GitHub review required for automerge (main task)' checkbox; applies to main-task PRs only). When it is `false` the Copilot review still runs but its comments/approval do not block the merge of main-task PRs for that project. `POST` and `PUT` also accept `subTaskReviewEnabled` (boolean, default `false`, also when omitted; the 'GitHub review blocks merge (sub task)' checkbox). It is stored as `false` whenever `reviewEnabled` is `false`. When `true`, Copilot review comments/approval block the automatic merge of sub-task PRs, and the Copilot review timeout still applies. `POST /api/settings/projects`, `PUT /api/settings/projects/{id}` and `DELETE /api/settings/projects/{id}` need a login (401
otherwise). Both keys are trimmed and uppercased and must match `^[A-Z][A-Z0-9_]{0,254}$`; an empty `jiraProjectKey` is
accepted (the project is then skipped by the Jira board and the Jira mirror); the URL must be an absolute
`https://` URL without user-info, at most 2048 characters (400 otherwise). A duplicate `projectKey` returns 409
("A project with this project key already exists."). The `projectKey` cannot change on update (400); only `jiraProjectKey`,
the URL and `autoMerge` can. Removing a project relies on the database cascade of the `project_key` foreign keys (agent
projects, tasks, ...) and is only refused with 409 while `agent_plans` rows reference it. 404 for an unknown id. No
restart is needed: aiagent reloads the table every polling cycle and the New task selector refreshes after a change.
Manual check: logged out the Config page (and thus Projects) is not reachable; logged in, add a project and see it in the New task selector and the agent
editor, edit its URL, try removing a project an agent uses (409 message in the alert), remove an unused one.

Project editor overlay (DFAI-737): adding and editing projects happens in a modal overlay (`js/ProjectEditorDialog.jsx`,
a native `<dialog>` like the agent editor) instead of inline in the list. Clicking Edit on a project opens the overlay
pre-filled with that project. Logged-in users see a dashed-border "+ Add Project" tile below the list, which opens the
same overlay in create mode. Esc, a backdrop click, the × button and Cancel close the overlay without saving. Validation
and server errors are shown inside the overlay, which stays open so the input is not lost.
Manual check: edit a project, cancel via Esc, backdrop click, × and Cancel (nothing saved), add a project via the
"+ Add Project" tile, and check the overlay and tile in both the light and dark theme.

Task templates (DFAI-600): global reusable task templates stored in `task_templates` (`id`, `name` unique ignoring case, `description`, `mode` `task`|`sparring`).
`GET /api/task-templates` is public and returns `[{ id, name, description, mode }]` ordered by name. `POST /api/task-templates`,
`PUT /api/task-templates/{id}` and `DELETE /api/task-templates/{id}` need a login (401 otherwise). Inputs are trimmed; the name is
required (max 255), the description is required (max 20000) and the mode must be `task` or `sparring` (case-insensitive, stored
lower case); otherwise 400 `{ error }`. `POST` returns 201 with a `Location` header, `PUT` 200, `DELETE` 204; an unknown id is 404
and a duplicate name 409 ("A template with this name already exists.").
The Config page has a "Task templates" section right below "Projects" (`js/TaskTemplatesEditor.jsx`): everyone sees the list (name and type); logged-in editors can add, edit and remove templates (removing asks for confirmation). Every successful change dispatches the `aidashboard:task-templates-changed` window event. In the Projects section, logged-in editors see a template dropdown and a "Create task" button on each project row as long as at least one template exists; the button immediately creates a task in that project through `POST /api/agent-tasks` with the template's name as title, its description and its type (task or sparring), and the row shows `Created <key>` (a failure shows the error). The dropdown reloads when the `aidashboard:task-templates-changed` event fires.

Manual check (team name): logged out, the Config page is not reachable; logged in, open the "Team name" section on the Config page and save
`Alpha` and the header and tab show "DF-AIFactory - Alpha" without a reload, also after a reload; an empty name
restores "AI Team workflow"; 101 characters shows an error; check light and dark themes.

Manual check (active statuses): open the Config page, save `In Progress` and the list narrows without a reload;
an empty value restores all non-Done statuses; saving with an expired session opens the login page; the list survives a reload.
See the configuration guide for migrating existing credentials into the database.

Task API (table `agent_tasks`, created only by dbmigration): `GET /api/agent-tasks[?step=&project=]` (newest first, at
most 200, configured projects only), `GET /api/agent-tasks/{key}` (also returns `pullRequests`, see below), `POST /api/agent-tasks` (login; `projectKey`,
`title`, `description`, optional `step` and `mode` (`task`, the default, or `sparring`: created in `Backlog` with the
sparring flags, see New task bar); returns 201 with the new key, e.g. `DFAI-13`, created in the initial step unless
`step` is given) and `PUT`/`PATCH /api/agent-tasks/{key}` (login; `title`, `description`). Invalid input returns
400, unknown keys 404. `POST /api/agent-tasks/{key}/subtasks` (login; `title`, `description`) creates a Sub-task in the
parent's project in `Backlog` and returns 201 with a `Location`; an unknown or out-of-scope parent returns 404, a
subtask parent or invalid fields 400. Jira-linked parents are allowed; the Jira sync creates the new subtask as a Jira
sub-task under the parent's issue (DFAI-800).

`GET /api/agent-tasks/{key}` includes `pullRequests`, ordered by PR number: `prNumber`, `prUrl`, `repositoryUrl`,
`repositoryName`, `mergeCommitSha`, `commitUrl`, `state`. The dashboard reads them from `agent_pull_requests` (filled by
the aiagent backfill) and never calls GitHub. A repository is a GitHub one only when its URL (trimmed, without a trailing
`/` and `.git`) is `https://github.com/{owner}/{repo}`; otherwise `repositoryUrl`, `prUrl`, `mergeCommitSha` and
`commitUrl` are null and `repositoryName` is the stored URL. `prUrl` is returned only when it starts with
`{repositoryUrl}/pull/`. `mergeCommitSha` (lower case) and `commitUrl` (`{repositoryUrl}/commit/{sha}`) are set only for
state `Merged`, merge base `main` and a 40-hex SHA; a PR merged into another branch keeps its PR link but has no SHA.
The list is empty when there are none or when reading them fails (logged as a warning).

Dashboard columns (DFAI-263): on `xl` screens the grid is `minmax(20rem,1fr) 2fr minmax(20rem,1fr)` when both side columns are shown, so the left column and the right column both autosize (at least 20rem, no fixed width). The template changes with the [View settings](#view-settings-dfai-778). The left column holds the filters, agent slots, Backlog, Jira issues (below Backlog since DFAI-686) and the model orbs. AI tasks is in the wider middle column, and the right column holds AI usage, Completed tasks (since DFAI-304) and the project websites.

## View settings (DFAI-778)

A full-width bar under the header (`data-testid="view-settings-bar"`, `js/ViewSettingsBar.jsx`) lets each user show or hide dashboard sections. It is only on the main dashboard, not on side-menu pages or the login page.

- **Toggles:** nine icon toggles (`view-toggle-{id}`), each with `aria-pressed` and a `Hide X` / `Show X` label: Filters, Agents, Backlog, Templates, Jira issues, Model orbs, AI usage, Completed tasks and Project websites. The **Show all** button (`view-show-all`) makes every section visible again.
- **Tooltips (DFAI-786):** each toggle shows a themed tooltip (`view-tooltip-{id}`, `role="tooltip"`) on hover and keyboard focus. Its text is the current action (`Hide X` / `Show X`) and follows the toggle state. The native `title` was removed so only one tooltip shows.
- **Menu item:** the side menu has a **View settings** item (`view-settings-menu-toggle`) just above the login/account item. It shows or hides the whole bar (`aria-pressed`, `Hide view settings` / `Show view settings`). The per-section toggles are kept. The choice is stored per browser in `localStorage` under `aidashboard.viewSettingsBarVisible` (`js/useViewSettingsBarVisible.js`); the bar is visible by default and invalid values or blocked storage fall back to visible.
- **Always visible:** the AI tasks list and the New task bar cannot be hidden.
- **Storage:** the state is stored per browser in `localStorage` under `aidashboard.viewSettings` as JSON and is never sent to the server. All sections are visible by default; invalid JSON or invalid values fall back to visible (`js/viewSettings.js`, `js/useViewSettings.js`).
- **Backlog:** hiding Backlog also hides the backlog cards. They are not moved to the centre list.
- **Templates:** can be shown without the Backlog heading (`templates-panel`), when Backlog is hidden.
- **Filters and Agents:** hidden Filters stay in effect. The Filters chevron and the Agents Full/Medium/Small/None selector are unchanged.
- **Columns:** when all sections of the left or right column are hidden, that column is left out. On `xl` screens the grid becomes `2fr` plus the remaining side column, or a single column, so Tasks takes the space.

Manual check: toggle each section off and on, reload to confirm the choice persists, and hide the whole right or left column to see Tasks widen. Hide Backlog and confirm its cards do not appear in the centre. Open a side-menu page (no bar). Check the light and dark themes, and hover and Tab through every icon to see the tooltip in both themes.


## Widget layout (DFAI-791)

Dashboard widgets can be moved between the left and right columns.

- **Drag handle:** each movable widget has a handle inside its header, on the left of the title; collapse/expand chevrons sit at the far right of the header. The handle (⋮⋮, `widget-drag-{id}`, label `Move {name}`). Drag it with the pointer, or use the keyboard: focus the handle, press Space to pick up, use the arrow keys to move, then Space to drop or Escape to cancel.
- **Columns:** widgets can be moved within and between the left and right columns. The middle column (AI tasks) is locked.
- **Backlog and Templates** move together as one widget.
- **Model orbs** are only sticky (pinned to the bottom of the column) when they are last in their column.
- **Storage:** the order is stored per browser in `localStorage` under `aidashboard.widgetLayout` as `{ left, right }` (lists of widget ids) and is never sent to the server. Unknown ids are dropped, missing ids are added to their default column, and invalid JSON or blocked storage falls back to the default layout.
- **Reset:** the Config page has a **Layout** section with a **Reset layout** button (`widget-layout-reset`); it is no longer in the side menu. It applies at once, without a reload or confirmation, and resets only the widget positions (it removes the `aidashboard.widgetLayout` key). Section visibility (`aidashboard.viewSettings`), the view settings bar, collapsed panels, the theme and the side menu state are unchanged, so hidden sections stay hidden.
- **Files:** `js/widgetLayout.js` (load, normalize, save, reset), `js/useWidgetLayout.js` (hook), `js/WidgetDragHandle.jsx` and `js/SortableWidget.jsx` (drag UI).

Agent projects (DFAI-595): agents carry `allProjects` in `GET /api/agents` and `/api/agents/{id}` and in `POST`/`PUT /api/agents` bodies (omitted means false). When it is true, `projects` lists all `manager_projects` keys (resolved, sorted) and any `projects` in the request are ignored; on save the agent's `agent_projects` rows are replaced with a snapshot of all current `manager_projects` keys. The aiagent runtime supports the flag: `AgentRepository.GetProjectKeys` returns the union of the agent's `agent_projects` rows and, when `all_projects` is true, every `manager_projects` key, so projects added later are picked up on the next poll without re-saving the agent.

Agent slots UI (`js/AgentSlots.jsx`, `js/AgentEditor.jsx`, `js/agentApi.js`) sits in the left column (stacked vertically, one agent per row) and
uses `/api/agents` plus the read-only
`GET /api/agents/projects` (sorted `jira_project_key` values) and `GET /api/agents/models[?agentId=]` (`llm_models`
rows: `llmProvider`, `name`, `model`, `isDefault`, `status`; only `active` models, plus, when `agentId` is given, the
model that agent currently uses even if it is inactive, so an existing agent can still be edited). The
editor's Model dropdown lists the models of the selected provider; the default row is selected for agents without a model and is saved as `llmModel: null`. Create and
update reject a model not listed for the provider, except the agent's current model. It polls every 30 s (the aiAgent default poll
interval). A card shows Disabled when not enabled (the card has no Enabled checkbox; enable or disable an agent via Edit -> Enabled -> Save), otherwise Offline when there is no status or the heartbeat is
older than 90 s (3 polls), else Idle / the task key (or Running without a key) / Error. Idle shows no badge. The capability chips sit in the header row next to the agent name, before the badge. The Disabled badge is yellow and the Offline badge is red; the other statuses keep the neutral badge. While Running (and not Offline) — i.e. only while the capability holds an issue claim and is working on it, not merely triggered or polling — the capability chip matching `status.currentCapability` is highlighted (added if not enabled), the Jira key badge of that working card gets the same blue highlight, and the whole card gets a highlighted blue border (`data-working="true"`); Disabled, Offline, Idle and Error cards keep the normal border. `heartbeatAt` is treated as UTC (the heartbeat
writer must store UTC); "now" comes from the response `Date` header.

Model status orbs (`js/ModelOrbs.jsx`, `js/Orb.jsx`, DFAI-246) sit in the right column directly above the Jira issues
panel (moved from the centre column, DFAI-317) (pending tasks are listed at the top of the AI tasks panel instead, DFAI-258) and are visible logged in or not. They port the Claude/Codex particle orbs from ThorDashboard and show one orb
per LLM provider (Claude, Copilot), driven by the agents in `/api/agents` (polled every 30 s): working (faster,
brighter; `(n)` when several agents run) when an agent with that `llmProvider` is Running, error (red) when an online
agent reports an error/failed state, waiting (amber) for another non-idle state, idle when at least one agent is
enabled and online, otherwise offline (grey). Orbs always animate; `prefers-reduced-motion` draws a single still
frame. The provider name is shown spaced above each orb with the error icon beside it. The state is not shown as
text; it is exposed via the `data-state` attribute and the aria-label. Disabled providers (public `GET /api/llm-providers/disabled`, polled every 60 s) are hidden: no orb for them, and the whole section is absent when none is left. The Usage panel likewise shows only enabled providers and disappears when there are none.
The agent editor (edit via Edit, create via `+`) opens as a centred modal overlay (native `<dialog>`) above a dimmed
backdrop instead of below the agent list. Close it with the × button, a backdrop click, Escape or Cancel; all discard
unsaved input. Save and Delete close it too, and the 30 s poll does not reset it.
The agent's poll interval can be edited in seconds, minutes or hours, between 5 s and 24 h; a new agent defaults to 30 s, and a running aiagent picks up changes without a restart.
Frontend tests run with `npm test`: all tests, both the pure-logic tests (for example `js/groupByParent.test.js` and `js/pollInterval.test.js`) and the component tests (for example `js/AgentEditor.test.jsx`), run with Vitest (`npm run test:components`). `npm run test:coverage` measures line coverage (target: at least 90%). API tests are in `tests/AgentEndpointsTests.cs`.

Review comment counter (DFAI-270): when an AI tasks card is in the `InReview` flow step, its status badge shows `solved/total`, e.g. "In Review 2/5". The counts are read
from the `agent_review_attempts` rows (solved = `status = 'Resolved'`) of all `agent_pull_requests` of the issue; nothing is shown
when there are no tracked comments or the lookup fails. `/api/tasks/active-ai` returns them as `reviewResolved`/`reviewTotal`.

"Needs a closer look" badge (DFAI-343): when the review counter shows all comments solved (`x/x`, x > 0) but the Merge button is not available (no `aiagent-ready-to-merge` label, or `aiagent-failed` is on), the card (and the task dialog) shows an amber "Needs a closer look" badge (`data-testid="ai-task-needs-closer-look-badge"`). It is derived on the dashboard, so it disappears by itself once the Merge button appears; it is not shown while a merge is requested. It is separate from the `aiagent-needs-closer-look` label (Force Merge). Logic and tests: `js/needsCloserLookBadge.js`, `npm test`.

Subtasks (DFAI-334): when an AI task card has a `parentKey` that is also in the list, it is shown directly under its parent, indented (`data-subtask="true"`). A subtask whose parent is not visible stays top-level. Grouping is client-side (`js/groupByParent.js`, tests: `npm test`). Subtask status chips (DFAI-347) are green for Done/completed, yellow for In Review/In Progress and slate otherwise (`js/subtaskStatusColor.js`). An In Review subtask with the merge-requested flag (DFAI-349) shows "Merge requested" instead of "In Review" (`subtaskStatusLabel`; subtasks carry their `flags`).

AI task cards get a highlighted blue border (same as working agent cards) while an
enabled agent with a fresh heartbeat is Running on that issue in the Planning, Builder or Review
capability (agents are polled every 30 seconds).
The highlight also applies to every ancestor of a working subtask (parent, grandparent, ...; `ancestorsOfWorking`):
those cards get `data-child-working="true"` (and `data-working` stays `false` unless the card itself is worked on).

Card right-hand order (DFAI-395), identical in the small, medium and full views: badges · percentage · status ·
buttons · human-input icon (`ai-task-right-group`). The percentage of completed subtasks (`ai-task-pct`) is shown in
the small view, coloured orange while 0 < % < 100, green at 100 and grey at 0 (no purple "started" state in the small
view; medium and full views keep the subtask badge colours). In the small view a chip (`ai-task-capability`, raw
capability text such as "Builder") is shown left of the percentage for each distinct capability of the agents working on
the task or any of its descendants; chips follow the agent polling and disappear when no agent is working. In the small view a task waiting for human input (approval or closer-look flag, or a sparring task that is not approved and has no `aiagent-tech-discussion` flag, whether or not the plan is ready) shows an amber person icon
(`ai-task-human-input-icon`, "Requires your input") at the far right; the small view has no edit icon.

Small-view card expand (DFAI-568): in the small view, clicking a card's title or the empty space on its line expands only
that card to the medium view. Clicking the task key still opens the task dialog. An expanded card looks like a normal
medium card, plus a collapse chevron (`ai-task-collapse`, "Collapse to small view") at the start of its first row.
Clicking the chevron or the first row's background collapses the card back to small. The key, Jira link,
Merge/Approve/Edit buttons and badges keep their own actions, and the summary and description open the dialog. Several
cards can be expanded at once. Expansion is kept in memory only: it survives polling and sort or project-filter changes,
and resets to small when the detail level changes or the page reloads.
In the small, medium and full views an eligible task (planning ready for approval, `sparring.canApprove`, logged in)
shows a green **Approve Plan** button (`ai-task-approve-plan-button`) among the buttons.

Subtasks (DFAI-337): an AI task card with subtasks shows a badge (colours, DFAI-352 and DFAI-400, `subtaskBadgeClass`: green when all subtasks are done; yellow/orange when partly done; purple at 0% done when at least one subtask is started, i.e. has any status other than To Do, Backlog or Done; grey only at 0% with nothing started. These colours apply to the full "● N subtasks · %" badge, whether the subtask list is collapsed or expanded; the % chip in the small-card view does not receive the subtask list, so a 0%-done started task stays grey there instead of purple) at the bottom
(`ai-task-subtask-badge`, e.g. "● 3 subtasks · 42%", the weighted subtask percentage, see below) and a chevron toggle
(`ai-task-subtasks-toggle`, `aria-expanded`, DFAI-354) that expands or collapses the subtask list. Collapsed shows no list; expanded shows a compact list of
the subtasks with their status (`ai-task-subtasks`; click one to open it). Subtask cards are not shown under the parent. By default the list is collapsed
when the percentage is 0 and expanded when it is above 0 (`js/subtaskExpand.js`); a manual toggle overrides that until reload. Not persisted. `/api/tasks/active-ai` returns `subtaskTotal`,
`subtaskDone` and `subtasks` (read from the task store, so Done subtasks count; only projects in scope and not
filtered out).

Subtask percentage weighting (DFAI-422, `Providers/SubtaskProgress.cs`, returned as `subtaskPercent`): the percentage is the
average of per-subtask step weights: Backlog/ToDo 0%, Selected for development 25%, In Progress 50%, In Review 75%
(Code Review counts as In Review) and Done 100%. A step with an unknown key falls back by its category (ToDo 0, InProgress 50,
Done 100). No subtasks gives 0%, and the average is rounded half up.

AI task cards show a yellow badge (text = label name) next to the status for each configured
flag (`Dashboard.CardLabels`; default `ai-approved`, `aiagent-needs-clarification` and
`aiagent-ready-to-merge` when empty) that is on the issue (exact match,
`data-testid="ai-task-label-badge"`). The ready-to-merge label is the exception: it is not shown as a badge but as the
purple Merge button from the task dialog (`ai-task-merge-button`; `Force Merge` with ⚠ when the needs-closer-look label is on;
"Merge requested" afterwards; hidden when the failed label is on or when not logged in). The Review capability adds the `aiagent-ready-to-merge` label only after the
pull request has at least one review comment and all review threads are resolved, or when the reviewer's latest
review after the last non-merge commit contains the approval phrase ("Approval recommended", configurable via
`ApprovalPhrase`) and nothing is unresolved or failed, or (DFAI-647) when a PR comment or review says "Needs a closer look"
and nothing is unresolved or failed, even without review comments, so the Force Merge button appears (such a PR without
review comments or approval is never merged automatically). It removes the label when
unresolved or failed review work remains, and while the agent is fixing review comments.
Manual check: set the `ai-approved` flag on an active task (`PUT /api/tasks/{key}/flags/ai-approved`) and confirm the yellow badge appears within one
30-second poll and disappears when removed; repeat with `aiagent-needs-clarification`. For
`aiagent-ready-to-merge`, confirm no yellow badge appears; instead the purple Merge button appears when logged in (`Force Merge`
with ⚠ when the needs-closer-look label is on), changes to "Merge requested" after it is clicked, and is hidden when the
failed label is on or when not logged in; check light and dark themes.

The Agents heading has a Full / Medium / Small / None selector (`data-testid="agent-view-selector"`, `aria-pressed` buttons). The choice is stored in localStorage (`aidashboard.agentView`, via `js/useAgentView.js`) and, when no choice is stored, defaults to Small, or to None when the viewport matches `(max-width: 1279px)` (`js/useIsNarrow.js`); the default is not written to localStorage and follows viewport changes until a view is chosen. Invalid stored values fall back to Small. Full shows name, role, capability chips, status badge, model/provider line, projects, error icon and all-time metrics. Medium shows agent cards with only the name, capability chips and status badge. Small shows no agent cards. Instead it shows an agent strip (`data-testid="agent-strip"`) with one chip per agent (`data-testid="agent-strip-agent"`), in the same order as the cards. Each chip shows only the agent name; there is no visible state text, and an agent with a recent error shows only a `⚠` icon (`data-testid="agent-strip-error-cue"`, `aria-hidden`) with no "(error)" text. State is shown by chip colour and border, and the tooltip and the screen-reader-only description carry the state and error text. A chip is blue (with `aria-current`) when the agent is working, yellow when it is disabled, grey when it is offline and light blue (`bg-blue-100`/`dark:bg-blue-900`, without `aria-current`) when it is idle; a red border and the `⚠` icon mark an agent with a recent error. The tooltip shows the status, the issue, the capabilities and the error details, and "No agents" is shown when the list is empty. None hides the agent list entirely (no `agent-card` elements and no agent strip). Metrics are fetched and polled only in the Full view. The main page has no Edit, Add agent or All/7d controls.

Manual check: switch between the four views (Full, Medium, Small, None) and reload to confirm the choice persists; a new browser profile shows Small on a wide window and None when the window is 1279px wide or narrower. In Full and Medium, status changes within one poll after updating `agent_status`, Offline appears after a stale heartbeat, and setting `agent_status.state` to Running with a fresh heartbeat highlights the card border within one poll, while a stale heartbeat or disabling the agent removes it. In Small, start an agent run and confirm its chip turns blue within one poll, with a tooltip showing the issue; make an agent's heartbeat stale and confirm its chip turns grey; disable an agent and confirm its chip turns yellow; give an agent a fresh `lastError` and confirm its chip gets a red outline.

Error icons (DFAI-268): `GET /api/agents` adds `status.lastError { at, capability, issueKey, message }` (null when there is
none or it is older than 24 hours; the message is the cleaned first line, at most 300 characters). aiagent writes it to
`agent_status.last_error_*` when a capability throws or a unit of work ends as failed, and clears it when the same
capability later runs without failure. The red `ErrorIcon` (`js/ErrorIcon.jsx`, `data-testid="error-icon"`, tooltip on
hover and keyboard focus, text only; the error details are shown only when logged in, anonymous users see just
"Error (log in to see details)" (DFAI-359)) appears (1) next to the state text on the Claude/Copilot orb when an enabled, online
agent of that provider has a `lastError` or the orb state is error (the tooltip lists the agents), (2) in the header of
that agent's card, and (3) on the AI task card whose key equals `lastError.issueKey` (the tooltip names the
agent). Disabled or offline agents show no icon. Requires dbmigration `AgentTables` 19 before aiagent and the dashboard
are deployed.
Manual check: set `agent_status.last_error_at = UTC_TIMESTAMP()` plus `last_error_capability`, `last_error_issue_key`
(an active issue) and `last_error_message` for a Claude agent; within one 30-second poll the icon appears on the Claude
orb, the agent card and the task card, with agent, time, capability, issue and message in the tooltips. Repeat with a
Copilot agent. Set the columns to NULL, or `last_error_at` to more than 24 hours ago, and the icons disappear; disabling
the agent hides them too. Check keyboard focus on the icon, the logged-out view and the light and dark themes.

## HTTPS

Outside Development, Kestrel listens with TLS on `Https:Port` (default 8080). `Http:Port` is an optional
extra plain-HTTP listener; startup fails if it equals `Https:Port`, unless both are 0, in which case the OS
assigns distinct ports.

- Staging and production (`Config/appsettings.staging.json` and `appsettings.production.json`) set `Http:Port` 8080
  (published by the deploy workflow as `--publish <port>:8080` and reached by the Cloudflare tunnel),
  `Https:Port` 8443 (unpublished) and `ForwardedHeaders:TrustAll: true`.
- `aiteam/docker-compose.yml` is unchanged: `Https__Port: 443`, published as 8281 (`https://localhost:8281`), HTTPS only.
- Development (`dotnet run`, VS Code launch) is unchanged: plain HTTP on `ASPNETCORE_URLS` behind the Vite dev proxy.

The certificate comes from `Kestrel:Certificates:Default` (for example the environment variables
`Kestrel__Certificates__Default__Path` and `Kestrel__Certificates__Default__Password` with a
mounted `.pfx`). Without one, the app generates a self-signed certificate at startup
(`Providers/DashboardHttps.cs`): traffic is encrypted, but browsers show a certificate warning
that has to be accepted once per start.

**Security note:** with `ForwardedHeaders:TrustAll`, any client that can reach the published port can send
`X-Forwarded-Proto: https` and log in over plain HTTP. Restrict the port with a host firewall to the cloudflared host.

## Login

The dashboard is public and read-only; making changes requires a DarkFactor account (DFAI-214). Login uses the same account
server and `DarkFactor.AccountClient.Lib` client as DFWeb and GameServer: the password is
encrypted with `DFCrypt.EncryptInput` and checked with `IAccountClient.LoginAdmin`. Only admin accounts
may sign in; non-admin accounts are rejected like a wrong password. Configure the account server in the `AccountServer`
section of the appsettings (see [App configuration](../config/README.md)).

- `POST /api/auth/login` (`username`, `password`, optional `rememberMe`) returns `{ username }` and sets the
  `aidashboard_auth` session cookie (HttpOnly, `SameSite=Strict`, Secure outside Development; 12 hours,
  sliding). `rememberMe: true` makes it a 7-day sliding cookie; unchecked or missing keeps the 12-hour one. Login is accepted only when ASP.NET Core sees HTTPS outside Development; forwarded-protocol
  headers are honoured only when `ForwardedHeaders:TrustAll` is true (see [HTTPS](#https)). 400 for missing input or an
  insecure request, 401 `Invalid username or password.` (same text for unknown user
  and wrong password), 502 if the account server fails, 503 if `AccountServer.Endpoint` is not set.
- `GET /api/auth/me` returns `{ username }`, or 401 when not logged in.
- `POST /api/auth/logout` ends the session (204).

Without a session every read (`GET`/`HEAD`) works, and every write (`POST`, `PUT`, `PATCH`,
`DELETE`) returns 401 (no redirect); `/api/auth/me` also needs a session. This is the fallback
authorization policy in `Providers/DashboardAuthentication.cs`, so new write endpoints are protected by
default.

The page checks `/api/auth/me`. Without a session it shows the dashboard read-only: the side menu's only
account control is the account button (a login icon, or "Log in" in the expanded menu, that opens the sign-in form), and the editing controls are hidden
(the New task form, task Edit buttons, the AI task Edit button, the statuses cogwheel, Edit AI labels, and
adding text to an AI task). Log in opens the sign-in form (`js/LoginPage.jsx`); Back to dashboard
returns without logging in. Logged in, the account button opens a popover with the user and a Log out button. A write that
returns 401 (for example an expired session) switches to read-only and opens the sign-in form with a
"session has expired" note (`js/auth.jsx`). The password and the account token are never stored or logged.
The earlier shared write token (`Dashboard__WriteToken`, `dashboard_write_token` cookie) was removed.

Session cookies are protected with ASP.NET Core Data Protection keys kept in the container, so a
restart or redeploy signs everyone out, including remembered 7-day logins.

Manual check: open the dashboard logged out and see all panels with data, the login icon in the
side menu, and no editing controls and no Config page; the login icon opens the form, Back to dashboard returns; a wrong password
shows the error and clears the password field; a valid account returns to the dashboard with the editing controls and the user
name and Log out in the account popover (closes on Escape, an outside click, scroll or resize); reload keeps the session; Log out returns to read-only, and a
`POST /api/agent-tasks` then returns 401; with "Remember me for 7 days" checked the cookie expires in about 7 days, unchecked about 12 hours; check light and dark themes. With two or more `manager_projects` rows the New task form lists every project and preselects the last chosen one (kept across reloads and server restarts; the default is used when the stored key is missing or unknown); creating a task in the second shows that key as the badge and stores it as `project_key`; with one project no dropdown appears and the key is shown as text.

The connection is read from the standard DarkFactor `AppSettings` configuration (`DatabaseConnection`).
`DarkFactor.Common.Lib` is published to the private `DarkFactor` NuGet feed, which must be configured
for restore to succeed.


## AI vs non-AI details

On the Analytics page, in the "Tasks solved per project" panel, the "AI vs non-AI per project" list and bar chart are collapsed by
default. The chevron toggle next to the heading expands and collapses them; the state is not persisted.

## New task bar

The create-task form (`NewTaskBar` in `js/TaskEditor.jsx`: project, title, description) is an always-visible bar on the dashboard; the task form
itself has no overlay, backdrop, Esc, × or Cancel flow. It starts collapsed: clicking anywhere on the collapsed bar
(except the mic) opens the inline form and focuses Title; the chevron collapses it again.
The mic opens a centred voice overlay (`js/VoiceOverlay.jsx`) with a pulsing graphic and also opens the form; Space
(or Esc, or the Stop button) ends the speech session. The footer row has the “⌘↵ to create” hint at the left and the
submit button at the bottom right. After a task is created successfully the fields are cleared, the title field is
focused again, a short confirmation is shown and the task list refreshes (Ctrl/Cmd+Enter also submits). If creation
fails, the entered text is kept and the error is shown. Logged out, the bar shows a login hint with a Log in button.

A mode dropdown (`js/newTaskMode.js`) sits before the project selector; the choice is not persisted. **Sparring** (the
default, the initial selection when the bar is rendered; button "Start sparring") sends `mode: "sparring"`, which
creates a sparring task to work out a technical solution with the agent that has the Planning capability. **Task** (button "Create task") creates an AI task as described above. Sparring works like this:

1. The task starts in `Backlog` (never the step Planning triages) with the flags `aiagent-sparring` and
   `aiagent-tech-discussion`. The Tech lead answers the description in the task's conversation.
2. In the task dialog every comment is a tech discussion comment (the comment mode dropdown and the Create AI tasks
   button are hidden; a hint shows the sparring state from `js/sparringState.js`). A new comment removes
   `aiagent-sparring-ready`.
3. When the Tech lead has no more questions it sets `aiagent-sparring-ready` and the dialog shows **Approve Plan**
   (`task-approve-plan`), which calls `POST /api/tasks/{key}/approve-plan`. A successful Send or Approve Plan closes the
   dialog and shows a short toast; on an error the dialog stays open with the message.
4. Approving sets `aiagent-sparring-approved` and moves the task to `Selected`. Planning turns the discussion into
   sub-tasks that each describe the files, behaviour and acceptance criteria. They are created like an approved split:
   their plans are their descriptions, so they skip triage, never ask questions and go straight to the builder as their
   dependencies finish.

Manual check: create a Sparring task, see the Tech lead's first reply, answer until the reply ends with "No more
questions" and Approve Plan appears, comment once more (the dialog closes with a toast; reopen it, the button is gone until the next reply), approve (the dialog closes with a toast), and see
the sub-tasks appear under the task with the first one picked up by the builder.

## Theme

The New task form stays single-select. When exactly one project is toggled on in the global project selector, that project is pre-selected (it can still be changed in the dropdown); with none or several toggled on, the last chosen project is used. The last project chosen in the New task form is remembered as a preference in the browser's localStorage (`aidashboard.projectKey`); the preference itself is not synced to the server, but the selected project key is sent to the server as part of the request body when a task is created.

A theme button at the bottom of the left side menu (`data-testid="theme-cycle-button"`) cycles System → Light → Dark. Its tooltip and label show the current value, and it is available both logged in and logged out. The full-screen login page keeps its own Theme selector. System, the default, follows the OS/browser
`prefers-color-scheme` and updates live. The choice is stored only in the browser's `localStorage`
(`aidashboard.theme`) and is never sent to the server.

The "Tasks solved per project" panel is shown on the Analytics page (left menu). There is no header button or overlay
drawer for it any more.

## Agent metrics

`GET /api/agents/metrics` (public read) returns one entry per non-deleted agent:
`[{"agentId": 1, "allTime": {...}, "last7Days": {...}}]`. Both windows aggregate `agent_runs`
(`last7Days` = `started_at >= UTC now - 7 days`) and contain `succeeded`, `failed` (runs still in
progress count as neither), `wallClockMs`/`avgWallClockMs` (`finished_at - started_at`),
`llmDurationMs`/`avgLlmDurationMs`, `inputTokens`, `outputTokens`, `toolCalls` and `costUsd`.
A value that no run reported is `null` (shown as "N/A"), never 0. Averages cover the runs that reported the value.
The route is registered before `/api/agents/{id:long}` and does not clash with it.

Each agent card (`js/AgentMetrics.jsx`) shows a compact row with "x/(x+y) ok" (succeeded/total finished runs),
wall-clock time and cost (all-time). The metrics row is only shown, fetched and polled in the Full agent view; the Medium, Small and None views
omit it (see the Full / Medium / Small / None selector in the Agents heading). There is no All / 7d toggle
(`agent-metrics-range-toggle`) and no Edit control on the main page any more. An info icon after the ok text shows, on hover or focus, the tokens
(input/output/total), tool calls, averages and LLM vs wall-clock time. Metrics refresh on the 30 s agent poll.
The JS bundle is built with `npm install && npm run build` in `aiteam/aidashboard` (output `dist`, git-ignored).

## Completed tasks

`GET /api/tasks/completed` (public read, no login) returns the most recently completed tasks that AI agents
touched: `[{"key", "summary", "completedAt", "costUsd", "aiDurationMs", "wallClockMs", "agents": [...], "wontFix"}]`.
A red "Wont Fix" label is shown right after the task key when the task carries the `aiagent-wontfix` flag (`wontFix: true`).
Optional query parameter `range`: `last24Hours` (default), `last7Days`, `last7Weeks` (56 days) or `last7Months` (220 days); the two longer windows exceed 7 weeks/months so the client can group by full calendar week (Monday start) or month. Any other value (including the former `allTime`) returns 400 with `range must be 'last24Hours', 'last7Days', 'last7Weeks' or 'last7Months'.`
Optional `projects` is a comma-separated list of configured project keys (case-insensitive); unknown or empty keys return 400.
When omitted, all builder projects are included. Selected projects without a builder yield no tasks.
The view shows a vertical bar chart of tasks completed per local day for the last 7 days, with weekday letters under the bars
(today's letter is bold, blue and underlined, its column has `aria-current="date"` and its bar label ends in "(today)").
A toggle button next to the heading (its label and tooltip name the next view) cycles days → weeks → months → days (not persisted, resets to days on reload):
the week view shows the last 7 ISO weeks (Monday start) labelled with week numbers, the month view the last 7 months labelled with the month's first letter;
the current week/month keeps the bold blue underlined label but has no `aria-current`. Changing view closes an open pop-up and task details.
Day view refreshes on the 30 s poll, week and month views every 5 minutes.
Each bar has a tooltip with the AI time, cost and task count. Clicking a bar in the day, week or month view opens the master-task pop-up for that day, week or month directly (DFAI-766), with the same columns and sorting in every view. The pop-up keeps the range it was opened with across refreshes, and closing it returns focus to the bar. Bars and the header total still count all Done tasks, sub-tasks included.
In the "All tasks" pop-up, every master key and subtask key is a link-styled button (keyboard reachable; Enter or Space opens it).
It opens the read-only task details dialog (`js/TaskDetail.jsx` with `readOnly`: title, description, status, Jira link and conversation) on top of the pop-up.
No Edit, Move to, Start, merge/approve, comment input or other mutating control is shown, even when logged in; it only calls GET endpoints.
The pop-up stays open underneath: Esc, ×, or a backdrop click closes only the detail, focus returns to the pop-up and expanded subtasks stay expanded. A further Esc closes the pop-up.
The overview itself shows no Jira link; the Jira link is in the task details.
The "Completed tasks" section sits in the right column (below the Jira issues panel) and refreshes as described above.

`GET /api/tasks/completed/detail?day=yyyy-MM-dd` (public read, no login; DFAI-522) returns the master tasks completed on that day,
each with all of its subtasks: `[{"key", "title", "description", "costUsd", "aiDurationMs", "completedAt", "subtasks": [{"key", "title", "costUsd", "aiDurationMs"}]}]`,
ordered by completion time, newest first (`completedAt`, ISO-8601 UTC; masters without one come last), ties ordered by key (DFAI-592); subtasks stay ordered by key. Only masters completed on that day are returned, and every one of their subtasks is included, whatever the subtask's own status or
completion day. A master's `costUsd` and `aiDurationMs` are rolled up: the sum of its own runs and all its subtasks' values (`null` when none reported one;
a subtask without runs has `null`). Optional `utcOffsetMinutes` (-840..840, minutes east of UTC) selects the client's local calendar day.
An invalid or missing `day` (not `yyyy-MM-dd`) or an out-of-range `utcOffsetMinutes` returns 400 with `{"error": ...}`; failures return 500 with a generic message.

Instead of `day`, the endpoint accepts a time range with the parameters `from` and `to` (DFAI-755): UTC ISO-8601 instants, `from` included and `to` excluded.
The range may be at most 32 days. `from`/`to` cannot be combined with `day` or `utcOffsetMinutes`. The response format is the same as for `day`:
master tasks only, newest first, with the cost and AI time of their sub-tasks summed into the master. `day` and `utcOffsetMinutes` keep working as before.
It returns 400 with `{"error": ...}` when:

- both `day` and `from`/`to` are given,
- only one of `from` and `to` is given,
- `to` is not after `from` (`to <= from`),
- the range is longer than 32 days, or
- `utcOffsetMinutes` is used together with `from`/`to`.

Selection and field semantics:

- A completed task is one in a flow step of the Done category, in the builder projects (the same project set as
  "Tasks solved per project"). Only tasks with at least one `agent_runs` row are listed, so human-only tasks are left
  out.
- Done tasks completed within the window (24 hours / 7 days before UTC now) are candidates, and every task with runs
  is returned, newest first. `completedAt` is the time the task entered Done.
- `costUsd` is the sum of `agent_runs.cost_usd` over every run of the issue, across all capabilities. A value no run
  reported is `null` (shown as "N/A", never $0); when only some runs reported a cost the partial sum is returned.
- `aiDurationMs` is the sum of `agent_runs.llm_duration_ms` (shown as h/m/s, "N/A" when null). `wallClockMs` is the
  sum of `finished_at - started_at` over finished runs; it is shown only in the row's tooltip.
- `agents` are the distinct `agent_definitions.name` values of the runs, sorted ordinally. Soft-deleted agents are
  included because they still touched the task.
- Task store failures return 502 and run lookup failures 500, both with a generic message; credentials and exception
  messages are never returned or logged.
- No schema change: it is a read-only query on `agent_runs`, which has no index on `issue_key`. That is acceptable for
  the small set of keys queried; an index would need its own dbmigration task.

Code: `Controllers/CompletedTasks.cs` (Done task source and endpoint), `Repositories/CompletedTaskRepository.cs`,
`js/CompletedTasks.jsx`. Tests: `tests/CompletedTasksTests.cs`.

Manual check (after `npm install && npm run build` and starting the dashboard):

1. Complete an issue that an agent worked on: today's bar of the "Completed tasks" chart grows within 30 s; the tooltip shows the AI time, cost
   and task count, and clicking the bar opens the pop-up listing the task key.
2. A day with only a Copilot-agent task (no cost reported) shows "N/A" as cost in the tooltip.
3. Check the section in the light and dark themes (theme button at the bottom of the side menu): text, dividers and card background
   remain readable in both.
4. Click a task key in the pop-up (opened by clicking a bar): the read-only dialog opens with the task information and no Edit, Move to,
   Start, merge/approve or comment controls (also when logged in); Esc closes it.

## Left menu (DFAI-284)

`js/SideMenu.jsx` adds a hardcoded left menu (in order: hamburger, Account, the pages Agents, LLM Models, Rules, Flow, Analytics, Config, and the theme button at the bottom) with a toggle between collapsed (icons only)
and expanded (icon + text). The state is stored in `localStorage` (`aidashboard.sideMenuExpanded`, default collapsed) and
the menu is always collapsed below the `lg` breakpoint. Selecting Agents shows the agents page in place of the
dashboard; Analytics (DFAI-287) shows the "Tasks solved per project" panel (pie chart, collapsible AI vs non-AI bar chart
and, when logged in, "Edit AI labels"), fetched when the page opens; selecting it again or clicking the dashboard title returns to the dashboard.

Agent ordering (DFAI-506): on the Agents page the agent cards are reordered with drag and drop (drag handle `Reorder <name>`; keyboard
supported). The order is shared by all users and stored in the database column `agent_definitions.sort_order` (`NULL` sorts after
ordered agents, by name then id); `GET /api/agents` returns the agents in that order. The new order is saved with
`PUT /api/agents/order` (login required), body `{ "ids": [..] }`. `ids` may be partial: it does not need to contain every active agent, and agents left out are
appended after the listed ones in their existing order. 204 on success; 400 for a missing `ids` field, duplicate ids or
unknown ids. The page updates optimistically and drags are ignored while a save is pending.

Manual check: toggle the menu, click each entry, and check the light and dark themes. Check that the account popover is not clipped in the collapsed and expanded states, and that the theme button cycles the values.
Manual check (DFAI-287): Analytics shows both charts, "Edit AI labels" only when logged in; the header has no
bar-chart button or overlay; Agents shows the agents page; the title returns to the dashboard.

## LLM Models page

The left menu entry "LLM Models" (`js/LlmModelsEditor.jsx`, `js/llmModelApi.js`; login required, like Config and Agents)
maintains the `llm_models` table (created by the `LlmModels` migration in aiteam-dbmigration): the models an agent can
pick per provider (Claude, Copilot). The table is grouped by provider and shows name, model, status, default marker,
sort order and the agents using the model. Actions: Create, Edit, Activate/Deactivate, Set as default and Delete (with a
confirmation dialog). A paused or inactive model that agents still use is flagged "in use while inactive".
Each provider (Claude, Copilot) also has a Pause/Resume toggle at the top of the page (see Provider pause below).

Status semantics (`status`, default `active`):

- `active`: selectable in the agent editor and used normally by aiAgent.
- `inactive`: aiAgent does not start the run. The agent shows Error and each enabled capability reports "Model ... is
  inactive; the run was not started". Re-activate the model or change the agent's model.

A model without an `llm_models` row (a custom model name on an existing agent) counts as active for aiAgent.

API (all endpoints need login, `/api/llm-models`): `GET` lists the rows (`id`, `provider`, `name`, `model`, `isDefault`,
`sortOrder`, `status`, `agents` as `{id, name}` and `agentCount`); `POST` creates (body `provider`, `name`, `model`,
optional `sortOrder`, `status`; 201); `PUT /{id}` updates (a missing `status` or `sortOrder` keeps the current value);
`DELETE /{id}` (204); `POST /{id}/default` makes the model its provider's default. Invalid input returns 400, an
unknown id 404. `provider` must be Claude or Copilot; `name` and `model` are trimmed and at most 255 characters;
`model` is required by the API. `status` must be active or inactive.

Provider pause: the `llm_providers` table (created by the `LlmProviders` migration in aiteam-dbmigration) has one row
per provider (Claude, Copilot) with `paused` and `updated_at`. A paused provider makes aiAgent skip new agent cycles
for every agent using that provider: nothing is claimed, an info line is logged, the agent shows Idle and the next
poll retries, so work resumes once the provider is resumed. It is not a failure, a task already running is not
interrupted, and it does not block model selection: the agent editor and the LLM Models page still offer the
provider's active models. A provider without a row counts as not paused. The `disabled` column marks a provider as
disabled (separate from `paused`). Endpoints (login required unless noted):
`GET /api/llm-providers` lists `{provider, paused, disabled, updated_at}`; `PUT /api/llm-providers/{provider}` with
body `{"paused": true|false, "disabled": true|false}` (either or both) sets the given fields and returns the updated
row (400 when both are missing, 404 for an unknown provider). `GET /api/llm-providers/disabled` is public (the main
dashboard is read-only and public) and returns a JSON array with only the names of disabled providers, e.g.
`["Copilot"]`.

Default-row rules: each provider has one default row, which agents without a model (`llm_model` NULL) follow. The first
active model created for a provider becomes its default; a non-active model never does. Only an `active` model can be
made default (otherwise 409), and setting a default clears the previous one in the same transaction. The default
row cannot be deactivated, deleted, or have its provider or model changed (409); make another model the default
first. Its name and sort order can be edited. Saving an agent with the default model stores `llmModel: null`.

409 Conflict rules:

- Delete: refused for the default model, and for a model used by any (not deleted) agent; the response lists the
  agents in `agents`.
- Update: changing the provider or model value (a rename) is refused while any agent uses the model (`agents` lists
  them). Changing only the name, sort order or status is allowed, so deactivating a model in use works.
- Create/Update: a duplicate provider+name or provider+model returns 409.
- The repository repeats these checks inside a transaction and locks the model row. The reference count does not lock
  the referencing agent rows, so an agent update that commits at the same moment as a rename can still leave an agent
  pointing at the old provider/model. The guard is therefore not strictly guaranteed under concurrent changes.

## Capability rules page

The **Rules** entry of the left menu (`js/RulesEditor.jsx`) lists the aiAgent prompt rulesets (`capability_rulesets`) with
their rules (`capability_rules`), see [Capability prompt rules](../aiagent/README.md#capability-prompt-rules-capability_rules).
Each ruleset is a collapsible section, collapsed by default: the header shows the name, capability, rule count (and how
many are disabled), description and the enabled switch; click the header to show the rules. A section stays open after a save.
Everyone can read them; when logged in, a ruleset can be enabled or disabled (a disabled ruleset sends no rules) and rules can be
added, edited (key, order, multi-line text, enabled) and deleted (with a confirm step). Each rule has an On/Off switch (read-only when logged out) that turns just that rule off without editing it; a disabled
rule is dimmed, marked "disabled" and not sent. Logged in, rules can be reordered by dragging them (a blue line shows where the rule lands) or with the ↑/↓ buttons
(keyboard); after a move the whole ruleset is renumbered 10, 20, 30, ... so the order numbers always match the list.
Rulesets themselves cannot be created,
renamed or deleted because aiagent looks them up by name. The security guardrails are built into aiagent and are not shown or
editable here. aiagent picks the changes up on each agent's next cycle. Requires dbmigration `CapabilityRules`.

- `GET /api/settings/rules` (public) returns `[{ name, capability, description, enabled, rules: [{ id, ruleKey, sortOrder,
  ruleText, enabled }] }]`, rules ordered by `sortOrder` then `id`.
- `PUT /api/settings/rulesets/{name}` (login required, body `{ enabled }`): 404 unknown ruleset, 400 without `enabled`.
- `POST /api/settings/rulesets/{name}/rules`, `PUT /api/settings/rules/{id}` (login required, body `{ ruleKey, sortOrder,
  ruleText, enabled }`): the key is trimmed and lowercased and must be 1-64 lowercase letters, digits or hyphens; the text is
  trimmed with line endings normalised to `\n`, required, at most 4000 characters and without control characters other than
  newline and tab; `sortOrder` is 0-100000 (default 0) and `enabled` defaults to true. 400 on invalid input, 404 unknown
  ruleset or rule, 409 when the key already exists in the ruleset. Each ruleset has a 16 KiB UTF-8 prompt budget,
  including formatting overhead and disabled rules; writes exceeding it return 400 with a message shown in the editor.
  `DELETE /api/settings/rules/{id}` returns 204 or 404.
- `PUT /api/settings/rules/{id}/enabled` (login required, body `{ enabled }`) changes only the rule's `enabled` flag, so it
  cannot overwrite a concurrent edit of its text; 400 without `enabled`, 404 unknown rule.
- `PUT /api/settings/rulesets/{name}/order` (login required, body `{ ruleIds }`) saves a new order in one transaction and
  renumbers the rules 10, 20, 30, ...; returns the rules. `ruleIds` must list every rule of the ruleset exactly once (400 when
  empty, duplicated or over 500; 409 when it does not match the ruleset, for example after another user added or deleted a
  rule, and the page reloads); 404 unknown ruleset.
- Database errors return 500 with a generic message.

Below the editable rules, **Built into the agent** lists, read-only and grouped by the same rulesets (collapsible, collapsed by
default, "Always on"), what stays in aiagent's code: guardrails (sent word for word), the fixed prompt format, text generated per
task and checks enforced in code, each with a short explanation. `GET /api/settings/rules/built-in` (public, no database) returns
`[{ name, capability, description, rules: [{ key, kind, text, explanation }] }]` from `aiteam/shared/CapabilityBuiltInRules.cs`,
the same file aiagent builds its prompts from.

### System shutdown

- `GET /api/system/shutdown` (public) returns `{ shutdown: { id, requestedAt, requestedBy, state, restartedAt } | null,
  pause: { id, pausedAt, pausedBy, resumedAt, resumedBy } | null, instances: [{ instance, startedAt, heartbeatAt, state }],
  agentsPaused }`. `instances` are the aiagent instances with a heartbeat in the last 90 seconds that are not stopped.
  `agentsPaused` is true when the latest pause is active (`resumedAt` is null) and every live instance reports state
  `Paused` (no live instances counts as true). Times are UTC ISO strings. 500 `Unable to read the shutdown state.` on a
  database error.
- `POST /api/system/shutdown` (login required, no body) records a shutdown request and starts a pause (`system_pause` row) in
  one transaction and returns 201 with the shutdown object; 409 `Agents are already paused.` while a request is `requested`
  or a pause is active; 500 `Unable to request a shutdown.` on a database error.
- `POST /api/system/resume` (login required, no body) ends the active pause (sets `resumed_at`/`resumed_by`) and closes the
  pending shutdown request (`restarted`) in one transaction, and returns 200 with the pause object; 409 `Agents are not
  paused.` when no pause is active; 500 `Unable to resume the agents.` on a database error.

A shutdown is intended as a persistent pause: the active pause is the newest `system_pause` row with `resumed_at` NULL. Pause
and resume serialize on the named lock `aidashboard.system_shutdown.request`, and all timestamps use the database clock. The
dashboard never touches Docker.

The agent host reads `system_pause`, drains ongoing work and reports `Paused` while keeping the process running.
Closing the pause resumes agent work.

**Dashboard UI.** When logged in, the account menu has a **Pause agents** button above *Log out*. It opens a confirmation
dialog with *Yes, pause* and *Cancel*; server errors are shown inside the dialog. While a pause is active, the pause button
is disabled and **Resume** is available. A fixed banner reads "Draining…" until all live agents report paused, then "Paused".
A successful resume acknowledges the associated shutdown. For an unacknowledged `restarted` shutdown, a dialog "The system
has been restarted." appears once; OK stores the id in localStorage key `aidashboard.shutdownAcknowledged`. The state is
polled every 30 seconds by `ShutdownProvider` (`js/systemShutdown.jsx`).

Manual check: open Rules: every section is collapsed and shows its rule count; expand and collapse one (also with the
keyboard); logged out it is read-only (no buttons), logged in it is editable; add a rule with an invalid key (error), a duplicate
key (conflict message) and a valid one; edit a rule to multiple lines; turn a rule off and on with its switch (dimmed, header count changes) and disable a ruleset; delete a rule;
drag a rule up and down (blue drop line, numbers become 10, 20, 30, ...) and use the ↑/↓ buttons; check the light and dark themes. Expand a built-in ruleset: it shows coloured kind badges and explanations and has no edit
controls.

## Logging

The dashboard logs to the console and, via `LogToMySQL(DFLogLevel.INFO)` in `Program.cs`, to the `logtable` table
created by aiteam-dbmigration. Manual check: start the dashboard against a migrated database and confirm that
`SELECT * FROM logtable` returns rows (for example the startup line "Connecting to database").

## Logs

The Logs page (left menu, document icon) shows the `logtable` table, 50 rows per page, newest first.

- Filters per column, combined with AND: `id` and level are exact matches, group and message are "contains", and
  Created From/To are inclusive. Times are compared as stored; there is no timezone conversion.
- `GET /api/logs`: parameters `page` (integer >= 1, default 1), `pageSize` (default 50, clamped to 1-200), `id`,
  `loglevel` (integers), `groupname`, `message` (max 1024 characters), `createdFrom`, `createdTo`
  (`yyyy-MM-ddTHH:mm`, `yyyy-MM-ddTHH:mm:ss` or `yyyy-MM-dd HH:mm:ss`). The response is
  `{ items: [{ id, created, logLevel, levelName, groupName, message }], total, page, pageSize }`. It returns 400
  `{ error }` for a non-numeric `page`, `pageSize`, `id` or `loglevel`, `page` below 1, a text filter that is too
  long, an invalid date, or `createdFrom` later than `createdTo`.
- `GET /api/logs/levels` returns `[{ value, name }]` for the level dropdown.
- Both endpoints require a login (401 otherwise).
- Like Config, the menu entry is hidden when logged out, and logging out while on Logs returns to the dashboard.

Manual check: logged out, there is no Logs icon and `GET /api/logs` returns 401. Logged in, the page shows 50 rows
and paging works. Each filter narrows the results and combined filters use AND. From later than To shows an error.
Logging out while on Logs returns to the dashboard. Check the light and dark themes.

## Usage panel

The "AI Usage" panel (right column, above Jira issues) polls `GET /api/usage` every minute and shows quota meters
(logic ported from ThorDashboard's "Forbruk" tile):

- **Claude**: 5-hour and weekly window. Tokens come from `agent_runs`. The runner parses Claude's `rate_limit_event`
  from the stream-json output and the orchestrator stores it in `llm_rate_limits`; between measurements the
  percentage is estimated from a weighted-token budget the dashboard calibrates from those measurements
  (`budget`/`calibrated_at`). Basis is `measured` (fresh), `estimate` or `none`.
- **Copilot**: monthly premium requests from GitHub's undocumented `copilot_internal/user` endpoint, called with
  `GitHub.AgentGitHubToken` (cached 5 minutes). Without an answer it shows the number of Copilot runs this month.

Providers disabled in `llm_providers` are omitted from `/api/usage` (their quota is not fetched); if all are
disabled the response is an empty array.

The weekly Claude meter and the Copilot monthly meter also show an even-pace marker (how much of the window has
passed) and a projection (`~N % by week end` / `~N % by month end`, hidden in the first 3 % of the window). The
5-hour meter also shows the marker (how far through the window the time has passed), but no projection text and no
pace-based colouring. When the window is estimated rather than measured, the marker may be off by up to an hour.

The panel has two views. The compact view is the default (`usage-compact`) and shows one row per meter: label (5h, Week,
Month), a bar in the provider's orb colour, the percent (`~` prefix for estimates) and `in <time>` to the reset. The bar and
percent turn amber or red when a threshold is hit. Clicking the compact list or the header button (`aria-expanded`)
switches to the full detailed view, and clicking the header again returns to compact. The state is not persisted, and
there is no auto-expand. The colours come from `js/providerColors.js`, which is shared with `ModelOrbs`.

"↻ Measure now" button (`data-testid="usage-measure"`, right of the title, visible in both views; only shown when logged in): measures on demand instead of waiting for the next run.

- Copilot is fetched live from GitHub, at most once per 30 s.
- Claude runs a tiny Haiku probe through aiagent → runner, which costs a little quota. The dashboard polls the probe
  every 2 s for at most 90 s, then reloads the meters. `Claude: busy, try later` means the runner was busy with other
  work and no probe ran; `Claude: measurement failed` means the probe failed (the error is in the tooltip);
  `Claude: no answer yet, try later` means it was still pending after 90 s.
- API: `POST /api/usage/measure` (starts a measurement, returns `claudeProbe`) and
  `GET /api/usage/measure/{id}` (probe status: `pending`, `running`, `done`, `busy`, `failed`).

`llm_rate_limits` is created by the `AgentTables` migration in aiteam-dbmigration; `llm_probe_requests` is created by
AgentTables 31.

### Auto-pause

`ProviderAutoPauseService` (configured by the `AutoPause` section, see [config README](../config/README.md))
pauses a provider when any of its own bars (Claude 5-hour/weekly, Copilot monthly) is >= `PauseAtPercent`.
Bars with basis `none` or unknown percent, and Copilot Unlimited, never trigger it.

- Running tasks finish; new tasks are not started.
- There is no automatic resume. The ▶ button in the Usage panel
  (`POST /api/llm-providers/{provider}/auto-resume`) resumes until the triggering bar resets; then checking resumes.
  When the bar has no known reset time, `ResumeFallbackHours` applies.
- The manual pause in the provider panel is separate (column `paused`) and is never changed by auto-pause.
- New `/api/usage` fields per provider: `paused`, `autoPaused`, `autoPauseReason`, `autoPauseResetsAt`.

## Speech to text

The New task bar has a microphone that uses the browser's Web Speech API (Chrome/Edge/Safari; no server setup).
Dictated text is appended to the description; Cmd/Ctrl+Shift+M starts and stops.

The recognition language is the team setting `Dashboard.SpeechLanguage` (`nb-NO` or `en-US`, default `nb-NO`), chosen in
the "Speech" section of the Config page. It falls back to the browser language if it cannot be loaded.

whisper.cpp support was removed (DFAI-696); the `WHISPER_SERVER_URL`, `WHISPER_LANG` and `Whisper__*` environment variables are no longer used and can be removed from deployment `.env` files.
