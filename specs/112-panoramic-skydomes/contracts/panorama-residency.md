# Contract: Panorama discovery, validation and residency

**Feature**: `112-panoramic-skydomes` | **Date**: 2026-12-26 | **FRs**: FR-003, FR-009, FR-010,
FR-011 | **Clarifications**: `assets/skies` folder; exact 2:1; existing diagnostics surface

## Discovery

- `Assets.discoverSkies (root: string) : string array` (used by `Assets.scan` and callable in
  tests) enumerates `<root>/skies` recursively and returns files with extensions
  `.png`, `.jpg`, `.jpeg`, `.bmp`, `.tga`, `.webp` (case-insensitive).
- Each result is an assets-root-relative path with `/` separators (e.g. `skies/city.png`),
  sorted ordinally. A missing `skies` directory returns an empty array.
- `AssetManager.Skies` holds the result; the Inspector picker lists exactly this array.

## Reference resolution

`Assets.resolveSkyReference (root: string) (reference: string) : Result<string, string>`:

- rejects an empty or whitespace-only reference;
- rejects an absolute path (`Path.IsPathRooted`) and a path that canonicalizes outside the
  canonical assets root (`Path.GetFullPath` prefix check);
- resolves to the canonical absolute file path; a missing file is **not** rejected here (the
  validator reports it as unreadable/missing).

The stored reference is the assets-root-relative string. `project.manifest` and scenario staging
preserve it verbatim (FR-008).

## Validation and wording

Device-free rule:

- exact aspect: accepted iff `width > 0 && height > 0 && width = 2 * height`. A `3:1`, `1:2` or
  rounded `2049×1024` image fails.
- readable: the file must decode as an image (the production decoder is `Texture.decode`; tests
  may pass a fake `DecodedImage` decoder through `Skydome.validateWith`).

Failure reasons include the expected format. Canonical forms:

```text
not a readable image: <decoder reason>; expected a readable 2:1 image (width = 2 × height)
aspect 3x1 is not exactly 2:1 (got 2049×1024); expected a readable 2:1 image (width = 2 × height)
```

- **Picker rejection**: an invalid selection leaves the zone's `Skydome` and undo history
  unchanged and shows the reason inline in the sky section (transient).
- **Load / broken active reference**: a stored reference in `Mode = Panoramic` that fails to
  resolve, read, or pass 2:1 is retained in the settings, yields the disabled sky appearance
  (nothing drawn), and reports **one** diagnostic through the existing `Diagnostics.reportf`
  surface (on-screen diagnostics list/report and console log):
  `sky '<zone>': panorama '<reference>' could not be used: <reason>`.
  Replacing the reference with a valid selection (or changing mode away and back) retries and
  restores the sky.

## Residency API

```fsharp
// render/Skydome.fs
[<Struct>]
type Resident = { Key : TextureCompression.ResidentKey; Texture : Texture.Texture }

type Residency =
    | Unloaded
    | Loaded of Reference : string * Resident : Resident
    | Failed of Reference : string * Reason : string

// world/Assets.fs
val discoverSkies : root: string -> string array
val resolveSkyReference : root: string -> reference: string -> Result<string, string>
val validateSkyReference : manager: AssetManager -> reference: string -> Result<unit, string>
val acquireSkyWith : cacheDir: string option -> manager: AssetManager -> reference: string -> Result<Skydome.Resident, string>
val acquireSky : manager: AssetManager -> reference: string -> Result<Skydome.Resident, string>
val releaseSky : manager: AssetManager -> resident: Skydome.Resident -> unit

// world/Zone.fs
val reconcileSky : name: string -> zone: Zone -> assets: Assets.AssetManager -> unit
val releaseSky : zone: Zone -> assets: Assets.AssetManager -> unit
```

- `validateSkyReference` resolves the reference (above) and runs the readable/exact-2:1
  validation with `Skydome.validateFile` (`Texture.decode`); it returns the canonical reason
  (including the expected format) on failure and `Ok ()` on success. It decodes no GPU resource
  and is device-free, so the picker and headless tests share it.

- `acquireSkyWith`:
  1. resolves the reference (above);
  2. prepares the image with `Texture.prepareWith cacheDir path Display` (existing content-
     addressed cache; hit avoids decode/encode; miss decodes and encodes per spec 110);
  3. validates exact 2:1 on the prepared `Width`/`Height` (a non-2:1 image is an error and is
     not made resident);
  4. acquires the texture through the existing `Loader.Textures` table with
     `MaterialRole.Sky` (`interpretationOf Sky = Display`), in a one-shot upload batch
     (`Gpu.beginUpload`/`finishUpload`, abort on failure), and returns `Resident`.
  Missing/corrupt/unreadable/aspect failures return `Error` with a reason; they never throw to
  the caller.
- `acquireSky` uses the default derived cache directory.
- `releaseSky` decrements the loader refcount for `resident.Key` with role `Sky` and frees the
  GPU texture at zero.
- `MaterialRole.Sky` maps to `TextureInterpretation.Display` (BC7 S-RGB/display rules, mip levels,
  memory reporting and cache cleanup of specs 110/111); `TextureReport` role name is `sky`.
- Compatible acquires of the same source path, content revision and display interpretation share
  one resident `ResidentKey` and one GPU texture (refcount 2 for two users). Releasing one keeps
  the other resident; releasing the last frees the texture and retracts its bytes.
- Rotation/brightness changes never touch the reference, so no acquire/release, compression or
  upload occurs (zero uploads; SC-005).
- A source file changed on disk is picked up on the next project load: `Texture.prepare` hashes
  the current bytes to form the revision, so the next acquire misses the old entry and uses the
  new content (FR-010). Live external file monitoring is out of scope.

## Per-zone reconciliation

`Zone.reconcileSky name zone assets` compares the desired reference
(`Some reference` iff `zone.Skydome.Mode = Panoramic`, else `None`) with `zone.SkyResidency`:

| Situation | Action |
|---|---|
| Desired `Some R`, `Loaded(R, _)` | No-op |
| Desired `Some R`, `Failed(R, _)` | No-op (one diagnostic already emitted; no retry spinner) |
| Desired `Some R`, `Loaded(R1, _)` with `R1 <> R` | `releaseSky R1`; acquire `R` |
| Desired `Some R`, `Unloaded` | Start/reuse off-thread preparation of `R`, then upload on completion → `Loaded(R, resident)` or `Failed(R, reason)` |
| Desired `Some R`, `Failed(R1, _)` with `R1 <> R` | Acquire `R` |
| Desired `None`, `Loaded(_, resident)` | `releaseSky resident` → `Unloaded` |
| Desired `None`, `Failed _` | `Unloaded` (no diagnostic) |

On acquire failure the transition emits exactly one diagnostic naming the zone, reference and
reason and stores `Failed(R, reason)`; it never throws to the frame loop.

- `GameplayScreen.update` calls `reconcileSky` for every present zone each frame (steady state
  is a comparison with no allocation or GPU work).
- Preparation (decode, BC7 encode, mip generation, cache write) runs off the frame thread via
  `Assets.requestSky`/`tryTakeSky`; while it is in flight the zone stays `Unloaded` and draws
  no sky. Upload (`acquirePreparedSky`) and failure reporting happen on the render thread.
- `GameplayState.applyStaging` (scenario fork/stage) and `Selection.setSkydome` start
  reconciliation for the affected zone immediately; the reference becomes resident as soon
  as its preparation completes.
- `GameplayState.deleteZone` and `replaceZones` call `Zone.releaseSky` before dropping zones.
- Rendering draws a panorama only when `Mode = Panoramic` and the residency is `Loaded` for the
  exact current reference; otherwise the disabled appearance is drawn (FR-009 — never a
  different image).

## Memory and reporting acceptance

- A 4096×2048 display panorama with full mip levels occupies at most 11 MiB of resident texture
  payload across two simultaneous compatible uses (one shared `ResidentKey`; SC-005).
- The texture report lists the source path with role `sky`, the chosen format/levels/bytes and
  no bypass when compressed; cache cleanup (spec 111) governs its derived cache entries like any
  other source image.
- Ten rotation and brightness edits change the report's row set not at all and create no new
  texture uploads.
