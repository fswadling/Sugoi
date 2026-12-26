# Data Model: Panoramic skydomes

**Feature**: `112-panoramic-skydomes` | **Date**: 2026-12-26

## Sky mode

```fsharp
type SkyMode =
    | Disabled
    | Procedural
    | Panoramic
```

Exactly three modes (FR-001). `Disabled` draws nothing; `Procedural` draws spec 092's gradient and
light-directed sun; `Panoramic` draws the equirectangular panorama.

## Sky settings (on a zone, in staging and in a scenario)

```fsharp
[<Struct>]
type Settings =
    { Mode : SkyMode
      Zenith : Vector3         // linear rgb, procedural overhead colour (spec 092)
      Horizon : Vector3        // linear rgb, procedural horizon colour (spec 092)
      Panorama : string option // assets-root-relative image reference, e.g. Some "skies/classroom.png"
      Rotation : float32       // degrees, normalized to [0, 360)
      Brightness : float32 }   // linear intensity multiplier, 0..2 inclusive
```

Defaults (`Skydome.defaultSettings`):

| Field | Default |
|---|---|
| `Mode` | `Disabled` |
| `Zenith` / `Horizon` | spec 092's reference colours (unchanged) |
| `Panorama` | `None` |
| `Rotation` | `0.0f` |
| `Brightness` | `1.0f` |

Validation rules (device-free, enforced in `Skydome`):

- `Mode = Panoramic` requires `Panorama = Some reference` with a non-empty reference string.
- `Brightness` is finite and within `[0, 2]` inclusive (clarified range).
- `Rotation` is finite and is normalized by `((r % 360) + 360) % 360`; any finite value is valid
  and negative/>360 values wrap consistently.
- Inactive settings are retained: a `Disabled`/`Procedural` zone may keep a `Panorama` reference,
  rotation and brightness; a `Panoramic` zone keeps its procedural colours.
- An image file that is missing, unreadable or not exactly 2:1 is **not** a settings-structure
  error for a stored reference: the reference is retained and residency reports a load failure
  (FR-009). Selection through the picker rejects it before committing.

## Panorama reference

- An **assets-root-relative** path string under `<assets root>/skies/` (for example
  `skies/classroom.png`), normalized to `/` separators.
- Resolved with `Path.Combine(canonicalAssetsRoot, reference)`; the canonical result must be a
  file path under the canonical assets root. Empty/absolute references and references that escape
  the root are rejected.
- Identity for residency and cache is the existing `TextureCompression.ResidentKey`
  (`Path` = canonical absolute source path, `Revision` = SHA-256 of source content,
  `Interpretation = Display`) — independent of zone rotation/brightness (FR-010).

## Discovered panorama catalogue

```fsharp
// on Assets.AssetManager (new field)
Skies : string array   // sorted assets-root-relative references under <root>/skies
```

- Discovered by `Assets.scan` (and exposed for tests as `Assets.discoverSkies root`) by
  enumerating `<root>/skies` recursively for files whose extension is one of
  `.png`, `.jpg`, `.jpeg`, `.bmp`, `.tga`, `.webp` (case-insensitive).
- Paths are normalized to `/` separators and sorted ordinally for a deterministic picker.
- A missing `skies` directory yields an empty array (expected first use).

## Resident panorama

```fsharp
[<Struct>]
type Resident =
    { Key : ResidentKey            // canonical source path + content revision + Display
      Texture : Texture.Texture }  // the shared resident GPU texture (refcounted in Assets.Loader)

type Residency =
    | Unloaded
    | Loaded of Reference : string * Resident : Resident
    | Failed of Reference : string * Reason : string
```

- `Zone` gains `mutable SkyResidency : Skydome.Residency`, initialized to `Unloaded`.
- `Loaded` holds one refcount increment in `Assets.Loader.Textures` for `Key` with role
  `MaterialRole.Sky` (interpretation `Display`).
- `Failed` retains the reference and reason for the current state; it is not retried until the
  reference or mode changes. A failure reports one diagnostic through `Diagnostics.reportf`
  (naming zone, reference and reason) at the transition.

## Residency state transitions (per present zone, reconciled)

| Settings / current state | Result |
|---|---|
| `Mode = Panoramic`, reference `R`, `Unloaded` | `acquireSky R`: `Loaded(R, resident)` or `Failed(R, reason)` + one diagnostic |
| `Mode = Panoramic`, reference `R`, `Loaded(R, _)` | Keep (no-op; rotation/brightness edits do not disturb the resident) |
| `Mode = Panoramic`, reference `R`, `Failed(R, _)` | Keep (no repeated diagnostic or retry) |
| `Mode = Panoramic`, reference `R2`, `Loaded(R1, _)` with `R1 <> R2` | Release `R1`, then acquire `R2` |
| `Mode = Panoramic`, reference `R2`, `Failed(R1, _)` with `R1 <> R2` | Acquire `R2` |
| `Mode = Disabled`/`Procedural` (or no reference), `Loaded(_)` | Release the resident → `Unloaded` |
| `Mode = Disabled`/`Procedural`, `Failed(_)` | → `Unloaded` (no diagnostic) |
| Zone deleted or world cleared while `Loaded` | Release the resident before the zone is dropped |
| Two zones with the same `R` simultaneously | Both `Loaded(R, resident)`; loader refcount is 2, one GPU texture; releasing one keeps the other resident |

A `Loaded` entry whose reference does not match the zone's current `Panorama` is never drawn
(FR-009: never silently display a different image).

## Rendering inputs (derived from settings + residency)

| Mode | What is drawn | Pipeline |
|---|---|---|
| `Disabled` | Nothing (scene clears as before) | — |
| `Procedural` | spec 092 sky sphere with `Zenith`, `Horizon` and light-directed sun | `Gpu.SkydomePipeline` (unchanged) |
| `Panoramic` and `Loaded(R, resident)` where `Panorama = Some R` | equirectangular panorama scaled by `Brightness`, rotated by `Rotation` | `Gpu.SkydomePanoramicPipeline` (new) |
| `Panoramic` but `Unloaded`/`Failed`/reference mismatch | Nothing (disabled appearance) | — |

The panorama shader is fed the camera's rotation-only view-projection (existing
`skydome.vert.spv`), a `vec4` transform `(rotationRadians, brightness, 0, 0)` and the resident
texture with a sky sampler (U repeat, V clamp). Mapping equations and orientation are fixed in
[contracts/sky-render.md](./contracts/sky-render.md).

## Project file and scenario DTO

```fsharp
[<SymbolicExpansion>]
type SkydomeDto =
    { Enabled : bool            // legacy flag, written as (Mode <> Disabled)
      Zenith : Vec3Dto
      Horizon : Vec3Dto
      Mode : SkyMode option     // absent in pre-feature files
      Panorama : string option
      Rotation : float32 option
      Brightness : float32 option }
```

- Encoding writes all fields and `Enabled = (Mode <> Disabled)`.
- Decoding a missing `Mode` maps `Enabled = true` → `Procedural`, `false` → `Disabled`,
  retaining the colours; missing `Rotation`/`Brightness` default to `0`/`1`; `Panorama` defaults
  to `None` (FR-001 legacy interpretation).
- Decoding validates structural rules (D1 rules above) and raises on violation, which the project
  loader/scenario decoder reports through the existing error path.
- The same DTO is used for zone staging and for the environment template, so scenario capture and
  project saves both preserve mode, reference, rotation, brightness and procedural colours
  (FR-008).

## Undo / editor transient model

- `Command.SetSkydome (ZoneId, Previous : Settings, Next : Settings)` is unchanged in shape; it
  now carries the extended `Settings`.
- `EditorState` gains transient (not persisted, not undoable) fields:
  - a sky gesture record for live preview: `Zone : string * Before : Settings` (one active
    gesture at a time);
  - the latest picker rejection message for the active zone's sky (cleared on the next sky
    draw/selection/zone change);
  - a pending-panoramic marker for "Panoramic selected but no reference yet".
- Every committed discrete edit or completed drag is one `SetSkydome` step scoped to the edited
  zone; a drag that returns to its starting value or a no-op commit records nothing (FR-007).
- `ZoneContents` (`world/Zone.fs`, used by zone delete/undo and world clear undo) additionally
  captures and restores the zone's `Skydome : Settings`, so a zone's authored sky survives zone
  deletion undo and world-clear undo; residency is reconciled after restore.
