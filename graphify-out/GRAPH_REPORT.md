# Graph Report - RvtDevHarness  (2026-11-06)

## Corpus Check
- 235 files · ~212,001 words
- Verdict: corpus is large enough that graph structure adds value.
- Unclassified: 6 file(s) not represented in the graph (top: (none) 1, .props 1, .addin 1)

## Summary
- 3497 nodes · 10179 edges · 170 communities (115 shown, 55 thin omitted)
- Extraction: 87% EXTRACTED · 13% INFERRED · 0% AMBIGUOUS · INFERRED: 1293 edges (avg confidence: 0.85)
- Token cost: 0 input · 0 output

## Graph Freshness
- Built from commit: `a9345306`
- Run `git rev-parse HEAD` and compare to check if the graph is stale.
- Run `graphify update .` after code changes (no API cost).

## Community Hubs (Navigation)
- Core Reload And Run
- Transaction Gate And Rail
- Revit API And Sample Commands
- RvtDevHarness.Tests.Unit
- SessionStamp
- Harness Core Status Router
- Unit Test Infrastructure
- MCP ASP.NET Core Stack
- SnippetPlumbing.Run
- Agent Loop Hardening Plan
- MCP Tool Integration CLI
- DirectContext3D Buffers Styles
- Preview Handler Hot Load
- API Tools Hardening Plan
- Harness Tool Arguments
- MessagesTests
- McpServerLauncher
- Shim Installation Command
- MCP Installation Tests
- Command Invocation Assembly
- Async Bridge Tool Relay
- External Command Implementation
- Bridge Core Tests Mocks
- SessionLocation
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
- ErrorResponse
- Hot Reload Configuration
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
- ChangeSetCapture
- RunCommand.Run
- Pending Change Store Tests
- MCP Bridge Protocol
- CallToolResult
- Task
- HTTP Routing Testing
- RevitDiscovery.Discover
- Logging Log Commands
- Result Serialization
- Operational Procedures Verbs
- Ping Gate Status
- Preview Geometry Comparison
- Build Stamp Hot Load
- Core Host Logic Serialization
- Snippet Wrapper Testing
- Save Sync Guard Events
- Kernel Dispatch Services
- Preview Sandbox Change Scope
- Reload Run Command
- Snippet Compilation
- MCP Launcher Configuration
- Harness Attribute Markers
- MCP Installation Deployment
- RepoPolicy.Check
- StdioBridgeRoundTripTests
- Preview Result Response
- Last Core Record Tracking
- Bridge Relay Integration Tests
- Test Collection Utilities
- MCP Configuration Snippets
- Snippet Generation Wrapping
- Assembly Load Context
- MCP Tool Catalog
- Ribbon UI Buttons
- File Hashing Pipe Probing
- WP-0.2b [sec] — `harness_logs.file` becomes a closed enum; `harness_test` gets a validated `filter`/`project` schema
- WorkItem
- Process Finder Lister
- IEnumerable
- Snippet Preflight Check
- JSON Reader
- Exception
- IProcessRunner
- Build Command
- Core Host Logic
- Pending Option
- Preview Command Tests
- Kernel Core Split Design
- HTTP Listener
- Assembly Load Patterns
- Test Command
- Hot Reload Configuration
- Preview Sandbox Design
- Preview Staleness Tracking
- Revit Integration Tests
- Config Resolver
- MCP Serve Options
- StringBuilder
- Protocol Binder Logic
- CLI Sample Adoption
- Revit Integration Harness
- Log Entry Timestamp
- ICommand
- Harness Preview Detection
- SessionLocator.Locate
- Harness Query Detection
- ASP.NET Core Host Filtering & Request Hardening
- Fallback Ribbon Commands
- MCP Package Version
- PreviewDecisionHandler
- Overlap Detection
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
- BridgeOptions
- External Command Dispatch
- HarnessToolsArgValidationTests
- Audit — WP-0.2b [sec] `harness_logs.file` closed enum; `harness_test` validated `filter`/`project`
- Verification And Planning
- MCP Configuration
- BufferSet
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
- ShimLog.BuildClefLine

## God Nodes (most connected - your core abstractions)
1. `CliEnvironment` - 120 edges
2. `RvtDevHarness.Protocol` - 108 edges
3. `FakeHarnessKernel` - 75 edges
4. `RvtDevHarness.Shim` - 73 edges
5. `RvtDevHarness.Tests.Unit` - 66 edges
6. `PendingChangeStore` - 53 edges
7. `HarnessToolArgsTests` - 47 edges
8. `PingResultResponse` - 47 edges
9. `InstallMcpCommandTests` - 45 edges
10. `McpServerLauncher` - 41 edges

## Surprising Connections (you probably didn't know these)
- `Spec quality notes` --references--> `McpLauncherConfig`  [INFERRED]
  .claude/worklog/audits/WP-0.2a.md → src/RvtDevHarness.Shim/McpLauncherConfig.cs
- `10. Research gaps` --references--> `LogsCommand`  [INFERRED]
  .claude/worklog/wp/WP-0.2b.md → src/RvtDevHarness.Cli/Commands/LogsCommand.cs
- `Spec quality notes` --references--> `TestCommand`  [INFERRED]
  .claude/worklog/audits/WP-0.2b.md → src/RvtDevHarness.Cli/Commands/TestCommand.cs
- `7. Verification` --references--> `TestCommand`  [INFERRED]
  .claude/worklog/wp/WP-0.2b.md → src/RvtDevHarness.Cli/Commands/TestCommand.cs
- `Findings` --references--> `HarnessTools`  [INFERRED]
  .claude/worklog/audits/WP-0.2b.md → src/RvtDevHarness.Mcp/HarnessTools.cs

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

## Communities (170 total, 55 thin omitted)

### Community 0 - "Core Reload And Run"
Cohesion: 0.05
Nodes (32): Q1: `McpServerToolAttribute` settable properties and types, Q2: How `UseStructuredContent` shapes `CallToolResult`, Q3: `ResourceLinkBlock`: properties and adding to `CallToolResult.Content`, Q4: Progress notifications: parameter injection, fields, and server sending, Q5: Logging notifications from inside a tool, Q6: `HttpServerTransportOptions` at 2.2.0: `Stateless` and notification delivery, Q7: Client-side: registering handlers and `CallToolAsync` progress support, Q8: Tasks support in 2.2.0 (+24 more)

### Community 1 - "Transaction Gate And Rail"
Cohesion: 0.09
Nodes (12): RailSnapshot, RailState, GateOpen, ReplayPermitPending, SaveGuardActive, SaveSyncGuardState, IsActive, TransactionGate (+4 more)

### Community 2 - "Revit API And Sample Commands"
Cohesion: 0.10
Nodes (4): RvtDevHarness.Shim, RvtDevHarness.SampleAddin, RvtDevHarness.Tests.Revit, ShimConstants

### Community 3 - "RvtDevHarness.Tests.Unit"
Cohesion: 0.09
Nodes (5): RvtDevHarness.Tests.Unit, RvtDevHarness.Cli.Snippets, SampleKind, Floor, Wall

### Community 4 - "SessionStamp"
Cohesion: 0.12
Nodes (12): SessionStamp, BaseDirOverride, CanConstructCommandData, HttpPort, McpPort, Pid, RevitVersion, SessionDir (+4 more)

### Community 5 - "Harness Core Status Router"
Cohesion: 0.08
Nodes (32): CoreRouterTests, FakeHarnessKernel, ClearCalls, ClearResult, DispatchCalls, DispatchResponse, DispatchThrows, GateOpen (+24 more)

### Community 6 - "Unit Test Infrastructure"
Cohesion: 0.07
Nodes (33): EffectiveVersionTests, FakeFileHasher, HashesByPath, FakeHttpTransport, ExecuteCalls, ExecuteResult, LastPath, LastPort (+25 more)

### Community 7 - "MCP ASP.NET Core Stack"
Cohesion: 0.08
Nodes (3): RvtDevHarness.Mcp, net8.0, Microsoft.NET.Sdk

### Community 8 - "SnippetPlumbing.Run"
Cohesion: 0.16
Nodes (4): PreviewCommand, Name, ArgParsing, SnippetPlumbing

### Community 9 - "Agent Loop Hardening Plan"
Cohesion: 0.06
Nodes (45): Auditor Role (opus/medium), Branch feat/agent-loop-hardening (current), Branch feat/kernel-v3, Branch feat/mcp-hardening, Branch feat/py-devloop, Branch feat/pyrevit-bridge, Branch feat/run-ledger, docs/agent-loop-design.md (new, in-repo) (+37 more)

### Community 10 - "MCP Tool Integration CLI"
Cohesion: 0.14
Nodes (14): CliToolRunner, ToolOutcome, ExitCode, Stderr, Stdout, CliToolRunnerTests, FakeCommand, ExitCode (+6 more)

### Community 12 - "Preview Handler Hot Load"
Cohesion: 0.07
Nodes (30): PreviewCapturerFactory, PreviewHandler, HotLoadOutcome, AlcLeaks, DurationMs, ErrorCode, ImplFolder, Message (+22 more)

### Community 13 - "API Tools Hardening Plan"
Cohesion: 0.06
Nodes (43): api_shape tool, api_verify tool, ApiGraphBuilder.cs, Per-Session Bearer Token Control, Claude Code Monitor, DocKey.cs, evaluate.py, Agent Loop Hardening Plan (+35 more)

### Community 16 - "McpServerLauncher"
Cohesion: 0.05
Nodes (32): IChildProcess, ExitCode, HasExited, McpServerLauncher, Config, IsRunning, Port, Status (+24 more)

### Community 17 - "Shim Installation Command"
Cohesion: 0.13
Nodes (8): InstallShimCommand, Name, ShimConstantsAddInId, InstallShimCommandTests, AddinsDir, DeployedManifest, DeployedShimDir, DeployedShimDll

### Community 18 - "MCP Installation Tests"
Cohesion: 0.14
Nodes (5): InstallMcpCommandTests, DeployDir, DeployedExe, DesktopConfigPath, LauncherConfigPath

### Community 19 - "Command Invocation Assembly"
Cohesion: 0.12
Nodes (16): CommandInvoker, InvokeOutcome, DurationMs, ErrorCode, Message, RawResult, RevitResultName, Stack (+8 more)

### Community 20 - "Async Bridge Tool Relay"
Cohesion: 0.10
Nodes (10): IUpstream, McpClientUpstream, FakeUpstream, CallToolInvocations, Disposed, LastArgs, LastToolName, Port (+2 more)

### Community 21 - "External Command Implementation"
Cohesion: 0.10
Nodes (16): 8. Boundaries, HelloCommand, StaticStateCommand, ThrowCommand, UiAppCommand, AcceptChangeCommand, AllowSaveAndSyncCommand, CloseTransactionGateCommand (+8 more)

### Community 22 - "Bridge Core Tests Mocks"
Cohesion: 0.16
Nodes (9): 6.1 `tests\RvtDevHarness.Tests.Unit\BridgeCoreTests.cs`, BridgeCoreTests, Harness, Catalog, Connected, ConnectPorts, Locator, Log (+1 more)

### Community 23 - "SessionLocation"
Cohesion: 0.20
Nodes (10): ISessionLocator, SessionLocation, Found, McpPort, Pid, Problem, SessionLocator, FakeLocator (+2 more)

### Community 24 - "Phase 1 Design Decisions"
Cohesion: 0.11
Nodes (6): HarnessToolResult, HttpRouting.cs / HttpServer.cs, Phase 0: MCP and CLI Hardening, Phase 1: Single Restart Cycle, Protocol v3, SessionSecret.cs

### Community 25 - "MCP Server Hosting Options"
Cohesion: 0.16
Nodes (6): HarnessResources, ResourcePaths, DefaultRepo, LocalAppDataRoot, ShimLogPath, SkillPath

### Community 26 - "Preview Overlay Style"
Cohesion: 0.07
Nodes (23): PreviewOverlayStyle, ApplyEffectColor, ApplyEffectTransparency, Blue, Default, DrawInOpaquePass, DrawInTransparentPass, EdgeBlue (+15 more)

### Community 27 - "Hot Loaded Core Host"
Cohesion: 0.13
Nodes (9): IHarnessCore, ContractVersion, CoreHost, AlcLeaks, AssemblyPath, ContractVersion, IsLoaded, LastCoreFilePath (+1 more)

### Community 28 - "Status Reporting Gate Probe"
Cohesion: 0.20
Nodes (3): StatusCommand, Name, StatusCommandTests

### Community 29 - "Kernel Services HTTP Server"
Cohesion: 0.10
Nodes (7): PipeServer, PreviewOverlayRegistration, Server, RequestDispatcher, ShimApp, ShimLog, LogDir

### Community 30 - "Net48 Assembly Loader"
Cohesion: 0.07
Nodes (9): ImplLoader, LoaderNet48, DllBytes, IsResolveHooked, LoadedAssembly, PdbBytes, TempDir, LoaderAlcTests (+1 more)

### Community 31 - "Run Handler Pipe Protocol"
Cohesion: 0.08
Nodes (13): RunHandler, PipeRequest, Id, Op, V, PreviewRequest, Append, Label (+5 more)

### Community 33 - "RvtDevHarness.Protocol"
Cohesion: 0.12
Nodes (4): RvtDevHarness.Cli.Commands, RvtDevHarness.Protocol, RvtDevHarness.Cli, PendingChangeStates

### Community 34 - "Preview Scripted Commands"
Cohesion: 0.27
Nodes (7): PreviewOption, Label, Snippet, HarnessToolsPreviewTests, ScriptedCommand, Calls, Name

### Community 35 - "ErrorResponse"
Cohesion: 0.06
Nodes (25): AckResponse, Status, Type, ErrorCodes, ErrorResponse, Code, Message, Stack (+17 more)

### Community 36 - "Hot Reload Configuration"
Cohesion: 0.16
Nodes (14): CommandEntry, AssemblyPath, Configuration, FullClassName, Project, HotReloadConfig, Commands, Core (+6 more)

### Community 37 - "Pending Change Storage"
Cohesion: 0.13
Nodes (10): PendingChangeState, Store, PendingChangeStore, CreatedUtc, LastResolved, OptionCount, Options, Selected (+2 more)

### Community 40 - "HarnessToolArgsTests"
Cohesion: 0.13
Nodes (4): 11. Amendment A1 (orchestrator, from audit FAIL — F1 major, F2/F3/F4 minor, F7/F8 notes), 4. Files, 6. Tests, HarnessToolArgsTests

### Community 41 - "Preview Mesh Overlay State"
Cohesion: 0.14
Nodes (15): PreviewMesh, BoundsMax, BoundsMin, Indices, Normals, OverlayMode, Positions, TriangleCount (+7 more)

### Community 42 - "Core Router Status"
Cohesion: 0.10
Nodes (12): CoreRouter, CoreStatus, RequestsHandled, HarnessCore, ContractVersion, IHarnessKernel, GateOpen, ProcessId (+4 more)

### Community 43 - "Skill Command"
Cohesion: 0.17
Nodes (3): SkillCommand, Name, SkillCommandTests

### Community 44 - "Preview Change Summary"
Cohesion: 0.11
Nodes (15): 3. Analog, PreviewSummary, Added, ChangeSetId, Deleted, Failures, Label, Message (+7 more)

### Community 47 - "Edge Extraction Chunking"
Cohesion: 0.18
Nodes (5): EdgeChunk, Indices, Positions, PreviewEdgeExtractor, PreviewEdgeExtractorTests

### Community 48 - "Options Bar Model"
Cohesion: 0.13
Nodes (7): PreviewOptionsBarModel, Caption, Count, Position, ShowCycle, Visible, PreviewOptionsBarModelTests

### Community 49 - "Agent Loop PyRevit Internals"
Cohesion: 0.12
Nodes (23): Auditor agent, Project-manager agent, Researcher agent, Software-engineer agent, Execution-strategy doc, PyRevitCLICloneCmds.AttachClone, router.py _cast_value, EXEC_PARAMS / _ExecutorParams builtins (+15 more)

### Community 50 - "ChangeSetCapture"
Cohesion: 0.08
Nodes (15): Captured, Draw, HasGeometry, ChangeSetCapture, Result, PreviewMeshBuilder, IsEmpty, TriangleCount (+7 more)

### Community 51 - "RunCommand.Run"
Cohesion: 0.14
Nodes (12): RunCommand, Name, RunPlumbing, LastRun, AssemblyPath, BaseDir, BaseDirOverride, FilePath (+4 more)

### Community 53 - "MCP Bridge Protocol"
Cohesion: 0.22
Nodes (5): BridgeCore, Connection, Problem, Upstream, StdioHost

### Community 55 - "Task"
Cohesion: 0.10
Nodes (17): 10. Research gaps, 1. Objective, 2. Plan items covered, 3. Analog, 4. Files, 5. Prescribed changes, 6. Tests, 7. Verification (+9 more)

### Community 58 - "Logging Log Commands"
Cohesion: 0.22
Nodes (15): LogsCommand, Name, AbsentLevel_IsInformation_ShownByDefault_FilteredByErrors(), ConfigClef_UsedWhenNoOverride(), ErrorLevel_KeptByErrorsFilter(), ExceptionText_RenderedOnFollowingLine(), FallsBackToShimClef_WhenNoConfigAndNoFileOverride(), FileOverride_WinsOverConfigClef() (+7 more)

### Community 59 - "Result Serialization"
Cohesion: 0.16
Nodes (3): PlainObject, ResultSerializerTests, ThrowingObject

### Community 60 - "Operational Procedures Verbs"
Cohesion: 0.12
Nodes (16): RvtDevHarness.Core (hot-loadable core), eval verb, Exit codes table (0-9), [RvtDevHarness.HarnessQuery] attribute marker, hotreload.json per-repo config, rvtharness install-shim command, RvtDevHarness.Mcp.exe server, preview verb (change preview) (+8 more)

### Community 61 - "Ping Gate Status"
Cohesion: 0.11
Nodes (18): PingResultResponse, CanConstructCommandData, CoreAlcLeaks, CoreAssembly, CoreContractVersion, CoreLoaded, CoreStamp, CoreStatus (+10 more)

### Community 66 - "Save Sync Guard Events"
Cohesion: 0.18
Nodes (4): ControlledApplicationHolder, Application, SaveSyncGuard, Active

### Community 67 - "Kernel Dispatch Services"
Cohesion: 0.24
Nodes (5): KernelServices, GateOpen, ProcessId, RevitVersion, SaveGuardActive

### Community 68 - "Preview Sandbox Change Scope"
Cohesion: 0.17
Nodes (3): OwnChangesScope, PreviewSandbox, HarnessOwnsChanges

### Community 69 - "Reload Run Command"
Cohesion: 0.35
Nodes (3): ReloadRunCommand, Name, ReloadRunCommandTests

### Community 70 - "Snippet Compilation"
Cohesion: 0.17
Nodes (6): DotnetBuildSnippetCompiler, SnippetBuild, AssemblyPath, ScratchDir, SidecarStamp, DotnetBuildSnippetCompilerTests

### Community 71 - "MCP Launcher Configuration"
Cohesion: 0.24
Nodes (3): McpLauncherConfigTests, ConfigPath, Log

### Community 72 - "Harness Attribute Markers"
Cohesion: 0.13
Nodes (16): RvtDevHarness.Tests.Unit.QueryDecoys, RvtDevHarness.Tests.Unit.PreviewDecoys, RvtDevHarness, HarnessPreviewAttribute, DecoratedPreviewType, DecoratedQueryOnlyType, DecoyDecoratedPreviewType, DerivedFromDecoratedPreviewType (+8 more)

### Community 74 - "MCP Installation Deployment"
Cohesion: 0.11
Nodes (16): CliEnvironment, AppDataRoot, Error, FileHasher, HttpTransport, LocalAppDataRoot, Out, PipeProber (+8 more)

### Community 75 - "RepoPolicy.Check"
Cohesion: 0.06
Nodes (29): End-to-end and the stdio decision, 10. Research gaps, 11. Amendment A1 (orchestrator, after the engineer's first pass), 12. Amendment A2 (orchestrator, from audit minors F1–F5, N4), 1. Objective, 2. Plan items covered, 4. Files, 5.1 `src\RvtDevHarness.Mcp\RepoPolicy.cs` (new) (+21 more)

### Community 76 - "StdioBridgeRoundTripTests"
Cohesion: 0.15
Nodes (7): Audit — WP-0.2a [sec] remove model-supplied `repo`; `allowedRepos` allow-list at `serve` start, Findings, Rail probes (scratch net8 console compiled against a copy of `RepoPolicy.cs`), Re-audit after Amendment A2 (same auditor, 2026-11-06), Reproduced verification, Spec quality notes, StdioBridgeRoundTripTests

### Community 77 - "Preview Result Response"
Cohesion: 0.11
Nodes (18): PreviewResultResponse, Added, AlcLeaks, ChangeSetId, Deleted, DurationMs, Elements, Failures (+10 more)

### Community 78 - "Last Core Record Tracking"
Cohesion: 0.16
Nodes (5): LastCoreRecord, AssemblyPath, Sha256, Stamp, WrittenUtcTicks

### Community 79 - "Bridge Relay Integration Tests"
Cohesion: 0.17
Nodes (3): BridgeRelayIntegrationTests, FixedLocator, Next

### Community 80 - "Test Collection Utilities"
Cohesion: 0.15
Nodes (5): ThrowingDictionary, Count, IsReadOnly, Keys, Values

### Community 82 - "Snippet Generation Wrapping"
Cohesion: 0.33
Nodes (5): SnippetKind, Eval, Preview, Query, SnippetWrapper

### Community 83 - "Assembly Load Context"
Cohesion: 0.18
Nodes (6): ImplAlc, LoaderAlc, DllBytes, ImplDir, LoadedAssembly, PdbBytes

### Community 84 - "MCP Tool Catalog"
Cohesion: 0.22
Nodes (6): Catalog, Resources, ToolNames, Tools, StaticCatalog, StaticCatalogTests

### Community 85 - "Ribbon UI Buttons"
Cohesion: 0.18
Nodes (8): RibbonState, AcceptButton, GateButton, McpButton, NextButton, PrevButton, RejectButton, SaveGuardButton

### Community 86 - "File Hashing Pipe Probing"
Cohesion: 0.15
Nodes (6): FileHasher, IFileHasher, IPipeProber, IShimLocator, PipeProber, ShimLocator

### Community 87 - "WP-0.2b [sec] — `harness_logs.file` becomes a closed enum; `harness_test` gets a validated `filter`/`project` schema"
Cohesion: 0.13
Nodes (15): 10. Research gaps, 1. Objective, 2. Plan items covered, 3. Analog, 5.1 `HarnessToolArgs.cs` — log-file enum (new methods; `Logs()` itself untouched), 5.2 `HarnessTools.cs` — `HarnessLogs` (`:363-375`), 5.3 `HarnessToolArgs.cs` — test-arg schema, 5.4 `HarnessTools.cs` — `HarnessTest` (`:352-361`) (+7 more)

### Community 88 - "WorkItem"
Cohesion: 0.15
Nodes (10): HarnessEventHandler, IsBusy, WorkItem, Completion, Id, OpLabel, TimeoutMs, Work (+2 more)

### Community 89 - "Process Finder Lister"
Cohesion: 0.22
Nodes (6): IProcessFinder, IProcessLister, ProcessFinder, ProcessLister, FakeProcessFinder, PidsByName

### Community 92 - "JSON Reader"
Cohesion: 0.28
Nodes (4): JsonReader, AtEnd, Current, Position

### Community 93 - "Exception"
Cohesion: 0.14
Nodes (9): HttpPortProbe, McpLauncherConfig, BasePort, ConfigPath, ExePath, Repo, ProtocolBinder, IsRegistered (+1 more)

### Community 95 - "Build Command"
Cohesion: 0.32
Nodes (3): BuildCommand, Name, BuildCommandTests

### Community 97 - "Pending Option"
Cohesion: 0.14
Nodes (13): PendingOption, Added, Bytes, ClassName, CreatedUtc, Deleted, Id, Label (+5 more)

### Community 98 - "Preview Command Tests"
Cohesion: 0.17
Nodes (11): RunExecution, ExitCode, PipeResult, IHttpTransport, PipeClientResult, Error, ExitCode, Preview (+3 more)

### Community 99 - "Kernel Core Split Design"
Cohesion: 0.19
Nodes (12): RvtDevHarness.Core (hot-loadable core), RvtDevHarness.Mcp, RvtDevHarness.Protocol, RvtDevHarness.Shim (Kernel), RvtDevHarness.Core.dll (hot-loadable core), Main design doc reference (revit-hot-reload-design.md), RvtDevHarness.Mcp.exe (serve/stdio), Protocol (messages, JsonCodec, ExitCodes) (+4 more)

### Community 101 - "Assembly Load Patterns"
Cohesion: 0.17
Nodes (12): AddinManagerBase.cs (reference impl, both load paths), AssemblyLoadContext.cs (collectible ALC + exclusion pattern), AssemLoader.cs (net48 temp-copy/LoadFile/resolve), revit-hot-reload-design.md (plan deliverable), Freshness canary (build stamp + sidecar), Phase 1: manifest-free test loop, Phase 2: loader shim, RevitAddinManager.csproj (multi-target + EnableDynamicLoading) (+4 more)

### Community 102 - "Test Command"
Cohesion: 0.22
Nodes (3): TestCommand, Name, TestCommandTests

### Community 103 - "Hot Reload Configuration"
Cohesion: 0.19
Nodes (3): LogsConfig, Clef, Marker

### Community 104 - "Preview Sandbox Design"
Cohesion: 0.22
Nodes (9): CommandInvoker, PendingChangeStore, PreviewSandbox, HarnessPreviewDetection, Multi-option preview interface (<-> cycling), PendingChangeStore (kernel state machine), PreviewSandbox (dry-run TransactionGroup, kernel), PreviewStaleness (DocumentChanged/DocumentClosing) (+1 more)

### Community 106 - "Revit Integration Tests"
Cohesion: 0.18
Nodes (10): coverlet.collector (6.0.0), NUnit.Analyzers (3.9.0), ricaun.RevitTest.TestAdapter (1.11.1), net48, Microsoft.NET.Test.Sdk (17.8.0), Nice3point.Revit.Api.RevitAPI (2024.0.*), Nice3point.Revit.Api.RevitAPIUI (2024.0.*), NUnit (3.13.3) (+2 more)

### Community 107 - "Config Resolver"
Cohesion: 0.29
Nodes (7): ConfigResolver, ResolvedEntry, ConfigPath, Entry, Name, ResolvedAssemblyPath, ResolvedProjectPath

### Community 111 - "CLI Sample Adoption"
Cohesion: 0.20
Nodes (10): RvtDevHarness.Cli, samples\RvtDevHarness.SampleAddin, rvtharness CLI, ExitCodes (0-8), hotreload.json (self-test/dogfood config), RvtDevHarness.SampleAddin (hello/throw/static-state/ui-app), hotreload.json (name -> assemblyPath -> fullClassName), Exit codes (0-7) (+2 more)

### Community 112 - "Revit Integration Harness"
Cohesion: 0.24
Nodes (7): tests\RvtDevHarness.Tests.Revit, In-Revit dogfood tests (ricaun.RevitTest harness), Unit tests (Revit-free, ~199 tests), Shared-listener AddInId arbitration (fixed AddInId), FamilyDiff vendored copy (provenance), ricaun.RevitTest.Application.dll (vendored 1.11.1), Version pin (DLL vs TestAdapter version)

### Community 113 - "Log Entry Timestamp"
Cohesion: 0.20
Nodes (5): LogEntry, Exception, Level, Message, Timestamp

### Community 114 - "ICommand"
Cohesion: 0.13
Nodes (11): ConfigCommand, Name, EvalCommand, Name, QueryCommand, Name, ICommand, Name (+3 more)

### Community 118 - "ASP.NET Core Host Filtering & Request Hardening"
Cohesion: 0.18
Nodes (10): 1. HostFilteringOptions Properties, Defaults, and Rejection Handling, 2. UseHostFiltering() Placement and Auto-Registration, 3. KestrelServerLimits.MaxRequestBodySize, 4. Middleware for Content-Type Validation (415 Unsupported Media Type), 5. Reading the Origin Header in .NET 8, 6. Local ServeHost.cs Behavior and Test Setup, ASP.NET Core Host Filtering & Request Hardening, Could Not Find / Not Verified (+2 more)

### Community 119 - "Fallback Ribbon Commands"
Cohesion: 0.29
Nodes (8): AcceptChangeCommand (fallback ribbon), CommandInvoker.Replay, Accept divergence (accepted-diverged state), NextOptionCommand (fallback ribbon), PreviewDecisions (shared Accept/Reject/Cycle bodies), PrevOptionCommand (fallback ribbon), RejectChangeCommand (fallback ribbon), One-shot replay permit (TransactionGate.IssueReplayPermit)

### Community 120 - "MCP Package Version"
Cohesion: 0.40
Nodes (4): ModelContextProtocol (2.2.0), ModelContextProtocol.AspNetCore (2.2.0), net8.0, Microsoft.NET.Sdk

### Community 121 - "PreviewDecisionHandler"
Cohesion: 0.18
Nodes (7): PreviewDecisionEvents, PreviewDecisionHandler, PreviewDecisionKind, Accept, Next, Prev, Reject

### Community 122 - "Overlap Detection"
Cohesion: 0.33
Nodes (5): OverlapDetectingCommand, FirstEntered, Name, Release, SawOverlap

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
Cohesion: 0.13
Nodes (11): GateProbe, Ping, Problem, DiscoveredSession, Pid, Stamp, DiscoveryResult, Candidates (+3 more)

### Community 136 - "ImplLoader.Load"
Cohesion: 0.15
Nodes (8): PipeNaming, LoadedImpl, AlcLeaksAfterDispose, Bytes, ImplFolder, LoadedAssembly, PdbBytes, DogfoodTests

### Community 138 - "Sandbox And Rail Guards"
Cohesion: 0.67
Nodes (4): QuerySandbox, RailSnapshot, SaveSyncGuard, TransactionGate

### Community 139 - "BridgeOptions"
Cohesion: 0.18
Nodes (8): BridgeOptions, Repo, RevitPid, RepoPath, ServeOptions, Port, Repo, RevitPid

### Community 140 - "External Command Dispatch"
Cohesion: 0.50
Nodes (4): ExternalCommandData (reflection-constructed), ExternalEvent (long-lived), HarnessEventHandler, PipeServer thread

### Community 144 - "Audit — WP-0.2b [sec] `harness_logs.file` closed enum; `harness_test` validated `filter`/`project`"
Cohesion: 0.29
Nodes (6): Audit — WP-0.2b [sec] `harness_logs.file` closed enum; `harness_test` validated `filter`/`project`, Findings, Rail probes, Re-audit after Amendment A1 (same auditor, 2026-11-06), Reproduced verification, Spec quality notes

### Community 145 - "Verification And Planning"
Cohesion: 0.67
Nodes (3): Live-verification log (§13), Phased plan A-D (§11), Unverified-assumptions register (A1-A20)

### Community 147 - "BufferSet"
Cohesion: 0.25
Nodes (6): BufferSet, IndexCount, Indices, PrimitiveCount, VertexCount, Vertices

### Community 150 - "Audit — WP-0.1 [sec] MCP `serve` transport hardening"
Cohesion: 0.29
Nodes (6): Audit — WP-0.1 [sec] MCP `serve` transport hardening, Findings, Rail probes (patched server on 51987, base server built from `git archive HEAD` on 51988), Re-audit after security-executor fix (same auditor, 2026-11-06), Reproduced verification, Spec quality notes

### Community 152 - "TargetResolution"
Cohesion: 0.29
Nodes (7): TargetResolution, ExitCode, Message, PipeName, Resolved, Session, TargetPid

### Community 153 - "system"
Cohesion: 0.12
Nodes (3): RvtDevHarness.Core, PreviewElementGeometry, PreviewOverlayModes

### Community 154 - "MeshChunk"
Cohesion: 0.33
Nodes (4): MeshChunk, Indices, Normals, Positions

## Knowledge Gaps
- **641 isolated node(s):** `Name`, `ShimLogDir`, `Label`, `Snippet`, `Allowed` (+636 more)
  These have ≤1 connection - possible missing edges or undocumented components. (Counts symbols only; 853 node(s) total have ≤1 connection when file, concept and rationale nodes are included.)
- **55 thin communities (<3 nodes) omitted from report** — run `graphify query` to explore isolated nodes.

## Suggested Questions
_Questions this graph is uniquely positioned to answer:_

- **Why does `CliEnvironment` connect `MCP Installation Deployment` to `Core Reload And Run`, `Unit Test Infrastructure`, `DiscoveredSession`, `SnippetPlumbing.Run`, `MCP Tool Integration CLI`, `Shim Installation Command`, `MCP Installation Tests`, `Status Reporting Gate Probe`, `RvtDevHarness.Protocol`, `Preview Scripted Commands`, `Skill Command`, `Snippet Building Testing`, `RunCommand.Run`, `RevitDiscovery.Discover`, `Logging Log Commands`, `Reload Run Command`, `Snippet Compilation`, `File Hashing Pipe Probing`, `Process Finder Lister`, `IProcessRunner`, `Build Command`, `Preview Command Tests`, `Config Resolver`, `ICommand`?**
  _High betweenness centrality (0.034) - this node is a cross-community bridge._
- **Are the 17 inferred relationships involving `CliEnvironment` (e.g. with `BuildCommandTests.SetUp()` and `ConfigCommandTests.SetUp()`) actually correct?**
  _`CliEnvironment` has 17 INFERRED edges - model-reasoned connections that need verification._
- **What connects `Name`, `ShimLogDir`, `Label` to the rest of the system?**
  _641 weakly-connected nodes found - possible documentation gaps or missing edges._
- **Should `Core Reload And Run` be split into smaller, more focused modules?**
  _Cohesion score 0.05112279025322503 - nodes in this community are weakly interconnected._
- **Why does `RvtDevHarness.Protocol` connect `RvtDevHarness.Protocol` to `Revit API And Sample Commands`, `ErrorResponse`, `RvtDevHarness.Tests.Unit`, `Hot Load Target Test`, `MCP ASP.NET Core Stack`, `RepoPolicy.Check`, `system_globalization`, `Phase 1 Design Decisions`, `system`, `Logging Log Commands`?**
  _High betweenness centrality (0.033) - this node is a cross-community bridge._
- **Should `Transaction Gate And Rail` be split into smaller, more focused modules?**
  _Cohesion score 0.08959899749373433 - nodes in this community are weakly interconnected._
- **Why does `SessionStamp` connect `SessionStamp` to `RvtDevHarness.Protocol`, `Preview Command Tests`, `Reload Run Command`, `DiscoveredSession`, `Preview Result Response`, `Snippet Building Testing`, `McpServerLauncher`, `SessionLocator.Locate`, `SessionLocation`, `RevitDiscovery.Discover`, `Status Reporting Gate Probe`, `Kernel Services HTTP Server`?**
  _High betweenness centrality (0.032) - this node is a cross-community bridge._