# Architecture

This is the reference for `Sugoi`'s data architecture, derived from
`odin-game`. The goal is to reproduce odin-game's data-oriented design in F#,
leveraging F#'s structs and the GC rather than fighting them.

## Guiding principles

- Data-driven and cache-conscious: keep related runtime data in contiguous,
  fixed-size arrays of structs.
- No ECS framework — plain structs, slot maps, and procedural systems.
- Generational slot maps for O(1) add/get/free with stale-reference detection.
- Hot-path code is imperative; functional style is welcome off the hot path.
- Separate runtime state from authoring/template state and from the wire
  format.

## Core container: generational slot map

The foundational structure (odin-game `src/slot_map.odin`):

- A slot holds `{ entity, generation, alive, next_free }`.
- A slot map is a **fixed-size array of slots** plus `count` and a `free_head`
  free-list.
- Add/get/free are O(1); deletion reuses indices without index fix-ups, and a
  generation counter detects stale handles.
- `Slots` exposes the backing array as a `Span` so systems scan directly and write
  payloads in place through `&slots.[i]`; `Value` is the only mutable field, so a
  scan cannot desync the free list. Handle-addressed reads and writes go through
  `Get` (by `Handle`: index + generation). Undo restores through `Occupy`, which
  re-occupies a deleted entity's recorded (free) slot and restores its generation; a
  slot unexpectedly taken fails loudly rather than relocating.

```text
for i in 0..<N:
    if slots[i].alive: ...
```

This is the core locality win: per-zone entity storage is inline, not
heap-allocated per entity.

## Entity model

- `Entity_Kind` discriminates `Actor | Environment | Prop | Part | Waypoint | Trigger`
  (`Environment` is retained as a legacy kind value; environment parts now live on layers).
- `Entity_Ref { kind, index, generation, epoch }` is a lightweight handle (not a
  pointer). Deleting bumps the slot generation, so a stale ref fails lookup
  instead of aliasing a reused slot. `epoch` scopes a Part ref to the environment
  **layer** that produced it (0 for other kinds): each layer owns a `PartEpoch` and
  its own parts map, so without it a part ref could resolve against a same-index
  part in another layer. Absence is `EntityRef option` in the F# port, not Odin's
  `NO_ENTITY` sentinel.
- `Entity` is the shared base: `name`, `transform`, `enabled`, `visible`,
  `selectable`, `draggable`.
- Specialized entities compose the base (Odin uses `using entity: Entity`):
  - `Actor_Entity` — renderer pointer, physics, debug flag. An actor's authored
    state also carries its physics mode (`Dynamic`, `Kinematic`, `NoPhysics`) and
    four contact properties (`Mass`, `Friction`, `Restitution`, `GravityFactor`).
    `Dynamic` is a Jolt dynamic capsule; `Kinematic` is a kinematic capsule whose
    cue movement is shape-cast against geometry; `NoPhysics` has no body. New
    placements default to `Kinematic`, and a record without the field (an older
    project) is `Dynamic`. An actor also carries an optional `Shader : Surface.ActorShaderReference option`
    reference to one `AnimeActor` project definition (`specs/125-integrate-actor-shaders`,
    `specs/132-simplify-shader-programs`), resolved into its renderer's `Appearance` on spawn, occupy,
    reassignment and shared-edit refresh. The project's `DefaultActorShader` (`ActorShaderReference
    option`) supplies an explicit reference for newly created actors when set and is never
    retroactive; an unassigned actor renders the fixed diagnostic material with scene-independent
    lighting and blocks registration. An actor definition is exactly `AnimeActor`: no settings and
    no toggles. Actors keep the separate skinned submission path, with `ActorCel` (body and face
    lighting) always and `ActorOutline` for the outline pass; a diagnostic appearance submits no
    outline.
  - `EnvironmentLayer` (`specs/114-environment-layers`, `specs/118-layer-proximity-streaming`) — one placed copy
    of an environment asset: stable `Id`, name, `AssetId`, `Placement` (translation, rotation, positive
    uniform scale), `Settings` (`Visible`, `Collision`, `Streaming`, `Shader`, `PartSurfaces`), `Link` (`Linked` or `Editable`),
    `PartEpoch`, its own `Parts : SlotMap<Prop>` (the imported glTF parts), derived runtime `State`
    (`Unloaded | Loading | Active | Failed | Incompatible`), and runtime-only `Wanted` /
    `ProximityDwellSeconds`. `Streaming` is `Manual of Loaded : bool` (the editor toggle) or
    `Proximity of LayerProximity` (load/unload margins and dwell, evaluated per frame against the
    active zone's bound player and the layer's world AABB from the source's JSON scene bounds).
    `Shader` is the layer's required explicit shader selection (`Surface.StaticAssignment`: an optional
    `StaticShaderReference` plus optional `ParameterOverrides`), inherited by every part and material slot unless they select
    their own. There is no implicit PBR default: an unselected layer, standalone prop or unresolved
    selection renders the engine-owned diagnostic presentation (`StaticDiagnostic`, fixed magenta material),
    while an unselected part or slot with a valid parent is valid inheritance. `PartSurfaces` holds
    layer-owned surface assignments (`Surface.PartSurface`: exact part name, submesh range and whole/slot
    `Assignments`) for the four programs (`specs/123-compose-surface-shading`,
    `specs/124-add-shader-library`, `specs/132-simplify-shader-programs`).
    A definition carries exactly one `Surface.Program`: `Static (Standard of Ground | Window of Inside |
    Grass of Ground * Grass.GrassEffect)` or `Actor AnimeActor` — no lighting selector, no expression
    tree and no actor settings. The Standard/Grass `Ground` is a base (`ImportedBase` or
    `ProjectBase of LayeredTexture`), a fixed four-field `GroundChannels` record
    (`ChannelDefinition = Unused | Blend of Name * Texture option | Independent of Name`), ordered
    `ExtraMaps` (independent-only lanes) and optional roughness/metallic `ScalarBinding`s whose painted
    sources name a `PaintMapId` (`Primary | Extra of Guid`) and channel (`PaintSource`). A `Window`'s
    directional 6–7 m fade applies only to `Gltf.Blend` submeshes; `Overrides.Inside` is honoured only
    when the resolved definition is a `Window`. Layer-scope eligibility evaluates the inheriting scope: a
    mixed layer is eligible when
    at least one inheriting submesh supports the fade, independently selected children are excluded, and an
    entirely opaque known scope rejects the fade. Editing, registration, reload and deferred geometry diagnostics share one eligibility rule:
    explicit whole/slot fade selections are targets, parameter-only overrides inherit their parent scope, a
    missing material slot or unavailable layout defers, and a child shader-ownership change revalidates the
    affected parent scope. Assignments are validated; unresolved targets and missing
    material slots are kept and reported rather than dropped, including parameter-only overrides,
    for both environment parts and standalone props. An assignment whose part key matches multiple live
    parts is ambiguous: it never binds to any of them (all inherit their layer selection), reports an
    ambiguity diagnostic and refuses new edits. Eligibility, shared-edit and reload validation use the
    same unique-part lookup as rendering, so an ambiguous override is retained for recovery but ignored
    when evaluating parent eligibility or target geometry. Deleting or renaming one of two ambiguous twins keeps
    the authored key on its original identity and refreshes the remaining target, which then resolves
    uniquely; the Inspector exposes both missing and ambiguous entries for removal. Part identity and
    assignment lookups (`EnvironmentLayer.buildPartLookup`) are built once per attach pass or
    membership change and shared by resolution, diagnostics and the Inspector, so resolving n parts
    stays linear. Explicit part deletion removes its owned entry
    atomically and undo restores it; a source asset that temporarily loses a part keeps its entry
    unresolved. Part material indices are the asset's glTF material indices — re-exporting an asset
    can renumber them, so slot assignments must be reviewed after re-export. Eligibility checks only
    newly introduced fades, so an unresolved existing slot cannot block unrelated edits or its own
    removal. Derived resolved slices live on `EnvironmentRender.Slice` (placement-owned, refreshed by
    `world/SurfaceResolver.fs`) and never mutate shared submeshes; entirely unassigned slices share
    `Array.empty`. Surface diagnostics identify the scenario (known through scenario materialisation,
    staging and project decode), zone, owner, assignment scope (`Whole` or `Slot N`), the named
    definition (`Whole > Shader '<name>': reason`) and cause, so identically named owners in separate
    zones and scenarios stay distinct. Unloaded layers keep authored settings
    and resolve when they next attach; restoring
    a deleted part on a non-active layer restores authored state only, and standalone prop state
    (including surfaces) is preserved through staging by `Zone.spawnPropState`. Destroying a layer's
    attachments resets the environment batch, so a replaced editable source cannot retain stale draw
    groups even when a reused vertex-buffer handle collides with the previous revision.
    `PartMotions` maps exact part names to authored motion definitions
    (`Slide` offset or `Swing` axis/degrees, `world/PartMotion.fs`) relative to each part's authored closed
    pose; definitions are validated (`0 < |degrees| < 180`), survive rename/duplicate/reset/link changes,
    and are persisted with the project (`specs/122-part-motion`).
    A zone holds an ordered compact array of layers; inactive zones are not requested, streamed or pinned.
  - **Project shader library** (`core/ShaderLibrary.fs`, `specs/124-add-shader-library`, `specs/125-integrate-actor-shaders`, `specs/132-simplify-shader-programs`) — the project-owned
    ordered map of reusable `ShaderDefinition` values (`Name`, `Program`), shared by every scenario and
    zone. Definitions are trimmed case-sensitive unique names, each carrying exactly one of the four
    programs (`Standard`, `Window`, `Grass`, `AnimeActor`); they never reference one another. Names are
    validated by round-tripping through Prime's manifest S-syntax codec, so untrimmed names, control
    characters, embedded double quotes and atoms that parse as numbers or comments (for example `#1` or
    `;Glass`) are refused on create, duplicate, rename and decode. Names containing `##` are also refused
    because ImGui labels reserve it as the display/id separator. `StaticShaderReference` resolves only to
    a `Standard`, `Window` or `Grass` definition and `ActorShaderReference` only to an `AnimeActor`
    definition, with a diagnostic naming the definition and the target family. A definition keeps its
    program, and the only conversion is in-place `Standard ground ↔ Grass` (`Grass` conversion supplies
    `Grass.defaultEffect`; removing grass discards only the `GrassEffect`; `Enabled = false` is not a
    conversion) — grounds, channel definitions, bindings and paint are preserved. There is no `Lighting`
    choice, no expression tree, no `ActorSettings` group and no `requiredPrograms` projection; static cel
    rendering and the cel grass variant are deleted, and `Surface.Technique` is the single technique list.
    `DefaultActorShader` names an optional `AnimeActor` default and counts as a use. Live and saved actors
    participate in usage discovery with placement identity, rename rewriting, deletion protection and
    validation; the default and every actor reference are rewritten atomically on rename and validated
    before mutation, including history undo/redo against current live/gameplay-created actors. Zone history steps
    record the zone incarnation and the exact actor set they may remove, so undo/redo refuses after gameplay
    recreates a zone or leaves unrelated actors in a zone the step would destroy. Layer/prop/part/slot assignments store references plus
    nearest-scope `Overrides.Inside`, so a shared edit updates every inheriting use while local overrides
    and explicit selections stay independent. Definition edits validate against live and registered uses
    before mutation; rename rewrites every live and registered reference atomically; delete is refused while
    any use remains. No runtime shader compilation is added.
  - `Prop_Entity` — a placed prop: collision data, render-transform cache, water
    params, and reference-based surface assignments (`Surfaces : Surface.Assignments`) for standalone props;
    a standalone prop requires its own explicit selection.
    Environment parts reuse the same shape and add a runtime-only `PartRuntimePose` overlay
    (`HasPose`/`Pose`); their snapshots keep `Surfaces` empty because the owning layer's
    `PartSurfaces` is authoritative. `Entity.effectiveTransform` is the pose physics, rendering and picking use. While
    a part moves its Jolt body is a sensor; completion clears the sensor and restores the solid body in
    place, reusing its identity for translation/rotation (rebuilds are decided from the authored part and
    layer scales, never from decomposed world-transform equality).
  - `Waypoint`, `Trigger` — compose the base like the rest, carrying no renderer,
    collider, or asset binding. A waypoint adds the ref of the waypoint its chain
    continues at; a trigger adds its volume, prompt, and three authored event cues
    (`Cues`: enter, exit, interact; `Fin` is empty). There is no separate interactable
    flag: a trigger is interactable exactly when its interact cue is not `Fin`.
- A part is addressed by `EntityKind.Part` into its owning layer's parts map,
  scoped by the ref's `epoch` against the layer's `PartEpoch`, so layer churn never
  touches the zone's placed props/actors and a stale part ref cannot alias another
  layer's part. Linked layers materialise their parts from the source asset;
  editable layers keep authored part edits and are validated against the source
  (becoming `Incompatible` when a part lookup fails).

## Zone = world container

`Zone` owns one playable area: `actors`, ordered environment `Layers` (each owning
its own `Parts` map), `waypoints`, `triggers`, plus inline global settings (wind,
lighting, skydome, ocean). Zones are heap-allocated; their entity collections are
fixed-size inline arrays, while the layer array grows on demand. A zone's authored
**light** (`specs/043-zone-light-settings`) and **sky** (`specs/092-zone-skydome`) are
set today; wind and ocean are still to come. Layer commands (`LayerAdd`, `LayerRemove`,
`LayerTransform`, `LayerRename`, `LayerSettingsSet`, `LayerLinkSet`, `LayerReset`) are
undoable; add/remove/reset are state-level so source pinning and residency are
reassessed on both directions (`specs/114-environment-layers`).

A zone also owns its motion runtime (`specs/122-part-motion`): a compact `ActiveMotions` array plus
`ActiveMotionCount`, holding only moving parts. `Zone.advancePartMotions` walks that array (an idle zone
returns immediately), interpolates each motion from its captured start pose to the absolute target, syncs
the body and marks the environment batch dirty. Completion, cancellation, layer link changes, layer
unload/reset/delete, part deletion, play/edit transitions and zone switches clear runtime poses and
restore solid authored collision. Motion tokens come from a session-wide allocator on `GameplayState`
(`NextPartMotionToken`), so a zone recreated under the same name cannot match an old waiting cue.

Two zone containers exist on purpose:

- `Zone_Map` — runtime. `Slot_Map(^Zone)` + an `active` index ("which zones
  exist, which is active").
- `Zone_Registry` — **retired** (`specs/079-scenario-owned-zones`). A zone's **staging** — its environment asset,
  the environment's parts, its light and its placed props — now rides with a **scenario** (`world/ScenarioZone.fs`),
  so the separate store and its editor panel are gone. A zone is addressed by a **name** (`string`), not a closed
  union, and a zone that is named but not present is created by a fork.

In the F# port the runtime container is folded into the gameplay screen: zones live
in a `Dictionary<string, Zone>` keyed by their **name** — a zone is addressed by a name, as an actor or a
waypoint is (`specs/079-scenario-owned-zones`; the closed `Place` union retired) — with `ActiveZone : string`
naming the active one. A zone is either **present** (it has an entry in the map) or **absent**; the
active zone is always present (zones are addressed by name and never bulk-iterated, so a
slot map buys nothing). Only the active zone's bodies are attached to the one shared
physics world: a switch detaches the outgoing zone with `BodyInterface.RemoveBody`
and re-attaches the incoming one with `AddBody`, then re-optimises the broadphase, so
inactive zones neither collide nor integrate without rebuilding any shape or body.
Deleting a zone destroys its bodies and releases its GPU resources, unloading each layer source through
the asset manager unless another present zone still references that asset id. The active zone's
distinct layer sources are pinned; inactive zones' sources remain referenced but LRU-evictable. The player
designation is held per zone; the **undo history is one**, on the gameplay screen
(`specs/048-unified-undo-stack`), because a zone move, an add and a delete are steps on the same timeline
as an entity edit — and a command names the **zone** it acts on (`specs/077-commands-carry-zone`), so a step
acts on its own zone rather than the active one and a batch may span zones. A cue drives the same world from its zone ops (`specs/062-zone-cue-ops`, trimmed by `specs/079`): it switches to a present
zone (`SetZone`) and makes a present zone absent (`RemoveZone`); bringing a zone in **with its staging** is a
scenario fork now (below), so the old `AddZone`/`PreloadZone` retired with the Zone Registry. A cue zone
change is a runtime effect (not an undo step), and each op is a no-op on a zone it cannot act on, so a cue is
safe to run more than once. The cue also drives the **cast** (`specs/072-actor-name-addressing`,
`specs/073-cue-actor-by-name`): `AddActor` brings an actor into a named place as a **new** actor, built from a
**discovered actor asset** and given a typed **name**, at a named waypoint — a name is a label, not an identity, so
a re-run places a second actor — and `RemoveActor` takes her out of a named place. Every actor cue op (the
lifecycle pair, the blends and the motion ops below, and the player toggles) addresses its actor by a plain
**string** — her `Name` — in an explicit **place** (`specs/075-cue-zone-selector`), resolved within that place's
zone by the same name scan a waypoint or trigger name uses, with no role on the actor and no index. The editor's
actor chooser offers the op's own place's live actors, and the clip/morph choosers read the chosen actor's asset.
An actor op resolves its actor by name **once**, when it begins; its in-flight `…State` (a move, a turn, a blend)
carries the resolved slot handle and place, so each tick is an O(1) slot-map lookup rather than a fresh scan, and
the op stays on the actor it began with (`specs/074`).
Part-authored motion (`specs/122-part-motion`) is driven by `OpenPart` (place, layer, exact part name,
duration), `ClosePart` (same, closing), and `SetPartOpenness` (same plus a 0–1 openness, confined to
range). Each resolves zone → first matching layer → unique exact live part → authored definition; a
missing zone/layer/part, duplicate part name, static part or non-resident layer is a reported no-op that
the sequence continues past, and a non-finite duration/openness is rejected before any motion starts. A
positive-duration op begins a zone-owned motion and yields the run-state `PartMotionState(op, place,
token)`; the wait finishes when that token is no longer active. Stationary targets and duration ≤ 0 settle
immediately and stay solid. `Parallel` moves leaves concurrently and reverses both together; each sliding
bypass pair operates only one leaf (moving both swaps their closed positions), while hinged double doors
use `Parallel` (`specs/122-part-motion`).

`specs/074-retire-cast` then retires the cast outright:
the look vocabulary, the slot → asset binding, the Cast panel and the roster itself leave the game, and a
portrait line's speaker becomes a plain **string**, resolved to her actor asset by name in the asset
manager. Like the zone ops, each is a runtime effect and a no-op on state it cannot act on.
A third cue family drives an actor's motion and animation (`specs/066-actor-motion-cue-ops`): the blends fade
a clip or morph slot's weight over a duration (in the actor's own zone, active or not); the movement ops walk
an actor along a waypoint chain or turn her in place — **physics-driven** (the op writes the body's velocity
and facing and lets Jolt resolve it), so they act only while her zone is the active one, and an obstructed
move stops where the collision leaves it; and the player toggles bind or clear her as the zone's player
(the runtime form of the editor's "Set as Player"). The trigger toggles and `Print`
(`specs/067-print-trigger-cue-ops`) arm or disarm a named trigger in a named place — the runtime form of the
Inspector's Enabled checkbox, a no-op on an absent place or an already-set flag — and write a developer-facing line to
the console. A **scenario owns its zones** (`specs/079-scenario-owned-zones`): it carries each zone's **staging**
(environment, light and placed props) as well as its narrative entities, so `ForkScenario` (`specs/078-fork-scenario`)
**ensures** each zone by name — creating and staging an absent one, or restaging a present one — **appends** its
entities, and forks its cue beside the rest, as a runtime effect. Odin's other scenario ops
(`InlineScenario`/`ClearScenario`) and the camera-follow / interactions toggles remain the deferred cue families.

## Systems

Systems are plain procedures that take `zone`/`screen`/`shared` + `dt` and
mutate data in place. The reference's loop, `play_mode_systems_update`, chains them in a
fixed order:

```text
player_input → gravity → physics → animation → sway → trigger →
interaction → exposition → camera_follow → collider sync → clock → cue
```

The port follows this for the systems it has, with one deliberate deviation: the actor step —
blend the pose, then sway it (spec 091) — runs **last in `update`, after `cue`**, because a cue op
sets clip weights (`PlayClip`) and the blend has to see the weights the frame has just set. The
sway travels with it rather than sitting between `animation` and `trigger`: one pass over the pose,
not two.

Iteration is direct scan loops over the fixed arrays — no component registry or
archetypes.

## State management

- `Shared_State` holds state the engine itself, or more than one screen, may read: the GPU
  context, the asset manager and the named `advents` (the recorded milestone names, a string set). The test is
  **readership** — a member is here because something outside the gameplay screen needs it (the
  engine reads the GPU context; a journal or inventory screen may present a character and the flags),
  not because it is authored or persisted.
- `Screen_Manager` owns `Shared_State` plus one stateful struct per screen,
  with init/activate/deactivate/update/draw per screen.
- `Gameplay_Screen` owns the gameplay world and that world's configuration — the `zones`, the
  `scenarios` library the editor files a scene under (each scenario carrying its zones' staging) and the physics
  world their bodies attach to — beside its own runtime state: the `camera` and render buffers (view), the
  `cue` run, `dialogue`/exposition, `interactable_trigger`, `editor` and `fade`, plus the
  locomotion/`camera_follow` hot paths and `clock`. Hot/cold fields are grouped.
- The optional **in-process MCP editor server** (`specs/108`, `docs/MCP.md`) follows the same
  ownership rule: the transport host (`mcp/Server.fs`) and the frame-thread queue (`mcp/Service.fs`)
  are created by `Shell.run` only when `--mcp` is passed, never as module globals. Transport threads
  only enqueue requests; `Shell` pumps the queue before `ScreenManager.update` while editing on the
  gameplay screen, and every call goes through the editor write paths, the one undo history and the
  active-zone/selection rules. It exposes no play, runtime, audio or camera control.
- **Module-level mutable state is not used** except for the one deliberate process-global report sink,
  `core/Diagnostics.fs`. Screen/editor caches live on `GameplayState`/`EditorState`, the debug overlay's
  cached display state lives on `ScreenManager`, the project persistence/watch state is a reference-typed
  `Project.Store` on `GameplayState`, asset-load timing is a fresh per-load object owned by the asset
  loader's cursor, and the one-time image-library preload is explicit startup initialisation. Immutable
  constants and mutable fields on owned instances are unaffected (spec 105).

## Persistence

The scenario library is written and read **automatically** (`specs/095-scenario-persistence`) as a single
s-syntax file, `project.manifest`, at the launch working directory: `world/Project.fs` holds a serializable record
tree mirroring the authored types and converts at that one boundary (Prime's symbolic converter, so no JSON — it
maps records, unions, options, collections and `FDeque` directly, but `Vector3`/`Quaternion` and its own ordered
map are flattened). Writes are atomic (`.tmp` + rename) and happen when the library changes, including the undo or
redo of a change; the file is read once at startup and, **while editing**, polled for an external change
(`specs/096-external-reload`) — an edit made outside the game, by the author or an agent, is picked up within a
fraction of a second, the game's own writes are recognised and never reloaded, and a damaged or deleted file leaves
the running library alone (play itself does no file I/O). A missing file is not an error; a damaged one at startup is
reported and leaves an empty library. The format is version 14 (`specs/132-simplify-shader-programs`): top-level
`Shaders` carries the project shader definitions as `{ Name; Program }` with `ProgramDto = Standard of GroundDto
| Window of Vec3Dto | Grass of GroundDto * GrassDto | AnimeActor`, a ground's base, `PrimaryName`, ordered
`ExtraMaps` (independent-only lanes) and four-field `Channels : GroundChannelsDto`, all 21 grass scalars as
tagged `GrassBindingDto`s, `DefaultActorShader` names the optional `AnimeActor` default, `LayerDto.Settings.Shader`
is the required layer selection, `LayerDto.Settings.PartSurfaces` and `PropDto.Surfaces` carry reference-based
assignments with optional inside overrides, `PropDto.Paints`/`PartPaintDto.Paints` carry the sparse map-keyed
paint set (`MapPaintDto` per present `PaintMapId`), `ActorDto.Shader` carries an actor's optional definition
reference, and `LayerDto.PartMotions` remains. Decode validates names, programs, channel definitions, map IDs,
qualified bindings, the default, actor references, parameters and mandatory layer/prop selections; every
version other than 14 is rejected with `project: unsupported version N (expected 14)` (there is no legacy
reader); the shipped `project.manifest` is format 14 and carries the Midori School definitions (`Standard`,
`SchoolGlass` as `Window`, `Grass` with its channel definitions and painted primary bindings, `ActorStandard`
as `AnimeActor`) plus the bundled default. Scenario registration validates
the live scene's mandatory selections and actor references through both the editor and MCP before filing it,
leaving the registered scenario and manifest unchanged on refusal. The project snapshot is
`(Shaders, DefaultActorShader, Scenarios)`; startup transfers all three together.
External reload is atomic: read → decode → validate project → validate live and registered uses → accept
or reject; only an accepted reload advances the persistence tracker, so a rejected external edit is never
overwritten on disk, and acceptance replaces the library/default/scenarios and clears undo history and editor drafts;
settings-only/default/actor-reference reloads skip static surface resolution unless a static preview or
draft requires cancellation.
Shared library edits and external reloads use one validation policy: only uses whose effective definition
changed are checked for references, overrides and known-target fade eligibility (live and registered
scenarios whose asset is resident), so independent children are excluded from unrelated parent changes,
unavailable geometry defers, and unrelated existing authoring errors do not block other work; external
reload also validates every incoming resident scenario assignment. A pending write retry is
blocked while an external change is rejected or unreadable and resumes only on a later deliberate edit.
An assignment accepted while its geometry was unavailable is validated again when the layer attaches,
reporting an incompatible selection while preserving it as authored; undo may therefore restore such a
historical state without throwing. Accepted external reloads refresh affected live slices, discarding any
uncommitted preview before clearing editor drafts; settings-only reloads do not re-resolve static surfaces
without an active preview.
Runtime/player save state is
out of scope, and only the scenario library is persisted — the cast and zone registry were retired (`specs/074`,
`specs/079`).

## Assets

`Asset_Manager` holds `actors`, `environments`, `props` (dynamic arrays) plus an
LRU model cache and async loader. Assets are scanned from disk at startup and
parsed from s-syntax manifests, keyed by `id`.

## Scenario & Cue (the cue *is* its run)

- `Scenario_Library` → `Scenario` = fixed zones of authoring data plus a
  `cue_root`. Scenarios are immutable at runtime (heap maps, off hot path). It lives on the
  **gameplay screen** (`specs/070-scenario-library`): a scenario is a plain **string name** and the contents are
  keyed by it in `world/ScenarioRegistry.fs`, an ordered map (Prime's `OMap`) iterating in the order names were
  added — there is **no closed vocabulary**, so `world/Scenario.fs` is retired (`specs/083-scenario-strings`).
  A scenario holds every present zone as a ref-free `ScenarioZone` (`world/ScenarioZone.fs` — a zone's **staging**
  and its **narrative entities** as arrays of authored states: actors, waypoints with their chains by index, and
  triggers; deliberately **not** the `ZoneContents` a delete carries, which keeps zone-scoped refs) and the cue. Its
  zones carry their staging (`specs/079-scenario-owned-zones`), and the contents carry no active place: that is the
  place's or the runtime state's.
  Adding, deleting, registering or clearing one is a step on the one undo history. **Running** one is **forking** it into the scene
  (`specs/078-fork-scenario`): `state/ScenarioFork.fs` appends the scenario's entities into its places (creating
  absent ones from the Zone Registry's template, without entering them) and returns the commands that reverse them,
  so the **Scenario** panel's **Fork** control is one undoable step while the `ForkScenario` cue op is a runtime
  effect that forks the scenario's cue beside the running one. A fork is deliberately non-idempotent — duplicates
  are the author's to avoid — and refuses, with a log and no change at all, when a target zone lacks room.
- `Cue` (`world/Cue.fs`) is **one type that is both the vocabulary and the run** —
  the control flow (`Sequence`/`Parallel`/`Fork`/`Loop`), the leaves, and the terminal
  `Fin`. It is an immutable value, and advancing it returns the next value, so the
  cue on the screen shrinks as it runs, down to `Fin` — what a finished cue is, and
  where it then rolls. There is no authored cue kept beside a run, no `CueState`
  union and no `state_map`: the reference's template/runtime split was measured and
  retired (`docs/CUE_MODEL_DECISION.md`, `specs/046`).
- A cue arrives at a running one by **fork** — it runs beside it. There is no join
  and no splice.
- A **trigger owns three authored event cues** (`TriggerState.Cues`: enter, exit, interact;
  `Fin` is the canonical empty cue). Each is drawn inline in the Inspector (`On enter`, `On exit`,
  `On interact`), and fires by forking into the screen's running cue (`specs/058-trigger-cue`,
  `specs/121-trigger-event-cues`): enter on the rising edge of "player inside", exit only on a
  real departure (enabled trigger, live player, player now outside), and interact on the
  interact-key press for the nearest trigger whose interact cue is non-`Fin`. A trigger is
  interactable exactly when its interact cue is non-empty; there is no separate interactable flag.
  Enter and exit fire for any enabled trigger regardless of its interact cue. The authored cue is
  never consumed, so the same trigger fires again on re-entry.
- Trigger occupancy (`Trigger.Triggered`) is runtime-only and never authored or persisted.
  Disabling a trigger, losing or changing the player designation, stopping play, or switching the
  active zone clears occupancy silently without firing an exit cue; re-enabling or resuming with
  the live player inside counts as a fresh entry (`Systems.resetTriggers` and the zone's observed
  `TriggerPlayer` handle implement these boundaries).
- The cue lives on the **gameplay screen**, not in `Shared_State` — a cue spans
  zones, so it cannot be a zone's, and it is not cross-screen state either.
```mermaid
graph TD
    SM[Screen_Manager] --> SS[Shared_State]
    SM --> GS[Gameplay_Screen]
    SS --> AM[Asset_Manager]
    SS --> ADV[Advent_Set]
    SS --> CAST[Cast_Members]

    GS --> ZONES["zones: Dictionary(string, Zone)"]
    GS --> SL[Scenario_Library]
    GS --> ACTIVE["active zone"]
    GS --> C["cue: Cue"]
    ZONES --> Z[Zone]

    Z --> SA["actors: Slot_Map(Actor_Entity)"]
    Z --> LAYERS["layers: EnvironmentLayer array"]
    Z --> SW["waypoints: Slot_Map(Waypoint)"]
    Z --> ST["triggers: Slot_Map(Trigger)"]
    Z --> AM["active motions: compact ActivePartMotion array"]

    LAYERS --> ENV["layer: EnvironmentLayer (Id, AssetId, Placement, Settings, Link, PartEpoch, State)"]
    ENV --> SP["parts: Slot_Map(Prop_Entity)"]
    ENV --> PM["PartMotions: Map(string, PartMotionDefinition)"]

    C --> CQ["the vocabulary and the run — one type"]
    C --> CF["Fin: what a finished cue is"]
```

## F# port decisions

- **Slot map** → a generic sealed class holding a fixed `Slot` array plus the
  free-list head and count, mutated in place. It is deliberately *not* an
  immutable struct: copies would desync from the shared storage. `Slot`/`Handle`
  stay `[<Struct>]`, `Slots` is a `Span` (payload writes go through it), and `Get`
  returns a `byref` into the payload for handle-addressed access.
- **`using entity: Entity`** → no struct inheritance in F#; model as a nested
  `Entity` field inside each specialized record. The kinds that carry something
  derived (a body, a renderer) or runtime (a trigger's occupancy and observed-player handles) also nest
  their **authored state** as a record of its own — `ActorState`, `PropState`,
  `TriggerState` — so an undo payload is that record's type and cannot hold a
  resource, and producing a live entity from it is the one place per kind that
  rebuilds them.
- **Inline `[N]u8` strings → `string`.** The runtime `Entity.name` in odin-game
  is already a heap `string`; the fixed `[N]u8` fields appear only in
  `Waypoint`, `Trigger`, `Zone`, cue/scenario templates, and the `Project_*`
  DTOs — i.e. editor/authoring/serialization data, not the per-frame hot path.
  So the port uses `string` everywhere and drops the fixed-size byte arrays.
- **DTO serialization** → `System.Text.Json` (with converters/attributes) or
  `FSharp.Data`. Keep the DTO-vs-runtime-model separation.
- **Systems** → top-level `unit`-returning functions mutating
  `Zone`/`GameplayScreen`/`SharedState`, called with `do`. This matches the
  AGENTS.md guidance.
- **Zone containers** → the runtime container is a name-keyed
  `Dictionary<string, Zone>` on `GameplayState` with an `ActiveZone` name (not a
  `Zone_Map` slot map: zones are addressed by name and never bulk-iterated). A zone's staging lives with the
  scenario that authors it (`specs/079-scenario-owned-zones`); the old `Zone_Registry` is retired.
- **Jolt ownership** → `PhysicsSystem` holds only *raw pointers* to the object-layer
  pair filter, broad-phase interface, and object-vs-broadphase filter, so the `World`
  must keep their managed wrappers (and its `PhysicsSystemSettings`) alive as fields.
  If the GC finalises them, native collision silently stops and dynamic bodies fall
  through all geometry. Shapes are different: a body ref-counts its shape natively, so
  a shape wrapper may be collected once the body exists.

The locality to preserve is the slot maps and fixed-size struct arrays — not
inlined strings.

## Failure routing (programmer error vs user-reachable state)

`specs/080-user-path-hardening` draws the line the *Fail Loudly* principle implies but did not spell out. Every
failure is routed by one question: **can only a programming error produce this state?**

- **Yes** → fail fast. Stale slot handles, a double free, `Occupy` on a taken slot, and a broken internal
  invariant keep their `failwith`/`invalidOp`/`assert`. These are bugs, and the failure is the point.
- **No** — authored content, a scene, an asset file, or a play session can reach it → handle it without ending
  the run, in one of three ways:
  - **perform nothing + report** — the cue engine's existing contract, extended to the camera ops, the history
    runner (a recorded step whose place a runtime cue has since removed is skipped and reported), and the
    creation surfaces (a create at a fixed capacity is refused and reported).
  - **skip or degrade + report** — the asynchronous asset path's contract, extended to the eager asset scan (a
    malformed asset is omitted and the scan continues) and to a missing font (text is disabled).
  - **report + controlled teardown** — the frame loop and the entry point: an unexpected failure names the
    operation that failed and ends the run through the normal teardown, rather than aborting silently.

Reports use the one-line `eprintfn` convention (see `state/CueEngine.fs`), emitted once per event and never per
frame. **Cue undoability** — whether a cue's runtime effects become history steps — is deliberately *not* part
of this boundary and remains a separate design question.
