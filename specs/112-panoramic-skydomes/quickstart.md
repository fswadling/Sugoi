# Quickstart: Validating panoramic skydomes

**Feature**: `112-panoramic-skydomes` | **Date**: 2026-12-26

This guide validates the feature end to end. Implementation details live in
[data-model.md](./data-model.md), [contracts/](./contracts/), and the later `tasks.md`.

## Prerequisites

- .NET 10 SDK (or a runtime with roll-forward available for the test host).
- Repository checked out at the `112-panoramic-skydomes` feature state.
- `glslc` if the panoramic shader is edited (`shaders/skydome_pano.frag` → `.spv`); the compiled
  `.spv` file is committed.
- For the visual section: a desktop GPU with the BC7/BC5 support gate of spec 110, and the local
  classroom/environment assets (assets are local, not tracked by git).
- No GPU device is required for the headless checks.

## 1. Headless checks (primary validation)

```sh
DOTNET_ROLL_FORWARD=Major dotnet test test/Sugoi.Tests.fsproj --filter "FullyQualifiedName~PanoramicSkydomeTests|FullyQualifiedName~SkydomeTests|FullyQualifiedName~ProjectTests|FullyQualifiedName~ScenarioForkTests|FullyQualifiedName~McpTests|FullyQualifiedName~TextureResidencyTests"
```

Expected green coverage:

| Area | Assertion |
|---|---|
| Defaults and modes | A fresh zone/sky is `Disabled`, 0°, brightness 1, no reference, with spec 092's colours; all three modes exist and switching retains inactive settings. |
| Legacy interpretation | A pre-feature DTO without a mode decodes `Enabled = true` as `Procedural`, `Enabled = false` as `Disabled`, keeping colours; new fields default to 0/1/none. |
| Validation | Exact 2:1 accepts 2×1, 4×2, 4096×2048 and rejects 3×1, 1×2, 2049×1024, with a reason naming the expected format; the decoder seam reports missing/unreadable files; brightness accepts 0/1/2 and rejects negatives, >2, NaN/infinity; rotation wraps negative and >360 values. |
| Picker rejection | An incompatible/unreadable selection leaves the zone's sky and undo history unchanged and reports the reason (contract wording). |
| Discovery / resolution | `Assets.discoverSkies` finds supported extensions recursively under `skies/`, returns sorted assets-relative paths; absolute or root-escaping references are rejected; a missing skies folder yields an empty list. |
| Undo / live gesture | A drag previews in place and commits one `SetSkydome` step on release; undo reverses the whole drag and redo restores the final value in the edited zone; a no-op records nothing; zone isolation holds. |
| Persistence / staging | Mode, reference, rotation, brightness and procedural colours round-trip through project encodes and scenario capture/fork with and without an environment. |
| Residency sharing | Two compatible acquires share one resident/refcount; releasing one keeps the other; releasing the last frees; a reference change releases the old image; leaving `Panoramic` releases; a broken reference becomes `Failed`, reports one diagnostic naming zone/reference/reason and draws nothing. |
| Zero-upload edits | Rotation/brightness changes keep the same resident key and cause no acquire/release or upload. |

## 2. Residency and memory (SC-005)

Headless assertions use a seeded derived cache + fake loader entry so no GPU is needed. On a
real machine:

```sh
export FFS_TEXTURE_REPORT=/tmp/sugoi-sky-report.tsv
export FFS_TEXTURE_CACHE=/tmp/sugoi-sky-cache
```

1. Place a 4096×2048 panorama at `assets/skies/reference.png` (exact 2:1) **before** starting
   the app; the `assets/skies/` folder is scanned once at project load (no live directory watch).
2. Start Sugoi with the variables above: `dotnet run`.
3. Assign it to two zones in `Panoramic` mode. Let the sky settle.
4. Inspect `/tmp/sugoi-sky-report.tsv`: one row for the source path with role `sky`, `BC7_SRGB`
   (or a documented bypass), full mip levels, and its payload at most 11 MiB across the two
   simultaneous uses (one shared row, not two).
5. Rotate and dim one zone ten times; the row set and bytes stay identical and no new texture
   upload/creation appears in the log/timing.
6. Edit the source image on disk and restart/reload the project; the new content is used (new
   revision in the report; a stale cache entry is removed by spec 111 cleanup).

## 3. Project, scenario and diagnostics (US3 / SC-004 / SC-006)

1. Register a scenario whose zones use the three modes (including two zones sharing a panorama
   with different rotation/brightness) and an environment-less zone; save, reload the app and
   fork it. Each zone restores its own sky; switching zones shows no previous sky.
2. Legacy fixture: a pre-feature project/scenario DTO with `Enabled` true/false loads as
   `Procedural`/`Disabled` with unchanged colours and sun.
3. Broken reference (three causes): exercise each in turn and reopen the zone:
   - **missing**: rename or delete the referenced image;
   - **corrupt**: replace it with non-image bytes;
   - **incorrect aspect**: replace it with a 3:1 image.
   In each case the sky draws nothing (disabled appearance), the existing diagnostics
   list/report and console log show one message naming the zone, reference and reason (with
   distinct readable/missing, corrupt and non-2:1 aspect reasons), and the reference is
   retained; pick a valid replacement and the sky returns; saving the repaired project
   succeeds.
4. Rejection: pick a 3:1 or corrupt file in the inspector; the previous valid sky remains, the
   inline reason names the expected 2:1 format, and undo history is unchanged.

## 4. Visual acceptance (US1 / US2 / SC-001–SC-003)

Use the local acceptance fixture assumed by the spec (a room whose windows open onto the sky
with no surrounding backdrop mesh), plus an empty zone:

1. In an empty zone with a seamless panorama labelled with six high-contrast compass/direction
   markers, select the sky in `Panoramic` mode: the whole image wraps around, the horizon is
   upright, every marker remains legible at the reference 1920 × 1080 view and there is no extra
   sun.
2. In the windowed room, walk between windows at a fixed viewing direction: distant landmarks
   keep their direction while near objects move across them and opaque surfaces hide the sky.
3. Complete a full turn and look at both poles: no gap, duplicated strip, inverted sky or exposed
   clear colour; poles are distinct; selecting scenery and moving through the zone work as
   before.
4. Compose: assign the same image to two zones, rotate one by 90° (landmark moves one quarter
   turn clockwise, no horizon tilt; a full turn restores alignment), dim the other (only the sky
   darkens; zone lighting changes leave the panorama unchanged).
5. At brightness 0, 0.5 and 1 a midtone sky patch measures black, half and full reference linear
   intensity within 2% of full intensity in a fixed 1920×1080 view; opaque foreground pixels are
   unchanged under fixed lighting; a landmark shifts at most one pixel after a 10 m camera
   translation at fixed orientation or a full 360° turn; a 90° rightward camera turn recovers
   the centre landmark after a +90° sky rotation.
6. Drag rotation/brightness across several values and release: undo reverses the whole drag,
   redo restores the final value in the edited zone only.
7. Switch Procedural → Panoramic → Disabled → Procedural: both enabled modes retain their last
   settings; disabled draws no sky.
8. Editor and play agree at matching camera and sky settings.
