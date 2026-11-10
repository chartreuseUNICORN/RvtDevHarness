# Graph Report - RvtDevHarness  (2026-11-06)

## Corpus Check
- 246 files · ~234,169 words
- Verdict: corpus is large enough that graph structure adds value.
- Unclassified: 6 file(s) not represented in the graph (top: (none) 1, .props 1, .addin 1)

## Summary
- 3661 nodes · 10603 edges · 186 communities (130 shown, 56 thin omitted)
- Extraction: 86% EXTRACTED · 14% INFERRED · 0% AMBIGUOUS · INFERRED: 1457 edges (avg confidence: 0.86)
- Token cost: 0 input · 0 output

## Graph Freshness
- Built from commit: `be5111ff`
- Run `git rev-parse HEAD` and compare to check if the graph is stale.
- Run `graphify update .` after code changes (no API cost).

## Community Hubs (Navigation)
- HttpTransportTests
- Transaction Gate And Rail
- Revit API And Sample Commands
- RvtDevHarness.Tests.Unit
- SessionStamp
- Harness Core Status Router
- Unit Test Infrastructure
- MCP ASP.NET Core Stack
- CliEnvironment
- Agent Loop Hardening Plan
- CliToolRunner
- DirectContext3D Buffers Styles
- Preview Handler Hot Load
- API Tools Hardening Plan
- Harness Tool Arguments
- McpAuditLog
- McpServerLauncher
- Shim Installation Command
- MCP Installation Tests
- Command Invocation Assembly
- FakeUpstream
- External Command Implementation
- Bridge Core Tests Mocks
- SessionLocator.Locate
- Phase 1 Design Decisions
- MCP Server Hosting Options
- Preview Overlay Style
- Hot Loaded Core Host
- Status Reporting Gate Probe
- Kernel Services HTTP Server
- Net48 Assembly Loader
- Run Handler Pipe Protocol
- Preview Overlay Style Tests
- RvtDevHarness.Protocol
- Preview Scripted Commands
- Action
- HotReloadConfig
- Pending Change Storage
- Revit Version Configuration
- JSON Codec Implementation
- HarnessToolArgsTests
- Preview Mesh Overlay State
- Core Router Status
- Skill Command
- Preview Change Summary
- Snippet Building Testing
- WPF Preview Options Bar
- Edge Extraction Chunking
- Options Bar Model
- Agent Loop PyRevit Internals
- List
- RunCommand.Run
- Pending Change Store Tests
- MCP Bridge Protocol
- CallToolResult
- Task
- HTTP Routing Testing
- RevitDiscovery.Discover
- McpServerLauncherTests
- Test
- Operational Procedures Verbs
- Ping Gate Status
- Preview Geometry Comparison
- Build Stamp Hot Load
- CliToolRunner.ToCallToolResult
- FakeShimServer
- Save Sync Guard Events
- Kernel Dispatch Services
- Preview Sandbox Change Scope
- Reload Run Command
- Snippet Compilation
- MCP Launcher Configuration
- Harness Attribute Markers
- PreviewMeshBuilder
- MCP Installation Deployment
- RepoPolicyTests
- StdioBridgeRoundTripTests
- Preview Result Response
- JsonCodec.Serialize
- Bridge Relay Integration Tests
- Test Collection Utilities
- MCP Configuration Snippets
- ReloadCoreCommand.Run
- Assembly Load Context
- StaticCatalog
- Ribbon UI Buttons
- PipeNaming.ForPid
- WP-0.2b [sec] — `harness_logs.file` becomes a closed enum; `harness_test` gets a validated `filter`/`project` schema
- CoreRouterTests
- Process Finder Lister
- Snippet Preflight Check
- JSON Reader
- HttpPortProbe.TryBind
- IProcessRunner
- Build Command
- WP-0.5 — Update docs for the removed `repo` tool argument + allow-list, and seed the agent-loop design doc
- Pending Option
- Preview Command Tests
- Kernel Core Split Design
- HTTP Listener
- Assembly Load Patterns
- Test Command
- RepoPolicy.Check
- Preview Sandbox Design
- Preview Staleness Tracking
- Revit Integration Tests
- CliToolRunner.ToCallToolResult
- MCP Serve Options
- LoaderAlcTests
- Protocol Binder Logic
- CLI Sample Adoption
- Revit Integration Harness
- PipeClientResult
- ConfigCommand.Run
- PreviewChangeIds
- RunResultResponse
- Harness Query Detection
- ASP.NET Core Host Filtering & Request Hardening
- Fallback Ribbon Commands
- MCP Package Version
- Audit WP-0.3 — Tool annotations and typed envelope [mech]
- 6. Tests
- Shim Project Dependencies
- Result Serializer
- Design Doc References
- Options Bar Design
- Protocol Project Setup
- Sample Add-in Project
- Core Project Setup
- Resolved Change
- Unit Test Project
- Preview Overlay Server
- Hot Load Target Test
- Change Preview Capture
- DiscoveredSession
- ImplLoader.Load
- Command Availability
- Sandbox And Rail Guards
- ServeHost.Build
- External Command Dispatch
- system_globalization
- Audit — WP-0.4 [sec] MCP audit log + backpressure
- Audit — WP-0.2b [sec] `harness_logs.file` closed enum; `harness_test` validated `filter`/`project`
- Verification And Planning
- MCP Configuration
- PreviewOverlayServer.Rebuild
- Eval Preview Decision
- Status JSON
- Audit — WP-0.1 [sec] MCP `serve` transport hardening
- TargetResolution
- system
- MeshChunk
- Shim Preflight Verify
- Graphify Skill
- API Graph Branch
- Liminal Graph Branch
- Knowledge Graph Rules
- Unit Test Project
- Staleness Detection
- RS-01: ModelContextProtocol C# SDK 2.2.0 Fact Sheet
- Audit — WP-0.5 [mech] (docs: allow-list / dropped `repo`, agent-loop design doc seed)
- ShimServerBehavior
- RS-01b: C# MCP SDK 2.2.0 — Structured Content and Annotations
- Messages.cs
- WP-0.2a [sec] — remove the model-supplied `repo` argument; enforce an `allowedRepos` allow-list
- 5.4 `src\RvtDevHarness.Mcp\Program.cs`
- BridgeOptions.TryParse
- IFileHasher
- Agent-loop hardening, pyRevit bridge and knowledge graphs
- IPreviewCapturer
- IShimLocator
- McpServerStatus
- StartOutcome
- Captured
- McpServerState

## God Nodes (most connected - your core abstractions)
1. `CliEnvironment` - 113 edges
2. `RvtDevHarness.Protocol` - 108 edges
3. `FakeHarnessKernel` - 75 edges
4. `RvtDevHarness.Shim` - 73 edges
5. `RvtDevHarness.Tests.Unit` - 67 edges
6. `CliToolRunner` - 56 edges
7. `PendingChangeStore` - 53 edges
8. `HarnessToolArgsTests` - 47 edges
9. `PingResultResponse` - 47 edges
10. `InstallMcpCommandTests` - 45 edges

## Surprising Connections (you probably didn't know these)
- ``src\RvtDevHarness.Mcp\CliToolRunner.cs`` --references--> `ToolOutcome`  [INFERRED]
  .claude/worklog/wp/WP-0.4.md → src/RvtDevHarness.Mcp/CliToolRunner.cs
- `1. Objective` --references--> `CliToolRunner`  [INFERRED]
  .claude/worklog/wp/WP-0.4.md → src/RvtDevHarness.Mcp/CliToolRunner.cs
- `1. Objective` --references--> `HarnessTools`  [INFERRED]
  .claude/worklog/wp/WP-0.3.md → src/RvtDevHarness.Mcp/HarnessTools.cs
- `10. Research gaps` --references--> `LogsCommand`  [INFERRED]
  .claude/worklog/wp/WP-0.2b.md → src/RvtDevHarness.Cli/Commands/LogsCommand.cs
- `Spec quality notes` --references--> `McpLauncherConfig`  [INFERRED]
  .claude/worklog/audits/WP-0.2a.md → src/RvtDevHarness.Shim/McpLauncherConfig.cs

## Import Cycles
- None detected.

## Hyperedges (group relationships)
- **function_a edit-reload-rerun loop** — _claude_worklog_we_need_to_harden_adaptive_mist_reloader_py, _claude_worklog_we_need_to_harden_adaptive_mist_testing_py, _claude_worklog_we_need_to_harden_adaptive_mist_py_test_tool [EXTRACTED 0.90]
- **Liminal KG three-layer join (L1/L2/L3)** — _claude_worklog_we_need_to_harden_adaptive_mist_l1_live_model_schema, _claude_worklog_we_need_to_harden_adaptive_mist_l2_code_model_bridge, _claude_worklog_we_need_to_harden_adaptive_mist_l3_run_history [EXTRACTED 0.90]
- **Python host dispatch flow (py_* call path)** — _claude_worklog_we_need_to_harden_adaptive_mist_pyhost_py, _claude_worklog_we_need_to_harden_adaptive_mist_pythonbridge_cs, _claude_worklog_we_need_to_harden_adaptive_mist_pythonhostregistry_cs, _claude_worklog_we_need_to_harden_adaptive_mist_pysandbox_cs [EXTRACTED 0.95]
- **Work-package execution pipeline: researcher -> project-manager -> software-engineer -> auditor** — _claude_agents_researcher_researcher, _claude_agents_project_manager_project_manager, _claude_agents_software_engineer_software_engineer, _claude_agents_auditor_auditor [EXTRACTED 1.00]
- **Harness runtime split: CLI, never-reloadable kernel shim, hot-loadable core** — _claude_skills_rvtharness_skill_rvtharness_cli, _claude_skills_rvtharness_skill_shim, _claude_skills_rvtharness_skill_core [EXTRACTED 1.00]
- **Kernel-owned change-preview pieces (design §6 placement table)** — docs_change_preview_design_previewsandbox, docs_change_preview_design_pendingchangestore, docs_change_preview_design_previewoverlayserver, docs_change_preview_design_previewoptionsbar, docs_change_preview_design_previewdecisionevent [EXTRACTED 1.00]
- **Preview decision fallback commands sharing PreviewDecisions bodies** — docs_change_preview_design_acceptchangecommand, docs_change_preview_design_rejectchangecommand, docs_change_preview_design_prevoptioncommand, docs_change_preview_design_nextoptioncommand, docs_change_preview_design_previewdecisions [EXTRACTED 1.00]
- **RvtDevHarness repo layout: five components forming the harness architecture** — claude_rvtdevharness_shim, claude_rvtdevharness_mcp, claude_rvtdevharness_core, claude_rvtdevharness_protocol, claude_rvtdevharness_cli [EXTRACTED 1.00]
- **query / eval / preview - the three request modes contrasted by rollback and gate behavior** — _claude_skills_rvtharness_skill_query_verb, _claude_skills_rvtharness_skill_eval_verb, _claude_skills_rvtharness_skill_preview_verb [EXTRACTED 1.00]
- **Phase 1 Python Bridge Dependency Chain (1.1->1.4->1.5->1.6)** — _claude_worklog_execution_strategy_wp1_1, _claude_worklog_execution_strategy_wp1_4, _claude_worklog_execution_strategy_wp1_5, _claude_worklog_execution_strategy_wp1_6 [INFERRED 0.75]
- **[sec] WP Escalation Flow (engineer->auditor FAIL->security-executor)** — _claude_worklog_execution_strategy_software_engineer, _claude_worklog_execution_strategy_auditor, _claude_worklog_execution_strategy_security_executor [INFERRED 0.80]
- **Per-WP Dispatch Chain (orchestrator->researcher->PM->engineer->auditor)** — _claude_worklog_execution_strategy_orchestrator, _claude_worklog_execution_strategy_researcher, _claude_worklog_execution_strategy_project_manager, _claude_worklog_execution_strategy_software_engineer, _claude_worklog_execution_strategy_auditor [INFERRED 0.85]

## Communities (186 total, 56 thin omitted)

### Community 0 - "HttpTransportTests"
Cohesion: 0.18
Nodes (4): HttpTransport, IHttpTransport, HttpTransportTests, Timeout

### Community 1 - "Transaction Gate And Rail"
Cohesion: 0.05
Nodes (13): 8. Boundaries, RailSnapshot, RailState, GateOpen, ReplayPermitPending, SaveGuardActive, SaveSyncGuardState, IsActive (+5 more)

### Community 2 - "Revit API And Sample Commands"
Cohesion: 0.08
Nodes (4): RvtDevHarness.Shim, RvtDevHarness.SampleAddin, RvtDevHarness.Tests.Revit, ShimConstants

### Community 3 - "RvtDevHarness.Tests.Unit"
Cohesion: 0.09
Nodes (4): RvtDevHarness.Tests.Unit, SampleKind, Floor, Wall

### Community 4 - "SessionStamp"
Cohesion: 0.12
Nodes (12): SessionStamp, BaseDirOverride, CanConstructCommandData, HttpPort, McpPort, Pid, RevitVersion, SessionDir (+4 more)

### Community 5 - "Harness Core Status Router"
Cohesion: 0.06
Nodes (31): FakeHarnessKernel, ClearCalls, ClearResult, DispatchCalls, DispatchResponse, DispatchThrows, GateOpen, HotLoadResult (+23 more)

### Community 6 - "Unit Test Infrastructure"
Cohesion: 0.06
Nodes (34): EffectiveVersionTests, LogsCommandTests, FakeFileHasher, HashesByPath, FakeHttpTransport, ExecuteCalls, ExecuteResult, LastPath (+26 more)

### Community 7 - "MCP ASP.NET Core Stack"
Cohesion: 0.10
Nodes (5): HarnessToolResult, Phase 0: MCP and CLI Hardening, RvtDevHarness.Mcp, net8.0, Microsoft.NET.Sdk

### Community 8 - "CliEnvironment"
Cohesion: 0.07
Nodes (29): CliEnvironment, AppDataRoot, Error, FileHasher, HttpTransport, LocalAppDataRoot, Out, PipeProber (+21 more)

### Community 9 - "Agent Loop Hardening Plan"
Cohesion: 0.06
Nodes (45): Auditor Role (opus/medium), Branch feat/agent-loop-hardening (current), Branch feat/kernel-v3, Branch feat/mcp-hardening, Branch feat/py-devloop, Branch feat/pyrevit-bridge, Branch feat/run-ledger, docs/agent-loop-design.md (new, in-repo) (+37 more)

### Community 10 - "CliToolRunner"
Cohesion: 0.11
Nodes (18): `tests\RvtDevHarness.Tests.Unit\CliToolRunnerTests.cs` (modify), CliToolRunner, InFlight, CliToolRunnerTests, FakeCommand, ExitCode, LastArgs, LastWorkingDirectory (+10 more)

### Community 12 - "Preview Handler Hot Load"
Cohesion: 0.09
Nodes (24): PreviewHandler, HotLoadOutcome, AlcLeaks, DurationMs, ErrorCode, ImplFolder, Message, Ok (+16 more)

### Community 13 - "API Tools Hardening Plan"
Cohesion: 0.06
Nodes (43): api_shape tool, api_verify tool, ApiGraphBuilder.cs, Per-Session Bearer Token Control, Claude Code Monitor, DocKey.cs, evaluate.py, Agent Loop Hardening Plan (+35 more)

### Community 15 - "McpAuditLog"
Cohesion: 0.11
Nodes (22): Claims checked, Claims checked (A2), Findings, New findings (A2), 10. Research gaps, 11. Amendment A1 (orchestrator, 2026-11-06, before dispatch), 12. Amendment A2 (orchestrator, 2026-11-06, after audit F1/F3/F5), 1. Objective (+14 more)

### Community 16 - "McpServerLauncher"
Cohesion: 0.10
Nodes (11): IChildProcess, ExitCode, HasExited, McpServerLauncher, Config, IsRunning, Port, Status (+3 more)

### Community 17 - "Shim Installation Command"
Cohesion: 0.13
Nodes (8): InstallShimCommand, Name, ShimConstantsAddInId, InstallShimCommandTests, AddinsDir, DeployedManifest, DeployedShimDir, DeployedShimDll

### Community 18 - "MCP Installation Tests"
Cohesion: 0.14
Nodes (5): InstallMcpCommandTests, DeployDir, DeployedExe, DesktopConfigPath, LauncherConfigPath

### Community 19 - "Command Invocation Assembly"
Cohesion: 0.09
Nodes (18): CommandInvoker, InvokeOutcome, DurationMs, ErrorCode, Message, RawResult, RevitResultName, Stack (+10 more)

### Community 20 - "FakeUpstream"
Cohesion: 0.09
Nodes (15): BridgeOptions, Repo, RevitPid, ServeOptions, Port, Repo, RevitPid, FakeUpstream (+7 more)

### Community 21 - "External Command Implementation"
Cohesion: 0.10
Nodes (16): 8. Boundaries, HelloCommand, StaticStateCommand, ThrowCommand, UiAppCommand, AcceptChangeCommand, AllowSaveAndSyncCommand, CloseTransactionGateCommand (+8 more)

### Community 22 - "Bridge Core Tests Mocks"
Cohesion: 0.15
Nodes (9): 6.1 `tests\RvtDevHarness.Tests.Unit\BridgeCoreTests.cs`, BridgeCoreTests, Harness, Catalog, Connected, ConnectPorts, Locator, Log (+1 more)

### Community 23 - "SessionLocator.Locate"
Cohesion: 0.14
Nodes (12): ISessionLocator, SessionLocation, Found, McpPort, Pid, Problem, SessionLocator, SessionStampFiles (+4 more)

### Community 24 - "Phase 1 Design Decisions"
Cohesion: 0.16
Nodes (4): HttpRouting.cs / HttpServer.cs, Phase 1: Single Restart Cycle, Protocol v3, SessionSecret.cs

### Community 25 - "MCP Server Hosting Options"
Cohesion: 0.24
Nodes (6): HarnessResources, ResourcePaths, DefaultRepo, LocalAppDataRoot, ShimLogPath, SkillPath

### Community 26 - "Preview Overlay Style"
Cohesion: 0.08
Nodes (23): PreviewOverlayStyle, ApplyEffectColor, ApplyEffectTransparency, Blue, Default, DrawInOpaquePass, DrawInTransparentPass, EdgeBlue (+15 more)

### Community 27 - "Hot Loaded Core Host"
Cohesion: 0.11
Nodes (13): CoreHost, AlcLeaks, AssemblyPath, ContractVersion, IsLoaded, LastCoreFilePath, Stamp, LoadedImpl (+5 more)

### Community 28 - "Status Reporting Gate Probe"
Cohesion: 0.27
Nodes (3): StatusCommand, Name, StatusCommandTests

### Community 29 - "Kernel Services HTTP Server"
Cohesion: 0.09
Nodes (11): HarnessEventHandler, IsBusy, PipeServer, PreviewOverlayRegistration, Server, RequestDispatcher, HarnessEventHandlerState, Handler (+3 more)

### Community 30 - "Net48 Assembly Loader"
Cohesion: 0.13
Nodes (7): LoaderNet48, DllBytes, IsResolveHooked, LoadedAssembly, PdbBytes, TempDir, LoaderNet48Tests

### Community 31 - "Run Handler Pipe Protocol"
Cohesion: 0.07
Nodes (14): RunHandler, PipeRequest, Id, Op, V, PreviewRequest, Append, Label (+6 more)

### Community 33 - "RvtDevHarness.Protocol"
Cohesion: 0.11
Nodes (4): RvtDevHarness.Cli.Commands, RvtDevHarness.Protocol, RvtDevHarness.Cli.Snippets, RvtDevHarness.Cli

### Community 34 - "Preview Scripted Commands"
Cohesion: 0.27
Nodes (7): PreviewOption, Label, Snippet, HarnessToolsPreviewTests, ScriptedCommand, Calls, Name

### Community 35 - "Action"
Cohesion: 0.08
Nodes (21): ErrorResponse, Code, Message, Stack, Type, PipeResponse, Id, Type (+13 more)

### Community 36 - "HotReloadConfig"
Cohesion: 0.05
Nodes (46): ConfigResolver, ResolvedEntry, ConfigPath, Entry, Name, ResolvedAssemblyPath, ResolvedProjectPath, LogEntry (+38 more)

### Community 37 - "Pending Change Storage"
Cohesion: 0.13
Nodes (10): PendingChangeState, Store, PendingChangeStore, CreatedUtc, LastResolved, OptionCount, Options, Selected (+2 more)

### Community 41 - "Preview Mesh Overlay State"
Cohesion: 0.14
Nodes (15): PreviewMesh, BoundsMax, BoundsMin, Indices, Normals, OverlayMode, Positions, TriangleCount (+7 more)

### Community 42 - "Core Router Status"
Cohesion: 0.09
Nodes (14): CoreRouter, CoreStatus, RequestsHandled, HarnessCore, ContractVersion, IHarnessCore, ContractVersion, IHarnessKernel (+6 more)

### Community 43 - "Skill Command"
Cohesion: 0.18
Nodes (3): SkillCommand, Name, SkillCommandTests

### Community 44 - "Preview Change Summary"
Cohesion: 0.10
Nodes (16): 3. Analog, 9. Done, PreviewSummary, Added, ChangeSetId, Deleted, Failures, Label (+8 more)

### Community 46 - "WPF Preview Options Bar"
Cohesion: 0.08
Nodes (9): PreviewDecisionEvents, PreviewDecisionHandler, PreviewDecisionKind, Accept, Next, Prev, Reject, PreviewOptionsBar (+1 more)

### Community 47 - "Edge Extraction Chunking"
Cohesion: 0.18
Nodes (5): EdgeChunk, Indices, Positions, PreviewEdgeExtractor, PreviewEdgeExtractorTests

### Community 48 - "Options Bar Model"
Cohesion: 0.13
Nodes (7): PreviewOptionsBarModel, Caption, Count, Position, ShowCycle, Visible, PreviewOptionsBarModelTests

### Community 49 - "Agent Loop PyRevit Internals"
Cohesion: 0.12
Nodes (23): Auditor agent, Project-manager agent, Researcher agent, Software-engineer agent, Execution-strategy doc, PyRevitCLICloneCmds.AttachClone, router.py _cast_value, EXEC_PARAMS / _ExecutorParams builtins (+15 more)

### Community 51 - "RunCommand.Run"
Cohesion: 0.17
Nodes (11): RunCommand, Name, LastRun, AssemblyPath, BaseDir, BaseDirOverride, FilePath, FullClassName (+3 more)

### Community 53 - "MCP Bridge Protocol"
Cohesion: 0.13
Nodes (8): BridgeCore, Connection, Problem, Upstream, IUpstream, McpClientUpstream, RepoPath, StdioHost

### Community 54 - "CallToolResult"
Cohesion: 0.25
Nodes (3): 5.1 `HarnessTools.cs` — attribute properties only, HarnessTools, HarnessToolsArgValidationTests

### Community 55 - "Task"
Cohesion: 0.10
Nodes (17): 10. Research gaps, 1. Objective, 2. Plan items covered, 3. Analog, 4. Files, 5. Prescribed changes, 6. Tests, 7. Verification (+9 more)

### Community 58 - "McpServerLauncherTests"
Cohesion: 0.12
Nodes (11): FakeChild, ExitCode, HasExited, KillCount, WaitCalls, McpServerLauncherTests, Log, StampPath (+3 more)

### Community 59 - "Test"
Cohesion: 0.11
Nodes (4): PlainObject, ResultSerializerTests, ThrowingObject, SnippetWrapperTests

### Community 60 - "Operational Procedures Verbs"
Cohesion: 0.12
Nodes (16): RvtDevHarness.Core (hot-loadable core), eval verb, Exit codes table (0-9), [RvtDevHarness.HarnessQuery] attribute marker, hotreload.json per-repo config, rvtharness install-shim command, RvtDevHarness.Mcp.exe server, preview verb (change preview) (+8 more)

### Community 61 - "Ping Gate Status"
Cohesion: 0.09
Nodes (21): GateProbe, Ping, Problem, PingResultResponse, CanConstructCommandData, CoreAlcLeaks, CoreAssembly, CoreContractVersion (+13 more)

### Community 64 - "CliToolRunner.ToCallToolResult"
Cohesion: 0.13
Nodes (14): 10. Research gaps, 11. Amendment A1 (orchestrator, 2026-11-06, after audit PASS with minors F1/F2 — see `audits\WP-0.3.md`), 1. Objective, 2. Plan items covered, 3. Analog, 4. Files, 5.2 `HarnessToolResult.cs` (new), 5.3 `CliToolRunner.ToCallToolResult` (`CliToolRunner.cs:104-140`) (+6 more)

### Community 65 - "FakeShimServer"
Cohesion: 0.21
Nodes (5): PipeClient, FakeShimServer, PipeName, ReceivedRequestJson, PipeClientTests

### Community 66 - "Save Sync Guard Events"
Cohesion: 0.17
Nodes (4): ControlledApplicationHolder, Application, SaveSyncGuard, Active

### Community 67 - "Kernel Dispatch Services"
Cohesion: 0.23
Nodes (5): KernelServices, GateOpen, ProcessId, RevitVersion, SaveGuardActive

### Community 68 - "Preview Sandbox Change Scope"
Cohesion: 0.17
Nodes (3): OwnChangesScope, PreviewSandbox, HarnessOwnsChanges

### Community 69 - "Reload Run Command"
Cohesion: 0.35
Nodes (3): ReloadRunCommand, Name, ReloadRunCommandTests

### Community 70 - "Snippet Compilation"
Cohesion: 0.18
Nodes (6): DotnetBuildSnippetCompiler, SnippetBuild, AssemblyPath, ScratchDir, SidecarStamp, DotnetBuildSnippetCompilerTests

### Community 71 - "MCP Launcher Configuration"
Cohesion: 0.24
Nodes (3): McpLauncherConfigTests, ConfigPath, Log

### Community 72 - "Harness Attribute Markers"
Cohesion: 0.13
Nodes (16): RvtDevHarness.Tests.Unit.QueryDecoys, RvtDevHarness.Tests.Unit.PreviewDecoys, RvtDevHarness, HarnessPreviewAttribute, DecoratedPreviewType, DecoratedQueryOnlyType, DecoyDecoratedPreviewType, DerivedFromDecoratedPreviewType (+8 more)

### Community 73 - "PreviewMeshBuilder"
Cohesion: 0.23
Nodes (5): PreviewMeshBuilder, IsEmpty, TriangleCount, VertexCount, PreviewMeshBuilderTests

### Community 74 - "MCP Installation Deployment"
Cohesion: 0.22
Nodes (3): DeployHelpers, InstallMcpCommand, Name

### Community 75 - "RepoPolicyTests"
Cohesion: 0.36
Nodes (3): 12. Amendment A2 (orchestrator, from audit minors F1–F5, N4), 6.2 `tests\RvtDevHarness.Tests.Unit\RepoPolicyTests.cs` (new), RepoPolicyTests

### Community 76 - "StdioBridgeRoundTripTests"
Cohesion: 0.13
Nodes (8): Audit — WP-0.2a [sec] remove model-supplied `repo`; `allowedRepos` allow-list at `serve` start, End-to-end and the stdio decision, Findings, Rail probes (scratch net8 console compiled against a copy of `RepoPolicy.cs`), Re-audit after Amendment A2 (same auditor, 2026-11-06), Reproduced verification, Spec quality notes, StdioBridgeRoundTripTests

### Community 77 - "Preview Result Response"
Cohesion: 0.11
Nodes (18): PreviewResultResponse, Added, AlcLeaks, ChangeSetId, Deleted, DurationMs, Elements, Failures (+10 more)

### Community 78 - "JsonCodec.Serialize"
Cohesion: 0.08
Nodes (8): CoreHostLogic, LastCoreRecord, AssemblyPath, Sha256, Stamp, WrittenUtcTicks, CoreHostLogicTests, ThrowingToString

### Community 79 - "Bridge Relay Integration Tests"
Cohesion: 0.17
Nodes (3): BridgeRelayIntegrationTests, FixedLocator, Next

### Community 80 - "Test Collection Utilities"
Cohesion: 0.15
Nodes (5): ThrowingDictionary, Count, IsReadOnly, Keys, Values

### Community 82 - "ReloadCoreCommand.Run"
Cohesion: 0.31
Nodes (4): Q4: Progress notifications: parameter injection, fields, and server sending, ReloadCoreCommand, Name, ReloadCoreCommandTests

### Community 83 - "Assembly Load Context"
Cohesion: 0.16
Nodes (6): ImplAlc, LoaderAlc, DllBytes, ImplDir, LoadedAssembly, PdbBytes

### Community 84 - "StaticCatalog"
Cohesion: 0.10
Nodes (8): Catalog, Resources, ToolNames, Tools, StaticCatalog, ExpectedAnnotation, ExpectedHints, StaticCatalogTests

### Community 85 - "Ribbon UI Buttons"
Cohesion: 0.15
Nodes (8): RibbonState, AcceptButton, GateButton, McpButton, NextButton, PrevButton, RejectButton, SaveGuardButton

### Community 86 - "PipeNaming.ForPid"
Cohesion: 0.27
Nodes (3): IPipeProber, PipeProber, PipeNaming

### Community 87 - "WP-0.2b [sec] — `harness_logs.file` becomes a closed enum; `harness_test` gets a validated `filter`/`project` schema"
Cohesion: 0.13
Nodes (15): 10. Research gaps, 1. Objective, 2. Plan items covered, 3. Analog, 5.1 `HarnessToolArgs.cs` — log-file enum (new methods; `Logs()` itself untouched), 5.2 `HarnessTools.cs` — `HarnessLogs` (`:363-375`), 5.3 `HarnessToolArgs.cs` — test-arg schema, 5.4 `HarnessTools.cs` — `HarnessTest` (`:352-361`) (+7 more)

### Community 89 - "Process Finder Lister"
Cohesion: 0.22
Nodes (6): IProcessFinder, IProcessLister, ProcessFinder, ProcessLister, FakeProcessFinder, PidsByName

### Community 92 - "JSON Reader"
Cohesion: 0.15
Nodes (6): SnippetWrapper, JsonCodec, JsonReader, AtEnd, Current, Position

### Community 95 - "Build Command"
Cohesion: 0.36
Nodes (3): BuildCommand, Name, BuildCommandTests

### Community 96 - "WP-0.5 — Update docs for the removed `repo` tool argument + allow-list, and seed the agent-loop design doc"
Cohesion: 0.11
Nodes (17): 10. Research gaps, 11. Amendment A1 (orchestrator, 2026-11-06, after audit PASS with minors — see `audits\WP-0.5.md`), 1. Objective, 2. Plan items covered, 3. Analog, 4. Files, 5.1 `.claude\skills\rvtharness\SKILL.md`, 5.2 `templates\README.md` (+9 more)

### Community 97 - "Pending Option"
Cohesion: 0.14
Nodes (13): PendingOption, Added, Bytes, ClassName, CreatedUtc, Deleted, Id, Label (+5 more)

### Community 99 - "Kernel Core Split Design"
Cohesion: 0.19
Nodes (12): RvtDevHarness.Core (hot-loadable core), RvtDevHarness.Mcp, RvtDevHarness.Protocol, RvtDevHarness.Shim (Kernel), RvtDevHarness.Core.dll (hot-loadable core), Main design doc reference (revit-hot-reload-design.md), RvtDevHarness.Mcp.exe (serve/stdio), Protocol (messages, JsonCodec, ExitCodes) (+4 more)

### Community 101 - "Assembly Load Patterns"
Cohesion: 0.17
Nodes (12): AddinManagerBase.cs (reference impl, both load paths), AssemblyLoadContext.cs (collectible ALC + exclusion pattern), AssemLoader.cs (net48 temp-copy/LoadFile/resolve), revit-hot-reload-design.md (plan deliverable), Freshness canary (build stamp + sidecar), Phase 1: manifest-free test loop, Phase 2: loader shim, RevitAddinManager.csproj (multi-target + EnableDynamicLoading) (+4 more)

### Community 102 - "Test Command"
Cohesion: 0.25
Nodes (3): TestCommand, Name, TestCommandTests

### Community 103 - "RepoPolicy.Check"
Cohesion: 0.22
Nodes (8): 4. Files, 9. Done, Program, RepoPolicy, DefaultConfigPath, RepoPolicyResult, Allowed, Error

### Community 104 - "Preview Sandbox Design"
Cohesion: 0.22
Nodes (9): CommandInvoker, PendingChangeStore, PreviewSandbox, HarnessPreviewDetection, Multi-option preview interface (<-> cycling), PendingChangeStore (kernel state machine), PreviewSandbox (dry-run TransactionGroup, kernel), PreviewStaleness (DocumentChanged/DocumentClosing) (+1 more)

### Community 106 - "Revit Integration Tests"
Cohesion: 0.18
Nodes (10): coverlet.collector (6.0.0), NUnit.Analyzers (3.9.0), ricaun.RevitTest.TestAdapter (1.11.1), net48, Microsoft.NET.Test.Sdk (17.8.0), Nice3point.Revit.Api.RevitAPI (2024.0.*), Nice3point.Revit.Api.RevitAPIUI (2024.0.*), NUnit (3.13.3) (+2 more)

### Community 107 - "CliToolRunner.ToCallToolResult"
Cohesion: 0.30
Nodes (5): `CliToolRunnerTests.cs`, ToolOutcome, ExitCode, Stderr, Stdout

### Community 111 - "CLI Sample Adoption"
Cohesion: 0.20
Nodes (10): RvtDevHarness.Cli, samples\RvtDevHarness.SampleAddin, rvtharness CLI, ExitCodes (0-8), hotreload.json (self-test/dogfood config), RvtDevHarness.SampleAddin (hello/throw/static-state/ui-app), hotreload.json (name -> assemblyPath -> fullClassName), Exit codes (0-7) (+2 more)

### Community 112 - "Revit Integration Harness"
Cohesion: 0.24
Nodes (7): tests\RvtDevHarness.Tests.Revit, In-Revit dogfood tests (ricaun.RevitTest harness), Unit tests (Revit-free, ~199 tests), Shared-listener AddInId arbitration (fixed AddInId), FamilyDiff vendored copy (provenance), ricaun.RevitTest.Application.dll (vendored 1.11.1), Version pin (DLL vs TestAdapter version)

### Community 113 - "PipeClientResult"
Cohesion: 0.19
Nodes (10): RunExecution, ExitCode, PipeResult, RunPlumbing, PipeClientResult, Error, ExitCode, Preview (+2 more)

### Community 114 - "ConfigCommand.Run"
Cohesion: 0.40
Nodes (3): ConfigCommand, Name, ConfigCommandTests

### Community 115 - "PreviewChangeIds"
Cohesion: 0.19
Nodes (8): PreviewChangeIds, Added, Deleted, Modified, TransactionNames, InertPreviewCapturer, Result, PreviewCapturerFactory

### Community 116 - "RunResultResponse"
Cohesion: 0.14
Nodes (10): RunResultResponse, AlcLeaks, DurationMs, Message, Ok, Op, RevitResult, Stamp (+2 more)

### Community 118 - "ASP.NET Core Host Filtering & Request Hardening"
Cohesion: 0.18
Nodes (10): 1. HostFilteringOptions Properties, Defaults, and Rejection Handling, 2. UseHostFiltering() Placement and Auto-Registration, 3. KestrelServerLimits.MaxRequestBodySize, 4. Middleware for Content-Type Validation (415 Unsupported Media Type), 5. Reading the Origin Header in .NET 8, 6. Local ServeHost.cs Behavior and Test Setup, ASP.NET Core Host Filtering & Request Hardening, Could Not Find / Not Verified (+2 more)

### Community 119 - "Fallback Ribbon Commands"
Cohesion: 0.29
Nodes (8): AcceptChangeCommand (fallback ribbon), CommandInvoker.Replay, Accept divergence (accepted-diverged state), NextOptionCommand (fallback ribbon), PreviewDecisions (shared Accept/Reject/Cycle bodies), PrevOptionCommand (fallback ribbon), RejectChangeCommand (fallback ribbon), One-shot replay permit (TransactionGate.IssueReplayPermit)

### Community 120 - "MCP Package Version"
Cohesion: 0.40
Nodes (4): ModelContextProtocol (2.2.0), ModelContextProtocol.AspNetCore (2.2.0), net8.0, Microsoft.NET.Sdk

### Community 121 - "Audit WP-0.3 — Tool annotations and typed envelope [mech]"
Cohesion: 0.15
Nodes (12): A1 items vs diff, Audit WP-0.3 — Tool annotations and typed envelope [mech], Conformance, Findings, Probes (rebuilt dll), Probes (scratch console referencing Mcp project), Re-audit after Amendment A1, Reproduced verification (+4 more)

### Community 123 - "Shim Project Dependencies"
Cohesion: 0.29
Nodes (6): Nice3point.Revit.Api.AdWindows (2024.0.*), net48, net8.0-windows, Nice3point.Revit.Api.RevitAPI (2024.0.*), Nice3point.Revit.Api.RevitAPIUI (2024.0.*), Microsoft.NET.Sdk

### Community 125 - "Design Doc References"
Cohesion: 0.40
Nodes (4): Main design doc reference (revit-hot-reload-design.md), Main design doc reference (revit-hot-reload-design.md §18/§19), Main design doc reference (revit-hot-reload-design.md), Restart-required list (design §11)

### Community 126 - "Options Bar Design"
Cohesion: 0.40
Nodes (6): PreviewDecisionEvent, PreviewOptionsBar / PreviewOptionsBarModel, atomatiq/OptionsBar technique (ribbon slot injection), PreviewDecisionEvent (2nd kernel ExternalEvent), PreviewOptionsBar (WPF ribbon strip), PreviewOptionsBarModel

### Community 127 - "Protocol Project Setup"
Cohesion: 0.33
Nodes (4): netstandard2.0, Microsoft.NET.Sdk, net8.0, Microsoft.NET.Sdk

### Community 128 - "Sample Add-in Project"
Cohesion: 0.33
Nodes (5): net48, net8.0-windows, Nice3point.Revit.Api.RevitAPI (2024.0.*), Nice3point.Revit.Api.RevitAPIUI (2024.0.*), Microsoft.NET.Sdk

### Community 129 - "Core Project Setup"
Cohesion: 0.33
Nodes (5): net48, net8.0-windows, Nice3point.Revit.Api.RevitAPI (2024.0.*), Nice3point.Revit.Api.RevitAPIUI (2024.0.*), Microsoft.NET.Sdk

### Community 130 - "Resolved Change"
Cohesion: 0.33
Nodes (6): ResolvedChange, Divergence, Id, Label, ResolvedUtc, State

### Community 131 - "Unit Test Project"
Cohesion: 0.33
Nodes (5): net8.0, Microsoft.NET.Test.Sdk (18.8.1), NUnit (4.6.1), NUnit3TestAdapter (6.2.0), Microsoft.NET.Sdk

### Community 132 - "Preview Overlay Server"
Cohesion: 0.40
Nodes (4): PreviewOverlayServer / PreviewOverlayStore, KernelServices (IHarnessKernel), PreviewOverlayServer (DirectContext3D), PreviewOverlayStore (mesh store)

### Community 134 - "Change Preview Capture"
Cohesion: 0.40
Nodes (5): ChangeSetCapture (IPreviewCapturer, Core), PreviewHandler (Core op routing), PreviewMeshBuilder (Core, Revit-free), revit_eval preview fallback (MCP, gate-aware), revit_preview MCP tool (multi-option)

### Community 135 - "DiscoveredSession"
Cohesion: 0.14
Nodes (5): DiscoveryResult, Candidates, ExitCode, Message, Session

### Community 138 - "Sandbox And Rail Guards"
Cohesion: 0.67
Nodes (4): QuerySandbox, RailSnapshot, SaveSyncGuard, TransactionGate

### Community 140 - "External Command Dispatch"
Cohesion: 0.50
Nodes (4): ExternalCommandData (reflection-constructed), ExternalEvent (long-lived), HarnessEventHandler, PipeServer thread

### Community 143 - "Audit — WP-0.4 [sec] MCP audit log + backpressure"
Cohesion: 0.18
Nodes (10): Audit — WP-0.4 [sec] MCP audit log + backpressure, Rail probes, Re-audit (A2) — same auditor, 2026-11-06, Real-ledger criterion (F1) — read-only, `$env:LOCALAPPDATA\RvtDevHarness\audit\mcp-20261106.ndjson`, Reproduced verification, Reproduced verification (A2), Residuals after A2, Residuals / carry-forward (+2 more)

### Community 144 - "Audit — WP-0.2b [sec] `harness_logs.file` closed enum; `harness_test` validated `filter`/`project`"
Cohesion: 0.29
Nodes (6): Audit — WP-0.2b [sec] `harness_logs.file` closed enum; `harness_test` validated `filter`/`project`, Findings, Rail probes, Re-audit after Amendment A1 (same auditor, 2026-11-06), Reproduced verification, Spec quality notes

### Community 145 - "Verification And Planning"
Cohesion: 0.67
Nodes (3): Live-verification log (§13), Phased plan A-D (§11), Unverified-assumptions register (A1-A20)

### Community 147 - "PreviewOverlayServer.Rebuild"
Cohesion: 0.17
Nodes (6): BufferSet, IndexCount, Indices, PrimitiveCount, VertexCount, Vertices

### Community 150 - "Audit — WP-0.1 [sec] MCP `serve` transport hardening"
Cohesion: 0.29
Nodes (6): Audit — WP-0.1 [sec] MCP `serve` transport hardening, Findings, Rail probes (patched server on 51987, base server built from `git archive HEAD` on 51988), Re-audit after security-executor fix (same auditor, 2026-11-06), Reproduced verification, Spec quality notes

### Community 152 - "TargetResolution"
Cohesion: 0.29
Nodes (7): TargetResolution, ExitCode, Message, PipeName, Resolved, Session, TargetPid

### Community 153 - "system"
Cohesion: 0.19
Nodes (3): RvtDevHarness.Core, PreviewElementGeometry, PreviewOverlayModes

### Community 154 - "MeshChunk"
Cohesion: 0.33
Nodes (4): MeshChunk, Indices, Normals, Positions

### Community 168 - "RS-01: ModelContextProtocol C# SDK 2.2.0 Fact Sheet"
Cohesion: 0.18
Nodes (10): Q1: `McpServerToolAttribute` settable properties and types, Q2: How `UseStructuredContent` shapes `CallToolResult`, Q3: `ResourceLinkBlock`: properties and adding to `CallToolResult.Content`, Q5: Logging notifications from inside a tool, Q6: `HttpServerTransportOptions` at 2.2.0: `Stateless` and notification delivery, Q7: Client-side: registering handlers and `CallToolAsync` progress support, Q8: Tasks support in 2.2.0, RS-01: ModelContextProtocol C# SDK 2.2.0 Fact Sheet (+2 more)

### Community 169 - "Audit — WP-0.5 [mech] (docs: allow-list / dropped `repo`, agent-loop design doc seed)"
Cohesion: 0.20
Nodes (8): Audit — WP-0.5 [mech] (docs: allow-list / dropped `repo`, agent-loop design doc seed), Conformance, Findings, Rail probes, Re-audit after Amendment A1 (same auditor, 2026-11-06), Reproduced verification, Spec quality notes, 2. Plan items covered

### Community 170 - "ShimServerBehavior"
Cohesion: 0.20
Nodes (10): ShimServerBehavior, Busy, CommandFailed, ContractMismatch, Disconnect, ExceptionError, GateClosed, Success (+2 more)

### Community 171 - "RS-01b: C# MCP SDK 2.2.0 — Structured Content and Annotations"
Cohesion: 0.22
Nodes (8): Implications for WP-0.3, Q1: CallToolResult invocation and return handling, Q2: UseStructuredContent / OutputSchemaType and CallToolResult.StructuredContent, Q3: Tool.OutputSchema production from OutputSchemaType, Q4: Tool.Annotations properties and attribute-to-annotation mapping, Q5: OutputSchema delivery and client-side validation, RS-01b: C# MCP SDK 2.2.0 — Structured Content and Annotations, Unverified / could not find

### Community 172 - "Messages.cs"
Cohesion: 0.22
Nodes (7): AckResponse, Status, Type, ErrorCodes, Ops, ProtocolConstants, ResponseTypes

### Community 173 - "WP-0.2a [sec] — remove the model-supplied `repo` argument; enforce an `allowedRepos` allow-list"
Cohesion: 0.25
Nodes (7): 10. Research gaps, 11. Amendment A1 (orchestrator, after the engineer's first pass), 1. Objective, 6. Tests, 7. Verification, 8. Boundaries, WP-0.2a [sec] — remove the model-supplied `repo` argument; enforce an `allowedRepos` allow-list

### Community 174 - "5.4 `src\RvtDevHarness.Mcp\Program.cs`"
Cohesion: 0.29
Nodes (6): 5.1 `src\RvtDevHarness.Mcp\RepoPolicy.cs` (new), 5.2 `src\RvtDevHarness.Mcp\HarnessTools.cs`, 5.3 `src\RvtDevHarness.Mcp\BridgeCore.cs`, 5.4 `src\RvtDevHarness.Mcp\Program.cs`, 5. Prescribed changes, ExitCodes

### Community 176 - "IFileHasher"
Cohesion: 0.40
Nodes (3): `src\RvtDevHarness.Mcp\McpAuditLog.cs` (new), FileHasher, IFileHasher

### Community 177 - "Agent-loop hardening, pyRevit bridge and knowledge graphs"
Cohesion: 0.33
Nodes (5): 1. Purpose, 2. Phases, 3. Live-verification log, 4. Unverified / residual register, Agent-loop hardening, pyRevit bridge and knowledge graphs

### Community 178 - "IPreviewCapturer"
Cohesion: 0.40
Nodes (3): PreviewCapturerFactory, IPreviewCapturer, Result

### Community 181 - "McpServerStatus"
Cohesion: 0.50
Nodes (4): McpServerStatus, NotInstalled, Running, Stopped

### Community 182 - "StartOutcome"
Cohesion: 0.50
Nodes (4): StartOutcome, ExitedEarly, Healthy, TimedOut

### Community 183 - "Captured"
Cohesion: 0.67
Nodes (3): Captured, Draw, HasGeometry

## Knowledge Gaps
- **643 isolated node(s):** `RevitPid`, `Repo`, `ExitCode`, `Stdout`, `Stderr` (+638 more)
  These have ≤1 connection - possible missing edges or undocumented components. (Counts symbols only; 916 node(s) total have ≤1 connection when file, concept and rationale nodes are included.)
- **56 thin communities (<3 nodes) omitted from report** — run `graphify query` to explore isolated nodes.

## Suggested Questions
_Questions this graph is uniquely positioned to answer:_

- **Why does `FakeHarnessKernel` connect `Harness Core Status Router` to `RvtDevHarness.Protocol`, `Action`, `Kernel Dispatch Services`, `Core Router Status`, `Preview Handler Hot Load`, `LoaderAlcTests`, `List`, `IPreviewCapturer`, `CoreRouterTests`, `Kernel Services HTTP Server`, `Net48 Assembly Loader`, `Run Handler Pipe Protocol`?**
  _High betweenness centrality (0.027) - this node is a cross-community bridge._
- **Are the 16 inferred relationships involving `CliEnvironment` (e.g. with `BuildCommandTests.SetUp()` and `ConfigCommandTests.SetUp()`) actually correct?**
  _`CliEnvironment` has 16 INFERRED edges - model-reasoned connections that need verification._
- **What connects `RevitPid`, `Repo`, `ExitCode` to the rest of the system?**
  _643 weakly-connected nodes found - possible documentation gaps or missing edges._
- **Should `Transaction Gate And Rail` be split into smaller, more focused modules?**
  _Cohesion score 0.054203180785459264 - nodes in this community are weakly interconnected._
- **Why does `CliEnvironment` connect `CliEnvironment` to `HttpTransportTests`, `Unit Test Infrastructure`, `DiscoveredSession`, `Shim Installation Command`, `MCP Installation Tests`, `Status Reporting Gate Probe`, `RvtDevHarness.Protocol`, `HotReloadConfig`, `Skill Command`, `Snippet Building Testing`, `IFileHasher`, `RunCommand.Run`, `IShimLocator`, `RevitDiscovery.Discover`, `Reload Run Command`, `Snippet Compilation`, `MCP Installation Deployment`, `MCP Configuration Snippets`, `ReloadCoreCommand.Run`, `PipeNaming.ForPid`, `Process Finder Lister`, `IProcessRunner`, `Build Command`, `Preview Command Tests`, `PipeClientResult`, `ConfigCommand.Run`?**
  _High betweenness centrality (0.025) - this node is a cross-community bridge._
- **Should `Revit API And Sample Commands` be split into smaller, more focused modules?**
  _Cohesion score 0.08455625436757512 - nodes in this community are weakly interconnected._
- **Why does `CliToolRunner` connect `CliToolRunner` to `CliToolRunner.ToCallToolResult`, `Preview Scripted Commands`, `Action`, `MCP ASP.NET Core Stack`, `HarnessToolArgsTests`, `RepoPolicy.Check`, `CliToolRunner.ToCallToolResult`, `StdioBridgeRoundTripTests`, `WP-0.2a [sec] — remove the model-supplied `repo` argument; enforce an `allowedRepos` allow-list`, `ServeHost.Build`, `Audit — WP-0.4 [sec] MCP audit log + backpressure`, `McpAuditLog`, `Bridge Relay Integration Tests`, `StaticCatalog`, `MCP Bridge Protocol`, `CallToolResult`, `Task`?**
  _High betweenness centrality (0.023) - this node is a cross-community bridge._