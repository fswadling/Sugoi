# Contract: Staging and persistence

**Feature**: `117-layer-unloading` | **Date**: 2026-12-27

## Authored staging

`LayerTemplate.Settings : LayerSettings` already carries the new field; `ZoneStaging` shape is
unchanged. The following paths preserve `Loaded` without structural change:

- `ZoneTemplate.layerTemplateOf` (capture: linked and editable layers copy `Settings`)
- `ScenarioZone.captureStaging` / `ScenarioZone.capture`
- `GameplayState.applyStaging` (zone staging, fork, restage; `installLayerNamed` uses template
  settings; pin set filters on `Settings.Loaded`)
- `Zone.createLayer` (new layers: default `Loaded = true`)
- `Zone.buildResetLayer` / `replaceLayerWith` (reset copies `before` settings including `Loaded`)
- `Zone.captureZone` / `occupyZoneWith` (zone delete/undo restores layer values with settings)
- `Zone.installLayerWith`, `Zone.removeLayer` (order/identity preserved)

Fork/restage with identical staging must leave no duplicate layers (existing rule); unloaded layers
install disabled and are not requested or reconciled to `Active`.

## Project file (`world/Project.fs`)

```fsharp
[<SymbolicExpansion>]
type LayerSettingsDto =
    { Visible : bool
      Collision : bool
      Locked : bool
      Loaded : bool option }
```

- Encode: `toLayerSettingsDto` sets `Loaded = Some s.Loaded`.
- Decode: `ofLayerSettingsDto` sets `Loaded = defaultArg s.Loaded true`.
- Version stays `projectVersion = 2`; `ofProject` still accepts versions 1 and 2.
- V1 legacy template migration (`ofLegacyTemplate`) uses `defaultLayerSettings` (`Loaded = true`).

### Migration rule (verified)

Prime 11.5.2 parses a missing `bool` as `false` and a missing option as `None`. Therefore:
- a pre-feature v2 `LayerSettingsDto` without `Loaded` decodes to `None` → `Loaded = true`;
- a v1 single-environment template decodes to one editable layer with `Loaded = true`.

### Tests

- Round-trip: a 17-layer zone mixing loaded and unloaded layers preserves every `Loaded` state
  exactly once (including `Loaded = false` staying `false` and `Loaded = true` staying `true`).
- Legacy v2 with layer settings missing `Loaded` decodes to loaded (`true`).
- V1 empty/single-environment migration produces zero layers / one editable layer with `Loaded =
  true` and unchanged parts/props.
- Capture → fork → restage a scenario containing loaded and unloaded mixed layers: resulting layers
  match exactly once with the same loaded states; restaging identical staging adds no duplicates.
- Delete zone with an unloaded layer and undo: the layer returns with `Loaded = false` and is not
  requested/pinned.
- Reset an editable (resident-source) unloaded layer to source: `Loaded = false` and other settings
  preserved; undo restores the prior arrangement with `Loaded = false`.
