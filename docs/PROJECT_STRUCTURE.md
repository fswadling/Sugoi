# Project Structure

This document defines the target directory layout for `Sugoi`. It adapts
`ocaml-game`'s structure (`ocaml-game/docs/PROJECT_STRUCTURE.md`) to F#, whose
build model differs from OCaml/dune in one important way: **files are compiled
in the order they are listed in the `.fsproj`, not discovered by directory.**

The structure is **emergent**, not a big-bang rewrite: new modules are created
directly in their final location, and existing modules move only when next
touched. odin-game's flat `src/` (~40 files, tests mixed in) was a build-system
artifact; F# has no such constraint, so we cluster by domain.

Every existing module already lives in its cluster. In the layout below, `(planned)`
marks a file that is not created yet — the marker is dropped when the file lands.

## Principles

1. **Organise by domain cluster.** Eight stable clusters — `core`, `physics`,
   `render`, `audio`, `world`, `state`, `editor`, `screen` — plus a top-level
   `Shell.fs` loop and a thin `Program.fs` entry point. A cluster may add a grouping
   subfolder when it outgrows a flat list; the compile list, not the directory,
   decides order.
2. **Flat module namespace.** One top-level `module X` per file, no namespace.
   `core/SlotMap.fs` declares `module SlotMap`, exactly as if it lived at the
   root. (Rejects `namespace Sugoi.Core` to avoid churning references.)
3. **Compile order encodes dependencies.** The `.fsproj` `<Compile Include>`
   list is ordered `core → physics → render → audio → world → state → editor →
   screen → Shell → Program`, and within each cluster files are ordered by
   dependency. A file may only reference symbols defined in earlier files.
4. **Data beside code, at the root.** `assets/` and `shaders/` hold files the
   engine reads; they are not F# modules.
5. **Tests colocate by discipline.** One flat `test/<Module>Tests.fs` per module
   (mirroring the cluster layout is a future option if `test/` grows).

## The F# mechanism

F# has no dune/`include_subdirs`. The single source of truth for ordering is the
`<Compile Include="...">` list in `Sugoi.fsproj`. Adding a module means
inserting its file at the correct point in that list, not creating a directory.

The `.fsproj` compile list is ordered like this (abridged):

```xml
<ItemGroup>
  <!-- core (structural, no dependencies above it) -->
  <Compile Include="core/SlotMap.fs" />
  <Compile Include="core/Iqm.fs" />
  <Compile Include="core/Gltf.fs" />
  <Compile Include="core/Input.fs" />
  <!-- physics -->
  <Compile Include="physics/Physics.fs" />
  <!-- render (consumes core) -->
  <Compile Include="render/Gpu.fs" />
  <Compile Include="render/Mesh.fs" />
  <Compile Include="render/Camera.fs" />
  ...
  <!-- audio (device/CPU, no GPU): consumed by world/, so it sits below it -->
  <Compile Include="audio/AudioAsset.fs" />
  <Compile Include="audio/Audio.fs" />
  <!-- Music is below Audio (its deck handles) and above world/ (state/ holds the mix) (spec 087) -->
  <Compile Include="audio/Music.fs" />
  <!-- Sound is below Music (its track handles) and above world/ (state/ holds the pool) (spec 089) -->
  <Compile Include="audio/Sound.fs" />
  <!-- world (the game domain: entities, zones, assets) -->
  <!-- the cue is listed before Entity.fs: a trigger owns a cue (spec 058) -->
  <Compile Include="world/Cue.fs" />
  <Compile Include="world/Entity.fs" />
  <!-- pure layer helpers: placement validation/composition, part validation, status aggregation (spec 114) -->
  <Compile Include="world/EnvironmentLayer.fs" />
  <!-- channel declarations, roles, consumers and stored-metadata validation (spec 128) -->
  <Compile Include="world/PaintRoles.fs" />
  <Compile Include="world/ZoneTemplate.fs" />
  <Compile Include="world/Zone.fs" />
  <Compile Include="world/PaintRequirements.fs" />
  <Compile Include="world/ScenarioZone.fs" />
  <Compile Include="world/ScenarioRegistry.fs" />
  <!-- Project.fs files the scenario library as s-syntax; it names every world/ type above it and nothing below (spec 095) -->
  <Compile Include="world/Project.fs" />
  <Compile Include="world/Systems.fs" />
  <!-- state (app/screen state, the command model, and the engines over the gameplay state) -->
  <Compile Include="state/Screen.fs" />
  <Compile Include="state/Command.fs" />
  <Compile Include="state/CueView.fs" />
  <!-- FrameStats (spec 113): pure per-frame culling statistics/helpers, before EditorState/GameplayState -->
  <Compile Include="state/FrameStats.fs" />
  ...
  <Compile Include="state/GameplayState.fs" />
  <Compile Include="state/Benchmark.fs" />
  <!-- Undo is listed right after the gameplay state: a zone step adds, removes or switches
       a zone, so the runners need it — and nothing below it (spec 048) -->
  <Compile Include="state/Undo.fs" />
  <!-- ScenarioFork and CueEngine live in state/ because their effects land on the
       gameplay state (specs 078, 046) -->
  <Compile Include="state/ScenarioFork.fs" />
  <Compile Include="state/CueEngine.fs" />
  <!-- editor (consumes everything below) -->
  <!-- CueTree/CueEditor are listed before Inspector.fs: the Inspector draws a trigger's cue inline (spec 058) -->
  <Compile Include="editor/CueTree.fs" />
  <Compile Include="editor/CueEditor.fs" />
  <Compile Include="editor/Inspector.fs" />
  <!-- MiscPanel is listed before Editor.fs: Editor.draw submits it (spec 059) -->
  <Compile Include="editor/MiscPanel.fs" />
  <!-- SongPanel is listed before Editor.fs: Editor.draw submits it (spec 087) -->
  <Compile Include="editor/SongPanel.fs" />
  <!-- SoundPanel is listed after SongPanel and before Editor.fs: Editor.draw submits it (spec 089) -->
  <Compile Include="editor/SoundPanel.fs" />
  <Compile Include="editor/Editor.fs" />
  ...
  <!-- screen (composed last; consumes editor) -->
  <Compile Include="screen/ScreenManager.fs" />
  ...
  <!-- top level -->
  <Compile Include="Shell.fs" />
  <Compile Include="Program.fs" />
</ItemGroup>
```

## Target layout

```text
Sugoi/
├── Program.fs                  # entry point: [<EntryPoint>] main → Shell.run
├── Shell.fs                    # app shell: SDL3 + ImGui bring-up, the frame loop, teardown
├── core/                       # dependency-free structural utilities
│   ├── SlotMap.fs              #   generational slot map
│   ├── Diagnostics.fs          #   one-line reporting + the error tally (spec 081)
│   ├── Lru.fs                  #   a bounded least-recently-used cache
│   ├── Iqm.fs                  #   IQM binary parser (actors)
│   ├── Gltf.fs                 #   scoped glTF parser (environments/props)
│   ├── SplatMap.fs             #   paint channels, paint map identities (`Primary | Extra of Guid`) and sources, sparse map-keyed paint sets, scalar bindings, RGBA8 splat maps, footprints, brush math and payload codecs (specs 127/132)
│   ├── Input.fs                #   keyboard/mouse snapshot
│   ├── Maths.fs                #   spline geometry: curves through points, turns through rotations (spec 054)
│   ├── Grass.fs                #   grass effect/wind/quality/contrast model over 21 map-qualified scalar bindings (numeric endpoints only), validation, CPU binding evaluation and deterministic bounded patch planner (specs 129/131/132)
│   ├── Surface.fs              #   the four surface programs (`Standard`/`Window`/`Grass`/`AnimeActor`), the fixed `GroundChannels` record and `ChannelDefinition`, ground/map/binding validation, typed static/actor references and assignments, substitution overrides and the retained technique tags (specs 123/124/132)
│   └── ShaderLibrary.fs        #   the project shader library: definitions carrying one program, family-typed resolution chain, Standard ↔ Grass conversion, pruning, reference rewriting and map-aware consumer guards (specs 124/132)
├── physics/                    # Jolt Physics (NuGet `JoltPhysicsSharp`)
│   └── Physics.fs              #   Jolt-backed world + a thin F# adapter
├── render/                     # generic GPU / visual modules
│   ├── Gpu.fs                  #   SDL_gpu device/swapchain/pass wrapper + per-load upload timing (spec 105)
│   ├── Texture.fs              #   texture / material loading + explicit native preload (spec 105)
│   ├── SurfaceBinding.fs       #   fragment uniforms, sampler binding and technique pipeline selection; `StaticDiagnostic` renders on `PbrOpaque` with 4 samplers (specs 123/132)
│   ├── Mesh.fs                 #   GPU buffers + draw
│   ├── StaticMesh.fs           #   unskinned geometry buffers + instanced draw only (spec 123)
│   ├── InstanceBuffer.fs       #   instance-data buffer for batched draws
│   ├── Grass.fs                #   grass blade template, descriptor/root buffers and patch draw (spec 129)
│   ├── ImGui.fs                #   cimgui `ig*` binding
│   ├── ImGuiSdl3.fs            #   SDL3 + SDL_gpu backend shim
│   ├── Camera.fs               #   editor / follow camera
│   ├── DebugDraw.fs            #   line-segment debug rendering
│   ├── Ui.fs                   #   the game's own screen-space 2D layer (dialogue panel)
│   ├── DebugOverlay.fs         #   the on-screen debug readout: fps + the error tally (spec 081); its State is owned by ScreenManager
│   ├── Scene.fs                #   per-screen 3D scene (planned)
│   ├── Water.fs                #   (planned)
│   ├── Ocean.fs                #   (planned)
│   ├── Grass.fs                #   grass blade pipelines, shared template, descriptors/root buffers and draw helpers (spec 129)
│   ├── Terrain.fs              #   (planned)
│   ├── TerrainSplat.fs         #   (planned)
│   ├── Skydome.fs              #   the zone's sky: a camera-centred dome drawn behind the scene (spec 092)
│   ├── Shadow.fs               #   (planned)
│   ├── SceneTarget.fs          #   offscreen FBO (planned)
│   └── Exr.fs                  #   OpenEXR support (planned)
├── audio/                      # device/CPU audio, no GPU: the mixer seam, the audio asset model + the mix
│   ├── AudioAsset.fs           #   the audio asset: class (music/sound), residency, sound handle (spec 086)
│   ├── Audio.fs                #   the mixer context: load a sound / probe a track, the deck ops + its lifecycle (spec 086/087)
│   ├── Music.fs                #   the mix model (rows/weights/loop/master) + its pure edits + the deck rack (spec 087)
│   └── Sound.fs                #   the one-shot voice pool (fixed tracks reused round-robin) + play/stop/release (spec 089)
├── world/                      # the game domain: entities, zones, assets, and their renderers
│   ├── Entity.fs               #   entity kinds, EntityRef, transform, base, layer types (`EnvironmentLayer`), part-motion definitions and runtime pose (specs 114/122)
│   ├── PartMotion.fs           #   pure part-motion validation, defaults, pose math, interpolation and unresolved-name helpers (spec 122)
│   ├── EnvironmentLayer.fs     #   pure layer helpers: placement validation/composition, part lookup validation, surface eligibility/resolution, unresolved motions, zone status (specs 114/122/123/132)
│   ├── ProjectTextures.fs      #   project texture source snapshot, role representations and transactional bindings (spec 126)
│   ├── PaintStore.fs           #   paint payload blobs, per-target map composites (`paintKeyOf`), 2D-array paint textures (layer 0 = Primary, extras in canonical ID order), layered bindings with per-map slice maps and packed `4*slice+channel` sources, four-slice layer arrays and transactional refresh (specs 127/128/132)
│   ├── PaintRoles.fs           #   channel declarations/roles/consumers from `Ground` definitions (`Unused` declares no role; extras are always independent), material-membership and stored-metadata role validation (specs 128/132)
│   ├── SurfaceResolver.fs      #   library-aware placement-owned surface slices, layer/part/slot inheritance, technique selection by program/ground kind/consumed-map damage, edit/layer eligibility and grass enablement (specs 123/124/127/128/132)
│   ├── PaintTarget.fs          #   paint target identity, footprint/visibility helpers, per-map channel summaries, stable map-ID lists and ownership helpers (specs 127/132)
│   ├── ShaderUses.fs           #   shader use discovery across live/registered scenes, family-typed reference and default validation, atomic reference rewriting and library-change policy (specs 124/125/132)
│   ├── ZoneTemplate.fs         #   a zone's authored staging: ordered `LayerTemplate` array, light, sky, props (spec 114)
│   ├── Zone.fs                 #   zone + ordered environment layers (each owning its parts map and motion definitions); compact
│   │                           #     active-motion array, effective-pose body sync, owns its batch; zone incarnation id;
│   │                           #     the authored contents a delete carries, `ZoneContents` (specs 048/114/122/125)
│   ├── PaintRequirements.fs    #   one O(n) traversal of resolved slices collecting live GPU paint targets and (LayeredKey, PaintKey) binding pairs, including no-map parameterized bindings (spec 127/128/132)
│   ├── ScenarioZone.fs         #   a zone as a scenario holds it: staging + narrative entities, ref-free, chains by index (specs 070, 079)
│   ├── ScenarioRegistry.fs     #   the scenario library: an ordered map keyed by name (spec 070/083)
│   ├── Dialogue.fs             #   the dialogue state: Kind (speaker string) and Emotion, runtime screen state
│   ├── Actor.fs                #   IQM model + morphs
│   ├── ActorBounds.fs          #   conservative per-joint bind boxes and posed visibility bounds (spec 113)
│   ├── Culling.fs              #   pure retain/cull/uncertain decisions for boxes and actors (spec 113)
│   ├── Sway.fs                 #   bone-chain sway: a Verlet rope anchored to the animated pose (spec 091)
│   ├── ActorAsset.fs           #   actor asset record, including the fixed diagnostic material (spec 125)
│   ├── EnvironmentAsset.fs     #   static-model asset record
│   ├── AssetLoad.fs            #   the decoded payload, the bounded recency queue, the worker pool (spec 053)
│   ├── Assets.fs               #   asset manager + manifests
│   ├── ActorRender.fs          #   skinned actor rendering + resolved `AnimeActor` appearance (face lighting and outline pass always; diagnostic presentation/lighting) (specs 040/041/125/132)
│   ├── EnvironmentRender.fs    #   static environment + prop rendering
│   ├── EnvironmentBatch.fs     #   per-zone static-scene instancing batch, technique-keyed runs, multi-layer placement/culling with per-layer snapshots, retained PBR pipelines and packed paint-array indices (specs 113/114/123/132)
│   ├── DialogueRender.fs       #   the dialogue view: speaker name -> actor asset -> portrait, + the panel layout
│   ├── PromptRender.fs         #   the interact prompt view + its layout (pure)
│   ├── Cue.fs                  #   the cue: one type, the vocabulary, its run and forkInto (spec 046/058)
│   ├── Systems.fs              #   named play-mode systems
│   ├── GrassBatch.fs           #   per-zone bounded grass patch directory/residency, budgets, deterministic eviction, 624/64-byte uniform pushes with packed paint indices and draw (specs 129/132)
│   ├── Project.fs              #   the project file: the texture/shader libraries, default actor shader and scenario library as s-syntax (`project.manifest`, format 14 with texture resources, the four program DTOs, the fixed `GroundChannels` record, primary/extra map IDs, qualified bindings, sparse per-map paints and zone wind; atomic validated external reload) at the launch working directory (specs 095/114/122/123/124/125/126/127/131/132); its reference `Store` owns the watch state (spec 105)
├── state/                      # app/screen state, the editor-command model, and the engines over the gameplay state
│   ├── Screen.fs               #   kind/transition/input types
│   ├── SharedState.fs          #   engine/any-screen state: GPU context, assets, advents
│   ├── Command.fs              #   undoable editor commands (+ the UndoStack)
│   ├── CueView.fs              #   the cue tree's row model and per-surface cache (spec 105)
│   ├── FrameStats.fs           #   last-completed-frame culling statistics, timing and readout helpers (spec 113)
│   ├── EditorState.fs          #   selection + transient UI state, including the Inspector/cue-row caches
│   ├── GameplayState.fs        #   the gameplay world: zones + scenario library + project store + physics, and the screen's view
│   ├── Undo.fs                 #   the one undo history: apply/undo/commit + the steppers (spec 048), explicit success/empty/refusal outcomes and candidate-state pre-validation (spec 125)
│   ├── ScenarioFork.fs         #   the scenario materialiser both entry points call (spec 078)
│   └── CueEngine.fs            #   the cue engine: advance / tick (spec 046)
├── screen/                     # screens (composed last; consume editor)
│   ├── ScreenManager.fs        #   owns `SharedState` + one stateful struct per screen; carries the typed `ActorShaderReference option` default-actor value between screens (spec 132)
│   ├── MainMenuScreen.fs
│   ├── GameplayScreen.fs       #   gameplay world + view; persists/reloads the format 14 project and holds the typed default-actor reference (specs 095/132)
│   └── SettingsScreen.fs       #   (planned)
├── editor/                     # editor (consumes everything below)
│   ├── Editor.fs               #   orchestration: docking, shortcuts
│   ├── Spawning.fs             #   single entity-creation surface (undo-paired)
│   ├── ShaderUsage.fs          #   cached shader usage discovery and formatted usage lines (specs 124/125/132)
│   ├── Selection.fs            #   selection edits (delete / duplicate), surface/shader and actor/default assignment commits over typed references, family-filtered definition lists, in-place Standard ↔ Grass conversion and library definition CRUD (specs 123/124/125/132)
│   ├── Raycast.fs              #   screen-ray picking math
│   ├── Viewport.fs             #   3D viewport + gizmos
│   ├── Outliner.fs
│   ├── SurfaceEditor.fs        #   per-program editors: Standard/Grass ground (base, four primary channel rows, map controls, roughness/metallic bindings), Window inside, Grass effect rows with 21 Constant/Painted scalars and Add/Remove grass (specs 123/124/127/131/132)
│   ├── PaintTool.fs            #   viewport paint strokes, brush footprint, commit/cancel, per-map Reset Paint/Retry Load and active-stroke guards (spec 127/132)
│   ├── Inspector.fs            #   single editing surface for the selection, including family-filtered layer/part/prop/slot shader pickers, Window-only inside override, actor shader assignment, and the map-selected paint panel driven by channel definitions and declared `Unused` channels (specs 123/124/125/132)
│   ├── ShaderPanel.fs          #   the project Shaders panel: definition list/CRUD, four-program create picker, per-program editor host, default `AnimeActor` selector, usage display and shared previews (specs 124/125/132)
│   ├── AssetBrowser.fs
│   ├── ScenarioPanel.fs        #   the scenarios: a name field + Add, and register/clear/fork/delete per row (spec 070/083)
│   ├── DialoguePanel.fs        #   the dialogue authoring surface (direct write)
│   ├── AdventPanel.fs          #   the milestone list editor (spec 055/082), docked right: a name + Add, and a Remove per row; one Advent step each
│   ├── MiscPanel.fs            #   the Miscellaneous panel (spec 059), docked right: game-wide runtime tuning (fade, culling toggle/stats)
│   ├── SongPanel.fs            #   the Songs panel (spec 087), docked bottom: add music assets to a global mix, a row each with transport/scrub/weight/loop over one master; a SetMix step each
│   ├── SoundPanel.fs           #   the Sounds panel (spec 089), docked bottom: the discovered sounds, a Play/Stop row each + Stop all; a runtime audition surface (no history)
│   ├── CueEditor.fs            #   the cue panel (spec 047) + the inline trigger-cue editor (spec 058); a SetCue/TriggerSet step on the one history
│   └── CueTree.fs              #   shared recursive cue-tree control (spec 047)
├── native/                     # native libs (ImGui + cimgui + backends)
├── test/                       # one <Module>Tests.fs per module (flat), e.g. ShaderLibraryTests.fs and ShaderPanelTests.fs (spec 124)
├── assets/                     # data: glTF, IQM, textures, manifests
├── shaders/                    # data: SPIR-V / GLSL entry points; common/ holds shared GLSL includes (`layered-material.glsl` with the `sampler2DArray` paint sampler and packed `4*slice+channel` bindings, `grass.glsl`, `cel.glsl` for actors only, `static-material.glsl`, `pbr.glsl`, `window.glsl`); the static cel shaders (`static-cel`, `texture-cel`, `layered-cel`, `window-cel`) and `grass-cel` are deleted (specs 123/132)
├── docs/
└── specs/
```

## Clusters

- **`core/`** — dependency-free structural utilities: the slot map, the IQM/glTF
  parsers, and the input snapshot. Everything may depend on it, and it depends on
  nothing above it. This is the "structural core" from `docs/ARCHITECTURE.md`.
- **`physics/`** — the Jolt-backed world wrapped behind a thin F# adapter over
  the `JoltPhysicsSharp` NuGet package. The per-platform native `joltc` library
  (`libjoltc.so`/`libjoltc.dylib`/`joltc.dll`) ships in the `JoltPhysics.Native`
  package and is copied into `runtimes/<rid>/native/` automatically.
- **`render/`** — generic GPU/visual modules (device, buffers, camera, ImGui,
  debug-draw, the debug overlay). Consumes `core/`.
- **`audio/`** — device/CPU audio, no GPU: the `Audio.Context` mixer seam (bring up SDL audio +
  SDL_mixer, load a sound into memory, probe a track, and the playback deck ops — open/play/seek/gain/loop),
  the `AudioAsset` model (class, residency, `SoundHandle`), `Music` (the authored mix + its pure edits
  and the runtime deck rack), and `Sound` (the one-shot voice pool + its play/stop/release ops). Consumes
  `core/` and SDL3; consumed by `world/` (`Assets.scan`) and `state/` (the mix and the pool on
  `SharedState`). Compiled after `render/` and before `world/` (spec 086/087/089).
- **`world/`** — the game domain: entities, zones, the asset records and manager,
  the domain renderers and 2D views, the cue, the scenario library and the
  play-mode systems. Consumes `core/`, `physics/`, `render/`, and `audio/`.
- **`state/`** — app/screen state, the undoable editor-command model, the one
  undo history (`Undo`), and the engines whose effects land on the gameplay
  state (`ScenarioFork`, `CueEngine`). Consumes `world/`.
- **`editor/`** — editor tools. Consumes everything below it.
- **`screen/`** — the screen manager and screens, composed last so a screen can
  drive the editor. Consumes `editor/`.
- **`Shell.fs`** — the app shell: SDL3 + ImGui bring-up, the top-level `run`
  loop, and teardown; composes the rest.
- **`Program.fs`** — `[<EntryPoint>] main` only, delegates to `Shell.run`.

Dependency direction is strictly downward, matching the compile order:
`Program`/`Shell` → `screen` → `editor` → `state` → `world` → `render` →
`physics` → `core` → `SlotMap`. `audio/` sits beside `render/` (both consumed by `world/`):
`world` → `audio` → `core`.

## Naming

- **Files and modules are PascalCase** (`SlotMap.fs` → `module SlotMap`),
  following F# convention. (ocaml-game used `snake_case` files / `PascalCase`
  modules; F# uses PascalCase for both.)
- Each file declares exactly one top-level `module`, matching its filename.
- No namespaces — the flat module namespace matches ocaml-game's `wrapped false`.

## Migration status

The flat layout has fully migrated. Only `Shell.fs` (the app shell and run loop,
split out of `Program.fs`) and `Program.fs` (the thin `[<EntryPoint>]`) remain at
the root; `ImGui.fs`/`ImGuiSdl3.fs` live in `render/`; the game-domain modules
(entities, part motion, zones, asset records, renderers, the cue and the systems) live in
`world/`; and the app/editor state (`Screen`, `SharedState`,
`Command`, `EditorState`, `GameplayState`) plus its engines (`Undo`,
`ScenarioFork`, `CueEngine`) live in `state/`.

Future moves are still applied **lazily** — when a module is next touched, not as
a single restructuring commit.

## Applying it incrementally

- **New module?** Create it directly in its target location and insert it at the
  correct point in the `.fsproj` compile list.
- **Touching an existing module that needs to move?** Move it as part of that
  change.
- **Landing a phase?** Its files go into the cluster shown above, dropping the
  `(planned)` marker from the layout as each is created.
