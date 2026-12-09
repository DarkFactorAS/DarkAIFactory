# DarkAIFactory – Agents, capabilities and skills

This file explains the .NET services in `aiteam/`: what each one does, which AI
tool it runs, and how "skills" relate to them. The earlier agents (aiworker,
aiclaudeworker, aireviewworker, aimanager/AITechLead and aijiramanager) have been
removed; `aiagent` replaces them.

---

## 1. The pipeline at a glance

```
 aidashboard ──(agent_tasks, step "Selected")──► aiagent
   ──► Planning (plan in agent_plans + flag aiagent-analyzed)
   ──► Builder (branch + PR, step "In Review")
   ──► Review (fixes unresolved PR review comments)
   ──► ScrumMaster (moves tasks between flow steps, e.g. In Review → Done when the PRs are merged)
   ··► Jira (optional one-way mirror of the tasks to Jira)
```

All services share one MariaDB database. `aiteam-dbmigration` creates and upgrades the
schema before any other service starts. Work is handed over through database
tables: tasks, their flow step (`task_flow_steps`) and flags (`task_flags`, the former Jira labels). Jira is
optional; without Jira settings everything works from the database.

| Service | Folder | Kind | Uses an LLM? | Writes code? |
| --- | --- | --- | --- | --- |
| aiagent | `aiteam/aiagent` | Orchestrator (polling) + sandbox runner (`aiagent-runner`) | Yes – Claude Code CLI in the runner | Yes (Builder, Review) |
| aidashboard | `aiteam/aidashboard` | ASP.NET Core + React web app | No | No |
| dbmigration | `aiteam/aiteam-dbmigration` | One-shot executable | No | No |
| shared | `aiteam/shared` | Source files compiled into aidashboard (settings, labels, repositories) | – | – |

See [aiteam/aiagent/README.md](aiteam/aiagent/README.md) for the capabilities
(ScrumMaster, Planning, Builder, Review, Jira), the task flow, configuration and the runner sandbox.

---

## 2. Supporting services

- **aidashboard:** ASP.NET Core API with a React/Tailwind frontend.
  - Reads the tasks from the database for the active AI tasks, the completed tasks
    and the solved-by-project statistics (AI vs. non-AI). When Jira is configured
    it also shows the open Jira issues (read-only) connected to the AI tasks, and
    can import a Jira issue as an AI task or connect it to an existing one.
  - Creates and edits tasks, moves them between flow steps, sets flags, adds
    comments and edits the flow steps and flags (Flow page). The dashboard is
    read-only without a login: reads (GET) are public, while every write
    requires a logged-in DarkFactor account (login via the account server, DFAI-214).
- **dbmigration:** creates and upgrades all tables (`manager_projects`,
  `settings`, `workflow_labels`, `agent_tasks`, `agent_*`, …) and seeds the
  default settings and labels. Other services do not create tables.

---

## 3. Skills

There is no skill concept in the .NET code. Behaviour is defined by C# logic,
prompts and the CLI permission flags of the runner.

Repository skills (`.agents/skills`, Git submodule) are meant for interactive
coding assistants (Claude Code, Copilot, etc.). The .NET services do not load
them directly, but the Builder clones the target repository with submodules and
its prompt tells the LLM to follow `AGENTS.md` and the Markdown workflow rules,
so skills referenced there are read as ordinary instructions.
