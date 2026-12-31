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
itself is preserved as the `WindowFade` surface modifier: directional inside plane, closest point on the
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

## 21. Composable surfaces and lighting (spec 123)

Surfaces are authored as a recursive expression (`Imported` or `WindowFade (input, inside)`) plus an
independent lighting choice (`Pbr` or `Cel`), attached to a standalone prop or a layer part as whole or
per-material-slot assignments (`core/Surface.fs`). Resolved per-submesh techniques replace pane scans:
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
actor `cel.frag` with its face adjustment and static cel), `static-material.glsl` (sampling, alpha
mode/cutoff and albedo helpers), `pbr.glsl` (GGX and ambient/emission), and `window.glsl` (the oriented
vertex fade and the fragment alpha/finish mix). Entry points are `static.vert`, `static.frag`,
`static-cel.frag`, `window.vert`, `window.frag`, `window-cel.frag` and `cel.frag`. Ordinary
fragment uniforms are 128 bytes with 4 samplers (PBR) or 1 sampler (cel); window variants append the
finish vector at byte 128 (144 bytes total, negative roughness means no finish) and declare the fade
varying at location 3. `cel.frag` keeps its 80-byte actor uniform and separate `outline.frag`.

`Gpu.StaticPipelineSet` owns **18** static pipelines: six program/blend combinations × three cull modes
(none, back, front):

| Technique | Vertex | Fragment | Fragment uniform | Samplers | Cull variants |
|---|---|---|---|---|---|
| PBR opaque/mask | static.vert | static.frag | 128 B | 4 | 3 |
| PBR blend | static.vert | static.frag | 128 B | 4 | 3 |
| PBR window | window.vert | window.frag | 144 B | 4 | 3 |
| Cel opaque/mask | static.vert | static-cel.frag | 128 B | 1 | 3 |
| Cel blend | static.vert | static-cel.frag | 128 B | 1 | 3 |
| Cel window | window.vert | window-cel.frag | 144 B | 1 | 3 |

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
for shader in static.vert window.vert static.frag static-cel.frag window.frag window-cel.frag cel.frag
do
  glslc -Ishaders "shaders/$shader" -o "shaders/$shader.spv"
done
```

`Sugoi.fsproj` `CopyShaders` copies all of these outputs, including `static-cel.frag.spv`,
`window.vert.spv`, `window.frag.spv` and `window-cel.frag.spv`. Change a file under `shaders/common/`
and every entry point that includes it must be recompiled. Shader failure unwinds partial pipeline
creation and shutdown releases each of the 18 pipelines and their modules once.

## 22. Project shader library and diagnostic presentation (spec 124)

Authored assignments now reference reusable project definitions (`core/ShaderLibrary.fs`): a
`ShaderAssignment` carries an optional definition name plus optional inside-direction override.
Resolution walks slot → part → layer (or slot → whole for standalone props), letting the nearest
scope select a definition and taking overrides from the nearest scope up to that selection, so an
explicit child selection stops inheriting its parent's parameters. Resolution happens in
`world/SurfaceResolver.fs` using the current `ShaderLibrary`; a part or slot without a selection is
valid inheritance, while an unselected layer/standalone prop or unknown definition resolves to
`StaticDiagnostic` per submesh. `StaticDiagnostic` maps to the existing cel opaque pipeline with a
fixed conspicuous magenta material (`Surface.diagnosticBaseColor`) and never falls back to
`StaticPbr`/imported PBR. Actors and valid window/inheritance paths keep their existing pipelines and
binaries unchanged.

Layer-scope eligibility inspects the inheriting submesh scope (mixed layer eligible when at least
one inheriting submesh is `Gltf.Blend`; opaque/masked submeshes omit the fade and retain lighting;
independent child selections are excluded; an entirely opaque known scope rejects the fade). The
pure `ShaderLibrary.requiredPrograms` query returns every static technique a library can resolve to,
including the base-lighting technique beside each window technique (PBR fade → `StaticWindowPbr` +
`StaticPbr`; cel fade → `StaticWindowCel` + `StaticCel`) and excluding `StaticDiagnostic`. No runtime
shader compilation is added; the query is a deterministic projection for future compilation.

## 23. Actor shader presentation (spec 125)

Actors reference named project definitions rather than an implicit composition. `ActorRender.applyShader`
resolves a reference into `ActorAppearance` (`Composition`, `FaceLighting`, `Outlines`, `Diagnostic`) once
on spawn, occupy, assignment, shared-edit refresh or reload; the draw path never re-resolves the library or
rebuilds animation, pose, morph, physics or buffer state. Compatible definitions are exactly imported `Cel`
without a window fade; their optional `ActorSettings` group independently selects face lighting and
outlines (both enabled by default). Static cel surfaces use the same lighting rule with no actor settings
and are unchanged by toggling them.

`FaceLighting` is passed to `Mesh.draw` as the face-treatment flag (disabled maps face regions to ordinary
body lighting). `Outlines` independently gates the outline draw; both flags are reported by
`ActorRender.faceLightingEnabled`/`outlineEnabled`. An unassigned or unresolved actor uses the fixed
magenta `DiagnosticMaterial` built at asset load (`Surface.diagnosticBaseColor`) on the existing actor cel
pipeline with scene-independent fixed lighting (`ActorRender.drawLightFor`: zero directional colour, one
ambient) so dark scenes cannot hide it; diagnostics submit one pass and draw no outline. Actor submission
statistics count two passes only when outlines are enabled, otherwise one. `ShaderLibrary.requiredPrograms`
includes `ActorCel` for eligible cel and `ActorOutline` when any eligible definition enables outlines; no
new SPIR-V binaries or runtime compilation are added. `project.manifest` format 8 persists the definition
settings group, optional `DefaultActorShader` and optional actor `Shader` reference (compatible omitted
settings decode enabled; incompatible settings are rejected).

## Painted layered surfaces (spec 127)

Layered static surfaces use `shaders/layered.vert` with `layered-pbr.frag`/`layered-cel.frag` and
`common/layered-material.glsl`. The four paint layer sources are bound as four-slice `TextureType2DArray`s
(one per role) rather than separate samplers, keeping the fragment stage at 11 PBR / 7 cel samplers below
SDL's 16-sampler limit. Each array selects one GPU format for all four slices from the role matrix (sRGB
for albedo/emissive, linear for normal/roughness/metallic; mixed normal eligibility falls back to shared
RGBA8 linear) and is cached by source resources, role, dimensions and format. Base material normal decoding
comes from the base 2D material (imported or project) independently of the layer-array format; imported
base normals reuse the exact `static-material.glsl` tangent frame, while project base/layers use
the signed-determinant `texture-material.glsl` frame. Paint maps are mesh-local splat maps uploaded as
RGBA8 linear no-mip textures; cancellation restores the pre-stroke map and the next displayed frame
restores or releases the GPU binding.

## Generalised painted shader parameters (spec 128)

Layered PBR definitions now carry optional roughness/metallic scalar bindings (Constant or Painted through
a declared channel with explicit/OriginalMaterial zero endpoints) and per-channel Blend/Independent roles
stored on the paint map/reference metadata. The paint uniform block grows from 272 to 320 bytes: offsets
0–271 are unchanged and `uChannelRole`, `uRoughBinding`, `uMetalBinding` occupy offsets 272/288/304. The
fragment shaders sample raw channel coverage, use only enabled Blend texture channels for base/texture
mixing, and evaluate scalar bindings after texture blending and before lighting (cel ignores bindings).
Sampler counts stay 11 PBR / 7 cel. A layered PBR definition with any active parameter binding resolves to
`StaticLayeredPbr` even with no paint map, binding a shared zero-coverage splat sampler under an empty
paint key and neutral 1×1 layer arrays; the base-technique shortcut remains only when no active binding
(or cel). `PaintRequirements` emits empty-key pairs for map-less parameterized targets and fingerprints
all active environment-part slices regardless of paint entries. Paint store refreshes are transactional:
preflight stages missing/stale resident paint textures (including restored cancelled drafts), verifies
every required binding, and rolls back on failure. `project.manifest` format 11 persists declarations,
bindings and per-paint-reference retained roles; format 10 is rejected.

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
