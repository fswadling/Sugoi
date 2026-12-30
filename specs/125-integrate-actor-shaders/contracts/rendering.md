# Contract · Actor resolution, rendering and program discovery

## Actor eligibility and resolution

1. An actor's authored state carries at most one definition name. There is no parent chain and no parameter override in this increment.
2. Look up the name in the current project library:
   - no name → engine diagnostic appearance;
   - name not in library → engine diagnostic appearance + unknown-reference diagnostic;
   - definition exists but is not imported cel without window fade → engine diagnostic appearance + incompatible-assignment diagnostic;
   - definition is imported cel without window fade and carries its `ActorSettings` group → valid actor appearance using its composition and the group's `FaceLighting`/`Outlines` values.
3. Resolution never selects another definition, the default, imported PBR or imported cel as a fallback. The authored name is retained when it is unknown/incompatible so the author can repair it.
4. The project default is not consulted for rendering existing actors; it is consulted only when a new actor without an explicit choice is created.

## Appearance and draw behaviour

| Actor state | Surface pipeline | Face treatment | Outline pass | Material/lighting | Submitted passes |
|---|---|---|---|---|---|
| Compatible assignment, `FaceLighting = true` | Existing `ActorCel` | Existing idealized front-light response on submeshes named exactly `"Face"`; ordinary body lighting elsewhere | Runs if `Outlines = true` | Asset submesh material; scene light | 2 when outlines on, 1 when off |
| Compatible assignment, `FaceLighting = false` | Existing `ActorCel` | All submeshes use ordinary cel body lighting from the scene sun | Runs if `Outlines = true` | Asset submesh material; scene light | 2 when outlines on, 1 when off |
| Compatible assignment, `Outlines = false` | Existing `ActorCel` | Follows face-lighting flag | Skipped | Asset submesh material; scene light | 1 |
| Unassigned / unknown / incompatible | Existing `ActorCel` pipeline | Face treatment suppressed | Skipped | Fixed engine diagnostic material (conspicuous magenta) with a white/opaque placeholder; fixed diagnostic lighting independent of scene light | 1 |

- The existing cel fragment shader's face branch is driven by a per-draw boolean/legacy face direction. Disabling face lighting passes the face flag off so the ordinary scene-sun body path is used; no new shader source, SPIR-V, or pipeline is required.
- The existing outline shell pass is the sole outline implementation; disabling outlines simply skips that pass. Cutout masking and posed silhouette behaviour are unchanged when enabled.
- Face lighting and outline settings are independent. Both affect only actor draws; static `SurfaceResolver` rendering of the same cel definition ignores them completely.
- Both settings preserve animation slot state, current clip/frame, morph weights, expression, pose, sway, transforms, physics, selection, culling and transparency ordering. No renderer, pose, GPU buffer or animation state is recreated when appearance changes.
- `ActorCel` and `ActorOutline` continue to map to the existing actor cel/outline pipelines. The diagnostic presentation uses the actor cel pipeline with the fixed diagnostic material and fixed diagnostic lighting values (so a dark scene cannot blacken it); it introduces no authored technique or project program.
- Frame-stat submission counts use the actual enabled passes: one per submesh/triangle set when the outline pass is skipped (including diagnostic actors), two only when outlines are enabled. Renderer stats must not assume every actor submits two passes.

## Required-program discovery

`ShaderLibrary.requiredPrograms` remains pure and deterministic over all definitions, including unused ones:

| Definition | Actor-compatible | Required techniques |
|---|---|---|
| PBR + Imported | No | `StaticPbr` |
| Cel + Imported, outlines enabled | Yes | `StaticCel`, `ActorCel`, `ActorOutline` |
| Cel + Imported, outlines disabled | Yes | `StaticCel`, `ActorCel` |
| PBR + WindowFade | No | `StaticWindowPbr`, `StaticPbr` |
| Cel + WindowFade | No | `StaticWindowCel`, `StaticCel` |

- The result is the union across the library: `ActorOutline` is required iff at least one actor-compatible definition has outlines enabled.
- Face-lighting on/off, names, duplicate equivalent definitions, default designation, placement counts, directions and camera state leave the distinct set unchanged.
- A compatible cel definition always contributes both static cel and actor cel even if currently used by only actors, only static geometry, or neither.
- The engine diagnostic appearance is excluded from this library-derived set.
- No manifest field or author-visible program list stores this set.

## Live refresh and lifecycle invariants

| Event | Required rendering/lifecycle behaviour |
|---|---|
| Spawn/occupy/restore actor | Resolve appearance from the actor's `Shader` and current library; diagnostic if none/invalid. Build the renderer normally. |
| Assign/reassign actor | Validate first; update authored state + renderer appearance; one undo step; valid appearance visible by the next displayed frame; no animation/expression/physics reset. |
| Project default change | No existing actor appearance changes. New actors created afterwards follow the new default. |
| Toggle definition face/outline setting | Compatible definitions only; every live actor using that definition updates appearance by the next displayed frame; unrelated actors and all static surfaces unchanged; persists. |
| Shared composition edit | Validate all affected uses; if allowed, refresh affected live actor appearances and static slices; if conversion to PBR/fade, clear actor settings in the same change; persist; one undo step. Unavailable/irrelevant assets do not matter for actor resolution. |
| Library preview/cancel | Preview follows existing transient resolution; invalid or actor-invalidating candidate values are not applied; cancel restores committed library and live appearance, including actors if a preview path touched them. |
| Rename | Rewrite actor references and default; refresh affected actor appearances; static/actor remains valid; one step. |
| Undo/redo | Restore exact prior library/settings/assignment/default/references and refresh affected live appearances. Runtime animation/pose/physics remain as they were outside the undone edit. |
| External reload | Rejected: no library, actor appearance, history or persistence state changes. Accepted: refresh affected live actor appearances, clear drafts/history, advance tracking, and refresh static slices only for composition changes or when an active static preview/draft must be cancelled; settings-only/default/actor-reference reloads skip static resolution when no static preview requires restoration. |
| Streaming unload/load, zone switch, hidden/other zone | Preserve authored references; resolve appearance when occupied/visible; no library lookup on pose/camera-only frames. |
| Duplicate actor | Copy authored reference and resolve appearance; one creation step. |
| Unrelated library definition change | Leave unrelated actors untouched (no appearance write, no renderer rebuild, no extra work on pose/camera paths). |
| Actor submission statistics | Count surface pass plus outline pass only when the actor's outline setting is enabled; diagnostic actors and outlines-off actors contribute one pass. |
| Idle frame | No appearance change, no history, no manifest write, no new allocation in warm pose/draw paths. |

## Performance and consistency invariants

- Actor appearance resolution and use discovery run only on cold authoring/load/reload events, never per frame.
- Appearance refresh mutates only the derived appearance fields on matching live actors; it does not rebuild GPU buffers, animation slots, poses, morphs, physics or renderer objects.
- Library change classification separates composition changes (static surface invalidation) from full definition changes including actor settings (actor refresh); a settings-only change does no static resolution work. Accepted external reloads follow the same rule: static surfaces refresh only for composition changes or active static-preview/draft cancellation, not for settings-only/default/actor-reference reloads with no static preview.
- Camera movement, pose playback and rendering of unchanged actors continue to allocate/upload nothing attributable to shader selection.
- Validation, registration and reload use the same compatibility rule as rendering: imported cel without window fade. No path accepts an actor reference that another path would reject.
