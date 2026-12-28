# Research: Distance-based window glass

**Feature**: `120-fade-window-glass` · **Date**: 2026-12-28

All decisions below are resolved; no `NEEDS CLARIFICATION` remains.

## D1 — Where selection and inside direction live

**Decision**: Store the per-pane selection inside `LayerSettings` as `Panes : SelectedPane array`.
A `SelectedPane` is a `[<Struct>]` record `{ Name; SubmeshIndex; SubmeshCount; Inside }`, where
`Name` + submesh range identify the placed part (matching the existing part lookup convention) and
`Inside` is a pane-local unit vector pointing toward the room interior.

**Rationale**: `LayerSettings` is already the authored layer-level value that travels through
`LayerSettingsSet`, `ZoneTemplate`, scenario capture/fork/restage, reset-to-source and
`GameplayState.applyStaging`; `defaultLayerSettings` gives an empty selection without touching
`EnvironmentLayer` or `LayerTemplate` shapes. Using the existing `LayerSettingsSet` command avoids
a new undo command variant. Linked and editable layers both own `LayerSettings`, so selection works
for both without making a linked layer editable. Existing tests construct settings via
`defaultLayerSettings` and record updates, minimizing fixture churn.

**Alternatives considered**:
- A new `EnvironmentLayer.Panes` field plus a new command: unnecessary shape/command growth for the
  same authored data; would also require many fixture updates.
- Per-part edits on editable layers only: violates the clarification that linked layers can select
  panes and would force converting Midori's linked layers to editable.
- Per-asset manifest declaration: cannot vary by placement and conflicts with "scene authors".

## D2 — What a pane is and which submeshes fade

**Decision**: A selectable pane is a placed environment part (glTF mesh-bearing node) that has at
least one blended glass submesh (`Texture.Material.AlphaMode = Gltf.Blend`) in its submesh range.
For a selected pane, only those blended submeshes receive fade parameters; opaque/mask submeshes
(frames, panels, door slabs) and all other parts remain untouched. Pane bounds are the part's
existing local-space bounds (`EnvironmentRender.Bounds`, i.e. `EnvironmentPart.Bounds`).

**Rationale**: Midori's window/door nodes contain both an opaque frame/door primitive and a
blended glass primitive (e.g. `window01_1_6` = `window01_1_1` OPAQUE + `glass01_1_1` BLEND; doors
contain `door01_1` OPAQUE + `glass01_1_1`/`glass02_1` BLEND). Selecting the placed part and fading
only its blend primitives gives "only its glass surface fades; frames and other submeshes
unchanged" while reusing existing part selection, renderers and bounds. Matching by
`Name + SubmeshIndex + SubmeshCount` matches `EnvironmentLayer.validateParts`; if an editable layer
contains duplicate matching parts, every match is treated as selected (deterministic; no hidden
ordering). A part with no blended submesh is ineligible for selection and the editor refuses it
with a diagnostic.

**Alternatives considered**:
- Per-submesh selection: finer UI than the existing part-based inspector/outliner and requires
  new submesh picking; not needed for Midori panes which are per-node panes.
- Fading every submesh in the selected part: would fade frames and door slabs, violating FR-001 /
  Story 3.
- Fading mask/cutout glass: mask output is binary and already depth-opaque; the clarified opacity
  model is about blended glass effective alpha; leave it unchanged.

## D3 — Inside/outside and the authored inside direction

**Decision**: Each selected pane stores a pane-local interior-side normal `Inside`. At runtime the
camera is inside when `dot(cameraWorld - paneCenterWorld, normalize(normalMatrix * Inside)) >= 0`
(the plane passes through the pane bounds centre). No layer bounds, room identity or loading state
is consulted at runtime. The editor proposes an initial direction at authoring time: choose the
thinnest local bounds axis (the pane's local plane normal), transform its world direction with the
normal matrix, and orient its sign toward the owning layer's source world-bounds centre (available
from `EnvironmentAsset.LocalBounds` via `EnvironmentLayer.worldBounds`); if bounds are unavailable or
ambiguous, use the positive thin axis and report a diagnostic. "Flip inside" negates the local
direction.

**Rationale**: Midori's glass panes are closed thin boxes with double-sided normals (verified in
the source glTFs: NORMAL data averages to zero), so mesh normals alone cannot identify an inside
face. A stored per-pane direction makes the runtime independent of layer geometry (as requested in
clarification) while the editor can still derive a useful initial value from room geometry. The
plane through the pane bounds centre is a stable, data-driven half-space; flipping is one click.

**Alternatives considered**:
- Owning-layer world bounds at runtime: rejected in clarification — makes fade a property of the
  layer rather than the pane in isolation.
- Mesh face normal from glTF: not reliable for double-sided closed boxes; no consistent inward
  convention across assets.
- Per-pane arbitrary reference point: a direction normal is fewer fields and sufficient for a
  planar half-space.

## D4 — Shader-side fade evaluation (not CPU per-frame writes)

**Decision**: Extend the static instance record from 112 to 160 bytes with three `Float4` instance
attributes (locations 10, 11, 12): `(boundsMin.xyz, enabled)`, `(boundsMax.xyz, 0)`, and
`(insideDir.xyz, 0)` in the pane's instance-local space. Extend the vertex PerDraw uniform from 64 to
80 bytes with `cameraPos` (pushed once per static render block alongside `viewProj`). The vertex
shader computes the inside test, closest point on the oriented bounds box, distance and smoothstep
fade; it passes `vFade` to the fragment shader, which outputs
`alpha = mix(sampled.a * baseColor.a, 1.0, vFade)` for blended materials (mask cutoff and opaque
output unchanged).

**Rationale**: The camera position is already recomputed every frame and pushed as a uniform. With
pane parameters static per instance, camera motion changes the rendered fade with **zero** instance
staging writes or uploads, zero CPU per-frame fade work and zero managed allocations. It preserves
the existing static pipelines (opaque/blend and cull variants), draw groups, statistics and
transparent ordering/re-staging (spec 116). FR-007/SC-005's no-re-upload clause applies to
fade-driven updates; existing transparent order-change re-staging is explicitly excluded. The
per-instance bounds and direction are written on the existing content-dirty fill path, so selection
changes mark the batch dirty and rewrite staging as usual. The OBB axes obtained from the instance
model matrix remain orthogonal under the project's rotation + non-uniform node scale + uniform
layer scale composition, so per-axis clamping gives the shortest distance to the oriented box.

**Alternatives considered**:
- CPU per-pane opacity per frame written to a per-instance field: would require rewriting/uploading
  transparent instance staging on every camera move, conflicting with FR-007/SC-005, and add CPU
  cost per frame.
- Per-pane draw calls with a per-pane uniform: breaks the merged instancing/draw-call discipline and
  scattered draw counts; more complex ordering at far opacity.
- Separate opacity storage buffer and instance index: needs new GPU storage buffer plumbing not used
  elsewhere and still needs per-frame updates for selected panes.

## D5 — Fade math

**Decision**: Constants `NearDistance = 6.0 m`, `FarDistance = 7.0 m`. When the camera is inside,
`fade = 0`. Outside: distance `d` = shortest 3D Euclidean distance from the camera to the pane's
oriented bounds box; if `d <= 6` then `fade = 0`, if `d >= 7` then `fade = 1`, else
`t = (d - 6) / (7 - 6)`, `fade = t * t * (3 - 2 * t)` (smoothstep). Effective opacity from the
near authored alpha `a` is `a + (1 - a) * fade`; at `fade = 1` alpha is 1.0 and the authored
tint/texture colour is retained. There is no temporal blending: the current camera pose determines
the result immediately, so side crossings and camera jumps take effect in one frame. Side test
treats the exact plane (`side = 0`) as inside.

**Rationale**: Matches the clarifications: smooth easing with zero slope at both boundaries and
fastest in the middle; 18% -> 100% at 0.1 m intervals; full concealment even on textured panes
(albedo alpha is overridden by the mix); immediate switching; same value on approach/retreat.
A pure CPU `EnvironmentLayer.paneFadeFactor` mirrors this formula for headless acceptance tests.

**Alternatives considered**:
- Linear ramp: rejected in clarification (harder visual onset/finish).
- Scaling base-colour alpha only: texture alpha would keep clear regions visible at 7 m, failing
  FR-003's fully opaque result.
- Temporal smoothing/hysteresis: rejected in clarification (inside always transparent and
  immediate switching); adds per-pane state.

## D6 — Pane parameter source and batch integration

**Decision**: Add a struct `PaneFadeParams { Enabled; Min; Max; Inside }` used when writing each
instance. In `EnvironmentBatch.fillEntity`/`fillRetained`, pass the owning layer's
`Settings.Panes` (props use an empty array). For each part, find a matching `SelectedPane` by
`Name/SubmeshIndex/SubmeshCount`; for each submesh, enable fade only when it is `AlphaMode.Blend`
and the part matched. Bounds/direction are written as the pane's local bounds + stored inside
vector. Store the fade params on `TransparentInstance` so transparent re-sorting/rewriting preserves
them. `writeInstance` always writes the three fade vec4s (disabled values for opaque/unselected
instances) so a deselected pane cannot retain stale parameters.

**Rationale**: Reuses the existing dirty gather and transparent staging; no extra arrays or
per-frame scans. `TransparentInstance` is already the source of truth for rewritten transparent
staging; adding a struct field keeps sorting behavior unchanged and lets re-ordered transparent
instances retain their pane fade parameters. Node-local bounds + instance model matrix match
FR-002's oriented bounds box and work for layer/part transforms and editable moves.

**Alternatives considered**:
- Separate selected-pane instance buffers or draw groups: duplicates the transparency sorting and
  draw-call machinery.
- A CPU lookup dictionary rebuilt per gather: unnecessary; selection arrays are small and matching
  happens only on content-dirty fills (cold path), so a linear scan is simpler and avoids
  allocations/dictionary churn.

## D7 — Persistence and project format

**Decision**: Add `PaneSelectionDto` (`Name`, `SubmeshIndex`, `SubmeshCount`, `Inside : Vec3Dto`) and
an optional `Panes : PaneSelectionDto array option` field to `LayerSettingsDto`. Encoders write the
field only when non-empty (`None` when empty) so existing project text round-trips unchanged; decoders
treat a missing field as empty. Keep `projectVersion = 3` because the change is additive.
Decoding validates every selected pane with `EnvironmentLayer.validatePanes` (non-empty name,
non-negative index, positive count, finite non-zero inside, unique keys) and raises on invalid data.

**Rationale**: The DTO mirrors the authored `LayerSettings` field, and the existing layer settings
capture/staging/undo machinery carries Panes through save/reopen, scenario capture/fork/restage,
reset-to-source and undo/redo. Keeping version 3 matches the additive optional-field precedent
(spec 117 added optional `Loaded` without a version bump) and avoids rejecting the repository's
current `project.manifest`. Invalid inside directions must fail loudly per Constitution II.

**Alternatives considered**:
- Bump to version 4 and reject v3: unnecessary breaking change for additive authored data; would
  require a migration or reject existing projects.
- Store selections in a separate sidecar file: breaks the project-as-single-file model and
  scenario fork/restage.
- Store in `LayerDto.Parts` only: linked layers have no authored parts and part edits are editable-only.

## D8 — Editor authoring surface

**Decision**: Add a "Window fade" section to the Inspector when a Part is selected, available for
both linked and editable layers whenever the part is loaded/inspectable. It shows a "Fade from
outside" checkbox and, when selected, the local inside direction plus a "Flip inside" button.
Enabling computes the proposed initial inside direction via the pure helper in
`EnvironmentLayer` (using the part renderer bounds + owning layer source bounds) and commits one
`LayerSettingsSet` step through `Selection.setLayerSettings`; disabling removes the key; flipping
negates and commits one step. The control is refused with a diagnostic if the part has no blended
glass submesh or invalid bounds. No new editor panel or MCP mutation tool is added; existing MCP
layer JSON remains compatible (no required schema change).

**Rationale**: Part selection already exists in the Outliner and Viewport, and the Inspector is the
single editing surface. Using layer settings (not part edits) keeps linked layers selectable and
reuses undo/persistence. The editor proposes geometry-based initial inside directions without
making runtime depend on geometry.

**Alternatives considered**:
- Layer details pane listing pane names: needs a new name-picker/list widget and duplicates part
  selection.
- Editable-only part edits: rejected by clarification.
- Auto-select all glass panes on layer add: violates Story 3's opt-in/unselected requirement and
  assumption about water/decorative glass.

## D9 — Unresolved selections and diagnostics

**Decision**: Resolve `SelectedPane` keys against a layer's live `Parts` slot map. `validatePanes`
handles structural validity; `unresolvedPanes` returns keys matching no live part (or a matched part
with no blended glass) for diagnostics. Reporting happens only on cold changes: layer activation /
source-revision change in `Zone.reconcileLayerAt`, panes-change in `Zone.setLayerSettings`, and
project/staging decode/install — never per frame. Selections are never pruned automatically; they
remain in `LayerSettings` so later source changes/undo can resolve them again. Existing layers not
using panes pay no per-frame cost.

**Rationale**: Satisfies FR-008 ("preserve selections that resolve; report unresolved rather than
silently drop") and Fail Loudly without per-frame diagnostic spam. Reporting on activation covers
save/reopen, scenario restage, reset-to-source and resource reload; reporting on settings changes
covers editor edits and undo/redo.

**Alternatives considered**:
- Marking the whole layer Incompatible: would hide usable geometry because one optional fade
  selection is stale; too severe.
- Silently dropping unresolved entries: violates FR-008.
- Per-frame checks: unnecessary, allocation and diagnostic spam risk.

## D10 — Midori authoring and validation

**Decision**: Author the Midori School scenario (`project.manifest`) to opt in all room-bounding
architectural panes (room-facing windows and glazed door panes) and store an inside direction per
pane; leave pool water, cabinets, decorative/smoke/service glass and non-room-facing or exterior
windows unselected. Use the editor control (or the same pure proposal helper when bulk-authoring) to
populate the scenario data; verify by walking the classroom frontage and mixed scene. The authored
data is part of the deliverable and checked into `project.manifest`; no asset-side manifest field
is added.

Concrete selection criteria (from an inspection of the repository assets):
- Inspect every Midori scenario environment layer (`midorischool`, `artroom`, `classroom`,
  `gymnasium`, `infirmary`, `schoolrestrooms`, `schoollibrary`, `midoripool`).
- Select only parts whose submesh range contains a glass surface classified `Gltf.Blend` by the
  runtime spec 116 classifier (not merely a declared glTF `BLEND` wall) and whose glass bounds a
  room (window/glazed-door pane).
- Exclude effective-opaque `corridor_wall02_1`/`wall02_1` structures, pool water, cabinets, wagons,
  weighing machines, clocks (`clock01_glass`), plants, basketball hoops/equipment, decorative/smoke/
  service/tinted glass, and exterior/non-room-facing panes.
- Known room-facing candidates to review: Classroom `window01_*`/`door01_*` panes (excluding
  `clock01_1`); Art Room `door03_1_door` (excluding cabinet doors); School Library `door` and
  `door_1` (excluding plants). Gymnasium, Infirmary, School Restrooms and Midori Pool have no
  room-facing architectural glass candidates (their blended parts are hoops/cabinets/equipment/
  water). Midori School shell window/door panes must be reviewed against the same criteria.
- Record the final selected-pane key list and the excluded-category review in the authoring notes
  so the authored set is reviewable.

**Rationale**: The spec assumes Midori is the first use case and lists exclusions; acceptance tests
(SC-001–SC-004) need selected Midori panes. The asset formats (glTF + manifests) stay unchanged.

**Alternatives considered**:
- Automatic pane selection from material names at load: violates FR-001 opt-in and engine rule
  against name-based inference (spec 116 FR-005); would also select decorative glass despite Story 3.
- Authoring only a minimal subset for tests (Story 3 option B) or mechanism-only: rejected in
  clarification.

## D11 — Verification approach

**Decision**: Headless tests assert the pure fade math (including SC-002 0.1 m samples, return path,
inside constancy, wide/rotated pane case, smoothstep endpoints), selection validation/matching,
editor toggle/flip undo, project/staging/scenario/reset preservation, batch fade-parameter writing
(glass-only split, disabled values for unselected/opaque, selection change dirtiness, clean camera
behaviour, zero allocations over 600 frames). Manual quickstart checks Midori visuals, physics and
the four success criteria; shader SPIR-V is rebuilt with `glslc` and validated visually in editor
and play.

**Rationale**: Matches the project's testing convention (headless pure fixtures, no GPU needed) and
gives an automated check against shader-math drift through the pure reference function; visual/GPU
behaviour is verified manually as with spec 116.

**Alternatives considered**:
- GPU screenshot tests: no existing screenshot harness and headless tests avoid GPU devices.
- Testing only the shader source: cannot run in the existing no-GPU test stack; pure function gives
  exact numeric acceptance coverage.

## Resolved unknowns

- No new external services, APIs, assets, NuGet packages or shader pipelines are required.
- The per-instance attribute budget is 13 attributes (10 existing + 3 new), within SDL_gpu's
  16-attribute limit; the implementation must verify at pipeline creation (a compile/validation
  check).
- Existing transparent ordering/upload semantics from spec 116 remain the baseline; fade adds no
  camera-motion instance updates of its own.
