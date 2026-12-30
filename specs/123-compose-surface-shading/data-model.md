# Phase 1 · Data model

## Authored values

| Value | Fields or alternatives | Invariants |
|---|---|---|
| Lighting | Pbr, Cel | Static default Pbr. Actor default Cel. |
| Expression | Imported or WindowFade(input expression, local inside direction) | Exactly one imported leaf. Zero or one fade. Reject a second wrapper. |
| Composition | Lighting, Surface expression | Lighting surrounds the complete expression. |
| Assignments | Whole optional composition, Slots array of MaterialIndex and Value | At most one whole value and one entry per index. MaterialIndex at least −1 (−1 is an unmaterialed primitive). Empty means inherited. Preserve explicit values even when equal to inherited ones. |
| PartSurfaces entry | Name, SubmeshIndex, SubmeshCount, Assignments | Unique within its layer. Ordinal name, nonnegative start and positive count. Validate ranges without overflow. |
| PropState.Surfaces | Assignments | Owned by standalone props. Always empty on part snapshots. |
| LayerSettings.PartSurfaces | Array of part entries | Sole owner for linked and editable parts. Remove SelectedPane and Panes. |

Use ordinary recursive values on the authoring side. Treat arrays in history as immutable. The storage boundary uses named records and the existing vector DTO convention. Keep render handles, transient references, selection state and compiled choices out of these records.

## Effective composition

A placement is one standalone prop or one environment part as placed in a zone.

1. On a resident placement enumerate its actual submesh range. Match the part key once if applicable. For each distinct source material index, including −1 for unmaterialed primitives, select the complete slot value, otherwise Whole, otherwise Imported with Pbr. A slot replaces the entire value. It may deliberately omit a parent fade.
2. Validate a whole fade against the entire target and a slot fade against that slot. A submesh is eligible only when its material alpha mode is Blend. Mixed targets are legal if any matching submesh is eligible. For each non-eligible submesh keep lighting and omit the fade without error. A whole or slot fade with no eligible submesh is rejected with a diagnostic. An override can mask all eligible glass without deleting the whole value.
3. Use the placement’s full local bounds and the modifier’s direction on eligible blended submeshes. Bounds belong to the placement, not each primitive. Preserve imported finish per submesh. Invalid bounds suppress only the fade (the window technique stays selected with the instance’s enabled flag clear) and generate a contextual diagnostic.
4. Resolve actors with the same conceptual inputs fixed to skinned geometry, imported surface, cel lighting and existing outline. Face light is a per-submesh adjustment based on IsFace. No authored actor assignment is introduced.

## Runtime data and transitions

- **Technique** describes supported geometry, modifier, lighting and auxiliary pass. Lower the four static combinations to compact tags. Keep actor defaults and outline explicit in the same selection vocabulary, with separate geometry submission.
- **Resolved slice** belongs to EnvironmentRender, indexed by submesh index minus slice start. Entries are structs containing a technique tag and three vec4 values: local bounds min with the enabled flag, local bounds max and local inside direction for window techniques, zeroed otherwise. Reuse the default representation for an entirely unassigned slice. Refer to immutable loaded submeshes by the existing range. No new texture ownership.
- **Draw binding** combines the technique with the material supplied by the uploaded submesh. The registry key is (vertex buffer, technique, effective mirrored flag). The mesh already fixes the source material. Add independent resource identity before introducing per-placement texture replacement.
- **Transparent item** carries the resolved slot, transform, normal transform, centre and generic instance vectors together. Direction and bounds never enter equality for drawing.

| Event | Required transition |
|---|---|
| Decode or create | Validate shape. Keep target validation pending while geometry is unavailable. |
| Attach, activate, relink or replace source | Resolve against current ranges. Report unresolved entries once per change. Rebuild registration before use. |
| Edit, undo, redo | Validate candidate then replace the authored value, refresh affected slices and mark the batch dirty. Equal values do nothing. |
| Pose, mirror, camera, visibility change | Reuse resolved values. Recompute transforms, facing, visibility or transparent order as required. |
| Rename editable part | Move the exact assignment key atomically with the rename. Reject collisions. Undo restores both. |
| Duplicate | Copy assignments under the new owner or part key. Later edits are isolated. |
| Explicit deletion and undo | Capture owned values with the deletion and restore with the target. A missing source on refresh is not an explicit deletion. |
| Unload, incompatible revision or zone switch | Invalidate slices and batch references before releasing source resources. Keep authored data. Re-resolve on next attachment. |

Use placement generation and layer PartEpoch for runtime validity only. On missing or ambiguous matches never bind to a neighbouring target. See [authoring](contracts/authoring.md) and [rendering](contracts/rendering.md).
