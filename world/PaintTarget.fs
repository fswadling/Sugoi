module PaintTarget

// Paint target identity, footprint, visibility/ray helpers, layered slot summaries and
// placement paint ownership helpers (spec 127). Pure over live values; no Zone dependency
// so it can compile beside SurfaceResolver and be driven by the editor and tests.

open System
open System.Numerics
open Entity
open EnvironmentLayer
open Surface
open SplatMap

type TargetScope =
    | PropScope of EntityRef
    | PartScope of LayerId : uint32 * PartName : string * SubmeshIndex : int * SubmeshCount : int

type ChannelConsumer = PaintRoles.ChannelConsumer

type TargetChannel = PaintRoles.TargetChannel

type SlotSummary =
    { SubmeshIndex : int
      Definition : string
      EnabledChannels : PaintChannel list
      ChannelTexture : Map<PaintChannel, string>
      Channels : TargetChannel array
      Roles : ChannelRoles
      Labels : Map<PaintChannel, string>
      Roughness : ScalarBinding option
      Metallic : ScalarBinding option
      Grass : Grass.GrassEffect option }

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
      Channels : PaintChannel list
      ChannelSummaries : TargetChannel array
      Roles : ChannelRoles
      RoleVector : ChannelRoles
      Paint : Paint option }

let private channelOrder = PaintRoles.channelOrder

let targetKey (zoneInstance: uint64) (scope: TargetScope) : string =
    match scope with
    | PropScope ref ->
        sprintf "p|%d|%d|%d" zoneInstance ref.Index ref.Generation
    | PartScope (layerId, name, submeshIndex, submeshCount) ->
        sprintf "e|%d|%d|%d:%s|%d|%d" zoneInstance layerId name.Length name submeshIndex submeshCount

type private SlotData =
    { Summary : SlotSummary
      Layered : LayeredSurface
      Lighting : Surface.Lighting }

let private channelsOfDefinition (layered: LayeredSurface) : PaintChannel list * Map<PaintChannel, string> =
    let enabled = ResizeArray<PaintChannel>()
    let textures = ResizeArray<PaintChannel * string>()
    for channel, texture in Surface.layeredChannels layered do
        enabled.Add channel
        textures.Add (channel, texture.Resource.Trim())
    List.ofSeq enabled, Map.ofSeq textures

let private slotData (library: ShaderLibrary.ShaderLibrary) (slice: ResolvedEntry array) (baseSubmesh: int) : Result<SlotData array, string> =
    let collected = ResizeArray<SlotData>()
    let mutable failure = None
    let mutable i = 0
    for entry in slice do
        if failure.IsNone && not (String.IsNullOrWhiteSpace entry.LayeredKey) then
            match ShaderLibrary.tryFind entry.LayeredKey library with
            | None -> failure <- Some (sprintf "shader definition '%s' is missing" entry.LayeredKey)
            | Some definition ->
            match definition.Composition.Surface with
            | Layered layered ->
                match Surface.validateLayeredSurface layered with
                | Error reason ->
                    failure <- Some (sprintf "shader definition '%s': %s" definition.Name reason)
                | Ok () ->
                let submeshIndex = baseSubmesh + i
                let enabled, textures = channelsOfDefinition layered
                let labels = Surface.effectiveDeclarations layered |> Array.map (fun d -> d.Channel, d.Name) |> Map.ofArray
                let channels =
                    match PaintRoles.targetChannelsWith [ submeshIndex, layered, definition.Composition.Lighting ] with
                    | Ok values -> values
                    | Error _ -> [||]
                let roles =
                    match PaintRoles.targetRoles [ submeshIndex, layered ] with
                    | Ok value -> value
                    | Error _ -> allBlendRoles
                collected.Add
                    { Summary =
                        { SubmeshIndex = submeshIndex
                          Definition = definition.Name
                          EnabledChannels = enabled
                          ChannelTexture = textures
                          Channels = channels
                          Roles = roles
                          Labels = labels
                          Roughness = layered.Roughness
                          Metallic = layered.Metallic
                          Grass = layered.Grass }
                      Layered = layered
                      Lighting = definition.Composition.Lighting }
            | _ -> ()
        i <- i + 1
    match failure with
    | Some reason -> Error reason
    | None -> Ok (collected.ToArray())

let private targetSummaries (data: SlotData array) : Result<TargetChannel array, string> =
    let slots = data |> Array.map (fun item -> item.Summary.SubmeshIndex, item.Layered, item.Lighting) |> Array.toList
    match PaintRoles.targetChannelsWith slots with
    | Ok channels -> Ok channels
    | Error reason ->
        let detailed =
            PaintRoles.channelOrder
            |> Array.tryPick (fun channel ->
                let rows =
                    data
                    |> Array.choose (fun item ->
                        match Surface.declarationFor item.Layered channel with
                        | Some declaration -> Some (item.Summary.SubmeshIndex, item.Summary.Definition, declaration.Role)
                        | None -> None)
                if rows.Length = 0 then None else
                    let (firstSlot, firstDefinition, firstRole) = rows.[0]
                    match rows |> Array.tryFind (fun (_, _, role) -> role <> firstRole) with
                    | None -> None
                    | Some (slot, definition, role) ->
                        Some (sprintf "channel %s has conflicting roles across slot %d ('%s': %s) and slot %d ('%s': %s)"
                                (SplatMap.channelName channel) firstSlot firstDefinition (PaintRoles.roleName firstRole) slot definition (PaintRoles.roleName role)))
        match detailed with
        | Some message -> Error message
        | None -> Error reason

let unionChannels (slots: SlotSummary array) : PaintChannel list =
    let present = System.Collections.Generic.HashSet<PaintChannel>()
    for slot in slots do
        for channel in slot.EnabledChannels do
            present.Add channel |> ignore
    [ for channel in channelOrder do
          if present.Contains channel then yield channel ]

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
    (slice: ResolvedEntry array)
    (baseSubmesh: int)
    (paint: Paint option) : Result<PaintTarget, string> =
    match slotData library slice baseSubmesh with
    | Error reason -> Error reason
    | Ok data ->
    let summaries = data |> Array.map (fun item -> item.Summary)
    let targetSlots = data |> Array.map (fun item -> item.Summary.SubmeshIndex, item.Layered) |> Array.toList
    match targetSummaries data with
    | Error reason -> Error (sprintf "target '%s': %s" name reason)
    | Ok channelSummaries ->
    match PaintRoles.targetRoleVector targetSlots (PaintRoles.tryRolesOfPaint paint) with
    | Error reason -> Error (sprintf "target '%s': %s" name reason)
    | Ok roles ->
    let channels =
        channelSummaries
        |> Array.filter (fun summary -> summary.Used)
        |> Array.map (fun summary -> summary.Channel)
        |> Array.toList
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
          Channels = channels
          ChannelSummaries = channelSummaries
          Roles = roles
          RoleVector = roles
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
    buildTarget ShaderLibrary.empty zoneInstance scope prop.State.Base.Name prop.Renderer.Bounds transform prop.Renderer.Asset prop.Renderer.SubmeshIndex prop.Renderer.SubmeshCount prop.Renderer.Slice prop.Renderer.SubmeshIndex prop.State.Paint

let propTargetWith (library: ShaderLibrary.ShaderLibrary) (zoneInstance: uint64) (ref: EntityRef) (prop: Prop) : Result<PaintTarget, string> =
    if not prop.State.Base.Visible then Error "target is hidden"
    elif not (EnvironmentAsset.isResident prop.Renderer.Asset) then Error "target geometry is not resident"
    else
    let transform = EnvironmentRender.worldMatrix (modelMatrix (effectiveTransform prop)) prop.Renderer Matrix4x4.Identity
    let scope = PropScope ref
    buildTarget library zoneInstance scope prop.State.Base.Name prop.Renderer.Bounds transform prop.Renderer.Asset prop.Renderer.SubmeshIndex prop.Renderer.SubmeshCount prop.Renderer.Slice prop.Renderer.SubmeshIndex prop.State.Paint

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
    let paint = findPartPaint layer.Settings.PartPaints state.Base.Name state.SubmeshIndex state.SubmeshCount |> ValueOption.toOption |> Option.bind (fun entry -> entry.Paint)
    let transform = EnvironmentRender.worldMatrix (modelMatrix (effectiveTransform part)) part.Renderer (modelMatrix layer.Placement)
    buildTarget library zoneInstance scope state.Base.Name part.Renderer.Bounds transform part.Renderer.Asset part.Renderer.SubmeshIndex part.Renderer.SubmeshCount part.Renderer.Slice part.Renderer.SubmeshIndex paint

// ── ownership helpers ──

let paintOfProp (state: PropState) : Paint option = state.Paint

let withPropPaint (paint: Paint option) (state: PropState) : PropState =
    { state with Paint = paint }

let paintOfPart (settings: LayerSettings) (name: string) (submeshIndex: int) (submeshCount: int) : Paint option =
    match findPartPaint settings.PartPaints name submeshIndex submeshCount with
    | ValueSome entry -> entry.Paint
    | ValueNone -> None

let withPartPaint (name: string) (submeshIndex: int) (submeshCount: int) (paint: Paint option) (settings: LayerSettings) : LayerSettings =
    let existing = findPartPaint settings.PartPaints name submeshIndex submeshCount
    match existing, paint with
    | ValueSome _, None -> { settings with PartPaints = removePartPaint settings.PartPaints name submeshIndex submeshCount }
    | _, None -> settings
    | _, Some paintValue ->
        let entry =
            match existing with
            | ValueSome current -> { current with Paint = Some paintValue }
            | ValueNone -> { Name = name; SubmeshIndex = submeshIndex; SubmeshCount = submeshCount; Paint = Some paintValue }
        { settings with PartPaints = upsertPartPaint settings.PartPaints entry }

let paintOfTarget (target: PaintTarget) : Paint option = target.Paint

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
