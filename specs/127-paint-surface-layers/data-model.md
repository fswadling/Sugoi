# Data model — paint surface layers with splat maps

[Plan](plan.md) · [Spec](spec.md) · [Authoring](contracts/authoring.md) ·
[Rendering](contracts/rendering.md) · [Editing](contracts/editing.md)

## Authored values

| Value | Fields and invariants | Relationships |
| --- | --- | --- |
| `PaintChannel` | `Red`, `Green`, `Blue`, `Alpha` — four fixed identities. | Indexes the four stored weights; never reordered by empty slots. |
| `LayeredTexture` | `Resource : string` (nonblank, existing project texture name), `TileMetres : float32` (finite, positive). | A project-texture use in a layered surface; the resource may supply albedo plus optional normal/roughness/metallic/emissive maps. |
| `LayeredBase` | `ImportedBase` or `ProjectBase of LayeredTexture`. | Required base of a layered surface; imported base has no tile size and uses each material slot's original UVs/factors/maps. |
| `LayeredSurface` | `Base : LayeredBase`; exactly four optional fields `Red`, `Green`, `Blue`, `Alpha : LayeredTexture option`; 1–4 enabled layers. | Each channel accepts at most one project texture use; base consumes no channel; clearing the last layer is invalid and requires switching to an unlayered surface. |
| `Surface.Expression` | Existing `Imported`, `WindowFade`, `Texture` plus `Layered of LayeredSurface`. | `WindowFade` may wrap only `Imported`; layered cannot be nested in a fade; actor eligibility requires imported cel (not layered). |
| `ShaderDefinition` | Existing name, `Surface.Composition` (`Lighting` Pbr/Cel + expression), optional actor settings. | Layered definitions use the same library, assignment, inheritance and rename/delete rules as existing definitions. |
| `PropState.Paint` | `Paint option` on standalone props (also carried by prop/part state snapshots). | Standalone prop owns its map independently; duplication copies the reference, later edits replace it. |
| `LayerSettings.PartPaints` | Array of `PartPaint = { Name : string; SubmeshIndex : int; SubmeshCount : int; Paint : Paint option }`, unique by part key. | Environment part ownership lives on its owning layer, parallel to `PartSurfaces`; survives linked-layer materialisation, reload and scenario staging. |
| Project format 10 | Existing `Textures`/`Shaders`/`DefaultActorShader`/`Scenarios` plus layered `ExpressionDto` and paint references on prop/layer DTOs. | Paint references are metadata-only; payload bytes live in content-addressed blob files. |

## Paint value and payload

| Value | Fields and invariants | Relationships |
| --- | --- | --- |
| `SplatMap.Map` | `OriginX/OriginZ` (finite local XZ minimum), `ExtentX/ExtentZ` (finite positive local extents), `Width/Height` (positive ints, longest ≤ 4096), `Weights : byte[]` of `Width*Height*4` RGBA8 bytes. Reference-equality immutable value; sample weights nonnegative and sum ≤ 255. | One map per painted prop or environment part; local mesh-space footprint across the whole target; stored independently of shader/source images. |
| `SplatMap.Reference` | `Hash : string` (lowercase SHA-256 of raw payload bytes), same origin/extent/width/height metadata. | Reference written to the manifest; payload located at `paint/<hash>.splat`. |
| `SplatMap.Paint` | `Painted of Map` or `Damaged of Reference * Reason : string`. `Paint option = None` means intentionally unpainted. | `Damaged` retains the reference and diagnostic; blocks registration; Reset Paint removes it. |
| `SplatMap.SampleChange` | `Index : int`, `Before : uint32` (4 bytes), `After : uint32` (4 bytes) — the exact prior/resulting RGBA bytes for one sample. | Used by `PaintPatch` history entries; layout must match the target's current map. |
| `SplatMap.PaintChange` | `PaintSet of Before : Paint option * After : Paint option` or `PaintPatch of Layout : MapLayout * Changes : SampleChange array`. | One undoes/redoes exactly; `PaintSet` covers creation, Reset Paint and damaged-reference removal; `PaintPatch` covers ordinary strokes. |
| Paint layout | `OriginX/OriginZ/ExtentX/ExtentZ/Width/Height` computed from target local XZ bounds and physical axis scale, density default 32 samples/m, minimum 1 sample/axis, longest capped at 4096 with proportional density reduction. | Zero/non-finite X or Z extent is rejected with a diagnostic; later transforms preserve stored mapping/resolution. |

Recovery action availability:

| Paint state | Reset Paint | Retry Load |
| --- | --- | --- |
| Unpainted (`None`) | Disabled | Disabled |
| Healthy (`Painted of Map`) | Available | Disabled (a healthy map may be unregistered/in-memory with no payload reference) |
| Damaged (`Damaged of Reference * Reason`) | Available | Available |

The same table applies to unresolved stored `LayerSettings.PartPaints` entries listed by the environment layer Inspector.

Equality: runtime change detection and command/undo checks use map reference equality. Scenario staging/fork comparisons (including `sameSnapshot`) use semantic paint equality over mapping metadata and payload identity/bytes with a reference-equality fast path, so a pixel-identical map restored by undo with a new reference does not restage or replace staging identities.

`PaintChannel` order is also the byte order in `Weights`: byte offset `sample*4 + channelIndex` for
`Red=0`, `Green=1`, `Blue=2`, `Alpha=3`.

## Owned placements and target keys

| Value | Identity and owner | Lifetime |
| --- | --- | --- |
| Standalone prop target | Zone instance + prop `EntityRef`; paint in `PropState.Paint`. | Follows prop transform/name/visibility/zone; delete carries it in the delete command; duplicate copies independently. |
| Environment part target | Zone instance + layer `Id` + `(Name, SubmeshIndex, SubmeshCount)` part key; paint in `LayerSettings.PartPaints`. | Follows linked-layer reload, layer hide/show, zone return and layer reset (entry retained by key); rename moves the key, duplicate copies to the new key, explicit unique delete removes it, ambiguous twin delete retains the key. Non-live/ambiguous retained entries stay recoverable (Reset Paint; Retry Load only when damaged) from the environment layer Inspector by stored identity even without a selectable part. |
| `PaintTarget` resolution | Produces target kind, mesh-local bounds, effective world transform/axis scales, resolved layered slot summaries, union of enabled channels, per-slot texture for a chosen channel, and opaque key string. | Computed on demand from the active zone; keys include the zone instance and length-prefixed names to avoid collisions. An ambiguous environment part (matching name and submesh range in one layer) has no unique target key and is refused with a diagnostic; painting never shares one map across twins. |
| `ResolvedEntry` | Adds `LayeredKey : string` (effective layered definition name, empty otherwise) and `PaintKey : string` (target key, empty when no map); layered entries carry map origin/extent in `InstanceData.Data0`. | Rebuilt when assignment/library/layer geometry changes, or when map presence/reset changes; ordinary strokes do not change it. |
| Scenario staging | Existing `ZoneStaging` captures `PropState` (including `Paint`) and `LayerSettings` (including `PartPaints`) in each scenario/zone. | Registration captures immutable map references; later local maps are new values; undo/redo of registration replaces only scenario registry. |
| Registered paint | The paint values stored in a scenario's `ScenarioContents`; persisted as metadata refs plus blobs. | Reopening restores registered values; later local edits, paint undo/redo and shared-definition saves do not alter it until re-registration. |

### Ownership invariant

`PropState.Paint` is authoritative only for standalone props. Environment-part `PropState` snapshots
MUST keep `Paint = None`; only `LayerSettings.PartPaints` is authoritative for part coverage, and
capture, duplicate, delete, serialization and resolution paths MUST ignore or clear any part
`PropState.Paint`. This prevents duplicate ownership for one part.

## Runtime/GPU derived state

| Value | Key and payload | Lifetime |
| --- | --- | --- |
| Paint texture | `PaintKey` → RGBA8 linear GPU texture with clamp sampler + last uploaded map reference/layout; opaque-keyed dictionary in `PaintStore`. | Created/updated lazily before rendering; dirty rectangles upload during drag; removed/released when target/zone paint is reset/deleted and at shutdown before device teardown. |
| Layered binding | Effective definition name → base bindings, four-slice layer arrays per role (Red/Green/Blue/Alpha slices) and mode/tile flags. | Rebuilt on accepted shader/texture library changes, undo/redo and external reload; looked up by draw group at render time. Layer arrays are prepared lazily from retained source pixels, resampled to common role dimensions and one array-wide selected format (role matrix: albedo/emissive BC7 sRGB or RGBA8 sRGB; roughness/metallic BC7 linear or RGBA8 linear; normal BC5 linear or RGBA8 linear), cached by ordered source resources/role/dimensions/format (not definition name or tile), and released when unreferenced or at shutdown. Only layer normal decode modes derive from the array format; the base material's normal decode mode derives from its own base 2D texture format and remains independent of the layer array format. Array-changing edits are transactional: replacements are prepared before acceptance, old bindings stay live until all succeed, and failures roll back with a diagnostic. |
| Paint binding view | `PaintKey` → texture+sampler binding for the splat map; unavailable/damaged keys fall back to `StaticDiagnostic`. | Mirrors live paint textures; synced with live zones before the scene pass. |
| Damaged/diagnostic record | Target/reference/reason reported through `Diagnostics` and shown in the Inspector/Paint controls; `Damaged` retained on the target or scenario. | Retained until repaired (Retry Load), reset or explicit discard; registration refuses while unresolved. Unresolved environment `PartPaints` entries are listed by stored identity in the environment layer Inspector with Reset Paint (and Retry Load only when damaged) even when no live selectable part remains. |

## State transitions

1. **Create map** — first effective stroke/certain hit on an unpainted target computes the footprint
   from local bounds/scale/density, refuses zero extent, creates a blank RGBA8 map, attaches it to
   the owning prop/layer entry, re-resolves the target's layered entries to
   `StaticLayeredPbr`/`StaticLayeredCel`, marks the batch dirty and uploads the map. Cancellation or
   an ineffective stroke before commit leaves no map.
2. **Paint/erase stroke** — start captures settings, start map (or `None`), draft bytes and an
   influence array; each valid segment updates per-sample maximum influence and recomputes weights
   from stroke-start weights; a target miss or sampled-position occlusion clears the segment start
   (interpolated brush centres are not occlusion-tested); release commits
   one `PropPaintSet`/`PartPaintSet` (creation `PaintSet` or ordinary `PaintPatch`). Escape, selection
   change or leaving paint mode restores the start state and creates no history/write; unchanged
   strokes do the same. Cancellation/failed rollback also restores the GPU paint texture from the
   stroke-start map (or forces a full upload) before the next displayed frame. Mid-stroke setting
   changes affect only preview/next stroke. While a stroke is active: undo/redo and scenario registration (editor/MCP) are refused; external
   polling is suspended for the whole stroke and resumes against the latest file after
   completion/cancellation; any operation that could capture, replace or
   invalidate the target or its owning layer/settings (delete/duplicate, layer/scenario reset/fork,
   MCP `setLayerSettings`, collision/material edits) cancels the stroke first so the draft never
   enters another command's captured state; selection/mode change cancels the stroke.
3. **Undo/redo paint** — `PaintPatch` applies/reverses exact sample bytes; `PaintSet` restores/removes
   whole maps or damaged references. First-stroke undo removes the map and returns to the base
   technique; redo restores layout, resolution and coverage. Reset Paint removes a map/damaged ref and
   is undoable; erasing all pixels keeps the map and layout.
4. **Shared library/texture edit** — changing a layer texture or tile updates all layered definitions'
   users/bindings without changing any stored weights; affected layer arrays are transactionally
   replaced (rollback with a diagnostic on preparation/upload failure, keeping prior bindings live);
   removing/clearing a channel leaves its weights dormant; re-enabling reuses them; subsequent
   strokes follow proportional replacement. Changing a definition to unlayered retains stored paint
   (Reset Paint remains available from the Inspector).
5. **Placement edits** — transform/name/visibility/zone changes preserve ownership and local mapping;
   duplicate copies paint independently; explicit part delete removes the unique key (undo restores
   it); layer reload/reset retains `PartPaints` by key and reattaches matching live parts.
6. **Registration** — validation rejects unresolved/damaged paint in live or captured contents;
   payload blobs for captured maps are written atomically before commit; `SetScenario` captures the
   registry with immutable map references; undo/redo of registration changes only the registry;
   reopening restores registered maps from blobs. A failed multi-map registration may leave already
   written content-addressed blobs unreferenced on disk; the previous manifest, previously
   referenced payloads, live state and history remain intact.
7. **Damage/recovery** — on open, missing/unreadable/invalid payloads become `Damaged` with a
   diagnostic; external reload candidates with damaged paint are rejected; **Retry Load** re-reads and
   validates the referenced payload on demand, restores its appearance and clears the diagnostic while
   preserving current history/unregistered work (no filesystem watcher); Reset Paint discards the
   damaged reference and unblocks registration once no unresolved paint remains.
8. **Zone/device teardown** — `PaintStore` releases paint textures/samplers and bindings before
   `Assets.release` and device destruction; source assets and texture images are never modified.
