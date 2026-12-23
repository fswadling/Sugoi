# Implementation Plan: Move Module Globals into Owned State

**Branch**: `105-move-globals-to-state` | **Date**: 2026-12-23 | **Spec**: [spec.md](./spec.md)

**Input**: Feature specification from `/specs/105-move-globals-to-state/spec.md`

## Summary

Remove the audited module-level mutable state outside `core/Diagnostics.fs` and give each value an owned
home, following the readership rule from `specs/069-state-ownership-boundary`:

- `GameplayScreen.lastPinned` → `GameplayState.PinnedEnvironment`.
- `world/Project.fs`'s six persistence/watch fields → a reference-typed `Project.Store` on
  `GameplayState.Project`, passed explicitly to `load`/`persist`/`persistFrame`/`pollExternal`.
- `Inspector`'s transform readout cache and scheduled-entity marker → `EditorState`.
- `CueTree.rowsCache` → `EditorState.CueRows`; the `Row` type and cache move to a small `state/CueView.fs`
  compiled before `EditorState`.
- `DebugOverlay`'s escalation flag and cached strings → `DebugOverlay.State` on `ScreenManager.Overlay`.
- `Gpu.stats` / `Texture.stats` → a per-load `LoadTiming` on the environment/prop `PendingUpload` cursor,
  passed into the GPU/texture creation calls; creations outside a measured load pass `None`.
- `Texture.preloadImageDep` (lazy) → explicit `Texture.initNative ()` called once at startup.
- `core/Diagnostics.fs` stays the one deliberate process-global report sink (clarified exception).

This is a relocation and explicit ownership change, not a redesign: observable behaviour, persistence
semantics, rendering output and the existing test suite stay unchanged. No new state layer, no
`SharedState` expansion, and no hot-path rework. One small module (`state/CueView.fs`) and one compile-order
entry are added; everything else moves into existing modules/records.

## Technical Context

**Language/Version**: F# / .NET 10 (`net10.0`)

**Primary Dependencies**: none new — existing `System.Collections.Generic`, `SDL3-CS`, `Prime` and the
current GPU/texture/asset modules.

**Storage**: `project.manifest` (Prime s-syntax) — semantics unchanged; only its watch state's owner
changes to `Project.Store`.

**Testing**: xUnit headless (`dotnet test`) for persistence/store isolation, per-state cache isolation
and existing suites; a device walkthrough for the Inspector, cue tree, debug overlay, load timing and
image decode. No new source-scanning test (clarification); a one-time source audit verifies the rule.

**Target Platform**: Linux desktop (SDL3 + ImGui)

**Project Type**: single-project desktop game with an in-engine editor

**Performance Goals**: no hot-path regression — the per-frame pinned-environment check, Inspector readout,
cue-row cache and overlay cache keep the same work/allocation profile; `PinnedEnvironment` replaces a
module lookup with a struct field, and the mutable editor cache fields avoid copying the whole
`EditorState` on each draw.

**Constraints**:
- No module-level `let mutable`, mutable module-level collection or mutable module-level `lazy` outside
  `core/Diagnostics.fs` (FR-001, SC-001).
- No new state-container category; `SharedState` gains nothing (FR-010).
- No module cycle or cluster-order change; the one new module `state/CueView.fs` compiles before
  `state/EditorState.fs` and depends only on `world/Cue.fs` (FR-010).
- Per-load timing is a fresh object per measured load; nothing carries over between loads (FR-007).
- Project persistence behaviour is unchanged (FR-003, SC-003).
- Existing build warning-free and suite green with no device (FR-012, SC-005).
- `Diagnostics` behaviour and API unchanged (FR-009, FR-011).

**Scale/Scope**: 1 new module (`state/CueView.fs`), ~12 source files, `Sugoi.fsproj` (one line),
`test/ProjectTests.fs` + `test/GameplayStateTests.fs`, and 3 docs (`ARCHITECTURE.md`,
`PROJECT_STRUCTURE.md`, `Diagnostics.fs` header).

## Constitution Check

*GATE: Must pass before Phase 0 research. Re-check after Phase 1 design.*

| Principle | Check | Result |
|-----------|-------|--------|
| I. Minimalism | Reuse existing state records and the existing asset cursor; no new abstraction layer or service locator. The only new module is a small `CueView` holding a moved `Row` type and its cache alias. | PASS |
| II. Fail Loudly | Behaviour is unchanged. The only new failure path is the existing preload's `File.Exists` guard; no guard is weakened. Missing project file/damaged file rules are untouched. | PASS |
| III. Spec-First | `specs/105-move-globals-to-state/spec.md` is ratified (clarified) before code. | PASS |
| IV. Data-Oriented Architecture | State stays in records/structs; `GameplayState` and `EditorState` remain structs, `Project.Store` and `DebugOverlay.State` are records with mutable fields, timing stats stay mutable records; no inheritance or object graph. | PASS |
| V. Minimise GC Pressure | Per-frame paths keep the same caches; no new per-frame allocation. `Project.Store`, `DebugOverlay.State` and `LoadTiming` are created once per state/load, not per frame. `PinnedEnvironment` is a struct field. | PASS |
| N-III. Closed Vocabulary | Not engaged — no cue/narrative vocabulary change; `Row` moves, its shape is unchanged. | PASS |
| N-V. Testing is the Authoring Tool | Not engaged — pure editorial/state ownership; existing headless suites plus store isolation cover the change. | PASS |

No violations. Complexity Tracking is empty.

**Post-Phase 1 re-check**: PASS. The design moves types only to their existing earlier modules, adds one
small view module before `EditorState`, and threads explicit values through existing call paths; no
cycle, no new state category, no behaviour change.

## Project Structure

### Documentation (this feature)

```text
specs/105-move-globals-to-state/
├── plan.md                         # This file
├── research.md                     # Phase 0 output
├── data-model.md                   # Phase 1 output
├── quickstart.md                   # Phase 1 output
├── contracts/
│   └── state-ownership.md          # Phase 1 output — ownership map + signatures
├── checklists/
│   └── requirements.md             # Specification quality checklist (already written)
└── tasks.md                        # Phase 2 output (/speckit-tasks)
```

### Source Code (repository root)

```text
world/
├── Project.fs          # add Store (mutable record) + createStore; load/persist/persistFrame/
│                       #   pollExternal take the store; remove the six module mutables; loadFrom/saveTo unchanged
└── Assets.fs           # add LoadTiming; PendingUpload.Timing; newCursor builds fresh timing;
                        #   advanceCursor/printLoad use it; thread texture stats through
                        #   acquireTexture/resolveMaterial/materialFor; loadTexture/eager actor pass None

render/
├── Gpu.fs              # remove stats/resetUploadStats/uploadStats; add createUploadStats;
                        #   UploadBatch.Stats; stats option on beginUpload/createBuffer/
                        #   uploadBufferOnce/createStorageBuffer; batch internals use batch.Stats
├── Texture.fs          # remove stats/resetLoadStats/loadStats; add createLoadStats;
                        #   createFromDecoded takes TextureLoadStats option;
                        #   preloadImageDep -> initNative (); decode no longer dereferences lazy
├── Mesh.fs             # create takes UploadStats option; pass to createBuffer/uploadBufferOnce
├── StaticMesh.fs       # pass batch.Stats to createBuffer (batch already threaded)
├── Skydome.fs          # createBuffer/beginUpload pass None
├── Ui.fs               # createBuffer passes None
├── InstanceBuffer.fs   # ensure createBuffer passes None
└── DebugOverlay.fs     # State record + createState; draw takes state; remove seven module mutables

state/
├── CueView.fs          # NEW: Row ([<Struct>], moved from CueTree) + Cache + createCache
├── EditorState.fs      # add mutable TransformCache/TransformText/ScheduledRef and CueRows : CueView.Cache;
│                       #   initialise in create
├── GameplayState.fs    # add mutable PinnedEnvironment : string voption and Project : Project.Store;
│                       #   initialise in create
└── SharedState.fs      # UNCHANGED (no new members)

editor/
├── Inspector.fs        # remove module mutables; transformLines uses Editor fields; drawAvailability
│                       #   takes/returns the scheduled marker; write back to EditorState
├── CueTree.fs          # remove Row definition and rowsCache; open CueView; rowsFor/drawTree take the cache
└── CueEditor.fs        # drawCue passes state.Editor.CueRows to CueTree.drawTree

screen/
├── GameplayScreen.fs   # lastPinned -> state.PinnedEnvironment; pass state.Project to Project functions
└── ScreenManager.fs    # add Overlay : DebugOverlay.State; init it; pass gameplay.Project to Project.load

core/
└── Diagnostics.fs      # header only: document the deliberate process-global exception

Shell.fs                # call Texture.initNative () before ScreenManager.init; DebugOverlay.draw manager.Overlay fps

Sugoi.fsproj            # insert state/CueView.fs before state/EditorState.fs

test/
├── ProjectTests.fs     # explicit Project.Store per test; add store-isolation assertion
└── GameplayStateTests.fs # add per-state isolation assertion (distinct CueRows/transform/scheduled/
                        #   PinnedEnvironment/Project across two created states)

docs/
├── ARCHITECTURE.md     # §State management: ownership rule + Diagnostics exception
└── PROJECT_STRUCTURE.md# list state/CueView.fs; update state descriptions
```

**Structure Decision**: keep the single-project layout and the existing cluster order
`core → physics → render → audio → world → state → editor → screen → Shell → Program`. `world/Project.fs`
compiles before `state/GameplayState.fs`, `render/Gpu.fs` and `Texture.fs` compile before
`world/Assets.fs`, and `render/DebugOverlay.fs` compiles before `screen/ScreenManager.fs`, so all new
record references are valid. `state/CueView.fs` is the only new module and sits immediately before
`state/EditorState.fs`; it depends only on `world/Cue.fs`, so it creates no cycle and no cluster reorder.

## Phase 0: Outline & Research

Research questions extracted from the spec and the current code:

1. Whether `Diagnostics` can be moved without a broad architectural change (resolved: leave it, the
   documented process-global exception).
2. How to own the GPU/texture timing per load without changing every creation call to allocate or
   thread a global (resolved: `LoadTiming` on `PendingUpload`, `UploadBatch.Stats`, explicit option on the
   few creation functions; eager/startup creation passes `None`).
3. How the project watch store's identity should behave across `GameplayState` copies (resolved:
   reference-typed `Project.Store`, explicit parameter).
4. Where the Inspector/Editor caches belong and how to mutate them without copying the large
   `EditorState` every frame (resolved: mutable fields on `EditorState`; `drawAvailability` returns its
   next marker because its local commit closure cannot capture a byref).
5. How the Cue tree's `Row` type and cache can be owned by `EditorState` under F# compile order
   (resolved: `state/CueView.fs` before `EditorState`; `CueTree` opens it and takes the cache).
6. Where engine-wide overlay state belongs (resolved: `DebugOverlay.State` on `ScreenManager`).
7. How to make the native image preload explicit and ordered before the first decode (resolved:
   `Texture.initNative ()` in `Shell.run` before `ScreenManager.init`).
8. What tests and docs must change (resolved: explicit `Project.Store` in `ProjectTests` plus isolation;
   docs/headers; no source-scan test; one-time audit).

Findings and decisions are in [research.md](./research.md).

## Phase 1: Design & Contracts

### Data model

The before/after type shapes, function signatures, ownership map and validation rules are in
[data-model.md](./data-model.md):

- `Project.Store` and the store-taking project functions.
- `GameplayState` additions (`PinnedEnvironment`, `Project`).
- `CueView.Row`/`Cache` and the `EditorState` additions.
- `DebugOverlay.State`, `Gpu.UploadStats`/`UploadBatch.Stats`, `Texture.TextureLoadStats`,
  `Assets.LoadTiming`/`PendingUpload.Timing`, and `Texture.initNative`.

### Interface surfaces

This is an internal ownership change with no external API. The ownership contract and signatures are in
[contracts/state-ownership.md](./contracts/state-ownership.md). Key points:

- The ownership map for every former global.
- The function signatures for `Project`, `CueView`, `DebugOverlay`, `Gpu` and `Texture`.
- The invariants: per-state isolation, shared project store on `GameplayState` copies, fresh per-load
  timing, no cycle/cluster reorder, unchanged `SharedState` and `Diagnostics`.

### Validation guide

Headless checks, the one-time source audit, the device walkthrough and the expected behaviours are in
[quickstart.md](./quickstart.md).

## Implementation Phases

### Phase A — Gameplay/editor caches (US1, P1)

1. `screen/GameplayScreen.fs` + `state/GameplayState.fs`: remove `lastPinned`; add
   `mutable PinnedEnvironment : string voption`, initialise `ValueNone`, and read/write it in
   `GameplayScreen.update`.
2. `state/CueView.fs`: add the new module with the `Row` record (moved from `editor/CueTree.fs`), the
   `Cache` dictionary alias and `createCache`; insert it before `state/EditorState.fs` in
   `Sugoi.fsproj`.
3. `editor/CueTree.fs`: delete the `Row` definition and `rowsCache`; `open CueView`; make `rowsFor` and
   `drawTree` take a `CueView.Cache` parameter; keep the cache keyed by drawing surface.
4. `editor/CueEditor.fs`: pass `state.Editor.CueRows` to `CueTree.drawTree` (both the Cue panel and the
   trigger's inline editor go through `drawCue`).
5. `state/EditorState.fs`: add `mutable TransformCache`, `mutable TransformText`,
   `mutable ScheduledRef`, `CueRows : CueView.Cache`; initialise in `create`.
6. `editor/Inspector.fs`: remove the three module-level mutables; `transformLines` reads/writes the
   editor's cache fields (take `&state.Editor`); `drawAvailability` takes the current marker and returns
   the next (avoid capturing a byref in its local commit closure), and the panel writes the field back.
7. `test/GameplayStateTests.fs`: add a focused headless assertion that two `GameplayState.create`/
   `EditorState.create` values have distinct `CueRows`, transform/scheduled state, `PinnedEnvironment`
   and `Project` store.
8. Checkpoint: build and run the existing `CueTests`/`CuePanelTests`/`MusicCueTests` and the new
   isolation assertion; confirm no module-level Inspector/CueTree/GameplayScreen mutable remains.

### Phase B — Project persistence store (US2, P2)

1. `world/Project.fs`: add `type Store` with the six mutable fields and `createStore ()` (LastAttempted
   starts as the same reference as LastWritten); remove the six module-level mutables; change
   `load`/`persist`/`persistFrame`/`pollExternal` to take the store; keep `loadFrom`/`saveTo`/`pollEnabled`
   unchanged.
2. `state/GameplayState.fs`: add `Project : Project.Store` and initialise `Project.createStore ()` in
   `create`.
3. `screen/ScreenManager.fs`: `init` calls `Project.load gameplay.Project` to seed `Scenarios`.
4. `screen/GameplayScreen.fs`: pass `state.Project` to `Project.persistFrame` and
   `Project.pollExternal`.
5. `test/ProjectTests.fs`: construct a local store in each watch/persist test and pass it; keep
   `loadFrom`/`saveTo`/`pollEnabled` calls unchanged; add a focused assertion that two stores do not
   interfere and that a `GameplayState` copy shares its store reference.
6. Checkpoint: build and run `ProjectTests`; confirm persistence/retry/reload semantics unchanged.

### Phase C — Engine state, per-load timing and preload (US3, P3)

1. `render/DebugOverlay.fs`: replace the seven module mutables with `type State`, `createState ()` and
   `draw (state: State) (fps: float)`; mutate the state's fields in place.
2. `screen/ScreenManager.fs`: add `Overlay : DebugOverlay.State`; initialise `createState ()` in `init`.
3. `Shell.fs`: call `DebugOverlay.draw manager.Overlay fps`; call `Texture.initNative ()` once before
   `ScreenManager.init`.
4. `render/Gpu.fs`: add `createUploadStats`; remove the global stats/reset/read API; add
   `UploadBatch.Stats`; make `beginUpload`, `createBuffer`, `uploadBufferOnce` and `createStorageBuffer`
   take `UploadStats option`; update batch internals (`reserve`, `write`, `submit`, `releaseStaging`) to
   write `batch.Stats` when present.
5. `render/Mesh.fs`, `render/StaticMesh.fs`, `render/Skydome.fs`, `render/Ui.fs`,
   `render/InstanceBuffer.fs`: pass the stats option (`batch.Stats` where the batch is present, `None`
   for startup/per-frame creation; `Mesh.create` gains the option and eager callers pass `None`).
6. `render/Texture.fs`: add `createLoadStats`; remove the global stats/reset/read API;
   `createFromDecoded` takes `TextureLoadStats option`; replace `preloadImageDep` with `initNative ()`
   and remove the lazy dereference from `decode`.
7. `world/Assets.fs`: add `LoadTiming`, `PendingUpload.Timing`, construct a fresh timing in
   `newCursor`, thread `Some timing.Upload` into the cursor's `beginUpload`/static-mesh creation (via
   the batch), thread the texture stats through `materialFor`/`resolveMaterial`/`acquireTexture` to
   `Texture.createFromDecoded`, pass `None` on the eager actor/loadTexture path, and make `printLoad`
   read `cursor.Timing`.
8. Checkpoint: build and run the suite; verify the timing types compile in the existing order and no
   global stats remain.

### Phase D — Documentation and audit (US4, P3)

1. `core/Diagnostics.fs`: update the header to state the deliberate process-global exception explicitly.
2. `docs/ARCHITECTURE.md` §State management: record that module-level mutable state is owned by the
   state containers / load cursor, with `Diagnostics` as the exception; note the project store and
   per-load timing ownership.
3. `docs/PROJECT_STRUCTURE.md`: list `state/CueView.fs` and update the `EditorState`/`GameplayState`/
   `Project`/`DebugOverlay` one-line descriptions; note the new compile entry.
4. One-time source audit (per quickstart) confirming no module-level mutable state remains outside
   `core/Diagnostics.fs`, `state/SharedState.fs` is unchanged, and the only new module is
   `state/CueView.fs`; no new scanning test.
5. Checkpoint: `dotnet build` warning-free and `dotnet test` green; docs agree with the code.

## Dependencies and Ordering

- Phase A and Phase B are independent except that both touch `GameplayState`/`GameplayScreen`; do A then
  B or B then A, but do not interleave edits to the same state files.
- Phase C's `DebugOverlay` part is independent of the timing part; the timing part touches `Gpu`,
  `Texture`, `Mesh`, `StaticMesh`, `Skydome`, `Ui`, `InstanceBuffer`, `Assets` together and should land
  as one compile-clean change.
- `state/CueView.fs` must be inserted before `state/EditorState.fs` in `Sugoi.fsproj` before Phase A's
  `EditorState` edit compiles; `world/Project.fs` and the render modules already compile before the
  states that reference them.
- Phase D depends on all code phases; the audit runs last.

## Complexity Tracking

> No Constitution Check violations.
