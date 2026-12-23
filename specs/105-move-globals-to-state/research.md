# Research: Move Module Globals into Owned State

## D1 — `Diagnostics` stays the one deliberate process-global

**Decision**: Leave `core/Diagnostics.fs` (`entries`, `total`) exactly as it is as a process-global report
tally, and document it as the single exception to the ownership rule.

**Rationale**: The user explicitly scoped it out. The tally is written from startup paths before any
state exists (`Program.fs`'s catch, `Shell.run`'s SDL/device init failures) and from deep layers that do
not receive state (`Audio.create`, `render/Ui.fs`, `world/AssetActor`, `state/CueEngine`, `state/Undo`,
`editor/Spawning`, `Options`). Moving storage below its writers would be the largest change in the audit
and would touch nearly every module and test. It already carries a documented process-global contract and
mirrors the instrumentation pattern; leaving it is a deliberate, documented exception.

**Alternatives considered**: an engine-owned `Diagnostics` instance threaded through every layer —
rejected as a big architectural shift out of scope for this feature; keeping the type in `core` and
threading an instance only to some writers — rejected because startup paths and deep pure layers still
need a sink and a half-threaded sink is worse than one stated exception.

## D2 — Per-load timing lives on the asset load cursor

**Decision**: Remove the module-level `Gpu.stats` and `Texture.stats`. Define mutable stats records
(`Gpu.UploadStats`, `Texture.TextureLoadStats` already exist), create a fresh pair per measured load in a
`LoadTiming` value held by the environment/prop `PendingUpload` cursor, and pass the relevant stats
explicitly into the GPU/texture creation calls. `UploadBatch` carries `Stats : UploadStats option`;
`Gpu.createBuffer`, `uploadBufferOnce`, `createStorageBuffer`, `beginUpload` and
`Texture.createFromDecoded` take an option and do no timing work for `None`. Creations outside a measured
load (startup `Ui`/`Skydome`/`InstanceBuffer`, eager actor load, `Texture.solid`) pass `None`.

**Rationale**: This is the clarification's choice and matches the spec: one timing object per load, so
figures cannot carry over between loads, and no process-global is written. The environment/prop load path
is the only path that prints the per-asset timing line (`printLoad`), and it already owns a cursor
(`PendingUpload`), so the timing naturally lives there. `UploadBatch` is already threaded through
`recordBuffer`/`recordTexture`/`finishUpload`; adding `Stats` lets the batch internals
(`reserve`/`write`/`submit`/`releaseStaging`) update the current load's stats without a parameter on
every call. `Gpu`/`Texture` compile below `world/Assets.fs`, so the dependency direction is unchanged.

**Alternatives considered**: keeping the globals and only moving `reset`/`read` — rejected by the spec's
no-globals requirement; stats on `AssetManager` for its lifetime, reset per load — rejected because it is
shared mutable state with the same cross-load/enable-window problem and does not match "per-load timing
owned by the load"; stats only on `UploadBatch` — rejected because `createBuffer` (mesh/static mesh
creation), `createStorageBuffer` and `uploadBufferOnce` do not all run through a batch, and the batch
cannot cover texture creation timing.

**Consequences**: `Gpu.resetUploadStats`/`uploadStats` and `Texture.resetLoadStats`/`loadStats` disappear;
`Assets.printLoad` reads `cursor.Timing`. `PendingUpload` gains one field; `TestSupport.manager` does not
construct `PendingUpload`, so fixtures stay unchanged. `Mesh.create` gains a stats option for the eager
actor path; all eager callers pass `None`.

## D3 — The project store is a reference-typed record on the gameplay state

**Decision**: Define `Project.Store` in `world/Project.fs` as a reference-typed record with mutable
fields (`LastWritten`, `LastAttempted`, `LastText`, `Accumulator`, `WriteFailed`, `RetryAccumulator`) and
`createStore () : Store`. `GameplayState` gains a `Project : Project.Store` field, created in
`GameplayState.create`. `Project.load`, `persist`, `persistFrame` and `pollExternal` take the store as an
explicit parameter; `loadFrom`/`saveTo` stay stateless and unchanged.

**Rationale**: The store has the same identity semantics as the old module state — it is shared across
`GameplayState` copies and lives for the process. A reference record means copying the `GameplayState`
struct shares the watch state rather than duplicating it, and it is the same modelling as `SharedState`
and `AssetManager`. `world/Project.fs` compiles before `state/GameplayState.fs`, so the field resolves
with no ordering change. Only `ScreenManager.init`, `GameplayScreen.update` and `ProjectTests` touch the
store today.

**Alternatives considered**: a `[<Struct>]` record held by value with `byref` parameters — rejected
because a copy of `GameplayState` would silently fork the watch state; six fields directly on
`GameplayState` — rejected because it scatters one cohesive concern (project file watch/retry) across the
gameplay state and its create function.

**Test consequence**: `ProjectTests` creates a store per scenario and passes it to `load`/`persist`/
`persistFrame`/`pollExternal`; the pure `pollEnabled` and `loadFrom`/`saveTo` calls are unchanged. A
focused store-isolation assertion confirms two stores do not affect each other (SC-002).

## D4 — Gameplay screen and Inspector caches move onto their state

**Decision**: Add to `GameplayState` a `mutable PinnedEnvironment : string voption` (replacing
`GameplayScreen.lastPinned`). Add to `EditorState`: `mutable TransformCache : Transform voption`,
`mutable TransformText : string * string * string`, `mutable ScheduledRef : EntityRef option`, and
`CueRows : CueView.Cache`. `EditorState.create` initialises all of them. `Inspector`'s `transformLines`
reads/writes the editor's fields; `drawAvailability` takes the current scheduled ref and returns the next
one (no captured byref in its local commit closure), and the panel writes the field back.

**Rationale**: Both readers are the gameplay screen/editor, so under the `specs/069` readership rule the
caches belong on the screen/editor state. `EditorState` is already the home of the Inspector's text
buffers and transient editing flags. Making these fields mutable avoids a full `EditorState` copy on
every draw frame (the state is a large struct), while copy-and-update still works for the fields that
change through commands. `drawAvailability`'s `commitSchedule` closure already cannot capture a byref,
so returning the next marker is a small, closure-safe change.

**Alternatives considered**: a separate reference cache object held on `EditorState` — possible, but it
adds an indirection and a whole new cache type for three values; module-level caches with an explicit
`clear` call — still globals.

## D5 — The Cue row model moves to a state-side view module; `EditorState` owns the cache

**Decision**: Add `state/CueView.fs` (compiled before `state/EditorState.fs`) defining the `[<Struct>]`
`Row` record (moved verbatim from `editor/CueTree.fs`), `type Cache = Dictionary<string, Cue * Row list>`
and `createCache ()`. `EditorState.CueRows` is a `CueView.Cache`. `CueTree` opens `CueView`; its private
`rowsFor` and public `drawTree` take the cache parameter. `CueEditor.drawCue` passes
`state.Editor.CueRows` to `CueTree.drawTree`. The module-level `rowsCache` is deleted.

**Rationale**: `Row` is currently defined in `editor/CueTree.fs`, which compiles *after*
`state/EditorState.fs`, so the state cannot name it. The clarification chose moving the type earlier so
`EditorState` can own the cache directly. A dedicated small `CueView` module keeps `CueTree` free of
`EditorState` (its stated independence), keeps the `Row` shape in one place, and adds only one compile
entry immediately before `EditorState.fs` — no new cluster or cycle. The cache remains one dictionary
per `EditorState`, keyed by drawing surface (`"cue"`, `"triggercue"`), so the two surfaces still do not
evict each other.

**Alternatives considered**: keeping `Row` in `CueTree` and threading a cache from `ScreenManager` through
`GameplayScreen.update → Editor.update → CueEditor → CueTree` — rejected: more signature churn and a
worse coupling; moving `Row` into `world/Cue.fs` — rejected: it is editor view data, not cue model, and
`state/` already hosts the view-adjacent editor state; moving `CueTree.fs` before `state/` — rejected:
breaks the documented cluster compile order.

**Test consequence**: `CueTree.rows` keeps its name and return element shape; the existing tests that
read `.Label` compile unchanged. No test accesses `rowsCache` directly.

## D6 — Debug overlay state becomes a reference record on `ScreenManager`

**Decision**: In `render/DebugOverlay.fs`, define `type State` (reference record with mutable
`Escalated`, `CachedFps`, `FpsLine`, `CachedErrors`, `ErrorLine`, `CachedReports`, `ReportRows`),
`createState () : State`, and change `draw` to `draw (state: State) (fps: float)`. `ScreenManager` gains
`Overlay : DebugOverlay.State`, initialised in `ScreenManager.init`. `Shell.run` calls
`DebugOverlay.draw manager.Overlay fps`. Delete the module-level mutables.

**Rationale**: The overlay draws on every screen, so this is engine state owned by `ScreenManager`
(clarification), not gameplay state and not `SharedState` (only the engine loop reads it). A reference
record with mutable fields lets `draw` update the cached strings in place without a `byref` field and
matches `SharedState`'s mutable-record style. `render/DebugOverlay.fs` compiles before
`screen/ScreenManager.fs`.

**Alternatives considered**: a local mutable value in `Shell.run` — rejected by the clarification (not in
the state architecture); a field on `SharedState` — over-broad readership and the engine is the only
reader.

## D7 — The image-library preload becomes explicit startup initialisation

**Decision**: Replace `Texture.preloadImageDep` (a module-level `lazy`) with
`Texture.initNative () : unit`, which loads `libjbig.so.0` from the app directory when present. Call it
once in `Shell.run` before `ScreenManager.init` (which scans assets and can eagerly decode actor
textures). Remove `do preloadImageDep.Value` from `Texture.decode`.

**Rationale**: The preload is a one-time process action, not mutable state; an explicit call is clearer
about ordering than a hidden lazy. The only production path that reaches `Texture.decode` is through the
asset loader initialised in `ScreenManager.init`; headless tests do not decode images. Keeping the
`File.Exists` guard preserves the no-op behaviour when the vendored library is absent.

**Alternatives considered**: keeping the lazy — it is still a module-level global value and the spec
lists it; calling `initNative` from `Texture.decode` every time — reintroduces process-level lazy-like
behaviour and wastes a file check per decode; calling it from `Assets.scan` — works but puts an
image-library concern in the asset manager; startup is the natural owner.

## D8 — Docs and audit

**Decision**: Update `docs/PROJECT_STRUCTURE.md` to list `state/CueView.fs` and the changed state
descriptions; update `docs/ARCHITECTURE.md` §State management with the ownership rule for module-level
mutable state and the `Diagnostics` exception; update the `core/Diagnostics.fs` header to state the
exception explicitly. With no new source-scanning test (clarification), finish with a one-time source
audit for module-level mutable bindings, mutable collections and mutable lazy values outside
`Diagnostics`.

**Rationale**: The spec (FR-009, FR-013, SC-001, SC-006) requires the code and docs to state the rule and
the exception. The project has no source-scanning test pattern, and a text scan of indentation-sensitive
F# is brittle; the audit is a review step, not a permanent test.

## D9 — Test surface and non-goals

**Decision**: Adapt `test/ProjectTests.fs` to explicit stores and add a two-store isolation check; keep
all other existing tests green without behavioural changes. No new tests for the Inspector/cue-tree
caches are needed beyond the existing panel assertions and the compile-time removal of the globals;
`EditorState.create`/`GameplayState.create` construct fresh values. No device is opened.

**Rationale**: Behaviour is unchanged; the change is ownership. `TestSupport`'s `Loader` literal is
unchanged because `LoadTiming` lives on `PendingUpload`, and no test constructs `ScreenManager` by hand.
`Diagnostics` tests are unchanged because `Diagnostics` is untouched.
