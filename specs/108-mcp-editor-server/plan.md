# Implementation Plan: In-Process MCP Editor Server

**Branch**: `108-mcp-editor-server` | **Date**: 2026-12-23 | **Spec**: [spec.md](./spec.md)

**Input**: Feature specification from `/specs/108-mcp-editor-server/spec.md`

## Summary

Add an **in-process MCP server** over local **Streamable HTTP** that exposes the running editor's
inspection and authoring surface while the gameplay screen is in **edit mode**. A small
frame-thread service owns the pending-call queue; the official MCP C# SDK and ASP.NET Core host
receive requests on transport threads and submit them to the service; `Shell` drains the queue once
per frame before the screen update. Every tool therefore executes on the game's frame thread and
goes through the existing editor write paths (`Spawning`, `Selection`, `ScenarioPanel`,
`AdventPanel`, `Undo`), so each edit is one step on the one undo history and inherits all existing
validation, capacity and selection rules. Cue and scenario payloads use the project's existing
**s-syntax** codec; whole-scenario writes are supported. The server is opt-in, loopback-only,
disabled by default, and exposes no play or runtime control.

## Technical Context

**Language/Version**: F# on .NET 10

**Primary Dependencies**: `ModelContextProtocol.AspNetCore` 2.5.0 (net10.0 target; depends on
`ModelContextProtocol`/`ModelContextProtocol.Core` 2.5.0 and adds the `Microsoft.AspNetCore.App`
framework reference), `System.Text.Json` (BCL, protocol/argument payloads only), existing `Prime`
codec, existing `world`/`state`/`editor` modules. No persisted data and no new storage.

**Storage**: none new. The server never writes files; scenario edits keep flowing through
`Project.persistFrame` and external edits through `Project.pollExternal`. Add s-syntax helpers in
`world/Project.fs` for a bare scenario-contents fragment and a standalone cue.

**Testing**: xUnit, headless (`dotnet test`). New `test/McpTests.fs` covers tool dispatch, queue/pump,
refusal paths, undo/redo, scenario round-trip/persistence, edit-mode gate, timeout/cancel and idle
allocation. A loopback protocol test starts the real host on an ephemeral/free port and uses the
SDK client (`HttpClientTransport`/`McpClient`) against a manually pumped service. `test/ProjectTests.fs`
gains s-syntax codec round-trips. No GPU or window is required; examples use `TestSupport.headless*`.

**Target Platform**: Linux desktop (same as the game); the transport is local loopback only.

**Project Type**: Desktop game with an in-engine editor.

**Performance Goals**: when enabled and idle, the per-frame cost is one empty-queue check with **0
allocations**; an enqueued call is served before that frame's screen update; tool work is off the
play path (the server only serves while editing).

**Constraints**: edit mode only; active-zone entity/zone-setting edits; one call = one undo step;
s-syntax for cue/scenario values; structured errors for authoring failures, never a process crash;
~5 s bounded wait with cancel-before-apply; no authentication; loopback binding; warning-free build
and green headless suite.

**Scale/Scope**: four small `mcp/` modules (`Wire`, `Tools`, `Service`, `Server`), small additions
to `world/Project.fs`, `world/Zone.fs` and `state/Command.fs`, wiring in `Program.fs`/`Shell.fs`,
one test file plus ProjectTests additions, and documentation (`docs/MCP.md`, `README.md`,
`docs/ARCHITECTURE.md`, `docs/EDITOR_DESIGN.md`).

## Constitution Check

*GATE: Must pass before Phase 0 research. Re-check after Phase 1 design.*

- **I. Minimalism** — PASS. The surface maps onto existing editor write paths and commands rather
  than introducing a second mutation model. Four small modules split only along the hard seams
  (JSON/codec, tool dispatch, queue/pump, HTTP host). One official SDK package replaces a hand-rolled
  protocol implementation (research D1); it adds no persistent state or new owner.
- **II. Fail Loudly** — PASS. Agent-supplied authoring errors are pre-validated and returned as
  structured `Result` errors, leaving state unchanged. Internal invariant failures stay fail-loud
  (the pump does not swallow them). A bind failure is reported and the game continues without MCP.
- **III. Spec-First** — PASS. This is `specs/108-mcp-editor-server`, tracing FR-001 through FR-023.
- **IV. Data-Oriented Architecture** — PASS. No new persistent data and no hot-path data churn; the
  queue exists only when enabled and carries requests, not per-frame state. Tool reads are built
  from the existing live structures on demand.
- **V. Minimise GC Pressure** — PASS. The idle pump allocates nothing; queue objects exist only per
  call; tool execution is off the play path. The `assertAllocatesNothing` idle test is part of the
  suite.
- **Narrative subsystem (N-I…N-V)** — N/A. No narrative-engine history/facts change; cue values are
  read/written through the existing codec only.

No violations. Complexity Tracking is empty.

## Project Structure

### Documentation (this feature)

```text
specs/108-mcp-editor-server/
├── plan.md                 # this file
├── research.md             # Phase 0 decisions (D1–D12)
├── data-model.md           # Phase 1 runtime model, codec additions, queue state machine
├── quickstart.md           # Phase 1 runnable validation guide
├── contracts/
│   └── mcp-editor.md       # transport, tool/resource surface, JSON conventions
├── checklists/
│   └── requirements.md     # /speckit-specify + clarify checklist
└── tasks.md                # /speckit-tasks
```

### Source Code (repository root)

```text
Sugoi.fsproj                 # add ModelContextProtocol.AspNetCore 2.5.0; compile mcp/* after editor/Editor.fs
world/Project.fs             # s-syntax helpers: encode/tryDecode scenario contents fragment and cue
world/Zone.fs                # capture/set base entity flags for an addressable ref (for EntityFlags)
state/Command.fs             # new EntityFlags command case (placeOf/apply/undo)
mcp/Wire.fs                  # JSON helpers, ref strings, transform quat/Euler, availability/physics/
                             #   trigger/actor/waypoint/prop JSON
mcp/Tools.fs                 # V1 tool catalog + dispatch, result/error envelope, resources, asset
                             #   catalogue, history labels
mcp/Service.fs               # pending-call queue, CAS state, ~5 s timeout/cancel, pump(canServe)
mcp/Server.fs                # Kestrel loopback + MCP SDK handlers, start/stop, pure CLI parse helper
Program.fs                   # pass argv to Shell
Shell.fs                     # call Server.parseArgs; start host; pump before update; stop on teardown
test/McpTests.fs             # headless tool/service/queue/loopback protocol tests (new)
test/ProjectTests.fs         # cue and scenario-contents s-syntax round-trip tests
test/Sugoi.Tests.fsproj      # compile McpTests.fs
docs/MCP.md                  # canonical tool/resource/client guide (new)
docs/ARCHITECTURE.md         # state-management note: MCP service owned by Shell, no module globals
docs/EDITOR_DESIGN.md        # active-zone/one-step-undo parity for the MCP surface
README.md                    # MCP overview, --mcp flag/port, edit-mode-only scope
```

**Structure Decision**: Single project, F#'s file-order model. `mcp/` sits after `editor/Editor.fs`
(tool dispatch calls `Spawning`/`Selection`/`ScenarioPanel`/`AdventPanel`/`Undo`) and before
`screen/`/`Shell.fs` (the host is wired and pumped from `Shell`). `mcp/Service.fs` takes
`canServe : bool`, `SharedState` and `byref<GameplayState>`, so it depends on no screen module and
is directly drivable headlessly. No state owner changes: production creates the service/host in
`Shell.run` only when `--mcp` is present; the game's state structs are unchanged.

Key wiring (details in [research.md](./research.md) and [data-model.md](./data-model.md)):

- `Program.fs` passes `argv` to `Shell.run`; `Shell` calls the pure `Mcp.Server.parseArgs` helper to
  resolve `--mcp` (default port `7317`) or `--mcp=<port>`. `Mcp.Server.start` starts Kestrel bound
  to `IPAddress.Loopback` with `MapMcp("/mcp")`; start failure is reported and the game continues
  without a server.
- `Shell` creates `Mcp.Service` only when the server starts. In the frame loop, after the frame value
  is built and **before** `ScreenManager.update`, it computes
  `canServe = manager.Active = ScreenKind.Gameplay && manager.Gameplay.Editing` and calls
  `Mcp.Service.pump canServe service manager.Shared &manager.Gameplay`.
- Pumping before update means an MCP scenario edit is persisted by `Project.persistFrame` in the
  same frame and a scene edit is drawn that frame. When `canServe` is false, the pump still drains
  and answers queued calls with a structured edit-mode error.
- The server is stopped/disposed during teardown before the GPU teardown.
- Tests create a `Mcp.Service` directly and call `Mcp.Tools`/`pump` against `TestSupport` states, or
  start `Mcp.Server` on a free loopback port and pump until the MCP client call completes.

## Complexity Tracking

No constitutional exceptions. The one added dependency and ASP.NET Core framework reference are the
transport binding for the standard MCP Streamable HTTP protocol; research D1 records why a hand-rolled
HTTP/JSON-RPC server was rejected.
