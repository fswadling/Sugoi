# Research: Panoramic skydomes

**Feature**: `112-panoramic-skydomes` | **Date**: 2026-12-26

## D1 — Sky value, three modes and legacy interpretation

- **Decision**: Replace `Skydome.Settings.Enabled : bool` with `Mode : SkyMode` (`Disabled |
  Procedural | Panoramic`) while keeping the procedural `Zenith`/`Horizon` colours. Add
  `Panorama : string option`, `Rotation : float32` (default `0`, normalized to `[0, 360)`) and
  `Brightness : float32` (default `1`, valid `[0, 2]`). `Skydome.defaultSettings` is
  `Mode = Disabled`, `Panorama = None`, `Rotation = 0`, `Brightness = 1` and the spec 092 colours.
  Legacy project values without a mode map `Enabled = true` to `Procedural` and `Enabled = false`
  to `Disabled`, retaining the colours and defaulting the three new fields.
- **Rationale**: Satisfies FR-001/FR-002/FR-006 and clarifications 2 (brightness 0–2) and 4
  (exact 2:1), keeps one record so mode switches preserve inactive settings, and stays a struct
  like the rest of the zone-level authored values.
- **Alternatives considered**:
  - `Enabled` plus optional panorama fields: cannot express "procedural or panoramic" cleanly and
    contradicts "exactly three sky modes"; rejected.
  - Separate records per mode (a DU carrying payloads): adds per-mode construction/conversion and
    makes "preserve the inactive mode's settings" a manual merge; rejected for the single flat
    record.
  - Unbounded brightness (`finite >= 0`): contradicts the clarified 0–2 range and the project's
    bounded drag controls; rejected.

## D2 — Panorama folder, discovery and reference form

- **Decision**: `Assets.scan` discovers panorama candidates by enumerating
  `<assets root>/skies` recursively for files with a supported image extension
  (`.png`, `.jpg`, `.jpeg`, `.bmp`, `.tga`, `.webp`, case-insensitive), normalizes separators and
  stores sorted, assets-root-relative references (e.g. `skies/classroom.png`) in a new
  `AssetManager.Skies : string array`. A reference is resolved by joining it to the canonical
  assets root; absolute paths, empty paths and paths that escape the root are rejected. The stored
  project value is exactly this reference. The picker lists only the discovered array.
- **Rationale**: Implements clarification 1 (a dedicated `assets/skies/` folder scanned for image
  files) without adding a new manifest kind. Relative to the assets root matches every existing
  project content path (`assets/README.md`: manifest paths are relative to `assets/`), works with
  temp roots in headless tests, and fixes the exact base deferred at clarification time. Sorted
  discovery keeps the picker deterministic.
- **Alternatives considered**:
  - Scanning every image under `assets/`: includes thousands of internal glTF/environment
    textures and non-2:1 maps; noisy and expensive; rejected.
  - A manifest-driven `assets/skies` asset kind (like audio): introduces a new asset vocabulary
    and loading path for no stated value; the spec's reference is directly an image path;
    rejected.
  - Project-root-relative paths (`assets/skies/foo.png`): would require the asset manager to
    also know the project root separately from the assets root it already receives; rejected in
    favour of the existing assets-relative convention.
  - Rescanning on every picker open: extra I/O and a second source of truth; startup scan matches
    the rest of `Assets`; rejected.

## D3 — Image validation, error wording and diagnostic surfaces

- **Decision**: Add pure helpers in `render/Skydome.fs`:
  - `validateDimensions width height : Result<unit, string>` — exact `width = 2 * height`; the
    failure text includes the observed dimensions and the expected format
    (`expected a readable 2:1 image (width = 2 × height)`).
  - `validateWith (decode: string -> DecodedImage) path : Result<int * int, string>` — wraps the
    decoder; missing/corrupt/decoder errors become a failure reason that includes the same
    expected-format wording; production passes `Texture.decode` (`validateFile`).
  - `normalizeRotation` (finite degrees → `[0, 360)`) and `trySetBrightness` (finite and in
    `[0, 2]`).
  - Structural settings validation (in `Skydome`): `Panoramic` requires a non-empty reference;
    brightness must be finite in range; rotation must be finite and is wrapped.
  The picker calls the reference validator and shows the returned reason (plus expected format)
  inline as a transient inspector message; an invalid selection changes no setting and records
  no undo step. A broken **stored** active reference at reconcile time reports once through the
  existing `Diagnostics.reportf` surface (on-screen list and console log) naming the zone,
  reference and reason, and renders the disabled appearance (§ D5).
- **Rationale**: FR-003/FR-009/FR-011, clarification 4 (exact ratio) and clarification 5
  (existing diagnostics list/report and log). The decoder seam makes unreadable-image validation
  assertable headlessly without SDL_image/native samples, while production reuses the real
  decoder. A single wording keeps the picker rejection and the load diagnostic consistent.
- **Alternatives considered**:
  - Tolerance around 2:1: rejected by clarification 4.
  - Clearing the stored reference or failing project load on a missing file: FR-009 requires
    retaining the reference and rendering disabled; rejecting the whole project is harsher and
    contradicts the recovery flow.
  - Reporting the load diagnostic every frame while residency is failed: floods the diagnostics
    tally (`Diagnostics` counts repeats); rejected in favour of reporting on the state transition.
  - Showing only an inline inspector error for missing stored images: rejected by clarification
    5; the picker's own rejection message stays inline because it is immediate selection feedback,
    not the load diagnostic.

## D4 — Rendering: procedural unchanged, new equirect panoramic path

- **Decision**: Keep the spec 092 procedural shader and `SkydomePipeline` untouched. Add a new
  fragment shader `shaders/skydome_pano.frag` (compiled to `.spv`) sharing
  `shaders/skydome.vert.spv` and the same full-sphere geometry, with one fragment uniform buffer
  (`vec4 uTransform`: `x = rotationRadians`, `y = brightness`) and one fragment sampler
  (`set = 2, binding = 0`, the fragment-sampler set used by `static.frag`). Add
  `Gpu.SkydomePanoramicPipeline`, created/destroyed beside `SkydomePipeline`; add the new shader to
  the `.fsproj` shader-copy target. `Skydome` owns a dedicated sky sampler
  (`AddressModeU = Repeat`, `AddressModeV = ClampToEdge`, linear filtering/mipmap) and a reused
  one-entry sampler-binding array. The mapping from the camera-centred world direction `d`
  (y up) is:
  - `lat = clamp(d.y, -1, 1)`, `v = 0.5 - asin(lat) / PI`
  - `lon = atan(d.x, -d.z) - rotationRadians`, `u = 0.5 + lon / (2*PI)`
  - sample `uPanorama` at `(u, clamp(v, 0, 1))`, multiply the linear sample by `brightness`,
    gamma-encode at output (`pow(color, 1/2.2)`), alpha 1.
  At rotation 0 the image centre (`u = 0.5`) faces world horizontal forward `-Z` (the default
  camera horizontal forward), image right maps to camera right (`+X`), top maps `+Y`, horizon is
  `v = 0.5`. U wraps (Repeat); V clamps (poles distinct). Positive rotation in degrees converts to
  radians and is subtracted from longitude, so landmarks move clockwise viewed from above and a
  +90° sky rotation is cancelled by a 90° rightward camera turn (SC-002). The panoramic fragment
  has no sun, gradient, lighting or shadows. `GameplayScreen.renderScene` chooses by mode:
  `Procedural` → existing draw; `Panoramic` → panoramic draw only when residency is `Loaded` for
  the current reference; `Disabled` or any mismatch → draw nothing.
- **Rationale**: FR-004/FR-005/FR-007 and SC-002/SC-003. Reusing the vertex stage and sphere
  keeps the camera-centred, depth-less, behind-geometry guarantees of spec 092 and introduces no
  selectable object, collider or environment change. Keeping the procedural pipeline separate
  avoids putting a dummy sampler binding on the validated procedural path. The mapping convention
  was checked against the spec's rotation sign and default forward direction; the linear multiply
  before gamma encode matches SC-003's 0/0.5/1 measurements.
- **Alternatives considered**:
  - One shader with a mode flag and a placeholder-sampled texture in procedural mode: touches the
    existing procedural shader and binds an unused texture every procedural frame; rejected.
  - Reusing `Texture.createFromPrepared`'s Repeat-everywhere sampler: V Repeat bleeds the top row
    into the bottom row at the poles and across mip filtering; a sky sampler with clamped V is
    more correct.
  - Mapping on the CPU or pre-rotating the image into a new texture: rotation/brightness edits
    would re-encode/upload (violates FR-010/SC-005) and allocate per frame; rejected.
  - Converting the panorama to a cubemap at load: out of scope per spec assumptions.

## D5 — Residency, sharing, zero-upload edits and broken references

- **Decision**: Add `MaterialRole.Sky` mapping to `TextureInterpretation.Display` (BC7 S-RGB
  display rules, report role `sky`, existing cache/cleanup from 110/111). Define
  `Skydome.Resident` (`Key : ResidentKey`, `Texture : Texture.Texture`) and a per-zone
  `Skydome.Residency = Unloaded | Loaded of Reference : string * Resident | Failed of
  Reference : string * Reason : string`, stored in a new mutable `Zone.SkyResidency`.
  Expose `Assets.acquireSkyWith cacheDir manager reference` / `acquireSky` and
  `Assets.releaseSky manager resident`, implemented over the existing `Loader.Textures`
  refcounted table and `Texture.prepare` cache path:
  - `acquireSky` resolves the reference safely, prepares the image (`Texture.prepareWith`
    display interpretation; cache hit avoids decode/encode), checks exact 2:1 on the prepared
    dimensions, acquires with role `Sky` in a one-shot upload batch, and returns the resident;
    missing/corrupt/aspect failures return an error reason instead of throwing. Preparation
    is split out as `prepareSkyWith` (worker-safe) and `acquirePreparedSky` (render-thread
    upload); `requestSky`/`tryTakeSky` run preparation off the frame thread, since a
    4096×2048 BC7 encode takes tens of seconds. While preparing, residency stays `Unloaded`
    (disabled appearance) and the renderer uploads once the task completes.
  - `releaseSky` decrements the loader refcount (freeing the GPU texture at zero), so compatible
    acquires of the same source share one resident key/texture and releasing one zone keeps the
    other's resident.
  A new `Zone.reconcileSky (name) (zone) (assets)` compares the desired reference (the
  `Panorama` value when `Mode = Panoramic`, otherwise `None`) with `zone.SkyResidency`:
  - same reference and `Loaded`/`Failed` → no-op (rotation/brightness edits add zero uploads);
  - reference changed or leaving `Panoramic` → release old `Loaded` resident, then acquire the
    new reference (or become `Unloaded`);
  - acquire failure → `Failed(reference, reason)` and one `Diagnostics.reportf` naming the zone,
    reference and reason; `Failed` is not retried until the reference/mode changes;
  - a `Loaded` reference that no longer matches `Panorama` is never drawn.
  `GameplayScreen.update` reconciles every present zone each frame (a small dictionary scan with
  no per-frame allocation in the steady state), and `applyStaging`/`Selection.setSkydome`
  reconcile the affected zone immediately. `Zone.releaseSky` releases a loaded resident and is
  called in `GameplayState.deleteZone` and `replaceZones` before dropping zones. A changed source
  file is picked up on the next project load because `Texture.prepare` hashes the current content
  revision; rotation/brightness never alter the resident key.
- **Rationale**: FR-009/FR-010, SC-005 and the sharing/release edge case. Reusing the loader's
  existing refcount table gives exact sharing, release and memory reporting for free and keeps
  the cache/cleanup rules of 110/111 in one place. Per-zone residency models "two simultaneous
  compatible uses" and "releasing one must not invalidate the other" directly. Preparation
  runs off the frame thread so selecting a large panorama never freezes the editor; repeat
  uses hit the derived cache, and the spec imposes no pop-in timing requirement.
- **Alternatives considered**:
  - Acquire only for the active zone: would model one user at a time and not two simultaneous
    compatible uses; switching zones would release/acquire rather than share; rejected.
  - A new sky-texture dictionary/cache in `Skydome` or `GameplayState`: duplicates the loader's
    refcount, byte accounting, report and cleanup rules from spec 110; rejected.
  - The async worker pool (`AssetLoad`): typed to decoded environments and would need new
    payload/queue machinery for a single prepared image; a per-reference task over the shared
    derived cache is smaller; rejected for this feature.
  - Retrying a failed image every frame (to notice a repair in place): floods diagnostics and
    uploads; the spec's recovery is replacement (a new reference or a project reload), and
    re-entering panoramic after leaving it retries; rejected.
  - Keeping the old sky resident while changing reference: risks drawing the wrong image
    (FR-009 forbids "silently display a different image"); the render path additionally gates on
    reference match; rejected.

## D6 — Inspector controls, live preview and one-step undo

- **Decision**: Rework `Inspector.drawSkydome` around a Mode combo (`Disabled`, `Procedural`,
  `Panoramic`):
  - Choosing `Panoramic` when the zone has no panorama reference does not commit the mode; a
    transient pending state keeps the picker visible and the next valid selection commits one
    `SetSkydome` step with `Mode = Panoramic; Panorama = Some reference`; leaving or cancelling
    leaves the zone unchanged.
  - `Procedural` shows the existing zenith/horizon colour pickers. `Panoramic` shows the picker
    (from `Assets.Skies`), a bounded rotation drag (0–360°) and a bounded brightness drag
    (0–2). Mode changes preserve all inactive settings in the same record.
  - Picker selection validates the reference through the D3 helpers; rejection stores a
    transient inline message (reason + expected format), changes nothing and records no step.
  - Live preview with one undo step per gesture: `EditorState` gains a sky gesture record
    (`Zone : string`, `Before : Skydome.Settings`, plus transient pick error/pending state);
    `Selection.previewSkydome` writes the active zone's `Skydome` in place for the drag/colour
    picker (capturing `Before` once), and `Selection.commitSkydomeGesture` pushes one
    `SetSkydome (zone, before, current)` step via `UndoStack.push` (only when changed) and clears
    the gesture. Discrete edits (mode, picker selection) use the existing `Selection.setSkydome`
    (`Undo.commit`) and clear any gesture. The gesture is cleared on zone switch/selection change.
  - Undo/redo flow through the existing `SetSkydome` command and per-zone runner; the residency
    reconcile picks the changed reference up and keeps `Zero uploads` for setting-only changes.
- **Rationale**: FR-002/FR-003/FR-006/FR-007, US2 and US3; matches the project's existing
  "preview in place, push one step on release" pattern (keyboard nudge) and `SetSkydome`'s
  reversal. Bounded drags match the project's scalar controls and the clarified brightness range.
- **Alternatives considered**:
  - Pushing a command per drag tick: creates one undo entry per frame and violates US2 AC3;
    rejected.
  - Commit-only-on-release (the current light/colour behaviour): violates FR-007's live preview
    requirement; rejected.
  - A modal picker dialog: no modal scaffold exists and the suggestion is a combo/selector;
    rejected for the combo plus a transient inline message.
  - Allowing `Mode = Panoramic` with no reference: contradicts FR-003 ("requires a valid
    selection before committing"); rejected.

## D7 — Persistence, scenario staging and MCP surface

- **Decision**: Extend `Project.SkydomeDto` with optional fields while retaining `Enabled`:
  `Mode : SkyMode option`, `Panorama : string option`, `Rotation : float32 option`,
  `Brightness : float32 option`. Encoding writes the mode and new values and sets `Enabled =
  (Mode <> Disabled)`. Decoding a missing `Mode` maps `Enabled` per D1; missing new numeric fields
  default to 0/1. `ofSkydomeDto` applies structural validation (Panoramic requires a reference,
  brightness in range and finite, rotation finite and wrapped) and raises on violation, matching
  the existing project decoder policy. `ZoneTemplate`/`ZoneStaging` already carry
  `Skydome.Settings`, and scenario staging shares `SkydomeDto`, so save and scenario round-trips
  carry the full value. `ZoneContents` (zone delete/world clear undo) also carries
  `Skydome.Settings` so a restored zone keeps its authored sky. Extend the MCP `skydomeJson` and `set_zone_skydome` tool to read/write
  `mode`, `panorama`, `rotation`, `brightness` (with `enabled` retained as a derived/legacy
  convenience) and reject invalid values with the same reasons.
- **Rationale**: FR-001/FR-008 and SC-004. Optional DTO fields are the project's established
  backward-compatibility mechanism (e.g. `Physics`, `Availability` in `ActorDto`/`TriggerDto`).
  Keeping `Enabled` keeps old-format files readable and avoids a project-version bump that would
  reject legacy projects. Sharing one DTO keeps project save and scenario staging identical.
- **Alternatives considered**:
  - Bumping `projectVersion`: the project loader rejects unsupported versions and starts empty;
    breaks legacy projects; rejected.
  - A separate staging DTO: duplicates mapping and risks drift; rejected.
  - Leaving MCP untouched: would not compile against the new settings and would return a stale
    `enabled` model; rejected (update as part of this feature).

## D8 — Test and validation strategy

- **Decision**: Add headless tests in a new `test/PanoramicSkydomeTests.fs` (registered in
  `test/Sugoi.Tests.fsproj`) and extend existing suites where they construct sky values:
  - Defaults/legacy: default is `Disabled`, 0°, 1, no reference; legacy DTO `Enabled` maps to
    `Procedural`/`Disabled` with colours retained; project/scenario round-trips preserve every
    field; invalid structural values reject.
  - Validation: exact 2:1 accepts `2×1`, `4×2`, `4096×2048` and rejects `3×1`, `2049×1024`,
    `1×2`; `validateWith` seam covers unreadable/corrupt decoders; rotation wraps negatives and
    >360; brightness accepts 0/1/2 and rejects negatives, >2, NaN/infinity; picker rejection
    keeps settings and undo history unchanged.
  - Discovery/resolution: `Assets.discoverSkies` finds supported extensions recursively, sorts
    and returns assets-relative paths; path resolution rejects absolute/escaping references;
    missing root yields empty.
  - Residency (with a seeded fake loader entry and derived cache so no GPU is needed):
    compatible acquires share the resident and increment refs; release one keeps the other;
    releasing the last frees; reference change releases old; leaving `Panoramic` releases;
    rotation/brightness changes keep the resident and cause no re-acquire; failed acquire yields
    `Failed` with one diagnostic naming zone/reference/reason and renders nothing.
  - Editor: mode switch preserves active settings; live gesture writes a single `SetSkydome`
    step on release and a no-op records nothing; undo/redo round-trips per zone; entering
    `Panoramic` without a reference stays unchanged until a valid pick.
  - Updated suites: `SkydomeTests.fs` (replace `Enabled`), `ProjectTests.fs` (new DTO/legacy),
    `ScenarioForkTests.fs` (sky fixture), `McpTests.fs` (new JSON/tool fields),
    `TestSupport.fs` fixtures for `AssetManager.Skies`.
  Visual acceptance (rendered panorama, occlusion, roots) is manual per [quickstart.md](./quickstart.md).
- **Rationale**: FR-011 requires defaults, legacy interpretation, validation, undo/redo, zone
  isolation and persistence to be verifiable without a graphics device; these seams do that.
  Seeded loader/cache uses the same residency code path as production, so sharing/release and
  zero-upload properties are asserted without a device.
- **Alternatives considered**:
  - GPU-only tests: project convention is headless xUnit; rejected.
  - Testing only pure mapping and leaving residency to quickstart: misses the explicit sharing
    and release acceptance; rejected.
