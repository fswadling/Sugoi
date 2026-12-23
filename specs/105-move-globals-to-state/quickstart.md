# Quickstart: Move Module Globals into Owned State

## Prerequisites

- .NET 10 SDK; the vendored native libraries present (`native/`), for the device walkthrough.
- The working directory at the repository root (`project.manifest` and `assets/` are relative).

## Build and test (headless)

```sh
dotnet build
dotnet test
```

Expected: a clean build with no new warnings and the suite green, with no device opened. `ProjectTests`
now create explicit `Project.Store` values and pass them to `load`/`persist`/`persistFrame`/
`pollExternal`; the stateless `loadFrom`/`saveTo`/`pollEnabled` calls are unchanged. `GameplayStateTests`
gains a focused isolation assertion confirming two created states do not share caches/state. Existing
behaviour is otherwise unchanged.

## The ownership audit (one-time, not a new test)

Run a source audit for module-level mutable state; the only expected match is `core/Diagnostics.fs`:

```sh
# 1. Top-level `let mutable` declarations
grep -rn '^let mutable' --include='*.fs' .

# 2. Module-level mutable collections / refs / mutable lazies
grep -rnE '^let[[:space:]]+(private[[:space:]]+)?[A-Za-z_][A-Za-z0-9_]*[^=(]*=[[:space:]]*(Dictionary|ResizeArray|HashSet|ref[[:space:]]|lazy[[:space:]])' --include='*.fs' .
```

Expected: (1) only `core/Diagnostics.fs`'s `entries` and `total`; (2) no matches. Immutable
`[<Literal>]` constants, read-only lookup arrays (`Input.keyMap`, `CueTree.kinds`, `Editor.panelNames`),
mutable fields on owned instances, and local `let mutable` bindings are not matches (or are documented
exceptions).

## Headless validation scenarios

### 1. Gameplay/editor caches are per-state (US1, SC-002)

Create two `GameplayState` values with `GameplayState.create` (or `TestSupport.headlessState ()`); this
is asserted in `test/GameplayStateTests.fs`.

Expected: their `Project` stores are distinct references, their `EditorState.CueRows` caches are
distinct dictionaries, and mutating one state's `PinnedEnvironment` / cache does not change the other's.
Constructing a second `EditorState` gives a fresh `CueRows` dictionary and fresh transform/scheduled
state.

### 2. Persistence and watch semantics are unchanged (US2, SC-003)

Run `ProjectTests`: each test creates a local `Project.Store` (for example `let store = Project.createStore ()`)
and passes it to the calls. Expected:

- A change writes immediately; the same registry instance writes nothing.
- A failed write is retried only after `retrySeconds`, and a success clears the failure flag.
- `Project.pollExternal store dt` recognises the game's own write (identical `LastText`), picks up an
  external rewrite and a rename-over save, and leaves the running library alone for a damaged or deleted
  file.
- Two independent stores: persisting/polling with one does not alter the other's baseline.
- A `GameplayState` copy shares the same `Project.Store` reference.

### 3. Cue rows still cache per surface (US1)

The existing `CueTests`, `CuePanelTests` and `MusicCueTests` assertions over `CueTree.rows` pass
unchanged. The Cue panel and a trigger's inline trigger-cue editor use distinct cache keys
(`"cue"`, `"triggercue"`) and do not evict each other's row models.

### 4. Per-load timing is per load (US3, SC-004)

This is a device/asset check (headless tests do not build GPU assets). Run with
`FFS_LOAD_TIMING=1` and an environment asset load:

```sh
FFS_LOAD_TIMING=1 dotnet run
```

Trigger an environment load (switch to or load an environment) and observe the `load ... | ...
tex-create ... | stage ... | memcpy ... | submit ...` line.

Expected: the same fields as before; load a second environment and confirm its figures are its own
(fresh timing object on its cursor), not the first load's accumulation.

### 5. Native image dependency preload (US3)

Start the application with `native/libjbig.so.0` present (copied beside the apphost). Load an actor
portrait / decode an image.

Expected: the first decode succeeds exactly as before; `Texture.initNative ()` ran before
`ScreenManager.init` scanned the assets. When the library is absent, startup still succeeds (the
`File.Exists` guard is preserved).

## Device walkthrough

1. **Inspector readout.** Select an entity, note the formatted Position/Rotation/Scale lines; leave it
   unchanged across frames and confirm it stays stable; move the entity with the gizmo and confirm the
   readout updates. Select a different entity and confirm the readout updates.
2. **Availability editing.** Select a trigger, toggle **Always available** off, check some periods/days;
   select another entity and return — the transient schedule marker resets as before. Repeat for an actor
   placement.
3. **Cue panel and inline trigger cue.** Open the **Cue** panel and a selected trigger's inline cue editor;
   confirm both trees render, selection/edit work, and one does not blank the other's rows.
4. **Debug overlay.** Toggle the **Debug** window; confirm the fps line and the error tally behave as
   before (fps string refreshes when the whole number changes; error rows refresh when a new report is
   added; escalation focuses the panel once when errors cross the loud threshold).
5. **Persistence.** Edit the scenario library and confirm `project.manifest` updates; edit the file
   externally and confirm it is picked up while editing; break the file and confirm the running library
   is left alone and the error is reported once per retry interval.
6. **Return to the menu and back.** The gameplay state (including the project store and caches) is
   app-lifetime and not cleared on a screen change.

## Expected failures / not in scope

- `Diagnostics` remains process-global by decision; its tests and behaviour are unchanged.
- Creation outside a measured load (startup UI/skydome/instance buffers, eager actor load, the solid
  placeholder texture) is not measured; no timing line is printed for it (same as before).
- Immutable module constants and read-only lookup tables are not moved.
- No new source-scanning test is added; the ownership rule is verified by the one-time audit above and
  review.
