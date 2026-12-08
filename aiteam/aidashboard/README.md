# aidashboard

ASP.NET Core web project serving a React + Tailwind (Vite) dashboard shell with a
header titled "DarkAIFactory - <team name>" (default team name "AI Team workflow", see Team name below; the earlier
"DarkAIFactoy" typo from DFAI-30 was fixed in DFAI-49), centred. It also exposes `GET /api/health`,
`GET /api/tasks/active-ai`, and `GET /api/stats/solved-by-project`, which
returns `[{"project": "DFAI", "solvedCount": 3, "aiCount": 1, "nonAiCount": 2}]`
counting Jira issues in the Done status category per project (limited to the projects builders pick up: `agent_projects` of enabled, non-deleted agents with the Builder capability, joined to `manager_projects`; all `manager_projects` when no agents are defined), split into `aiCount` (issues carrying a configured AI workflow pickup or analyzed label) and `nonAiCount` (the remaining issues, without an AI label). The endpoint returns 502 with a generic error if Jira fails or its base URL is missing/invalid;
credentials are never logged.

`GET /api/tasks/active-ai` returns at most 5 Jira issues (`key`, `summary`,
`status`, `description`, `labels`) in the configured project. Labels are not used as a filter;
the only filter is the configured active statuses (`Dashboard.ActiveStatuses`, set through the
cogwheel; an empty list means every non-Done status). Ordering is most recently
updated first, ties broken by key.
The dashboard's "Top 5 AI tasks" panel polls this endpoint every 30 seconds
(background refreshes keep the current list; a failed poll keeps the last list
and shows the error).
Jira failures return 502. Tests: `dotnet test aiteam/aidashboard/tests/aidashboard.Tests.csproj`.

The frontend sources live in `aiteam/aidashboard` (`package.json`,
`vite.config.js`, `index.html`) with the JavaScript/JSX sources in `js/`
(`main.jsx`, `App.jsx`, `TaskEditor.jsx` (New task form in the centre; pending tasks listed at the top of the Top 5 AI tasks panel), `AddTextPanel.jsx`, `useApiData.js`) and the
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

On startup, the app loads all shared Jira/GitHub values and its own
`GitHub.GitHubRepositoryToken` row through the same loader as both agents.
Missing rows fail startup.
Settings are available server-side via DI, never returned by the blank page.
The app makes read-only Jira calls for `/api/tasks/active-ai` and
`/api/stats/solved-by-project`, plus writes: `POST /api/tasks/{key}/approve` (see below), `PUT /api/tasks/{key}` (see below) and `POST /api/tasks/{key}/comments` (`text`) appends the text
as a new Jira comment on that issue (the comment endpoint never changes the description; 400 on invalid input,
502 if Jira fails or times out); its GitHub token can remain empty.
Like every write endpoint, comment submissions require a logged-in session (see [Login](#login)).
Only issues currently returned by the active AI task list in the configured
Jira projects are authorized (403 otherwise).
`GET /api/tasks/{key}/comments` (public, like the card description) returns the 3 newest Jira comments of an
active issue as `[{ author, created, body }]`, newest first, with the body converted to plain text (400 invalid key,
403 not active, 502 on Jira failure). Each "Top 5 AI tasks" card has a **Comments** button
(`ai-task-history-button`) that loads and toggles these comments (`ai-task-history`); "No comments" is shown when empty.
`PUT /api/tasks/{key}` (login required, body `{ summary, description }`) overwrites the Jira summary and description of an
active issue (the same authorization as comments) and returns `200 { key }`; it changes nothing else (no comment, labels or
status). 400 for an invalid key or input (summary required, trimmed, one line, at most 255 characters; description optional, at most
32767 characters), 403 when the issue is not active, 502 with a generic message when Jira fails or times out. The description is sent
as plain text (one ADF paragraph per line), so rich Jira formatting (lists, code blocks, links, headings) is lost on save; the
form says so. Each card has an **Edit** button (`ai-task-edit-button`) at the top right, styled like the pending-task Edit button, shown only when logged in and the task has the failure label (`aiagent-failed`) or `aiagent-needs-clarification`; it opens a
form (`ai-task-edit-form`) with the title and description, and Save closes it and reloads the list.
Manual check (edit): log in, click Edit on an active task, change the title and description, save, confirm in Jira and
that the card refreshes; check the validation errors (empty or too long title), logged out (no button), and the light and dark themes.
Manual check: add comments to an active issue, click Comments and see the latest 3 newest first; an issue
without comments shows "No comments"; it works logged out; check the light and dark themes.
`POST /api/tasks/{key}/approve` (login required) adds the approved label (`workflow_labels[aiagent, ApprovedLabel]`,
default `aiagent-approved`) to an active issue that has the approval label (`ApprovalLabel`, default
`aiagent-awaiting-approval`) so the agent continues; it changes only the labels field and the agent removes both labels.
400 invalid key, 403 issue not active, 409 no approval label, 502 Jira failure; 200 without a Jira call if already approved.
Any logged-in user may approve. The "Top 5 AI tasks" cards show an **Approve** button for logged-in users when the issue has
the approval label and not the approved label.
Manual check: add `aiagent-awaiting-approval` to an active issue; logged in, the button appears within one 30 s poll;
click it: the issue gets `aiagent-approved` and, after the agent runs, both labels are removed. Logged out: no button.
Check light and dark themes. Tip: add `aiagent-awaiting-approval` to the card badge labels to see it on the card.
`POST /api/tasks/{key}/merge` (login required) requests the merge of a ready pull request by adding the merge-requested label
(`workflow_labels[aiagent, MergeRequestedLabel]`, default `aiagent-merge-requested`) to an active issue that has the
`aiagent-ready-to-merge` label (also set by the Review capability on reviewer approval, "Approval recommended") and not the `aiagent-failed` label (`FailureLabel`). 400 invalid key, 403 issue not active,
409 not ready to merge or failed, 502 Jira failure (generic error); 200 without a Jira call if the label is already present.
The dashboard never calls GitHub. The "Top 5 AI tasks" cards show a **Merge** button for logged-in users when the issue has the
ready-to-merge label and neither the merge-requested nor the failed label; after the click (or when the label is present) the
card shows "Merge requested". A 401 opens the login form as for Approve.
Manual check: add `aiagent-ready-to-merge` to an active issue; logged in, the Merge button appears within one 30 s poll; click it:
the issue gets `aiagent-merge-requested` and the card shows "Merge requested". Logged out: no button. Adding `aiagent-failed`
hides it. Check light and dark themes.
`POST /api/tasks/{key}/retry` (login required) clears **all** labels on an active issue that has the `aiagent-failed` label
(`workflow_labels[aiagent, FailureLabel]`) by setting the Jira `labels` field to an empty array; this also removes non-AI labels
and any `aiagent-pr-tracking-pending` label. After the labels are cleared it also adds a Jira comment saying the next attempt
starts on a fresh branch created from the parent branch (or the default branch); if only the comment fails the response is still 200
with `commentAdded: false`. 400 invalid key, 403 issue not active, 409 issue has no failure label, 502 Jira
failure (generic error). The "Active AI tasks" cards show a red **Retry** button for logged-in users when the issue has the failure label.
Manual check: logged in, add `aiagent-failed` to an active issue; the red Retry button appears; click it: all labels are removed
in Jira, the issue has a new comment saying the next attempt starts on a fresh branch from the parent branch, and the card refreshes without the button. Logged out: no button. Check light and dark themes.
`POST /api/tasks/{key}/wontfix` (login required) closes an active issue (failed or not): it adds the Jira label
`aiagent-wontfix` (existing labels are kept), then transitions the issue to the configured Done status (`JiraDoneStatus`, default `Done`),
then adds a best-effort comment (if only the comment fails the response is still 200 with `commentAdded: false`). 400 invalid key,
403 issue not active, 502 Jira failure (generic error; the call can be repeated). The cards show a green
**Wont Fix** button for logged-in users, hidden while an agent is actively working on that issue (Retry and Close still only appear on failed issues).
Manual check: logged in, the green Wont Fix button appears on every active card except those where an agent is actively working (Retry and Close only with `aiagent-failed`);
on a failed card whose agent is working, Wont Fix is hidden even though Retry and Close are shown; once the agent is no longer working the button appears again. Click Wont Fix: the issue gets
`aiagent-wontfix`, moves to Done and leaves the card list. Logged out: no button. Check light and dark themes. aiagent only picks up non-Done issues.
`POST /api/tasks/{key}/close` (login required) moves an active issue that has the `aiagent-failed` label to the configured Done status
(`JiraDoneStatus`, default `Done`) without adding the `aiagent-wontfix` label (existing labels are kept), then adds a best-effort comment
"Closed from the AI Dashboard." (if only the comment fails the response is still 200 with `commentAdded: false`). 400 invalid key,
403 issue not active, 409 issue has no failure label, 502 Jira failure (generic error). The cards show a gray **Close** button next to Wont Fix.
Manual check: logged in, add `aiagent-failed` to an active issue; Retry, Wont Fix and Close appear; click Close: the issue moves to Done
without `aiagent-wontfix`, gets the comment and leaves the card list. Logged out: no button. Check light and dark themes.

`POST /api/tasks/{key}/start` (login required) moves an active issue whose status is `Backlog` (case-insensitive) to the configured
`JiraStatusName` (default `Selected for Development`). 200 `{ key }`, 400 invalid key, 403 issue not active, 409 issue not in Backlog
(also covers double clicks and stale cards), 502 Jira failure (generic error). Cards in Backlog show a blue **Start** button
(`ai-task-start-button`) for logged-in users; the list reloads after the click. Backlog cards only appear when the status filter lets
Backlog through (an empty list shows every non-Done status).
Manual check: logged in, put an issue in Backlog, click Start within one 30 s poll and confirm the issue moves to "Selected for Development"
in Jira. Logged out: no button. Check light and dark themes.

`GET /api/tasks/config` also returns `approvalLabel`, `approvedLabel`, `mergeRequestedLabel`, `readyToMergeLabel` and `needsCloserLookLabel` (`aiagent-needs-closer-look`, set by the Review capability while any PR comment says "Needs a closer look"; the Merge button then shows a ⚠ "PR stated: Needs a closer look" warning but stays enabled), and returns the non-secret `projectKeys` from the `manager_projects` table and `projectKey` (the first one) used as the default by task creation.
The New task form has a project selector fed by `projectKeys`, defaulting to the first key; with only one project it shows the key as read-only text instead. The chosen project is shown as a badge in the pending task list (top of the Top 5 AI tasks panel) and cannot be changed when editing. `POST`/`PUT /api/agent-tasks` reject a `projectKey` that is not in `manager_projects` (400).
AI labels: `GET /api/settings/ai-labels` returns `{ labels }`; `PUT /api/settings/ai-labels` (`labels`, login
required, 401 otherwise) validates (max 20 labels, 1-255 chars, no whitespace or commas; 400 otherwise), writes
only `settings[aidashboard, Dashboard.AiLabels]` and updates the running app immediately, no restart needed. An empty
list means: use the workflow pickup/analyzed labels. The "Edit AI labels" button in the "Tasks solved per project"
panel on the Analytics page uses it and redraws the graph.

Active statuses: `GET /api/settings/active-statuses` returns `{ statuses }`; `PUT /api/settings/active-statuses`
(`statuses`, login required, 401 otherwise) validates (max 20 statuses, 1-255 chars, no commas; spaces
are allowed; 400 otherwise), writes only `settings[aidashboard, Dashboard.ActiveStatuses]` and updates the running app
immediately. An empty list means: show every non-Done status. The cogwheel button in the "Top 5 AI tasks" header
opens the editor and reloads the panel after saving.

Card labels: `GET /api/settings/card-labels` returns `{ labels }`; `PUT /api/settings/card-labels` (`labels`,
login required, 401 otherwise) validates like the AI labels (max 20, 1-255 chars, no whitespace or commas; 400
otherwise), writes only `settings[aidashboard, Dashboard.CardLabels]` and updates the running app immediately.
The same cogwheel editor has a "Labels to show on cards" field. An empty list means the defaults below.

Team name (DFAI-251): `GET /api/settings/team-name` (public) returns `{ teamName }`; `PUT /api/settings/team-name`
(`teamName`, login required, 401 otherwise) trims the value and accepts 0-100 characters without control
characters (400 with a generic error otherwise), writes only `settings[aidashboard, Dashboard.TeamName]` and updates
the running app immediately (500 with a generic error if saving fails). The cogwheel at the top right of the header
(`data-testid="settings-button"`) opens the settings overlay (`js/SettingsOverlay.jsx`, a modal `<dialog>`; close with
the × button, Cancel/Close, Escape or a click on the backdrop). The name replaces "AI Team workflow" in the header,
the browser tab title and the login page heading, without a reload (`js/useTeamName.jsx`); an empty name restores the
default. It is always rendered as text. Logged out the overlay shows the name read-only. Requires dbmigration
`AgentTables` 18 (`ck_settings_scope`) to run before the new app is deployed.

Projects (DFAI-252): the settings overlay has a "Projects" section (`js/ProjectsEditor.jsx`) that lists, adds, edits and
removes `manager_projects` rows. `GET /api/settings/projects` (public) returns `[{ id, jiraProjectKey, targetRepositoryUrl }]`;
`POST /api/settings/projects`, `PUT /api/settings/projects/{id}` and `DELETE /api/settings/projects/{id}` need a login (401
otherwise). The key is trimmed and uppercased and must match `^[A-Z][A-Z0-9_]{0,254}$`; the URL must be an absolute
`https://` URL without user-info, at most 2048 characters (400 otherwise). A duplicate key returns 409. Removing a project is
refused with 409 while `agent_projects`, `manager_plans` or `agent_plans` rows reference it, and renaming the key is refused
with 409 while `agent_projects` rows use the old key (changing only the URL is always allowed). 404 for an unknown id. No
restart is needed: aiagent reloads the table every polling cycle and the New task selector refreshes after a change.
Manual check: logged out the list is read-only; logged in, add a project and see it in the New task selector and the agent
editor, edit its URL, try removing a project an agent uses (409 message in the alert), remove an unused one.

Manual check (team name): logged out, the cogwheel opens the overlay with a read-only name and Log in; logged in, save
`Alpha` and the header and tab show "DarkAIFactory - Alpha" without a reload, also after a reload; an empty name
restores "AI Team workflow"; 101 characters shows an error; check light and dark themes.

Manual check (cogwheel): open the cogwheel, save `In Progress` and the list narrows without a reload;
an empty value restores all non-Done statuses; saving with an expired session opens the login page; the list survives a reload.
See the configuration guide for migrating existing credentials into the database.

Task API (table `agent_tasks`, created only by dbmigration): `GET /api/agent-tasks[?status=]`,
`GET /api/agent-tasks/{id}`, `POST /api/agent-tasks` (`projectKey`, `title`, `description`;
created as `New`) and `PUT /api/agent-tasks/{id}` (also `status` New/Created/Failed and
optional `jiraKey`). Invalid input returns 400, unknown ids 404.
The dashboard editor instead uses `PATCH /api/agent-tasks/{id}` (`title`, `description`),
which atomically edits only tasks still in `New` status, preserves workflow fields,
and returns 409 if the task has progressed.

Dashboard columns (DFAI-263): on `lg` screens the grid is `minmax(20rem,1fr) 2fr minmax(20rem,1fr)`, so the agents column and the Top 5 AI tasks column both autosize (at least 20rem, no fixed width).

Agent slots UI (`js/AgentSlots.jsx`, `js/AgentEditor.jsx`, `js/agentApi.js`) sits in the left column (stacked vertically, one agent per row) and
uses `/api/agents` plus the read-only
`GET /api/agents/projects` (sorted `jira_project_key` values) and `GET /api/agents/models` (the `llm_models`
rows: `llmProvider`, `name`, `model`, `isDefault`). The editor's Model dropdown lists the models of the selected
provider; the default row is selected for agents without a model and is saved as `llmModel: null`. Create and
update reject a model not listed for the provider, except the agent's current model. It polls every 30 s (the aiAgent default poll
interval). A card shows Disabled when not enabled (the card has no Enabled checkbox; enable or disable an agent via Edit -> Enabled -> Save), otherwise Offline when there is no status or the heartbeat is
older than 90 s (3 polls), else Idle / the Jira key (or Running without a key) / Error. Idle shows no badge. The capability chips sit in the header row next to the agent name, before the badge. The Disabled badge is yellow and the Offline badge is red; the other statuses keep the neutral badge. While Running (and not Offline) — i.e. only while the capability holds an issue claim and is working on it, not merely triggered or polling — the capability chip matching `status.currentCapability` is highlighted (added if not enabled), the Jira key badge of that working card gets the same blue highlight, and the whole card gets a highlighted blue border (`data-working="true"`); Disabled, Offline, Idle and Error cards keep the normal border. `heartbeatAt` is treated as UTC (the heartbeat
writer must store UTC); "now" comes from the response `Date` header.

Model status orbs (`js/ModelOrbs.jsx`, `js/Orb.jsx`, DFAI-246) sit in the centre column directly above the New task
form (pending tasks are listed at the top of the Top 5 AI tasks panel instead, DFAI-258) and are visible logged in or not. They port the Claude/Codex particle orbs from ThorDashboard and show one orb
per LLM provider (Claude, Copilot), driven by the agents in `/api/agents` (polled every 30 s): working (faster,
brighter; `(n)` when several agents run) when an agent with that `llmProvider` is Running, error (red) when an online
agent reports an error/failed state, waiting (amber) for another non-idle state, idle when at least one agent is
enabled and online, otherwise offline (grey). "Pause motion" (stored in localStorage `aidashboard.pauseMotion`) and
`prefers-reduced-motion` draw a single still frame.
The agent editor (edit via Edit, create via `+`) opens as a centred modal overlay (native `<dialog>`) above a dimmed
backdrop instead of below the agent list. Close it with the × button, a backdrop click, Escape or Cancel; all discard
unsaved input. Save and Delete close it too, and the 30 s poll does not reset it.
There is no frontend test runner; API tests are in `tests/AgentEndpointsTests.cs`.

Review comment counter (DFAI-270): when a Top 5 AI tasks card is in the configured In Review status
(`Jira.JiraInReviewStatus`, case-insensitive), its status badge shows `solved/total`, e.g. "In Review 2/5". The counts are read
from the `agent_review_attempts` rows (solved = `status = 'Resolved'`) of all `agent_pull_requests` of the issue; nothing is shown
when there are no tracked comments or the lookup fails. `/api/tasks/active-ai` returns them as `reviewResolved`/`reviewTotal`.

Top 5 AI tasks cards get a highlighted blue border (same as working agent cards) while an
enabled agent with a fresh heartbeat is Running on that issue in the Planning, Builder or Review
capability (agents are polled every 30 seconds).

Top 5 AI tasks cards show a yellow badge (text = label name) next to the status for each configured
Jira label (`Dashboard.CardLabels`; default `ai-approved`, `aiagent-needs-clarification` and
`aiagent-ready-to-merge` when empty) that is on the issue (exact match,
`data-testid="ai-task-label-badge"`). The Review capability adds the `aiagent-ready-to-merge` label only after the
pull request has at least one review comment and all review threads are resolved, or when the reviewer's latest
review after the last non-merge commit contains the approval phrase ("Approval recommended", configurable via
`ApprovalPhrase`) and nothing is unresolved or failed. It removes the label when
unresolved or failed review work remains, and while the agent is fixing review comments.
Manual check: add `ai-approved` to an active AI issue in Jira and confirm the yellow badge appears within one
30-second poll and disappears when removed; repeat with `aiagent-needs-clarification` and
`aiagent-ready-to-merge`; check light and dark themes.

The Agents heading has an `Edit` toggle button (`data-testid="agent-edit-toggle"`, `aria-pressed`) shown only when logged in. It is off by default and not persisted (it resets on logout); the per-card Edit buttons appear only while it is on. The `+` Add agent tile, like the per-card Edit buttons, only appears while the toggle is on.

Manual check: cards appear above the task editor; the Edit buttons on cards and the `+` tile only appear after turning the toggle on; create via `+` (the form opens as a modal overlay; close with ×, backdrop, Escape or Cancel); edit (also a modal overlay); toggle enable/disable; delete is only available
in the edit form (Edit → Delete → inline Confirm/Cancel) and is not shown on cards or in the create form; status changes within one poll after updating `agent_status`; Offline after a stale
heartbeat; setting `agent_status.state` to Running with a fresh heartbeat highlights the card border within one poll, while a stale heartbeat or disabling the agent removes it.

Error icons (DFAI-268): `GET /api/agents` adds `status.lastError { at, capability, issueKey, message }` (null when there is
none or it is older than 24 hours; the message is the cleaned first line, at most 300 characters). aiagent writes it to
`agent_status.last_error_*` when a capability throws or a unit of work ends as failed, and clears it when the same
capability later runs without failure. The red `ErrorIcon` (`js/ErrorIcon.jsx`, `data-testid="error-icon"`, tooltip on
hover and keyboard focus, text only) appears (1) next to the state text on the Claude/Copilot orb when an enabled, online
agent of that provider has a `lastError` or the orb state is error (the tooltip lists the agents), (2) in the header of
that agent's card, and (3) on the Top 5 AI task card whose key equals `lastError.issueKey` (the tooltip names the
agent). Disabled or offline agents show no icon. Requires dbmigration `AgentTables` 19 before aiagent and the dashboard
are deployed.
Manual check: set `agent_status.last_error_at = UTC_TIMESTAMP()` plus `last_error_capability`, `last_error_issue_key`
(an active issue) and `last_error_message` for a Claude agent; within one 30-second poll the icon appears on the Claude
orb, the agent card and the task card, with agent, time, capability, issue and message in the tooltips. Repeat with a
Copilot agent. Set the columns to NULL, or `last_error_at` to more than 24 hours ago, and the icons disappear; disabling
the agent hides them too. Check keyboard focus on the icon, the logged-out view and the light and dark themes.

## HTTPS

Outside Development, Kestrel listens with TLS only, on port 8080 (`Https:Port` to change it), so
the Docker container and the production deploy (`--publish <port>:8080`) are reached at
`https://<host>:<port>`. A plain `http://` request to that port gets a 307 redirect to the same
host, port and path over `https://` (`Providers/PlainHttpRedirect.cs`), so Docker Desktop's port
link, which always opens `http://`, lands on the HTTPS dashboard. `aiteam/docker-compose.yml`
sets `Https__Port: 443` and publishes it as 8281 (`https://localhost:8281`). The certificate comes from
`Kestrel:Certificates:Default` (for example the environment variables
`Kestrel__Certificates__Default__Path` and `Kestrel__Certificates__Default__Password` with a
mounted `.pfx`). Without one, the app generates a self-signed certificate at startup
(`Providers/DashboardHttps.cs`): traffic is encrypted, but browsers show a certificate warning
that has to be accepted once per start. Development (`dotnet run`, VS Code launch) keeps plain
HTTP on `ASPNETCORE_URLS` behind the Vite dev proxy.

## Login

The dashboard is public and read-only; making changes requires a DarkFactor account (DFAI-214). Login uses the same account
server and `DarkFactor.AccountClient.Lib` client as DFWeb and GameServer: the password is
encrypted with `DFCrypt.EncryptInput` and checked with `IAccountClient.LoginAccount`. Any account
the account server accepts may sign in. Configure the account server in the `AccountServer`
section of the appsettings (see [App configuration](../config/README.md)).

- `POST /api/auth/login` (`username`, `password`, optional `rememberMe`) returns `{ username }` and sets the
  `aidashboard_auth` session cookie (HttpOnly, `SameSite=Strict`, Secure outside Development; 12 hours,
  sliding). `rememberMe: true` makes it a 7-day sliding cookie; unchecked or missing keeps the 12-hour one. Login is accepted only when ASP.NET Core sees HTTPS outside Development (this app does not
  process forwarded-protocol headers), so the app serves HTTPS itself there; see [HTTPS](#https). 400 for missing input or an
  insecure request, 401 `Invalid username or password.` (same text for unknown user
  and wrong password), 502 if the account server fails, 503 if `AccountServer.Endpoint` is not set.
- `GET /api/auth/me` returns `{ username }`, or 401 when not logged in.
- `POST /api/auth/logout` ends the session (204).

Without a session every read (`GET`/`HEAD`) works, and every write (`POST`, `PUT`, `PATCH`,
`DELETE`) returns 401 (no redirect); `/api/auth/me` also needs a session. This is the fallback
authorization policy in `Providers/DashboardAuthentication.cs`, so new write endpoints are protected by
default.

The page checks `/api/auth/me`. Without a session it shows the dashboard read-only: the header shows
the cogwheel only (the "Read-only" status and the Log in button are in the settings overlay), and the editing controls are hidden
(the New task form, task and agent Edit buttons, the Top 5 task Edit button, Add agent, the statuses cogwheel, Edit AI labels, and
adding text to a Top 5 task). Log in opens the sign-in form (`js/LoginPage.jsx`); Back to dashboard
returns without logging in. Logged in, the settings overlay shows the user and a Log out button. A write that
returns 401 (for example an expired session) switches to read-only and opens the sign-in form with a
"session has expired" note (`js/auth.jsx`). The password and the account token are never stored or logged.
The earlier shared write token (`Dashboard__WriteToken`, `dashboard_write_token` cookie) was removed.

Session cookies are protected with ASP.NET Core Data Protection keys kept in the container, so a
restart or redeploy signs everyone out, including remembered 7-day logins.

Manual check: open the dashboard logged out and see all panels with data, the cogwheel in the
header, and no editing controls; the cogwheel shows "Read-only" and Log in, and Log in opens the form, Back to dashboard returns; a wrong password
shows the error and clears the password field; a valid account returns to the dashboard with the editing controls and the user
name and Log out in the settings overlay; reload keeps the session; Log out returns to read-only, and a
`POST /api/agent-tasks` then returns 401; with "Remember me for 7 days" checked the cookie expires in about 7 days, unchecked about 12 hours; check light and dark themes. With two or more `manager_projects` rows the New task form lists every project and preselects the last chosen one (kept across reloads and server restarts; the default is used when the stored key is missing or unknown); creating a task in the second shows that key as the badge and stores it as `project_key`; with one project no dropdown appears and the key is shown as text.

The connection is read from the standard DarkFactor `AppSettings` configuration (`DatabaseConnection`).
`DarkFactor.Common.Lib` is published to the private `DarkFactor` NuGet feed, which must be configured
for restore to succeed.

The list of tasks not yet sent to Jira (`status=New`), shown at the top of the Top 5 AI tasks panel, refreshes every
30 seconds, so tasks created in Jira disappear without a page reload; an open edit form keeps its input across refreshes.

## AI vs non-AI details

On the Analytics page, in the "Tasks solved per project" panel, the "AI vs non-AI per project" list and bar chart are collapsed by
default. The chevron toggle next to the heading expands and collapses them; the state is not persisted.

## New task collapse

The New task section in the centre column has a chevron toggle next to its heading that shows or hides the create-task
form, which frees up space. It is expanded by default. Hiding only hides the body, so a half-typed title, description or
project choice is kept until the page is reloaded. The collapsed state is remembered per browser in localStorage
(`aidashboard.newTaskCollapsed`) and is never sent to the server. The toggle works logged out too, where it hides the
login hint. Manual check: click the chevron (or focus it and press Enter or Space) to hide the form and click again to
show it with the typed input intact; `aria-expanded` changes with each click; reload the page and confirm the state is
kept; check the light and dark themes.

## Theme

The last project chosen in the New task form is remembered as a preference in the browser's localStorage (`aidashboard.projectKey`); the preference itself is not synced to the server, but the selected project key is sent to the server as part of the request body when a task is created.

The header has a Theme selector (System, Light, Dark). System, the default, follows the OS/browser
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
wall-clock time and cost for the selected range. A single All / 7d toggle (`data-testid="agent-metrics-range-toggle"`)
sits in the Agents header next to the Edit button and applies to every agent card. It is visible to all users
(including anonymous ones), defaults to All, is not persisted and resets on reload. An info icon after the ok text shows, on hover or focus, the tokens
(input/output/total), tool calls, averages and LLM vs wall-clock time. Metrics refresh on the 30 s agent poll.
The JS bundle is built with `npm install && npm run build` in `aiteam/aidashboard` (output `dist`, git-ignored).

## Completed tasks

`GET /api/tasks/completed` (public read, no login) returns the most recently completed Jira issues that AI agents
touched: `[{"key", "summary", "completedAt", "costUsd", "aiDurationMs", "wallClockMs", "agents": [...], "wontFix"}]`.
A red "Wont Fix" label is shown right after the Jira key when the issue carries the `aiagent-wontfix` label (`wontFix: true`).
Optional query parameter `range`: `last24Hours` (default) or `last7Days`; any other value (including the former `allTime`) returns 400.
The section header has its own "24h" / "7d" toggle (local state, not persisted, default "24h"); it is independent of
the "All" / "7d" toggle of the Agents box.
The header shows the count of listed tasks for the selected range, e.g. "Completed tasks (3)" (`data-testid="completed-tasks-count"`); it is hidden while loading or on error.
The "Completed tasks" section sits directly below the New task form and refreshes on the 30 s poll.
Each row shows the Jira key followed by the issue title, trimmed and capped at 20 characters with "..." appended when
it was cut (`truncateTitle` in `js/CompletedTasks.jsx`); the full title stays in the tooltip.

Selection and field semantics:

- A completed issue is one in the Done status category (`statusCategory = Done`) of the builder projects (the same
  project set as "Tasks solved per project"). Only issues with at least one `agent_runs` row are listed, so
  human-only tasks are left out.
- Jira is queried for the 50 newest Done issues (`ORDER BY resolutiondate DESC, updated DESC`) inside the window:
  `resolutiondate >= -24h` for `last24Hours`, `resolutiondate >= -7d` for `last7Days` (server constants; issues without
  a resolution date fall back to `updated`). Candidates older than the window (24 hours / 7 days before UTC now) are
  also dropped, and every remaining issue with runs is returned (up to the 50 candidates), newest first.
  `completedAt` is the resolution date (updated date when missing).
- `costUsd` is the sum of `agent_runs.cost_usd` over every run of the issue, across all capabilities. A value no run
  reported is `null` (shown as "N/A", never $0); when only some runs reported a cost the partial sum is returned.
- `aiDurationMs` is the sum of `agent_runs.llm_duration_ms` (shown as h/m/s, "N/A" when null). `wallClockMs` is the
  sum of `finished_at - started_at` over finished runs; it is shown only in the row's tooltip.
- `agents` are the distinct `agent_definitions.name` values of the runs, sorted ordinally. Soft-deleted agents are
  included because they still touched the task.
- Jira failures return 502 and database failures 500, both with a generic message; credentials and exception
  messages are never returned or logged.
- No schema change: it is a read-only query on `agent_runs`, which has no index on `issue_key`. That is acceptable for
  the small set of keys queried; an index would need its own dbmigration task.

Code: `Controllers/CompletedTasks.cs` (Jira client and endpoint), `Repositories/CompletedTaskRepository.cs`,
`js/CompletedTasks.jsx`. Tests: `tests/CompletedTasksTests.cs`.

Manual check (after `npm install && npm run build` and starting the dashboard):

1. Complete an issue that an agent worked on: it appears at the top of "Completed tasks" within 30 s with its cost,
   AI time and agent names; hovering the key shows the summary, hovering the cost/time block shows the wall-clock time.
2. A Done issue worked on only by a Copilot agent (no cost reported) shows "Cost: N/A".
3. Check the section in the light and dark themes (Theme selector in the header): text, dividers and card background
   remain readable in both.

## Left menu (DFAI-284)

`js/SideMenu.jsx` adds a hardcoded left menu (Setup, Agents, Rules, Analytics) with a toggle between collapsed (icons only)
and expanded (icon + text). The state is stored in `localStorage` (`aidashboard.sideMenuExpanded`, default collapsed) and
the menu is always collapsed below the `lg` breakpoint. Selecting Setup or Agents shows a blank placeholder page in place of the
dashboard; Analytics (DFAI-287) shows the "Tasks solved per project" panel (pie chart, collapsible AI vs non-AI bar chart
and, when logged in, "Edit AI labels"), fetched when the page opens; selecting it again or clicking the dashboard title returns to the dashboard.

Manual check: toggle the menu, click each entry, and check the light and dark themes.
Manual check (DFAI-287): Analytics shows both charts, "Edit AI labels" only when logged in; the header has no
bar-chart button or overlay; Setup and Agents stay blank; the title returns to the dashboard.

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

Manual check: open Rules: every section is collapsed and shows its rule count; expand and collapse one (also with the
keyboard); logged out it is read-only (no buttons), logged in it is editable; add a rule with an invalid key (error), a duplicate
key (conflict message) and a valid one; edit a rule to multiple lines; turn a rule off and on with its switch (dimmed, header count changes) and disable a ruleset; delete a rule;
drag a rule up and down (blue drop line, numbers become 10, 20, 30, ...) and use the ↑/↓ buttons; check the light and dark themes. Expand a built-in ruleset: it shows coloured kind badges and explanations and has no edit
controls.

## Logging

The dashboard logs to the console and, via `LogToMySQL(DFLogLevel.INFO)` in `Program.cs`, to the `logtable` table
created by aiteam-dbmigration. Manual check: start the dashboard against a migrated database and confirm that
`SELECT * FROM logtable` returns rows (for example the startup line "Connecting to database").
