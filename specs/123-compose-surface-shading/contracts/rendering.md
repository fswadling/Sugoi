# Contract · Rendering and resource lifetime

## Selection and resource layout

Resolve only legal combinations. Use shared includes plus small GLSL entry points compiled with glslc. Names below are proposed output stems, each with .spv appended. The pipeline factory owns blend, depth, target format and facing. Describe resource counts beside each program before Gpu.fs in compilation order. Higher-level material binders consume those descriptions after Texture.fs.

| Geometry and pass | Vertex | Fragment | Fragment resources | Facing variants |
|---|---|---|---|---|
| Static ordinary opaque/mask or blend | static.vert | static.frag | 128 B, 4 samplers | 3 per pass |
| Static ordinary opaque/mask or blend | static.vert | static-cel.frag | 128 B, 1 sampler | 3 per pass |
| Static blend with fade | window.vert | window.frag | 144 B, 4 samplers | 3 |
| Static blend with fade | window.vert | window-cel.frag | 144 B, 1 sampler | 3 |
| Skinned outline | mesh.vert | outline.frag | No fragment uniform, 1 sampler | Existing front cull |
| Skinned body or face | mesh.vert | cel.frag | 80 B, 1 sampler | Existing actor state |

- For static draws retain position/normal/UV at locations 0–2 and the common 160-byte instance pitch. Locations 3–9 carry transforms. Locations 10–12 are three optional vec4 inputs at 112/128/144, declared for window variants only. Centralise pitch/offsets. Ordinary techniques fill all three vectors with zeros. Window techniques pack local bounds min with the enabled flag in `w` (1 when bounds are valid, 0 when invalid bounds suppress the fade), local bounds max and the local inside direction. Preserve the 80-byte vertex block at slot 0 (view projection and camera). Preserve slot 1 instance offsets and retirement policy.
- Stage outputs 0–2 are world position, world normal and UV. Only the window vertex/fragment pair (`window.vert`/`window.frag`) adds fade at location 3. Keep the current SDL conventions for static vertex uniforms (set 1), fragment samplers (set 2) and fragment uniforms (set 3). Keep the first eight static fragment vectors at offsets 0 through 112 in current order. Window variants append finish at 128 with negative roughness for absent. Push exactly the contracted length from reusable storage. Bind the first albedo entry only for static cel, all four for PBR. Check compiled declarations against host counts, including single-sampler variants.
- Create all 18 static pipelines at GPU startup. Share shader modules during construction and release after last use. Release each owned pipeline exactly once on shutdown and unwind partial creation on failure. Preserve existing mesh and texture ownership. Add outputs to Sugoi.fsproj CopyShaders and rebuild affected entry points whenever shared includes change.

## Appearance rules

1. Geometry retains separate static transforms and actor skinning, morphs, bones and averaged extrusion directions. Preserve the actor outline draw before the body with 0.001 m extrusion and its own albedo cutout. Preserve zero extrusion for the body.
2. Static sampling preserves alpha mode and material cutoff. PBR samples normal including BC5 handling, metallic, roughness and emissive. Static cel takes base colour times albedo and geometric world normal, using the actor body band rule. It intentionally excludes face logic, outline, PBR maps and specular terms. Actor cel retains its 0.5 cutoff and opaque output.
3. Extract one window vertex function from static.vert into the shared include used by window.vert. Transform inside by the normal matrix. Inside or on the plane gives zero fade. Outside use the closest point on the oriented part box and smoothstep from 6 to 7 metres. Retain degenerate-axis guards. The shared fragment modifier mixes alpha toward one and, when authored and the fade is enabled, colour and roughness toward finish with the existing 0.05 floor. An imported finish with no fade leaves colour and roughness unchanged. Keep blended depth rules even at full fade.
4. Evaluate lighting once in linear space. Extract GGX and existing ambient/emission handling intact. Share the wrapped half-Lambert ramp (0.5 threshold, 0.05 softness) and colour calculation between static and actor cel. Keep the face-only ideal direction and azimuth multiplier including the vertical fallback. Apply the existing output conversion once. Keep the CPU fade reference for independent headless checks.

## Batch invariants

- Every live entry, including currently culled geometry, has consistent binding selection in registerMap, countRetained and fillEntity. Register both potential facing classes for single-sided geometry. Count and scatter use the effective transform including motion. Material alpha mode still selects the pass.
- Remove pane searches and packing decisions from EnvironmentBatch. Pass resolved vectors alongside each transparent item. Stable global back-to-front order precedes grouping. Batch only adjacent equal slots. An A/B/A sequence stays three runs. Keep countTransparentRuns and actual submission consistent.
- Bind shared frame data per block, select pipeline per group or run and bind its material resources even when the same pipeline remains bound. StaticMesh.drawInstanced binds geometry and draws. Keep opaque static → actors → blended static order in GameplayScreen.
- Invalidate registration for changed bindings. Rebuild the live registry from reused storage on membership/binding replacement to bound growth. Reset before resources expire. Geometry motion may require restaging without resolution. A camera move alone writes transparent staging only on changed order or visibility. A fixed view adds no work. No new per-frame closures, arrays, string keys or tree walks.

**Acceptance** — FR-001–002, FR-004–010, SC-001–002, SC-004–005.
