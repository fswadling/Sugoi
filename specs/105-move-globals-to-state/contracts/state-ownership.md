# Contract: State Ownership of Former Module Globals

This feature has no external API. This contract records the internal ownership and interface changes
that keep module-level mutable state out of the codebase.

## Ownership rule

- **No module-level mutable state** — no `let mutable`, no module-level mutable collection, no mutable
  module-level `lazy`.
- **One exception**: `core/Diagnostics.fs` (`entries`, `total`) remains a deliberate process-global
  report sink. Each module that reports into it does not receive a state container.
- Immutable constants (`[<Literal>]`, read-only lookup tables), mutable fields on owned instances, and
  local `let mutable` bindings are outside the rule.

## Mapping

| Former module-level state | New owner | Interface |
|---|---|---|
| `GameplayScreen.lastPinned` | `GameplayState.PinnedEnvironment` | mutable field on the gameplay state |
| `Project.fs` six watch fields | `Project.Store` on `GameplayState.Project` | `createStore`, `load store`, `persist store registry`, `persistFrame store dt registry`, `pollExternal store dt` |
| `Inspector.transformCache` / `transformText` | `EditorState.TransformCache` / `EditorState.TransformText` | mutable fields on `EditorState`; `Inspector.transformLines` takes the editor by reference |
| `Inspector.scheduledRef` | `EditorState.ScheduledRef` | mutable field; `drawAvailability` takes the current value and returns the next |
| `CueTree.rowsCache` | `EditorState.CueRows` (`CueView.Cache`) | `CueView.Row`/`Cache` defined before `EditorState`; `CueTree.drawTree cache ...`; `CueEditor` passes `state.Editor.CueRows` |
| `DebugOverlay` seven caches | `ScreenManager.Overlay` (`DebugOverlay.State`) | `DebugOverlay.createState ()`, `DebugOverlay.draw state fps`; `Shell.run` passes `manager.Overlay` |
| `Gpu.stats` | `PendingUpload.Timing.Upload` (`Gpu.UploadStats`) | `Gpu.createUploadStats`, `UploadBatch.Stats`, stats option on `createBuffer`/`uploadBufferOnce`/`createStorageBuffer`/`beginUpload` |
| `Texture.stats` | `PendingUpload.Timing.Texture` (`Texture.TextureLoadStats`) | `Texture.createLoadStats`, stats option on `Texture.createFromDecoded` |
| `Texture.preloadImageDep` | explicit `Texture.initNative ()` | called once in `Shell.run` before `ScreenManager.init` |
| `Diagnostics.entries` / `total` | unchanged | documented process-global exception |

## Function signatures

```fsharp
// world/Project.fs
type Store = { mutable LastWritten : Registry; ... }
val createStore : unit -> Store
val load : Store -> Registry
val persist : Store -> Registry -> unit
val persistFrame : Store -> float -> Registry -> unit
val pollExternal : Store -> float -> Registry option

// state/CueView.fs
[<Struct>] type Row = { Path : int list; Depth : int; Label : string; Locked : bool; Branch : string }
type Cache = System.Collections.Generic.Dictionary<string, Cue * Row list>
val createCache : unit -> Cache

// render/DebugOverlay.fs
type State = { mutable Escalated : bool; ... }
val createState : unit -> State
val draw : State -> float -> unit

// render/Gpu.fs
type UploadStats = { mutable CreateNs : int64; ... }
val createUploadStats : unit -> UploadStats
val beginUpload : Device -> UploadStats option -> UploadBatch
val createBuffer : Device -> SDL.GPUBufferUsageFlags -> uint32 -> UploadStats option -> Buffer
val uploadBufferOnce : Device -> Buffer -> byte array -> UploadStats option -> unit
val createStorageBuffer : Device -> byte array -> UploadStats option -> Buffer

// render/Texture.fs
type TextureLoadStats = { mutable CreateNs : int64; mutable Creates : int }
val createLoadStats : unit -> TextureLoadStats
val createFromDecoded : Gpu.UploadBatch -> Gpu.Device -> DecodedImage -> TextureLoadStats option -> Texture
val initNative : unit -> unit
```

## Invariants

- **Per-state isolation.** Two independently constructed `GameplayState` values have distinct
  `Project` stores, `CueRows` caches and `PinnedEnvironment` values. Two `EditorState` values have
  distinct `CueRows` caches and transform/scheduled state.
- **Shared project store on copies.** Copying a `GameplayState` shares its `Project.Store` reference;
  it does not fork the watch state.
- **One store identity.** `Project.Store.LastAttempted` starts as the same `Registry` reference as
  `LastWritten`.
- **Per-load timing.** Each `PendingUpload` has a fresh `LoadTiming`; `printLoad` reads only its
  cursor's timing; creations outside a measured load pass `None` and are not measured.
- **No cycle or cluster reorder.** `world/Project.fs` and `render/Gpu.fs`/`Texture.fs` compile before
  the state that references their types. `state/CueView.fs` is inserted before `state/EditorState.fs`
  and references only `world/Cue.fs`. `render/DebugOverlay.fs` compiles before `screen/ScreenManager.fs`.
- **`SharedState` unchanged.** No gameplay or editor cache is added to `SharedState`.
- **Diagnostics unchanged.** Its report de-duplication, counts, allocation-free reads, and
  `clear`/`isLoud` API are unchanged.
