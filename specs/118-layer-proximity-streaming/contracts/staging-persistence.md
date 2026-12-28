# Contract: Staging, scenarios and project persistence

**Feature**: `118-layer-proximity-streaming` | **Date**: 2026-12-28

## Authored staging and scenarios

- `LayerTemplate` (`world/ZoneTemplate.fs`) keeps `Settings : LayerSettings`, so `ZoneStaging`,
  `ScenarioZone.capture`, `ScenarioRegistry`, `LayerAdd`, `LayerRemove`, `LayerReset`,
  `applyStaging`, `buildResetLayer`, `ZoneContents` capture/restore, fork and restage all preserve the
  complete streaming mode and payload.
- Runtime `Wanted` and `ProximityDwellSeconds` are never part of `LayerTemplate` or scenario
  capture. Every live-layer construction path (`createLayer`, install, occupy, replace, reset,
  staging/staging fork) normalizes them from `Settings` via `EnvironmentLayer.initialWanted` and sets
  dwell to zero.
- Staging/fork/restage re-applies identical layers without duplicates and preserves mode, manual
  boolean, proximity values and other settings exactly once.
- Reset to source preserves `Settings` (including streaming mode/proximity payload); undo/redo
  restores the prior arrangement and settings.
- Zone delete/undo captures/restores layers with settings; runtime state is re-derived when the zone
  is rebuilt/active.
- Inactive zones install layers with normalized wanted state but are not requested/pinned/streamed
  until active; activation evaluates streaming before request/reconcile.

## Project file (`world/Project.fs`)

Project format version is **3** (`projectVersion = 3`). No `Loaded` field or version-2 proximity
migration is retained.

```fsharp
[<SymbolicExpansion>]
type LayerProximityDto =
    { LoadDistance : float32
      UnloadDistance : float32
      DwellSeconds : float32 }

type LayerStreamingDto =
    | Manual of Loaded : bool
    | Proximity of Proximity : LayerProximityDto

[<SymbolicExpansion>]
type LayerSettingsDto =
    { Visible : bool
      Collision : bool
      Streaming : LayerStreamingDto }
```

Conversions:

| Direction | Mapping |
| --- | --- |
| `toLayerSettingsDto` | `Visible`/`Collision` copied; `Streaming` mapped to DTO variant/payload |
| `ofLayerSettingsDto` | DTO variant/payload mapped back; proximity validated with `EnvironmentLayer.validateProximity`, raising on invalid values |

- `ofProject` accepts version 1 (existing legacy single-environment template migration, which uses
  `defaultLayerSettings` = `Manual true`) or version 3; other versions raise the existing unsupported
  version error.
- A pre-feature project file (version 2 without `Streaming`) fails decode and follows the existing
  startup error path (reported, empty library); no project migration is implemented because no
  projects exist.
- Scenario `encodeContents`/`tryDecodeContents` use the same `LayerSettingsDto` and validate
  proximity values.

## Round-trip and reuse acceptance checks

- A project with 17 layers spanning `Manual true`, `Manual false` and several non-default
  `Proximity` payloads encodes/decodes with exact mode and values once.
- Capture/fork/restage preserve all modes and proximity values; no duplicate layers; runtime wanted/
  dwell are not serialized.
- Invalid proximity payloads in a project/scenario decode fail loudly through the existing error
  path.
- Undo/redo of mode, Manual toggle and proximity edits restores the prior authored settings and
  effects after reconciliation.
- `project.manifest` local files in the old shape are not accepted; regeneration starts from defaults.
