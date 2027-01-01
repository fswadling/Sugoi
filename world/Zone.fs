module Zone

// The world container for one playable area: actors, placed props, waypoints, triggers,
// an ordered array of environment layers (each owning its own part slot map and placement),
// and the static-scene batch that renders its props and parts. Heap-allocated; its entity collections are
// fixed-size generational slot maps, mutated in place.
//
// The zone does not own the physics world — it is the gameplay state's and
// passed in per call; the zone keeps only the body→entity map. Bodies are
// created/destroyed on spawn/remove and recreated on transform change, so
// colliders never drift from the rendered geometry.

open System
open System.Collections.Generic
open System.Numerics
open Entity
open SplatMap
open SlotMap
open ZoneTemplate

[<Struct>]
type ActivePartMotion =
    { Token : uint64
      Part : EntityRef
      StartPose : Transform
      TargetPose : Transform
      StartTime : float
      Duration : float }

[<Struct>]
type PartMotionTarget =
    { Ref : EntityRef
      Definition : PartMotionDefinition
      ClosedPose : Transform
      EffectivePose : Transform }

type Zone =
    { // Distinguishes this incarnation of a zone from a later one reusing the same name;
      // history validation uses it to reject stale references after a zone is recreated.
      Instance : uint64
      Actors : SlotMap<Actor>
      // Current project shader library cache for slice resolution; GameplayState owns the
      // authoritative value and refreshes every zone when it changes (spec 124).
      mutable Library : ShaderLibrary.ShaderLibrary
      // Ordered environment layers (spec 114): a compact array with an explicit live count.
      mutable Layers : EnvironmentLayer array
      mutable LayerCount : int
      // Monotonic allocator for layer Id and PartEpoch; never reused within the zone.
      mutable NextEpoch : uint32
      // Bumped on layer membership/source changes; the gameplay state's pin cache keys on it.
      mutable LayersRevision : uint64
      // Whether this zone is the active one: inactive zones are never requested, streamed or pinned
      // (spec 118 FR-013). Directly-built zones default to active.
      mutable Active : bool
      // The zone's authored light (spec 043): a sun pitch, sun yaw, colour and ambient, resolved
      // into the scene's one sun. A zone-level setting rather than an entity's, and one every
      // zone owns — a zone lights its scene whether or not an environment is loaded.
      mutable Light : Texture.LightSettings
      // The zone's authored sky (spec 092, spec 112): mode, panorama/reference and procedural colours,
      // drawn behind the scene. A zone-level setting beside the light, and part of the zone's staging.
      mutable Skydome : Skydome.Settings
      // The zone's authored grass wind (spec 129): direction, travel speed and strength.
      mutable Wind : Grass.WindSettings
      // Residency of this zone's active panoramic sky (spec 112): the shared loader reference held
      // for its panorama while Mode = Panoramic. Unloaded when the sky is not panoramic.
      mutable SkyResidency : Skydome.Residency
      Props : SlotMap<Prop>
      Waypoints : SlotMap<Waypoint>
      Triggers : SlotMap<Trigger>
      Batch : EnvironmentBatch.EnvironmentBatch
      // Bounded procedural grass patch residency (spec 129).
      Grass : GrassBatch.GrassBatch
      // Reusable per-frame grass source staging and cached placement/source keys (no steady-state
      // allocation).
      GrassSources : ResizeArray<GrassBatch.GrassSource>
      GrassBaseKeys : Dictionary<struct (uint32 * uint32 * uint32 * uint32), string>
      GrassSourceKeys : Dictionary<struct (string * int), string>
      // Source keys whose grass the editor just added/enabled; consumed by the next gather.
      GrassActivations : ResizeArray<string>
      BodyToEntity : Dictionary<Physics.BodyId, EntityRef>
      // The zone's player designation: which of its actors is the avatar. Only the
      // active zone's designation is live. `ValueNone` means it drives no character.
      mutable Player : Handle voption
      // The player designation last observed by the trigger system: runtime-only state
      // used to clear trigger occupancy silently when the designation changes (spec 121).
      mutable TriggerPlayer : Handle voption
      // Compact list of active part motions (spec 122): only moving parts are stored.
      mutable ActiveMotions : ActivePartMotion array
      mutable ActiveMotionCount : int }

// The capacities a fresh zone is built with. Exported so a capacity pre-check (the scenario fork) reads
// the same numbers without allocating a throwaway zone (F-44).
[<Literal>]
let ActorsCapacity = 64u

[<Literal>]
let WaypointsCapacity = 128u

[<Literal>]
let TriggersCapacity = 32u

[<Literal>]
let PropsCapacity = 32u

// Monotonic zone-incarnation allocator. Zero is reserved for "allocate fresh".
let mutable private instanceCounter = 0L

let newInstance () : uint64 =
    uint64 (System.Threading.Interlocked.Increment &instanceCounter)

let private makeZone (instance: uint64) : Zone =
    { Instance = instance
      Actors = SlotMap<Actor>(ActorsCapacity)
      Library = ShaderLibrary.empty
      Layers = Array.empty
      LayerCount = 0
      NextEpoch = 0u
      LayersRevision = 0UL
      Active = true
      Light = Texture.defaultLight
      Skydome = Skydome.defaultSettings
      Wind = Grass.defaultWind
      SkyResidency = Skydome.Unloaded
      Props = SlotMap<Prop>(PropsCapacity)
      Waypoints = SlotMap<Waypoint>(WaypointsCapacity)
      Triggers = SlotMap<Trigger>(TriggersCapacity)
      Batch = EnvironmentBatch.create ()
      Grass = GrassBatch.create ()
      GrassSources = ResizeArray()
      GrassBaseKeys = Dictionary()
      GrassSourceKeys = Dictionary()
      GrassActivations = ResizeArray()
      BodyToEntity = Dictionary<Physics.BodyId, EntityRef>()
      Player = ValueNone
      TriggerPlayer = ValueNone
      ActiveMotions = Array.empty
      ActiveMotionCount = 0 }

let create () : Zone =
    makeZone (newInstance ())

/// Build a zone with a recorded incarnation id, or a fresh one when the id is absent (zero).
let createWith (instance: uint64) : Zone =
    makeZone (if instance = 0UL then newInstance () else instance)

// ── sky residency (spec 112) ──

// Keep a zone's panoramic sky resident in line with its authored settings: acquire the shared display
// texture for an active Panoramic reference, share it with any compatible user, and release the old
// resident on a reference change or when leaving Panoramic. Preparation (decode, BC7 encode, mips,
// cache write) runs off the frame thread: while it is in flight the residency stays `Unloaded` and no
// sky is drawn; a completed preparation is uploaded here, and a failure becomes `Failed(reference,
// reason)` with one diagnostic. A failed reference is not retried until the reference or mode changes,
// or the author re-selects it and the caller clears `Failed` first (FR-009).
let reconcileSky (name: string) (zone: Zone) (assets: Assets.AssetManager) : unit =
    let desired =
        match zone.Skydome.Mode, zone.Skydome.Panorama with
        | Skydome.Panoramic, Some reference -> Some reference
        | _ -> None
    let finish (reference: string) : unit =
        match Assets.tryTakeSky assets reference with
        | None -> do Assets.requestSky assets reference
        | Some (Ok prepared) ->
            match Assets.acquirePreparedSky assets prepared with
            | Ok resident -> zone.SkyResidency <- Skydome.Loaded(reference, resident)
            | Error reason ->
                do Diagnostics.reportf "sky '%s': panorama '%s' could not be used: %s" name reference reason
                zone.SkyResidency <- Skydome.Failed(reference, reason)
        | Some (Error reason) ->
            do Diagnostics.reportf "sky '%s': panorama '%s' could not be used: %s" name reference reason
            zone.SkyResidency <- Skydome.Failed(reference, reason)
    match zone.SkyResidency, desired with
    | Skydome.Loaded (current, _), Some wanted when current = wanted -> ()
    | Skydome.Failed (current, _), Some wanted when current = wanted -> ()
    | Skydome.Failed _, None ->
        zone.SkyResidency <- Skydome.Unloaded
    | Skydome.Loaded (_, resident), _ ->
        do Assets.releaseSky assets resident
        zone.SkyResidency <- Skydome.Unloaded
        match desired with Some wanted -> finish wanted | None -> ()
    | Skydome.Failed _, Some wanted ->
        zone.SkyResidency <- Skydome.Unloaded
        finish wanted
    | Skydome.Unloaded, Some wanted -> finish wanted
    | Skydome.Unloaded, None -> ()

// Release whatever sky residency the zone holds before it is dropped (zone delete / world clear).
let releaseSky (zone: Zone) (assets: Assets.AssetManager) : unit =
    match zone.SkyResidency with
    | Skydome.Loaded (_, resident) -> do Assets.releaseSky assets resident
    | Skydome.Unloaded | Skydome.Failed _ -> ()
    zone.SkyResidency <- Skydome.Unloaded

// ── static-scene batch ──

// Gather this zone's static scene through its own batch. The one place that binds a
// zone to its batch (the batch itself does not reference `Zone`). Created without a
// device; the buffer is allocated on first gather. True when the batch rebuilt (dirty).
// ── procedural grass (spec 129) ──

/// Collect every grass-bearing placement/submesh into the caller's reusable buffer: resident,
/// visible, active layers only; resolved grass effect must be configured and enabled and the slice
/// opaque/non-diagnostic.
let private sourceKeyFor (zone: Zone) (baseKey: string) (si: int) : string =
    let key = struct (baseKey, si)
    let mutable existing : string = null
    if zone.GrassSourceKeys.TryGetValue(key, &existing) then existing
    else
        let created = sprintf "%s|%d" baseKey si
        zone.GrassSourceKeys.[key] <- created
        created

/// Record sources whose grass becomes enabled between two shader libraries so an explicit editor
/// enablement enters interactive generation even when the source is newly created.
let private markGrassActivations
    (zone: Zone)
    (baseKey: string)
    (previous: ShaderLibrary.ShaderLibrary)
    (next: ShaderLibrary.ShaderLibrary)
    (previousRenderer: EnvironmentRender.EnvironmentRender)
    (nextRenderer: EnvironmentRender.EnvironmentRender) : unit =
    let mutable si = max 0 previousRenderer.SubmeshIndex
    let last = previousRenderer.SubmeshIndex + previousRenderer.SubmeshCount - 1
    while si <= last do
        let wasEnabled = (SurfaceResolver.grassEffectOf previous (SurfaceResolver.entryAt previousRenderer si)).IsSome
        let nowEnabled = (SurfaceResolver.grassEffectOf next (SurfaceResolver.entryAt nextRenderer si)).IsSome
        if not wasEnabled && nowEnabled then zone.GrassActivations.Add(sourceKeyFor zone baseKey si)
        si <- si + 1

let private grassPaintMap (paints: SplatMap.PaintSet) (effect: Grass.GrassEffect) : SplatMap.Map option =
    match effect.Density with
    | ConstantValue _ -> None
    | PaintedValue (source, _, _) ->
        match Map.tryFind source.Map paints with
        | Some (SplatMap.Painted map) -> Some map
        | _ -> None

let private addGrassPlacement
    (zone: Zone)
    (collected: ResizeArray<GrassBatch.GrassSource>)
    (baseKey: string)
    (transform: Matrix4x4)
    (paints: SplatMap.PaintSet)
    (renderer: EnvironmentRender.EnvironmentRender) : unit =
    if EnvironmentAsset.isResident renderer.Asset then
        let subs = EnvironmentAsset.submeshes renderer.Asset
        let revision = EnvironmentAsset.revision renderer.Asset
        let last = min (subs.Length - 1) (renderer.SubmeshIndex + renderer.SubmeshCount - 1)
        for si in max 0 renderer.SubmeshIndex .. last do
            let entry = SurfaceResolver.entryAt renderer si
            match SurfaceResolver.grassEffectIncludingDisabled zone.Library entry with
            | ValueNone -> ()
            | ValueSome effect ->
                collected.Add
                    { Key = sourceKeyFor zone baseKey si
                      Transform = transform
                      GeometryRevision = revision
                      Submesh = subs.[si]
                      Technique = entry.Technique
                      LayeredKey = entry.LayeredKey
                      PaintKey = entry.PaintKey
                      Effect = effect
                      Footprint = entry.InstanceData.Data0
                      PaintMap = grassPaintMap paints effect }

let collectGrassSources (zone: Zone) (collected: ResizeArray<GrassBatch.GrassSource>) : unit =
    collected.Clear()
    let propSlots = zone.Props.Slots
    for i in 0 .. propSlots.Length - 1 do
        let slot = &propSlots.[i]
        if slot.Alive && slot.Value.State.Base.Visible then
            let r = slot.Value.Renderer
            let identity = struct (0u, uint32 i, slot.Generation, 0u)
            let mutable baseKey : string = null
            if not (zone.GrassBaseKeys.TryGetValue(identity, &baseKey)) then
                let created = PaintTarget.targetKey zone.Instance (PaintTarget.PropScope (Entity.propRef (uint32 i) slot.Generation))
                zone.GrassBaseKeys.[identity] <- created
                baseKey <- created
            let transform = EnvironmentRender.worldMatrix (Entity.modelMatrix (Entity.effectiveTransform slot.Value)) r Matrix4x4.Identity
            addGrassPlacement zone collected baseKey transform slot.Value.State.Paints r
    for li in 0 .. zone.LayerCount - 1 do
        let layer = zone.Layers.[li]
        if layer.State = Active && layer.Settings.Visible then
            let placement = EnvironmentLayer.placementMatrix layer
            let slots = layer.Parts.Slots
            for i in 0 .. slots.Length - 1 do
                let slot = &slots.[i]
                if slot.Alive then
                    let part = &layer.Parts.Get { Index = uint32 i; Generation = slot.Generation }
                    if part.State.Base.Visible then
                        let r = part.Renderer
                        let state = part.State
                        let identity = struct (1u, layer.Id, uint32 i, slot.Generation)
                        let mutable baseKey : string = null
                        if not (zone.GrassBaseKeys.TryGetValue(identity, &baseKey)) then
                            let created = PaintTarget.targetKey zone.Instance (PaintTarget.PartScope (layer.Id, state.Base.Name, state.SubmeshIndex, state.SubmeshCount))
                            zone.GrassBaseKeys.[identity] <- created
                            baseKey <- created
                        let paints =
                            match EnvironmentLayer.findPartPaint layer.Settings.PartPaints state.Base.Name state.SubmeshIndex state.SubmeshCount with
                            | ValueSome entry -> entry.Paints
                            | ValueNone -> state.Paints
                        let transform = EnvironmentRender.worldMatrix (Entity.modelMatrix (Entity.effectiveTransform part)) r placement
                        addGrassPlacement zone collected baseKey transform paints r

/// Record an in-place paint edit (local XZ region and affected-channel mask) so cached grass paint
/// coverage for the affected region is refreshed.
let noteGrassPaintChange (zone: Zone) (channelMask: int) (targetKey: string) (minX: float32) (minZ: float32) (maxX: float32) (maxZ: float32) : unit =
    GrassBatch.notePaintChange zone.Grass channelMask targetKey minX minZ maxX maxZ

/// Record that a new paint draft copies `previous`'s weights so cached grass coverage carries over.
let noteGrassPaintCopy (zone: Zone) (previous: SplatMap.Map) (copy: SplatMap.Map) : unit =
    GrassBatch.notePaintCopy zone.Grass previous copy

/// Gather grass patches for the frame (directories, desired-set residency, budgeted builds).
let gatherGrass
    (device: Gpu.Device)
    (zone: Zone)
    (frustum: Camera.Frustum voption)
    (cameraPos: Vector3)
    (quality: Grass.Quality)
    (wind: Grass.WindSettings)
    (interactiveSource: string option)
    (interactiveBounds: Grass.GrassBounds option)
    (interactiveBrush: Vector3 option) : unit =
    collectGrassSources zone zone.GrassSources
    let mutable activationIndex = 0
    while activationIndex < zone.GrassActivations.Count do
        GrassBatch.activateSource zone.Grass zone.GrassActivations.[activationIndex]
        activationIndex <- activationIndex + 1
    zone.GrassActivations.Clear()
    GrassBatch.syncWithBrush device zone.Grass zone.GrassSources cameraPos frustum quality wind interactiveSource interactiveBounds interactiveBrush

let drawGrass
    (zone: Zone)
    (renderPass: Gpu.RenderPass)
    (cmd: Gpu.CommandBuffer)
    (pipelines: Gpu.GrassPipelineSet)
    (template: GrassRender.BladeTemplate)
    (layered: PaintStore.LayeredBindingView)
    (viewProjection: Matrix4x4)
    (light: Texture.Light)
    (cameraPos: Vector3)
    (parameters: Grass.QualityParams)
    (usePrefix: bool)
    (wind: Grass.WindSettings)
    (windTime: float32) : unit =
    GrassBatch.draw zone.Grass renderPass cmd pipelines template layered viewProjection light cameraPos parameters usePrefix wind windTime

let gatherStatic (device: Gpu.Device) (zone: Zone) (frustum: Camera.Frustum voption) (cameraPos: Vector3) (layered: PaintStore.LayeredBindingView) : bool =
    EnvironmentBatch.gather device zone.Batch zone.Props zone.Layers zone.LayerCount frustum cameraPos layered

// ── Ref resolution ──

// The live layer index whose PartEpoch owns a part ref, or ValueNone for a stale/removed layer.
let tryLayerIndexForPart (zone: Zone) (ref: EntityRef) : int voption =
    let mutable found = ValueNone
    let mutable i = 0
    while found.IsNone && i < zone.LayerCount do
        if zone.Layers.[i].PartEpoch = ref.Epoch then found <- ValueSome i
        i <- i + 1
    found

// The live layer whose PartEpoch owns a part ref, or ValueNone for a stale/removed epoch.
let tryLayerForPart (zone: Zone) (ref: EntityRef) : EnvironmentLayer voption =
    match tryLayerIndexForPart zone ref with
    | ValueSome i -> ValueSome zone.Layers.[i]
    | ValueNone -> ValueNone

// The parts map a Part ref belongs to, or None for a stale/removed part epoch.
let partsFor (zone: Zone) (ref: EntityRef) : SlotMap<Prop> option =
    match tryLayerIndexForPart zone ref with
    | ValueSome i -> Some zone.Layers.[i].Parts
    | ValueNone -> None

// Whether the ref addresses the live slot it originally named. Kinds without slot
// storage (environment, trigger) are never alive.
let isAlive (zone: Zone) (ref: EntityRef) : bool =
    match ref.Kind with
    | EntityKind.Actor -> zone.Actors.IsAlive(handleOf ref)
    | EntityKind.Prop -> zone.Props.IsAlive(handleOf ref)
    | EntityKind.Waypoint -> zone.Waypoints.IsAlive(handleOf ref)
    | EntityKind.Trigger -> zone.Triggers.IsAlive(handleOf ref)
    | EntityKind.Part ->
        match partsFor zone ref with
        | Some parts -> parts.IsAlive(handleOf ref)
        | None -> false
    | EntityKind.Environment -> false

// The base entity behind a ref (Actor/Prop/Part/Waypoint/Trigger), or None for other
// kinds or a stale/absent slot. Returned by value (a cheap struct copy) so callers can't
// write a transform that would bypass the body recreation in `setTransform`.
let tryEntityAt (zone: Zone) (ref: EntityRef) : Entity option =
    match ref.Kind with
    | EntityKind.Actor ->
        if not (zone.Actors.IsAlive(handleOf ref)) then None else
        let actor = &zone.Actors.Get(handleOf ref)
        Some actor.State.Base
    | EntityKind.Prop ->
        if not (zone.Props.IsAlive(handleOf ref)) then None else
        let prop = &zone.Props.Get(handleOf ref)
        Some prop.State.Base
    | EntityKind.Waypoint ->
        if not (zone.Waypoints.IsAlive(handleOf ref)) then None else
        let waypoint = &zone.Waypoints.Get(handleOf ref)
        Some waypoint.Base
    | EntityKind.Trigger ->
        if not (zone.Triggers.IsAlive(handleOf ref)) then None else
        let trigger = &zone.Triggers.Get(handleOf ref)
        Some trigger.State.Base
    | EntityKind.Part ->
        match partsFor zone ref with
        | None -> None
        | Some parts ->
        if not (parts.IsAlive(handleOf ref)) then None else
        let part = &parts.Get(handleOf ref)
        Some part.State.Base
    | EntityKind.Environment -> None

// ── Layer collection ──

/// The live layer slice in authored order, allocation-free.
let layerSpan (zone: Zone) : Span<EnvironmentLayer> =
    Span<EnvironmentLayer>(zone.Layers, 0, zone.LayerCount)

/// The layer with the given id, or ValueNone.
let tryLayer (zone: Zone) (layerId: uint32) : EnvironmentLayer voption =
    let mutable found = ValueNone
    let mutable i = 0
    while found.IsNone && i < zone.LayerCount do
        if zone.Layers.[i].Id = layerId then found <- ValueSome zone.Layers.[i]
        i <- i + 1
    found

/// The live layers in order (a copy for cold-path staging capture).
let captureLayers (zone: Zone) : EnvironmentLayer array =
    if zone.LayerCount = 0 then Array.empty else Array.sub zone.Layers 0 zone.LayerCount

let tryLayerIndex (zone: Zone) (layerId: uint32) : int option =
    let mutable found = None
    let mutable i = 0
    while found.IsNone && i < zone.LayerCount do
        if zone.Layers.[i].Id = layerId then found <- Some i
        i <- i + 1
    found

// ── Part motion runtime (spec 122) ──

let private removeMotionAt (zone: Zone) (index: int) : unit =
    for k in index .. zone.ActiveMotionCount - 2 do
        zone.ActiveMotions.[k] <- zone.ActiveMotions.[k + 1]
    zone.ActiveMotionCount <- zone.ActiveMotionCount - 1

let private dropPartMotionsForRef (zone: Zone) (ref: EntityRef) : bool =
    let mutable removed = false
    let mutable i = 0
    while i < zone.ActiveMotionCount do
        if zone.ActiveMotions.[i].Part = ref then
            do removeMotionAt zone i
            removed <- true
        else i <- i + 1
    removed

let private dropLayerMotions (zone: Zone) (epoch: uint32) : bool =
    let mutable removed = false
    let mutable i = 0
    while i < zone.ActiveMotionCount do
        if zone.ActiveMotions.[i].Part.Epoch = epoch then
            do removeMotionAt zone i
            removed <- true
        else i <- i + 1
    removed

/// Whether a pending cue's session-wide token still names an active motion in this zone.
let hasActiveMotion (zone: Zone) (token: uint64) : bool =
    let mutable found = false
    let mutable i = 0
    while not found && i < zone.ActiveMotionCount do
        if zone.ActiveMotions.[i].Token = token then found <- true
        i <- i + 1
    found

/// Whether a part currently has an active motion (used by collider rebuilds and collision toggles).
let partMotionActiveForRef (zone: Zone) (ref: EntityRef) : bool =
    let mutable found = false
    let mutable i = 0
    while not found && i < zone.ActiveMotionCount do
        if zone.ActiveMotions.[i].Part = ref then found <- true
        i <- i + 1
    found

let private syncPartBodyAtRef (zone: Zone) (world: Physics.World) (ref: EntityRef) (local: Transform) (sensor: bool) : unit =
    match tryLayerIndexForPart zone ref with
    | ValueNone -> ()
    | ValueSome li ->
        let layer = zone.Layers.[li]
        if layer.Parts.IsAlive(handleOf ref) then
            let p = &layer.Parts.Get(handleOf ref)
            match p.Physics with
            | Some ph ->
                let worldPose = Entity.composeTransform layer.Placement local
                do Physics.setBodyTransform world ph.Body worldPose.Position worldPose.Rotation
                do Physics.setBodySensor world ph.Body sensor
            | None -> ()

let private writePartRuntimePose (zone: Zone) (world: Physics.World) (ref: EntityRef) (pose: Transform) : unit =
    match tryLayerIndexForPart zone ref with
    | ValueNone -> ()
    | ValueSome li ->
        let layer = zone.Layers.[li]
        if layer.Parts.IsAlive(handleOf ref) then
            let p = &layer.Parts.Get(handleOf ref)
            let closed = p.State.Base.Transform
            if PartMotion.sameTransform pose closed then p.Runtime <- noPartRuntimePose
            else p.Runtime <- { HasPose = true; Pose = pose }
            match p.Physics with
            | Some ph ->
                let worldPose = Entity.composeTransform layer.Placement pose
                do Physics.setBodyTransform world ph.Body worldPose.Position worldPose.Rotation
                do Physics.setBodySensor world ph.Body false
            | None -> ()
            do EnvironmentBatch.markDirty zone.Batch

/// Resolve an authored part-motion target: first exact layer in zone order, resident,
/// exactly one live exact part name, and an authored definition for that name.
let tryResolvePartMotion (zone: Zone) (layerName: string) (partName: string) : Result<PartMotionTarget, string> =
    let mutable layerIndex = None
    let mutable i = 0
    while layerIndex.IsNone && i < zone.LayerCount do
        if String.Equals(zone.Layers.[i].Name, layerName, StringComparison.Ordinal) then layerIndex <- Some i
        i <- i + 1
    match layerIndex with
    | None -> Error (sprintf "no layer named '%s'" layerName)
    | Some li ->
    let layer = zone.Layers.[li]
    if layer.State <> Active then Error (sprintf "layer '%s' is not resident" layerName) else

    let slots = layer.Parts.Slots
    let mutable count = 0
    let mutable foundRef = None
    let mutable j = 0
    while j < slots.Length do
        let slot = &slots.[j]
        if slot.Alive && String.Equals(slot.Value.State.Base.Name, partName, StringComparison.Ordinal) then
            count <- count + 1
            foundRef <- Some (partRef layer.PartEpoch (uint32 j) slot.Generation)
        j <- j + 1
    if count = 0 then Error (sprintf "no part named '%s' in layer '%s'" partName layerName) else
    if count > 1 then Error (sprintf "part name '%s' is ambiguous in layer '%s'" partName layerName) else

    let ref = foundRef.Value
    match layer.PartMotions.TryFind partName with
    | None -> Error (sprintf "part '%s' has no motion definition" partName)
    | Some definition ->
        let p = &layer.Parts.Get(handleOf ref)
        let closed = p.State.Base.Transform
        let effective = effectiveTransform p
        Ok { Ref = ref; Definition = definition; ClosedPose = closed; EffectivePose = effective }

/// Begin a positive-duration motion, superseding any existing motion for the part. The caller
/// supplies the session-wide token and the absolute local target pose.
let beginPartMotion (zone: Zone) (world: Physics.World) (ref: EntityRef) (startPose: Transform) (targetPose: Transform) (now: float) (duration: float) (token: uint64) : unit =
    ignore (dropPartMotionsForRef zone ref)
    if zone.ActiveMotionCount = zone.ActiveMotions.Length then
        let capacity = max 4 (if zone.ActiveMotions.Length = 0 then 4 else zone.ActiveMotions.Length * 2)
        let next = Array.zeroCreate capacity
        if zone.ActiveMotionCount > 0 then Array.blit zone.ActiveMotions 0 next 0 zone.ActiveMotionCount
        zone.ActiveMotions <- next
    zone.ActiveMotions.[zone.ActiveMotionCount] <-
        { Token = token
          Part = ref
          StartPose = startPose
          TargetPose = targetPose
          StartTime = now
          Duration = duration }
    zone.ActiveMotionCount <- zone.ActiveMotionCount + 1
    do syncPartBodyAtRef zone world ref startPose true
    do EnvironmentBatch.markDirty zone.Batch

/// Cancel any motion for a part, restoring solid collision at its current effective pose.
let cancelPartMotion (zone: Zone) (world: Physics.World) (ref: EntityRef) : bool =
    let removed = dropPartMotionsForRef zone ref
    if removed then
        match tryLayerIndexForPart zone ref with
        | ValueNone -> ()
        | ValueSome li ->
            let layer = zone.Layers.[li]
            if layer.Parts.IsAlive(handleOf ref) then
                let p = &layer.Parts.Get(handleOf ref)
                do syncPartBodyAtRef zone world ref (effectiveTransform p) false
            do EnvironmentBatch.markDirty zone.Batch
    removed

/// Land a part immediately on an absolute local target pose with solid collision, dropping any motion.
let settlePartMotion (zone: Zone) (world: Physics.World) (ref: EntityRef) (targetPose: Transform) : unit =
    ignore (dropPartMotionsForRef zone ref)
    do writePartRuntimePose zone world ref targetPose

/// Advance every active motion in the zone against play time `now`.
let advancePartMotions (zone: Zone) (world: Physics.World) (now: float) : unit =
    if zone.ActiveMotionCount = 0 then () else

    let mutable i = 0
    while i < zone.ActiveMotionCount do
        let motion = zone.ActiveMotions.[i]
        let mutable remove = false
        match tryLayerIndexForPart zone motion.Part with
        | ValueNone -> remove <- true
        | ValueSome li ->
            let layer = zone.Layers.[li]
            if not (layer.Parts.IsAlive(handleOf motion.Part)) then remove <- true else

            let p = &layer.Parts.Get(handleOf motion.Part)
            let deadline = motion.StartTime + motion.Duration
            let mutable localPose = motion.TargetPose
            let mutable sensor = false
            if now >= deadline then
                let settled = motion.TargetPose
                if PartMotion.sameTransform settled p.State.Base.Transform then p.Runtime <- noPartRuntimePose
                else p.Runtime <- { HasPose = true; Pose = settled }
                remove <- true
                localPose <- settled
                sensor <- false
            else
                let t = float32 ((now - motion.StartTime) / motion.Duration)
                let pose = PartMotion.interpolate motion.StartPose motion.TargetPose (max 0.0f (min 1.0f t))
                p.Runtime <- { HasPose = true; Pose = pose }
                localPose <- pose
                sensor <- true
            match p.Physics with
            | Some ph ->
                let worldPose = Entity.composeTransform layer.Placement localPose
                do Physics.setBodyTransform world ph.Body worldPose.Position worldPose.Rotation
                do Physics.setBodySensor world ph.Body sensor
            | None -> ()
            do EnvironmentBatch.markDirty zone.Batch
        if remove then do removeMotionAt zone i else i <- i + 1

/// Drop all motions and runtime poses in one layer, restoring authored poses and solid bodies.
let private clearLayerRuntimeAndMotions (zone: Zone) (world: Physics.World) (layerIndex: int) : unit =
    let layer = zone.Layers.[layerIndex]
    let mutable layerHasMotions = false
    let mutable mi = 0
    while not layerHasMotions && mi < zone.ActiveMotionCount do
        if zone.ActiveMotions.[mi].Part.Epoch = layer.PartEpoch then layerHasMotions <- true
        mi <- mi + 1
    let slots = layer.Parts.Slots
    let mutable changed = false
    for k in 0 .. slots.Length - 1 do
        let slot = &slots.[k]
        if slot.Alive then
            let p = &layer.Parts.Get { Index = uint32 k; Generation = slot.Generation }
            let activeRef = layerHasMotions && partMotionActiveForRef zone (partRef layer.PartEpoch (uint32 k) slot.Generation)
            if p.Runtime.HasPose || activeRef then
                changed <- true
                p.Runtime <- noPartRuntimePose
                match p.Physics with
                | Some ph ->
                    let worldPose = Entity.composeTransform layer.Placement p.State.Base.Transform
                    do Physics.setBodyTransform world ph.Body worldPose.Position worldPose.Rotation
                    do Physics.setBodySensor world ph.Body false
                | None -> ()
    let dropped = dropLayerMotions zone layer.PartEpoch
    if changed || dropped then do EnvironmentBatch.markDirty zone.Batch

/// Drop all motions and runtime poses for one layer (by id), restoring authored poses and solid bodies.
let clearLayerPartMotions (zone: Zone) (world: Physics.World) (layerId: uint32) : unit =
    match tryLayerIndex zone layerId with
    | None -> ()
    | Some index -> do clearLayerRuntimeAndMotions zone world index

/// Drop all motions and runtime poses in the zone, restoring authored poses and solid bodies.
let clearZonePartMotions (zone: Zone) (world: Physics.World) : unit =
    for i in 0 .. zone.LayerCount - 1 do
        do clearLayerRuntimeAndMotions zone world i

/// Write a layer's authored motion map entry (used by PartMotionSet apply/undo).
let setPartMotion (zone: Zone) (layerId: uint32) (partName: string) (definition: PartMotionDefinition option) : unit =
    match tryLayerIndex zone layerId with
    | None -> ()
    | Some index ->
        let layer = zone.Layers.[index]
        let next =
            match definition with
            | Some d -> Map.add partName d layer.PartMotions
            | None -> Map.remove partName layer.PartMotions
        zone.Layers.[index] <- { layer with PartMotions = next }

let private countLivePartsNamed (layer: EnvironmentLayer) (name: string) : int =
    let mutable count = 0
    layer.Parts.IteriAlive (fun _ _ part ->
        if String.Equals(part.State.Base.Name, name, StringComparison.Ordinal) then count <- count + 1)
    count

/// Whether a name is free for a new/renamed part: no live part, retained motion definition,
/// authored surface assignment key or retained (including orphaned) paint entry.
let partNameAvailable (layer: EnvironmentLayer) (name: string) : bool =
    let hasSurface = layer.Settings.PartSurfaces |> Array.exists (fun entry -> String.Equals(entry.Name, name, StringComparison.Ordinal))
    let hasPaint = layer.Settings.PartPaints |> Array.exists (fun entry -> String.Equals(entry.Name, name, StringComparison.Ordinal))
    not (layer.PartMotions.ContainsKey name) && countLivePartsNamed layer name = 0 && not hasSurface && not hasPaint

/// Whether a part's exact name resolves to exactly one live part in its layer.
let hasUniqueLivePartName (zone: Zone) (ref: EntityRef) : bool =
    match tryLayerForPart zone ref with
    | ValueNone -> false
    | ValueSome layer ->
        match tryEntityAt zone ref with
        | None -> false
        | Some e -> countLivePartsNamed layer e.Name = 1

let private bumpLayersRevision (zone: Zone) : unit =
    zone.LayersRevision <- zone.LayersRevision + 1UL

let private ensureLayerCapacity (zone: Zone) (needed: int) : unit =
    if needed > zone.Layers.Length then
        let capacity = max needed (max 4 (zone.Layers.Length * 2))
        let next = Array.zeroCreate<EnvironmentLayer> capacity
        if zone.LayerCount > 0 then Array.blit zone.Layers 0 next 0 zone.LayerCount
        zone.Layers <- next

/// Aggregate zone environment status (spec 114 FR-015; spec 117 FR-008 skips unloaded layers).
let environmentStatus (zoneName: string) (zone: Zone) : EnvironmentLayer.ZoneEnvironmentStatus =
    EnvironmentLayer.zoneStatus zoneName zone.Layers zone.LayerCount

/// The number of live layers not currently wanted (spec 117 FR-009; spec 118 FR-014).
let unloadedLayerCount (zone: Zone) : int =
    EnvironmentLayer.unloadedCount zone.Layers zone.LayerCount

// ── Collider derivation ──

// Mesh collider merging a contiguous submesh range into one flat vertex/index
// buffer (node-local, unscaled). Fails loudly on an empty range — a part with
// no triangles is a content bug, not a collider-less entity.
let meshCollider (submeshes: EnvironmentAsset.LoadedSubmesh array) (first: int) (count: int) : MeshCollider =
    if first < 0 || count <= 0 || first + count > submeshes.Length then
        failwithf "mesh collider: invalid submesh range (first %d, count %d, of %d submeshes)" first count submeshes.Length
    let mutable positionFloats = 0
    let mutable indexCount = 0
    for i in first .. first + count - 1 do
        positionFloats <- positionFloats + submeshes.[i].Positions.Length
        indexCount <- indexCount + submeshes.[i].Indices.Length
    if indexCount = 0 then
        failwithf "mesh collider: submesh range (first %d, count %d) has no triangles" first count
    let positions = Array.zeroCreate<float32> positionFloats
    let indices = Array.zeroCreate<int> indexCount
    let mutable p = 0
    let mutable t = 0
    let mutable baseVertex = 0
    for i in first .. first + count - 1 do
        let s = submeshes.[i]
        Array.blit s.Positions 0 positions p s.Positions.Length
        for k in 0 .. s.Indices.Length - 1 do
            indices.[t + k] <- s.Indices.[k] + baseVertex
        p <- p + s.Positions.Length
        t <- t + s.Indices.Length
        baseVertex <- baseVertex + s.Positions.Length / 3
    { Positions = positions; Indices = indices }

// The actor capsule radius, matching odin-game's DEFAULT_ACTOR_COLLIDER_RADIUS.
// Actors always collide as a fixed-width capsule around their torso rather than
// a radius derived from their (often arm-span-dominated) bounds.
let defaultActorColliderRadius = 0.35f

// Capsule from asset bounds. IQM is Z-up, so the vertical (height) extent is Z;
// the capsule spans that full height (feet at the entity position) with a fixed
// radius.
let capsuleCollider (bounds: Gltf.Bounds) : CapsuleCollider =
    let height = bounds.Max.Z - bounds.Min.Z
    let halfHeight = max 0.0f (height / 2.0f - defaultActorColliderRadius)
    { Radius = defaultActorColliderRadius; HalfHeight = halfHeight }

// A prop's collider from its binding: a placed prop asset (`Some id`) meshes its
// whole model; an environment part (`None`) meshes its layer's asset part range.
// Unknown asset ids throw via the dictionary indexer.
let private propCollider (assets: Assets.AssetManager) (layer: EnvironmentLayer voption) (binding: AssetBinding) : MeshCollider option =
    match binding.AssetId with
    | Some assetId ->
        let submeshes = EnvironmentAsset.submeshes assets.Props.[assetId]
        Some (meshCollider submeshes 0 submeshes.Length)
    | None ->
    match layer with
    | ValueNone -> failwith "environment part without an owning layer"
    | ValueSome layer ->
    let asset = assets.Environments.[layer.AssetId]
    let submeshes = EnvironmentAsset.submeshes asset
    match EnvironmentAsset.tryPart asset binding.SubmeshIndex binding.SubmeshCount with
    | None -> None
    | Some part ->
    Some (meshCollider submeshes part.SubmeshIndex part.SubmeshCount)

let private actorCollider (assets: Assets.AssetManager) (assetId: string) : CapsuleCollider =
    capsuleCollider assets.Actors.[assetId].Bounds

let private actorSettings (physics: ActorPhysics) : Physics.CapsuleSettings option =
    match physics.Mobility with
    | NoPhysics -> None
    | Dynamic ->
        Some { Motion = Physics.dynamicMotion
               Friction = physics.Friction
               Restitution = physics.Restitution
               Mass = physics.Mass
               GravityFactor = physics.GravityFactor
               AllowSleeping = false }
    | Kinematic ->
        Some { Motion = Physics.kinematicMotion
               Friction = physics.Friction
               Restitution = physics.Restitution
               Mass = physics.Mass
               GravityFactor = physics.GravityFactor
               AllowSleeping = false }

// ── Physics attachment ──

// Bodies are built from the entity's collider and the two are stored together
// (`Entity.PhysicsAttachment`), so a body can never exist without its collider.

let private meshBody (world: Physics.World) (collider: MeshCollider) (transform: Transform) : Physics.BodyId =
    // Bake the entity scale into the vertices (a mesh shape cannot be scaled
    // on the body); the body takes position + rotation.
    let scale = transform.Scale
    let vertices =
        Array.init (collider.Positions.Length / 3) (fun i ->
            Vector3(collider.Positions.[i * 3] * scale.X, collider.Positions.[i * 3 + 1] * scale.Y, collider.Positions.[i * 3 + 2] * scale.Z))
    Physics.createMeshBody world transform.Position transform.Rotation vertices collider.Indices

// The world-space centre of an actor's capsule: the entity position is the feet,
// so the capsule (cylinder half-height + hemisphere radius) sits above it.
let capsuleCenter (transform: Transform) (collider: CapsuleCollider) : Vector3 =
    transform.Position + Entity.capsuleOffset collider

let private capsuleBody (world: Physics.World) (collider: CapsuleCollider) (transform: Transform) (physics: ActorPhysics) : Physics.BodyId =
    match actorSettings physics with
    | None -> invalidOp "capsuleBody: NoPhysics has no capsule"
    | Some settings ->
    Physics.createCapsuleBody world (capsuleCenter transform collider) transform.Rotation collider.HalfHeight collider.Radius settings

// Attach physics to an entity: derive its collider and build the body in the
// supplied world; for props, the attachment is None when the part binding is
// stale and no collider can be derived.
let private attachActorPhysics (world: Physics.World) (assets: Assets.AssetManager) (state: ActorState) : PhysicsAttachment<CapsuleCollider> option =
    match actorSettings state.Physics with
    | None -> None
    | Some _ ->
    let collider = actorCollider assets state.AssetId
    Some { Collider = collider; Body = capsuleBody world collider state.Base.Transform state.Physics }

let private attachPropPhysics (world: Physics.World) (zone: Zone) (assets: Assets.AssetManager) (layer: EnvironmentLayer voption) (binding: AssetBinding) (transform: Transform) : PhysicsAttachment<MeshCollider> option =
    match propCollider assets layer binding with
    | None -> None
    | Some collider ->
    Some { Collider = collider; Body = meshBody world collider transform }

let private destroyBody (world: Physics.World) (zone: Zone) (attachment: PhysicsAttachment<'T> option) : unit =
    match attachment with
    | None -> ()
    | Some ph ->
    do Physics.destroyBody world ph.Body
    do zone.BodyToEntity.Remove(ph.Body) |> ignore

let private mapBody (zone: Zone) (attachment: PhysicsAttachment<'T> option) (ref: EntityRef) : unit =
    match attachment with
    | None -> ()
    | Some ph ->
    do zone.BodyToEntity.[ph.Body] <- ref

// ── Recorded state ──
//
// A command carries a kind's authored value, taken through `capture*`. Each resolves the
// ref and reads the entity's `State`: the properties the editor authors for that kind, and
// nothing an engine rebuilds. There is no clearing step — a payload is a different type
// from the entity it came from, so it cannot hold a body, a renderer, or a runtime flag in
// the first place. Its mirror is the matching `occupy*`, which builds the entity field by
// field and so fails to build until a new field has been classified as authored, derived,
// or runtime.
//
// Each raises for a stale or wrong-kind ref: every caller resolves the ref through
// `tryEntityAt` first, so a miss here is a broken invariant rather than a condition.

let captureActor (zone: Zone) (ref: EntityRef) : ActorState =
    if ref.Kind <> EntityKind.Actor || not (zone.Actors.IsAlive(handleOf ref)) then
        invalidOp (sprintf "captureActor: %A is not a live actor" ref)

    let actor = zone.Actors.Get(handleOf ref)
    actor.State

let captureProp (zone: Zone) (ref: EntityRef) : PropState =
    if ref.Kind <> EntityKind.Prop || not (zone.Props.IsAlive(handleOf ref)) then
        invalidOp (sprintf "captureProp: %A is not a live prop" ref)

    let prop = zone.Props.Get(handleOf ref)
    prop.State

// A part's record is captured through its environment, so a ref whose epoch no longer
// matches the loaded environment is not a part at all.
let capturePart (zone: Zone) (ref: EntityRef) : PropState =
    match partsFor zone ref with
    | Some parts when parts.IsAlive(handleOf ref) ->
        let part = parts.Get(handleOf ref)
        part.State
    | _ -> invalidOp (sprintf "capturePart: %A is not a live part" ref)

let captureWaypoint (zone: Zone) (ref: EntityRef) : Waypoint =
    if ref.Kind <> EntityKind.Waypoint || not (zone.Waypoints.IsAlive(handleOf ref)) then
        invalidOp (sprintf "captureWaypoint: %A is not a live waypoint" ref)

    let waypoint = zone.Waypoints.Get(handleOf ref)
    waypoint

// The runtime `Triggered` flag is not part of a trigger's authored value, so there is
// nothing to clear here: the trigger system recomputes the flag, and a restore never puts
// back the value the entity happened to have when it was recorded.
let captureTrigger (zone: Zone) (ref: EntityRef) : TriggerState =
    if ref.Kind <> EntityKind.Trigger || not (zone.Triggers.IsAlive(handleOf ref)) then
        invalidOp (sprintf "captureTrigger: %A is not a live trigger" ref)

    let trigger = zone.Triggers.Get(handleOf ref)
    trigger.State

// The zone's placed props, each with the ref it stands at: the authored value a registration records,
// and the slot a replacement has to name to put the prop back where it was — at the generation it had,
// so a ref the author held before an instantiation resolves again afterwards.
let captureProps (zone: Zone) : (EntityRef * PropState) array =
    let props = ResizeArray<EntityRef * PropState>(int zone.Props.Count)
    zone.Props.IteriAlive (fun index generation prop -> props.Add(propRef index generation, prop.State))
    props.ToArray()

// The authored value a trigger is created with: a one-metre radius two metres tall, not
// interactable (empty interact cue), with no prompt and empty event cues. It is only ever a new
// trigger's starting point — what a command records is the value the live trigger holds, so a
// delete or a copy carries the trigger's own shape rather than these defaults.
let private defaultTrigger (entity: Entity) : TriggerState =
    { Base = entity
      Radius = 1.0f
      Height = 2.0f
      Prompt = ""
      Cues = noTriggerCues }

// The authored asset binding a prop state carries. One constructor, so the fields cannot drift
// between a spawn, a restore and an environment part (F-58).
let private bindingOf (state: PropState) : AssetBinding =
    { AssetId = state.AssetId
      SubmeshIndex = state.SubmeshIndex
      SubmeshCount = state.SubmeshCount }

// Change a mesh-backed entity's transform in `map` (a placed prop or an
// environment part), keeping its body in step. A mesh shape bakes the entity
// scale into its vertices, so a move or rotate updates the existing body in
// place; only a scale change rebuilds the shape and its BVH. This keeps dragging
// off the collider-rebuild path.
let private setMeshTransform (zone: Zone) (world: Physics.World) (map: SlotMap<Prop>) (placement: Transform voption) (ref: EntityRef) (transform: Transform) : unit =
    if not (map.IsAlive(handleOf ref)) then () else

    let p = &map.Get(handleOf ref)
    // Scale rebuilds compare the authored local scale directly, never the decomposed world scale.
    let scaleChanged = p.State.Base.Transform.Scale <> transform.Scale
    if scaleChanged && p.Runtime.HasPose then
        p.Runtime <- { p.Runtime with Pose = { p.Runtime.Pose with Scale = transform.Scale } }
    if scaleChanged && ref.Kind = EntityKind.Part then
        let mutable i = 0
        while i < zone.ActiveMotionCount do
            let motion = zone.ActiveMotions.[i]
            if motion.Part = ref then
                zone.ActiveMotions.[i] <-
                    { motion with
                        StartPose = { motion.StartPose with Scale = transform.Scale }
                        TargetPose = { motion.TargetPose with Scale = transform.Scale } }
            i <- i + 1
    let newLocal = if p.Runtime.HasPose then p.Runtime.Pose else transform
    let newWorld =
        match placement with
        | ValueSome parent -> Entity.composeTransform parent newLocal
        | ValueNone -> newLocal
    let attachment =
        match p.Physics with
        | Some ph when not scaleChanged ->
            do Physics.setBodyTransform world ph.Body newWorld.Position newWorld.Rotation
            Some ph
        | Some ph ->
            do destroyBody world zone p.Physics
            let body = meshBody world ph.Collider newWorld
            if partMotionActiveForRef zone ref then do Physics.setBodySensor world body true
            Some { ph with Body = body }
        | None -> None
    do mapBody zone attachment ref
    p <- { p with State.Base.Transform = transform; Physics = attachment }
    do EnvironmentBatch.markDirty zone.Batch

// Change an existing entity's transform at the ref (Actor/Prop/Part/Waypoint/Trigger),
// recreating its body so it follows. No-op for other kinds or a stale/absent ref.
let setTransform (zone: Zone) (world: Physics.World) (ref: EntityRef) (transform: Transform) : unit =
    match ref.Kind with
    | EntityKind.Actor ->
        if not (isAlive zone ref) then () else

        let a = &zone.Actors.Get(handleOf ref)
        let attachment =
            match a.Physics with
            // The capsule shape is independent of the entity's scale, so a move or rotate writes the
            // body's transform in place; only a scale change rebuilds the body (F-06).
            | Some ph when a.State.Base.Transform.Scale = transform.Scale ->
                do Physics.setBodyTransform world ph.Body (capsuleCenter transform ph.Collider) transform.Rotation
                Some ph
            | Some ph ->
                do destroyBody world zone a.Physics
                Some { ph with Body = capsuleBody world ph.Collider transform a.State.Physics }
            | None -> None
        do mapBody zone attachment ref
        a <- { a with State.Base.Transform = transform; Physics = attachment }

    | EntityKind.Prop ->
        do setMeshTransform zone world zone.Props ValueNone ref transform

    | EntityKind.Waypoint ->
        if zone.Waypoints.IsAlive(handleOf ref) then
            let waypoint = &zone.Waypoints.Get(handleOf ref)
            waypoint <- { waypoint with Base = { waypoint.Base with Transform = transform } }

    | EntityKind.Trigger ->
        if zone.Triggers.IsAlive(handleOf ref) then
            let trigger = &zone.Triggers.Get(handleOf ref)
            trigger <- { trigger with State.Base.Transform = transform }

    | EntityKind.Part ->
        match tryLayerIndexForPart zone ref with
        | ValueNone -> ()
        | ValueSome i ->
        let layer = zone.Layers.[i]
        do setMeshTransform zone world layer.Parts (ValueSome layer.Placement) ref transform

    | EntityKind.Environment -> ()

// Re-resolve the slices of live parts matching any key after an identity or membership change.
let private propPaintKey (zone: Zone) (ref: EntityRef) : string =
    PaintTarget.targetKey zone.Instance (PaintTarget.PropScope ref)

let private partPaintKey (zone: Zone) (layerId: uint32) (name: string) (submeshIndex: int) (submeshCount: int) : string =
    PaintTarget.targetKey zone.Instance (PaintTarget.PartScope (layerId, name, submeshIndex, submeshCount))

let private refreshLayerPartsForKeys (zone: Zone) (layerIndex: int) (keys: EnvironmentLayer.PartKey array) : unit =
    let layer = zone.Layers.[layerIndex]
    if layer.State = Active then
        let lookup = EnvironmentLayer.buildPartLookup layer
        let matchesKey (state: PropState) =
            let mutable found = false
            let mutable i = 0
            while not found && i < keys.Length do
                let key = keys.[i]
                if String.Equals(state.Base.Name, key.Name, StringComparison.Ordinal)
                   && state.SubmeshIndex = key.SubmeshIndex
                   && state.SubmeshCount = key.SubmeshCount then
                    found <- true
                i <- i + 1
            found
        let slots = layer.Parts.Slots
        for i in 0 .. slots.Length - 1 do
            let slot = &slots.[i]
            if slot.Alive then
                let p = &layer.Parts.Get { Index = uint32 i; Generation = slot.Generation }
                if matchesKey p.State then
                    let renderer = p.Renderer
                    let paintKey = partPaintKey zone layer.Id p.State.Base.Name p.State.SubmeshIndex p.State.SubmeshCount
                    p.Renderer <- { renderer with Slice = SurfaceResolver.partSliceWithKey zone.Library layer lookup p.State renderer paintKey }
        do EnvironmentBatch.markDirty zone.Batch

// Change an existing entity's name at the ref (Actor/Prop/Part/Waypoint/Trigger). No-op
// for other kinds or a stale/absent ref. A name is a label rather than an identity — refs
// address entities — so the same name may be given to more than one.
let setName (zone: Zone) (ref: EntityRef) (name: string) : unit =
    match ref.Kind with
    | EntityKind.Actor ->
        if zone.Actors.IsAlive(handleOf ref) then
            let actor = &zone.Actors.Get(handleOf ref)
            actor <- { actor with State.Base.Name = name }

    | EntityKind.Prop ->
        if zone.Props.IsAlive(handleOf ref) then
            let p = &zone.Props.Get(handleOf ref)
            p <- { p with State.Base.Name = name }

    | EntityKind.Waypoint ->
        if zone.Waypoints.IsAlive(handleOf ref) then
            let waypoint = &zone.Waypoints.Get(handleOf ref)
            waypoint <- { waypoint with Base = { waypoint.Base with Name = name } }

    | EntityKind.Trigger ->
        if zone.Triggers.IsAlive(handleOf ref) then
            let trigger = &zone.Triggers.Get(handleOf ref)
            trigger <- { trigger with State.Base.Name = name }

    | EntityKind.Part ->
        match tryLayerIndexForPart zone ref with
        | ValueNone -> ()
        | ValueSome index ->
            let layer = zone.Layers.[index]
            if layer.Parts.IsAlive(handleOf ref) then
                let p = &layer.Parts.Get(handleOf ref)
                let oldName = p.State.Base.Name
                if oldName <> name then
                    let submeshIndex = p.State.SubmeshIndex
                    let submeshCount = p.State.SubmeshCount
                    let resolution = EnvironmentLayer.partResolutionIn layer.Parts oldName submeshIndex submeshCount
                    let surfaces, paints =
                        match resolution with
                        | EnvironmentLayer.Unique ->
                            let renamed = Surface.renamePart layer.Settings.PartSurfaces oldName submeshIndex submeshCount name
                            let surfaces =
                                match renamed with
                                | Error reason -> invalidOp (sprintf "part rename: %s" reason)
                                | Ok surfaces -> surfaces
                            let paints =
                                match EnvironmentLayer.renamePartPaint layer.Settings.PartPaints oldName submeshIndex submeshCount name with
                                | Error reason -> invalidOp (sprintf "part paint rename: %s" reason)
                                | Ok paints -> paints
                            surfaces, paints
                        | EnvironmentLayer.Missing | EnvironmentLayer.Ambiguous -> layer.Settings.PartSurfaces, layer.Settings.PartPaints
                    p <- { p with State.Base.Name = name }
                    let existingMotion = layer.PartMotions.TryFind oldName
                    let moved =
                        match existingMotion with
                        | Some definition -> layer.PartMotions |> Map.remove oldName |> Map.add name definition
                        | None -> layer.PartMotions
                    zone.Layers.[index] <- { layer with Settings = { layer.Settings with PartSurfaces = surfaces; PartPaints = paints }; PartMotions = moved }
                    do refreshLayerPartsForKeys zone index [| EnvironmentLayer.partKey oldName submeshIndex submeshCount; EnvironmentLayer.partKey name submeshIndex submeshCount |]

    | EntityKind.Environment -> ()

/// The authored base flags of a live entity (spec 108). A stale ref fails loudly; the MCP tool
/// validates liveness first so bad agent input is a structured error at that boundary.
let captureFlags (zone: Zone) (ref: EntityRef) : EntityFlags =
    match tryEntityAt zone ref with
    | Some e -> { Enabled = e.Enabled; Visible = e.Visible; Selectable = e.Selectable; Draggable = e.Draggable }
    | None -> invalidOp (sprintf "captureFlags: %A is not a live entity" ref)

/// Write the four authored base flags at the ref for any addressable kind; no-op for a stale ref or the
/// environment, matching `setTransform`/`setName`. Flags are authored state only — no body rebuild.
let setFlags (zone: Zone) (ref: EntityRef) (flags: EntityFlags) : unit =
    let apply (e: Entity) : Entity =
        { e with Enabled = flags.Enabled; Visible = flags.Visible; Selectable = flags.Selectable; Draggable = flags.Draggable }
    match ref.Kind with
    | EntityKind.Actor ->
        if zone.Actors.IsAlive(handleOf ref) then
            let actor = &zone.Actors.Get(handleOf ref)
            actor <- { actor with State.Base = apply actor.State.Base }
    | EntityKind.Prop ->
        if zone.Props.IsAlive(handleOf ref) then
            let p = &zone.Props.Get(handleOf ref)
            p <- { p with State.Base = apply p.State.Base }
    | EntityKind.Waypoint ->
        if zone.Waypoints.IsAlive(handleOf ref) then
            let waypoint = &zone.Waypoints.Get(handleOf ref)
            waypoint <- { waypoint with Base = apply waypoint.Base }
    | EntityKind.Trigger ->
        if zone.Triggers.IsAlive(handleOf ref) then
            let trigger = &zone.Triggers.Get(handleOf ref)
            trigger <- { trigger with State.Base = apply trigger.State.Base }
    | EntityKind.Part ->
        match partsFor zone ref with
        | None -> ()
        | Some parts ->
        if parts.IsAlive(handleOf ref) then
            let p = &parts.Get(handleOf ref)
            p <- { p with State.Base = apply p.State.Base }
    | EntityKind.Environment -> ()

// Build a prop renderer from a binding: a placed prop asset (`Some id`) or an
// environment part (`None`, the part's submesh range in its owning layer's asset).
let private propRenderer (assets: Assets.AssetManager) (layer: EnvironmentLayer voption) (binding: AssetBinding) : EnvironmentRender.EnvironmentRender =
    match binding.AssetId with
    | Some assetId -> Assets.createPropRender assets assetId
    | None ->
    match layer with
    | ValueSome layer -> Assets.createPartRender assets layer.AssetId binding.SubmeshIndex binding.SubmeshCount
    | ValueNone -> failwith "environment part without an owning layer"

// `Occupy` requires the recorded slot to be free. Check before building any GPU or
// physics resources, so a slot stolen by an untracked `Add` fails cheaply rather
// than after allocating a renderer and a body that the raise would leak.
let private ensureSlotFree (map: SlotMap<'T>) (ref: EntityRef) : unit =
    if map.IsOccupied(ref.Index) then
        invalidOp (sprintf "slot %d of ref %A is occupied — a recorded slot was reused by an untracked Add" ref.Index ref)

// Place an authored trigger value at a ref's slot: the restore path for a deleted or
// copied trigger. The runtime flag starts clear — it is the trigger system's to recompute.
// Raises when the slot is not free.
let occupyTrigger (zone: Zone) (ref: EntityRef) (state: TriggerState) : unit =
    do ensureSlotFree zone.Triggers ref
    do zone.Triggers.Occupy(handleOf ref, { State = state; Triggered = false })

// ── Restoring a recorded record ──
//
// The mirror of `capture*`: each builds its kind's record field by field from the payload
// and rebuilds what a command does not carry — the body and the renderer — so a field
// added to a kind fails to build here until its author says whether it is authored (copied
// from the payload), derived (rebuilt), or runtime (left blank).
//
// The recorded slot is always free when a restore runs: entities are only ever added to
// their own kind's map by `Spawning`, which pairs every add with the command that reverses
// it. `ensureSlotFree` therefore turns a slot stolen by an untracked add into a loud
// failure, and does so before any GPU or physics resource is built.

let private actorRendererWithShader (library: ShaderLibrary.ShaderLibrary) (shader: Surface.ActorShaderReference option) (renderer: ActorRender.ActorRender) : ActorRender.ActorRender =
    let mutable value = renderer
    do ActorRender.applyShader library shader &value
    value

let occupyActor (zone: Zone) (world: Physics.World) (assets: Assets.AssetManager) (ref: EntityRef) (state: ActorState) : unit =
    do ensureSlotFree zone.Actors ref
    let renderer = Assets.createActorRender assets state.AssetId |> actorRendererWithShader zone.Library state.Shader
    let attachment = attachActorPhysics world assets state
    do zone.Actors.Occupy(handleOf ref, { State = state
                                          Physics = attachment
                                          Renderer = renderer })
    do mapBody zone attachment ref

let private reportUnresolvedPropSurfaces (context: EnvironmentLayer.DiagnosticContext) (library: ShaderLibrary.ShaderLibrary) (state: PropState) (renderer: EnvironmentRender.EnvironmentRender) : unit =
    let issues = SurfaceResolver.unresolvedAssignments library None renderer.Asset renderer.SubmeshIndex renderer.SubmeshCount renderer.Bounds state.Surfaces
    let location = EnvironmentLayer.diagnosticLocation context
    for reason in issues do
        do Diagnostics.reportf "%sprop '%s': %s" location state.Base.Name reason

/// Restore a standalone prop in a zone; `context` supplies the diagnostic location where known.
let occupyPropWith (context: EnvironmentLayer.DiagnosticContext) (zone: Zone) (world: Physics.World) (assets: Assets.AssetManager) (ref: EntityRef) (state: PropState) : unit =
    do ensureSlotFree zone.Props ref
    let binding = bindingOf state
    let created = propRenderer assets ValueNone binding
    let renderer = { created with Slice = SurfaceResolver.propSliceWithKey zone.Library state created (propPaintKey zone ref) }
    let attachment = attachPropPhysics world zone assets ValueNone binding state.Base.Transform
    do zone.Props.Occupy(handleOf ref, { State = state
                                         Physics = attachment
                                         Renderer = renderer
                                         Runtime = noPartRuntimePose })
    do mapBody zone attachment ref
    do EnvironmentBatch.markDirty zone.Batch
    do reportUnresolvedPropSurfaces context zone.Library state renderer

let occupyProp (zone: Zone) (world: Physics.World) (assets: Assets.AssetManager) (ref: EntityRef) (state: PropState) : unit =
    occupyPropWith EnvironmentLayer.noDiagnosticContext zone world assets ref state

// A part restore only runs while its owning layer still exists (LIFO makes an epoch mismatch a
// broken invariant, not a no-op). An active layer rebuilds resources from its placement/collision;
// an unloaded, loading, failed or incompatible layer restores authored state only and attaches
// resources when it next becomes active.
let occupyPart (zone: Zone) (world: Physics.World) (assets: Assets.AssetManager) (ref: EntityRef) (state: PropState) : unit =
    match tryLayerIndexForPart zone ref with
    | ValueNone -> failwithf "occupyPart: part ref %A does not belong to a live layer" ref
    | ValueSome i ->
    let layer = zone.Layers.[i]
    do ensureSlotFree layer.Parts ref
    if layer.State = Active && Assets.isEnvironmentResident assets layer.AssetId then
        let binding = bindingOf state
        let created = propRenderer assets (ValueSome layer) binding
        let paintKey = partPaintKey zone layer.Id state.Base.Name state.SubmeshIndex state.SubmeshCount
        let renderer = { created with Slice = SurfaceResolver.partSliceWithKey zone.Library layer (EnvironmentLayer.buildPartLookup layer) state created paintKey }
        let worldTransform = Entity.composeTransform layer.Placement state.Base.Transform
        let attachment =
            if layer.Settings.Collision then attachPropPhysics world zone assets (ValueSome layer) binding worldTransform
            else None
        do layer.Parts.Occupy(handleOf ref, { State = state
                                              Physics = attachment
                                              Renderer = renderer
                                              Runtime = noPartRuntimePose })
        do mapBody zone attachment ref
        do EnvironmentBatch.markDirty zone.Batch
        do refreshLayerPartsForKeys zone i [| EnvironmentLayer.partKey state.Base.Name state.SubmeshIndex state.SubmeshCount |]
    else
        do layer.Parts.Occupy(handleOf ref, { State = state
                                              Physics = None
                                              Renderer = Unchecked.defaultof<EnvironmentRender.EnvironmentRender>
                                              Runtime = noPartRuntimePose })

// Toggle an actor's collider overlay. A direct write rather than a command: the overlay
// is an editor visualisation preference, not a scene edit, so toggling it is not an undo
// step. Its value is still carried by whatever command records the actor, so a delete or
// a copy takes it along.
let setShowCollider (zone: Zone) (ref: EntityRef) (show: bool) : unit =
    if zone.Actors.IsAlive(handleOf ref) then
        let actor = &zone.Actors.Get(handleOf ref)
        actor <- { actor with State.ShowCollider = show }

let occupyWaypoint (zone: Zone) (ref: EntityRef) (waypoint: Waypoint) : unit =
    do ensureSlotFree zone.Waypoints ref
    do zone.Waypoints.Occupy(handleOf ref, { Base = waypoint.Base; Next = waypoint.Next })

// ── Removing an entity ──
//
// The teardown half of a delete: free the slot and release what the kind owns. Each is a
// no-op for a stale ref, so a command that runs against an entity the editor has already
// removed does nothing rather than raising.

// Remove a mesh-backed entity (placed prop or environment part) from `map`,
// destroying its body. No-op for a stale ref.
let private removeMeshEntity (zone: Zone) (world: Physics.World) (map: SlotMap<Prop>) (ref: EntityRef) : unit =
    if map.IsAlive(handleOf ref) then
        // Copy the attachment out first: `Remove` mutates the slot.
        let physics = (map.Get(handleOf ref)).Physics
        do destroyBody world zone physics
        do map.Remove(handleOf ref, None)
        do EnvironmentBatch.markDirty zone.Batch

let removeActor (zone: Zone) (world: Physics.World) (ref: EntityRef) : unit =
    if zone.Actors.IsAlive(handleOf ref) then
        let physics = (zone.Actors.Get(handleOf ref)).Physics
        do destroyBody world zone physics
        do zone.Actors.Remove(handleOf ref, Some ActorEntity.releaseRenderer)

let removeProp (zone: Zone) (world: Physics.World) (ref: EntityRef) : unit =
    do removeMeshEntity zone world zone.Props ref

let removePart (zone: Zone) (world: Physics.World) (ref: EntityRef) : unit =
    ignore (dropPartMotionsForRef zone ref)
    match partsFor zone ref with
    | Some parts ->
        let key =
            if parts.IsAlive(handleOf ref) then
                let state = (parts.Get(handleOf ref)).State
                let resolution = EnvironmentLayer.partResolutionIn parts state.Base.Name state.SubmeshIndex state.SubmeshCount
                Some (state.Base.Name, state.SubmeshIndex, state.SubmeshCount, resolution)
            else None
        do removeMeshEntity zone world parts ref
        match key with
        | None -> ()
        | Some (name, submeshIndex, submeshCount, resolution) ->
            let layerIndex = tryLayerIndexForPart zone ref
            match layerIndex with
            | ValueNone -> ()
            | ValueSome li ->
                let layer = zone.Layers.[li]
                // Deleting a uniquely-owned target removes its entry; deleting one of two ambiguous
                // twins keeps the authored key so the remaining target can resolve to it.
                let surfaces =
                    match resolution with
                    | EnvironmentLayer.Unique -> Surface.removePart layer.Settings.PartSurfaces name submeshIndex submeshCount
                    | EnvironmentLayer.Missing | EnvironmentLayer.Ambiguous -> layer.Settings.PartSurfaces
                if surfaces <> layer.Settings.PartSurfaces then
                    zone.Layers.[li] <- { layer with Settings = { layer.Settings with PartSurfaces = surfaces } }
                    do EnvironmentBatch.markDirty zone.Batch
                if resolution = EnvironmentLayer.Ambiguous then
                    do refreshLayerPartsForKeys zone li [| EnvironmentLayer.partKey name submeshIndex submeshCount |]
    | None -> ()

let removeWaypoint (zone: Zone) (ref: EntityRef) : unit =
    if zone.Waypoints.IsAlive(handleOf ref) then
        do zone.Waypoints.Free(handleOf ref)

let removeTrigger (zone: Zone) (ref: EntityRef) : unit =
    if zone.Triggers.IsAlive(handleOf ref) then
        do zone.Triggers.Free(handleOf ref)

// Spawn a new actor from its authored state and return the new ref (renderer + physics attached).
let spawnActor (zone: Zone) (world: Physics.World) (assets: Assets.AssetManager) (state: ActorState) : EntityRef =
    let renderer = Assets.createActorRender assets state.AssetId |> actorRendererWithShader zone.Library state.Shader
    let attachment = attachActorPhysics world assets state
    let handle = zone.Actors.Add({ State = state; Physics = attachment; Renderer = renderer })
    let ref = actorRef handle.Index handle.Generation
    do mapBody zone attachment ref
    ref

/// Change an actor's authored shader reference and refresh its derived appearance in place.
let setActorShader (zone: Zone) (ref: EntityRef) (shader: Surface.ActorShaderReference option) : unit =
    if zone.Actors.IsAlive(handleOf ref) then
        let actor = &zone.Actors.Get(handleOf ref)
        if actor.State.Shader <> shader then
            let state = { actor.State with Shader = shader }
            let renderer = actorRendererWithShader zone.Library shader actor.Renderer
            actor <- { actor with State = state; Renderer = renderer }

/// Change an actor's authored physics, rebuilding its body while keeping its renderer and
/// transform. A `NoPhysics` setting removes the body; a body mode builds a fresh one.
let setActorPhysics (zone: Zone) (world: Physics.World) (assets: Assets.AssetManager) (ref: EntityRef) (physics: ActorPhysics) : unit =
    if zone.Actors.IsAlive(handleOf ref) then
        let actor = &zone.Actors.Get(handleOf ref)
        if actor.State.Physics <> physics then
            let collider =
                match actor.Physics with
                | Some ph -> ph.Collider
                | None -> actorCollider assets actor.State.AssetId
            do destroyBody world zone actor.Physics
            let attachment =
                match actorSettings physics with
                | None -> None
                | Some _ ->
                Some { Collider = collider
                       Body = capsuleBody world collider actor.State.Base.Transform physics }
            actor <- { actor with State = { actor.State with Physics = physics }; Physics = attachment }
            do mapBody zone attachment ref

/// A designated player is always dynamic: promote her if a restored or edited state says otherwise.
let ensurePlayerDynamic (zone: Zone) (world: Physics.World) (assets: Assets.AssetManager) : unit =
    match zone.Player with
    | ValueSome handle when zone.Actors.IsAlive handle ->
        let actor = &zone.Actors.Get handle
        if actor.State.Physics.Mobility <> Dynamic then
            let promoted = { actor.State.Physics with Mobility = Dynamic; GravityFactor = dynamicPhysics.GravityFactor }
            do setActorPhysics zone world assets (actorRef handle.Index handle.Generation) promoted
    | _ -> ()

/// Detach an actor body from the simulation without destroying it: the actor was built into a place that
/// is not active, so it must not simulate. A body already detached is untouched.
let detachActorBody (world: Physics.World) (zone: Zone) (ref: EntityRef) : unit =
    if zone.Actors.IsAlive(handleOf ref) then
        let actor = &zone.Actors.Get(handleOf ref)
        match actor.Physics with
        | Some ph when Physics.isAdded world ph.Body -> do Physics.removeBody world ph.Body
        | _ -> ()

// The first live slot whose payload satisfies `nameOf`, in slot order, or `None`. The one by-name scan
// shared by actors, waypoints and triggers; it stops at the first match (F-57).
let private tryRefByName (slots: Span<Slot<'T>>) (nameOf: 'T -> string) (makeRef: uint32 -> uint32 -> EntityRef) (name: string) : EntityRef option =
    let mutable found = None
    let mutable i = 0
    while found.IsNone && i < slots.Length do
        let slot = &slots.[i]
        if slot.Alive && nameOf slot.Value = name then
            found <- Some (makeRef (uint32 i) slot.Generation)
        i <- i + 1
    found

// The first live actor named `name`, in slot order, or None when there is none. Names are not required to be
// unique: the first match wins, deterministically. Used by the cue's actor ops to resolve the actor an author
// names (spec 072).
let tryActorByName (zone: Zone) (name: string) : EntityRef option =
    tryRefByName zone.Actors.Slots (fun actor -> actor.State.Base.Name) actorRef name

// Build a mesh-backed prop value from an entity + binding, with no resources yet
// (used while building an environment's parts map; activation attaches them).
let private meshProp (entity: Entity) (binding: AssetBinding) : Prop =
    let state = { Base = entity; AssetId = binding.AssetId; SubmeshIndex = binding.SubmeshIndex; SubmeshCount = binding.SubmeshCount; Surfaces = Surface.emptyAssignments; Paints = Map.empty }
    { State = state
      Physics = None
      Renderer = Unchecked.defaultof<EnvironmentRender.EnvironmentRender>
      Runtime = noPartRuntimePose }

// Spawn a placed prop from a complete authored state, preserving authored fields such as surfaces.
let spawnPropStateWith (context: EnvironmentLayer.DiagnosticContext) (zone: Zone) (world: Physics.World) (assets: Assets.AssetManager) (state: PropState) : EntityRef =
    let binding = bindingOf state
    let created = propRenderer assets ValueNone binding
    let attachment = attachPropPhysics world zone assets ValueNone binding state.Base.Transform
    let prop = { State = state; Physics = attachment; Renderer = Unchecked.defaultof<EnvironmentRender.EnvironmentRender>; Runtime = noPartRuntimePose }
    let handle = zone.Props.Add(prop)
    let ref = propRef handle.Index handle.Generation
    let renderer = { created with Slice = SurfaceResolver.propSliceWithKey zone.Library state created (propPaintKey zone ref) }
    let stored = &zone.Props.Get(handle)
    stored <- { stored with Renderer = renderer }
    do mapBody zone attachment ref
    do EnvironmentBatch.markDirty zone.Batch
    do reportUnresolvedPropSurfaces context zone.Library state renderer
    ref

let spawnPropState (zone: Zone) (world: Physics.World) (assets: Assets.AssetManager) (state: PropState) : EntityRef =
    spawnPropStateWith EnvironmentLayer.noDiagnosticContext zone world assets state

// Spawn a placed prop from a full binding (a prop asset, whole model).
let spawnPropBinding (zone: Zone) (world: Physics.World) (assets: Assets.AssetManager) (entity: Entity) (binding: AssetBinding) : EntityRef =
    let state =
        { Base = entity
          AssetId = binding.AssetId
          SubmeshIndex = binding.SubmeshIndex
          SubmeshCount = binding.SubmeshCount
          Surfaces = Surface.emptyAssignments
          Paints = Map.empty }
    spawnPropState zone world assets state

// Spawn a placed prop asset (whole model).
let spawnProp (zone: Zone) (world: Physics.World) (assets: Assets.AssetManager) (entity: Entity) (assetId: string) : EntityRef =
    spawnPropBinding zone world assets entity { AssetId = Some assetId; SubmeshIndex = 0; SubmeshCount = 0 }

// ── Waypoints ──

// Spawn a waypoint from its base entity and return its ref. Waypoints carry no
// renderer or body, so no world/assets are needed.
let spawnWaypoint (zone: Zone) (entity: Entity) : EntityRef =
    let handle = zone.Waypoints.Add({ Base = entity; Next = None })
    waypointRef handle.Index handle.Generation

// The waypoint a waypoint's chain continues at, if that link still resolves: the source
// must be a live waypoint, the link must exist, and its target must resolve as a live
// waypoint. Pure: an unresolvable link is left where it is, because it becomes live
// again if undo restores the waypoint it names.
// The waypoint a waypoint's chain continues at, if that link still resolves: the source
// must be a live waypoint and the target must resolve as a live waypoint. Otherwise
// there is no next. Pure: a link whose target is gone is left exactly as it is and simply
// stops resolving, so it becomes live again if undo restores the waypoint it names.
let waypointNext (zone: Zone) (ref: EntityRef) : EntityRef option =
    if ref.Kind <> EntityKind.Waypoint then None else
    if not (zone.Waypoints.IsAlive(handleOf ref)) then None else

    match (zone.Waypoints.Get(handleOf ref)).Next with
    | Some target when isAlive zone target -> Some target
    | _ -> None

// Point a waypoint at another (`Some target`), or end its chain (`None`). A waypoint
// cannot be its own next and a link is only ever between waypoints; both are
// preconditions the editor's disabled actions keep unreachable. The target is not
// required to be alive: undoing a delete can restore a link before the waypoint it
// names is back, and such a link simply does not resolve.
// Point a waypoint at another (`Some target`), or end its chain (`None`). A waypoint
// cannot be its own next and a link is only ever between waypoints; both are
// preconditions the editor's disabled actions keep unreachable. The target is not
// required to be alive: undoing a delete can restore a link while the waypoint it names
// is momentarily gone, and such a link simply does not resolve.
let setWaypointNext (zone: Zone) (ref: EntityRef) (next: EntityRef option) : unit =
    if ref.Kind <> EntityKind.Waypoint then invalidOp "setWaypointNext: the source is not a waypoint" else
    if next = Some ref then invalidOp "setWaypointNext: a waypoint cannot be its own next" else
    if not (zone.Waypoints.IsAlive(handleOf ref)) then () else

    let target =
        match next with
        | None -> None
        | Some t ->
        if t.Kind <> EntityKind.Waypoint then invalidOp "setWaypointNext: the target is not a waypoint" else
        Some t

    let waypoint = &zone.Waypoints.Get(handleOf ref)
    waypoint <- { waypoint with Next = target }

// The first live waypoint named `name`, in slot order, or None when there is none. Names are not
// required to be unique: the first match wins, deterministically. Used by the cue's camera ops to
// resolve the waypoint an author typed into a cue (`state/CueEngine.fs`).
let tryWaypointByName (zone: Zone) (name: string) : EntityRef option =
    tryRefByName zone.Waypoints.Slots (fun waypoint -> waypoint.Base.Name) waypointRef name

// The chain starting at `start`, following `Next` links to the end, `start` first. Built in one pass
// (an array, so callers index it in constant time); bounded by the zone's live waypoint count, so a
// chain that loops back on itself terminates rather than running forever. The caller resolves `start`
// with `tryWaypointByName`.
let waypointChain (zone: Zone) (start: EntityRef) : EntityRef array =
    let chain = ResizeArray<EntityRef>(int zone.Waypoints.Count + 1)
    let mutable current = start
    let mutable remaining = int zone.Waypoints.Count
    let mutable more = true
    do chain.Add current
    while more && remaining > 0 do
        match waypointNext zone current with
        | Some next ->
            do chain.Add next
            current <- next
            remaining <- remaining - 1
        | None -> more <- false
    chain.ToArray()

// ── Triggers ──

// Spawn a trigger from its base entity and return its ref, with the default shape.
// Triggers carry no renderer or body, so no world/assets are needed.
let spawnTrigger (zone: Zone) (entity: Entity) : EntityRef =
    let handle = zone.Triggers.Add({ State = defaultTrigger entity; Triggered = false })
    triggerRef handle.Index handle.Generation

// The trigger behind a ref, or ValueNone for another kind or a stale/absent slot. The
// authored payload (shape, flags, prompt), which the shared editor paths cannot reach
// through `tryEntityAt` because that answers the base entity alone. A `voption` because
// the play-mode overlay reads it every frame, and `Trigger` is a struct.
let tryTriggerAt (zone: Zone) (ref: EntityRef) : Trigger voption =
    if ref.Kind <> EntityKind.Trigger then ValueNone else
    if not (zone.Triggers.IsAlive(handleOf ref)) then ValueNone else

    ValueSome (zone.Triggers.Get(handleOf ref))

// Replace a trigger's authored value, leaving its runtime flag alone. Raises for a ref of
// another kind; no-op for a stale or absent one.
let setTrigger (zone: Zone) (ref: EntityRef) (state: TriggerState) : unit =
    if ref.Kind <> EntityKind.Trigger then invalidOp "setTrigger: the ref is not a trigger" else
    if not (zone.Triggers.IsAlive(handleOf ref)) then () else

    let slot = &zone.Triggers.Get(handleOf ref)
    slot <- { slot with State = state }

// The first live trigger named `name`, in slot order, or None. Names are not required to be unique: the
// first match wins, deterministically. Used by the cue's trigger ops to resolve the trigger an author names
// (`state/CueEngine.fs`).
let tryTriggerByName (zone: Zone) (name: string) : EntityRef option =
    tryRefByName zone.Triggers.Slots (fun trigger -> trigger.State.Base.Name) triggerRef name

// ── Environment layers (spec 114) ──

// The authored part states an environment asset starts with: one per mesh-bearing node, with the
// node's accumulated transform decomposed onto the part's entity.
let private assetPartStates (asset: EnvironmentAsset.EnvironmentAsset) : PropState array =
    EnvironmentAsset.parts asset
    |> Array.map (fun part ->
        let mutable scale = Vector3.One
        let mutable rotation = Quaternion.Identity
        let mutable translation = Vector3.Zero
        do Matrix4x4.Decompose(part.World, &scale, &rotation, &translation) |> ignore
        let transform : Transform = { Position = translation; Rotation = rotation; Scale = scale }
        { Base = baseEntity (if part.Name = "" then part.HierarchyPath else part.Name) transform
          AssetId = None
          SubmeshIndex = part.SubmeshIndex
          SubmeshCount = part.SubmeshCount
          Surfaces = Surface.emptyAssignments
          Paints = Map.empty })

let private clearPartAttachments (parts: SlotMap<Prop>) : unit =
    let slots = parts.Slots
    for i in 0 .. slots.Length - 1 do
        let slot = &slots.[i]
        if slot.Alive then
            let p = slot.Value
            slot.Value <- { p with Physics = None; Renderer = Unchecked.defaultof<EnvironmentRender.EnvironmentRender>; Runtime = noPartRuntimePose }

let private attachPart (zone: Zone) (world: Physics.World) (assets: Assets.AssetManager) (layerIndex: int) (lookup: EnvironmentLayer.PartLookup) (handle: Handle) : unit =
    let layer = zone.Layers.[layerIndex]
    let p = &layer.Parts.Get(handle)
    let local = effectiveTransform p
    let binding = bindingOf p.State
    let created = propRenderer assets (ValueSome layer) binding
    let partKey = partPaintKey zone layer.Id p.State.Base.Name p.State.SubmeshIndex p.State.SubmeshCount
    let renderer = { created with Slice = SurfaceResolver.partSliceWithKey zone.Library layer lookup p.State created partKey }
    let worldTransform = Entity.composeTransform layer.Placement local
    let attachment =
        if layer.Settings.Collision then attachPropPhysics world zone assets (ValueSome layer) binding worldTransform
        else None
    let ref = partRef layer.PartEpoch handle.Index handle.Generation
    match attachment with
    | Some ph when partMotionActiveForRef zone ref -> do Physics.setBodySensor world ph.Body true
    | _ -> ()
    p.Renderer <- renderer
    p.Physics <- attachment
    do mapBody zone attachment ref

let private attachLayerParts (zone: Zone) (world: Physics.World) (assets: Assets.AssetManager) (layerIndex: int) : unit =
    let layer = zone.Layers.[layerIndex]
    let lookup = EnvironmentLayer.buildPartLookup layer
    let slots = layer.Parts.Slots
    for i in 0 .. slots.Length - 1 do
        let slot = &slots.[i]
        if slot.Alive then
            do attachPart zone world assets layerIndex lookup { Index = uint32 i; Generation = slot.Generation }
    do EnvironmentBatch.markDirty zone.Batch

let private destroyLayerParts (zone: Zone) (world: Physics.World) (layer: EnvironmentLayer) : unit =
    let slots = layer.Parts.Slots
    for i in 0 .. slots.Length - 1 do
        let slot = &slots.[i]
        if slot.Alive then do destroyBody world zone slot.Value.Physics
    do clearPartAttachments layer.Parts
    ignore (dropLayerMotions zone layer.PartEpoch)
    do EnvironmentBatch.reset zone.Batch

let private setLayerCollision (zone: Zone) (world: Physics.World) (assets: Assets.AssetManager) (layerIndex: int) (enabled: bool) : unit =
    let layer = zone.Layers.[layerIndex]
    let slots = layer.Parts.Slots
    for i in 0 .. slots.Length - 1 do
        let slot = &slots.[i]
        if slot.Alive then
            let p = &layer.Parts.Get { Index = uint32 i; Generation = slot.Generation }
            let binding = bindingOf p.State
            let ref = partRef layer.PartEpoch (uint32 i) slot.Generation
            if enabled then
                match p.Physics with
                | Some _ -> ()
                | None ->
                    let worldTransform = Entity.composeTransform layer.Placement (effectiveTransform p)
                    let attachment = attachPropPhysics world zone assets (ValueSome layer) binding worldTransform
                    match attachment with
                    | Some ph when partMotionActiveForRef zone ref -> do Physics.setBodySensor world ph.Body true
                    | _ -> ()
                    p.Physics <- attachment
                    do mapBody zone attachment ref
            else
                match p.Physics with
                | Some _ ->
                    do destroyBody world zone p.Physics
                    p.Physics <- None
                | None -> ()

/// Create a fresh layer value (no zone mutation beyond consuming an id/part epoch).
let createLayer (zone: Zone) (assetId: string) (name: string) : EnvironmentLayer =
    let epoch = zone.NextEpoch + 1u
    zone.NextEpoch <- epoch
    { Id = epoch
      Name = name
      AssetId = assetId
      Placement = transformIdentity
      Settings = defaultLayerSettings
      Link = Linked
      PartEpoch = epoch
      Parts = SlotMap<Prop>(ZoneTemplate.PartsCapacity)
      PartMotions = Map.empty
      SourceRevision = 0UL
      State = Unloaded
      Wanted = EnvironmentLayer.initialWanted defaultLayerSettings
      ProximityDwellSeconds = 0.0f }

let private reportLayerFailure (context: EnvironmentLayer.DiagnosticContext) (oldState: LayerState) (layer: EnvironmentLayer) : unit =
    let location = EnvironmentLayer.diagnosticLocation context
    match layer.State with
    | Failed reason when oldState <> Failed reason ->
        do Diagnostics.reportf "%slayer '%s' (source '%s'): %s" location layer.Name layer.AssetId reason
    | Incompatible reason when oldState <> Incompatible reason ->
        do Diagnostics.reportf "%slayer '%s' (source '%s'): %s" location layer.Name layer.AssetId reason
    | _ -> ()

let private reportUnresolvedPartSurfaces (context: EnvironmentLayer.DiagnosticContext) (zone: Zone) (layer: EnvironmentLayer) (assets: Assets.AssetManager) : unit =
    if layer.State <> Active then () else
    let mutable asset = Unchecked.defaultof<EnvironmentAsset.EnvironmentAsset>
    if assets.Environments.TryGetValue(layer.AssetId, &asset) && EnvironmentAsset.isResident asset then
        let location = EnvironmentLayer.diagnosticLocation context
        match EnvironmentLayer.unresolvedLayerShader zone.Library layer with
        | Some reason -> do Diagnostics.reportf "%slayer '%s' (source '%s'): %s" location layer.Name layer.AssetId reason
        | None ->
            // Deferred geometry eligibility is reported once the layer's layout is available.
            match SurfaceResolver.validateLayerEligibilityCurrent zone.Library layer with
            | Error reason -> do Diagnostics.reportf "%slayer '%s' (source '%s'): %s" location layer.Name layer.AssetId reason
            | Ok () -> ()
        let issues = SurfaceResolver.unresolvedPartSurfaces zone.Library layer asset layer.Parts
        for (surface, reason) in issues do
            let range = sprintf "%d..%d" surface.SubmeshIndex (surface.SubmeshIndex + surface.SubmeshCount - 1)
            do Diagnostics.reportf "%slayer '%s' (source '%s'): part surface '%s' (submeshes %s) %s" location layer.Name layer.AssetId surface.Name range reason

let private reportUnresolvedMotions (context: EnvironmentLayer.DiagnosticContext) (layer: EnvironmentLayer) : unit =
    if layer.PartMotions.IsEmpty || layer.State <> Active then () else
    let issues = EnvironmentLayer.unresolvedMotions layer.Parts layer.PartMotions
    let location = EnvironmentLayer.diagnosticLocation context
    for name in issues do
        do Diagnostics.reportf "%slayer '%s' (source '%s'): motion definition '%s' has no matching part" location layer.Name layer.AssetId name

let private reconcileLayerAt (context: EnvironmentLayer.DiagnosticContext) (zone: Zone) (world: Physics.World) (assets: Assets.AssetManager) (index: int) : unit =
    if not zone.Active then () else
    let mutable layer = zone.Layers.[index]
    let oldState = layer.State
    if not layer.Wanted then
        // not wanted (spec 117/118): tear down any live resources and rest at Unloaded with
        // no request and no diagnostic; parts and SourceRevision are retained for re-enable.
        if layer.State = Active then
            do destroyLayerParts zone world layer
        if layer.State <> Unloaded then
            layer <- { layer with State = Unloaded }
            zone.Layers.[index] <- layer
    else

    let mutable asset = Unchecked.defaultof<EnvironmentAsset.EnvironmentAsset>
    let known = assets.Environments.TryGetValue(layer.AssetId, &asset)
    if known && EnvironmentAsset.isResident asset then
        let revision = EnvironmentAsset.revision asset
        // the steady-state fast path: an active layer already built from this resident unit
        if layer.State = Active && layer.SourceRevision = revision then () else

        let sourceChanged = layer.SourceRevision <> revision
        // a linked layer follows the source layout, rematerialising when the resident unit is new
        if layer.Link = Linked && (sourceChanged || layer.Parts.Count = 0u) then
            if layer.Parts.Count > 0u then do destroyLayerParts zone world layer
            let states = assetPartStates asset
            layer <- { layer with Parts = ZoneTemplate.layerPartsFromTemplate states; SourceRevision = revision; State = Unloaded }
            zone.Layers.[index] <- layer
            do EnvironmentBatch.reset zone.Batch
        // validate editable arrangements against the revised source, marking incompatible on a miss
        let valid =
            match layer.Link with
            | Linked -> Ok ()
            | Editable when sourceChanged || layer.State <> Active -> EnvironmentLayer.validateParts asset layer.Parts
            | Editable -> Ok ()
        match valid with
        | Error reason ->
            if layer.State = Active then do destroyLayerParts zone world layer
            layer <- { layer with State = Incompatible reason; SourceRevision = revision }
            zone.Layers.[index] <- layer
            do reportLayerFailure context oldState layer
        | Ok () ->
            if layer.Link = Editable && sourceChanged && layer.State = Active then
                do destroyLayerParts zone world layer
            layer <- { layer with State = Active; SourceRevision = revision }
            zone.Layers.[index] <- layer
            do attachLayerParts zone world assets index
            do reportUnresolvedPartSurfaces context zone layer assets
            do reportUnresolvedMotions context layer
    else
        // source not resident: tear down any active resources so no stale geometry survives
        if layer.State = Active then
            do destroyLayerParts zone world layer
        let failedReason : string option =
            if not known then Some (sprintf "unknown environment asset '%s'" layer.AssetId) else
            match asset.Residency with
            | EnvironmentAsset.Failed reason -> Some reason
            | _ -> None
        match failedReason with
        | Some reason ->
            layer <- { layer with State = Failed reason }
            zone.Layers.[index] <- layer
            do reportLayerFailure context oldState layer
        | None ->
            match asset.Residency with
            | EnvironmentAsset.Loading ->
                layer <- { layer with State = Loading }
                zone.Layers.[index] <- layer
            | _ ->
                do Assets.requestEnvironment assets layer.AssetId
                layer <- { layer with State = Loading }
                zone.Layers.[index] <- layer

/// Reconcile every layer of a zone with current asset residency/loading state.
let reconcileLayersIn (scenario: string option) (zoneName: string) (zone: Zone) (world: Physics.World) (assets: Assets.AssetManager) : unit =
    let context = EnvironmentLayer.scenarioDiagnosticContext scenario (ValueSome zoneName)
    for i in 0 .. zone.LayerCount - 1 do
        do reconcileLayerAt context zone world assets i

let reconcileLayers (zoneName: string) (zone: Zone) (world: Physics.World) (assets: Assets.AssetManager) : unit =
    reconcileLayersIn None zoneName zone world assets

let private installLayerWith (context: EnvironmentLayer.DiagnosticContext) (index: int) (zone: Zone) (world: Physics.World) (assets: Assets.AssetManager) (layer: EnvironmentLayer) : unit =
    // install the layer in order, starting from Unloaded so reconcile attaches/validates it now
    let recorded =
        { layer with
            State = Unloaded
            Wanted = EnvironmentLayer.initialWanted layer.Settings
            ProximityDwellSeconds = 0.0f }
    do clearPartAttachments recorded.Parts
    zone.NextEpoch <- max zone.NextEpoch (max recorded.Id recorded.PartEpoch)
    let at = max 0 (min index zone.LayerCount)
    do ensureLayerCapacity zone (zone.LayerCount + 1)
    for i = zone.LayerCount downto at + 1 do
        zone.Layers.[i] <- zone.Layers.[i - 1]
    zone.Layers.[at] <- recorded
    zone.LayerCount <- zone.LayerCount + 1
    do bumpLayersRevision zone
    do EnvironmentBatch.reset zone.Batch
    if zone.Active && assets.Environments.ContainsKey recorded.AssetId && recorded.Wanted then do Assets.requestEnvironment assets recorded.AssetId
    do reconcileLayerAt context zone world assets at

/// Add a layer to the zone, request its source and reconcile it immediately when possible.
let installLayer (zone: Zone) (world: Physics.World) (assets: Assets.AssetManager) (layer: EnvironmentLayer) : unit =
    installLayerWith EnvironmentLayer.noDiagnosticContext zone.LayerCount zone world assets layer

let installLayerNamedIn (scenario: string option) (zoneName: string) (zone: Zone) (world: Physics.World) (assets: Assets.AssetManager) (layer: EnvironmentLayer) : unit =
    let context = EnvironmentLayer.scenarioDiagnosticContext scenario (ValueSome zoneName)
    installLayerWith context zone.LayerCount zone world assets layer

let installLayerNamed (zoneName: string) (zone: Zone) (world: Physics.World) (assets: Assets.AssetManager) (layer: EnvironmentLayer) : unit =
    installLayerNamedIn None zoneName zone world assets layer

/// Insert a layer at `index` (clamped to the current order) when restoring a removed layer.
let installLayerNamedAt (zoneName: string) (index: int) (zone: Zone) (world: Physics.World) (assets: Assets.AssetManager) (layer: EnvironmentLayer) : unit =
    installLayerWith (EnvironmentLayer.diagnosticContext (ValueSome zoneName)) index zone world assets layer

/// Remove a layer by id, destroying its part bodies and returning the layer (attachments cleared).
let removeLayer (zone: Zone) (world: Physics.World) (layerId: uint32) : EnvironmentLayer option =
    match tryLayerIndex zone layerId with
    | None -> None
    | Some index ->
    let layer = zone.Layers.[index]
    do destroyLayerParts zone world layer
    for i in index .. zone.LayerCount - 2 do
        zone.Layers.[i] <- zone.Layers.[i + 1]
    zone.LayerCount <- zone.LayerCount - 1
    if zone.LayerCount >= 0 && zone.LayerCount < zone.Layers.Length then
        zone.Layers.[zone.LayerCount] <- Unchecked.defaultof<EnvironmentLayer>
    do bumpLayersRevision zone
    Some layer

/// Replace a recorded layer value in place by id (LayerReset apply/undo), rebuilding resources.
let private replaceLayerWith (context: EnvironmentLayer.DiagnosticContext) (zone: Zone) (world: Physics.World) (assets: Assets.AssetManager) (replacement: EnvironmentLayer) : unit =
    match tryLayerIndex zone replacement.Id with
    | None -> invalidOp (sprintf "replaceLayer: no layer with id %d" replacement.Id)
    | Some index ->
    do destroyLayerParts zone world zone.Layers.[index]
    let incoming =
        { replacement with
            State = if replacement.State = Active then Unloaded else replacement.State
            Wanted = EnvironmentLayer.initialWanted replacement.Settings
            ProximityDwellSeconds = 0.0f }
    do clearPartAttachments incoming.Parts
    zone.Layers.[index] <- incoming
    do bumpLayersRevision zone
    if zone.Active && assets.Environments.ContainsKey incoming.AssetId && incoming.Wanted then do Assets.requestEnvironment assets incoming.AssetId
    do reconcileLayerAt context zone world assets index

let replaceLayer (zone: Zone) (world: Physics.World) (assets: Assets.AssetManager) (replacement: EnvironmentLayer) : unit =
    replaceLayerWith EnvironmentLayer.noDiagnosticContext zone world assets replacement

let replaceLayerNamed (zoneName: string) (zone: Zone) (world: Physics.World) (assets: Assets.AssetManager) (replacement: EnvironmentLayer) : unit =
    replaceLayerWith (EnvironmentLayer.diagnosticContext (ValueSome zoneName)) zone world assets replacement

let renameLayer (zone: Zone) (layerId: uint32) (name: string) : unit =
    match tryLayerIndex zone layerId with
    | None -> ()
    | Some index ->
        let layer = zone.Layers.[index]
        zone.Layers.[index] <- { layer with Name = name }

let setLayerPlacement (zone: Zone) (world: Physics.World) (assets: Assets.AssetManager) (layerId: uint32) (placement: Transform) : unit =
    match EnvironmentLayer.validatePlacement placement with
    | Error reason -> invalidOp reason
    | Ok () ->
    match tryLayerIndex zone layerId with
    | None -> ()
    | Some index ->
    let oldLayer = zone.Layers.[index]
    let updated = { oldLayer with Placement = placement }
    zone.Layers.[index] <- updated
    if oldLayer.State = Active then
        let slots = updated.Parts.Slots
        let scaleChanged = oldLayer.Placement.Scale <> placement.Scale
        for i in 0 .. slots.Length - 1 do
            let slot = &slots.[i]
            if slot.Alive then
                let p = &updated.Parts.Get { Index = uint32 i; Generation = slot.Generation }
                let ref = partRef updated.PartEpoch (uint32 i) slot.Generation
                let local = effectiveTransform p
                let newWorld = Entity.composeTransform placement local
                match p.Physics with
                | Some ph ->
                    let attachment =
                        if not scaleChanged then
                            do Physics.setBodyTransform world ph.Body newWorld.Position newWorld.Rotation
                            Some ph
                        else
                            do destroyBody world zone (Some ph)
                            let body = meshBody world ph.Collider newWorld
                            if partMotionActiveForRef zone ref then do Physics.setBodySensor world body true
                            Some { ph with Body = body }
                    p.Physics <- attachment
                    do mapBody zone attachment ref
                | None -> ()
        do EnvironmentBatch.markDirty zone.Batch

let setLayerSettingsWith (context: EnvironmentLayer.DiagnosticContext) (zone: Zone) (world: Physics.World) (assets: Assets.AssetManager) (layerId: uint32) (settings: LayerSettings) : unit =
    let validation = Surface.validatePartSurfaces settings.PartSurfaces
    match validation with
    | Error reason -> invalidOp (sprintf "layer part surfaces: %s" reason)
    | Ok () ->
    let layerIndex = tryLayerIndex zone layerId
    match layerIndex with
    | None -> ()
    | Some index ->
    let old = zone.Layers.[index]
    let shaderChanged = old.Settings.Shader <> settings.Shader
    if shaderChanged && (settings.Shader.Shader.IsSome || settings.Shader.Overrides.Inside.IsSome) then
        match Surface.validateStaticAssignment settings.Shader with
        | Error reason -> invalidOp (sprintf "layer shader: %s" reason)
        | Ok () ->
        // Selection validates new edits before committing. Undo may restore an assignment accepted
        // while its geometry was unavailable: keep it authored and report it when the layout resolves.
        match SurfaceResolver.validateLayerEligibility zone.Library old settings.Shader with
        | Error _ -> ()
        | Ok () -> ()
    let modeChanged =
        match old.Settings.Streaming, settings.Streaming with
        | Manual _, Manual _ -> false
        | Proximity _, Proximity _ -> false
        | _ -> true
    let wanted, dwell =
        match settings.Streaming with
        | Manual loaded -> loaded, (if modeChanged then 0.0f else old.ProximityDwellSeconds)
        | Proximity _ -> old.Wanted, (if modeChanged then 0.0f else old.ProximityDwellSeconds)
    let updated = { old with Settings = settings; Wanted = wanted; ProximityDwellSeconds = dwell }
    zone.Layers.[index] <- updated
    if old.Settings.Streaming <> settings.Streaming then
        do bumpLayersRevision zone
    if old.Settings.Collision <> settings.Collision && old.State = Active then
        do setLayerCollision zone world assets index settings.Collision
    let surfacesChanged = old.Settings.PartSurfaces <> settings.PartSurfaces
    let paintsChanged = old.Settings.PartPaints <> settings.PartPaints
    if old.Settings.Visible <> settings.Visible || surfacesChanged || shaderChanged || paintsChanged then
        do EnvironmentBatch.markDirty zone.Batch
    if paintsChanged then
        if updated.State = Active && Assets.isEnvironmentResident assets updated.AssetId then
            let lookup = EnvironmentLayer.buildPartLookup updated
            let slots = updated.Parts.Slots
            for i in 0 .. slots.Length - 1 do
                let slot = &slots.[i]
                if slot.Alive then
                    let p = &updated.Parts.Get { Index = uint32 i; Generation = slot.Generation }
                    let state = p.State
                    let renderer = p.Renderer
                    let key = partPaintKey zone layerId state.Base.Name state.SubmeshIndex state.SubmeshCount
                    p.Renderer <- { renderer with Slice = SurfaceResolver.partSliceWithKey zone.Library updated lookup state renderer key }
    if surfacesChanged || shaderChanged then
        // Active parts re-resolve when their assignment entry or the layer selection changed;
        // unloaded layers keep authored settings and resolve when they next attach.
        if updated.State = Active && Assets.isEnvironmentResident assets updated.AssetId then
            let oldAssignments = EnvironmentLayer.buildAssignmentIndex old.Settings.PartSurfaces
            let lookup = EnvironmentLayer.buildPartLookup updated
            let stored (index: EnvironmentLayer.AssignmentIndex) (key: EnvironmentLayer.PartKey) =
                match index.TryGetValue key with
                | true, assignments -> assignments
                | false, _ -> Surface.emptyAssignments
            let slots = updated.Parts.Slots
            for i in 0 .. slots.Length - 1 do
                let slot = &slots.[i]
                if slot.Alive then
                    let p = &updated.Parts.Get { Index = uint32 i; Generation = slot.Generation }
                    let state = p.State
                    let key = EnvironmentLayer.partKey state.Base.Name state.SubmeshIndex state.SubmeshCount
                    if shaderChanged || stored oldAssignments key <> stored lookup.Assignments key then
                        let renderer = p.Renderer
                        let paintKey = partPaintKey zone layerId state.Base.Name state.SubmeshIndex state.SubmeshCount
                        p.Renderer <- { renderer with Slice = SurfaceResolver.partSliceWithKey zone.Library updated lookup state renderer paintKey }
        do reportUnresolvedPartSurfaces context zone updated assets

let setLayerSettings (zone: Zone) (world: Physics.World) (assets: Assets.AssetManager) (layerId: uint32) (settings: LayerSettings) : unit =
    setLayerSettingsWith EnvironmentLayer.noDiagnosticContext zone world assets layerId settings

/// Replace one standalone prop's authored surface assignments and re-resolve its slice.
let setPropSurfacesWith (context: EnvironmentLayer.DiagnosticContext) (zone: Zone) (ref: EntityRef) (surfaces: Surface.Assignments) : unit =
    let validation = Surface.validateAssignments surfaces
    match validation with
    | Error reason -> invalidOp (sprintf "prop surfaces: %s" reason)
    | Ok () ->
    if not (zone.Props.IsAlive(handleOf ref)) then () else
    let p = &zone.Props.Get(handleOf ref)
    let current = p
    if current.State.Surfaces <> surfaces then
        let state = { current.State with Surfaces = surfaces }
        let renderer = { current.Renderer with Slice = SurfaceResolver.propSliceWithKey zone.Library state current.Renderer (propPaintKey zone ref) }
        p <- { current with State = state; Renderer = renderer }
        do EnvironmentBatch.markDirty zone.Batch
        do reportUnresolvedPropSurfaces context zone.Library state renderer

let setPropSurfaces (zone: Zone) (ref: EntityRef) (surfaces: Surface.Assignments) : unit =
    setPropSurfacesWith EnvironmentLayer.noDiagnosticContext zone ref surfaces

/// Apply a transient layer-settings override to every active inheriting part without changing
/// authored state.
let previewLayerSettings (zone: Zone) (layerId: uint32) (settings: LayerSettings) : unit =
    match tryLayer zone layerId with
    | ValueNone -> ()
    | ValueSome layer ->
    if layer.State <> Active then () else
    let preview = { layer with Settings = settings }
    let lookup = EnvironmentLayer.buildPartLookup layer
    let slots = layer.Parts.Slots
    for i in 0 .. slots.Length - 1 do
        let slot = &slots.[i]
        if slot.Alive then
            let p = &layer.Parts.Get { Index = uint32 i; Generation = slot.Generation }
            let renderer = p.Renderer
            let key = partPaintKey zone layer.Id p.State.Base.Name p.State.SubmeshIndex p.State.SubmeshCount
            p.Renderer <- { renderer with Slice = SurfaceResolver.partSliceWithKey zone.Library preview lookup p.State renderer key }
    do EnvironmentBatch.markDirty zone.Batch

/// Apply a transient override to one live part's resolved slice without changing authored state.
let previewPartAssignments (zone: Zone) (layerId: uint32) (partName: string) (submeshIndex: int) (submeshCount: int) (assignments: Surface.Assignments) : unit =
    match tryLayer zone layerId with
    | ValueNone -> ()
    | ValueSome layer ->
    match EnvironmentLayer.partResolutionIn layer.Parts partName submeshIndex submeshCount with
    | EnvironmentLayer.Unique ->
        let slots = layer.Parts.Slots
        let mutable i = 0
        while i < slots.Length do
            let slot = &slots.[i]
            if slot.Alive then
                let p = &layer.Parts.Get { Index = uint32 i; Generation = slot.Generation }
                if String.Equals(p.State.Base.Name, partName, StringComparison.Ordinal)
                   && p.State.SubmeshIndex = submeshIndex
                   && p.State.SubmeshCount = submeshCount then
                    let renderer = p.Renderer
                    let key = partPaintKey zone layer.Id p.State.Base.Name p.State.SubmeshIndex p.State.SubmeshCount
                    p.Renderer <- { renderer with Slice = SurfaceResolver.partSlicePreviewWithKey zone.Library layer p.State renderer assignments key }
            i <- i + 1
        do EnvironmentBatch.markDirty zone.Batch
    | EnvironmentLayer.Missing | EnvironmentLayer.Ambiguous -> ()

/// Apply a transient override to one live prop's resolved slice without changing authored state.
let previewPropAssignments (zone: Zone) (ref: EntityRef) (assignments: Surface.Assignments) : unit =
    if ref.Kind <> EntityKind.Prop || not (zone.Props.IsAlive(handleOf ref)) then () else
    let p = &zone.Props.Get(handleOf ref)
    let renderer = p.Renderer
    let state = { p.State with Surfaces = assignments }
    p.Renderer <- { renderer with Slice = SurfaceResolver.propSliceWithKey zone.Library state renderer (propPaintKey zone ref) }
    do EnvironmentBatch.markDirty zone.Batch

/// Re-resolve every active part and every prop against the zone's current shader library.
let refreshSurfaces (zone: Zone) : unit =
    for i in 0 .. zone.LayerCount - 1 do
        let layer = zone.Layers.[i]
        if layer.State = Active then
            let lookup = EnvironmentLayer.buildPartLookup layer
            let slots = layer.Parts.Slots
            for k in 0 .. slots.Length - 1 do
                let slot = &slots.[k]
                if slot.Alive then
                    let p = &layer.Parts.Get { Index = uint32 k; Generation = slot.Generation }
                    let renderer = p.Renderer
                    let paintKey = partPaintKey zone layer.Id p.State.Base.Name p.State.SubmeshIndex p.State.SubmeshCount
                    p.Renderer <- { renderer with Slice = SurfaceResolver.partSliceWithKey zone.Library layer lookup p.State renderer paintKey }
    let propSlots = zone.Props.Slots
    for k in 0 .. propSlots.Length - 1 do
        let slot = &propSlots.[k]
        if slot.Alive then
            let p = &zone.Props.Get { Index = uint32 k; Generation = slot.Generation }
            let renderer = p.Renderer
            let ref = propRef (uint32 k) slot.Generation
            p.Renderer <- { renderer with Slice = SurfaceResolver.propSliceWithKey zone.Library p.State renderer (propPaintKey zone ref) }
    do EnvironmentBatch.markDirty zone.Batch

/// Re-resolve only the active parts and props whose effective definition changed between two
/// library values; unrelated placements keep their resolved slices (shared-edit/preview invalidation).
let refreshSurfacesChanged (zone: Zone) (previous: ShaderLibrary.ShaderLibrary) (next: ShaderLibrary.ShaderLibrary) : unit =
    let changed = ShaderLibrary.changedDefinitions previous next
    if changed.IsEmpty then () else
    let referenced (chain: Surface.StaticAssignment option list) =
        let oldName = ShaderLibrary.effectiveDefinitionName previous chain
        let newName = ShaderLibrary.effectiveDefinitionName next chain
        (oldName |> Option.exists changed.Contains) || (newName |> Option.exists changed.Contains)
    let mutable dirty = false
    for i in 0 .. zone.LayerCount - 1 do
        let layer = zone.Layers.[i]
        if layer.State = Active then
            let lookup = EnvironmentLayer.buildPartLookup layer
            let slots = layer.Parts.Slots
            for k in 0 .. slots.Length - 1 do
                let slot = &slots.[k]
                if slot.Alive then
                    let p = &layer.Parts.Get { Index = uint32 k; Generation = slot.Generation }
                    let assignments = EnvironmentLayer.assignmentsAt lookup p.State.Base.Name p.State.SubmeshIndex p.State.SubmeshCount
                    let parent = Some layer.Settings.Shader
                    let affected =
                        referenced [ assignments.Whole; parent ]
                        || assignments.Slots |> Array.exists (fun s -> referenced [ Some s.Assignment; assignments.Whole; parent ])
                    if affected then
                        let renderer = p.Renderer
                        let paintKey = partPaintKey zone layer.Id p.State.Base.Name p.State.SubmeshIndex p.State.SubmeshCount
                        let nextSlice = SurfaceResolver.partSliceWithKey zone.Library layer lookup p.State renderer paintKey
                        let nextRenderer = { renderer with Slice = nextSlice }
                        let baseKey = PaintTarget.targetKey zone.Instance (PaintTarget.PartScope (layer.Id, p.State.Base.Name, p.State.SubmeshIndex, p.State.SubmeshCount))
                        markGrassActivations zone baseKey previous next renderer nextRenderer
                        p.Renderer <- nextRenderer
                        dirty <- true
    let propSlots = zone.Props.Slots
    for k in 0 .. propSlots.Length - 1 do
        let slot = &propSlots.[k]
        if slot.Alive then
            let p = &zone.Props.Get { Index = uint32 k; Generation = slot.Generation }
            let assignments = p.State.Surfaces
            let affected =
                referenced [ assignments.Whole ]
                || assignments.Slots |> Array.exists (fun s -> referenced [ Some s.Assignment; assignments.Whole ])
            if affected then
                let renderer = p.Renderer
                let ref = propRef (uint32 k) slot.Generation
                let nextSlice = SurfaceResolver.propSliceWithKey zone.Library p.State renderer (propPaintKey zone ref)
                let nextRenderer = { renderer with Slice = nextSlice }
                let baseKey = PaintTarget.targetKey zone.Instance (PaintTarget.PropScope ref)
                markGrassActivations zone baseKey previous next renderer nextRenderer
                p.Renderer <- nextRenderer
                dirty <- true
    if dirty then do EnvironmentBatch.markDirty zone.Batch

/// Re-resolve every live actor's appearance against the zone's current library, preserving runtime state.
let refreshActors (zone: Zone) : unit =
    let slots = zone.Actors.Slots
    for i in 0 .. slots.Length - 1 do
        let slot = &slots.[i]
        if slot.Alive then
            let actor = &zone.Actors.Get { Index = uint32 i; Generation = slot.Generation }
            let renderer = actorRendererWithShader zone.Library actor.State.Shader actor.Renderer
            if renderer.Appearance <> actor.Renderer.Appearance then
                actor <- { actor with Renderer = renderer }

/// Re-resolve only actors whose referenced definition changed between two library values.
let refreshActorsChanged (zone: Zone) (previous: ShaderLibrary.ShaderLibrary) (next: ShaderLibrary.ShaderLibrary) : unit =
    let changed = ShaderLibrary.changedDefinitions previous next
    if changed.IsEmpty then () else
    let slots = zone.Actors.Slots
    for i in 0 .. slots.Length - 1 do
        let slot = &slots.[i]
        if slot.Alive then
            let actor = &zone.Actors.Get { Index = uint32 i; Generation = slot.Generation }
            match actor.State.Shader with
            | Some (Surface.ActorShaderReference name) when changed.Contains (ShaderLibrary.trimName name) ->
                let renderer = actorRendererWithShader zone.Library actor.State.Shader actor.Renderer
                actor <- { actor with Renderer = renderer }
            | _ -> ()

/// One layer's streaming decision. Fresh evaluation closes the load margin immediately (no stale wanted
/// bit or accumulated dwell); normal evaluation applies the hysteresis/dwell step.
let private streamingDecision (fresh: bool) (assets: Assets.AssetManager) (streaming: bool) (playerPosition: Vector3) (dt: float32) (layer: EnvironmentLayer) : struct (bool * float32) =
    match layer.Settings.Streaming with
    | Manual loaded -> struct (loaded, 0.0f)
    | Proximity proximity ->
        if not streaming then struct (false, 0.0f) else
        let mutable asset = Unchecked.defaultof<EnvironmentAsset.EnvironmentAsset>
        if not (assets.Environments.TryGetValue(layer.AssetId, &asset)) then struct (true, 0.0f) else
        match asset.LocalBounds with
        | None -> struct (true, 0.0f)
        | Some localBounds ->
            let transform = Matrix4x4.CreateFromQuaternion asset.Orientation * EnvironmentLayer.placementMatrix layer
            let bounds = Gltf.transformBounds transform localBounds
            let distanceSquared = EnvironmentLayer.distanceSquaredToBounds playerPosition bounds
            if fresh then
                let loadSquared = proximity.LoadDistance * proximity.LoadDistance
                if distanceSquared <= loadSquared then struct (true, 0.0f) else struct (false, 0.0f)
            else
                EnvironmentLayer.stepProximity proximity distanceSquared layer.Wanted layer.ProximityDwellSeconds dt

let private updateStreamingCore (fresh: bool) (assets: Assets.AssetManager) (streaming: bool) (playerPosition: Vector3) (dt: float32) (zone: Zone) : unit =
    let mutable wantedChanged = false
    for i in 0 .. zone.LayerCount - 1 do
        let layer = zone.Layers.[i]
        let struct (wanted, dwell) = streamingDecision fresh assets streaming playerPosition dt layer
        if wanted <> layer.Wanted || dwell <> layer.ProximityDwellSeconds then
            if wanted <> layer.Wanted then wantedChanged <- true
            zone.Layers.[i] <- { layer with Wanted = wanted; ProximityDwellSeconds = dwell }
    if wantedChanged then do bumpLayersRevision zone

/// Per-frame streaming evaluation (spec 118): derive each layer's runtime wanted bit and dwell from its
/// authored mode. `streaming` is false with no bound player (Proximity layers then rest unwanted); inactive
/// zones are skipped by the caller. Writes runtime fields only when changed and bumps `LayersRevision` once
/// on any flip.
let updateStreaming (assets: Assets.AssetManager) (streaming: bool) (playerPosition: Vector3) (dt: float32) (zone: Zone) : unit =
    updateStreamingCore false assets streaming playerPosition dt zone

/// Fresh streaming evaluation for zone activation and active-zone staging/replacement: a stale or initial
/// wanted bit outside the load margin is cleared instead of being carried through the dwell period.
let updateStreamingFresh (assets: Assets.AssetManager) (streaming: bool) (playerPosition: Vector3) (dt: float32) (zone: Zone) : unit =
    updateStreamingCore true assets streaming playerPosition dt zone

/// Fresh evaluation of one layer by id (active-zone install/replace), leaving sibling layers' hysteresis intact.
let updateLayerStreamingFresh (assets: Assets.AssetManager) (streaming: bool) (playerPosition: Vector3) (layerId: uint32) (zone: Zone) : unit =
    match tryLayerIndex zone layerId with
    | None -> ()
    | Some index ->
        let layer = zone.Layers.[index]
        let struct (wanted, dwell) = streamingDecision true assets streaming playerPosition 0.0f layer
        if wanted <> layer.Wanted || dwell <> layer.ProximityDwellSeconds then
            zone.Layers.[index] <- { layer with Wanted = wanted; ProximityDwellSeconds = dwell }
            if wanted <> layer.Wanted then do bumpLayersRevision zone

let setLayerLink (zone: Zone) (world: Physics.World) (layerId: uint32) (link: LayerLink) : unit =
    match tryLayerIndex zone layerId with
    | None -> ()
    | Some index ->
        let layer = zone.Layers.[index]
        zone.Layers.[index] <- { layer with Link = link }
        do clearLayerRuntimeAndMotions zone world index

/// The before/next layer values for a Reset to Source (spec 114 FR-013), or None when refused.
let buildResetLayer (zone: Zone) (assets: Assets.AssetManager) (layerId: uint32) : (EnvironmentLayer * EnvironmentLayer) option =
    match tryLayerIndex zone layerId with
    | None -> None
    | Some index ->
    let before = zone.Layers.[index]
    if before.Link <> Editable then
        Diagnostics.reportf "reset layer '%s': layer is linked (make it editable first)" before.Name
        None
    elif not (Assets.isEnvironmentResident assets before.AssetId) then
        Diagnostics.reportf "reset layer '%s': source asset '%s' is not resident" before.Name before.AssetId
        None
    else
        let epoch = zone.NextEpoch + 1u
        zone.NextEpoch <- epoch
        let states = assetPartStates assets.Environments.[before.AssetId]
        let next =
            { before with
                PartEpoch = epoch
                Parts = ZoneTemplate.layerPartsFromTemplate states
                SourceRevision = EnvironmentAsset.revision assets.Environments.[before.AssetId]
                State = Unloaded
                Wanted = EnvironmentLayer.initialWanted before.Settings
                ProximityDwellSeconds = 0.0f }
        Some (before, next)

/// Reset an editable layer to its source layout at the same placement/settings (undoable via the
/// returned previous layer value).
let resetLayerToSource (zone: Zone) (world: Physics.World) (assets: Assets.AssetManager) (layerId: uint32) : EnvironmentLayer option =
    match buildResetLayer zone assets layerId with
    | None -> None
    | Some (before, next) ->
        do replaceLayer zone world assets next
        Some before

/// Spawn a duplicate of an editable layer's part into that same layer.
let spawnPartBinding (zone: Zone) (world: Physics.World) (assets: Assets.AssetManager) (partEpoch: uint32) (entity: Entity) (binding: AssetBinding) : EntityRef =
    match tryLayerIndexForPart zone { Kind = EntityKind.Part; Index = 0u; Generation = 0u; Epoch = partEpoch } with
    | ValueNone -> failwith "environment part without an owning layer"
    | ValueSome layerIndex ->
    let layer = zone.Layers.[layerIndex]
    if layer.Link <> Editable then invalidOp "spawnPartBinding: layer is linked; make it editable first" else
    let handle = layer.Parts.Add(meshProp entity binding)
    let ref = partRef layer.PartEpoch handle.Index handle.Generation
    let lookup = EnvironmentLayer.buildPartLookup layer
    do attachPart zone world assets layerIndex lookup handle
    do refreshLayerPartsForKeys zone layerIndex [| EnvironmentLayer.partKey entity.Name binding.SubmeshIndex binding.SubmeshCount |]
    do EnvironmentBatch.markDirty zone.Batch
    ref

// ── A zone's authored contents, recorded and put back ──
//
// The whole of a zone's authored state as one value, for the one caller that needs it: the delete step (spec 048).
// It lives here rather than beside the command that carries it, because it is a zone's record and nothing else is:
// every other command payload is defined where the thing it describes is (`ActorState`, `PropState`, `Environment`
// in `Entity.fs`; `LightSettings` in `Texture.fs`), and `ZoneTemplate` — the same kind of composite, recorded for
// a different purpose — is in `world/` too.
//
// `ZoneContents` is a snapshot *with identity* — it keeps each entity's ref and the live environment, so a restore
// lands in the same slots — which is why it overlaps both `Zone` and `ZoneTemplate`. `docs/ZONE_MODEL_DECISION.md`
// records how the three zone-shaped values relate and recommends when to converge them.

/// The authored contents of one zone: what a delete keeps so the zone can be put back, and nothing a body, a
/// renderer or a batch holds. Each entity is its ref paired with the same authored value a `*Create` carries, so a
/// restore rebuilds it through the one path that builds live entities at all (`occupy*` below).
type ZoneContents =
    { // The incarnation this snapshot was taken from; restoring reuses it, zero allocates fresh.
      Instance : uint64
      Actors : (EntityRef * ActorState) list
      Props : (EntityRef * PropState) list
      Waypoints : (EntityRef * Waypoint) list
      Triggers : (EntityRef * TriggerState) list
      // Live layers carry their own ordered ids/epochs/parts; restoring rebuilds their resources.
      Layers : EnvironmentLayer array
      Light : Texture.LightSettings
      Skydome : Skydome.Settings
      Wind : Grass.WindSettings
      Player : Handle voption }

/// Take a zone's contents. Authored state only: the same maps the per-kind `capture*` readers above answer from.
let captureZone (zone: Zone) : ZoneContents =
    let actors = ResizeArray<EntityRef * ActorState>(int zone.Actors.Count)
    zone.Actors.IteriAlive (fun index generation actor -> actors.Add(actorRef index generation, actor.State))
    let props = ResizeArray<EntityRef * PropState>(int zone.Props.Count)
    zone.Props.IteriAlive (fun index generation prop -> props.Add(propRef index generation, prop.State))
    let waypoints = ResizeArray<EntityRef * Waypoint>(int zone.Waypoints.Count)
    zone.Waypoints.IteriAlive (fun index generation waypoint -> waypoints.Add(waypointRef index generation, waypoint))
    let triggers = ResizeArray<EntityRef * TriggerState>(int zone.Triggers.Count)
    zone.Triggers.IteriAlive (fun index generation trigger -> triggers.Add(triggerRef index generation, trigger.State))
    { Instance = zone.Instance
      Actors = List.ofSeq actors
      Props = List.ofSeq props
      Waypoints = List.ofSeq waypoints
      Triggers = List.ofSeq triggers
      Layers = captureLayers zone
      Light = zone.Light
      Skydome = zone.Skydome
      Wind = zone.Wind
      Player = zone.Player }

/// Put recorded contents into a zone, through the same calls an entity create makes, so a restored zone is built by
/// the one path that builds live entities. The zone must be **active**: `occupy*` creates a body and the body joins
/// the simulation as it is created, so only the active zone's bodies may be built — the caller makes the zone active
/// first (`Undo.undo`).
let private occupyZoneWith (context: EnvironmentLayer.DiagnosticContext) (zone: Zone) (physics: Physics.World) (assets: Assets.AssetManager) (contents: ZoneContents) : unit =
    for layer in contents.Layers do
        let recorded =
            { layer with
                State = Unloaded
                Wanted = EnvironmentLayer.initialWanted layer.Settings
                ProximityDwellSeconds = 0.0f }
        do clearPartAttachments recorded.Parts
        zone.NextEpoch <- max zone.NextEpoch (max recorded.Id recorded.PartEpoch)
        do ensureLayerCapacity zone (zone.LayerCount + 1)
        zone.Layers.[zone.LayerCount] <- recorded
        zone.LayerCount <- zone.LayerCount + 1
        do bumpLayersRevision zone
        do EnvironmentBatch.reset zone.Batch
        if zone.Active && assets.Environments.ContainsKey recorded.AssetId && recorded.Wanted then do Assets.requestEnvironment assets recorded.AssetId
        do reconcileLayerAt context zone physics assets (zone.LayerCount - 1)
    for ref, actor in contents.Actors do occupyActor zone physics assets ref actor
    for ref, prop in contents.Props do occupyPropWith context zone physics assets ref prop
    for ref, waypoint in contents.Waypoints do occupyWaypoint zone ref waypoint
    for ref, trigger in contents.Triggers do occupyTrigger zone ref trigger
    zone.Light <- contents.Light
    zone.Skydome <- contents.Skydome
    zone.Wind <- contents.Wind
    zone.Player <- contents.Player
    zone.TriggerPlayer <- ValueNone
    do ensurePlayerDynamic zone physics assets
    do EnvironmentBatch.markDirty zone.Batch

let occupyZone (zone: Zone) (physics: Physics.World) (assets: Assets.AssetManager) (contents: ZoneContents) : unit =
    occupyZoneWith EnvironmentLayer.noDiagnosticContext zone physics assets contents

let occupyZoneNamed (zoneName: string) (zone: Zone) (physics: Physics.World) (assets: Assets.AssetManager) (contents: ZoneContents) : unit =
    occupyZoneWith (EnvironmentLayer.diagnosticContext (ValueSome zoneName)) zone physics assets contents

/// The contents of a fresh, empty zone — what a reset installs as the new `start` place (spec 084).
let emptyContents : ZoneContents =
    { Instance = 0UL
      Actors = []; Props = []; Waypoints = []; Triggers = []
      Layers = [||]; Light = Texture.defaultLight; Skydome = Skydome.defaultSettings; Wind = Grass.defaultWind; Player = ValueNone }

// ── Zone-level physics lifecycle ──
//
// A switch detaches the outgoing zone's bodies from the simulation and re-attaches
// the incoming zone's, without destroying bodies or shapes (Jolt's RemoveBody/
// AddBody). Deletion is the only place bodies are destroyed.

/// Walk every entity the zone owns — its actors, placed props and the environment's parts — passing
/// each live payload to the matching handler. The three body lifecycle operations share this one
/// traversal (F-56).
let private forEachEntity (zone: Zone) (onActor: Actor -> unit) (onProp: Prop -> unit) : unit =
    let actorSlots = zone.Actors.Slots
    for i in 0 .. actorSlots.Length - 1 do
        let slot = &actorSlots.[i]
        if slot.Alive then onActor slot.Value

    let propSlots = zone.Props.Slots
    for i in 0 .. propSlots.Length - 1 do
        let slot = &propSlots.[i]
        if slot.Alive then onProp slot.Value

    for li in 0 .. zone.LayerCount - 1 do
        let layer = zone.Layers.[li]
        let partSlots = layer.Parts.Slots
        for i in 0 .. partSlots.Length - 1 do
            let slot = &partSlots.[i]
            if slot.Alive then onProp slot.Value

let deactivatePhysics (zone: Zone) (world: Physics.World) : unit =
    let detach (attachment: PhysicsAttachment<'T> option) : unit =
        match attachment with
        | Some ph when Physics.isAdded world ph.Body -> Physics.removeBody world ph.Body
        | _ -> ()
    do forEachEntity zone (fun a -> detach a.Physics) (fun p -> detach p.Physics)

let activatePhysics (zone: Zone) (world: Physics.World) : unit =
    let attach (attachment: PhysicsAttachment<'T> option) : unit =
        match attachment with
        | Some ph when not (Physics.isAdded world ph.Body) -> Physics.addBody world ph.Body
        | _ -> ()
    do forEachEntity zone (fun a -> attach a.Physics) (fun p -> attach p.Physics)
    // Re-sync part bodies from their effective poses and active-motion sensor state.
    for li in 0 .. zone.LayerCount - 1 do
        let layer = zone.Layers.[li]
        let slots = layer.Parts.Slots
        for i in 0 .. slots.Length - 1 do
            let slot = &slots.[i]
            if slot.Alive then
                let p = &layer.Parts.Get { Index = uint32 i; Generation = slot.Generation }
                match p.Physics with
                | Some ph ->
                    let ref = partRef layer.PartEpoch (uint32 i) slot.Generation
                    let worldPose = Entity.composeTransform layer.Placement (effectiveTransform p)
                    do Physics.setBodyTransform world ph.Body worldPose.Position worldPose.Rotation
                    do Physics.setBodySensor world ph.Body (partMotionActiveForRef zone ref)
                | None -> ()
    Physics.optimizeBroadPhase world

// Delete-time cleanup: destroy every body the zone owns (it is inactive, so the
// bodies are detached), release every actor renderer and the zone's static-scene
// batch, and drop the body map. Nothing here is undoable.
let release (zone: Zone) (world: Physics.World) (device: Gpu.Device) : unit =
    let releaseActor (a: Actor) : unit =
        match a.Physics with
        | Some ph -> do Physics.releaseBody world ph.Body
        | None -> ()
        do ActorEntity.releaseRenderer a
    let releaseProp (p: Prop) : unit =
        match p.Physics with
        | Some ph -> do Physics.releaseBody world ph.Body
        | None -> ()
    do forEachEntity zone releaseActor releaseProp

    do EnvironmentBatch.reset zone.Batch
    do EnvironmentBatch.release device zone.Batch
    do GrassBatch.release device zone.Grass
    do zone.GrassActivations.Clear()
    do zone.BodyToEntity.Clear()

// ── paint operations (spec 127) ──

[<Struct>]
type PaintTargetScope =
    | PropPaintTarget of EntityRef
    | PartPaintTarget of LayerId : uint32 * Name : string * SubmeshIndex : int * SubmeshCount : int

let getPropPaint (zone: Zone) (ref: EntityRef) : SplatMap.PaintSet =
    if ref.Kind = EntityKind.Prop && zone.Props.IsAlive(handleOf ref) then
        let prop = &zone.Props.Get(handleOf ref)
        prop.State.Paints
    else Map.empty

let private validateStoredPaints (paints: SplatMap.PaintSet) : Result<unit, string> =
    let failure =
        paints
        |> Map.toList
        |> List.tryPick (fun (_, paint) ->
            match paint with
            | SplatMap.Painted map ->
                match SplatMap.validateMap map with
                | Ok () -> None
                | Error reason -> Some (sprintf "paint map is invalid: %s" reason)
            | SplatMap.Damaged _ -> None)
    match failure with
    | Some reason -> Error reason
    | None -> Ok ()

let private setPropPaintCore (zone: Zone) (ref: EntityRef) (paints: SplatMap.PaintSet) : Result<unit, string> =
    if ref.Kind <> EntityKind.Prop || not (zone.Props.IsAlive(handleOf ref)) then
        Error "prop paint target is missing"
    else
    let prop = &zone.Props.Get(handleOf ref)
    let state = { prop.State with Paints = paints }
    prop <- { prop with State = state }
    if EnvironmentAsset.isResident prop.Renderer.Asset then
        prop.Renderer <- { prop.Renderer with Slice = SurfaceResolver.propSliceWithKey zone.Library state prop.Renderer (propPaintKey zone ref) }
    do EnvironmentBatch.markDirty zone.Batch
    Ok ()

let setPropPaint (zone: Zone) (ref: EntityRef) (paints: SplatMap.PaintSet) : Result<unit, string> =
    match validateStoredPaints paints with
    | Error reason -> Error reason
    | Ok () -> setPropPaintCore zone ref paints

let getPartPaint (zone: Zone) (layerId: uint32) (name: string) (submeshIndex: int) (submeshCount: int) : SplatMap.PaintSet =
    match tryLayerIndex zone layerId with
    | None -> Map.empty
    | Some i -> PaintTarget.paintOfPart zone.Layers.[i].Settings name submeshIndex submeshCount

let private setPartPaintCore (zone: Zone) (layerId: uint32) (name: string) (submeshIndex: int) (submeshCount: int) (paints: SplatMap.PaintSet) : Result<unit, string> =
    match tryLayerIndex zone layerId with
    | None -> Error "paint target layer is missing"
    | Some index ->
    let layer = zone.Layers.[index]
    let settings = PaintTarget.withPartPaint name submeshIndex submeshCount paints layer.Settings
    let updated = { layer with Settings = settings }
    zone.Layers.[index] <- updated
    let lookup = EnvironmentLayer.buildPartLookup updated
    let key = partPaintKey zone layerId name submeshIndex submeshCount
    let slots = updated.Parts.Slots
    for i in 0 .. slots.Length - 1 do
        let slot = &slots.[i]
        if slot.Alive then
            let handle = { Index = uint32 i; Generation = slot.Generation }
            let part = &updated.Parts.Get handle
            let state = part.State
            if state.Base.Name = name && state.SubmeshIndex = submeshIndex && state.SubmeshCount = submeshCount
               && updated.State = Active && EnvironmentAsset.isResident part.Renderer.Asset then
                part.Renderer <- { part.Renderer with Slice = SurfaceResolver.partSliceWithKey zone.Library updated lookup state part.Renderer key }
    do EnvironmentBatch.markDirty zone.Batch
    Ok ()

let setPartPaint (zone: Zone) (layerId: uint32) (name: string) (submeshIndex: int) (submeshCount: int) (paints: SplatMap.PaintSet) : Result<unit, string> =
    match validateStoredPaints paints with
    | Error reason -> Error reason
    | Ok () -> setPartPaintCore zone layerId name submeshIndex submeshCount paints

let getPaint (zone: Zone) (scope: PaintTargetScope) : SplatMap.PaintSet =
    match scope with
    | PropPaintTarget ref -> getPropPaint zone ref
    | PartPaintTarget (layerId, name, submeshIndex, submeshCount) -> getPartPaint zone layerId name submeshIndex submeshCount

let setPaint (zone: Zone) (scope: PaintTargetScope) (paints: SplatMap.PaintSet) : Result<unit, string> =
    match scope with
    | PropPaintTarget ref -> setPropPaint zone ref paints
    | PartPaintTarget (layerId, name, submeshIndex, submeshCount) -> setPartPaint zone layerId name submeshIndex submeshCount paints

/// Set paint already guaranteed valid by its producer (live brush drafts, or restoring a previously
/// accepted value). Avoids the full-map budget scan on the interactive stroke hot path.
let setPaintUnchecked (zone: Zone) (scope: PaintTargetScope) (paints: SplatMap.PaintSet) : Result<unit, string> =
    match scope with
    | PropPaintTarget ref -> setPropPaintCore zone ref paints
    | PartPaintTarget (layerId, name, submeshIndex, submeshCount) -> setPartPaintCore zone layerId name submeshIndex submeshCount paints
