module PaintTarget

// Paint target identity, footprint, visibility/ray helpers, per-map slot summaries and
// placement paint ownership helpers (spec 127, maps spec 132). Pure over live values; no Zone
// dependency so it can compile beside SurfaceResolver and be driven by the editor and tests.

open System
open System.Numerics
open Entity
open EnvironmentLayer
open SplatMap

type TargetScope =
    | PropScope of EntityRef
    | PartScope of LayerId : uint32 * PartName : string * SubmeshIndex : int * SubmeshCount : int

type ChannelConsumer = PaintRoles.ChannelConsumer

type TargetChannel = PaintRoles.TargetChannel

type SlotSummary =
    { SubmeshIndex : int
      Definition : string
      Ground : Surface.Ground
      Channels : Surface.ChannelDefinition array
      EnabledChannels : PaintChannel list
      ChannelTexture : Map<PaintChannel, string>
      ExtraMaps : SplatMap.ExtraMap array
      Roles : ChannelRoles
      Labels : Map<PaintChannel, string>
      Roughness : Surface.ScalarBinding option
      Metallic : Surface.ScalarBinding option
      Grass : Grass.GrassEffect option }

/// Per-map channel summary across the target's slots. Map selection is not part of the target;
/// callers select a map ID and project through `rolesFor`/`roleVectorFor`/`channelsFor`/
/// `channelSummariesFor` or consult `Maps` directly.
type MapSummary =
    { MapId : PaintMapId
      Roles : ChannelRoles
      RoleVector : ChannelRoles
      Channels : PaintChannel list
      ChannelSummaries : TargetChannel array }

type PaintTarget =
    { Key : string
      ZoneInstance : uint64
      Scope : TargetScope
      Name : string
      Bounds : Gltf.Bounds
      WorldTransform : Matrix4x4
      Asset : EnvironmentAsset.EnvironmentAsset
      SubmeshIndex : int
      SubmeshCount : int
      Slots : SlotSummary array
      Maps : Map<PaintMapId, MapSummary>
      Paint : SplatMap.PaintSet }

let private channelOrder = PaintRoles.channelOrder

let targetKey (zoneInstance: uint64) (scope: TargetScope) : string =
    match scope with
    | PropScope ref ->
        sprintf "p|%d|%d|%d" zoneInstance ref.Index ref.Generation
    | PartScope (layerId, name, submeshIndex, submeshCount) ->
        sprintf "e|%d|%d|%d:%s|%d|%d" zoneInstance layerId name.Length name submeshIndex submeshCount

// ── map projections ──

let private defaultMapRoles (mapId: PaintMapId) : ChannelRoles =
    match mapId with
    | Primary -> allBlendRoles
    | Extra _ -> PaintRoles.allIndependentRoles

/// Target map identities in canonical array-layer order (Primary, then extras by canonical GUID).
let mapIds (target: PaintTarget) : PaintMapId list =
    target.Maps
    |> Map.toList
    |> List.map fst
    |> List.sortWith compareMapIds

let mapSummaries (target: PaintTarget) : MapSummary list =
    mapIds target
    |> List.choose (fun mapId -> Map.tryFind mapId target.Maps)

let tryMapSummary (mapId: PaintMapId) (target: PaintTarget) : MapSummary option =
    Map.tryFind mapId target.Maps

let rolesFor (mapId: PaintMapId) (target: PaintTarget) : ChannelRoles =
    match Map.tryFind mapId target.Maps with
    | Some summary -> summary.Roles
    | None -> defaultMapRoles mapId

let roleVectorFor (mapId: PaintMapId) (target: PaintTarget) : ChannelRoles =
    match Map.tryFind mapId target.Maps with
    | Some summary -> summary.RoleVector
    | None -> defaultMapRoles mapId

let channelsFor (mapId: PaintMapId) (target: PaintTarget) : PaintChannel list =
    match Map.tryFind mapId target.Maps with
    | Some summary -> summary.Channels
    | None -> []

let channelSummariesFor (mapId: PaintMapId) (target: PaintTarget) : TargetChannel array =
    match Map.tryFind mapId target.Maps with
    | Some summary -> summary.ChannelSummaries
    | None -> [||]

let paintFor (mapId: PaintMapId) (target: PaintTarget) : Paint option =
    Map.tryFind mapId target.Paint

type private SlotData =
    { Summary : SlotSummary
      Ground : Surface.Ground }

let private channelsOfGround (ground: Surface.Ground) : PaintChannel list * Map<PaintChannel, string> =
    let enabled = ResizeArray<PaintChannel>()
    let textures = ResizeArray<PaintChannel * string>()
    for channel, definition in Surface.channelDefinitions ground.Channels do
        match definition with
        | Surface.Blend (_, Some texture) ->
            enabled.Add channel
            textures.Add (channel, texture.Resource.Trim())
        | _ -> ()
    List.ofSeq enabled, Map.ofSeq textures

let private definitionsOfGround (ground: Surface.Ground) : Surface.ChannelDefinition array =
    channelOrder |> Array.map (fun channel -> Surface.channelDefinition ground.Channels channel)

let private labelsOfGround (ground: Surface.Ground) : Map<PaintChannel, string> =
    Surface.channelDefinitions ground.Channels
    |> List.choose (fun (channel, definition) ->
        match Surface.activeChannelName definition with
        | Some name -> Some (channel, name)
        | None -> None)
    |> Map.ofList

let private slotData (library: ShaderLibrary.ShaderLibrary) (slice: Surface.ResolvedEntry array) (baseSubmesh: int) : Result<SlotData array, string> =
    let collected = ResizeArray<SlotData>()
    let mutable failure = None
    let mutable i = 0
    for entry in slice do
        if failure.IsNone && not (String.IsNullOrWhiteSpace entry.LayeredKey) then
            match ShaderLibrary.tryFind entry.LayeredKey library with
            | None -> failure <- Some (sprintf "shader definition '%s' is missing" entry.LayeredKey)
            | Some definition ->
            let groundProgram =
                match definition.Program with
                | Surface.Static (Surface.Standard ground) -> Some (ground, None)
                | Surface.Static (Surface.Grass (ground, effect)) -> Some (ground, Some effect)
                | Surface.Static (Surface.Window _) | Surface.Actor Surface.AnimeActor -> None
            match groundProgram with
            | None -> ()
            | Some (ground, effect) ->
            match Surface.validateProgram definition.Program with
            | Error reason ->
                failure <- Some (sprintf "shader definition '%s': %s" definition.Name reason)
            | Ok () ->
            let submeshIndex = baseSubmesh + i
            let enabled, textures = channelsOfGround ground
            let labels = labelsOfGround ground
            let roles =
                match PaintRoles.targetRoles [ submeshIndex, ground ] Primary with
                | Ok value -> value
                | Error _ -> allBlendRoles
            collected.Add
                { Summary =
                    { SubmeshIndex = submeshIndex
                      Definition = definition.Name
                      Ground = ground
                      Channels = definitionsOfGround ground
                      EnabledChannels = enabled
                      ChannelTexture = textures
                      ExtraMaps = ground.ExtraMaps
                      Roles = roles
                      Labels = labels
                      Roughness = ground.Roughness
                      Metallic = ground.Metallic
                      Grass = effect }
                  Ground = ground }
        i <- i + 1
    match failure with
    | Some reason -> Error reason
    | None -> Ok (collected.ToArray())

let private buildTarget
    (library: ShaderLibrary.ShaderLibrary)
    (zoneInstance: uint64)
    (scope: TargetScope)
    (name: string)
    (bounds: Gltf.Bounds)
    (worldTransform: Matrix4x4)
    (asset: EnvironmentAsset.EnvironmentAsset)
    (submeshIndex: int)
    (submeshCount: int)
    (slice: Surface.ResolvedEntry array)
    (baseSubmesh: int)
    (paint: SplatMap.PaintSet) : Result<PaintTarget, string> =
    match slotData library slice baseSubmesh with
    | Error reason -> Error reason
    | Ok data ->
    let summaries = data |> Array.map (fun item -> item.Summary)
    let slotGrounds = data |> Array.map (fun item -> item.Summary.SubmeshIndex, item.Ground) |> Array.toList
    let channelSlots = data |> Array.map (fun item -> item.Summary.SubmeshIndex, item.Ground, item.Summary.Grass) |> Array.toList
    let declaredExtras =
        data
        |> Array.collect (fun item -> item.Summary.ExtraMaps |> Array.map (fun map -> SplatMap.Extra map.Id))
    let storedMaps = paint |> Map.toSeq |> Seq.map fst |> Seq.toArray
    let mapIds =
        Array.append [| SplatMap.Primary |] (Array.append declaredExtras storedMaps)
        |> Array.distinct
        |> Array.sortWith SplatMap.compareMapIds
    let mutable failure = None
    let maps = ResizeArray<MapSummary>()
    for mapId in mapIds do
        if failure.IsNone then
            match PaintRoles.targetChannelsFor mapId channelSlots with
            | Error reason -> failure <- Some reason
            | Ok channelSummaries ->
            let retained = PaintRoles.tryRolesOfPaint (Map.tryFind mapId paint)
            match PaintRoles.targetRoleVector slotGrounds mapId retained with
            | Error reason -> failure <- Some reason
            | Ok roleVector ->
            let channels =
                channelSummaries
                |> Array.filter (fun summary -> summary.Used)
                |> Array.map (fun summary -> summary.Channel)
                |> Array.toList
            maps.Add
                { MapId = mapId
                  Roles = roleVector
                  RoleVector = roleVector
                  Channels = channels
                  ChannelSummaries = channelSummaries }
    match failure with
    | Some reason -> Error (sprintf "target '%s': %s" name reason)
    | None ->
    Ok
        { Key = targetKey zoneInstance scope
          ZoneInstance = zoneInstance
          Scope = scope
          Name = name
          Bounds = bounds
          WorldTransform = worldTransform
          Asset = asset
          SubmeshIndex = submeshIndex
          SubmeshCount = submeshCount
          Slots = summaries
          Maps = maps |> Seq.map (fun summary -> summary.MapId, summary) |> Map.ofSeq
          Paint = paint }

let private transformScale (t: Transform) : Vector3 * Vector3 =
    let sx = abs t.Scale.X
    let sz = abs t.Scale.Z
    t.Scale, Vector3(sx, 1.0f, sz)

let propTarget (zoneInstance: uint64) (ref: EntityRef) (prop: Prop) : Result<PaintTarget, string> =
    if not prop.State.Base.Visible then Error "target is hidden"
    elif not (EnvironmentAsset.isResident prop.Renderer.Asset) then Error "target geometry is not resident"
    else
    let transform = EnvironmentRender.worldMatrix (modelMatrix (effectiveTransform prop)) prop.Renderer Matrix4x4.Identity
    let scope = PropScope ref
    buildTarget ShaderLibrary.empty zoneInstance scope prop.State.Base.Name prop.Renderer.Bounds transform prop.Renderer.Asset prop.Renderer.SubmeshIndex prop.Renderer.SubmeshCount prop.Renderer.Slice prop.Renderer.SubmeshIndex prop.State.Paints

let propTargetWith (library: ShaderLibrary.ShaderLibrary) (zoneInstance: uint64) (ref: EntityRef) (prop: Prop) : Result<PaintTarget, string> =
    if not prop.State.Base.Visible then Error "target is hidden"
    elif not (EnvironmentAsset.isResident prop.Renderer.Asset) then Error "target geometry is not resident"
    else
    let transform = EnvironmentRender.worldMatrix (modelMatrix (effectiveTransform prop)) prop.Renderer Matrix4x4.Identity
    let scope = PropScope ref
    buildTarget library zoneInstance scope prop.State.Base.Name prop.Renderer.Bounds transform prop.Renderer.Asset prop.Renderer.SubmeshIndex prop.Renderer.SubmeshCount prop.Renderer.Slice prop.Renderer.SubmeshIndex prop.State.Paints

let partTargetWith (library: ShaderLibrary.ShaderLibrary) (zoneInstance: uint64) (layer: EnvironmentLayer) (part: Prop) : Result<PaintTarget, string> =
    let state = part.State
    let resolution = partResolutionIn layer.Parts state.Base.Name state.SubmeshIndex state.SubmeshCount
    match resolution with
    | Ambiguous -> Error (sprintf "environment part '%s' (submeshes %d..%d) is ambiguous in layer '%s'; painting requires a unique target" state.Base.Name state.SubmeshIndex (state.SubmeshIndex + state.SubmeshCount - 1) layer.Name)
    | Missing -> Error (sprintf "environment part '%s' is not present in layer '%s'" state.Base.Name layer.Name)
    | Unique ->
    if not state.Base.Visible || not layer.Settings.Visible then Error "target is hidden"
    elif layer.State <> Active then Error "target environment layer is not loaded"
    elif not (EnvironmentAsset.isResident part.Renderer.Asset) then Error "target geometry is not resident"
    else
    let scope = PartScope (layer.Id, state.Base.Name, state.SubmeshIndex, state.SubmeshCount)
    let paints =
        match findPartPaint layer.Settings.PartPaints state.Base.Name state.SubmeshIndex state.SubmeshCount with
        | ValueSome entry -> entry.Paints
        | ValueNone -> state.Paints
    let transform = EnvironmentRender.worldMatrix (modelMatrix (effectiveTransform part)) part.Renderer (modelMatrix layer.Placement)
    buildTarget library zoneInstance scope state.Base.Name part.Renderer.Bounds transform part.Renderer.Asset part.Renderer.SubmeshIndex part.Renderer.SubmeshCount part.Renderer.Slice part.Renderer.SubmeshIndex paints

// ── ownership helpers ──

let paintOfProp (state: PropState) : SplatMap.PaintSet = state.Paints

let withPropPaint (paints: SplatMap.PaintSet) (state: PropState) : PropState =
    { state with Paints = paints }

let paintOfPart (settings: LayerSettings) (name: string) (submeshIndex: int) (submeshCount: int) : SplatMap.PaintSet =
    match findPartPaint settings.PartPaints name submeshIndex submeshCount with
    | ValueSome entry -> entry.Paints
    | ValueNone -> Map.empty

let withPartPaint (name: string) (submeshIndex: int) (submeshCount: int) (paints: SplatMap.PaintSet) (settings: LayerSettings) : LayerSettings =
    let existing = findPartPaint settings.PartPaints name submeshIndex submeshCount
    if Map.isEmpty paints then
        match existing with
        | ValueSome _ -> { settings with PartPaints = removePartPaint settings.PartPaints name submeshIndex submeshCount }
        | ValueNone -> settings
    else
    let entry =
        match existing with
        | ValueSome current -> { current with Paints = paints }
        | ValueNone -> { Name = name; SubmeshIndex = submeshIndex; SubmeshCount = submeshCount; Paints = paints }
    { settings with PartPaints = upsertPartPaint settings.PartPaints entry }

let paintOfTarget (target: PaintTarget) : SplatMap.PaintSet = target.Paint

let unionChannels (slots: SlotSummary array) : PaintChannel list =
    let present = System.Collections.Generic.HashSet<PaintChannel>()
    for slot in slots do
        for channel in slot.EnabledChannels do
            present.Add channel |> ignore
    [ for channel in channelOrder do
          if present.Contains channel then yield channel ]

// ── ray intersection ──

let private rayTriangle (origin: Vector3) (direction: Vector3) (a: Vector3) (b: Vector3) (c: Vector3) : float32 option =
    let epsilon = 1e-7f
    let e1 = b - a
    let e2 = c - a
    let p = Vector3.Cross(direction, e2)
    let det = Vector3.Dot(e1, p)
    if MathF.Abs det < epsilon then None else
    let invDet = 1.0f / det
    let tvec = origin - a
    let u = Vector3.Dot(tvec, p) * invDet
    if u < 0.0f || u > 1.0f then None else
    let q = Vector3.Cross(tvec, e1)
    let v = Vector3.Dot(direction, q) * invDet
    if v < 0.0f || u + v > 1.0f then None else
    let t = Vector3.Dot(e2, q) * invDet
    if t > epsilon then Some t else None

let private rayBoundsHit (bounds: Gltf.Bounds) (origin: Vector3) (direction: Vector3) : bool =
    let mutable tMin = 0.0f
    let mutable tMax = Single.PositiveInfinity
    let mutable ok = true
    let axes =
        [| struct (origin.X, direction.X, bounds.Min.X, bounds.Max.X)
           struct (origin.Y, direction.Y, bounds.Min.Y, bounds.Max.Y)
           struct (origin.Z, direction.Z, bounds.Min.Z, bounds.Max.Z) |]
    for struct (o, d, lo, hi) in axes do
        if ok then
            if abs d < 1e-8f then
                if o < lo || o > hi then ok <- false
            else
                let t1 = (lo - o) / d
                let t2 = (hi - o) / d
                let nearT = min t1 t2
                let farT = max t1 t2
                tMin <- max tMin nearT
                tMax <- min tMax farT
                if tMin > tMax then ok <- false
    ok && tMax >= 0.0f

/// Ray-triangle hit against a renderer's loaded opaque submesh range, using a full world
/// matrix (no TRS decomposition) and per-submesh local bounds rejection. Returns the local
/// hit point and world-space distance along the ray.
let rayHitGeometry (asset: EnvironmentAsset.EnvironmentAsset) (submeshIndex: int) (submeshCount: int) (worldTransform: Matrix4x4) (origin: Vector3) (direction: Vector3) : (Vector3 * float32) option =
    let mutable inverse = Matrix4x4.Identity
    if not (Matrix4x4.Invert(worldTransform, &inverse)) then None else
    let localOrigin = Vector3.Transform(origin, inverse)
    let localDirection = Vector3.TransformNormal(direction, inverse)
    let subs = EnvironmentAsset.submeshes asset
    let last = min (subs.Length - 1) (submeshIndex + submeshCount - 1)
    let mutable best : (Vector3 * float32) option = None
    for i in max 0 submeshIndex .. last do
        let sub = subs.[i]
        // Occlusion and target hits consider opaque surfaces only; transparent/masked
        // geometry must never block painting the visible opaque surface behind it.
        if sub.Material.AlphaMode = Gltf.Opaque && rayBoundsHit sub.Bounds localOrigin localDirection then
            let positions = sub.Positions
            let indices = sub.Indices
            let mutable t = 0
            while t + 2 < indices.Length do
                let ia = indices.[t] * 3
                let ib = indices.[t + 1] * 3
                let ic = indices.[t + 2] * 3
                if ia + 2 < positions.Length && ib + 2 < positions.Length && ic + 2 < positions.Length then
                    let a = Vector3(positions.[ia], positions.[ia + 1], positions.[ia + 2])
                    let b = Vector3(positions.[ib], positions.[ib + 1], positions.[ib + 2])
                    let c = Vector3(positions.[ic], positions.[ic + 1], positions.[ic + 2])
                    match rayTriangle localOrigin localDirection a b c with
                    | Some localT ->
                        let localHit = localOrigin + localDirection * localT
                        let worldHit = Vector3.Transform(localHit, worldTransform)
                        let distance = (worldHit - origin).Length()
                        match best with
                        | Some (_, bestDistance) when bestDistance <= distance -> ()
                        | _ -> best <- Some (localHit, distance)
                    | None -> ()
                t <- t + 3
    best

/// Ray-triangle hit against the target's loaded submesh range. Returns the local hit point
/// and world-space distance along the ray from its origin.
let rayHit (target: PaintTarget) (origin: Vector3) (direction: Vector3) : (Vector3 * float32) option =
    rayHitGeometry target.Asset target.SubmeshIndex target.SubmeshCount target.WorldTransform origin direction

/// True when the target is hidden or not the nearest opaque surface at the sampled cursor
/// position. `otherDistance` is the nearest hit distance of any other visible opaque geometry.
let isOccluded (target: PaintTarget) (hitDistance: float32) (otherDistance: float32 option) : bool =
    match otherDistance with
    | Some d when d < hitDistance - 1e-4f -> true
    | _ -> false
