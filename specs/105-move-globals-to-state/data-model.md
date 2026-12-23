# Data Model: Move Module Globals into Owned State

## Ownership rule

Module-level mutable state is not allowed except for `core/Diagnostics.fs`, the one deliberate
process-global report sink. Every other piece of mutable state is owned by the state container whose
readers own it:

- `GameplayState` — the gameplay world and screen runtime state (screen/editor readers only).
- `EditorState` — transient editor UI state, a field on `GameplayState`.
- `ScreenManager` — engine-wide state across screens.
- The asset loader's per-load cursor — per-load timing.
- `Diagnostics` — the documented exception.

Immutable module constants (`[<Literal>]`, read-only lookup tables), instance mutable fields, and local
`let mutable` bindings are outside the rule.

## `world/Project.fs` — before/after

Before:

```fsharp
let mutable private lastWritten : Registry = ScenarioRegistry.create ()
let mutable private lastAttempted : Registry = lastWritten
let mutable private lastText : string = ""
let mutable private accumulator : float = 0.0
let mutable private writeFailed : bool = false
let mutable private retryAccumulator : float = 0.0
```

After:

```fsharp
type Store =
    { mutable LastWritten : Registry
      mutable LastAttempted : Registry
      mutable LastText : string
      mutable Accumulator : float
      mutable WriteFailed : bool
      mutable RetryAccumulator : float }

let createStore () : Store =
    let empty = ScenarioRegistry.create ()
    { LastWritten = empty
      LastAttempted = empty
      LastText = ""
      Accumulator = 0.0
      WriteFailed = false
      RetryAccumulator = 0.0 }

val load : Store -> Registry
val persist : Store -> Registry -> unit
val persistFrame : Store -> float -> Registry -> unit
val pollExternal : Store -> float -> Registry option
```

Unchanged: `pollEnabled`, `loadFrom`, `saveTo`, `encode`, `decode`, `projectPath`, `projectVersion`,
`pollSeconds`, `retrySeconds`.

Invariants preserved: `LastAttempted` starts equal (same reference) to `LastWritten`; `LastWritten` and
`LastText` advance only on a successful write; a failed write retries after `retrySeconds`; the game's
own write is recognised by identical `LastText`; `load` establishes the baseline.

## `state/GameplayState.fs` — added fields

```fsharp
[<Struct>]
type GameplayState =
    { ...
      mutable PinnedEnvironment : string voption   // ADDED: replaces GameplayScreen.lastPinned
      Project : Project.Store                      // ADDED: project persistence/watch store
      ... }
```

`create` initialises `PinnedEnvironment = ValueNone` and `Project = Project.createStore ()`. The struct
shape is otherwise unchanged. `Scenarios` and `Zones` stay where they are.

## `state/CueView.fs` — NEW module (before `state/EditorState.fs`)

```fsharp
module CueView

open System.Collections.Generic
open Cue

[<Struct>]
type Row =
    { Path : int list
      Depth : int
      Label : string
      Locked : bool
      Branch : string }

type Cache = Dictionary<string, Cue * Row list>
let createCache () : Cache = Dictionary()
```

`Row` moves verbatim from `editor/CueTree.fs`. `Cache` is keyed by drawing surface (`"cue"`,
`"triggercue"`), preserving the two-cache separation and the unchanged-cue reuse rule.

## `state/EditorState.fs` — added fields

```fsharp
[<Struct>]
type EditorState =
    { ...
      mutable TransformCache : Transform voption           // ADDED (Inspector readout)
      mutable TransformText : string * string * string    // ADDED (Inspector readout)
      mutable ScheduledRef : EntityRef option             // ADDED (availability authoring)
      CueRows : CueView.Cache                             // ADDED (cue-tree row cache)
      ... }
```

`create` initialises `TransformCache = ValueNone`, `TransformText = ("", "", "")`,
`ScheduledRef = None`, `CueRows = CueView.createCache ()`. The cache dictionary is a reference, so it is
shared by copies of the struct state (the intended per-state cache identity).

## `render/DebugOverlay.fs` — before/after

Before: seven module-level mutable fields (`escalated`, `cachedFps`, `fpsLine`, `cachedErrors`,
`errorLine`, `cachedReports`, `reportRows`) and `draw : float -> unit`.

After:

```fsharp
type State =
    { mutable Escalated : bool
      mutable CachedFps : int
      mutable FpsLine : string
      mutable CachedErrors : int
      mutable ErrorLine : string
      mutable CachedReports : Diagnostics.Report list
      mutable ReportRows : string array }

let createState () : State =
    { Escalated = false
      CachedFps = System.Int32.MinValue
      FpsLine = ""
      CachedErrors = System.Int32.MinValue
      ErrorLine = ""
      CachedReports = []
      ReportRows = [||] }

val draw : State -> float -> unit
```

`ScreenManager` gains `Overlay : DebugOverlay.State`, initialised in `init` by `createState ()`. The
shell loop calls `DebugOverlay.draw manager.Overlay fps`.

## `render/Gpu.fs` — timing ownership

- Keep `type UploadStats` (mutable record).
- Add `createUploadStats () : UploadStats` (all zeros).
- Remove module-level `stats`, `resetUploadStats`, `uploadStats`.
- `type UploadBatch` gains `Stats : UploadStats option`.
- `beginUpload : Device -> UploadStats option -> UploadBatch`.
- `createBuffer : Device -> SDL.GPUBufferUsageFlags -> uint32 -> UploadStats option -> Buffer`.
- `uploadBufferOnce : Device -> Buffer -> byte array -> UploadStats option -> unit`.
- `createStorageBuffer : Device -> byte array -> UploadStats option -> Buffer`.
- Batch internals (`reserve`, `write`, `submit`, `releaseStaging`) update `batch.Stats` when `Some`;
  `recordBuffer`, `recordTexture`, `finishUpload`, `abortUpload` keep their signatures.

## `render/Texture.fs` — timing and preload

- Keep `type TextureLoadStats` (mutable record).
- Add `createLoadStats () : TextureLoadStats` (zeros).
- Remove module-level `stats`, `resetLoadStats`, `loadStats`.
- `createFromDecoded : Gpu.UploadBatch -> Gpu.Device -> DecodedImage -> TextureLoadStats option -> Texture`.
- Replace `preloadImageDep` (lazy) with `initNative : unit -> unit`; remove the lazy dereference from
  `decode`. `Shell.run` calls `Texture.initNative ()` once before `ScreenManager.init`.

## `world/Assets.fs` — per-load timing

```fsharp
type LoadTiming =
    { Upload : Gpu.UploadStats
      Texture : Texture.TextureLoadStats }

type PendingUpload =
    { ...
      Timing : LoadTiming        // ADDED: fresh per cursor (per measured load)
      ... }
```

- `newCursor` constructs `{ Upload = Gpu.createUploadStats (); Texture = Texture.createLoadStats () }`.
- `advanceCursor` uses `cursor.Timing`: `beginUpload device (Some timing.Upload)` for the cursor batch,
  `StaticMesh.create` (already receives the batch, so it can use `batch.Stats`),
  `materialFor`/`resolveMaterial`/`acquireTexture` take the texture stats option and
  `Texture.createFromDecoded` receives it.
- `loadTexture` (eager actor path) uses `beginUpload loader.Device None` and `acquireTexture ... None`;
  `loadActorAsset` passes `None` to `Gpu.createStorageBuffer`; `Mesh.create` takes a stats option
  (eager callers pass `None`).
- `printLoad` takes `cursor.Timing` and prints the same fields as before.
- `Skydome.create`/`Ui.create`/`InstanceBuffer.ensure` pass `None` to `createBuffer`/`beginUpload`;
  `Texture.solid` is unchanged.

## Call-site ownership map

| Former global | Owner | Direct readers |
|---|---|---|
| `GameplayScreen.lastPinned` | `GameplayState.PinnedEnvironment` | `screen/GameplayScreen.fs` |
| `Project.*` watch state | `GameplayState.Project` (`Project.Store`) | `ScreenManager.init`, `GameplayScreen.update`, `ProjectTests` |
| `Inspector.transformCache` / `transformText` | `EditorState.TransformCache` / `TransformText` | `editor/Inspector.fs` |
| `Inspector.scheduledRef` | `EditorState.ScheduledRef` | `editor/Inspector.fs` |
| `CueTree.rowsCache` | `EditorState.CueRows` (`CueView.Cache`) | `editor/CueTree.fs`, `editor/CueEditor.fs` |
| `DebugOverlay.*` caches | `ScreenManager.Overlay` (`DebugOverlay.State`) | `render/DebugOverlay.fs`, `Shell.fs` |
| `Gpu.stats` | `PendingUpload.Timing.Upload` (`Gpu.UploadStats`) | `render/Gpu.fs`, `world/Assets.fs` |
| `Texture.stats` | `PendingUpload.Timing.Texture` (`Texture.TextureLoadStats`) | `render/Texture.fs`, `world/Assets.fs` |
| `Texture.preloadImageDep` | explicit `Texture.initNative ()` at startup | `Shell.fs` |
| `Diagnostics.entries` / `total` | **unchanged, documented exception** | process |

## Validation rules

- No module-level `let mutable`, module-level mutable collection, or mutable module-level lazy exists
  outside `core/Diagnostics.fs` (FR-001, SC-001); verified by a one-time source audit.
- Two independent `GameplayState` values have distinct `Project` stores, `CueRows` caches and
  `PinnedEnvironment` values (SC-002).
- A `GameplayState` copy shares the `Project` store reference (no forked watch state).
- Per-load timing is fresh per `PendingUpload`; `printLoad` reads only its cursor's timing; creation
  outside a measured load is unmeasured (FR-007, SC-004).
- Project persistence semantics are unchanged: write on change, bounded retry, own-write recognition,
  external reload and damaged/deleted-file handling (SC-003).
- Existing suite green, no device, no new warnings (FR-012, SC-005).
