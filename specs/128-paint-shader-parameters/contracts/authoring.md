# Authoring and persistence contract — Spec 128

## Manifest format 11

`project.manifest` uses `Version 11`. Format 10 is unsupported and rejected by the existing version
check; the bundled manifest and fixtures are updated to 11. All existing texture, shader, scenario,
layer and paint-reference fields remain, with these additions.

### Layered surface

```text
LayeredSurfaceDto =
  { Base : LayeredBaseDto
    Red/Green/Blue/Alpha : LayeredTextureDto option
    Channels : ChannelDeclarationDto array
    Roughness : ScalarBindingDto option
    Metallic : ScalarBindingDto option }

ChannelDeclarationDto =
  { Channel : PaintChannel       // Red | Green | Blue | Alpha
    Name : string
    Role : Blend | Independent }
```

- `Channels` entries are keyed by the fixed channel identity. Encoding writes them in channel order
  (`Red, Green, Blue, Alpha`). Omitted declarations are valid for compatibility; texture channels
  without declarations resolve to implicit `Blend` declarations named after the channel colour.
- Raw symbolic validation runs on the shader definitions' `Composition.Surface` before typed
  conversion. It accepts only `Base`, `Red`, `Green`, `Blue`, `Alpha`, `Channels`, `Roughness`,
  `Metallic` on `Layered`; rejects duplicate/unknown layered fields; validates the raw `Channels`
  list has exactly four possible channel identities, no duplicate channel, no unknown channel, and
  the expected `Channel`, `Name`, `Role` fields before typed conversion.
- Declaration labels are trimmed, nonblank and unique case-insensitively across all effective
  declarations (explicit declarations plus implicit texture declarations) of a definition.
- A channel with a texture layer must resolve to `Blend`; an explicit `Independent` declaration on
  a textured channel is invalid. A declaration without texture is valid.
- At least one texture layer or explicit declaration is required on a layered surface; clearing the
  last one requires switching to an unlayered surface.

### Scalar bindings

```text
ScalarBindingDto =
  | Constant of value : float32
  | Painted of channel : PaintChannel * zero : ScalarEndpointDto * full : float32

ScalarEndpointDto =
  | Explicit of value : float32
  | OriginalMaterial
```

- `Roughness` and `Metallic` are optional on `LayeredSurfaceDto`.
- Roughness values/endpoints must be finite in `0.05..1`; metallic values/endpoints finite in
  `0..1`. `OriginalMaterial` is allowed for zero on both PBR settings.
- `Painted.channel` must refer to an effective declared channel (explicit or implicit texture
  declaration). Unknown/missing channel references fail decode/validation.
- Bindings may be retained while lighting is `Cel`; the cel surface does not expose or apply them.
  Switching back to PBR exposes the same bindings.
- Multiple bindings may read one channel; reading does not alter channel role or painting.

### Paint references and retained roles

```text
PaintRefDto =
  { Hash : string
    OriginX/OriginZ/ExtentX/ExtentZ : float32
    Width/Height : int
    Roles : ChannelRolesDto }        // Red, Green, Blue, Alpha : Blend | Independent
```

- Every prop `Paint` and environment-part `PartPaint` reference carries retained roles.
- Blob files remain `paint/<sha256>.splat` with raw RGBA8 bytes only; `Hash` is over those bytes.
  Changing roles updates metadata/manifest, not the payload bytes or hash.
- Registration captures map layout, bytes/hash and retained roles. Dormant roles are part of the
  registered reference so reopening can resume painting with the last behaviour.
- Semantic paint equality for scenario staging/fork compares layout, bytes and roles.

## Ownership of retained role metadata

Retained role updates follow the operation that owns them:

| Operation | Live role metadata | Registered role metadata |
| --- | --- | --- |
| Edit a shared shader definition | Update affected live uses | Update affected registered uses |
| Change one prop's assignment | Update that prop only | Preserve until registration |
| Change one part's assignment | Update that part only | Preserve until registration |
| Change the shader assigned to an entire environment layer | Update every affected inheriting part only (explicit overrides and non-inheriting parts unchanged; partial slot overrides resolved through effective slots) | Preserve until registration |
| Register a scenario | Preserve live state | Capture live values, mapping and roles |

Assignment commands (`PropSurfacesSet`, `LayerSettingsSet`/part assignments and any equivalent undo
step) capture and restore the retained role metadata of the affected live target alongside its
assignments, so undo/redo restores both. For a whole-environment-layer shader reassignment, the
affected live targets are every part that inherits the layer shader (explicit part overrides remain
unchanged; partial slot overrides resolve through their effective slots); the command captures and
restores all changed live role metadata in one undo step. Assignment changes never mutate registered
scenario paint; registration is the only operation that captures live roles into a registered
scenario. Shared definition edits update affected live and registered role metadata as one undoable
library edit with prior roles captured for undo/redo; they never change stored sample bytes.

## Validation and edit semantics

- Definition edits (labels, roles, bindings, declarations) are validated locally and against all
affected live and registered targets before commit.
- Validation resolves declarations, assignments and paint roles from stored metadata wherever
possible (live zones including unloaded environment layers and inactive zones, and registered
scenario templates), never relying on renderer residency or loaded geometry. A role-changing edit
(shared declaration/role change or assignment that changes effective roles, including
Independent↔Blend) must prove every affected sample remains valid. If any affected target has a
damaged/unreadable map or missing metadata needed to prove the Blend budget, reject the role-changing
edit with the target/channel and the unavailable/damaged reason. Edits that do not change effective
roles (for example label renames or binding endpoint/source changes) remain allowed when the
definition itself is otherwise valid.
- Effective material membership uses the loaded submesh slice when the target is resident (inert
  overrides and an unused whole assignment do not participate). For unloaded/damaged/inactive
  targets, stored assignments alone cannot prove which material indices occur: every stored slot
  override and the whole assignment for any material index not overridden are candidates. If those
  candidates disagree on affected channel roles or their validity depends on which apply, the edit
  is unresolved and a role-changing edit is rejected with the target/channel and
  material-membership-unavailable reason; non-role edits remain allowed. The regression case where
  slot overrides cover every actual material slot must accept the edit when membership is known and
  reject (or accept only if all candidates agree) when membership is unknown.
- Assignment edits (including changing the shader assigned to an entire environment layer) validate
  every affected live target. A whole-layer shader reassignment is rejected atomically if any part
  that inherits the layer shader (explicit overrides unchanged; partial slot overrides resolved
  through effective slots) would become role-conflicting, over budget, or otherwise invalid; the
  rejection names the layer and the affected part/channel and leaves all live/registered state,
  history and files unchanged. Its accepted role updates are captured/restored as one undo step and
  never touch registered scenario metadata.
- Target channel resolution after inheritance/overrides requires all declarations for one channel to
  agree on role. A conflicting assignment/edit reports the definition, channel and conflicting slot
  or placement identities and changes nothing.
- A declaration or assignment role change is valid only if every affected map sample remains within
  the combined Blend budget (sum of Blend-role bytes ≤ 255). Converting Independent→Blend that would
  exceed the budget rejects the entire edit across all affected uses, identifies the channel and each
  conflicting live/registered placement, and leaves shader library, assignments, paint, history and
  manifest unchanged.
- Accepted shared definition role changes preserve every stored byte and update retained role
  metadata on affected live and registered maps as part of the same undoable shared edit; undo/redo
  restores the prior library and retained roles. Accepted assignment role changes update only that
  target's retained role metadata (captured/restored with the assignment command) and leave
  registered role metadata untouched until registration.
- Removing the last declaration of a channel preserves samples and last role on the map; the channel
  becomes dormant and is not offered for painting until a consumer returns. Restoring the same role
  exposes the remaining values.
- New maps start with effective active roles (undeclared channels `Blend`); existing texture-only
  maps retain all-Blend roles and Spec 127 behaviour.
- Invalid declarations, bindings, role changes and assignments leave accepted work/history/files
  untouched. Raw/typed validation errors name the definition/channel/setting and reason.
- Loading validates reference roles and Blend budgets. A valid reference whose payload bytes violate
  the budget (or whose payload is unreadable) is retained as `Damaged(reference, reason)` for
  recovery; it is never silently rescaled or discarded. Malformed declaration/binding metadata fails
  project decode with an actionable error.
