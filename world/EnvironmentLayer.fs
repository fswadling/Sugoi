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
