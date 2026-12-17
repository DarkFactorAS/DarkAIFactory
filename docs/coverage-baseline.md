# Coverage baseline

Date: 2026-12-17  
Commit: DFAI-631 workspace, built on `aiagent/parent/DFAI-624` (commit hash unavailable: workspace has no usable Git metadata)

Measured with `coverlet.runsettings` (.NET) and `npm run test:coverage` (JS). SQL code (repositories) and `Program.cs` are excluded. `shared` code is counted inside the AiAgent and aidashboard C# modules. JS coverage covers all files exercised by vitest (`*.test.jsx` and `*.test.js`). The former `node --test` unit tests (`*.test.mjs`) were ported to vitest in DFAI-639, so they are now included.

## Modules (baseline, before DFAI-639)

| Name | Coverable lines | Covered lines | Line % | Branch % |
|---|---:|---:|---:|---:|
| AiAgent | 3940 | 3002 | 76.2% | 67.4% |
| aidashboard C# | 3796 | 2559 | 67.4% | 60.7% |
| aiteam-dbmigration | 0 | 0 | n/a | n/a |
| aidashboard JS | 9164 | 5165 | 56.4% | 72.9% |
| **Combined total** | 16900 | 10726 | 63.5% | 67.3% |

## After (DFAI-639: aidashboard JS to 90%)

| Name | Coverable lines | Covered lines | Line % (before) | Line % (after) | Branch % (after) |
|---|---:|---:|---:|---:|---:|
| aidashboard JS | 9164 | 8546 | 56.4% | 93.3% | 88.4% |
| **Combined total** (other modules unchanged) | 16900 | 14107 | 63.5% | 83.5% | n/a |

This section is a separate after-result. All other tables in this document, including the Modules table and the aidashboard JS by-folder table, keep the original baseline ("before") values. The combined branch percentage was not recomputed.

## AiAgent by folder

| Name | Coverable lines | Covered lines | Line % | Branch % | Line % After |
|---|---:|---:|---:|---:|---:|
| Capabilities/Builder | 188 | 150 | 79.8% | 81.5% | |
| Capabilities/Jira | 82 | 43 | 52.4% | 43.8% | |
| Capabilities/Merge | 114 | 100 | 87.7% | 70.8% | 95.6% |
| Capabilities/Planning | 579 | 493 | 85.1% | 70.3% | |
| Capabilities/Review | 368 | 333 | 90.5% | 73.0% | 90.5% (already ≥90%) |
| Capabilities/ScrumMaster | 81 | 70 | 86.4% | 61.5% | |
| Core | 530 | 492 | 92.8% | 87.5% | |
| GitHub | 36 | 23 | 63.9% | 64.3% | |
| LanguageModel | 150 | 140 | 93.3% | 86.8% | |
| Metrics | 181 | 152 | 84.0% | 75.8% | |
| Providers | 33 | 8 | 24.2% | 0.0% | |
| Runner | 481 | 448 | 93.1% | 78.9% | |
| shared | 1117 | 550 | 49.2% | 39.2% | |

Note (DFAI-635): `AiAgent / Core` already has 92.8% line coverage in this baseline (at least 90%), so no tests or code changes were needed for it. After: 92.8% (unchanged).

## After DFAI-633 (Planning, Builder, Jira)

Line coverage of the three folders after the DFAI-633 tests (`JiraClientTests`, `BuilderCoverageTests`, `PlanningCoverageTests`). Branch coverage was not re-measured.

| Folder | Coverable lines | Covered lines (Before) | Line % (Before) | Covered lines (After) | Line % (After) |
|---|---:|---:|---:|---:|---:|
| Capabilities/Builder | 188 | 150 | 79.8% | 180 | 95.7% |
| Capabilities/Jira | 82 | 43 | 52.4% | 82 | 100.0% |
| Capabilities/Planning | 579 | 493 | 85.1% | 537 | 92.7% |

## aidashboard C# by folder

| Name | Coverable lines | Covered lines | Line % | Branch % |
|---|---:|---:|---:|---:|
| Controllers | 1973 | 1850 | 93.8% | 84.4% |
| Providers | 607 | 539 | 88.8% | 77.0% |
| shared | 1216 | 170 | 14.0% | 5.4% |

## aiteam-dbmigration by folder

| Name | Coverable lines | Covered lines | Line % | Branch % |
|---|---:|---:|---:|---:|
| (none) | 0 | 0 | n/a | n/a |

All source files of this module are excluded (Program.cs and Repository/*.cs are SQL/bootstrapping code), so nothing is coverable.

## aidashboard JS by folder

| Name | Coverable lines | Covered lines | Line % | Branch % |
|---|---:|---:|---:|---:|
| js (flat, no subfolders) | 9164 | 5165 | 56.4% | 72.9% |

## Folders below 90% line coverage (lowest first)

| Folder | Coverable lines | Covered lines | Line % | Branch % |
|---|---:|---:|---:|---:|
| aidashboard C# / shared | 1216 | 170 | 14.0% | 5.4% |
| AiAgent / Providers | 33 | 8 | 24.2% | 0.0% |
| AiAgent / shared | 1117 | 550 | 49.2% | 39.2% |
| AiAgent / Capabilities/Jira | 82 | 43 | 52.4% | 43.8% |
| AiAgent / GitHub | 36 | 23 | 63.9% | 64.3% |
| AiAgent / Capabilities/Builder | 188 | 150 | 79.8% | 81.5% |
| AiAgent / Metrics | 181 | 152 | 84.0% | 75.8% |
| AiAgent / Capabilities/Planning | 579 | 493 | 85.1% | 70.3% |
| AiAgent / Capabilities/ScrumMaster | 81 | 70 | 86.4% | 61.5% |
| AiAgent / Capabilities/Merge | 114 | 100 | 87.7% | 70.8% |
| aidashboard C# / Providers | 607 | 539 | 88.8% | 77.0% |

## After (DFAI-638: aidashboard Providers)

| Folder | Coverable lines | Covered lines | Line % (Before) | Line % (After) |
|---|---:|---:|---:|---:|
| aidashboard C# / Providers | 607 | 583 | 88.8% | 96.0% |

Added `JiraBoardClientTests` (fake HTTP handler for Jira, `AutoPauseOptions`). `Providers` is now above the 90% target and drops off the list above.
## DFAI-637: aidashboard Controllers

| Name | Before (line %) | After (line %) |
|---|---:|---:|
| aidashboard C# / Controllers | 93.8% | 93.8% |

`Controllers` already exceeds the 90% line-coverage target in the baseline, so DFAI-637 made no code or test changes. A re-run of `dotnet test aiteam/aidashboard/tests/aidashboard.Tests.csproj --settings aiteam/coverlet.runsettings --collect:"XPlat Code Coverage"` passed all 515 tests, and every file under `Controllers/` is at 89% or more (`SolvedByProject.cs` is the lowest at 89%; its folder total is above 90%).

The shared files compiled in as `Configuration/*` (`TaskStore.cs`, `JiraQuery.cs`, `WorkflowLabels.cs`) are SQL/Jira-bound code and remain below 90%. They are tracked in the shared-code tasks of DFAI-624, not here.

## After (DFAI-634)

| Folder | Line % before | Line % after (Coverable / Covered) |
|---|---:|---:|
| AiAgent / Capabilities/ScrumMaster | 86.4% | 100.0% (81 / 81) |

Added `ScrumMasterCoverageTests` (config factory, tracking URL parsing/validation, `GitHubMergeChecker` with a stub HTTP handler). No production code changed.

## After DFAI-636 (AiAgent Runner/GitHub/LanguageModel/Metrics/Providers)

Line coverage of the in-scope AiAgent folders (`Repositories/`, `Program.cs` and `AgentRunRepository.cs` excluded):

| Folder | Before Line % | After Covered / Coverable | After Line % |
|---|---:|---:|---:|
| GitHub | 63.9% | 36 / 36 | 100.0% |
| LanguageModel | 93.3% | 140 / 150 | 93.3% (unchanged) |
| Metrics | 84.0% | 177 / 181 | 97.8% |
| Providers | 24.2% | 33 / 33 | 100.0% |
| Runner | 93.1% | 448 / 481 | 93.1% (unchanged) |

New tests: `GitRunnerTests` (real local git, no remotes), `GitHubCoreEdgeTests`, `PlanningTaskTrackerTests`, `LlmRateLimitTests`.
