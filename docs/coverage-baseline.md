# Coverage baseline

Date: 2026-12-17  
Commit: DFAI-631 workspace, built on `aiagent/parent/DFAI-624` (commit hash unavailable: workspace has no usable Git metadata)

Measured with `coverlet.runsettings` (.NET) and `npm run test:coverage` (JS). SQL code (repositories) and `Program.cs` are excluded. `shared` code is counted inside the AiAgent and aidashboard C# modules. JS coverage only covers files exercised by the vitest component tests (`*.test.jsx`); the `node --test` unit tests are not included.

## Modules

| Name | Coverable lines | Covered lines | Line % | Branch % |
|---|---:|---:|---:|---:|
| AiAgent | 3940 | 3002 | 76.2% | 67.4% |
| aidashboard C# | 3796 | 2559 | 67.4% | 60.7% |
| aiteam-dbmigration | 0 | 0 | n/a | n/a |
| aidashboard JS | 9164 | 5165 | 56.4% | 72.9% |
| **Combined total** | 16900 | 10726 | 63.5% | 67.3% |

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
| aidashboard JS / js (flat, no subfolders) | 9164 | 5165 | 56.4% | 72.9% |
| AiAgent / GitHub | 36 | 23 | 63.9% | 64.3% |
| AiAgent / Capabilities/Builder | 188 | 150 | 79.8% | 81.5% |
| AiAgent / Metrics | 181 | 152 | 84.0% | 75.8% |
| AiAgent / Capabilities/Planning | 579 | 493 | 85.1% | 70.3% |
| AiAgent / Capabilities/ScrumMaster | 81 | 70 | 86.4% | 61.5% |
| AiAgent / Capabilities/Merge | 114 | 100 | 87.7% | 70.8% |
| aidashboard C# / Providers | 607 | 539 | 88.8% | 77.0% |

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
