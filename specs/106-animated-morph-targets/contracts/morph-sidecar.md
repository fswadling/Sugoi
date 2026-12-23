# Contract — animated actor sidecar v2

## Artist and converter

Export a matched IQM, morphs.json and morphs.bin in a dedicated directory per actor. Preserve normal IQM output, final mesh order and exact animation names. Use the existing actor manifest’s Morphs path to the converted .morphs file. Its Data field locates the sibling binary. No new actor manifest field.

With morph export enabled, every driven key and every key animated by a selected action is required. A control keyed only in other clips has weight zero when unbound, with no previous action leaking into the result. Evaluate drivers in every clip. An unresolved binding is an error. A driven actor with no exported skeletal frames needs a diagnostic requesting a clip. Detect required controls before optional filtering.

- Keep v1 input, output and CLI semantics for legacy manual assets. Leave the glTF route unchanged.
- For v2, list automatic groups, members, manual candidates, empty targets and remaining capacity with --list-morphs. Preserve member names for diagnostics. Use exact ordinal names. For duplicate labels qualify with the object name, rejecting any remaining collisions. Order automatic groups by representative identity.
- The v2 --morphs argument selects only manual controls in requested order. Omission requests all usable manual controls. Add --automatic-only for zero manual selections, mutually exclusive with --morphs. Automatic controls always come first. Unknown, duplicated, empty or automatically owned manual requests fail. Report the remaining manual allowance on overflow. More than eight automatic groups fails export.
- Stage outputs in fresh temporary paths. Validate before publishing. Close and fingerprint the finished IQM. Replace the metadata last and restore previous outputs on a failed publish. Never report success for a partial export. Always restore Blender state, even after exceptions.

## Action binding

Use the full skeletal action name A and exported object name O, with exact case and spacing. Preserve A in the IQM and companion. Never strip a character or Desk prefix. For example, `Akane | SitDown` and `Akane | Desk | SitDown` are distinct. Locomotion requires exact `Idle` and `Jog` on player assets. The prefixed test actors are non-player fixtures.

1. For each selected A and shape-key owner, find shape-key slots within A explicitly assigned to that owner or uniquely identified by the exact owner datablock name and compatible target type. Count a slot only once. Resolve by owner identity, never by slot position or merely by a shared key name.
2. Also look for the separate action named `A | Keys | O`, for example `Akane | SitDown | Keys | Body`. This opt-in convention associates otherwise independent actions without altering the artist’s files. Accept the legacy action’s key curves or exactly one compatible key slot for that owner in a layered companion. Resolve paths on the intended owner. Report unattached relevant slots, invalid paths, incompatible or ambiguous companions, or multiple candidates for one owner and clip. List the clip, object and candidate identities. Never guess from similar names, action length or the currently active unrelated action.
3. Evaluate the unique binding on the same source frames, including cropped ranges, with no independent retiming. No candidate and no declared association means no direct track for that owner in this clip. Reset unbound direct channels to zero, then evaluate drivers. Restore all previous assignments and settings even on failure. A clip may have separate bindings for different owners.

## Numeric agreement

Validate finite source weights in [0,1] before conversion. Round each weight once to IEEE 754 binary32, nearest with ties to even. Exporter and converter both widen these stored values to binary64 for the maximum-minus-minimum comparison at each frame. Group only when every spread is ≤ 0.0001, with no extra epsilon. Never round the spread to CSV display precision. For a zero baseline, binary32 values 0x38D1B717 and 0x38D1B718 lie just below and above the threshold respectively. The first passes and the second fails. A failing pair remains separate at export. A falsely declared group fails conversion.

## Export interchange

Extend the existing JSON version 1 vocabulary for version 2. Retain source, binary and morphs with mesh-relative targets. Add iqm_sha256, data_sha256, vertex_count, required_members and clips. Both digests are lowercase hex of exact file bytes. required_members is the full detected inventory of object/key pairs before grouping. Each morph adds owner (Clip or Manual) and members (object/key pairs). Clip members must exactly partition that inventory.

Each clips entry has index, name, first_frame, frame_count, fps and tracks. Each track contains member, offset_f32 and count. Include one per required member for each clip. Record zero values explicitly. Compare all members of each group before collapsing to the representative. Order members by exact object name, then key name, using ordinal Unicode order. The first member supplies the final samples. Preserve the group name unchanged during conversion so the validator can join intermediate members to the final control index. Retain all automatic groups and validate against the IQM mesh and animation tables before filtering manual candidates. Repack only selected geometry and resolved samples and recompute the output data digest.

## Geometry coverage before publication
Each automatic coverage record carries position_sha256 and, when normal deltas are present, normal_sha256. Compute lowercase SHA-256 over each contiguous little-endian binary32 XYZ block from the evaluated target before offset assignment. Verify the addressed bytes against those digests before repacking. Missing evidence requires re-export.

For each automatic group add a geometry_coverage array to its intermediate JSON entry. Derive it independently from the grouped unit evaluation and final IQM mesh provenance before writing target records. Include one entry per affected mesh with object, mesh_index and vertex_count. Affected means at least one nonzero stored position or supplied normal delta. Include every affected material split. An object with multiple linked keys may share one target for the same group and mesh. An expected garment object with no effective grouped target is an export error. Do not infer coverage from the finished target list.

1. Validate that each expected object belongs to the group and every member object is covered. Require the exact set of mesh indices and counts once each. Map using the IQM mesh table, including the absolute first vertex. Reject missing, duplicate, extra, zeroed or misdirected targets.
2. Before publishing, reopen the staged runtime pair. Resolve the group by name and require its absolute ranges and normal flags to match the expected intermediate targets. Compare the position and any normal payloads byte for byte at their respective offsets. Offsets may change during repacking. Report the control, object, mesh index and discrepancy on failure. Keep the prior valid output intact.
3. The cast checker repeats this comparison independently. Geometry coverage is export evidence only. The runtime manifest remains unchanged.

## Runtime manifest

Use named Prime symbolic records. Dispatch on Version before decoding required fields. Version 1 retains its current defaults and manual order. For version 2 the following fields are mandatory.

| Record | Fields |
|---|---|
| Manifest | Version = 2, Data, IqmSha256, DataSha256, VertexCount, AutomaticCount, Morphs, Clips |
| Morph | Name, Targets using the spec 037 fields FirstVertex, VertexCount, HasNormalDeltas, PositionOffset, NormalOffset |
| Clip | Index, Name, FirstFrame, FrameCount, Fps, SampleOffset, SampleCount |

The first AutomaticCount morphs are clip-owned, all remaining ones manual. There must be 1–8 controls and 1–Count automatic controls for v2. A manual-only export uses v1. No morphs requires no companion files. The binary uses little-endian finite float32 values. Offsets count floats from byte zero. Preserve each position or normal block as three values per vertex. Ignore NormalOffset only when HasNormalDeltas is false.

After the geometry, write clip blocks in final IQM order. Each block is frame-major and contains FrameCount × AutomaticCount samples. Local frame f and control i address SampleOffset + f × AutomaticCount + i. FirstFrame verifies IQM identity and is never added to this address. For two automatic controls and three frames, [0, 0, 0.5, 0.2, 1, 0.4] yields [0.75, 0.3] at local frame 1.5. Missing authored tracks are materialized as zeros. Missing serialized samples are errors.

## Rejection and compatibility

Verify binary and IQM digests, model vertex count, unique nonempty names, positive target counts, valid mesh bounds, no overlapping vertex ranges within a morph, aligned and complete binary blocks and exact coverage of the IQM clips. Compare frame metadata including the float32 rate against the IQM values. Reject invalid counts, overflow, malformed ranges, overlapping or unclaimed data, non-finite values and sample weights outside [0,1]. Use checked wide arithmetic before allocation or indexing. Reject unknown versions. Keep legacy v1 validation and its empty-target filtering intact.

Conversion errors return nonzero and Blender reports a cancelled export. Identify the asset, offending object/control or clip and reason. A failed asset load releases acquired resources, reports the error and allows other assets to load. A stale cue referencing an automatic control follows the existing reported no-op path. Neither crossfade endpoint may change.
