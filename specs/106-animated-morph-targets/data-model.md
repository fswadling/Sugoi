# Data model — animated morph targets

## Authoring identities

| Entity | Fields and relationships | Invariants |
|---|---|---|
| Source member | Exported object, shape-key owner, key name, resolved action slots and driver inputs | Unique object/key pair. Resolve exact owners before sampling. Preserve original labels in the export report. |
| Control | Stable exported name, owner, members, affected mesh ranges | One owner per control. Every detected member belongs to exactly one automatic control. Manual entries retain cue names where unique. |
| Clip | Final IQM ordinal, exact name, first frame, frame count, rate | Unique name and ordinal per model. Preserve prefixes including Desk. Lookup uses exact string equality as in Actor.tryFindAnimIndex. |
| Track | Clip, automatic control, one weight per local frame | Finite inclusive 0–1. Every exported clip covers every automatic control, including zero and constant cases. |
| Geometry coverage | Automatic group, member object, final IQM mesh index and vertex count | Independent expectation from evaluated geometry, including material splits. Each affected mesh occurs once per group. Retain in the intermediate only. |
| Target | Absolute first vertex, count, position offset, optional normal offset | Ranges refer to final IQM order. A control can affect multiple objects. Each range belongs to one mesh. |

A static fit is part of the artist-prepared base. It has no entry. Unanimated shapes remain candidates for manual selection. An empty candidate receives a warning and is unavailable. An explicit empty request or required control with no usable target is an error.

## Grouping and correspondence

1. Identify animated keys over all selected actions and drivers, including indirect dependencies. Use the [action binding rules](contracts/morph-sidecar.md#action-binding) to resolve same-action slots and separate companions by clip and owner. Ambiguous bindings, invalid drivers and cycles fail with context. A driver dependency through another shape key follows that key to its root. A directly keyed root retains its owner and channel identity.
2. Represent each root input by its resolved owner and property path/index or bone, transform channel and space. Use the complete normalized input set. A shared rig name or common subset of inputs is insufficient. Keys with no verified shared source stay separate.
3. Apply the [numeric agreement rule](contracts/morph-sidecar.md#numeric-agreement) before grouping. Sort members by canonical object/key identity. Place each in the first group with the same proven roots whose per-frame maximum minus minimum would remain ≤ 0.0001 across all clips. Otherwise start a new group. This prevents chained pairwise matches from exceeding the tolerance. Use the first member’s weights. Conversion repeats the check on the same stored samples.
4. Compare evaluated geometry on the neutral copy and unit targets before flattening. For a grouped control activate all its linked members together. Map each final vertex to its evaluated mesh, vertex and loop, preserving splits where positions, normals or target responses differ. Keep transform, scale, winding, seams and weights consistent. Use stable source vertex and corner identities where available. For generated surfaces require a reproducible mapping from source face, corner and generated element role. Check oriented face connectivity, materials, UV seams and bone assignments after remapping. Reject missing, ambiguous or non-bijective provenance before publication, even if counts agree. In the synthetic fixture independently reconstruct each base and unit target in common metre coordinates and require Euclidean error ≤ 0.0001 m for every mapped vertex.

Before publishing the converted pair, reconcile the [geometry coverage](contracts/morph-sidecar.md#geometry-coverage-before-publication) with both sets of targets. Matching animation weights alone cannot prove that every garment will move.

## Runtime ownership

| Owner | Data | Lifetime |
|---|---|---|
| ActorAsset.ActorMorphs | Existing names, count and GPU buffer, plus optional Actor.MorphPlayback | Read once, shared until asset release. None for v1 playback. No new GPU resource. |
| Actor.MorphPlayback | Automatic prefix length and per-IQM-ordinal clip arrays indexed by local frame then automatic control | Immutable after validation. No name lookups in sampling. |
| ActorRender | Existing manual MorphSlots, existing uniform bytes and reusable automatic weight array | One instance each. Allocate at creation. Absent playback uses empty storage. |
| Editor and cues | Filtered manual names and observed automatic values | Changes remain temporary. No scene fields, history or new cue operations. |

## State transitions

- **Load** — Validate identity and ranges before upload. Resolve clip ordinals once. Preserve the existing failure cleanup path in world/Assets.fs. Skip a bad asset and report it through existing diagnostics.
- **Create or rebuild** — Clear temporary manual state and automatic scratch. Derive corrections from the initial pose before first presentation. No previous instance can supply weights.
- **Simulate** — Advance only under existing playing rules. For every pose, clear automatic values. For each contributing slot, linearly interpolate local samples at F0 and F1 with Blend, multiply by slot weight and accumulate. Divide each sum by the total skeletal contribution, including clips with zero samples. Zero total leaves all zeros. Clamp numerical roundoff. Apply existing sway to the skeletal result.
- **Draw** — Clear payload, copy the automatic prefix, write held manual weights at absolute indices and set total count. Use the identical payload for outline and cel passes. The shader applies deltas before skinning.
- **Edit or cue** — Manual changes remain visible on the next draw. Resolve both endpoints before any crossfade write. Reject an automatic endpoint without mutating either side. Never restart a clip when its influence changes.
- **Release** — Retain the current shared-buffer and per-actor bone-resource ownership. Dropping one renderer leaves other instances untouched.
