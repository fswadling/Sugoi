# Contract: Sky settings, modes and persistence

**Feature**: `112-panoramic-skydomes` | **Date**: 2026-12-26 | **FRs**: FR-001, FR-002, FR-006,
FR-008 | **Clarifications**: brightness 0–2; exact 2:1; existing diagnostics surface

## Value

```fsharp
type SkyMode = Disabled | Procedural | Panoramic

[<Struct>]
type Skydome.Settings =
    { Mode : SkyMode
      Zenith : Vector3
      Horizon : Vector3
      Panorama : string option
      Rotation : float32
      Brightness : float32 }
```

Defaults: `Mode = Disabled`, `Panorama = None`, `Rotation = 0.0f`, `Brightness = 1.0f`,
`Zenith`/`Horizon` as in spec 092.

## Validation (device-free, `Skydome` helpers)

| Rule | Result |
|---|---|
| `Mode = Panoramic` with `Panorama = None`/empty | Rejected (structural) |
| `Brightness` finite and `0 <= b <= 2` | Accepted; otherwise rejected (edit rejected, previous value kept) |
| `Rotation` finite | Accepted and normalized to `[0, 360)`; non-finite rejected |
| `Panorama = Some reference` | Accepted structurally even if the file is missing/unreadable/not 2:1 (runtime residency reports the failure; FR-009) |
| Inactive fields | Always retained; mode switches never clear the other mode's settings |

`normalizeRotation degrees = ((degrees % 360) + 360) % 360` for finite values.

## Project file / scenario DTO

```fsharp
[<SymbolicExpansion>]
type SkydomeDto =
    { Enabled : bool
      Zenith : Vec3Dto
      Horizon : Vec3Dto
      Mode : SkyMode option
      Panorama : string option
      Rotation : float32 option
      Brightness : float32 option }
```

Encoding:
- writes `Mode`, `Panorama`, `Rotation`, `Brightness`, `Zenith`, `Horizon`;
- writes `Enabled = (Mode <> Disabled)` for legacy readability.

Decoding:
- `Mode = Some m` → `m`;
- `Mode = None`, `Enabled = true` → `Procedural`; `Mode = None`, `Enabled = false` → `Disabled`;
- `Rotation = None` → `0.0f`; `Brightness = None` → `1.0f`; `Panorama = None` → `None`;
- Zenith/Horizon are always read from the DTO;
- structural validation (mode-without-reference, brightness range/finiteness, rotation finiteness)
  runs after mapping and raises on violation (project/scenario decoder reports it).

The same `SkydomeDto` is used in `StagingDto` and `TemplateDto`, so project saves and scenario
staging both preserve the full sky value (FR-008).

## Undo and staging

- `Command.SetSkydome (ZoneId, Previous : Settings, Next : Settings)` is the single reversible
  step for every committed sky edit (discrete or completed gesture).
- A no-op commit (`Previous = Next`) records nothing.
- Undo/redo writes the settings to the named zone only (zone isolation); the residency
  reconciler reacts to the resulting reference/mode.
- `ZoneTemplate`, `ZoneStaging`, `ScenarioZone.captureStaging` and `GameplayState.applyStaging`
  continue to carry `Skydome.Settings` unchanged in shape.
- `ZoneContents` (`world/Zone.fs`, used by zone delete and world clear undo) also captures and
  restores `Skydome.Settings`; residency is reconciled after the restore.

## MCP surface (spec 108 compatibility)

`skydomeJson` in `mcp/Tools.fs` exposes at least:
`enabled` (derived `Mode <> Disabled`), `mode` (`Disabled|Procedural|Panoramic`), `zenith`,
`horizon`, `panorama` (string or null), `rotation`, `brightness`.

`set_zone_skydome` accepts optional `mode`, `panorama`, `rotation`, `brightness`, `enabled`
(legacy: `true` → `Procedural`, `false` → `Disabled` unless `mode` given), `zenith`, `horizon`;
applies the same validation and returns an error outcome on invalid values; one call is one
`SetSkydome` step.
