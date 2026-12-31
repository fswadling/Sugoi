# Research — Generalised painted shader parameters

## D1. Manifest and map storage version

**Decision**: Bump the project manifest to format **11**. Add channel declarations and PBR scalar
bindings to `LayeredSurfaceDto`, and add the four retained channel roles to every paint reference.
Paint payload files remain raw RGBA8 bytes at `paint/<sha256>.splat`; the hash is still over the
weights bytes only. Format 10 is rejected; update the bundled `project.manifest` and fixtures.

**Rationale**: Declarations, bindings and retained roles are authored/persistent data that must
round-trip exactly; format 11 keeps the existing explicit version gate and raw symbolic validation
style. Keeping roles in the reference metadata lets old and new maps share the same content-addressed
blob and lets a role change preserve every stored sample without rewriting pixels.

**Alternatives considered**: Extending format 10 with optional fields/defaults would blur the schema
and lose role metadata on older references; storing roles inside the blob would change hashes for
the same pixel data and make role changes rewrite blobs.

## D2. Channel identity, labels and legacy declarations

**Decision**: Keep the fixed `PaintChannel` identities `Red`, `Green`, `Blue`, `Alpha`. A layered
surface stores optional declarations keyed by identity: `{ Name : string; Role : Blend | Independent }`.
Only trimmed nonblank, case-insensitively unique effective labels are valid. A texture layer implies
a Blend declaration; its implicit label is the channel colour name. An explicit declaration on a
channel with a texture must be Blend. Declarations without a texture are allowed (they can be used by
scalar bindings or retained as dormant controls). Legacy texture-only definitions without explicit
declarations resolve to the existing channel colour names and Blend role.

**Rationale**: Channel colour identity is already the stable paint/UI identity from Spec 127 and
must remain stable across label renames. Allowing explicit declarations without textures is required
for Story 1's Polish channel; implicit defaults preserve Spec 127 definitions exactly.

**Alternatives considered**: Renaming channels by string identity was rejected because it would move
samples on a label edit; forcing every textured channel to duplicate a declaration was rejected as
redundant and noisy.

## D3. Scalar binding model and ranges

**Decision**: Store optional `Roughness` and `Metallic` bindings on `LayeredSurface`; each binding is
`Constant of float32` or
`Painted of channel : PaintChannel * zero : ScalarEndpoint * full : float32`, with
`ScalarEndpoint = Explicit of float32 | OriginalMaterial`. Initial supported settings are PBR
roughness (0.05–1) and metallic (0–1); both allow `OriginalMaterial` at zero. Full and explicit zero
endpoints are finite and range-checked. Bindings are stored structurally on layered surfaces but are
inactive/hidden for cel lighting and are preserved if the definition is switched back to PBR; cel
rendering ignores them. `OriginalMaterial` means the underlying material value after base/layer
texture blending and before parameter overrides.

**Rationale**: This exactly matches the clarification (roughness/metallic first, Original material
or explicit number at zero, numeric full endpoint), allows multiple settings on one channel, and
avoids losing authored bindings on a lighting toggle while keeping cel surfaces free of the controls
and effects.

**Alternatives considered**: Constant-only bindings cannot express Story 1's range; binding both
endpoints to Original material adds no value; rejecting PBR→cel switches with bindings would create
an unexpected dead end and lose authoring work.

## D4. Shared declarations, target role resolution and dormant behaviour

**Decision**: Resolve a target's channel roles across all effective layered slots after inheritance
and overrides. Every declaration for the same channel on that target must agree on role; labels,
endpoints and settings may differ. A slot with no declaration does not impose a role. A texture layer
supplies an implicit Blend role; conflicting implicit/explicit roles are rejected with both slot
identities. A channel is offered for painting only while at least one consumer (slot texture or
scalar binding) uses it; declared but unused channels retain values and role on the map.

Each `Map` and `Reference` stores `ChannelRoles` for all four channels. A new map starts with each
channel's active declaration role, or Blend when undeclared. While a channel is declared, the active
declaration determines its role; when the last declaration is removed, the retained role becomes its
last behaviour. Dormant Blend bytes continue to participate in proportional replacement; dormant
Independent bytes are unchanged by other channels' strokes. Role changes are accepted only when all
affected samples remain valid (Blend sum ≤ 255); if Independent→Blend would exceed the budget, the
whole shared edit or assignment is refused with definition/channel and every conflicting live or
registered placement identified. Accepted role changes preserve bytes and update retained roles
according to ownership: a shared definition edit updates affected live and registered uses, while a
prop/part assignment change updates only that live target and captures/restores its role metadata
with the assignment command; a whole-environment-layer shader reassignment updates all inheriting
parts' live roles (explicit overrides unchanged) and captures/restores them in one undo step;
registered metadata is preserved until registration captures live
state. Undo restores the previous definition/roles without moving samples.

**Rationale**: Role agreement at the target is necessary because one shared RGBA map serves all slots.
Retaining roles on the map is the only way dormant values can keep their behaviour across declaration
removal/restoration and registration/reopening. Validating both live and registered targets meets
the shared-edit safety requirement.

**Alternatives considered**: Per-slot role vectors would make one map's bytes ambiguous and allow
incompatible slot interpretations; storing roles only in the shared definition would lose dormant
semantics and fail when a channel is removed.

## D5. Mixed-role sample arithmetic and brush target

**Decision**: Extend the allocation-free packed-sample operation with the channel-role vector and an
Independent target coverage (fraction 0–1, default 1). For a Blend channel: scale every Blend-role
byte by `(1 − s)`, then add `s` to the selected Blend byte; leave Independent bytes untouched;
quantise and reduce only Blend bytes if rounding exceeds 255. For an Independent channel: move only
the selected byte from stroke-start `w` to `w + s(t − w)`; leave all other bytes untouched; erase
multiplies the selected byte by `(1 − s)` regardless of role. Preserve strongest-influence-per-stroke
accumulation, segment brush footprint, target locking, no-op/unchanged detection and Spec 127
cancellation/upload rules.

**Rationale**: This is the direct reading of FR-005/FR-006 and preserves the zero-allocation hot path.
Separating independent rounding from Blend-budget reduction avoids changing independent values while
retaining deterministic `sum ≤ 255` for Blend bytes.

**Alternatives considered**: Storing Independent values outside the map would require extra buffers
and break one-map ownership; normalising all four bytes would make independent values shrink when
another channel changes, violating FR-005/FR-006.

## D6. Rendering uniform and blending evaluation

**Decision**: Extend the layered fragment uniform block from 17 to 20 vec4 values (320 bytes):
existing offsets 0–271 remain unchanged; append `uChannelRole` (one role flag per channel),
`uRoughBinding` and `uMetalBinding`. Each binding vec4 encodes mode (0 none/use underlying, 1
constant, 2 painted explicit zero, 3 painted original zero), channel index, zero value and full or
constant value. Sample the splat map as raw channel coverage (zero outside map); texture blend
weights use only channels with an enabled texture layer (all validated Blend), with
`baseWeight = max(0, 1 − sum enabled texture weights)`. Independent channels never affect base/texture
sharing. Compute base/layer roughness and metallic as before, then evaluate each PBR override:
`value = mix(zero, full, clamp(coverage[channel], 0, 1))` with `OriginalMaterial` resolving `zero` to
the underlying blended value, clamp to setting range and light. Cel ignores the two binding fields.

A layered PBR definition with any active roughness/metallic binding must resolve to the layered
technique even when no paint map exists: bind a shared zero-coverage splat sampler under an empty
paint key and neutral arrays for absent texture layers, so constants and explicit zero endpoints
apply immediately on assignment, first stroke, undo and Reset Paint. Only definitions with no active
parameter bindings (texture-only Spec 127 definitions) or cel surfaces use the ordinary base
technique shortcut, where zero coverage is demonstrably equivalent. Preflight (shared edits,
assignment changes including whole-layer reassignment, undo/redo and external reload) collects binding
requirements for the proposed state, including newly introduced empty-key zero-coverage bindings and
retained paint maps whose GPU texture was evicted or contains an outdated/cancelled draft, stages
missing or stale required paint textures from the proposed stored maps, verifies every required
binding exists and matches the proposed map and refreshes/validates candidate bindings before
commit so a failed required binding releases staged resources and refuses the edit rather than
surfacing on the later render refresh.

Keep sampler counts at 11 PBR / 7 cel; reuse a 320-byte staging buffer; arrays with no texture layers
use the existing 1×1 neutral slices. `PaintRequirements` collects `(definition, empty paintKey)`
pairs for parameterized slices even without a paint map or paint entry, and its cache fingerprint
includes every alive prop and every active environment-layer part's renderer slice/residency
regardless of whether the layer has `PartPaints`, so adding/removing bindings on a never-painted
environment layer invalidates cached requirements immediately.

**Rationale**: Appending fields preserves every existing uniform offset and sampler layout. Reading
raw coverage is required because scalar bindings may reference channels without textures and
background channels must not affect texture sharing.

**Alternatives considered**: Separate sampler arrays or extra textures were rejected (sampler limit
and scope); packing bindings into free components of existing vectors would complicate shader
readability and future settings.

## D7. Validation and shared-edit ownership

**Decision**: Centralise declaration, target-role, consumer and map-role validation in
`world/PaintRoles.fs`; `Surface` validates definition-local syntax/names/ranges; `PaintTarget`
reports resolved target channels/consumers/conflicts; `ShaderUses`/`Selection`/`Undo`/MCP use the
same validation for live and registered targets using stored declarations, assignments, paint
metadata and maps rather than requiring resident assets or geometry. Shared definition edits
preflight all affected live and registered maps; assignment edits preflight the affected live target
and never mutate registered metadata. Validation checks declaration uniqueness/roles, texture-role
compatibility, binding references/ranges, target role agreement and every affected sample's Blend
budget. Effective material membership is resolved from the loaded submesh slice for resident targets
(so inert overrides and unused whole assignments are excluded); for unloaded/damaged/inactive
targets every stored slot override and any non-overridden whole assignment are candidate uses, and
a role-changing edit is rejected when candidates disagree and membership cannot be established.
A role-changing edit must prove all affected samples valid; if a target is damaged/unreadable or
metadata is unavailable, reject the role-changing edit with target/channel and reason while non-role
edits such as label renames or binding endpoint/source changes remain allowed. Invalid
edits report definition/channel/setting and placement identity and leave libraries, paint,
assignments, undo stacks and persisted files unchanged. Accepted shared edits update retained role
metadata through the existing shared-edit history step with prior roles captured; assignment
commands capture/restore retained roles for their target, and registration captures live roles.
Changing the shader assigned to an entire environment layer is an assignment edit affecting every
inheriting part: explicit part overrides remain unchanged, partial slot overrides resolve through
effective slots, the entire assignment is rejected if any inheriting part becomes invalid, and all
changed live role metadata is captured/restored in one undo step while registered metadata stays
untouched. Shared role-change validation and retained-role ownership/history are foundational
prerequisites for any role-editing UI, not deferred to a later story.

**Rationale**: Shared-edit and MCP/editor paths must agree; putting resolution/validation in one
domain module avoids divergent rules and supports registered targets outside the active zone.

**Alternatives considered**: Validating only live targets would let a shared edit corrupt registered
scenarios; duplicating checks in UI and MCP would drift and miss external reloads.

## D8. Editor/paint-tool presentation and state

**Decision**: Add `TargetCoverage` to `EditorState.PaintBrush` (default 1.0) and capture it with the
stroke settings. Creating a layered surface from an imported or texture surface must not require an
existing project texture: `SurfaceEditor.initialLayered` creates a texture-free layered surface with
an initial declared channel (the author edits its label/role), so an empty texture library can
complete the US1 workflow. The Inspector lists each target channel by label/colour identity, role and
consumers (affected slots, texture resources, settings and endpoint choices, displaying
`OriginalMaterial`), offers only channels with a consumer, shows a Blend warning naming which other
Blend weights can decrease, and offers a 0–100% target control only for Independent channels. Erase
always targets zero while leaving the selected target value unchanged. Brush/stroke state continues to
persist between strokes and update preview/next stroke only; Spec 127's controls, radius shortcut,
active-stroke cancellation, Reset Paint and Retry Load remain intact.

**Rationale**: The UI must make consumers and role effects inspectable before painting (FR-009) and
must never offer an unconsumed control as a brush choice. Keeping target coverage on the captured
brush preserves mid-stroke immutability and history-free brush persistence.

**Alternatives considered**: Per-channel remembered target values add UI/state not required; changing
Blend channels to a target coverage would break Spec 127 proportional replacement.

## D9. Persistence damage and legacy behaviour

**Decision**: In format 11, paint references carry retained roles. Loading validates reference
metadata and sample budgets; a readable payload that violates the role budget becomes `Damaged`
retaining the reference and reason for recovery, never silently rescaling. Malformed declarations or
bindings fail project decode with definition/setting context. Existing texture-only definitions and
maps continue with implicit Blend declarations, default colour names and existing rendering/brush
behaviour. Format 10 is unsupported; the bundled manifest and fixtures are updated to 11.

**Rationale**: FR-013/FR-014 require loud, non-destructive validation and unchanged Spec 127
behaviour. Keeping role validation at load/decode catches invalid hand-edited manifests before
rendering or painting.

**Alternatives considered**: Migrating format 10 on read would preserve old files but adds an
unrequested compatibility path; rescaling/clamping invalid samples would silently alter authored
paint, violating the spec.

## D10. Scale, caching and preserved Spec 127 work

**Decision**: Keep the existing `PaintRequirements` O(n) target collection, `PaintStore` layer-array
cache/transactional refresh, dirty paint uploads, patch-based undo, residency and target/occlusion
logic. Add role/binding data to existing `LayeredBinding`/`unpack` and reuse the existing uniform
staging; avoid per-sample allocations in role-aware math. Target summaries may allocate only on
target resolution/topology changes, not per frame.

**Rationale**: The feature adds metadata and scalar evaluation, not a second paint pipeline; the
previous spec's performance and lifecycle guarantees must remain intact.

**Alternatives considered**: Rebuilding bindings or maps per frame would regress Spec 127 residency
and allocation work and is unnecessary because shader/role changes already invalidate bindings.
