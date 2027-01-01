# Rendering Notes (SDL3 GPU + ImGui viewport)

**Status**: Reference. Reusable findings from getting the debug-draw grid and
the editor's 3D viewport working (Phase 2b, `specs/003-editor-workspace`).
These are the lessons worth remembering before building more of the render
layer; several of them are one-character mistakes that cost a long debug.

## Scope

- SDL3 GPU debug-draw line pipeline (`render/DebugDraw.fs` + `shaders/line.*`).
- The editor viewport as ImGui's passthru central dock node (grid drawn to the
  swapchain behind ImGui, showing through the central node).
- Render/copy pass ordering and the matrix/uniform conventions.

The authoritative "known-working" reference is `ocaml-game/lib/render.ml` and
`ocaml-game/lib/editor/editor.ml`; its `docs/SDL3_GPU_NOTES.md` and
`docs/IMGUI_NOTES.md` are also worth reading.

---

## 1. The passthru central node flag value (the big one)

`render/ImGui.fs` hardcodes the docking flag we pass to
`igDockSpaceOverViewport`. The value matters, and it is easy to get wrong:

| Flag | Value |
|---|---|
| `ImGuiDockNodeFlags_KeepAliveOnly` | `1 << 0` = 1 |
| `ImGuiDockNodeFlags_NoDockingOverCentralNode` | `1 << 2` = 4 |
| `ImGuiDockNodeFlags_PassthruCentralNode` | `1 << 3` = 8 |

The original code used `passthruCentralNode = 4`, which is actually
`NoDockingOverCentralNode`, **not** `PassthruCentralNode`. Symptom: the grid
rendered but was invisible — the empty central node painted an opaque
`ImGuiCol_DockingEmptyBg` over the swapchain — and the viewport area changed
colour when toggling the editor with `` ` ``.

The correct constant is `8`. This is the one value to double-check whenever the
viewport "looks like it's rendering but nothing shows through".

---

## 2. How the passthru flag actually propagates

Understanding this saves guessing next time the viewport goes opaque:

- `DockSpace(id, size, flags, …)` sets `node->SharedFlags = flags`. It asserts
  that `flags` does **not** contain `DockSpace` or `CentralNode` (those are
  managed internally as `LocalFlags`).
- `DockSpaceOverViewport(0, …, flags, …)` calls `DockSpace` internally and is
  our steady-state source of the flag — we call it **every frame**, so the F#
  constant is what wins, and it overwrites whatever the one-time shim set.
- Effective flags are `MergedFlags = SharedFlags | LocalFlags | LocalFlagsInWindows`.
  `SharedFlagsInheritMask_` is `~0`, so `SharedFlags` (including
  `PassthruCentralNode`) propagate from the root node to all children, which is
  why the empty central leaf node sees the passthru flag.
- `DockBuilderAddNode(id, DockSpace | PassthruCentralNode)` routes through
  `DockSpace`, so it too lands in `SharedFlags` (not `LocalFlags`). Passing it
  there is what makes the grid show through on frame 1, before the every-frame
  `DockSpaceOverViewport` re-applies it.

The paint decision is in `DockNodeUpdate`:

```cpp
node->LastBgColor = (node_flags & PassthruCentralNode) ? 0 : GetColorU32(DockingEmptyBg);
```

With passthru set, the empty central node paints nothing; the root node paints
`WindowBg` with a "hole" over the central node's rect, leaving the scene visible.

---

## 3. `DockBuilderAddNode` re-creates the node

`DockBuilderRemoveNode` + `DockBuilderAddNode` (the `setup_dock_layout` shim)
deletes and re-creates the dockspace node. The flags passed to
`DockBuilderAddNode` must therefore be self-sufficient: use
`ImGuiDockNodeFlags_DockSpace | ImGuiDockNodeFlags_PassthruCentralNode`.
Passing only `DockSpace` re-creates the node with `KeepAliveOnly` and loses the
passthru flag that `DockSpaceOverViewport` had set (until the next frame
re-applies it).

---

## 4. SDL3 GPU shader resource sets (SPIR-V)

SDL_gpu maps shader resources by convention, not by free choice. For SPIR-V
(verified against `SDL_gpu_vulkan.c` in SDL 3.4.12):

- Vertex shader: `set = 0` = samplers / storage textures / storage buffers
  (storage buffer *n* binds at `binding = numSamplers + numStorageTextures + n`);
  **`set = 1`** = uniform buffers.
- Fragment shader: `set = 2` = samplers / storage textures / storage buffers;
  **`set = 3`** = uniform buffers.

`SDL_PushGPUVertexUniformData(cmd, slot_index=0, …)` maps to
`set = 1, binding = 0`. The `line.vert` shader uses exactly that:

```glsl
layout(set = 1, binding = 0) uniform Uniforms { mat4 viewProj; } u;
```

A vertex-stage read-only storage buffer bound via
`SDL_BindGPUVertexStorageBuffers(pass, slot=0, …)` maps to `set = 0, binding = 0`
(assuming no samplers/storage textures), and the shader must be created with
`NumStorageBuffers = 1` or the pipeline layout won't include it.

---

## 5. Pushing uniforms (the 4 KiB cap)

- `SDL_PushGPUVertexUniformData` is **command-buffer-scoped** ("subsequent draw
  calls in this command buffer use this uniform data"). It does **not** need to
  be inside the render pass; pushing it before `BeginGPURenderPass` is fine.
- Uniform data must respect **std140** layout. A single `mat4` is just 16
  floats (64 bytes) and needs no extra padding.
- **Each pushed uniform slot is exposed to the shader with a hard 4 KiB range.**
  SDL's Vulkan backend memcpy's the full push into its ring buffer but writes
  the descriptor with `range = MAX_UBO_SECTION_SIZE` (4096). Any read past 4096
  bytes is out of range — on NVIDIA it returns zeros. Symptom we hit: a
  205×64-byte bone palette pushed as one uniform rendered bones 0–63 fine,
  while bones 64+ read as zero — vertices weighted to them collapsed to a
  point, producing degenerate spikes converging at the screen centre and
  missing geometry (hair, fingers). There is no error or warning.
- The fix for anything larger than 4 KiB is a **storage buffer**
  (`SDL_GPU_BUFFERUSAGE_GRAPHICS_STORAGE_READ` + per-frame transfer-buffer
  upload + `SDL_BindGPUVertexStorageBuffers`), which is what
  `world/ActorRender.fs` does for the bone palette.
- Uniform slots are also scarce: `MAX_UNIFORM_BUFFERS_PER_STAGE = 4` per stage,
  so splitting a big array across slots caps out quickly.

---

## 6. `SampleMask` must be 0

`GPUMultisampleState.SampleMask` is documented as "reserved for future use;
must be set to 0" for non-multisampled pipelines. Some older references (and
the ocaml spike) use `0xFF`; SDL 3.4.x asserts against that. Set it to `0u`.

---

## 7. Matrix convention (no transpose)

`.NET System.Numerics.Matrix4x4` is **row-major storage with row-vector math**
(`v * M`). Uploading the raw `M11..M44` floats to a GLSL column-major `mat4`
that does `u.viewProj * vec4(aPosition, 1.0)` is correct **without a
transpose**, because row-vector `v * M` is the transpose of column-vector
`M^T * v` — the components are identical.

Combined transform order is `view * proj` (row-vector convention: apply view,
then projection).

---

## 8. Render + copy pass sequencing

The frame records, in order on one command buffer:

1. `ImGui_ImplSDLGPU3_PrepareDrawData(draw_data, cmd)` — uploads ImGui's
   vertex/index buffers in a copy pass. Must run **before** the render pass
   that consumes it.
2. `DebugDraw.upload` — a second copy pass for the line vertices.
3. Scene render pass — `LoadOp = Clear`, draw the grid.
4. ImGui render pass — `LoadOp = Load`, `ImGui_ImplSDLGPU3_RenderDrawData`.

Notes:

- Multiple copy passes before the render passes are fine; only one pass is
  "open" at a time.
- `PrepareDrawData` → render, and `RenderDrawData` → render, are two different
  lifecycle points: prepare uploads, render emits commands *inside* the pass.
- Splitting scene (clear) from ImGui (load) is what preserves the scene under
  the ImGui overlay. A single clear+ImGui pass would wipe the grid.

---

## 9. Grid visibility must not be gated on editor state

The grid was hidden in play mode because two places tied it to `Editing`:

- `screen/GameplayScreen.fs` cleared the `DebugDraw` accumulator when
  `Editing = false`.
- `Shell.fs` gated `drawGrid` on `manager.Gameplay.Editing`.

The scene (grid) belongs to the Gameplay screen, not to the editor, so it
should draw whenever the active screen is `Gameplay`. The editor only controls
whether the docking workspace/panels are drawn on top.

---

## 10. Debug-draw vertex layout

Line vertices are 7 floats each — `position.xyz` (offset 0, `Float3`) +
`color.rgba` (offset 12, `Float4`) — 28-byte stride. The pipeline is a
`LineList` with `CullMode = None`, depth test off, and blending off.

---

## 11. Per-phase frame timing

The frame loop (`Shell.fs`) times each phase every frame and prints the averages
once a second alongside the frame time:

```
avg 22.4ms (last 16.8) | input 0.15  update 0.03  ui 7.40  imgui 0.02  acquire 0.47  record 17.15  submit 0.00 | phases 25.23 | actors 1 props 0 parts 463
```

The phases are `input` (poll + gather + ImGui NewFrame), `update`
(`ScreenManager.update`: systems, `Physics.step`, editor), `ui`
(`ScreenManager.draw` + overlay), `imgui` (`ImGui.render` + `getDrawData`),
`acquire` (command buffer + swapchain), `record` (draw-data prep, uploads, scene
pass, ImGui pass) and `submit`. `phases` is their sum, so the gap to `avg` is idle
sleep (headroom); the entity counts expose scene growth. The cost is one clock read
per phase, so it can be left on. Note that `avg` is averaged over the window while
`last` is the final frame — compare `avg` to `phases`, not `last`.

---

## 12. The game's 2D layer (spec 038)

`render/Ui.fs` is the game's own screen-space 2D layer — Dear ImGui is the editor's toolkit,
not a game's. It is one blended, depth-less pipeline drawn at the tail of the existing scene
pass, one grow-only indexed quad batch in reused arrays, and text through **SDL_ttf's GPU text
engine**.

- **The blend state is the one new pipeline state.** `SDL_GPUColorTargetBlendState` enables
  blending through a *property* (`EnableBlend`), not a field — its C fields begin at the six
  blend factors/ops. Setting only the factors leaves blending off, and the panel would not
  composite over the scene.
- **Text geometry is a pointer-linked list into SDL_ttf's memory.** `TTF_GetGPUTextDrawData`
  returns a `TTF_GPUAtlasDrawSequence*` whose `xy`/`uv`/`indices` point into the library. It is
  walked **once per line change** and copied into the layer's own arrays; walking it per frame
  would marshal and allocate (SC-007), so a line's geometry is cached until its text or wrap
  width changes.
- **Its coordinates use SDL_gpu's convention: y upwards.** Both the vertex and the texture
  coordinates point up, so the view flips y (`rect.Y - y`) when copying glyphs into a
  top-left-origin batch, passing the uv through unchanged.
- **The ortho matrix maps pixels to clip space.** Same convention as `DebugDraw`: the raw .NET
  row-major `Matrix4x4` floats are already the column-major GLSL layout for
  `u.ortho * vec4(pos, 0, 1)` (see §7). The origin is the top-left corner, y downwards, and a
  resize re-pushes the matrix.
- **A small pool of text slots.** One slot per kind of string the layer draws: a dialogue's name
  plate, its line, and the interact prompt (spec 039) — three. A frame re-measures none of them, so a
  stable string is laid out once and never rebuilt per frame.
- **The font and its atlas are loaded once.** The atlas is sampled through the layer's own
  clamp-to-edge, linear sampler (the private `Ui.createSampler` — a different sampler from
  `Texture`'s, which addresses by repeat); the portraits are ordinary `Texture`s from the asset
  loader.
- **The font's size follows the viewport.** The font is opened once, but `beginBatch` re-derives its
  pixel size from the viewport height each frame (`TTF_SetFontSize`); a change re-rasterises the
  glyphs and drops each text slot's cached geometry — including the stale atlas handles in its runs —
  so the text scales with the panel and survives a resize.
- **A slot's geometry is read back directly.** `setLine` caches a slot's glyph geometry; the caller
  reads it as a field (`ui.TextGeoms.[slot]`). A one-line accessor for that added no clarity and was
  removed.
- **The layer owns its GPU resources and frees them.** The pipeline, both shaders, the vertex/index
  buffers and their transfer buffers, the glyph sampler and the 1×1 white placeholder are created in
  `Ui.create` and released in `Ui.release`. Textures it did not create (the portraits) are freed by
  their owner through `Texture.release`.
- **The layer is silent and stateless.** A line it cannot draw — its portrait does not resolve, or it
  is taller than the viewport — is simply left undrawn: `draw` returns without emitting anything and
  keeps no mutable state of its own. Explaining *why* is the editor's job, not the render layer's (the
  Dialogue panel asks `DialogueRender.missReason`), so nothing is logged per frame from the draw path.
- **Its second consumer is the interact prompt (spec 039).** `world/PromptRender.fs` draws a trigger's
  prompt as one centred line near the bottom of the screen while the player is inside it, with a
  shadow under the text for contrast. It measures through the third text slot, and the shadow and the
  text share the atlas texture and sampler, so the pair is a single draw run. A dialogue line takes the
  screen over the prompt, so the two never compete for the bottom strip.

## 13. Cel-shaded actors (spec 040)

Actors are cel-shaded by `shaders/cel.frag`, which **replaced** the PBR `shaders/mesh.frag`. The
skinned mesh pipeline is actor-only (environments and props draw through the separate instanced
`static.*` path), so retargeting its fragment stage is what gives actors the two-tone look while the
environment stays PBR. The pipeline is `Gpu.CelPipeline`; `shaders/mesh.vert` (skinning + morphs) is
unchanged, so the vertex path and the pose are untouched.

- **Two flat bands, additive colour.** The wrapped half-Lambert `dot(N,L)*0.5+0.5` is stepped by
  `smoothstep(0.45, 0.55, …)`, and the bands are composed `albedo * (ambient + sunColour * band)` —
  the same `direct + ambient` shape the environment uses, so a lit actor matches the lit environment
  beside it. The ramp threshold/softness and the alpha cutoff are shader constants (FR-012).
- **The `Face` mesh is lit by an idealized front light.** The actor's IQM meshes named `Face`
  (`Mesh.Submesh.IsFace`, set once at load from the mesh name the parser already reads) take their
  band direction from a fixed light in front of the actor — `ActorRender.faceLightDir`, the actor's
  horizontal facing (local `+Z` under the model matrix, flattened and normalized) plus the reference's
  `0.25` elevation — instead of the scene sun, so the face keeps constant banding as the actor turns.
  Only the band *direction* is idealized; the colours still come from the scene.
- **The face switches as it turns away from the sun (spec 085).** A face that kept full brightness with
  the sun behind it read as flatly lit, so the shader switches the face's band on the sun's azimuth:
  with `toward` the azimuthal dot of the face's heading and the sun's horizontal direction, it
  multiplies `band` by `smoothstep(-FACE_FADE_SOFTNESS, FACE_FADE_SOFTNESS, toward)` (`0.05` half-width).
  Facing the sun the lit band is untouched; facing away it drops to the shadow band's ambient-only
  brightness, so the whole face sits in shade — a two-tone switch at the 90° crossing, like the band
  ramp, not a slow gradient. Both headings are compared with `Y` dropped (a zenith sun, or a face
  pointing straight up/down, has no azimuth and keeps the full front light). The band *boundary* stays
  fixed relative to the face throughout.
- **One sampler, a lean 80-byte uniform.** Cel reads only the albedo map (`set = 2, binding = 0`);
  its fragment uniform (`set = 3, binding = 0`) is base colour, light dir/colour/ambient and the face
  vector — no normal/metallic-roughness/emissive factors and no camera position. Alpha is a test
  (discard), not a blend: the shared opaque-white placeholder means a factor-only material never
  discards, while hair/eye cutout texels do.
- **No per-frame allocation.** `IsFace` is a struct field; the uniform byte array is reused.
- **Deferred (not this spec):** shadow receiving (needs `render/Shadow.fs`), outlines, rim light,
  specular/matcap, ramp textures and per-actor parameters — the reference's later phases.

## 14. The actor outline (spec 041)

Actors are outlined by a second pass over the same posed mesh — the **inverted hull**. `shaders/mesh.vert`
is shared by both pipelines and extrudes the hull in world space; `shaders/outline.frag` draws it flat in
a dark colour through a **front-cull** pipeline (`Gpu.OutlinePipeline`), and the depth buffer hides
everything except the ring past the silhouette. The cel surface (spec 040) is unchanged and drawn over
it.

- **The extrusion direction is a position-welded average.** The hull is pushed along `Iqm.smoothNormals`
  (each vertex's normal averaged across coincident vertices), not the authored normal — the model is
  ~79% hard-edged (the hair ~100%), so the authored per-face normal would tear the outline open at every
  crease. This is the feature's whole point.
- **Fixed world-space width.** The hull is offset in world space along its smoothed normal by one
  constant world distance (`uOutline.x`), so the line shrinks with distance exactly as the actor does — a
  physical ink ribbon, thickest when the actor is closest, with no on-screen cap and no distance fade
  (FR-008). The cel surface pushes width 0 and is inert to it.
- **One vertex shader.** Both passes share `mesh.vert` (extended with `location = 5 aSmoothNormal` and
  the vertex uniform slot 2 `OutlineParams`), so the skinned/morphed pose is computed once.
- **Masked by the cutout.** `outline.frag` samples the material's albedo and discards below the cutoff,
  so the alpha-cutout hair/eye cards are not boxed.
- **The mesh is clockwise-wound.** Akane's IQM triangles are wound clockwise about their outward normals (verified from the asset), so the actor pipelines declare `FrontFace = Clockwise`; the outline's front-face cull then removes the camera-facing hull and keeps the far side. (This is why the cel surface never noticed: it does not cull.)
- **Depth-biased.** The outline pipeline enables depth bias so the hull cannot bleed through thin or
  concave geometry.
- **Deferred (not this spec):** interior crease lines (would need a normal G-buffer), shadows, rim,
  specular/matcap, per-actor parameters.

## 15. The multisampled scene pass (spec 042)

The 3D scene is drawn with **4× MSAA** and resolved into the swapchain. Before this, every pipeline and
render target was `SampleCount1` and the scene rendered straight into the acquired swapchain texture, so
every edge — the actor outline (spec 041) above all — was stair-stepped.

- **Two multisampled targets, one resolve.** `Gpu.MsaaTexture` (colour, in the swapchain format) and the
depth texture (`D32Float`) are both 4× (`Gpu.SampleCount`); the scene renders into them and the acquired
swapchain is the colour target's **resolve destination** (`GPUColorTargetInfo.ResolveTexture`). SDL_gpu
has no multisampled swapchain, so the offscreen target + resolve is the only way. Depth is never
resolved — SDL_gpu's depth-stencil target carries no resolve, and nothing samples depth after the pass.
- **The store op performs the resolve.** Setting `ResolveTexture` alone does nothing: the multisampled
colour target's `StoreOp` must be `SDL.GPUStoreOp.Resolve`, or the swapchain is never written and the
frame is black. `Resolve` writes the resolved colour and discards the multisample contents.
- **Every scene-pass pipeline shares the count.** A pass is only valid when its targets and every
  pipeline drawing into it agree, so the cel, outline and static pipelines (`render/Gpu.fs`), the
debug-line pipeline (`render/DebugDraw.fs`) and the 2D-layer pipeline (`render/Ui.fs`) all set
`MultisampleState.SampleCount`. They all draw in the one pass (`screen/GameplayScreen.fs`); the overlay
does not.
- **The overlay is composited after the resolve.** ImGui draws in its own pass that loads the resolved
swapchain, so its text stays crisp and is not re-sampled.
- **Fail loudly.** `SDL.GPUTextureSupportsSampleCount` is checked for both formats at init, and a null
target handle is a failure; there is no silent single-sample fallback (FR-009).
- **No per-frame allocation.** Both targets are created once and recreated only when the render extent
changes (`Gpu.ensureSceneTargets`, the depth texture's old ensure path); the frame's reused arrays are
unchanged.
- **Fixed 4×.** The sample count is a constant (`Gpu.SampleCount`); there is no authoring surface
(FR-010).
- **Deferred (not this spec):** FXAA/TAA and variable sample counts.

## 16. Alpha transparency for static materials (spec 116)

Static environment/prop materials support three runtime opacity modes: opaque, hard
cutout (`Mask`) and alpha-blended (`Blend`). The glTF parser reads `alphaMode`
(default `OPAQUE`; unknown values fail loudly) and `alphaCutoff` (default `0.5`).
`Texture.effectiveAlphaMode` classifies a material from its declared mode, clamped
base-colour alpha and the albedo texture's `AlphaClass`: an exactly opaque `BLEND`
material stays opaque (and writes depth), a binary-alpha texture with full factor alpha
becomes a cutout, and near-opaque partial alpha (for example `glass02`) blends at its
authored alpha. `TextureCompression` stores the alpha class on `PreparedTexture` and in
the derived-cache header (format v3, byte 10; old v2 entries miss and clean up).

The static fragment shader (`shaders/static.frag`) samples the albedo as `vec4`,
computes `alpha = texel.a * uBaseColor.a`, discards below `uFactors.z` (cutoff) in
`Mask` mode, and outputs `uFactors.w`-selected alpha (`2 = Blend`, otherwise 1.0).
`StaticMesh.drawInstanced` packs `uFactors = (metallic, roughness, cutoff, mode)` in the
existing 128-byte uniform (no layout growth).

`Gpu.StaticBlendPipeline` shares the static vertex/fragment shaders and vertex layout but
disables depth writes and enables source-over blending (`SrcAlpha` / `OneMinusSrcAlpha` /
`Add`, same as the 2D layer); depth testing remains `LessOrEqual` against opaque depth.
Opaque and mask materials keep `Gpu.StaticPipeline` and depth writes.

`EnvironmentBatch` splits blended submeshes into a separate grow-only instance buffer and
`TransparentInstance` list (pre-sized from the content-dirty full-scene registration pass).
Blended instances are sorted back-to-front by squared distance from the camera to the
submesh's world-space bounds centre using an in-place stable insertion sort; a clean
camera move re-sorts and rewrites only transparent staging when the order changes, leaving
opaque staging/buffers untouched. `renderTransparent` draws consecutive same-slot runs
through `StaticMesh.drawInstanced` after opaque static geometry and actors, before editor
markers and the 2D UI. `DrawCalls`/`SubmittedTriangles` include transparent runs and
triangles. Per-instance bounds-centre ordering is an approximation for intersecting/large
surfaces; refraction/transmission and OIT are out of scope.

## 17. Larger morph libraries (spec 107)

Actors now support 0–128 logical controls. The vertex shader (`shaders/mesh.vert`) reads
a sparse per-vertex layout in storage set 0 binding 1: V+1 offsets counting entries
relative to B, padded to `B = 4 * ceil((V+1)/4)` words, then 8-word records (control
index, three position float bits, three normal float bits, zero padding) at `B + 8i`.
A record is stored only for a nonzero vertex/control pair; normal-only and subnormal
changes are retained, and exact-zero pairs are omitted. The packed bytes scale with
vertex count plus affected pairs rather than vertex count times control count, and the
shared buffer is uploaded once per asset and reused by every instance.

Vertex uniform slot 1 is now 528 bytes: 128 float weight lanes in 32 `vec4` groups
(512 bytes) followed by `uvec4 metadata` at byte 512 — count, activity (any final
weight positive), entry base B in words and zero. Unused lanes are cleared every draw;
a dummy binding clears all metadata. When activity is zero the shader skips every
storage read and the vertex remains its undeformed base, so actors with no morphs or
all-zero weights follow the same no-morph path while retaining the existing binding
count. Both the cel and outline draws push the same payload and accumulate position,
authored normal and smooth normal before skinning.

Rebuild `shaders/mesh.vert.spv` with `glslc` after editing `shaders/mesh.vert`;
`Sugoi.fsproj` copies the compiled binary. The packed asset base B is carried on
`ActorMorphs.EntryBase`; the morph library is read from the IQM's `SUGM` extension
(spec 109), and loader diagnostics include the asset id, model path and offending
payload field or cause.

## 18. Per-material backface culling (spec 119)

Static glTF materials now honour `doubleSided`: omitted, `false` and the default unassigned material are
single-sided; `true` draws both sides. A non-boolean value fails the asset load with the glTF path,
material index/name and raw value. The flag travels on `Texture.Material` and is independent of alpha
mode.

The static pipeline factory builds six variants from the shared static shaders: opaque and blended each
get no-cull (double-sided), back-cull (normal single-sided placement) and front-cull (mirrored
single-sided placement). `Gpu.StaticPipelines : StaticPipelineSet` owns them and releases all six on
destroy. `FrontFace` remains `CounterClockwise`; the front-panel quickstart check is the single-place
verification if a backend winding convention disagrees.

`EnvironmentBatch` classifies each placed instance with the determinant of its final world matrix
(`model * OrientationMatrix * layerPlacement`): negative determinant is mirrored, after which a
mirrored parent and mirrored child cancel naturally and determinant `0` is treated as collapsed/normal,
producing no fragments and never changing another instance's class. Single-sided submeshes are grouped
by `(vertex buffer, mirrored)` in `DrawGroup`/`Lookup`; double-sided materials stay in one unmirrored
group. Instancing, frustum filtering, transparent ordering, draw-call counts and steady-state
zero-allocation behaviour are preserved. `render` and `renderTransparent` select the pipeline per group
or sorted run and bind only when it changes.

`SubmittedTriangles` remains the literal count of triangles submitted for retained instances,
including single-sided materials. Back-face rejection is proven separately by a controlled view (a
single-sided panel from behind contributes zero visible samples while a double-sided control remains)
and matched frame-time comparisons; a material flag or audit triangle count alone is not evidence of
savings.

## 19. Distance-based window glass fade (spec 120; pane path retired by spec 123)

Spec 120 introduced `LayerSettings.Panes : SelectedPane array` and pane-specific scans in
`EnvironmentBatch` plus fade packing in `static.vert`/`static.frag`. That pane-specific authoring,
lookup, packing and shader path is **retired** by spec 123 (§21): there is no `Panes` or `SelectedPane`
field, old project formats are rejected, and the batch no longer searches for panes. The fade *rule*
itself is preserved as the `Window` program (spec 132; with `Overrides.Inside` per assignment): directional inside plane, closest point on the
oriented part bounds, smoothstep from 6 m to 7 m, blended-alpha-only eligibility and optional finish.
`EnvironmentLayer.paneFadeFactor`/`effectiveOpacity` remain the pure CPU reference used by headless
tests.

## 20. Part-authored motion (spec 122)

Environment parts carry an optional authored definition (`Slide` offset or `Swing` axis/degrees)
on `EnvironmentLayer.PartMotions`. Play-time motion is zone-owned: a compact `ActiveMotions`
array holds only moving parts, and `Zone.advancePartMotions` walks that array each tick.
`Prop.Runtime` / `Entity.effectiveTransform` supply the live pose to rendering, physics and
picking, so static parts keep their authored transform with no per-frame motion work.

While a part moves its Jolt body is a sensor; completion restores solid collision at the
target pose. Translation and rotation keep the existing body identity (rebuilds are decided
from the authored part and layer scales, not from decomposed world-transform equality).

Steady-state motion updates allocate nothing: headless tests assert 0 managed bytes for
both an idle part-motion zone tick and an in-flight motion tick, and that advance cost
scales with the active motion count rather than the layer's part count. A headless
measurement on a Midori-sized 1,533-part layer (Debug build, 10,000 ticks) cost about
0.002 ms per tick with one active door and 0.003–0.006 ms per tick with two active doors
(idle below 0.001 ms per tick); the costs are the same order of magnitude and negligible
against a 60 fps frame budget.

As agreed in research D12, every runtime pose write still calls
`EnvironmentBatch.markDirty` and accepts the existing full environment refresh; no
incremental batch path was added. A live Release measurement of Midori School
(2,955 parts, 12 authored doors, manual door traversal) stayed at the 60 fps
vsync cap (avg 16.85 ms/frame, last 16.76–16.94 ms) with update 0.25–0.40 ms,
record 1.8–4.2 ms and phases 2.5–5.1 ms; the full-batch refresh stays within the
frame budget, so incremental batch work remains deferred.

## 21. Surface expressions, lighting and per-submesh techniques (spec 123; model superseded by spec 132)

Surfaces are authored as a program (`Standard`, `Window`, `Grass`, `AnimeActor`; `core/Surface.fs` —
spec 123 introduced the expression/lighting composition and spec 132 replaced it with these four
programs, see "Simplified shader programs" below), attached to a standalone prop, an environment
layer, its parts and their material slots as whole or per-material-slot assignments. Resolved
per-submesh techniques replace pane scans:
`world/SurfaceResolver.fs` computes one placement-owned `EnvironmentRender.Slice` per renderer, and
`EnvironmentBatch` keys its draw registry by `(vertex buffer, technique, mirrored)` and groups only
adjacent equal slots in the stable back-to-front transparent order. A/B/A transparent runs stay three
runs; each item carries generic `SurfaceInstanceData` (`Data0..Data2`), and the bind path still binds
the run's material resources even when the pipeline did not change. `world/SurfaceResolver.fs` is the
only place that defines what those vectors mean (the window modifier writes local bounds and inside
direction); the batcher only passes them through. Clearing layer attachments resets the batch registry
and lookup, so replacing an editable layer's source cannot retain stale draw groups when a new mesh
reuses a previous vertex-buffer handle. Ambiguous authored part keys never bind to a part.
`EnvironmentLayer.buildPartLookup` builds the live part-identity and assignment lookups once per
layer attach pass or membership change, so resolving every part stays linear and no per-part
whole-layer scan occurs. `SurfaceBinding` owns static/actor technique →
pipeline selection and the 128/144-byte fragment upload plus per-technique sampler count;
`StaticMesh.drawInstanced` binds geometry and draws. Actors keep their separate skinned submission
but select `ActorCel`/`ActorOutline` from their resolved actor appearance through the same
technique vocabulary and `SurfaceBinding.actorPipeline`.

Shared GLSL lives in `shaders/common/`: `cel.glsl` (one body ramp and light-colour rule, shared by
the actor `cel.frag`), `static-material.glsl` (sampling, alpha mode/cutoff and albedo helpers),
`pbr.glsl` (GGX and ambient/emission), and `window.glsl` (the oriented vertex fade and the fragment
alpha/finish mix). Entry points are `static.vert`, `static.frag`, `texture.vert`, `texture-pbr.frag`,
`layered.vert`, `layered-pbr.frag`, `window.vert`, `window.frag`, `grass.vert`, `grass-pbr.frag`,
`mesh.vert`, `cel.frag` and `outline.frag`; spec 132 deletes the static cel entry points
(`static-cel.frag`, `window-cel.frag`, `texture-cel.frag`, `layered-cel.frag`) with their binaries,
and the grass cel variant (`grass-cel.frag`). Ordinary static fragment uniforms are 128 bytes with 4
samplers; window variants append the finish vector at byte 128 (144 bytes total, negative roughness
means no finish) and declare the fade varying at location 3. `cel.frag` keeps its 80-byte actor
uniform and separate `outline.frag`.

`Gpu.StaticPipelineSet` keeps **15** static pipelines (spec 132's retained set): five program/blend
combinations × three cull modes (none, back, front). The cel opaque/blend/window, texture cel and
layered cel sets are deleted.

| Pipeline | Vertex | Fragment | Fragment uniform | Samplers | Cull variants |
|---|---|---|---|---|---|
| `PbrOpaque` (PBR opaque/mask, and `StaticDiagnostic`) | static.vert | static.frag | 128 B | 4 | 3 |
| `PbrBlend` (PBR blend) | static.vert | static.frag | 128 B | 4 | 3 |
| `PbrWindow` (PBR window) | window.vert | window.frag | 144 B | 4 | 3 |
| `TexturePbrOpaque` (project-texture base) | texture.vert | texture-pbr.frag | 128 B | 5 | 3 |
| `LayeredPbrOpaque` (layered ground, Grass) | layered.vert | layered-pbr.frag | 320 B | 11 | 3 |

The static instance record stays 160 bytes: six transform rows at locations 3–9, then locations 10–12
at offsets 112/128/144 for the three generic vectors. `Gpu.InstanceLayout { ExtraVectors }` describes
how many vectors a pipeline declares: ordinary static pipelines declare none; window pipelines
declare three. The window resolver fills `(local bounds min xyz, enabled flag w)`,
`(local bounds max xyz, 0)` and `(local inside xyz, 0)`; ordinary techniques write zeros. Invalid
bounds keep the window technique but clear the flag so fade stays off. The vertex uniform remains 80
bytes (`viewProj` + `cameraPos`). A fixed view rebuilds/uploads nothing; camera-only motion changes no
fade vectors and triggers no instance uploads or managed allocations.

Rebuild all affected SPIR-V entry points with the shared-include path (a missing include fails the
compile):

```bash
export DOTNET_ROLL_FORWARD=Major
for shader in static.vert static.frag texture.vert texture-pbr.frag layered.vert layered-pbr.frag window.vert window.frag grass.vert grass-pbr.frag mesh.vert cel.frag outline.frag
do
  glslc -O -Ishaders "shaders/$shader" -o "shaders/$shader.spv"
done
```

`Sugoi.fsproj` `CopyShaders` copies all of these outputs (the cel static and grass cel outputs are no
longer built). Compiled SPIR-V uses `glslc -O` so functions are inlined (notably `grass.vert`, whose
bitmask sampling and binding evaluation would otherwise keep function calls and copy the 24-entry
sample array at every binding site). Change a file under `shaders/common/`
and every entry point that includes it must be recompiled. Shader failure unwinds partial pipeline
creation and shutdown releases each of the retained pipelines and their modules once.

## 22. Project shader library and diagnostic presentation (spec 124)

Authored assignments now reference reusable project definitions (`core/ShaderLibrary.fs`): a
`ShaderAssignment` carries an optional definition name plus optional inside-direction override.
Resolution walks slot → part → layer (or slot → whole for standalone props), letting the nearest
scope select a definition and taking overrides from the nearest scope up to that selection, so an
explicit child selection stops inheriting its parent's parameters. Resolution happens in
`world/SurfaceResolver.fs` using the current `ShaderLibrary`; a part or slot without a selection is
valid inheritance, while an unselected layer/standalone prop or unknown definition resolves to
`StaticDiagnostic` per submesh. `StaticDiagnostic` maps to the PBR static pipeline (`PbrOpaque`) with a
fixed conspicuous magenta material (`Surface.diagnosticBaseColor`) and four samplers (spec 132), and
never falls back to the resolved definition's material. Actors and valid window/inheritance paths keep
their existing pipelines and binaries.

Layer-scope eligibility inspects the inheriting submesh scope (mixed layer eligible when at least
one inheriting submesh is `Gltf.Blend`; opaque/masked submeshes omit the fade and render as ordinary
static geometry; independent child selections are excluded; an entirely opaque known scope rejects
the fade). The `ShaderLibrary.requiredPrograms` projection and its cel/window technique enumeration
are deleted by spec 132: `Surface.Technique` is the single technique list and no runtime shader
compilation is added.

## 23. Actor shader presentation (spec 125)

Actors reference named `AnimeActor` project definitions (spec 132) rather than an implicit
composition. `ActorRender.applyShader`
resolves an `ActorShaderReference` into `ActorAppearance` (`FaceLighting`, `Outlines`, `Diagnostic`)
once on spawn, occupy, assignment, shared-edit refresh or reload; the draw path never re-resolves
the library or rebuilds animation, pose, morph, physics or buffer state. The only actor definition is
`AnimeActor`, which always carries face-region lighting and the outline pass; there is no
`ActorSettings` group and no toggle (both flags are reported by
`ActorRender.faceLightingEnabled`/`outlineEnabled`, always on for an `AnimeActor` actor).

`FaceLighting` is passed to `Mesh.draw` as the face-treatment flag; `Outlines` gates the outline
draw, so an `AnimeActor` actor submits two passes and the
skinned diagnostic appearance submits one. An unassigned or unresolved actor uses the fixed
magenta `DiagnosticMaterial` built at asset load (`Surface.diagnosticBaseColor`) on the existing actor cel
pipeline with scene-independent fixed lighting (`ActorRender.drawLightFor`: zero directional colour, one
ambient) so dark scenes cannot hide it; diagnostics draw no outline. Static cel surfaces no longer
exist. No new SPIR-V binaries or runtime compilation are added. `project.manifest` format 14 persists
the optional `DefaultActorShader` and optional actor `Shader` reference, both naming `AnimeActor`
definitions only.

## Painted layered surfaces (spec 127)

Layered static surfaces use `shaders/layered.vert` with `layered-pbr.frag` and
`common/layered-material.glsl`. The four paint layer sources are bound as four-slice `TextureType2DArray`s
(one per role) rather than separate samplers, keeping the fragment stage at 11 samplers below
SDL's 16-sampler limit. Each array selects one GPU format for all four slices from the role matrix (sRGB
for albedo/emissive, linear for normal/roughness/metallic; mixed normal eligibility falls back to shared
RGBA8 linear) and is cached by source resources, role, dimensions and format. Base material normal decoding
comes from the base 2D material (imported or project) independently of the layer-array format; imported
base normals reuse the exact `static-material.glsl` tangent frame, while project base/layers use
the signed-determinant `texture-material.glsl` frame. Paint maps are mesh-local splat maps uploaded as
RGBA8 linear no-mip textures and, since spec 132, bound as one `sampler2DArray` layer per consumed map;
cancellation restores the pre-stroke map and the next displayed frame restores or releases the GPU
binding.

## Generalised painted shader parameters (spec 128)

Layered PBR definitions carry optional roughness/metallic scalar bindings (Constant or Painted through
a declared channel with explicit/OriginalMaterial zero endpoints) and per-channel Blend/Independent roles
stored on the paint map/reference metadata. The paint uniform block grows from 272 to 320 bytes: offsets
0–271 are unchanged and `uChannelRole`, `uRoughBinding`, `uMetalBinding` occupy offsets 272/288/304. The
fragment shaders sample raw channel coverage, use only enabled Blend texture channels for base/texture
mixing, and evaluate scalar bindings after texture blending and before lighting. Sampler counts stay 11.
A layered PBR definition with any active parameter binding resolves to
`StaticLayeredPbr` even with no paint map, binding a shared zero-coverage splat sampler under an empty
paint key and neutral 1×1 layer arrays; the base-technique shortcut remains only when no active binding.
`PaintRequirements` emits empty-key pairs for map-less parameterized targets and fingerprints
all active environment-part slices regardless of paint entries. Paint store refreshes are transactional:
preflight stages missing/stale resident paint textures (including restored cancelled drafts), verifies
every required binding, and rolls back on failure. `project.manifest` formats 11–13 persisted declarations,
bindings and per-paint-reference retained roles; format 14 (spec 132) replaces them with the program DTOs.

## Known follow-ups

- Two benign build warnings in `Shell.fs` (`FS0009`/`FS0051`) from the
  `NativePtr.toNativeInt (&&ev)` event dispatch; they can be silenced with
  `#nowarn` if desired.
- The frame loop still uses both `mailbox` present mode and a software 60 fps
  cap. `ocaml-game` (D-018) concluded the two clocks drift and removed the
  software cap in favour of the vblank wait alone; worth re-checking here.
- **Scene draw cost scales with glTF node count.** The ArtRoom loads as 463
  environment parts (521 submesh draws), each drawn with its own full state
  block. Measured via the per-phase log: `record` ~20 ms/frame with the parts
  loaded versus ~0.5 ms with none, while `acquire` stays ~0.1 ms — so the frame
  is **CPU-bound on draw submission**, not GPU-bound. Frustum culling and bind
  de-duplication were tried and measured to have **no effect**, and were reverted;
  the first fix is instancing (521 → 191 draws). Frustum culling was later
  reinstated deliberately by `specs/113-camera-frustum-culling` with editor
  diagnostics. Full investigation,
  measurements, external evidence and the implementation plan live in
  `docs/RENDER_PERFORMANCE.md`.


## Procedural grass (spec 129)

A `Grass` program (spec 132; a layered PBR surface carrying an authored grass effect) provides grass; zone
wind lives in staging (`Wind`). Grass is a separate opaque double-sided depth-tested/depth-written
pass drawn after opaque environment/props and actors, before transparent geometry.

- **Patch lattice**: `core/Grass.fs` clips each submesh's local triangles to an 8 m placement-relative
  local XYZ grid (cell extents `8 / scaleAxis`, half-open `[min, max)` ownership so boundary-coplanar
  pieces belong to one cell) before allocating the fixed `worldArea * 400` candidate lattice with
  deterministic fractional carry, so candidate identity/priorities are density-independent and
  increasing density always keeps existing roots (FR-005). A per-source capacity rung selects the
  monotonic root subset (`priority <= capacity / 400`) while selection thresholds remain
  `density / 400` in the CPU prefix and vertex shader; density edits never rebuild the directory
  and crossing a rung extends patches progressively without evicting the old ones first. A
  descriptor split across patches merges its bounds into every receiving patch. CPU root records
  are discarded after upload; only the count and compact priority lookup remain resident. Phase priority is `frac((j + U_triangle)/n)` from a stable triangle hash cached per clipped triangle with a
  separate spatial sample; roots sorted ascending retain a compact floor-rounded `uint16`
  `PriorityLookup` with an inclusive threshold bucket (`prefixCountForThreshold`) and exact
  vertex-shader rejection.
- **Residency/budgets**: `world/GrassBatch.fs` keeps per-placement/submesh directories bounded by
  16 MiB (permanent `LimitExceeded`/`AllocationFailed` vs temporary `BudgetBlocked` auto-retry),
  retains `ClippedTriangles` for lazy generation and post-eviction regeneration, and admits a
  ranked desired resident set within 128 MiB zone / 256 MiB global budgets with deterministic
  eviction, stationary zero-churn, background caps (2 patches / 32,768 roots) and interactive caps
  (32 / 1,048,576) for brush regions and shared-edit activation; interactive activation stays
  pending until its affected patches are generated or no longer desired, and includes density
  binding changes such as switching painted channels. Configured disabled grass sources remain
  tracked as inactive and newly added/enabled grass recorded during shader-library surface refresh
  is activated explicitly, so editor enablement enters the interactive tier. Density edits within a
  lattice rung reuse the directory/roots; crossing a rung grows it and progressively replaces
  resident patches while old ones remain visible. CPU root records are discarded after upload,
  retaining only the root count and compact priority lookup. Translation/rigid rotation reuse
  local directories/roots with tolerance-compared scale (rotation rounding does not trigger
  rebuilds); scale/geometry changes regenerate deterministically; `Ground` edits and
  enable/disable are in the
  source hash and update the resident technique/pipeline selection. Sources disappearing (grass
  disabled/hidden/unloaded) are marked inactive so re-enabling them regains interactive priority.
  Directory construction accounts all retained metadata separately for CPU and GPU storage
  (112 B GPU + 72 B CPU clipped descriptor + 8 B hash, patch descriptors and segments) and
  aborts with `LimitExceeded` as soon as the 16 MiB cap is crossed or the final retained size
  exceeds it; nothing partial is retained, and budget-blocked/failed directories drop their
  CPU geometry and keep only the failure reason and required byte count. Cached triangle hashes
  and per-capacity patch root counts keep camera-motion residency planning allocation-free.
  Admission reserves existing resident buffer bytes until shrinking replacements are installed,
  prioritises memory-releasing replacements first, and reports directory/allocation failures
  once through the process diagnostics tally.
- **GPU/pipelines**: `render/Grass.fs` plus `Gpu.GrassPipelineSet` (`GrassPbr` 11 samplers; `GrassCel`,
  7 samplers, is deleted by spec 132) bind a shared 3-segment blade template (slot 0), 16-byte root records (slot 1, instance rate),
  a descriptor storage buffer (vertex storage slot 0), the paint splat (vertex sampler 0, a
  `sampler2DArray` since spec 132) and the
  existing layered material binding/samplers. `shaders/grass.vert`, `grass-pbr.frag`
  and `common/grass.glsl` evaluate bindings, slope/distance selection, tapered curved blades, zone
  wind gusts, LOD width compensation/far fade and root/tip stylised shading; `layered-material.glsl`
  gains `layeredGroundAlbedo` without changing ground output. Placement-relative clump variation
  and the smaller wind movement use deterministic value-noise fBm (rotated lattice octaves) rather
  than regular sine fields; colour variation uses a separate noise field/frequency so it is only
  partially correlated with blade orientation; the broad travelling gust is a coherent wave whose
  phase is warped by slow fBm so its crests bend and break up instead of forming parallel bands,
  while it still travels along the wind direction at the authored speed. Fragment uniform blocks are declared
  in binding order (`LayeredMaterialUniform` binding 0 before `GrassFragment` binding 1) to match
  SDL_gpu's uniform slot numbering; imported-base grass takes its base colour/factors from the
  submesh material exactly like the ground batch so the sampled ground albedo is non-zero.
- **Directional lighting (spec 130)**: `shaders/common/grass.glsl`, `grass.vert` and `grass-pbr.frag`
  derive a geometry-coherent per-blade lighting normal (`vShadeNormal`,
  location 1) from the same placement-relative clump/rest/curvature orientation the geometry uses
  (mean identity `clumpYaw = variation * (0.25 + 0.5 * clump) * 2π`, clump tilt/forward, curvature
  and clump lean) plus a world-space wind-bend term (`bend / bladeHeight`) and a subtle per-blade
  perturbation. `SlopeBias = 3.0` scales the supporting normal by
  `1 + SlopeBias * |worldNormal.xz|` (1 on level ground) so opposing slopes stay readable at
  maximum curvature. `GrassShading` defaults in `core/Grass.fs` are RootShadeSparse 0.78,
  RootShadeDense 0.40, TipLighten 1.18, Transmission 0.55, LeafGain 1.60, PerBladeLean 0.10,
  CurvatureLean 0.45, ClumpLean 0.45,
  DiffuseFloor 0.15 and SlopeBias 3.00, validated with a module-init fail-fast guard (the three cel
  band fields `BandLow`/`BandHigh`/`BandSoftness` are removed by spec 132). Root shading
  uses `vDensity` (evaluated authored/painted density / 400) so density, not height or
  distance, drives darker roots; PBR uses `DiffuseFloor + (1 - DiffuseFloor) * ndl`; tip-weighted warm transmission
  `Transmission * toward² * t² * (2 - ndl)` is the only view-dependent term (stronger backlit at
  low sun). The PBR sun term (diffuse plus warm transmission) is divided by π like the layered PBR
  ground's `pbrLighting`, so blades at nominal shading are as bright as the ground they grow from
  instead of ~3× brighter. The bundled `project.manifest` authors gentler contrast than the defaults (roots
  0.78–0.90, tips 1.06, clump brightness 1.0 ± 0.0375, transmission 0.40) so the meadow blends into
  its floor. `render/Grass.fs` pushed a 400-byte vertex uniform and an
  80-byte fragment uniform (`shading`, `banding`); spec 131 grew those to 416 and 96 bytes, and spec 132
  replaces them with the 624-byte vertex and 64-byte fragment uniforms described in "Simplified shader
  programs" below. Reference math (`lightingVector`,
  `lightingNormal`, `pbrDiffuse`, `transmission`, `rootShading`, `bladeShading`) is
  mirrored in `core/Grass.fs`; SC-006 performance acceptance is PBR-scoped using the existing
  `Benchmark.fs` PBR fixture.
- **Colour contrast (spec 131)**: the grass colour-clump constants and the 13 `GrassShading`
  lighting values are authored data, not shader literals. `GrassEffect.Contrast : GrassContrast`
  (struct record in `core/Grass.fs`) holds ClumpBrightness 1.00 (the average multiplier), ClumpContrast 0.24,
  ColourGrouping 0.6, ColourPatchScale 0.18, WarmTint (1.00, 0.85, 0.60) and `Shading`
  (`defaultShading`, unchanged values); ranges live beside it and `validateContrast` (called by
  `validateEffect`) enforces finiteness, per-field ranges and the ordering invariants with a
  module-init fail-fast guard on the defaults. `shaders/common/grass.glsl` `grassColourClump` takes
  the authored patch scale (offset/tint seed fixed), `grass.vert` computes
  `vClump = brightness + contrast * (mix(clump, colourField, grouping) - 0.5)` (mirrored headlessly
  as `Grass.clumpColour`) — centred on the noise midpoint, so brightness is the average multiplier,
  contrast widens the spread symmetrically and neither depends on blade variation — and the
  fragment stage reads the warm-tint lane instead of the literal. The vertex uniform grows to 416 bytes
  with the new `colourClump` lane at byte 400 and the fragment uniform to 96 bytes with `warmTint`
  at byte 80 (both replaced by the 624/64-byte layout of spec 132); the existing `densityScale`, `lean`,
  `shading` and `banding` lanes then read
  `effect.Contrast.Shading`. The contrast values are part of the grass batch's per-frame sync
  snapshot hash (`world/GrassBatch.fs`), so an edit refreshes each resident patch's effect (the
  uniform push) by the next frame while the directory, patch and root identity stay unchanged — no
  rebuild. Manifest format 13 stored the block (format 12 loaded with the defaults,
  format 13 required it; format 14 folds it into the `Grass` program); the Shaders panel's Grass section edits every value as drag rows (plus
  the backlight colour picker) with live preview, one undo step per release and a
  reset-to-defaults button. Geometry, wind, selection, distance blend and colour-space conversion
  are untouched. The SC-002 contrast ratios are measured through the fragment stage's 2.2 gamma; at
  the noise field's extremes the defaults give 0.88..1.12 and maximum contrast 0.625..1.375
  (visible ratio 1.43), while a realistic neighbouring-clump spread (0.3..0.7) gives ~1.04 at the
  defaults and ~1.15 at maximum contrast.
- **Editing/state**: Under spec 132 grass is one program: `Grass.Enabled` disables the effect without
  discarding its settings, and the only conversion is in-place `Standard ↔ Grass` (`Add grass` supplies
  `Grass.defaultEffect`; `Remove grass` discards only the grass effect while keeping the ground,
  channel definitions, bindings and paint).
  Constant scalar bindings remain valid layered content. Zone wind is a `SetWind` command with live
  preview; global quality (`Low/Medium/High/Ultra`, default High) is runtime-only in `MiscPanel`.
  Interactive paint patches come from the active stroke's latest brush and accumulated dirty texel
  bounds transformed into world space through the target's world transform (translation, rotation
  and non-uniform scale); current brush intersections rank ahead of retained pending brush work and
  are ordered by distance from the latest world brush position, and pending work retains its brush
  distance alongside interactive priority after the stroke is released until generated or no longer
  desired.
- **Benchmark mode**: `state/Benchmark.fs` + `Shell.fs` `--benchmark-early` / `--benchmark-final`
  disable the 60 FPS limiter, set a 1920 x 1080 window (fullscreen on Wayland sessions via KWin,
  and run with `SDL_VIDEO_DRIVER=x11` on XWayland because native Wayland present is refresh-paced), drive the fixed 10 s warm-up + 60 s camera
  traversal (opening pose `(10, 1.7, 10)` facing +X, walk to `(90, 1.7, 10)`, turn, return), record
  per-frame times, cold first-enable latency to the first populated visible patch set, directory
  construction and patch root generation latency, resident bytes/evictions/draw counts and write
  `benchmark-<preset>.txt`. `--benchmark-quality low|medium|high|ultra` overrides the final
  preset's grass quality (writing `benchmark-<preset>-<quality>.txt`; High keeps
  `benchmark-final.txt`). Every report prints the resolved `quality:` and the fixed `camera route:`
  (opening position/facing, eye height, traversal endpoints and durations). Reports record the actual selected
  GPU/driver queried from the SDL GPU device properties plus the OS. On the reference system
  (Arch Linux, i5-1235U, MX550 driver 620.85.02) the early checkpoint measures the basic renderer
  before appearance work; `--benchmark-final` is the SC-005 acceptance run (>=95% frames within
  16.67 ms at High). Measurements are recorded by the run on that machine. Benchmark exit status
  is 1 for an invalid sample; the final preset exits 0 for a passing SC-005 sample and 2 for a
  valid sample that misses the SC-005 target; the early checkpoint has no acceptance target and
  exits 0 for any valid sample, reporting `SC-005 acceptance: not applicable` alongside its
  frame-time, cold first-enable, directory build and patch build latency measurements; a final
  run at a non-High quality also exits 0 and reports `SC-005 acceptance: not applicable (quality
  <label> is not the High reference)` because it records detail/range comparisons. GPU
  creation/upload paths validate allocations and release partial buffers
  on failure. Every measured traversal frame must render the gameplay scene at the 1920 x 1080
  reference resolution; skipped frames, resized swapchains and interrupted runs invalidate the
  benchmark (interrupted runs exit non-zero). The benchmark clock starts immediately after fixture
  installation, so hardware identification, mesh creation and GPU upload are excluded from the
  warm-up window and cold first-enable latency. Cold first-enable latency is only accepted while the
  warm-up holds the opening camera pose, and the benchmark only counts as complete after its report
  is written. Camera positioning, traversal eligibility and frame validation share the frame-start
  timestamp, and each sampled frame records its own completed duration before the deadline check
  finalises the run.

### Grass performance measurements (spec 129)

GPU optimisation pass after the first failed SC-005 run (all on the reference Arch Linux / i5-1235U /
NVIDIA GeForce MX550 driver 620.85.2.0, Release build, 1920 x 1080 window, final preset, fixed route):

- Blade template is a 3-row tapered strip (2 segments, 6 vertices, 4 triangles) with the curved
  spine from root to tip kept. Measured alternatives on the reference GPU (X11 uncapped, final
  preset): the original 4-row strip (8 vertices, 6 triangles) measured 12.6-13.2 ms average with
  86.3-92.1% of frames within 16.67 ms (SC-005 miss); a single tapered triangle (3 vertices,
  1 triangle) measured 9.0-10.3 ms with 99.5-99.8% (pass) but drops the curved spine; the 3-row
  strip measures 10.5-11.5 ms with 99.2-99.6% of frames within 16.67 ms (SC-005 pass, exit 0).
- Fragment stage uses the root coverage interpolated from the vertex stage (`vCoverage`) instead of
  re-sampling the splat map per fragment, stops re-normalising the root normal, and only evaluates
  the far-fade ground gamma blend once `vDistanceFactor < 0.45`.
- Vertex stage reads feature flags from the previously unused `maxExtents` uniform: the paint map is
  sampled only when at least one binding is Painted or the ground has an enabled texture layer
  whose blended albedo reads coverage (`x`), the slope limit arrives as a
  CPU-precomputed cosine (`y`, no per-vertex `acos`), and the metric basis is evaluated only when
  the layered material needs metric UVs (`z`: project base or enabled layers). Under spec 132
  `maxExtents.w` and `densityScale.z` carry the CPU-precomputed eligibility and appearance paint
  slice bitmasks.
- An earlier fragment-only probe proved the per-fragment ground albedo texture fetch alone cost
  ~1.3 ms of the ~13.6 ms frame.

Measured `--benchmark-final` results (10 s warm-up + 60 s traversal, 100 x 100 m meadow at
400 blades/m², High):

| Environment | avg ms | p50 ms | p95 ms | p99 ms | <=16.67 ms | verdict |
| --- | --- | --- | --- | --- | --- | --- |
| Uncapped before optimisation (nested virtual output) | 13.64 | 14.36 | 19.69 | 22.81 | 78.49% | valid, miss |
| Uncapped after optimisation, single-triangle iteration (nested virtual output) | 10.26-10.86 | 10.63-11.43 | 18.69-19.63 | 21.08-22.29 | 87.2-89.4% | valid, miss (jitter-bound) |
| Real KDE Wayland session after optimisation | 15.43 | 16.59 | 17.17 | 22.16 | 58.28% | valid, miss |

- Cold first-enable latency ~1.4-1.7 s (directory build ~14-18 ms, patch build ~0.8-0.9 s), ~31 MB
  resident, 160 evictions, 64-68 draw calls, 67-68 peak resident patches. Per-frame CPU work is
  ~0.4-0.5 ms; the rest of each frame is GPU/present wait (`acquire`).
- The real KDE Wayland session paces presentation at the 60 Hz compositor cadence: `acquire` holds
  ~15.4 ms and frames are pinned to ~16.66 ms, so the `<=16.67 ms` fraction measures vblank jitter
  rather than GPU capacity (p95 17.17 ms). The uncapped nested-output run shows the GPU work itself
  at ~10.3-10.9 ms average with p95 ~18.7-19.6 ms dominated by occasional scheduling spikes from the
  test environment. The uncapped X11/XWayland session recorded below resolved this and meets
  SC-005 (99.2-99.6% within 16.67 ms, exit 0), so the Wayland and nested-output rows above remain
  only as relative comparisons and no compute-generated/indirect-draw fallback was needed.
- Early checkpoint baseline (`--benchmark-early`, nested virtual output, before optimisation):
  avg 15.86 ms, p50 15.78 ms, p95 28.34 ms, within 16.67 ms 54.75%, cold first-enable 1968.97 ms,
  directory build 15.35 ms, patch build 851.10 ms, resident 30.5 MB, 160 evictions, 66 draw calls,
  66 peak resident patches; valid.


**Uncapped session note (Wayland vs XWayland):** on KDE Wayland the native Wayland presentation path is
paced by the compositor at the display refresh (frame times pin to ~16.66 ms with `acquire` waiting
~15 ms), so the `<=16.67 ms` fraction measures vblank jitter rather than GPU capacity. Running the
serialized benchmark with SDL's X11 backend on XWayland (`SDL_VIDEO_DRIVER=x11`) escapes that pacing:
frames run uncapped and the measurement reflects the renderer. SC-005 final-preset runs in that
configuration (Release build, 1920 x 1080 fullscreen, MX550):

| Run (shipped 3-row curved blade strip) | avg ms | p50 ms | p95 ms | p99 ms | <=16.67 ms | verdict |
| --- | --- | --- | --- | --- | --- | --- |
| X11 final run 1 | 10.54 | 11.02 | 13.20 | 15.37 | 99.56% | valid, SC-005 pass |
| X11 final run 2 | 11.48 | 12.22 | 14.47 | 15.70 | 99.39% | valid, SC-005 pass |
| X11 final run 3 | 11.52 | 11.94 | 14.97 | 16.41 | 99.17% | valid, SC-005 pass |
| X11 early run | 14.15 | 12.75 | 23.78 | 27.88 | 66.70% | valid (no acceptance target; early preset has no distance thinning or prefix draw) |

The earlier single-triangle template measured 9.01-10.26 ms / 99.52-99.82% in the same X11 session
and was reverted in favour of the curved 3-row strip; the original 4-row strip measured 12.6-13.2 ms /
86.3-92.1% and misses SC-005 on the reference GPU.

Cold first-enable 1.15-1.52 s (directory build 13.9-16.0 ms, patch build 0.82-0.91 s), ~31 MB
resident, 160 evictions, 64-66 draw calls, 66-67 peak resident patches. The earlier Wayland/X11
present-pacing and virtual-output measurements above remain useful only as relative comparisons.

**Quality sweep (final preset, X11 uncapped, 1920 x 1080, Release build, MX550):** the same fixed
route at each grass quality via `--benchmark-quality low|medium|ultra` (plus a High rerun with the
extended report; each run writes `benchmark-final-<quality>.txt` / `benchmark-final.txt` and prints
`quality:` and `camera route:`):

| Quality | avg ms | p50 ms | p95 ms | p99 ms | <=16.67 ms | dir build ms | patch build ms | cold ms | peak patches | draw calls | resident bytes | exit |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| Low | 3.19 | 3.22 | 3.54 | 3.95 | 99.99% | 15.0 | 543.9 | 797 | 21 | 20 | 9,776,000 | 0 |
| Medium | 6.15 | 6.29 | 7.21 | 7.83 | 99.98% | 14.3 | 747.3 | 916 | 37 | 36 | 17,152,896 | 0 |
| High (rerun) | 11.79 | 12.46 | 14.91 | 17.17 | 98.80% | 16.0 | 864.7 | 1512 | 67 | 64 | 30,984,576 | 0 (SC-005 pass) |
| Ultra | 13.27 | 12.75 | 21.16 | 23.04 | 74.32% | 14.4 | 920.1 | 2408 | 98 | 98 | 42,742,912 | 0 (no acceptance target) |

The quality table changes both density detail and visible range (Low 0.25x density / 30 m, Medium
0.5x / 50 m, High 1.0x / 75 m, Ultra 1.0x / 110 m), so peak resident patches, draw calls,
resident memory and frame time rise monotonically from Low to Ultra while all three levels render
the same route deterministically. SC-005 acceptance (>=95% within 16.67 ms) belongs to the final
preset at High only; the Ultra run also misses the 95% threshold on the reference MX550 (p95
21.16 ms), which is why High is the reference quality rather than Ultra.

### Editor acceptance walkthrough (spec 129)

Manual walkthrough on the built Release engine (`bin/Release/net10.0/publish/Sugoi`, X11) on the
reference system passed all six acceptance criteria (per-criterion evidence recorded in
`specs/129-procedural-grass/quickstart.md`):

- SC-001 meadow paint/erase on imported ground with next-frame feedback, undo/redo, disable/enable,
  Enable without added declarations and Remove preserving paint - pass.
- SC-002 shared-channel density/height endpoints (0.10-0.70 at 50% = 0.40 m, fixed roots), Blend
  dirt replacing the meadow texture and removing grass, Independent height leaving the texture mix,
  per-slot grass eligibility and 10 x 10 m density within 5% at 100/400 and zero at zero - pass.
- SC-003 Surface/Tinted/Custom colour with one-frame ground-colour following, coherent slope
  lighting and warm backlight, wind gusts/flutter/zero-response stillness, zone-scoped wind
  direction/speed and zero strength - pass.
- SC-004 repeat-route root stability, progressive thinning without abrupt bands, hide/unload/remove
  leaving no detached grass and restoring identically, blade-width edits across uses, undo/redo and
  reopen preserving paint, rejected invalid edits/reloads keeping prior state, quality cycling -
  pass.
- SC-005 benchmark acceptance recorded above (High final 98.80-99.56% within 16.67 ms, exit 0) and
  the Low/Medium/Ultra sweep - pass.
- SC-006 persistence/undo/rejection across unload/reload and project round-trip, damaged-paint Retry
  Load/Reset Paint and unchanged non-grass projects - pass.

Visual review found no floating roots, wind seams or abrupt distance bands; blade tapering,
curvature, clumping, root/tip gradient, slope lighting and backlighting were accepted.

## Simplified shader programs (spec 132)

Four closed programs replace the composition/lighting/expression model: `Surface.Program = Static
(Standard of Ground | Window of Inside | Grass of Ground * Grass.GrassEffect) | Actor AnimeActor`.
There is no `Composition`, `Lighting`, `Expression`, `LayeredSurface` or `ActorSettings`, and
`ShaderLibrary` carries no `requiredPrograms` projection.

**Retained techniques and pipelines.** `Surface.Technique` is the single list:

| Technique | Program / submesh | Shaders | Pipeline |
| --- | --- | --- | --- |
| `StaticPbr` | `Standard` imported base plain ground (any alpha mode); `Window` on a non-`Gltf.Blend` submesh | `static.vert` / `static.frag` | `PbrOpaque` (`Gltf.Opaque`/`Gltf.Mask`, alpha-test uniform) or `PbrBlend` (`Gltf.Blend`) |
| `StaticTexturePbr` | `Standard` project base plain ground, `Gltf.Opaque` only | `texture.vert` / `texture-pbr.frag` | `TexturePbrOpaque` (5 samplers) |
| `StaticLayeredPbr` | layered `Standard` ground or `Grass`, `Gltf.Opaque` | `layered.vert` / `layered-pbr.frag` | `LayeredPbrOpaque` (11 samplers) |
| `StaticWindowPbr` | `Window` on a `Gltf.Blend` submesh; invalid bounds keep the technique and suppress the fade (`Data0.W = 0`) | `window.vert` / `window.frag` | `PbrWindow` |
| `StaticDiagnostic` | missing/damaged selection, damaged **consumed** map, `Grass` on a non-opaque submesh, project-texture or layered ground on `Gltf.Mask`/`Gltf.Blend` | `static.vert` / `static.frag` | `PbrOpaque` (4 samplers) |
| `ActorCel` | `AnimeActor` body and face, and the skinned diagnostic appearance | `mesh.vert` / `cel.frag` | `ActorPipelineSet.Cel` (1 sampler) |
| `ActorOutline` | `AnimeActor` outline pass | `mesh.vert` / `outline.frag` | `ActorPipelineSet.Outline` (1 sampler) |

A ground is **layered** when a `Blend` channel carries a texture or `Roughness`/`Metallic` is `Some`
(constant or painted); target paint never selects the technique, so a plain ground resolves to
`StaticPbr`/`StaticTexturePbr` whatever is painted on its maps and binds no paint array. Precedence
is selection validity, then program and geometry, then ground kind, then consumed-map damage.
`render/Gpu.fs` `StaticPipelineSet` keeps `PbrOpaque`, `PbrBlend`, `PbrWindow`,
`TexturePbrOpaque` and `LayeredPbrOpaque` (five sets × three cull modes = 15 pipelines); the
`CelOpaque`, `CelBlend`, `CelWindow`, `TextureCelOpaque`, `LayeredCelOpaque` sets and
`GrassPipelineSet.GrassCel` are deleted, as are the shader sources and binaries
`static-cel.frag`, `texture-cel.frag`, `layered-cel.frag`, `window-cel.frag` and `grass-cel.frag`.
`common/grass.glsl` no longer carries `grassCelBand`. `ActorPipelineSet` is unchanged.

**Diagnostics on the PBR path.** `render/SurfaceBinding.fs` sets `samplerCount StaticDiagnostic = 4u`
and `staticPipeline StaticDiagnostic → pipelines.PbrOpaque`; `diagnosticMaterial` keeps zeroing
`HasAlbedo`/`HasNormal`/`HasMetallicRoughness`/`HasEmissive` and forcing `AlphaMode = Opaque`, so the
PBR fragment shader samples nothing and draws the conspicuous magenta base colour. The `bind` guard
skips sampler binding when the diagnostic material has no bindings, though the pipeline layout still
declares four. Missing actor shaders keep the skinned diagnostic path (`ActorCel` with the diagnostic
material and fixed light) and never resolve to `StaticDiagnostic`.

**Alpha mode vs channel role.** `Gltf.Opaque`/`Mask`/`Blend` are material alpha modes; `Blend` in a
channel definition is a splat-map layer role sharing the 100 % budget. They are evaluated
independently: an imported `Gltf.Blend` material stays on `StaticPbr` and selects `PbrBlend`,
masking is the alpha-test uniform on `PbrOpaque`, and a `Blend` channel with a texture on an opaque
imported ground selects `LayeredPbrOpaque`. On the GPU an `Unused` channel is excluded from sampling
and blending (`uLayerTile[c].y = 0`, `uChannelRole[c] = 1`), which is a renderer exclusion, not a
paint-role declaration.

**Consumed maps, dormant maps and disabled grass.** A layered `Standard` draw consumes `Primary` plus
the source map of every painted roughness/metallic binding; `Grass` additionally consumes the source
map of every painted grass binding **only while `effect.Enabled`** (`Surface.consumedMaps`). Only a
damaged **consumed** map resolves to `StaticDiagnostic`; a damaged dormant map — an extra map that
no binding consumes, or any map on a plain ground, which binds no paint array — is ignored by
rendering and stays recoverable in the paint panel. A disabled grass effect keeps its bindings
validated, retains its paint and blocks map removal, but allocates no grass-only layer and cannot
force a diagnostic.

**Paint arrays and packed binding indices.** `world/PaintStore.fs` binds the paint sampler as a
`sampler2DArray` (`uSplatMap` in `common/layered-material.glsl`, `uPaintMaps` at vertex sampler 0 in
`grass.vert`) at the same slots, keeping the layered PBR count at 11. Layer **0 is always
`Primary`** (a shared zero layer when Primary has no paint asset); consumed extras follow in canonical
`PaintMapId` order (`compareMapIds`: ascending canonical GUID string), so slice indices, batch keys
and cache keys are deterministic. A painted scalar or grass binding packs its `y` lane as
`4 * slice + channel` (RGBA = 0–3), with `-1` reserved for missing coverage and evaluated as the
zero endpoint before indexing (`OriginalMaterial` included); constants bypass lookup.
`LayeredBinding.Slices : Map<PaintMapId, int>` maps a `PaintSource`'s map to its layer
(`PaintStore.sliceOf`, `-1` when unpainted), and `paintKeyOf` keys one target's maps as
`targetKey + "|m|" + mapIdKey`. The layered uniform keeps its 320-byte layout (`uChannelRole`,
`uRoughBinding`, `uMetalBinding` at 272/288/304). Resident layers track only consumed maps; an
extra-only stroke works before Primary has ever been painted, and a cancelled preview returns to its
pre-preview residency.

**Grass bindings, uniforms and root evaluation.** All 21 grass scalars (7 effect appearance + 4
colour contrast + 10 shading) are `GrassBinding` (`SplatMap.ScalarBinding<float32>`, Constant or
Painted with a map-qualified `PaintSource`), enumerated in uniform order by `Grass.bindingFields`;
`BandLow`, `BandHigh` and `BandSoftness` are removed. `render/Grass.fs` pushes a **624-byte** vertex
uniform (slot 0; each scalar one vec4 starting at byte 208 as `(mode, packed source, zero, full)`, wind,
quality, map footprint, feature flags and density scale closing the block) and a **64-byte** fragment
uniform (slot 1: colour mode, tint, custom, warm tint). `grass.vert` evaluates density and the maximum
slope first at the undeformed root UV (a painted slope interpolates degrees, then
`cos(radians(degrees + 0.01))`; a constant limit reuses the precomputed cosine in `maxExtents.y`),
rejects ineligible blades, then evaluates the remaining controls at the same root UV. The CPU
precomputes two paint-slice bitmasks in `prepareDrawData` (`maxExtents.w` eligibility: the primary
layer when paint is in use plus the Density and MaxSlope slices; `densityScale.z` appearance: the
other painted slices minus those already in the eligibility mask), so each required slice is
sampled once per vertex invocation by a bit-scan loop and bindings read the sample array directly;
constants and missing slices never sample. It passes the density-mixed root shade, TipLighten, Transmission and
DiffuseFloor as the flat `vShading` vector (location 9) and only Primary coverage in `vCoverage`; no
grass control map is sampled per fragment. `grass-pbr.frag` is the only grass fragment stage.
`maxExtents.x` is set for any painted control or an enabled texture layer, `z` carries the metric-UV
flag. The maximum union is Primary plus 21 grass sources and 2 material sources (24 layers);
`world/GrassBatch.fs` and `EnvironmentBatch` pack the same `4 * slice + channel` indices and key
batches, snapshots and uploads by the ordered slice mapping and paint revisions, refreshing the
affected slice on paint or undo.
