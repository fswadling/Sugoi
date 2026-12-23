# Research — animated morph targets

Evidence comes from Sugoi at 4a5a063, the [clarified spec](spec.md) and the saved character survey recorded in [seated-reference.csv](seated-reference.csv). These are design decisions. Implementation and visual comparisons are still pending.

## 1. Capture evaluated motion

**Decision** — Extend the Blender IQM exporter’s existing collectAnim frame loop. Read evaluated weights after each frame change under the actual exported action and slot. Give each exported clip its final identity from IQMFile.addAnims. Support legacy direct action curves and layered action slots, including shape-key owners. A driver on a key qualifies even if its sampled weight stays constant. Explicitly bound key actions share the skeleton’s source frame range.

**Rationale** — Akane’s hip displacement drives her skirt, which drives three other pieces. Rei uses multiple transforms and a property. Mari and Natsuki use animated properties. Source frame 27 of SitDown gives 0.513381 for Akane and 0.899808 for Rei. Sampling only direct key curves or testing a pose name misses real behaviour.

**Alternatives considered** — Interpreting driver expressions in Sugoi would duplicate Blender behaviour. Associating separate actions by suffix or current selection could leak Desk timing into an ordinary clip. Use the [binding contract](contracts/morph-sidecar.md#action-binding) instead. A separate sample clock would drift at loop boundaries. A universal seated flag would discard transitions.

## 2. Discover and group without dropping controls

**Decision** — Union driven keys and keys bound to exported actions across all clips. For cross-object linkage follow explicit driver references to the same root control or identical set of resolved inputs. Check every sample before grouping. Preserve separate controls where provenance is uncertain or timing differs. Use a stable representative and keep the complete membership report. Only the manual pool is selectable.

**Rationale** — The current exporter merges by key name. Akane’s four pieces use two names. Coincidentally equal curves also occur on unrelated pieces. Use deterministic traversal and compare the stored binary32 samples widened to binary64. This keeps exporter and converter decisions identical at the tolerance boundary.

**Alternatives considered** — Manual grouping contradicts the clarification. Comparing weights alone groups unrelated controls. Applying the cap before grouping would count Akane four times.

## 3. Preserve evaluated surfaces

**Decision** — Isolate selected dynamic keys on temporary mesh copies. Compare a neutral rest evaluation to unit targets using the same modifier settings, transforms and source identities. Preserve final evaluated vertex and face-corner provenance through material splitting, seam duplication, deduplication and reordering. Check topology, normals, UVs and skin assignments. Validate intermediate posed results against Blender before accepting a modifier combination.

**Rationale** — collectMeshes uses evaluated meshes by default while exportMorphSidecars indexes raw key data. Akane’s waistcoat grows from 640 to 1,280 vertices, Rei’s masked body falls from 10,566 to 10,005, and Natsuki’s jacket grows from 7,522 to 58,918. Matching counts alone cannot establish correspondence. Deformation followed by thickness can differ from rest-space thickness followed by skinning.

**Alternatives considered** — Turning off all modifiers loses garment detail. Blindly indexing source vertices can corrupt a valid-looking file. Fail explicitly on unprovable mapping. The four reference outfits remain acceptance gates even if they require extra work. Permanent fits are prepared by the artist.

## 4. Retain the two-file companion format

**Decision** — Add version 2 to the existing JSON intermediate and Prime sidecar. Use exact IQM and data-file fingerprints, complete clip and control inventories and explicit zero samples. Keep v1 conversion and loading available. See [contract](contracts/morph-sidecar.md).

**Rationale** — At eight automatic controls a 72-frame clip uses at most 2,304 bytes for its weights. Explicit samples distinguish damaged exports from a legitimate zero. Spec 037 already funds a shared delta buffer, a 48-byte actor uniform and eight controls.

**Alternatives considered** — A third file adds pairing problems. Curve compression and a new shader introduce risk for little benefit at this limit. No IQM extension is needed.

## 5. Use one clock, two owners

**Decision** — Reuse the windows in Actor.blendPose, including their precise loop rules. Blend corrections before returning the pooled windows. Retain separate manual slots and combine both sources when packing the existing draw payload. Keep cue lookups manual-only.

**Rationale** — Spec 036 advances enabled slots even at zero weight. ActorRender.simulate runs in preview and play. Morph and CrossFadeMorph already resolve endpoints in CueEngine.beginBlend. F# compile order puts Actor before ActorAsset, so resolved playback types belong in Actor. Ownership resides with each renderer and immutable asset, consistent with spec 105.

**Alternatives considered** — Updating manual slots from animation would create conflicting writes. A new playback controller would change spec 036. Blending evaluated weights approximates a nonlinear driver during arbitrary crossfades. Authored transitions remain the fidelity reference.
