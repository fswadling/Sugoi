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

/// The layer's placement matrix (translation/rotation/uniform scale about the asset origin).
let placementMatrix (layer: EnvironmentLayer) : Matrix4x4 =
    modelMatrix layer.Placement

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

/// Project live layer states to the zone's aggregate status. Failures are listed in layer order;
/// hidden and collision-disabled layers count as usable when Active; zero layers is Ready.
let zoneStatus (zoneName: string) (layers: EnvironmentLayer array) (count: int) : ZoneEnvironmentStatus =
    let failures = ResizeArray<LayerFailure>()
    let mutable allActive = true
    let mutable anyLoading = false
    for i in 0 .. count - 1 do
        let layer = layers.[i]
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
    elif count = 0 then EnvironmentReady
    elif allActive then EnvironmentReady
    elif anyLoading then EnvironmentLoading
    else EnvironmentUnloaded
