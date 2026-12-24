---
description: "Task list for In-Process MCP Editor Server"
---

# Tasks: In-Process MCP Editor Server

**Input**: Design documents from `/specs/108-mcp-editor-server/`

**Prerequisites**: [plan.md](./plan.md), [spec.md](./spec.md), [research.md](./research.md), [data-model.md](./data-model.md), [contracts/mcp-editor.md](./contracts/mcp-editor.md), [quickstart.md](./quickstart.md)

**Tests**: Required by spec FR-022; each user-story phase includes test tasks. Write the tests before the
corresponding implementation and confirm they fail first.

**Organization**: Tasks are grouped by user story so each increment is independently testable.

## Format: `[ID] [P?] [Story] Description`

- **[P]**: Can run in parallel (different files, no dependency on incomplete tasks)
- **[Story]**: `US1`–`US4` from `spec.md`; absent for Setup, Foundational and Polish phases
- Exact file paths are given in every description

---

## Phase 1: Setup (Shared Infrastructure)

**Purpose**: Add the transport dependency and module skeletons without changing behaviour.

- [X] T001 Add `ModelContextProtocol.AspNetCore` 2.5.0 to `Sugoi.fsproj` and confirm `dotnet restore` succeeds on net10.0 (no `ModelContextProtocol.Core`/`AspNetCore` version conflicts).
- [X] T002 Create module skeletons `mcp/Wire.fs`, `mcp/Tools.fs`, `mcp/Service.fs`, `mcp/Server.fs`, and `test/McpTests.fs`; register the four `mcp/` files in `Sugoi.fsproj` after `editor/Editor.fs` and before `screen/MainMenuScreen.fs`, and add `McpTests.fs` to `test/Sugoi.Tests.fsproj`; build with 0 warnings.

---

## Phase 2: Foundational (Blocking Prerequisites)

**Purpose**: Shared codecs, JSON/ref/transform wire types, the frame-thread queue, the transport host and
the test seam. **No user story begins until this phase completes.**

- [X] T003 [P] Add public s-syntax helpers to `world/Project.fs` — `encodeContents`, `tryDecodeContents`, `encodeCue`, `tryDecodeCue` over the existing `ContentsDto`/`Cue.Cue` codec — and add round-trip + malformed/out-of-range tests to `test/ProjectTests.fs` (bare contents fragment; cue authored and run-state strings).
- [X] T004 [P] Implement `mcp/Wire.fs`: `System.Text.Json` helpers, entity-ref string encode/decode (`<kind>:<index>:<generation>:<epoch>`), transform quaternion/Euler conversion (both output fields, conflict error), availability/physics/entity-state JSON encoders used by later tools (value codecs only — `mcp/Tools.fs` owns the result/error envelope).
- [X] T005 [P] Implement `mcp/Service.fs`: `PendingCall` queue, 0/1/2 CAS state machine, ~5 s injectable timeout with cancel-before-apply, `pump canServe shared state` with edit-mode error drain, ordered execution, and an allocation-free empty path.
- [X] T006 Implement `mcp/Tools.fs` foundational scaffolding: tool/resource metadata table types, the `invoke` dispatch entry returning `Result<string,string>`, result envelope helpers, and `resources` catalog; leave domain handlers for story phases.
- [X] T007 Implement `mcp/Server.fs` host: Kestrel bound to `IPAddress.Loopback`, `AddMcpServer().WithHttpTransport()` with `MapMcp("/mcp")`, `WithListToolsHandler`/`WithCallToolHandler`/`WithListResourcesHandler`/`WithReadResourceHandler`, `start`/`stop`, clear logging, and bind-failure reporting via `Diagnostics.reportf` returning no host.
- [X] T008 Add foundational tests to `test/McpTests.fs`: wire refs/transform round-trips and conflict/availability/physics errors; service pump ordering, next-pump (one-frame) service latency, edit-mode drain, timeout cancellation, timeout-vs-claim race, two concurrent submits completing in arrival order without interleaving, abandoned/cancelled call never applied, idle `assertAllocatesNothing`; loopback `initialize` + `tools/list` via SDK `McpClient`/`HttpClientTransport` with a manually pumped headless service, and a closed client connection leaving the service healthy.

**Checkpoint**: transport, queue and wire types are ready; tool stories can begin.

---

## Phase 3: User Story 1 - Inspect and edit the live editor (Priority: P1) 🎯 MVP

**Goal**: An agent can inspect and edit the live editor (editor state, zones, entities, cue, advents)
with refs, active-zone/selection parity, validation and one-step undo/redo.

**Independent Test**: Headless: read state/zones/entities, spawn/transform/flags/duplicate/delete/cue,
assert state and exactly one history step per accepted call, undo/redo; then exercise the same calls
through the loopback host.

### Tests for User Story 1

- [X] T009 [US1] Add headless tests to `test/McpTests.fs` for US1 editor/zone/entity tools: `get_state`, `get_history`, `undo`/`redo`, `list_zones`/`get_zone`, zone add/switch/delete/light/sky/environment, spawn actor/prop/waypoint/trigger, delete/duplicate/rename/transform/flags/actor physics/availability/trigger/link/player, and imported environment parts (list/ref epoch, transform/delete/duplicate/flags, stale epoch, scene-only non-persistence); assert one undo step, undo/redo, selection parity, capacity/stale/ambiguous/active-zone errors, non-active-zone reads, `persisted:false`, reads leaving history unchanged; then call `get_state`/`spawn_actor`/`undo` through the loopback host via the SDK client against a pumped headless service.
- [X] T010 [US1] Add headless tests to `test/McpTests.fs` for US1 cue/advent tools: `get_cue`/`set_cue`/`set_trigger_cue` s-syntax round-trip, malformed rejection, `executing` read and authored replacement, trigger cue updates, and `list_advents`/`add_advent`/`remove_advent` exact-name/one-step rules; assert scene edits report `persisted:false` and reads leave history unchanged.

### Implementation for User Story 1

- [X] T011 [US1] Add `EntityFlags` (enabled/visible/selectable/draggable) to `world/Zone.fs` with `captureFlags`/`setFlags` over actor/prop/part/waypoint/trigger, and add the `EntityFlags` command case to `state/Command.fs` (`placeOf`, `apply`, `undo`) so flag edits are one undo step.
- [X] T012 [US1] Implement editor read/history and zone tools in `mcp/Tools.fs`: `get_state`, `get_history`, `undo`, `redo`, `list_zones`, `get_zone`, `add_zone`, `switch_zone`, `delete_zone`, `set_zone_environment`, `set_zone_light`, `set_zone_skydome`; use existing `Undo`/`GameplayState`/zone helpers and return `persisted:false` for scene edits.
- [X] T013 [US1] Implement entity lifecycle tools in `mcp/Tools.fs`: `list_entities`, `get_entity`, `spawn_actor`, `spawn_prop`, `spawn_waypoint`, `spawn_trigger`, `delete_entity`, `duplicate_entity`, covering imported environment parts for list/get/delete/duplicate (no spawn-part tool; stale-epoch/active-zone validation), with asset/capacity validation, editor selection parity, returned refs and `persisted:false`.
- [X] T014 [US1] Implement entity property tools in `mcp/Tools.fs`: `rename_entity`, `set_transform`, `set_entity_flags`, `set_actor_physics`, `set_availability`, `set_trigger`, `link_waypoint`, `set_player`, covering parts for rename/transform/flags (environment kind refused, stale epoch errors), using `Selection`/`Undo`/`Command` paths, partial-update semantics, validated ranges, structured errors and `persisted:false`.
- [X] T015 [US1] Implement cue and advent tools in `mcp/Tools.fs`: `get_cue`, `set_cue`, `set_trigger_cue`, `list_advents`, `add_advent`, `remove_advent`; use `Project.encodeCue`/`tryDecodeCue`, reject run-state inputs, report `executing`, use `AdventPanel.commit`/`Undo.commit (SetCue ...)`, return `persisted:false`, and keep reads history-free.

**Checkpoint**: US1 is functional and independently testable; every edit is one undo step.

---

## Phase 4: User Story 2 - Author a whole scenario in s-syntax (Priority: P1)

**Goal**: An agent can list/read scenarios (including unregistered ones), write a whole scenario from
bare s-syntax, and register/fork/clear/delete with automatic persistence.

**Independent Test**: Headless + temp directory: read a registered scenario, round-trip unchanged,
edit and install, assert library order, automatic manifest write, undo/redo persistence, unregistered
`registered:false`, mid-run register refusal, fork/capacity behaviour and malformed rejection.

### Tests for User Story 2

- [X] T016 [US2] Add headless scenario tests to `test/McpTests.fs`: `list_scenarios`/`get_scenario` (registered, unregistered, absent; no-contents unregistered), `add`/`clear`/`delete` including blank/duplicate add, clear of unregistered, delete of absent, register of absent name, `set_scenario_contents` create/replace/order and malformed/out-of-range refusal, `register_scenario` mid-run guard, `fork_scenario` capacity/undo, whole-scenario round-trip, `withTempDir` persistence + undo/redo with `persisted` flags, and reads leaving history unchanged.

### Implementation for User Story 2

- [X] T017 [US2] Implement scenario read tools `list_scenarios` and `get_scenario` in `mcp/Tools.fs`: ordered names, `registered` state, bare contents via `Project.encodeContents`, and no-contents success for named-unregistered entries.
- [X] T018 [US2] Implement scenario write tools `add_scenario`, `clear_scenario`, `delete_scenario`, `register_scenario`, `fork_scenario`, `set_scenario_contents` in `mcp/Tools.fs`: use `ScenarioPanel.commit/fork`, `ScenarioRegistry`, `Project.tryDecodeContents`, `ScenarioPanel.canFile`; validate trimmed non-empty and non-duplicate add, registered-only clear, existing-name-only register, absent-name delete/fork errors, and `canFile`; report `persisted:true` for library edits and `persisted:false` for fork scene edits.

**Checkpoint**: US1 and US2 work independently; scenario edits auto-persist through existing code.

---

## Phase 5: User Story 3 - Know the vocabulary and see failures (Priority: P2)

**Goal**: Agents can look up asset IDs/clips/morphs/portraits/audio, the cue vocabulary and argument
shapes, and recent diagnostics, plus read the MCP resources.

**Independent Test**: Headless: call `list_assets`/`get_asset`, `get_cue_reference` and `get_diagnostics`
against a fabricated asset manager and diagnostics sink; read every `sugoi://` resource through the
loopback host.

### Tests for User Story 3

- [X] T019 [US3] Add headless tests to `test/McpTests.fs` for asset catalogue (actors with clips/all morph names/manual subset/portraits, human-facing names for environments/props/music/sounds, unknown id), cue-reference content covering authored cue cases and run-state forms, diagnostics reports/total, each resource URI's content, and resources leaving history unchanged.

### Implementation for User Story 3

- [X] T020 [US3] Implement `list_assets`, `get_asset` and `get_diagnostics` in `mcp/Tools.fs` from `SharedState.Assets` and `Diagnostics`; sort ids, expose human-facing names for actors/environments/props/music/sounds, actor clips, all morph names plus the manual/cue-addressable subset and portrait expressions, and recent diagnostics messages/counts/total; unknown asset ids error.
- [X] T021 [US3] Add the maintained cue reference text in `mcp/Tools.fs`, implement `get_cue_reference`, and implement resource reads for `sugoi://state`, `sugoi://project`, `sugoi://assets`, `sugoi://diagnostics`, `sugoi://cue-reference` via the same frame-thread queue as tools.
- [X] T022 [US3] Wire resource list/read metadata and handlers in `mcp/Server.fs` (`WithListResourcesHandler`/`WithReadResourceHandler`) so resource URIs, mime types, names and descriptions are discoverable and reads share the tool error/envelope path.

**Checkpoint**: US3 works; agents can discover valid vocabulary before authoring.

---

## Phase 6: User Story 4 - Local, opt-in, edit-mode only (Priority: P2)

**Goal**: The endpoint is optional, loopback-only, edit-mode-only, and failure-safe; no gameplay
control exists.

**Independent Test**: Headless + loopback: parse `--mcp`/`--mcp=<port>` (default 7317, invalid port
reported/disabled), assert no host when disabled, play/main-menu calls return structured errors with
no state change, a busy port reports and continues, and the endpoint binds loopback; catalog contains
no play/runtime/audio tools.

### Tests for User Story 4

- [X] T023 [US4] Add tests to `test/McpTests.fs` for CLI parsing (`--mcp`, `--mcp=port`, invalid port), no-server-when-disabled, edit-mode gate (play/main-menu refusal and zero state/history change), busy-port bind failure reporting with no host, loopback binding and an edit-mode-gated `tools/call` via SDK client, a closed/abandoned caller leaving state and service healthy, two concurrent clients preserving per-call atomicity, and absence of play/runtime/audio tools in the catalog.

### Implementation for User Story 4

- [X] T024 [US4] Add pure `--mcp[=port]` parsing in `mcp/Server.fs` (default 7317, valid 1..65535, testable `parseArgs`) and call it from `Shell.run` with `argv` passed from `Program.fs`; start the host only when requested, print `MCP: listening on http://127.0.0.1:<port>/mcp`, or report a bind/parse failure and continue without a server.
- [X] T025 [US4] Wire the service in `Shell.fs`: create `Mcp.Service` only when the host started; each frame after building `frame` and before `ScreenManager.update`, compute `canServe = manager.Active = ScreenKind.Gameplay && manager.Gameplay.Editing` and call `Mcp.Service.pump canServe service manager.Shared &manager.Gameplay`; stop/dispose the host during teardown before GPU teardown.

**Checkpoint**: The server is local, opt-in, edit-only and safe to fail; all four stories work.

---

## Phase 7: Polish & Cross-Cutting Concerns

**Purpose**: Documentation, final contract review and validation across stories.

- [X] T026 [P] Write `docs/MCP.md`: start option and default port, loopback/edit-only scope, client config example, full tool/resource surface, s-syntax cue/scenario formats, active-zone/selection/undo rules, persistence semantics and timeout behaviour.
- [X] T027 [P] Update `README.md` with an MCP overview/link and `--mcp` usage; update `docs/ARCHITECTURE.md` (Shell-owned service/queue, no module globals, edit-only) and `docs/EDITOR_DESIGN.md` (MCP follows editor write paths, active-zone and one-step undo parity).
- [X] T028 Run `dotnet build` (expect **0 warnings**) and `dotnet test test/Sugoi.Tests.fsproj` (expect the full headless suite green); fix any failures/warnings; walk through the automated scenarios in `quickstart.md`.
- [X] T029 Review `mcp/Tools.fs` and `mcp/Server.fs` against `contracts/mcp-editor.md`: tool/resource names and JSON shapes match, no module-level mutable state, no play/runtime/audio tools, errors use the structured envelope, and the idle pump remains allocation-free.

---

## Dependencies & Execution Order

### Phase dependencies

- **Setup (Phase 1)**: T001 → T002; no user story starts before T002.
- **Foundational (Phase 2)**: T003, T004, T005 are `[P]` after T002; T006 depends on T004/T005; T007 depends on T005/T006; T008 depends on T003–T007. **Blocks all stories.**
- **US1 (Phase 3)**: after T008; T011 before T013/T014 (flags command); T012–T015 edit `mcp/Tools.fs` sequentially.
- **US2 (Phase 4)**: after T008 and T003; T017/T018 edit `mcp/Tools.fs` after US1 or on its own branch; scenario mutation relies on US1's `Undo` integration and `persisted` convention.
- **US3 (Phase 5)**: after T008/T006; `sugoi://state`/`assets` resources reuse US1/US2 reads, so complete after T012/T018; T019–T022 edit `test/McpTests.fs`/`mcp/Tools.fs`/`mcp/Server.fs`.
- **US4 (Phase 6)**: after T007 (host) — implementation can proceed alongside US1–US3 (different files: `Program.fs`/`Shell.fs`/`mcp/Server.fs`); its test task edits `test/McpTests.fs`, so run after that file's other tasks.
- **Polish (Phase 7)**: after all stories.

### Within each story

- Tests (T009/T010, T016, T019, T023) are written first and must fail before implementation.
- Command/helper additions (T011) precede tools that call them (T013/T014).
- Tool handler tasks on the same file run sequentially; do not run two `mcp/Tools.fs` tasks in parallel.
- Same for `test/McpTests.fs` test tasks.

### Parallel opportunities

- `[P]` foundational work: T003 (`Project.fs`/`ProjectTests.fs`), T004 (`mcp/Wire.fs`), T005 (`mcp/Service.fs`).
- `[P]` documentation tasks: T026 (`docs/MCP.md`) and T027 (`README.md`/`docs/ARCHITECTURE.md`/`docs/EDITOR_DESIGN.md`).
- US4 implementation (T024/T025) can be developed alongside US1–US3 tool work after T007, provided `test/McpTests.fs` edits are serialised.

---

## Parallel Example: Foundational Setup

```text
Task T003: Add s-syntax helpers and ProjectTests round-trips in world/Project.fs, test/ProjectTests.fs
Task T004: Implement wire/codec helpers in mcp/Wire.fs
Task T005: Implement queue/pump/timeout in mcp/Service.fs
```

```text
Task T026: Write docs/MCP.md
Task T027: Update README.md, docs/ARCHITECTURE.md, docs/EDITOR_DESIGN.md
```

---

## Implementation Strategy

### MVP first

1. Complete Phase 1 and Phase 2.
2. Complete Phase 3 (US1) — this delivers the core inspect/edit/undo surface.
3. Complete US4's wiring (T024/T025) to make that surface reachable from the running game, then validate with the loopback client. This is the smallest runnable MCP MVP.
4. Stop and validate US1 against the headless + loopback tests before expanding.

### Incremental delivery

1. Foundation + US1 → live editor inspect/edit (MVP with US4 wiring).
2. Add US2 → whole-scenario s-syntax authoring and automatic persistence.
3. Add US3 → asset/cue vocabulary and diagnostics/resources.
4. Add US4 tests/scope validation if not already wired.
5. Polish documentation and verify warning-free build + headless suite.

---

## Notes

- `[P]` tasks touch different files and have no unfinished dependencies; never parallelise two tasks that edit `mcp/Tools.fs` or `test/McpTests.fs`.
- Every mutation task must keep one-call/one-undo-step semantics and active-zone restrictions.
- Tests must not open a GPU/window; loopback tests use a manually pumped headless service.
- Warning-free `dotnet build` and the full headless suite are completion gates.

---

## Phase 8: Convergence

- [X] T030 Ensure a capacity-refused `fork_scenario` returns a structured error without adding a repeating game diagnostic: pre-check fork room for the MCP path or add a quiet materialise/fork path while keeping the editor panel's existing report; add a test asserting the diagnostics count is unchanged on refusal per FR-017 (contradicts).
- [X] T031 Make an identical `set_trigger_cue` write consistent with FR-018/SC-002: compare the authored cue first and report `changed:false` with 0 undo steps (or commit exactly one `TriggerSet` step); add a regression test for the identical-cue case per FR-018, SC-002 (partial).
- [X] T032 Complete the cue reference with authored `[AwaitPeriod <period>]` and `[AwaitClock <day> <period>]` argument shapes and their valid vocabulary; extend the cue-reference test to cover every authored cue operation per FR-016 (partial).
- [X] T033 Return `get_cue_reference` through the documented JSON tool result envelope (`{ "ok": true, "text": ... }`) while keeping `sugoi://cue-reference` as raw cue-reference text; update the MCP tests and docs per plan D9, contracts/mcp-editor.md (contradicts).
- [X] T034 Complete the static tool input schemas: add nullable `ref` to `set_player`, nullable `next` to `link_waypoint`, and allow `availability` as string `"Always"` or object in `set_availability`/`set_trigger`; add schema assertions per plan D9, contracts/mcp-editor.md (partial).
- [X] T035 Strengthen scenario verification: round-trip a rich scenario (staging light/skydome/props, actor physics/availability, chained waypoints, trigger cues, scenario cue and authored order) through `set_scenario_contents`/`get_scenario`, and assert malformed/out-of-range refusals leave `project.manifest` unchanged in a temp dir per SC-003, FR-013 (partial).
