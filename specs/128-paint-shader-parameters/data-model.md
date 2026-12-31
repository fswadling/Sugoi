# Data Model — Generalised painted shader parameters

## 1. Channel identity and declaration

### PaintChannel (existing, stable identity)

Four fixed identities remain: `Red | Green | Blue | Alpha`. Identity is independent of label,
declaration order, shader definition and texture resource.

### ChannelRole

```text
ChannelRole = Blend | Independent
```

- `Blend` channels share the 100% texture/base coverage budget and use proportional replacement.
- `Independent` channels each carry an independent 0–100% value and do not contribute to texture
  base share unless a slot explicitly uses them as a texture (which validation forbids).

### ChannelDeclaration

```text
ChannelDeclaration = { Name : string; Role : ChannelRole }
```

- `Name` is the shared label shown in the shader editor, paint channel picker and diagnostics.
- Names are trimmed, nonblank and unique within a definition after trimming and case-insensitive
  comparison.
- Changing `Name` changes only the label; channel identity, bindings, map bytes and roles remain.
- A layered definition stores declarations keyed by `PaintChannel` (`Map<PaintChannel, ChannelDeclaration>`).
- A texture layer on a channel supplies an implicit `{ Name = colour name; Role = Blend }`
  declaration when no explicit declaration exists. Explicit declaration on a textured channel must
  be `Blend`.
- A declaration without a texture is valid and can be consumed by scalar bindings or retained
  dormant when unused.
- A layered surface must have at least one texture layer or explicit declaration; clearing the last
  channel/texture is rejected (the author switches to an unlayered surface).

### Effective declarations

For a `LayeredSurface`, effective declarations are the union of explicit declarations and implicit
declarations for channels with textures. Validation rejects:

- blank names or duplicate names (trimmed, case-insensitive)
- a texture layer whose channel is declared `Independent`
- duplicate/unknown/fifth channel declarations on raw input
- bindings referencing a channel with no effective declaration

Legacy texture-only definitions without explicit declarations resolve to the channel colour names
with `Blend` role and keep all existing Spec 127 behaviour.

## 2. Scalar bindings and endpoints

### ScalarSetting

Initial supported settings:

```text
ScalarSetting = Roughness | Metallic
```

Ranges: roughness `0.05..1`, metallic `0..1`.

### ScalarEndpoint

```text
ScalarEndpoint = Explicit of value : float32 | OriginalMaterial
```

- `Explicit` must be finite and within the setting's range.
- `OriginalMaterial` is valid for supported PBR settings; it means the current material value after
  base/layer texture blending and before parameter overrides and lighting.

### ScalarBinding

```text
ScalarBinding =
    | Constant of value : float32
    | Painted of channel : PaintChannel * zero : ScalarEndpoint * full : float32
```

- `Constant`: value everywhere, finite and within range.
- `Painted`: read raw channel coverage `w`; value at a sample is
  `zeroValue + w * (full - zeroValue)`, where `zeroValue` is the explicit number or the underlying
  blended material value for `OriginalMaterial`.
- `full` is a finite numeric full-coverage endpoint within range. Both directions and equal
  endpoints are valid.
- Multiple settings and slots may read one channel; reading does not alter the channel's coverage
  or painting behaviour.
- Bindings are stored on the layered surface. PBR exposes, edits and renders them; cel hides them
  and ignores them (bindings remain stored if lighting is switched later). Removing a binding
  restores the underlying material response.
- Losing/renaming a declared channel reference is rejected unless the binding is edited or the
  declaration is restored; an invalid binding edit is atomic.

## 3. Paint map and retained roles

### ChannelRoles

A fixed four-component value:

```text
ChannelRoles = { Red : ChannelRole; Green : ChannelRole; Blue : ChannelRole; Alpha : ChannelRole }
```

`defaultRoles` (all `Blend`) applies to legacy texture-only maps and undeclared channels on new maps.

### Map / Reference

Existing `Map` fields (`OriginX/Z`, `ExtentX/Z`, `Width`, `Height`, `Weights : byte[]`) gain:

```text
Roles : ChannelRoles
```

`Reference` (manifest metadata and damaged reference) gains the same `Roles` value; `Hash` remains
the SHA-256 of the raw weights bytes. Blob files contain only raw RGBA8 bytes, so changing roles never
rewrites a blob.

Invariants for every sample:

- each channel byte is `0..255`
- for channels whose role is `Blend`, their four-byte sum is at most `255`
- `Independent` channel bytes are independent of every other byte

### Lifecycle and transitions

1. **New map**: created by first effective stroke with roles resolved for the target (active
   declarations, or `Blend` for undeclared channels). Layout/extent/resolution rules from Spec 127
   are unchanged.
2. **Stroke**: uses the captured role vector and selected channel:
   - Blend paint scales all Blend bytes by `(1−s)`, adds `s` to selected, leaves Independent bytes;
   - Independent paint moves selected byte from `w` to `w + s(t−w)` using captured target `t`;
   - erase multiplies only the selected byte by `(1−s)`; target value is unchanged;
   - strongest influence per stroke, continuous segment, clip/cancel/upload rules preserved.
3. **Declaration removed (last on target)**: map keeps bytes and last role for that channel; the
   channel becomes dormant. Dormant Blend bytes still participate in proportional replacement of
   other Blend channels; dormant Independent bytes are untouched by other strokes. The channel is
   not offered for painting until it has a consumer again.
4. **Declaration restored/role changed**: if the resulting role vector makes any sample violate the
   Blend budget, reject the edit across all affected uses (all live and registered uses for a shared
   definition edit; only the affected live target(s) for an assignment change), report definition/
   channel and conflicting placements, leave definition/assignments/paint/history unchanged.
   Otherwise preserve all bytes and update retained roles: shared edits update affected live and
   registered metadata; assignment edits update only that live target and capture/restore roles with
   the assignment command, leaving registered metadata untouched until registration. A whole-
   environment-layer shader reassignment affects every inheriting part (explicit overrides
   unchanged; partial slot overrides resolved through effective slots), rejects the entire
   assignment if any inheriting part would become invalid, and captures/restores all changed live
   roles in one undo step. Undo restores previous roles without moving samples.
5. **Reset Paint**: removes the map and its metadata; next map uses current active roles.
6. **Registration**: preserves live state and captures map values, mapping and retained roles in the
   reference DTO; shared saves leave registered samples intact and validate registered targets outside
   the active zone. Assignment changes do not modify registered metadata until the next registration.
7. **Load**: validate reference roles and sample budgets. Unreadable/invalid payload or invalid
   role-budget becomes/damaged `Damaged(reference, reason)` retaining original identity for repair;
   never rescale or discard silently.
8. **No map with parameter bindings**: a layered PBR definition with an active roughness/metallic
   binding is still a layered render target before any map exists (zero coverage everywhere). The
   target contributes a layered binding with an empty paint key and a shared zero-coverage sampler;
   constants and explicit zero endpoints apply immediately, OriginalMaterial resolves to the
   underlying blended material, and first stroke/undo/Reset Paint preserve the same parameter
   evaluation rules. A texture-only layered definition with no bindings keeps the base-technique
   shortcut.
9. **Preflight**: shared edits, assignment changes (including whole-layer reassignment), undo/redo
   and external reload compute binding requirements for the proposed state, including newly
   introduced zero-coverage bindings and retained paint maps whose GPU paint texture was evicted,
   before commit. Preflight stages missing required paint textures from stored maps, replaces resident
   textures whose contents do not represent the proposed stored map (including cancelled drafts),
   verifies every required binding exists and matches the proposed map (a missing or stale non-empty
   paint-key binding is a failure) and rolls back staged resources on failure; if the proposed
   bindings/resources cannot be prepared the edit is refused atomically, and eviction only removes
   keys the accepted state no longer requires.

## 3a. Validation scope and unavailable targets

Validation reads stored metadata: live zone layer settings/part states/`PartPaints`, prop paint and
assignments, and registered scenario templates, including unloaded environment layers and inactive
zones. It must not depend on renderer residency or loaded geometry.

### Effective material membership

A target's effective slot definitions depend on which material indices its submesh range actually
uses. Membership is established differently by availability:

- **Resident target**: the loaded submesh slice for the target's submesh range supplies the set of
  material indices (existing `SurfaceResolver` resolution). Overrides for material indices that do
  not occur are inert, so a whole-object assignment is never effective when explicit slot overrides
  cover every actual material index.
- **Unloaded/damaged/inactive target**: stored assignments alone cannot prove which material indices
  occur. The candidate effective assignments are every stored slot override (for its material
  index) plus the whole-object assignment for any material index not overridden. Membership is
  *unresolved* when those candidates yield different effective definition/role vectors for an
  affected channel, or when proving the Blend budget depends on whether an override or the whole
  assignment actually applies.

Role-changing validation rules:

- When membership is known, resolve exact effective uses and ignore inert overrides/whole
  assignments (for example when overrides cover every actual material slot).
- When membership is unresolved, accept the role-changing edit only if every candidate effective
  definition agrees on the affected channel roles and every affected map satisfies the proposed
  Blend budget. Otherwise reject the edit naming the target/channel and a material-membership
  unavailable reason. Do not guess that a whole assignment or an override is unused.
- Non-role edits (label renames, binding endpoint/source changes) remain allowed when the definition
  itself is valid regardless of unresolved membership.

No extra material-membership metadata is persisted in format 11; conservative refusal covers
unavailable targets. A whole-environment-layer shader reassignment validates every part that
inherits the layer shader (explicit part overrides unchanged; partial slot overrides resolved through
effective slots), rejects the entire assignment if any affected part is invalid or budget-exceeding,
and updates only those live targets' retained roles in one undo step.

A role-changing edit must prove every affected sample's Blend budget. If any affected map is damaged
or unreadable, or required assignment/declaration metadata is unavailable, the role-changing edit is
rejected with the target/channel and damaged/unavailable reason. Non-role edits (for example label
renames and binding endpoint/source changes) remain allowed when the definition itself is valid.

## 4. Target channel resolution and consumers

For one paint target (standalone prop or unique live environment part), resolve effective slot
definitions after inheritance/overrides. Slots with unlayered/non-layered surfaces do not declare
channels. A target channel summary contains:

```text
TargetChannel =
    { Channel : PaintChannel
      Role : ChannelRole
      Names : string list            # distinct slot labels for this channel
      Consumers : ChannelConsumer list
      Used : bool }                  # true when at least one consumer exists

ChannelConsumer =
    | TextureLayer of slot : SubmeshIndex * resource : string
    | Setting of slot : SubmeshIndex * setting : ScalarSetting
                 * zero : ScalarEndpoint * full : float32
```

Rules:

- All declarations for the same channel across a target's effective slots must agree on role; a
  conflicting assignment/edit is rejected identifying the conflicting slots and definition/channel.
- Different labels, endpoints and settings across slots are allowed on the same role.
- Channels offered by the paint tool are only `Used` channels (channel has at least one texture or
  scalar-setting consumer across slots); declared-but-unused channels are retained but not offered.
- The target's effective role vector combines active declarations and retained map roles; it is
  used for map validation, painting and UI warnings.
- Texture blending uses only enabled texture channels in each slot (all must be Blend); a scalar
  binding reads the raw channel coverage even if that slot has no texture on that channel.

## 5. Editor brush and stroke state

`PaintBrush` gains:

```text
TargetCoverage : float32  # 0..1, default 1, only meaningful for Independent channels
```

`PaintStrokeState` captures the brush (including target coverage) and the target role vector at
stroke start; mid-stroke edits affect only preview/next stroke. Erase ignores target coverage and
always moves the selected byte toward zero. Brush settings remain editor-local and are not written to
the project or undo history.

## 6. Persistence (format 11)

### Layered surface DTO additions

- `Channels : ChannelDeclarationDto array` — entries `{ Channel : PaintChannel; Name : string; Role : ChannelRole }`
  keyed by channel identity; array order canonical channel order in encoding.
- `Roughness : ScalarBindingDto option`
- `Metallic : ScalarBindingDto option`
- `ScalarBindingDto = Constant of float32 | Painted of PaintChannel * ScalarEndpointDto * float32`
- `ScalarEndpointDto = Explicit of float32 | OriginalMaterial`

Declarations/bindings are encoded only when present; effective legacy defaults are restored on
decode. Raw symbolic validation rejects duplicate/unknown channel entries, duplicate/unknown layered
fields and a fifth channel before typed conversion.

### Paint reference DTO addition

`PaintRefDto` gains `Roles : ChannelRolesDto`. Both prop `Paint` and layer `PartPaint` references
carry roles. The bundled manifest, fixtures and tests move to `Version 11`; format 10 is rejected.

### Damage/recovery

Malformed declarations/bindings produce actionable definition/channel/setting decode errors.
Valid reference metadata with unreadable payload or invalid Blend budget is retained as `Damaged`
with the original reference/reason; Retry Load and Reset Paint continue to operate on the target or
unresolved part identity.
