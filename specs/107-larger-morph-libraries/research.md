# Research — Larger morph libraries

## Capacity and compatibility
Blender linked_groups rejects a ninth independent group and animated_sidecars reports capacity relative to eight. Change both together and update the regression expecting nine to fail. The converter checks both choose_morphs and convert_animated. ActorAsset.resolvePlayback and buildMorphDeltas also enforce Gpu.MorphsMax. Annotate 037 FR-006 and 106 FR-008 as superseded by 107 only for capacity, without editing historical acceptance evidence. Keep animation slots and bone limits unchanged. Keep existing sidecar versions and indices. V1 lacks content identities, so validate all available structure and ranges without promising detection of same-size substitutions. V2 retains IQM and binary identity checks. Validate the declared count before legacy empty-target filtering.

## Selection
Without required controls the exporter uses exportMorphSidecars, which currently drops names before recording them and ignores normals. Reuse evaluated geometry and stable corner matching from the animated path, retaining the manual v1 format. Compare stored float32 triples to exact zero without the legacy position epsilon, retaining every nonzero value including subnormals. Apply the same eligibility rule to legacy v1 conversion; v1 has no format change to distinguish older files. The v2 reader rejects an empty target before manual selection. Validate source identity, bounds, finite values and coverage first, then classify the entire manual control across targets. Preserve a nonzero normal even with zero positions. Skip only proven empty manual controls and report their names. Never suppress automatic validation. Preserve explicit ordering and all-manual exclusion.

## Storage choice
world/Assets.fs currently copies a dense float array into bytes. At 20,005 vertices and 128 controls it costs 81,940,480 bytes per dense copy. Use a count pass and a fill pass over the ranges plus an offset prefix sum and a single packed output. The eight-key baseline is 5,121,280 bytes. The proposal's 21,104 position changes imply 755,360 bytes only if no additional normal-only pairs exist. Measure actual pairs. Reject a dense intermediate and defer a second active-list algorithm until profiling justifies it. Worst-case fully overlapping data adds the offset table.

## Interaction and playback
Inspector adds sliders at zero. Retain one editable slot per distinct manual name, bounded by available names. Removing zero slots unconditionally would break Add. Active uses the current combined weight, independent of slot presence. Keep a single shader and fixed uniform payload for both draws. Sugoi.fsproj copies existing SPIR-V, so compile it explicitly.

## Evidence
Use revision 227d614 for comparison, preserving its original shader and eight-key fixture. Distinguish actual graphics allocations from estimated bytes. A device-free reconstruction tests arithmetic but cannot prove the two real draws or timings. Reserve those checks for target hardware.
