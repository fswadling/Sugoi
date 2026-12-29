module EnvironmentLayer

// Pure, device-free layer helpers (spec 114): placement validation/composition, editable-part
// lookup validation, and aggregate zone environment status. Compiled after `Entity` (which owns
// the layer value types) and before `EnvironmentBatch`/`ZoneTemplate`/`Zone`.

open System.Numerics
open Entity
open SlotMap

/// Validate a layer placement: finite transform and positive uniform scale (FR-003).
let validatePlacement (t: Transform) : Result<unit, string> =
    let finite (v: Vector3) =
        System.Single.IsFinite v.X && System.Single.IsFinite v.Y && System.Single.IsFinite v.Z
    let finiteQ (q: Quaternion) =
        System.Single.IsFinite q.X && System.Single.IsFinite q.Y
        && System.Single.IsFinite q.Z && System.Single.IsFinite q.W
    if not (finite t.Position) then Error "layer placement has a non-finite position" else
    if not (finiteQ t.Rotation) then Error "layer placement has a non-finite rotation" else
    if not (finite t.Scale) then Error "layer placement has a non-finite scale" else
    if t.Scale.X <= 0.0f then Error (sprintf "layer scale %.4g must be positive" t.Scale.X) else
    if t.Scale.X <> t.Scale.Y || t.Scale.X <> t.Scale.Z then
        Error (sprintf "layer scale %.4g, %.4g, %.4g must be uniform" t.Scale.X t.Scale.Y t.Scale.Z)
    else Ok ()

/// Validate proximity thresholds (spec 118 FR-003): finite, non-negative and unload margin >= load margin.
let validateProximity (p: LayerProximity) : Result<unit, string> =
    let finite (v: float32) = System.Single.IsFinite v
    if not (finite p.LoadDistance) then
        Error (sprintf "proximity load distance %.4g must be finite" p.LoadDistance)
    elif not (finite p.UnloadDistance) then
        Error (sprintf "proximity unload distance %.4g must be finite" p.UnloadDistance)
    elif not (finite p.DwellSeconds) then
        Error (sprintf "proximity dwell seconds %.4g must be finite" p.DwellSeconds)
    elif p.LoadDistance < 0.0f then
        Error (sprintf "proximity load distance %.4g must be non-negative" p.LoadDistance)
    elif p.UnloadDistance < 0.0f then
        Error (sprintf "proximity unload distance %.4g must be non-negative" p.UnloadDistance)
    elif p.DwellSeconds < 0.0f then
        Error (sprintf "proximity dwell seconds %.4g must be non-negative" p.DwellSeconds)
    elif p.UnloadDistance < p.LoadDistance then
        Error (sprintf "proximity unload distance %.4g must be at least load distance %.4g" p.UnloadDistance p.LoadDistance)
    else Ok ()

/// The runtime wanted bit a layer starts with when normalized from its authored streaming mode (spec 118).
/// Proximity starts unwanted: only a bound player's evaluated proximity can want it.
let initialWanted (settings: LayerSettings) : bool =
    match settings.Streaming with
    | Manual loaded -> loaded
    | Proximity _ -> false

/// The layer's placement matrix (translation/rotation/uniform scale about the asset origin).
let placementMatrix (layer: EnvironmentLayer) : Matrix4x4 =
    modelMatrix layer.Placement

/// The layer's world-space AABB: source scene bounds transformed by asset orientation and layer placement
/// (spec 118 FR-005). `ValueNone` when the source has no bounds metadata.
let worldBounds (layer: EnvironmentLayer) (asset: EnvironmentAsset.EnvironmentAsset) : Gltf.Bounds voption =
    match asset.LocalBounds with
    | None -> ValueNone
    | Some bounds ->
        let transform = Matrix4x4.CreateFromQuaternion asset.Orientation * placementMatrix layer
        ValueSome (Gltf.transformBounds transform bounds)

/// Squared 3D Euclidean distance from a point to the nearest point of an AABB (inside = 0).
let distanceSquaredToBounds (point: Vector3) (bounds: Gltf.Bounds) : float32 =
    let cx = System.Math.Clamp(point.X, bounds.Min.X, bounds.Max.X)
    let cy = System.Math.Clamp(point.Y, bounds.Min.Y, bounds.Max.Y)
    let cz = System.Math.Clamp(point.Z, bounds.Min.Z, bounds.Max.Z)
    let dx = point.X - cx
    let dy = point.Y - cy
    let dz = point.Z - cz
    dx * dx + dy * dy + dz * dz

/// Advance a Proximity layer's wanted/dwell decision with hysteresis (spec 118 FR-007).
let stepProximity (settings: LayerProximity) (distanceSquared: float32) (wasWanted: bool) (dwell: float32) (dt: float32) : struct (bool * float32) =
    let loadSquared = settings.LoadDistance * settings.LoadDistance
    let unloadSquared = settings.UnloadDistance * settings.UnloadDistance
    if distanceSquared <= loadSquared then struct (true, 0.0f)
    elif wasWanted && distanceSquared <= unloadSquared then struct (true, 0.0f)
    elif wasWanted then
        let next = dwell + dt
        if next >= settings.DwellSeconds then struct (false, 0.0f)
        else struct (true, next)
    else struct (false, 0.0f)

/// Check every live part resolves in the loaded asset's part table (the same lookup the
/// renderer/collider use). Returns the first missing part and its submesh range on failure.
let validateParts (asset: EnvironmentAsset.EnvironmentAsset) (parts: SlotMap<Prop>) : Result<unit, string> =
    let slots = parts.Slots
    let mutable failure = None
    let mutable i = 0
    while failure.IsNone && i < slots.Length do
        let slot = &slots.[i]
        if slot.Alive then
            let prop: Prop = slot.Value
            let state: PropState = prop.State
            match EnvironmentAsset.tryPart asset state.SubmeshIndex state.SubmeshCount with
            | Some _ -> ()
            | None ->
                failure <-
                    Some (sprintf "part '%s' (submeshes %d..%d) is not in asset '%s'"
                              state.Base.Name state.SubmeshIndex (state.SubmeshIndex + state.SubmeshCount - 1) asset.Id)
        i <- i + 1
    match failure with
    | None -> Ok ()
    | Some reason -> Error reason

// ── selected window panes (spec 120) ──

/// Fixed fade thresholds in metres (spec 120 FR-003/FR-004).
[<Literal>]
let NearFadeDistance = 6.0f

[<Literal>]
let FarFadeDistance = 7.0f

let private samePaneKey (name: string) (submeshIndex: int) (submeshCount: int) (pane: SelectedPane) : bool =
    pane.SubmeshIndex = submeshIndex
    && pane.SubmeshCount = submeshCount
    && System.String.Equals(pane.Name, name, System.StringComparison.Ordinal)

/// Find the selected-pane entry matching a part identity (name + submesh range).
let findSelectedPane (panes: SelectedPane array) (name: string) (submeshIndex: int) (submeshCount: int) : SelectedPane voption =
    let mutable found = ValueNone
    let mutable i = 0
    while i < panes.Length && found.IsNone do
        if samePaneKey name submeshIndex submeshCount panes.[i] then found <- ValueSome panes.[i]
        i <- i + 1
    found

/// Insert or replace one selected pane entry (cold authoring path).
let upsertPane (panes: SelectedPane array) (pane: SelectedPane) : SelectedPane array =
    let existing = findSelectedPane panes pane.Name pane.SubmeshIndex pane.SubmeshCount
    match existing with
    | ValueSome _ ->
        Array.map (fun p -> if samePaneKey pane.Name pane.SubmeshIndex pane.SubmeshCount p then pane else p) panes
    | ValueNone -> Array.append panes [| pane |]

/// Remove one selected pane entry (cold authoring path).
let removePane (panes: SelectedPane array) (name: string) (submeshIndex: int) (submeshCount: int) : SelectedPane array =
    if findSelectedPane panes name submeshIndex submeshCount |> ValueOption.isNone then panes else
    let kept = ResizeArray<SelectedPane>(panes.Length)
    for p in panes do
        if not (samePaneKey name submeshIndex submeshCount p) then kept.Add p
    kept.ToArray()

/// Negate the stored inside direction of one selected pane (cold authoring path).
let flipPaneInside (panes: SelectedPane array) (name: string) (submeshIndex: int) (submeshCount: int) : SelectedPane array =
    if findSelectedPane panes name submeshIndex submeshCount |> ValueOption.isNone then panes else
    Array.map (fun p -> if samePaneKey name submeshIndex submeshCount p then { p with Inside = -p.Inside } else p) panes

/// Validate authored selected panes: names, ranges, finite non-zero inside directions and unique keys.
let validatePanes (panes: SelectedPane array) : Result<unit, string> =
    let finite (v: Vector3) =
        System.Single.IsFinite v.X && System.Single.IsFinite v.Y && System.Single.IsFinite v.Z
    let mutable failure = None
    let mutable i = 0
    while failure.IsNone && i < panes.Length do
        let p = panes.[i]
        if System.String.IsNullOrWhiteSpace p.Name then
            failure <- Some (sprintf "selected pane %d has an empty name" i)
        elif p.SubmeshIndex < 0 then
            failure <- Some (sprintf "selected pane '%s' has a negative submesh index %d" p.Name p.SubmeshIndex)
        elif p.SubmeshCount <= 0 then
            failure <- Some (sprintf "selected pane '%s' has a non-positive submesh count %d" p.Name p.SubmeshCount)
        elif not (finite p.Inside) || p.Inside.LengthSquared() <= 1e-12f then
            failure <- Some (sprintf "selected pane '%s' has an invalid inside direction" p.Name)
        else
            let mutable j = 0
            while failure.IsNone && j < i do
                if samePaneKey p.Name p.SubmeshIndex p.SubmeshCount panes.[j] then
                    failure <- Some (sprintf "selected pane '%s' (submeshes %d..%d) is duplicated" p.Name p.SubmeshIndex (p.SubmeshIndex + p.SubmeshCount - 1))
                j <- j + 1
        i <- i + 1
    match failure with
    | None -> Ok ()
    | Some reason -> Error reason

/// Propose the initial pane-local interior direction from the pane's thinnest local bounds axis,
/// oriented toward the owning layer's world-bounds centre when available (spec 120 FR-005).
let proposeInsideDirection (paneBoundsLocal: Gltf.Bounds) (paneWorld: Matrix4x4) (roomBoundsWorld: Gltf.Bounds voption) : Vector3 voption =
    if not (Gltf.boundsValid paneBoundsLocal) then ValueNone else
    let extents = paneBoundsLocal.Max - paneBoundsLocal.Min
    let localAxis =
        if extents.X <= extents.Y && extents.X <= extents.Z then Vector3.UnitX
        elif extents.Y <= extents.Z then Vector3.UnitY
        else Vector3.UnitZ
    let normal = Gpu.normalMatrix paneWorld
    let worldAxis = Vector3.TransformNormal(localAxis, normal)
    let mutable sign = 1.0f
    match roomBoundsWorld with
    | ValueSome bounds when Gltf.boundsValid bounds && worldAxis.LengthSquared() > 1e-12f ->
        let centerWorld = Vector3.Transform((paneBoundsLocal.Min + paneBoundsLocal.Max) * 0.5f, paneWorld)
        let roomCenter = (bounds.Min + bounds.Max) * 0.5f
        if Vector3.Dot(roomCenter - centerWorld, worldAxis) < 0.0f then sign <- -1.0f
    | _ -> ()
    ValueSome (localAxis * sign)

/// Whether an active part renderer has at least one runtime-blended glass submesh.
let hasBlendedGlass (r: EnvironmentRender.EnvironmentRender) : bool =
    match r.Asset.Residency with
    | EnvironmentAsset.Resident _ ->
        let subs = EnvironmentAsset.submeshes r.Asset
        let first = max 0 r.SubmeshIndex
        let last = min (subs.Length - 1) (r.SubmeshIndex + r.SubmeshCount - 1)
        let mutable found = false
        let mutable i = first
        while i <= last && not found do
            if subs.[i].Material.AlphaMode = Gltf.Blend then found <- true
            i <- i + 1
        found
    | _ -> false

/// Selected panes that no longer resolve to a live part or to any blended glass submesh.
let unresolvedPanes (asset: EnvironmentAsset.EnvironmentAsset) (parts: SlotMap<Prop>) (panes: SelectedPane array) : (SelectedPane * string) array =
    if panes.Length = 0 then [||] else
    let subs = EnvironmentAsset.submeshes asset
    let issues = ResizeArray<SelectedPane * string>()
    let slots = parts.Slots
    for pane in panes do
        let mutable matched = false
        let mutable glass = false
        let mutable i = 0
        while i < slots.Length do
            let slot = &slots.[i]
            if slot.Alive then
                let state = slot.Value.State
                if samePaneKey state.Base.Name state.SubmeshIndex state.SubmeshCount pane then
                    matched <- true
                    if state.SubmeshIndex >= 0 && state.SubmeshIndex + state.SubmeshCount <= subs.Length then
                        for k in state.SubmeshIndex .. state.SubmeshIndex + state.SubmeshCount - 1 do
                            if subs.[k].Material.AlphaMode = Gltf.Blend then glass <- true
            i <- i + 1
        if not matched then issues.Add(pane, "has no matching part")
        elif not glass then issues.Add(pane, "has no blended glass surface")
    issues.ToArray()

/// Stored part-motion definition names that no longer resolve to a live part.
let unresolvedMotions (parts: SlotMap<Prop>) (motions: Map<string, PartMotionDefinition>) : string array =
    if motions.IsEmpty then [||] else
    let names = ResizeArray<string>(int parts.Count)
    parts.IteriAlive (fun _ _ part -> names.Add part.State.Base.Name)
    PartMotion.unresolved motions names

let private clamp01 (v: float32) : float32 = max 0.0f (min 1.0f v)

/// Pure CPU reference for the shader's per-pane fade factor (spec 120 FR-002–FR-005).
/// `paneWorld` maps pane-local coordinates to world; `paneBounds` is the pane part's local AABB.
let paneFadeFactor (cameraPos: Vector3) (paneWorld: Matrix4x4) (paneBounds: Gltf.Bounds) (inside: Vector3) : float32 =
    if not (Gltf.boundsValid paneBounds) then 0.0f else
    let localCenter = (paneBounds.Min + paneBounds.Max) * 0.5f
    let localHalf = (paneBounds.Max - paneBounds.Min) * 0.5f
    let centerWorld = Vector3.Transform(localCenter, paneWorld)
    let normal = Gpu.normalMatrix paneWorld
    let insideWorldRaw = Vector3.TransformNormal(inside, normal)
    let insideLen = insideWorldRaw.Length()
    if insideLen <= 1e-6f then 0.0f else
    let insideWorld = insideWorldRaw / insideLen
    let toCamera = cameraPos - centerWorld
    if Vector3.Dot(toCamera, insideWorld) >= 0.0f then 0.0f else
    let mutable closest = centerWorld
    let clampAxis (axis: Vector3) : unit =
        let len = axis.Length()
        if len > 1e-6f then
            let unit = axis / len
            let q = System.Math.Clamp(Vector3.Dot(toCamera, unit), -len, len)
            closest <- closest + unit * q
    clampAxis (Vector3.TransformNormal(Vector3(localHalf.X, 0.0f, 0.0f), paneWorld))
    clampAxis (Vector3.TransformNormal(Vector3(0.0f, localHalf.Y, 0.0f), paneWorld))
    clampAxis (Vector3.TransformNormal(Vector3(0.0f, 0.0f, localHalf.Z), paneWorld))
    let distance = Vector3.Distance(cameraPos, closest)
    let t = clamp01 ((distance - NearFadeDistance) / (FarFadeDistance - NearFadeDistance))
    t * t * (3.0f - 2.0f * t)

/// Effective opacity after applying fade (near authored alpha -> 1.0).
let effectiveOpacity (nearAlpha: float32) (fade: float32) : float32 =
    nearAlpha + (1.0f - nearAlpha) * clamp01 fade

/// One failed/incompatible layer entry for aggregate status and diagnostics.
type LayerFailure =
    { Zone : string
      Layer : string
      Source : string
      Reason : string }

/// Aggregate zone environment status (spec 114 FR-015), report-only.
type ZoneEnvironmentStatus =
    | EnvironmentReady
    | EnvironmentLoading
    | EnvironmentUnloaded
    | EnvironmentFailed of LayerFailure list

// The user-facing per-layer state readout (spec 117 FR-009; proximity labels spec 118 FR-014).
let stateLabel (layer: EnvironmentLayer) : string =
    match layer.Settings.Streaming with
    | Manual false -> "Unloaded (disabled)"
    | Proximity _ when not layer.Wanted -> "Unloaded (proximity)"
    | _ ->
    match layer.State with
    | Active -> "Resident"
    | Unloaded -> "Unloaded"
    | Loading -> "Loading"
    | Failed reason -> "Failed: " + reason
    | Incompatible reason -> "Incompatible: " + reason

/// The number of live layers not currently wanted (Manual disabled + Proximity out of range, spec 118 FR-014).
let unloadedCount (layers: EnvironmentLayer array) (count: int) : int =
    let mutable unloaded = 0
    for i in 0 .. count - 1 do
        if not layers.[i].Wanted then unloaded <- unloaded + 1
    unloaded

/// Project live layer states to the zone's aggregate status. Failures are listed in layer order;
/// non-wanted layers are skipped in every branch (spec 117 FR-008; spec 118 FR-014). Zero layers is Ready.
let zoneStatus (zoneName: string) (layers: EnvironmentLayer array) (count: int) : ZoneEnvironmentStatus =
    let failures = ResizeArray<LayerFailure>()
    let mutable wanted = 0
    let mutable allActive = true
    let mutable anyLoading = false
    for i in 0 .. count - 1 do
        let layer = layers.[i]
        if layer.Wanted then
            wanted <- wanted + 1
            match layer.State with
            | LayerState.Active -> ()
            | LayerState.Loading ->
                allActive <- false
                anyLoading <- true
            | LayerState.Unloaded ->
                allActive <- false
            | LayerState.Failed reason ->
                allActive <- false
                failures.Add { Zone = zoneName; Layer = layer.Name; Source = layer.AssetId; Reason = reason }
            | LayerState.Incompatible reason ->
                allActive <- false
                failures.Add { Zone = zoneName; Layer = layer.Name; Source = layer.AssetId; Reason = reason }
    if failures.Count > 0 then EnvironmentFailed (List.ofSeq failures)
    elif wanted = 0 then EnvironmentReady
    elif allActive then EnvironmentReady
    elif anyLoading then EnvironmentLoading
    else EnvironmentUnloaded
