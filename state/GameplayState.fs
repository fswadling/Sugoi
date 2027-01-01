module GameplayState

// Per-screen gameplay state. A struct; owns the gameplay world and that world's configuration —
// the zones (a name-keyed map with exactly one active zone) and the physics world their bodies
// attach to — beside the
// screen's own runtime state (camera + render buffers, dialogue, the cue run, editor/play state).
// The test for what belongs here is readership: a member is the gameplay screen's (and its editor
// layer's) when nothing else reads it. Device-level render resources (pipelines, formats, depth
// target) live on `SharedState`, not here. A zone's name is its identity and its key; `activeZone`
// is one dictionary lookup, done once per frame by the hot paths.

open System.Collections.Generic
open System.Numerics
open Command
open Entity
open SlotMap
open ZoneTemplate

[<Struct>]
type GameplayState =
    { mutable Camera : Camera.Camera
      mutable DebugDraw : DebugDraw.DebugDraw
      mutable GizmoDraw : DebugDraw.DebugDraw
      // The game's 2D layer (spec 038), held as the two debug drawers are: a per-screen
      // renderer the screen draws with. It owns the pipeline, the batch and the font.
      mutable Ui : Ui.Ui
      // The shared skydome resource (spec 092), held like the UI: a device-lifetime sphere the screen
      // draws the active zone's sky with. The authored value itself lives on the zone.
      mutable Skydome : Skydome.Skydome
      // The dialogue state (spec 038): the screen's, not a zone's, so a zone switch does
      // not clear it. Runtime only — never authored, never persisted, never on an entity.
      mutable Dialogue : Dialogue.Dialogue
      // The gameplay state's zones, keyed by their name (spec 079). A zone is either present (it has an
      // entry here) or absent; the active zone is always present.
      Zones : Dictionary<string, Zone.Zone>
      // The scenario library (spec 070; a string-keyed ordered library since spec 083): the contents captured
      // under each scenario, keyed by its name. Only the gameplay screen and its editor read it. Mutable because
      // a change produces a new library value.
      mutable Scenarios : ScenarioRegistry.Registry
      // The project shader library (spec 124): definitions shared by every scenario and zone.
      // Authoritative here; every live zone carries the same reference for slice resolution.
      mutable Shaders : ShaderLibrary.ShaderLibrary
      // The project texture library (spec 126): named resources shared by shader definitions.
      mutable Textures : TextureLibrary.TextureLibrary
      // Runtime startup source snapshot, GPU representations and resource bindings.
      mutable TextureStore : ProjectTextures.Store
      // GPU paint textures and layer arrays (spec 127), opened with the project.
      mutable PaintStore : PaintStore.PaintStore option
      // The project's default actor shader reference (spec 125, typed spec 132); None means no default is designated.
      mutable DefaultActorShader : Surface.ActorShaderReference option
      // The project file's persistence/watch state (spec 105): a reference store owned here so copies of
      // this struct share one watch state rather than forking it.
      Project : Project.Store
      // The physics world: one Jolt world shared by every zone (a zone keeps only its body→entity
      // map), owned here beside the zones because only the gameplay screen simulates. A zone never
      // holds it — `Zone.*` receives it as a parameter, so there is one world for the whole game.
      Physics : Physics.World
      // The runtime cast (spec 072): resolving which actor plays a character is a name scan over the present
      // places, not an index (`tryActorByName` below). There is no map to keep exact.
      mutable ActiveZone : string
      mutable Editor : EditorState.EditorState
      mutable Editing : bool
      mutable Follow : Systems.CameraFollow
      // The interactable trigger the player was last inside: what an interact prompt is
      // shown for. Runtime state, set by the trigger system each play frame, never
      // authored, and never read while editing. A `voption`, like `Zone.Player`, so
      // re-answering it every frame allocates nothing.
      mutable InteractableTrigger : EntityRef voption
      // The cue (spec 046): the run itself — an immutable value that shrinks as it is stepped, down
      // to `Fin`, which is what a finished cue is and where it rolls. The screen's, not a zone's, so
      // a zone switch does not disturb it. `PlayTime` is play-mode time, advanced only by the play
      // chain, so an edit freezes it and Play resumes a cue rather than leaping it forward (FR-002).
      mutable Cue : Cue.Cue
      mutable PlayTime : float
      // Session-wide monotonic allocator for active part-motion tokens (spec 122); never reset with a zone.
      mutable NextPartMotionToken : uint64
      // The screen's fade level (0 = the game view untouched, 1 = fully black). Screen-scoped and
      // runtime-only: a zone switch does not touch it, and it is never authored, persisted, or a step
      // on the undo history. The cue ops FadeOut/FadeIn will drive it when they arrive.
      mutable Fade : float32
      // The active zone's distinct layer sources are pinned. Cached against the zone name and its
      // layer-membership revision so an unchanged set performs no pin refill.
      mutable PinnedZone : string
      mutable PinnedRevision : uint64
      mutable PinnedSources : string array
      // Global runtime grass quality (spec 129; session-only, default High, not persisted).
      mutable GrassQuality : Grass.Quality
      // Runtime wind clock advanced every frame (editing and playback) for shared zone gust motion.
      mutable GrassWindTime : float32
      // Active benchmark preset (spec 129; runtime only): selects early/final grass feature switches.
      mutable GrassBenchmark : Benchmark.Preset option
      // Last-completed-frame culling statistics (spec 113); counts written by renderScene, timing by Shell.
      mutable FrameStats : FrameStats.FrameStats }

/// The name of the zone the game starts in (spec 079; replaces `Place.start`). The runtime world starts
/// with it present and empty.
let startZone = "start"

let create (debugDraw: DebugDraw.DebugDraw) (gizmoDraw: DebugDraw.DebugDraw) (ui: Ui.Ui) (skydome: Skydome.Skydome) : GameplayState =
    let zones = Dictionary<string, Zone.Zone>()
    let start = Zone.create ()
    start.Library <- ShaderLibrary.empty
    zones.[startZone] <- start
    { Camera = Camera.create (Vector3(0.0f, 3.0f, 6.0f)) Vector3.Zero
      DebugDraw = debugDraw
      GizmoDraw = gizmoDraw
      Ui = ui
      Skydome = skydome
      Dialogue = Dialogue.empty
      Zones = zones
      Scenarios = ScenarioRegistry.create ()
      Shaders = ShaderLibrary.empty
      Textures = TextureLibrary.empty
      TextureStore = ProjectTextures.emptyStore ()
      PaintStore = None
      DefaultActorShader = None
      Project = Project.createStore ()
      Physics = Physics.create ()
      ActiveZone = startZone
      Editor = EditorState.create ()
      Editing = true
      Follow = Systems.createFollow ()
      InteractableTrigger = ValueNone
      Cue = Cue.Fin
      PlayTime = 0.0
      NextPartMotionToken = 0UL
      Fade = 0.0f
      PinnedZone = ""
      PinnedRevision = System.UInt64.MaxValue
      PinnedSources = [||]
      GrassQuality = Grass.High
      GrassWindTime = 0.0f
      GrassBenchmark = Option<Benchmark.Preset>.None
      FrameStats = FrameStats.empty }

// The active zone (one dictionary lookup).
let activeZone (state: GameplayState) : Zone.Zone =
    let mutable zone = Unchecked.defaultof<Zone.Zone>
    if state.Zones.TryGetValue(state.ActiveZone, &zone) then zone
    else invalidOp (sprintf "activeZone: '%s' is not present" state.ActiveZone)

// Drop a Part/layer selection left dangling by a layer removal/reset or a streaming unload (spec 114/117/118).
// Actor/Prop selections are left alone — a stale one can resolve again on undo/redo. `SelectedLayer` stays
// selected while the layer still exists.
let dropStaleSelections (state: byref<GameplayState>) : unit =
    let mutable zone = Unchecked.defaultof<Zone.Zone>
    if state.Zones.TryGetValue(state.ActiveZone, &zone) then
        let stalePart =
            match state.Editor.Selection with
            | Some ref when ref.Kind = EntityKind.Part ->
                if not (Zone.isAlive zone ref) then true
                else
                    match Zone.tryLayerForPart zone ref with
                    | ValueSome layer -> not layer.Wanted
                    | ValueNone -> false
            | _ -> false
        if stalePart then
            state.Editor <- { state.Editor with Selection = None; Drag = None }
        match state.Editor.SelectedLayer with
        | Some layerId when (Zone.tryLayer zone layerId).IsNone ->
            state.Editor <- { state.Editor with SelectedLayer = None }
        | _ -> ()

// ── The runtime cast (spec 072, spec 075) ──

// Resolution is per zone now: a cue op names its place and resolves the actor there with `Zone.tryActorByName`
// (`state/CueEngine.fs`). There is no scan of the present places, so no resolver lives here.

// After `ActiveZone` has changed: drop the (zone-scoped) selection/drag/nudge and re-frame the camera on the
// incoming zone. The undo history is **not** touched: it is one timeline for the whole gameplay state, and the
// zone moves that carry it are commands on it (spec 048), so nothing is parked and nothing is loaded.
let private enterZone (state: byref<GameplayState>) : unit =
    state.Editor <-
        { state.Editor with
            Selection = None
            SelectedLayer = None
            Drag = None
            NudgeBefore = None
            LayerNameEditing = false
            LayerNameEditLayer = None
            LightEdit = None
            SkyGesture = None
            SkyUiZone = None
            SkyPickError = None
            SkyPendingPanoramic = false }

    let zone = activeZone state
    let pivot =
        match zone.Player with
        | ValueSome handle when zone.Actors.IsAlive handle ->
            let actor = &zone.Actors.Get handle
            actor.State.Base.Transform.Position + Vector3(0.0f, state.Follow.Height, 0.0f)
        | _ -> Vector3.Zero
    let offset = state.Camera.Position - state.Camera.Target
    state.Camera <- { state.Camera with Target = pivot; Position = pivot + offset }

// Detach the outgoing zone's bodies, make `next` active, attach its bodies, then
// swap the view state.
let private requestZoneLayers (shared: SharedState.SharedState) (zone: Zone.Zone) : unit =
    if zone.Active then
        for i in 0 .. zone.LayerCount - 1 do
            let layer = zone.Layers.[i]
            if layer.Wanted then
                let mutable asset = Unchecked.defaultof<EnvironmentAsset.EnvironmentAsset>
                if shared.Assets.Environments.TryGetValue(layer.AssetId, &asset) then
                    match asset.Residency with
                    | EnvironmentAsset.Failed _ -> ()
                    | _ -> do Assets.requestEnvironment shared.Assets layer.AssetId

// The bound player's world position for proximity streaming, or ValueNone when no live player is bound.
let private playerPosition (zone: Zone.Zone) : Vector3 voption =
    match zone.Player with
    | ValueSome handle when zone.Actors.IsAlive handle ->
        let actor = &zone.Actors.Get handle
        ValueSome actor.State.Base.Transform.Position
    | _ -> ValueNone

// Proximity streams only around a live bound player, in edit and play alike; no player means no
// Proximity layer is wanted, and switching edit/play never changes the streaming decision.
let private streamingContext (zone: Zone.Zone) : struct (bool * Vector3) =
    match playerPosition zone with
    | ValueSome position -> struct (true, position)
    | ValueNone -> struct (false, Vector3.Zero)

// Evaluate one zone's streaming state. Inactive zones are never evaluated.
let private updateZoneStreaming (shared: SharedState.SharedState) (zone: Zone.Zone) (dt: float32) : unit =
    if zone.Active then
        let struct (streaming, position) = streamingContext zone
        do Zone.updateStreaming shared.Assets streaming position dt zone

// Evaluate one zone freshly (activation/staging): stale or initial wanted bits outside the load margin
// are cleared before any request, pin or reconcile.
let private updateZoneStreamingFresh (shared: SharedState.SharedState) (zone: Zone.Zone) : unit =
    if zone.Active then
        let struct (streaming, position) = streamingContext zone
        do Zone.updateStreamingFresh shared.Assets streaming position 0.0f zone

let private updateZoneLayerFresh (shared: SharedState.SharedState) (zone: Zone.Zone) (layerId: uint32) : unit =
    let struct (streaming, position) = streamingContext zone
    do Zone.updateLayerStreamingFresh shared.Assets streaming position layerId zone

/// Per-frame proximity streaming for the active zone (spec 118): evaluate wanted state before
/// `refreshPinned`, `Assets.pump` and `Zone.reconcileLayers` see it, then drop a part selection whose
/// layer just became unwanted.
let updateLayerStreaming (shared: SharedState.SharedState) (state: byref<GameplayState>) (dt: float32) : unit =
    do updateZoneStreaming shared (activeZone state) dt
    do dropStaleSelections &state

/// Refresh the active pin set when the active zone or its layer revision changed (membership or wanted state).
let refreshPinned (shared: SharedState.SharedState) (state: byref<GameplayState>) : unit =
    let zone = activeZone state
    if state.PinnedZone <> state.ActiveZone || state.PinnedRevision <> zone.LayersRevision then
        let sources = HashSet<string>()
        for i in 0 .. zone.LayerCount - 1 do
            if zone.Layers.[i].Wanted then sources.Add zone.Layers.[i].AssetId |> ignore
        let pinned = List.ofSeq sources
        do Assets.setPinned shared.Assets pinned
        do Assets.evictOverBudget shared.Assets
        state.PinnedZone <- state.ActiveZone
        state.PinnedRevision <- zone.LayersRevision
        state.PinnedSources <- Array.ofList pinned

let private swapZone (shared: SharedState.SharedState) (state: byref<GameplayState>) (outgoing: string) (next: string) : unit =
    // Evaluate the incoming zone's streaming before requesting its layers so stale wanted bits do not
    // trigger out-of-range requests. This never blocks: the switch completes in-frame and layers pop in
    // when they land. The pin set is refreshed against the new active zone on the next update pass.
    let incoming = state.Zones.[next]
    let outgoingZone = state.Zones.[outgoing]
    incoming.Active <- true
    do updateZoneStreamingFresh shared incoming
    do requestZoneLayers shared incoming
    do Zone.clearZonePartMotions outgoingZone state.Physics
    outgoingZone.Active <- false
    do Zone.deactivatePhysics outgoingZone state.Physics
    state.ActiveZone <- next
    do Zone.reconcileLayers next incoming state.Physics shared.Assets
    do Zone.activatePhysics incoming state.Physics
    do Zone.ensurePlayerDynamic incoming state.Physics shared.Assets
    // Both zones start unoccupied (spec 121): the outgoing zone fires no exit cue, and returning to
    // the incoming zone with the player inside counts as a fresh entry.
    do Systems.resetTriggers outgoingZone
    do Systems.resetTriggers incoming
    state.InteractableTrigger <- ValueNone
    do refreshPinned shared &state
    enterZone &state

// Make a present place active. A no-op when it already is; an absent place is a bug.
let switchZone (shared: SharedState.SharedState) (state: byref<GameplayState>) (name: string) : unit =
    if not (state.Zones.ContainsKey name) then invalidOp (sprintf "switchZone: '%s' is not present" (name)) else
    if name = state.ActiveZone then () else
    swapZone shared &state state.ActiveZone name

// Bring a zone up in the editor: make it active, and make it the Inspector's subject by dropping any
// entity selection (spec 043 — the Inspector shows the active zone's light when no entity is
// selected). A switch drops the selection on the way (`enterZone`), so the case this adds is the
// zone already active, where clicking its row is otherwise a no-op.
let selectZone (shared: SharedState.SharedState) (state: byref<GameplayState>) (name: string) : unit =
    if not (state.Zones.ContainsKey name) then invalidOp (sprintf "selectZone: '%s' is not present" (name)) else
    if name = state.ActiveZone then
        state.Editor <- { state.Editor with Selection = None; Drag = None }
    else
        switchZone shared &state name

// Make an absent declared place present and active. A place already present is a bug — the editor offers
// only the absent ones (spec 061 FR-003).
let addZoneWith (shared: SharedState.SharedState) (state: byref<GameplayState>) (name: string) (instance: uint64) : unit =
    if state.Zones.ContainsKey name then invalidOp (sprintf "addZone: '%s' is already present" (name)) else
    let outgoing = state.ActiveZone
    let zone = Zone.createWith instance
    zone.Library <- state.Shaders
    state.Zones.[name] <- zone
    swapZone shared &state outgoing name

let addZone (shared: SharedState.SharedState) (state: byref<GameplayState>) (name: string) : unit =
    addZoneWith shared &state name (Zone.newInstance ())

let private referencedSources (state: GameplayState) : HashSet<string> =
    let referenced = HashSet<string>()
    for KeyValue (_, zone) in state.Zones do
        for i in 0 .. zone.LayerCount - 1 do
            referenced.Add zone.Layers.[i].AssetId |> ignore
    referenced

let private releaseUnreferenced (shared: SharedState.SharedState) (state: GameplayState) (sources: HashSet<string>) : unit =
    let referenced = referencedSources state
    for source in sources do
        if not (referenced.Contains source) && shared.Assets.Environments.ContainsKey source then
            do Assets.releaseEnvironment shared.Assets source

let private addLayerInternal (shared: SharedState.SharedState) (state: byref<GameplayState>) (zoneName: string) (index: int option) (layer: EnvironmentLayer) : unit =
    match state.Zones.TryGetValue zoneName with
    | true, zone ->
        let active = zoneName = state.ActiveZone
        // Install without reconciling so the active zone can evaluate the layer's fresh wanted state
        // before any request, pin or attachment is made.
        if active then zone.Active <- false
        match index with
        | Some at -> Zone.installLayerNamedAt zoneName at zone state.Physics shared.Assets layer
        | None -> Zone.installLayerNamed zoneName zone state.Physics shared.Assets layer
        if active then
            zone.Active <- true
            do updateZoneLayerFresh shared zone layer.Id
            do refreshPinned shared &state
            do requestZoneLayers shared zone
            do Zone.reconcileLayers zoneName zone state.Physics shared.Assets
        else
            do Zone.deactivatePhysics zone state.Physics
    | false, _ -> ()
    do refreshPinned shared &state

/// State-level layer add (LayerAdd apply / LayerRemove undo).
let addLayer (shared: SharedState.SharedState) (state: byref<GameplayState>) (zoneName: string) (layer: EnvironmentLayer) : unit =
    addLayerInternal shared &state zoneName None layer

/// State-level layer insert at an existing index (LayerRemove undo), preserving the original order.
let addLayerAt (shared: SharedState.SharedState) (state: byref<GameplayState>) (zoneName: string) (index: int) (layer: EnvironmentLayer) : unit =
    addLayerInternal shared &state zoneName (Some index) layer

/// State-level layer remove (LayerAdd undo / LayerRemove apply), releasing unreferenced sources.
let deleteLayer (shared: SharedState.SharedState) (state: byref<GameplayState>) (zoneName: string) (layerId: uint32) : unit =
    let mutable released = None
    match state.Zones.TryGetValue zoneName with
    | true, zone ->
        match Zone.removeLayer zone state.Physics layerId with
        | Some removed -> released <- Some removed.AssetId
        | None -> ()
        if zoneName <> state.ActiveZone then do Zone.deactivatePhysics zone state.Physics
    | false, _ -> ()
    match released with
    | Some source ->
        let sources = HashSet<string>()
        sources.Add source |> ignore
        do releaseUnreferenced shared state sources
    | None -> ()
    do refreshPinned shared &state

/// State-level layer replacement (LayerReset apply/undo).
let replaceLayer (shared: SharedState.SharedState) (state: byref<GameplayState>) (zoneName: string) (layer: EnvironmentLayer) : unit =
    match state.Zones.TryGetValue zoneName with
    | true, zone ->
        let active = zoneName = state.ActiveZone
        if active then zone.Active <- false
        do Zone.replaceLayerNamed zoneName zone state.Physics shared.Assets layer
        if active then
            zone.Active <- true
            do updateZoneLayerFresh shared zone layer.Id
            do refreshPinned shared &state
            do requestZoneLayers shared zone
            do Zone.reconcileLayers zoneName zone state.Physics shared.Assets
        else
            do Zone.deactivatePhysics zone state.Physics
    | false, _ -> ()
    do refreshPinned shared &state

/// Replace the project shader library, update every live zone's cache and re-resolve visible slices.
let setShaderLibrary (library: ShaderLibrary.ShaderLibrary) (state: byref<GameplayState>) : unit =
    state.Shaders <- library
    for KeyValue (_, zone) in state.Zones do
        let previous = zone.Library
        zone.Library <- library
        if not (obj.ReferenceEquals(previous, library)) then
            do Zone.refreshSurfacesChanged zone previous library
            do Zone.refreshActorsChanged zone previous library

let setTextureLibrary (library: TextureLibrary.TextureLibrary) (state: byref<GameplayState>) : unit =
    state.Textures <- library

let noPaintPreview : EditorState.PaintPreview option = None
let noPaintKey : string option = None

/// Cancel an active paint stroke: restore the target's pre-stroke paint state and clear the draft.
/// Centralised here so every editor/MCP operation that can capture the target state can cancel first.
let cancelPaintStroke (state: byref<GameplayState>) : unit =
    match state.Editor.PaintStroke with
    | None -> ()
    | Some stroke ->
        let zone = activeZone state
        let paints = Zone.getPaint zone stroke.Scope
        let restored =
            match stroke.StartPaint with
            | Some paint -> Map.add stroke.Map paint paints
            | None -> Map.remove stroke.Map paints
        ignore (Zone.setPaintUnchecked zone stroke.Scope restored)
        state.Editor <- { state.Editor with PaintStroke = None }

/// Apply a transient library value to live resolution only (shared-default drag preview, spec 124).
let previewShaderLibrary (library: ShaderLibrary.ShaderLibrary) (state: byref<GameplayState>) : unit =
    for KeyValue (_, zone) in state.Zones do
        let previous = zone.Library
        zone.Library <- library
        if not (obj.ReferenceEquals(previous, library)) then
            do Zone.refreshSurfacesChanged zone previous library
            do Zone.refreshActorsChanged zone previous library

/// Restore live resolution to the committed project library after a preview.
let restoreShaderLibrary (state: byref<GameplayState>) : unit =
    do setShaderLibrary state.Shaders &state

/// Whether a shader gesture holds an uncommitted preview or draft.
let hasShaderPreviews (state: GameplayState) : bool =
    state.Editor.SurfaceEdit.IsSome
    || state.Editor.ShaderEdit.IsSome
    || state.Editor.LayerShaderEdit.IsSome
    || state.Editor.TextureTileEdit.IsSome

/// Cancel an in-progress shader gesture: restore the committed project library and every live
/// zone's authored resolved surfaces, then clear all shader drafts.
let cancelShaderPreviews (state: byref<GameplayState>) : unit =
    do ImGui.cancelActiveInteraction()
    do restoreShaderLibrary &state
    for KeyValue (_, zone) in state.Zones do
        do Zone.refreshSurfaces zone
    state.Editor <-
        { state.Editor with
            SurfaceEdit = None
            ShaderEdit = None
            LayerShaderEdit = None
            TextureTileEdit = None }

let private dedupePairs (pairs: struct (string * string) seq) : struct (string * string) array =
    let seen = System.Collections.Generic.HashSet<struct (string * string)>()
    pairs |> Seq.filter (fun pair -> seen.Add pair) |> Seq.toArray

let private dedupePaints (paints: struct (string * SplatMap.Map) seq) : struct (string * SplatMap.Map) array =
    let seen = System.Collections.Generic.HashSet<string>()
    paints |> Seq.filter (fun (struct (key, _)) -> seen.Add key) |> Seq.toArray

let private proposedRequirements (library: ShaderLibrary.ShaderLibrary) (state: GameplayState) : PaintRequirements.Requirements list =
    [ for KeyValue (_, zone) in state.Zones do yield PaintRequirements.collectWithLibrary library zone ]

let private applyLiveRoleUpdates (plan: ShaderUses.LibraryRolePlan) (state: byref<GameplayState>) : unit =
    for update in plan.LiveUpdates do
        match update with
        | ShaderUses.PropRoleUpdate (zoneName, ref, _, after) ->
            match state.Zones.TryGetValue zoneName with
            | true, zone -> ignore (Zone.setPropPaint zone ref after)
            | _ -> ()
        | ShaderUses.PartRoleUpdate (zoneName, layerId, name, submeshIndex, submeshCount, _, after) ->
            match state.Zones.TryGetValue zoneName with
            | true, zone ->
                match Zone.setPartPaint zone layerId name submeshIndex submeshCount after with
                | Ok () -> ()
                | Error reason -> do Diagnostics.reportf "external reload: %s" reason
            | _ -> ()

/// Validate an incoming external project snapshot: texture references/availability, default actor
/// shader, registry and shared-edit eligibility.
let validateExternalReloadWith (textures: TextureLibrary.TextureLibrary) (library: ShaderLibrary.ShaderLibrary) (defaultActorShader: Surface.ActorShaderReference option) (registry: ScenarioRegistry.Registry) (assets: Assets.AssetManager) (state: GameplayState) : Result<unit, string> =
    match Project.damagedPaintInRegistry registry with
    | Some detail -> Error (sprintf "external reload refused: damaged paint (%s); repair or reset it first" detail)
    | None ->
    let regions = seq { for KeyValue (name, zone) in state.Zones do yield name, zone }
    match ShaderLibrary.validateTextureReferences textures library with
    | Error reason -> Error reason
    | Ok () ->
    let availability =
        TextureLibrary.definitions textures
        |> List.tryPick (fun resource ->
            [ TextureLibrary.Albedo; TextureLibrary.Normal; TextureLibrary.Roughness; TextureLibrary.Metallic; TextureLibrary.Emissive ]
            |> List.tryPick (fun role ->
                match TextureLibrary.mapPath role resource with
                | None -> None
                | Some path ->
                    match ProjectTextures.sourceError state.TextureStore path with
                    | None -> None
                    | Some reason -> Some (sprintf "texture '%s' %s '%s': %s" resource.Name (TextureLibrary.roleLabel role) path reason)))
    match availability with
    | Some reason -> Error reason
    | None ->
    match ShaderLibrary.validateDefaultActorShader library defaultActorShader with
    | Error reason -> Error reason
    | Ok () ->
    match ShaderUses.validateRegistryWithPrevious state.Shaders library state.Scenarios registry assets with
    | Error reason -> Error reason
    | Ok () ->
    match ShaderUses.validateRegistryEligibility library registry assets with
    | Error reason -> Error reason
    | Ok () ->
    match ShaderUses.validateLibraryChangeWithPrevious state.Shaders library regions state.Scenarios registry assets defaultActorShader with
    | Error reason -> Error reason
    | Ok () ->
    let snapshot = ProjectTextures.snapshot state.TextureStore
    match ProjectTextures.reconcileTransactional assets state.TextureStore textures with
    | Error errors -> Error (List.head errors)
    | Ok () ->
    match state.PaintStore with
    | Some store ->
        let requirements = proposedRequirements library state
        let pairs = requirements |> Seq.collect (fun r -> r.Pairs) |> dedupePairs
        let paints = requirements |> Seq.collect (fun r -> PaintRequirements.requiredPaintMaps r) |> dedupePaints
        match PaintStore.preflightLayeredWithPaints store library textures state.TextureStore pairs paints with
        | Ok () -> Ok ()
        | Error reasons ->
            ProjectTextures.rollback assets state.TextureStore snapshot
            Error (List.head reasons)
    | _ -> Ok ()

let validateExternalReload (library: ShaderLibrary.ShaderLibrary) (defaultActorShader: Surface.ActorShaderReference option) (registry: ScenarioRegistry.Registry) (assets: Assets.AssetManager) (state: GameplayState) : Result<unit, string> =
    validateExternalReloadWith state.Textures library defaultActorShader registry assets state

/// Accept a validated external reload: replace library/default/scenarios, refresh affected live uses
/// and clear history/drafts. Static surfaces refresh only for composition changes or an active static
/// preview/draft that must be cancelled.
let acceptExternalReloadWith (assets: Assets.AssetManager) (textures: TextureLibrary.TextureLibrary) (library: ShaderLibrary.ShaderLibrary) (defaultActorShader: Surface.ActorShaderReference option) (registry: ScenarioRegistry.Registry) (state: byref<GameplayState>) : unit =
    let hadStaticPreview = hasShaderPreviews state
    let zones = state.Zones
    let regions = seq { for KeyValue (name, zone) in zones do yield name, zone }
    match ShaderUses.planLibraryChangeWithPrevious state.Shaders library regions state.Scenarios registry (Some assets) with
    | Error reason -> do Diagnostics.reportf "external reload refused: %s" reason
    | Ok plan ->
    do ImGui.cancelActiveInteraction()
    state.Textures <- textures
    if not (Map.isEmpty textures) || not (Map.isEmpty state.TextureStore.Statuses) then
        ignore (ProjectTextures.reconcile assets state.TextureStore textures)
    do applyLiveRoleUpdates plan &state
    do setShaderLibrary library &state
    state.DefaultActorShader <- defaultActorShader
    if hadStaticPreview then
        for KeyValue (_, zone) in state.Zones do
            do Zone.refreshSurfaces zone
    state.Scenarios <- plan.Scenarios
    state.Editor <-
        { state.Editor with
            Undo = UndoStack.create ()
            SurfaceEdit = None
            ShaderEdit = None
            LayerShaderEdit = None
            TextureTileEdit = None
            ShaderUsageCache = None
            LayerEdit = None
            PartMotionEdit = None
            Drag = None
            NudgeBefore = None
            LayerNameEditing = false
            LayerNameEditLayer = None
            LightEdit = None
            SkyGesture = None
            SkyUiZone = None
            SkyPickError = None
            SkyPendingPanoramic = false }

let acceptExternalReload (library: ShaderLibrary.ShaderLibrary) (defaultActorShader: Surface.ActorShaderReference option) (registry: ScenarioRegistry.Registry) (state: byref<GameplayState>) : unit =
    let hadStaticPreview = hasShaderPreviews state
    let zones = state.Zones
    let regions = seq { for KeyValue (name, zone) in zones do yield name, zone }
    let planned =
        match ShaderUses.planLibraryChangeWithPrevious state.Shaders library regions state.Scenarios registry None with
        | Ok plan -> Ok (plan.LiveUpdates, plan.Scenarios)
        | Error reason ->
            match ShaderUses.planLiveRoleUpdates state.Shaders library regions with
            | Ok updates -> Ok (updates, registry)
            | Error liveReason -> Error (sprintf "%s; %s" reason liveReason)
    match planned with
    | Error reason -> do Diagnostics.reportf "external reload refused: %s" reason
    | Ok (liveUpdates, scenarios) ->
    do ImGui.cancelActiveInteraction()
    for update in liveUpdates do
        match update with
        | ShaderUses.PropRoleUpdate (zoneName, ref, _, after) ->
            match state.Zones.TryGetValue zoneName with
            | true, zone -> ignore (Zone.setPropPaint zone ref after)
            | _ -> ()
        | ShaderUses.PartRoleUpdate (zoneName, layerId, name, submeshIndex, submeshCount, _, after) ->
            match state.Zones.TryGetValue zoneName with
            | true, zone -> ignore (Zone.setPartPaint zone layerId name submeshIndex submeshCount after)
            | _ -> ()
    do setShaderLibrary library &state
    state.DefaultActorShader <- defaultActorShader
    if hadStaticPreview then
        for KeyValue (_, zone) in state.Zones do do Zone.refreshSurfaces zone
    state.Scenarios <- scenarios
    state.Editor <-
        { state.Editor with
            Undo = UndoStack.create ()
            SurfaceEdit = None
            ShaderEdit = None
            LayerShaderEdit = None
            TextureTileEdit = None
            ShaderUsageCache = None
            LayerEdit = None
            PartMotionEdit = None
            Drag = None
            NudgeBefore = None
            LayerNameEditing = false
            LayerNameEditLayer = None
            LightEdit = None
            SkyGesture = None
            SkyUiZone = None
            SkyPickError = None
            SkyPendingPanoramic = false }

/// Request every layer source and reconcile the active zone's layers (used after edits and switches).
let reconcileZoneLayers (shared: SharedState.SharedState) (state: byref<GameplayState>) (zoneName: string) : unit =
    match state.Zones.TryGetValue zoneName with
    | true, zone ->
        if zoneName = state.ActiveZone then do updateZoneStreaming shared zone 0.0f
        do requestZoneLayers shared zone
        do Zone.reconcileLayers zoneName zone state.Physics shared.Assets
        if zoneName <> state.ActiveZone then do Zone.deactivatePhysics zone state.Physics
    | false, _ -> ()
    do refreshPinned shared &state

// Validate a staging recipe before touching a zone: every layer placement must be valid and the
// placed props must fit the zone's fixed map. Returns false after reporting the reason.
let private validateStaging (name: string) (staging: ZoneStaging) : bool =
    let mutable ok = true
    for t in staging.Layers do
        match EnvironmentLayer.validatePlacement t.Placement with
        | Ok () -> ()
        | Error reason ->
            do Diagnostics.reportf "staging '%s' layer '%s': %s" name t.Name reason
            ok <- false
    if staging.Props.Length > int Zone.PropsCapacity then
        do Diagnostics.reportf "staging '%s': %d props exceed capacity %d" name staging.Props.Length Zone.PropsCapacity
        ok <- false
    ok

// Apply a zone's staging (spec 079/114): free its placed props, replace its layer set with the recipe's
// layers, set its light/sky and placed props. `Physics.createBody` joins the simulation as it runs,
// so a zone that is not the active one has what it built detached at once.
let private applyStaging (scenario: string option) (shared: SharedState.SharedState) (state: byref<GameplayState>) (name: string) (staging: ZoneStaging) : unit =
    if not (validateStaging name staging) then () else
    let context = EnvironmentLayer.scenarioDiagnosticContext scenario (ValueSome name)

    let zone = state.Zones.[name]
    let physics = state.Physics
    let active = name = state.ActiveZone
    if active then zone.Active <- false
    let oldSources = HashSet<string>()
    for i in 0 .. zone.LayerCount - 1 do oldSources.Add zone.Layers.[i].AssetId |> ignore

    for (ref, prop) in Zone.captureProps zone do
        do Command.apply zone physics shared.Assets (Command.PropDelete (name, ref, prop))

    while zone.LayerCount > 0 do
        let layerId = zone.Layers.[0].Id
        do ignore (Zone.removeLayer zone physics layerId)

    for template in staging.Layers do
        let baseLayer = Zone.createLayer zone template.AssetId template.Name
        let parts =
            match template.Link with
            | Linked -> SlotMap.SlotMap<Prop>(ZoneTemplate.PartsCapacity)
            | Editable -> ZoneTemplate.layerPartsFromTemplate template.Parts
        let layer =
            { baseLayer with
                Placement = template.Placement
                Settings = template.Settings
                Link = template.Link
                Parts = parts
                PartMotions = template.PartMotions
                Wanted = EnvironmentLayer.initialWanted template.Settings
                ProximityDwellSeconds = 0.0f }
        do Zone.installLayerNamedIn scenario name zone physics shared.Assets layer

    if active then
        zone.Active <- true
        do updateZoneStreamingFresh shared zone
        do refreshPinned shared &state
        do requestZoneLayers shared zone
        do Zone.reconcileLayersIn scenario name zone physics shared.Assets

    zone.Light <- staging.Light
    zone.Skydome <- staging.Skydome
    zone.Wind <- staging.Wind
    do Zone.reconcileSky name zone shared.Assets

    for prop in staging.Props do
        if prop.AssetId.IsNone then failwith "applyStaging: a recorded prop must name an asset"
        do ignore (Zone.spawnPropStateWith context zone physics shared.Assets prop)

    do releaseUnreferenced shared state oldSources
    if not active then Zone.deactivatePhysics zone physics
    do refreshPinned shared &state

// Make an absent zone present, staged from `staging`, and leave the active zone, the camera and the selection
// untouched (spec 062, 079): a cue *prepares* a zone here, and `switchZone` is what enters it. A zone already
// present is a bug — the cue, or a fork, guards it — so this raises.
let presentZoneInWith (scenario: string option) (shared: SharedState.SharedState) (state: byref<GameplayState>) (name: string) (staging: ZoneStaging) (instance: uint64) : unit =
    if state.Zones.ContainsKey name then invalidOp (sprintf "presentZone: '%s' is already present" name) else
    if not (validateStaging name staging) then () else
    let zone = Zone.createWith instance
    zone.Library <- state.Shaders
    zone.Active <- false
    state.Zones.[name] <- zone
    do applyStaging scenario shared &state name staging

let presentZoneIn (scenario: string option) (shared: SharedState.SharedState) (state: byref<GameplayState>) (name: string) (staging: ZoneStaging) : unit =
    presentZoneInWith scenario shared &state name staging (Zone.newInstance ())

let presentZone (shared: SharedState.SharedState) (state: byref<GameplayState>) (name: string) (staging: ZoneStaging) : unit =
    presentZoneIn None shared &state name staging

let presentZoneWith (shared: SharedState.SharedState) (state: byref<GameplayState>) (name: string) (staging: ZoneStaging) (instance: uint64) : unit =
    presentZoneInWith None shared &state name staging instance

// Make a present place absent and release everything it owns, including its environment from the GPU
// unless another present place still uses that environment (spec 061 FR-010). The active place cannot be
// made absent — the author switches first (FR-011), which also covers a lone present place.
let deleteZone (shared: SharedState.SharedState) (state: byref<GameplayState>) (name: string) : unit =
    if not (state.Zones.ContainsKey name) then invalidOp (sprintf "deleteZone: '%s' is not present" name) else
    if name = state.ActiveZone then invalidOp (sprintf "deleteZone: '%s' is the active place — switch away first" name) else

    let zone = state.Zones.[name]
    let sources = HashSet<string>()
    for i in 0 .. zone.LayerCount - 1 do sources.Add zone.Layers.[i].AssetId |> ignore
    do Zone.releaseSky zone shared.Assets
    do Zone.release zone state.Physics shared.Gpu.Device
    state.Zones.Remove name |> ignore

    // Shared by asset id: unload only sources no still-present zone's layer references.
    do releaseUnreferenced shared state sources

// Replace a present zone's staging (spec 079). The one restager — a fork into an existing zone and the
// `ZoneStage` command both come through here. `Zone.Player` is not staging and is left alone.
let stageZoneIn (scenario: string option) (shared: SharedState.SharedState) (state: byref<GameplayState>) (name: string) (staging: ZoneStaging) : unit =
    if not (state.Zones.ContainsKey name) then invalidOp (sprintf "stageZone: '%s' is not present" name) else
    do applyStaging scenario shared &state name staging

let stageZone (shared: SharedState.SharedState) (state: byref<GameplayState>) (name: string) (staging: ZoneStaging) : unit =
    stageZoneIn None shared &state name staging

// Replace the whole present world with `zones` (each name paired with its authored contents), making `active` the
// active place (spec 084). Every present zone is retired — its bodies destroyed, its renderers and batch freed, and
// its environment unloaded once no zone still references it — and the given set is brought up through the one
// `Zone.occupy*` path. The retired zones are then simply dropped: they are managed objects, so the GC reclaims them;
// only the native bodies and GPU handles need this explicit teardown. State-level, because only this layer knows the
// physics world, the GPU device and the active place. `Zone.release` is safe on the active zone (it removes a body
// from the simulation before destroying it), unlike `deleteZone`, which requires an inactive one.
let replaceZones (shared: SharedState.SharedState) (state: byref<GameplayState>) (zones: (string * Zone.ZoneContents) list) (active: string) : unit =
    // ── retire the present world ──
    let oldSources = HashSet<string>()
    for KeyValue (_, zone) in state.Zones do
        for i in 0 .. zone.LayerCount - 1 do oldSources.Add zone.Layers.[i].AssetId |> ignore
        do Zone.releaseSky zone shared.Assets
        do Zone.release zone state.Physics shared.Gpu.Device
    state.Zones.Clear()

    // ── bring the new world up ──
    for (name, contents) in zones do
        let zone = Zone.createWith contents.Instance
        zone.Library <- state.Shaders
        zone.Active <- false
        state.Zones.[name] <- zone
        do Zone.occupyZoneNamed name zone state.Physics shared.Assets contents
        do Zone.reconcileSky name zone shared.Assets
        if name <> active then do Zone.deactivatePhysics zone state.Physics

    // Release retired sources no incoming layer references.
    do releaseUnreferenced shared state oldSources

    if not (state.Zones.ContainsKey active) then invalidOp (sprintf "replaceZones: '%s' is not among the zones it installs" active)
    state.ActiveZone <- active
    state.InteractableTrigger <- ValueNone
    state.Editor <- { state.Editor with Selection = None; SelectedLayer = None; Drag = None; NudgeBefore = None }
    let activeZone' = state.Zones.[active]
    activeZone'.Active <- true
    do updateZoneStreamingFresh shared activeZone'
    do refreshPinned shared &state
    do requestZoneLayers shared activeZone'
    do Zone.reconcileLayers active activeZone' state.Physics shared.Assets
    do refreshPinned shared &state
