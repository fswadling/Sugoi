# Feature Specification: Move Module Globals into Owned State

**Feature Branch**: `105-move-globals-to-state`

**Created**: 2026-12-23

**Status**: Draft

**Input**: User description: "Run through the project and look for any global variables. Bring them into the state management architecture Sugoi uses so they aren't left sitting as globals. This is not a big architectural shift, so the Diagnostics tally can stay process-global."

## Origin

A project audit found module-level mutable state scattered across the render, world,
screen and editor layers. Most of it is screen-local or panel-local caching that was
placed at module scope because it was convenient, not because it is genuinely shared:

| Location | Module-level state | Readers |
|---|---|---|
| `screen/GameplayScreen.fs` | `lastPinned` — the active environment already pinned | gameplay screen only |
| `world/Project.fs` | `lastWritten`, `lastAttempted`, `lastText`, `accumulator`, `writeFailed`, `retryAccumulator` — persistence/watch state | gameplay screen and its editor only |
| `editor/Inspector.fs` | `transformCache`, `transformText`, `scheduledRef` — readout formatting cache and transient availability state | Inspector panel only |
| `editor/CueTree.fs` | `rowsCache` — a mutable dictionary of built row models | Cue editor and trigger editor only |
| `render/DebugOverlay.fs` | `escalated`, `cachedFps`, `fpsLine`, `cachedErrors`, `errorLine`, `cachedReports`, `reportRows` — overlay display cache | engine's debug overlay draw |
| `render/Gpu.fs` | `stats` — upload timing accumulator | asset loader |
| `render/Texture.fs` | `stats` — texture creation timing accumulator | asset loader |
| `render/Texture.fs` | `preloadImageDep` — one-time native library preload (`lazy`) | first image decode |

`core/Diagnostics.fs` also holds `entries` and `total` at module scope. That tally is a
deliberate process-global report sink referenced by startup code and deep layers (audio,
render, world, state, editor) before or without access to a state container. The user has
explicitly scoped it out of this feature; it is the one documented exception.

## The rule

Module-level mutable state is a bug unless it is a deliberate process-global service.
Every other piece of mutable state is owned by the state container that owns its readers,
following the readership rule established by `specs/069-state-ownership-boundary`:

- **`GameplayState`** owns state only the gameplay screen and its editor layer read, and
  the gameplay world and its configuration.
- **`EditorState`** (a field on `GameplayState`) owns transient editor UI state.
- **`ScreenManager`** owns engine-wide state that is not gameplay world state.
- **The asset loader** owns the per-load timing it produces, as a timing object passed
  into the GPU/texture creation calls for that load.
- **`Diagnostics`** remains the deliberate process-global report sink.

Applied, this moves every audited item out of module scope into an owned home without
introducing a new state layer or a new architectural boundary. The change must not expand
`SharedState` for gameplay- or editor-local caches.

## Clarifications

### Session 2026-12-23

- Q: How should the per-load GPU and texture timing accumulators be owned so that one load's measurements cannot leak into another? → A: Option A — a per-load timing object owned by the asset loader and passed into the GPU/texture creation calls during that load.
- Q: How should the project store's mutable watch state (last-written/attempted library, last text, timers, failure flag) be represented and owned? → A: Option A — a reference-typed record with mutable fields defined in `world/Project.fs`, held as a reference field on `GameplayState`, and passed explicitly to `persistFrame`/`pollExternal`.
- Q: Where should the debug overlay's escalation flag and cached display strings be owned? → A: Option A — a field on `ScreenManager`, passed by reference to `DebugOverlay.draw` from the shell loop.
- Q: How should the Cue tree's row cache be owned, given that its `Row` type is defined in the editor module after `EditorState`? → A: Option A — move the `Row` type and the small cache type to a module compiled before `EditorState` (for example `world/Cue.fs`, or a small state-side cue-view module), so `EditorState` owns the cache directly and `CueEditor` passes it to `CueTree`.
- Q: Should the "no module-level mutable state outside Diagnostics" rule be enforced by an automated source check or verified by a one-time source audit? → A: Option B — no new test; verify the rule with a one-time source audit as part of completion.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - Gameplay screen and editor state owns its caches (Priority: P1)

A gameplay screen's transient caches — the pinned environment, the Inspector's formatted
transform readout, the Inspector's scheduled-entity marker, and the Cue tree's built-row
cache — live on the state the gameplay screen owns, so they are scoped to that screen's
state rather than to the process. The screen's visible behaviour is unchanged.

**Why this priority**: these are the clearest cases — every reader is the gameplay screen
or its editor layer — and they account for most of the audited state.

**Independent Test**: construct two independent gameplay states and drive the Inspector
and Cue panels; confirm there is no cross-state leakage (e.g. one state's cached transform
or cue rows are not reused by the other), while the panels render and behave as before.
Also confirm the pinned-environment handoff to the asset manager still occurs only when
the active environment changes.

**Acceptance Scenarios**:

1. **Given** a gameplay state with an active environment, **When** the screen runs a
   frame, **Then** the environment is pinned through the same path as before and an
   unchanged environment still performs no pin-set refresh.
2. **Given** a selected entity and an unchanged transform, **When** the Inspector draws
   across frames, **Then** the transform readout reuses its cached text; when the
   transform changes, the readout updates.
3. **Given** two gameplay states, **When** each drives the Inspector and Cue panels,
   **Then** neither state observes the other's cached values.
4. **Given** the Cue panel and a trigger's inline cue editor, **When** both draw, **Then**
   their row models remain separate, exactly as before.

---

### User Story 2 - Project persistence and watch state belongs to the gameplay state (Priority: P2)

The project store's last-written/last-attempted library references, last file text, poll
and retry timers, and failed-write flag live in one owned reference-typed project-store
value held by the gameplay state. Loading, auto-persisting, retrying a failed write, and
picking up an external edit all keep their current behaviour.

**Why this priority**: the persistence semantics are already covered by `specs/095` and
`specs/096`; the work is to remove the process-global storage without changing those
guarantees.

**Independent Test**: run the existing persistence, retry, and external-reload tests
against explicit project-store instances, and confirm unchanged write-on-change, bounded
retry, own-write recognition, and damaged-file behaviour.

**Acceptance Scenarios**:

1. **Given** a project store, **When** the registry changes, **Then** the changed library
   is written immediately and an unchanged library writes nothing.
2. **Given** a failed write, **When** the retry interval has not elapsed, **Then** no
   further attempt or report occurs; once elapsed, the retry lands.
3. **Given** the game's own write, **When** the file is polled, **Then** it is not treated
   as an external change; an external rewrite is picked up.
4. **Given** two independent project stores, **When** one persists or polls, **Then** the
   other's baseline state is unaffected.

---

### User Story 3 - Engine-level overlay and load-timing state is owned (Priority: P3)

The debug overlay's escalation flag and cached display strings are owned by
`ScreenManager` (engine state), not by module scope. The GPU upload and texture
creation timing accumulators are owned by the asset loader as a per-load timing object
passed into the GPU/texture creation calls for that load, rather than being
process-global. The one-time native image-library preload is an explicit startup
initialisation rather than a module-level mutable lazy.

**Why this priority**: these are engine/instrumentation concerns rather than gameplay
state, and they are smaller in surface than the gameplay/editor caches.

**Independent Test**: run the overlay across frames with changing and unchanging fps and
error tallies and confirm the cache behaviour is unchanged; run an asset load with load
timing enabled and confirm the per-load log reports the same fields; confirm the native
preload still occurs before the first image decode.

**Acceptance Scenarios**:

1. **Given** the debug overlay and an unchanged fps/error tally, **When** it draws, **Then**
   its cached strings are reused; when the values change, the strings refresh.
2. **Given** load timing enabled, **When** an asset is loaded, **Then** the timing log
   reports GPU upload and texture creation fields for that load, and those figures do not
   leak into a subsequent load.
3. **Given** startup, **When** the application is ready to decode images, **Then** the
   native image dependency is preloaded exactly once, as before.

---

### User Story 4 - The exception and the boundary are documented (Priority: P3)

A developer can find the rule in the state documentation: mutable state is owned by the
state container whose readers own it, and `Diagnostics` is the one deliberate
process-global sink. Module-level immutable constants and instance fields are outside the
rule.

**Why this priority**: it prevents the module-level caches from growing back and records
the user's explicit decision to leave `Diagnostics` alone.

**Independent Test**: read the state-management documentation and the `Diagnostics`
module header; confirm both state the ownership rule and the exception.

**Acceptance Scenarios**:

1. **Given** `docs/ARCHITECTURE.md` §State management, **When** read, **Then** it states
   that module-level mutable state is owned by the state containers, with `Diagnostics` as
   the deliberate process-global exception.
2. **Given** the `core/Diagnostics.fs` header, **When** read, **Then** it records that the
   tally is intentionally process-global.

---

### Edge Cases

- **Compile-order limits.** The `.fsproj` compiles `core → physics → render → audio →
  world → state → editor → screen → Shell → Program`. A state record may only hold types
  declared earlier. `GameplayState` and `EditorState` can see world/render types, but the
  Cue tree's `Row` type currently lives after `EditorState`; as clarified, `Row` and its
  cache type move to a module compiled before `EditorState` (for example `world/Cue.fs` or
  a state-side cue-view module) so `EditorState` can own the cache without a module cycle
  or a new cluster ordering constraint.
- **`EditorState` is a struct copied on input events.** Moving caches onto it must not
  alter its copy semantics or cause cache loss; a reference-typed cache field is shared
  across copies as intended, while value fields are copied.
- **`GameplayState` is app-lifetime.** It is not cleared on a screen change today
  (`specs/069`), so the relocated project-store and screen caches survive a menu round
  trip, consistent with existing behaviour.
- **Copies of `GameplayState` share the project store.** Because the store is a
  reference-typed record, a copy of the struct state refers to the same watch state rather
  than duplicating it.
- **Startup ordering.** `ScreenManager.init` loads the project file before the first
  frame. The project-store owner must be available at that point (or initialised by the
  load), and `Project.load`/`persist` behaviour must remain identical.
- **Tests that exercise persistence and assets.** The persistence tests drive
  `Project.persist`, `Project.persistFrame` and `Project.pollExternal`, often against a
  temporary working directory. They must be updated to construct and use explicit
  project-store instances without sharing state between tests.
- **Load timing outside a load.** Some GPU/texture creation happens outside asset loads
  (for example, the startup solid texture or the skydome). Those creations receive no
  timing object and are not measured; per-load figures come only from the load that owns
  the timing object.
- **Thread safety is unchanged.** The upload timing accumulator is documented as not
  thread-safe and is used during a synchronous load on the render thread. Owning it does
  not add concurrency guarantees; the load remains single-threaded.
- **Out of scope.** Module-level immutable values, `[<Literal>]` constants, and
  module-level arrays used only as read-only lookup tables (`Input.keyMap`, `CueTree.kinds`,
  `Editor.panelNames`) are not mutable state. Mutable fields on owned instances
  (`AssetManager`, `EditorState`, zones) are already owned and are not changed. Local
  `let mutable` bindings inside functions are not globals.
- **A module-level `lazy` that only performs a one-time initialisation** is not persistent
  mutable state; it becomes an explicit startup call rather than being threaded through
  state.

## Requirements *(mandatory)*

### Functional Requirements

- **FR-001**: Every audited module-level mutable value other than the `Diagnostics` tally
  MUST be relocated into an owned state value (or an explicit startup initialisation for
  the one-time native preload). No module-level `let mutable`, module-level mutable
  collection, or module-level mutable lazy for these items may remain.
- **FR-002**: The gameplay screen's pinned-environment cache MUST live on `GameplayState`;
  the pin-set update path and its no-op-when-unchanged behaviour MUST be unchanged.
- **FR-003**: The project persistence/watch state MUST live in a reference-typed
  project-store record (mutable fields) owned by the gameplay state and passed explicitly
  to the persistence/watch functions; loading, change-triggered writing, retry-interval
  behaviour, own-write recognition and external-reload polling MUST be unchanged.
- **FR-004**: The Inspector's transform readout cache and scheduled-entity marker MUST
  live in `EditorState`; the readout cache MUST reuse formatted text while the transform
  is unchanged and refresh when it changes, and the transient availability behaviour MUST
  be unchanged.
- **FR-005**: The Cue tree's `Row` type and cache type MUST be defined in a module compiled
  before `EditorState`; `EditorState` MUST own the cache, and `CueEditor` MUST pass it to
  `CueTree`. The Cue panel and trigger cue editor caches MUST remain separate.
- **FR-006**: The debug overlay's escalation flag and cached display strings MUST be held
  as a field on `ScreenManager` and passed by reference to `DebugOverlay.draw`;
  cached-string reuse and refresh MUST be unchanged.
- **FR-007**: The GPU upload timing and texture creation timing accumulators MUST be owned
  by the asset loader as a per-load timing object passed into the GPU/texture creation
  calls for that load; the per-load timing log MUST report the same fields, and figures
  MUST NOT carry over between loads. Creations outside a measured load are not measured.
- **FR-008**: The one-time native image-library preload MUST happen as an explicit startup
  initialisation before the first image decode, rather than as a module-level mutable lazy.
- **FR-009**: The `Diagnostics` tally MUST remain the single deliberate process-global
  exception. Its behaviour MUST be unchanged, and the code and state documentation MUST
  state why it is exempt.
- **FR-010**: The change MUST NOT introduce a new state container category, a module
  cycle, or a new `.fsproj` ordering dependency. The only new module is the small
  state-side cue-view module holding the moved `Row` type and its cache, placed before
  `EditorState`; it adds no dependency edge outside `world/Cue.fs`. `SharedState` MUST NOT
  gain gameplay- or editor-local caches.
- **FR-011**: The existing observable behaviour MUST be unchanged: gameplay, editor
  panels, cue tree, persistence, external reload, debug overlay, asset loading and timing
  output all operate as before.
- **FR-012**: The project MUST build with no new warnings and the existing test suite MUST
  stay green, with no device opened.
- **FR-013**: The state-management documentation (`docs/ARCHITECTURE.md` §State management
  and any affected project-structure notes) MUST record the ownership rule and the
  `Diagnostics` exception.

### Key Entities

- **`GameplayState`**: the gameplay world and screen runtime state; now also owns the
  pinned-environment cache and the project store.
- **`EditorState`**: transient editor UI state; now also owns the Inspector readout cache
  and scheduled-entity marker.
- **Project store**: a reference-typed record with mutable fields — last written and last
  attempted library references, last file text, poll and retry accumulators, and the
  failed-write flag — owned by the gameplay state and passed explicitly to the
  persistence/watch functions.
- **Cue row cache**: the built tree-row models keyed by drawing surface, owned by
  `EditorState`; the `Row` and cache types live in a module compiled before `EditorState`.
- **Debug overlay state**: the escalation flag and cached display strings, held as a field
  on `ScreenManager`.
- **Load timing**: the GPU upload and texture creation timing accumulators, owned by the
  asset loader as a per-load timing object passed into GPU/texture creation calls.
- **`Diagnostics`**: the deliberate process-global report tally, unchanged and documented
  as the exception.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: A source audit finds zero module-level mutable bindings, mutable
  collections or mutable lazy values outside `core/Diagnostics.fs` (excluding immutable
  constants/literals and mutable fields on owned instances).
- **SC-002**: Two independently constructed gameplay states do not share Inspector
  readout caches, cue-row caches, pinned-environment state, or project-watch state.
- **SC-003**: The persistence behaviour is unchanged: a change writes, an unchanged
  library does not write, a failed write retries only after its interval, the game's own
  write is not mistaken for an external change, and a damaged or deleted file leaves the
  running library alone.
- **SC-004**: A load with timing enabled reports the same GPU upload and texture creation
  fields as before, and a second load's figures do not include the first load's.
- **SC-005**: The existing test suite is green with no device opened, and the build
  produces no new warnings.
- **SC-006**: The state documentation and `Diagnostics` header state the ownership rule
  and the deliberate process-global exception.

## Assumptions

- **`Diagnostics` stays process-global by decision.** The user explicitly scoped it out;
  it is referenced from startup paths before a state container exists and from deep
  layers that do not receive state. It is not to be refactored in this feature.
- **No new architecture.** The existing containers (`GameplayState`, `EditorState`,
  `ScreenManager`) and the existing asset loader own the relocated state. No new global
  singleton, service locator, or state layer is introduced.
- **`GameplayState` remains app-lifetime.** It is not reset on a screen change; the
  relocated screen caches and project store rely on that, as the existing zones and
  scenarios do.
- **`EditorState` remains a struct copied on input events.** Moving cache fields onto it
  is expected to preserve its existing copy-and-update behaviour; reference-typed caches
  are shared across copies.
- **Load timing stays single-threaded.** The synchronous load on the render thread remains
  the only writer; owning the accumulator does not introduce concurrency.
- **Tests may construct owned state explicitly.** Persistence and asset-timing tests will
  be adapted to pass or create the owned project store/timing value; their assertions
  remain the same.
- **Module-level immutable constants are not variables.** Read-only lookup tables,
  `[<Literal>]` values, and type definitions are out of scope.

## Decisions

- **`Diagnostics` is the one documented process-global exception.** It is a deliberate
  report sink used across startup and deep layers, and the user chose to leave it alone.
- **Follow the readership rule from `specs/069-state-ownership-boundary`.** Gameplay and
  editor caches go to `GameplayState`/`EditorState`; overlay state goes to engine state;
  load timing goes to the asset loader; `SharedState` is not used as a dumping ground.
- **The project store is a reference-typed record.** It is held on `GameplayState` and
  passed explicitly to the watch functions, so its identity is deliberate and copies of
  the struct state share one store rather than duplicating watch state.
- **Load timing is per-load, not per-process.** A timing object owned by the asset loader
  is created for each load and passed into the GPU/texture creation calls, so one load's
  measurements cannot leak into another and creation outside a load is unmeasured.
- **The debug overlay state belongs to `ScreenManager`.** It is engine-wide state that
  draws on every screen; the shell loop passes it by reference to `DebugOverlay.draw`.
- **The Cue row type moves earlier so `EditorState` can own the cache.** `Row` and the
  cache type are defined before `EditorState` (for example in `world/Cue.fs` or a
  state-side cue-view module); `CueEditor` passes the cache to `CueTree`, and `CueTree`
  remains free of `EditorState`.
- **The native preload becomes explicit startup initialisation.** It is a one-time process
  action, not state; an explicit call is clearer than a module-level mutable lazy.
- **Relocation, not redesign.** Observable behaviour, panel interaction, persistence
  semantics, and rendering output are unchanged; only ownership and the expression naming
  the state change.
- **The rule is verified by a one-time source audit, not a scanning test.** No new
  source-scanning test is added; the audit at completion confirms no module-level mutable
  state remains outside `Diagnostics`.
