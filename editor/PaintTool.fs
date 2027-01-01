module PaintTool

// Viewport paint interaction (spec 127): target resolution, stroke accumulation, commit/cancel,
// Reset Paint/Retry Load and active-stroke interaction guards. Pure map math lives in SplatMap.

open System
open System.Numerics
open Entity
open EditorState
open Command
open PaintTarget
open SplatMap

let private activeTarget (state: GameplayState.GameplayState) : Result<PaintTarget, string> =
    let zone = GameplayState.activeZone state
    match state.Editor.Selection with
    | None -> Error "select a prop or environment part to paint"
    | Some ref ->
    match ref.Kind with
    | EntityKind.Prop ->
        if not (zone.Props.IsAlive(handleOf ref)) then Error "paint target is missing"
        else
            let prop = &zone.Props.Get(handleOf ref)
            PaintTarget.propTargetWith zone.Library zone.Instance ref prop
    | EntityKind.Part ->
        match Zone.tryLayerForPart zone ref with
        | ValueNone -> Error "paint target layer is missing"
        | ValueSome layer ->
        match Zone.partsFor zone ref with
        | None -> Error "paint target is missing"
        | Some parts ->
        if not (parts.IsAlive(handleOf ref)) then Error "paint target is missing"
        else
            let part = &parts.Get(handleOf ref)
            PaintTarget.partTargetWith zone.Library zone.Instance layer part
    | _ -> Error "paint mode requires a prop or environment part target"

let resolveTarget (state: GameplayState.GameplayState) : Result<PaintTarget, string> =
    activeTarget state

/// The selected paint map for a target, falling back to Primary when the stored selection does
/// not name a map the target exposes (for example after selecting a different entity or shader).
let selectedPaintMap (state: GameplayState.GameplayState) (target: PaintTarget) : SplatMap.PaintMapId =
    if Map.containsKey state.Editor.PaintMap target.Maps then state.Editor.PaintMap
    else SplatMap.Primary

let private withPaintEntry (mapId: SplatMap.PaintMapId) (paint: SplatMap.Paint option) (paints: SplatMap.PaintSet) : SplatMap.PaintSet =
    match paint with
    | Some value -> Map.add mapId value paints
    | None -> Map.remove mapId paints

let private targetScope (target: PaintTarget) : Zone.PaintTargetScope =
    match target.Scope with
    | PropScope ref -> Zone.PropPaintTarget ref
    | PartScope (layerId, name, submeshIndex, submeshCount) -> Zone.PartPaintTarget (layerId, name, submeshIndex, submeshCount)

/// Upper bound on the brush's world radius expressed in the target's local XZ units.
let private localBrushRadius (world: Matrix4x4) (radius: float32) : float32 =
    let a = world.M11
    let b = world.M31
    let c = world.M13
    let d = world.M33
    let det = a * d - b * c
    if abs det < 1e-8f then
        radius / max 1e-6f (Vector3.TransformNormal(Vector3.UnitX, world).Length())
    else radius * sqrt (a * a + b * b + c * c + d * d) / abs det

/// Local XZ rectangle of a texel index range expanded by one texel on each side: grass coverage
/// inspection includes that margin for bilinear filtering, so an edit's dirty texels also affect a
/// neighbouring patch's coverage and both invalidation and brush priority must cover it.
let private texelRegion (layout: SplatMap.MapLayout) (minIx: int) (minIz: int) (maxIx: int) (maxIz: int) : struct (float32 * float32 * float32 * float32) =
    let texelX = layout.ExtentX / float32 (max 1 layout.Width)
    let texelZ = layout.ExtentZ / float32 (max 1 layout.Height)
    struct (
        layout.OriginX + float32 (minIx - 1) * texelX,
        layout.OriginZ + float32 (minIz - 1) * texelZ,
        layout.OriginX + float32 (maxIx + 2) * texelX,
        layout.OriginZ + float32 (maxIz + 2) * texelZ)

/// The active brush's target key, local paint-space region and latest world brush position
/// (spec 129): patches whose local footprint intersects the stroke region rank in the interactive
/// generation tier ahead of background streaming, ordered by distance from the brush. The region
/// covers the latest brush and the accumulated painted texel rectangle in the paint map's local XZ
/// (the same frame as patch local bounds, so tilt and local height never hide an intersection);
/// before the first hit the whole target is marked interactive.
let activeStrokeRegion (state: GameplayState.GameplayState) : (string * Grass.GrassBounds * Vector3 option) option =
    match state.Editor.PaintStroke with
    | None -> None
    | Some stroke ->
    let full : Grass.GrassBounds = { Min = Vector3(-1.0e9f); Max = Vector3(1.0e9f) }
    let resolved = resolveTarget state
    match resolved with
    | Error _ -> Some (stroke.Key, full, None)
    | Ok target when target.Key <> stroke.Key -> Some (stroke.Key, full, None)
    | Ok target ->
    let world = target.WorldTransform
    let radius = localBrushRadius world (max 0.001f stroke.Brush.Radius)
    let mutable minX = Single.MaxValue
    let mutable maxX = Single.MinValue
    let mutable minZ = Single.MaxValue
    let mutable maxZ = Single.MinValue
    let mutable any = false
    let mutable brushCenter : Vector3 option = None
    match stroke.LastHit with
    | Some hit ->
        minX <- min minX (hit.X - radius)
        maxX <- max maxX (hit.X + radius)
        minZ <- min minZ (hit.Z - radius)
        maxZ <- max maxZ (hit.Z + radius)
        brushCenter <- Some (Vector3.Transform(hit, world))
        any <- true
    | None -> ()
    match stroke.Plan with
    | Some plan when stroke.DirtyMaxX >= stroke.DirtyMinX && stroke.DirtyMaxZ >= stroke.DirtyMinZ ->
        let layout : SplatMap.MapLayout =
            { OriginX = plan.OriginX
              OriginZ = plan.OriginZ
              ExtentX = plan.ExtentX
              ExtentZ = plan.ExtentZ
              Width = plan.Width
              Height = plan.Height }
        let struct (lx0, lz0, lx1, lz1) = texelRegion layout stroke.DirtyMinX stroke.DirtyMinZ stroke.DirtyMaxX stroke.DirtyMaxZ
        minX <- min minX lx0
        maxX <- max maxX lx1
        minZ <- min minZ lz0
        maxZ <- max maxZ lz1
        any <- true
    | _ -> ()
    if not any then Some (stroke.Key, full, brushCenter)
    else
    // Painting projects onto local XZ, so the stroke region stays vertically unbounded; grass
    // patches in the same source stacked vertically are all affected by the painted texels.
    Some (stroke.Key, { Min = Vector3(minX, -1.0e9f, minZ); Max = Vector3(maxX, 1.0e9f, maxZ) }, brushCenter)

/// The selected target's stored paint scope, selected map and that map's value, independent of
/// visibility, residency or current shader eligibility (Reset Paint and Retry Load use this).
let selectedPaint (state: GameplayState.GameplayState) : Result<Zone.PaintTargetScope * SplatMap.PaintMapId * Paint option, string> =
    let zone = GameplayState.activeZone state
    let mapId = state.Editor.PaintMap
    match state.Editor.Selection with
    | None -> Error "select a prop or environment part"
    | Some ref ->
    match ref.Kind with
    | EntityKind.Prop ->
        if not (zone.Props.IsAlive(handleOf ref)) then Error "paint target is missing"
        else
            let prop = &zone.Props.Get(handleOf ref)
            Ok (Zone.PropPaintTarget ref, mapId, Map.tryFind mapId prop.State.Paints)
    | EntityKind.Part ->
        match Zone.partsFor zone ref with
        | Some parts when parts.IsAlive(handleOf ref) ->
            match Zone.tryLayerForPart zone ref with
            | ValueSome layer ->
                let part = &parts.Get(handleOf ref)
                let state = part.State
                let paints =
                    match EnvironmentLayer.findPartPaint layer.Settings.PartPaints state.Base.Name state.SubmeshIndex state.SubmeshCount with
                    | ValueSome entry -> entry.Paints
                    | ValueNone -> state.Paints
                Ok (Zone.PartPaintTarget (layer.Id, state.Base.Name, state.SubmeshIndex, state.SubmeshCount), mapId, Map.tryFind mapId paints)
            | ValueNone -> Error "paint target layer is missing"
        | _ -> Error "paint target is missing"
    | _ -> Error "paint mode requires a prop or environment part target"

/// Stored paint maps of the selected target in canonical ID order, independent of target
/// resolution so recovery stays reachable while the target is hidden or non-resident.
let storedPaintMaps (state: GameplayState.GameplayState) : SplatMap.PaintMapId list =
    match selectedPaint state with
    | Error _ -> []
    | Ok (scope, _, _) ->
    Zone.getPaint (GameplayState.activeZone state) scope
    |> Map.toList
    |> List.map fst
    |> List.sortWith SplatMap.compareMapIds

let private paintSetCommand (state: GameplayState.GameplayState) (scope: Zone.PaintTargetScope) (mapId: SplatMap.PaintMapId) (before: Paint option) (after: Paint option) : Command =
    match scope with
    | Zone.PropPaintTarget ref -> PropPaintSet (state.ActiveZone, ref, mapId, before, after)
    | Zone.PartPaintTarget (layerId, name, submeshIndex, submeshCount) ->
        PartPaintSet (state.ActiveZone, layerId, name, submeshIndex, submeshCount, mapId, before, after)


let private planForTarget (density: float32) (target: PaintTarget) : Result<MapPlan, string> =
    let bounds = target.Bounds
    let scaleX = Vector3.TransformNormal(Vector3.UnitX, target.WorldTransform).Length()
    let scaleZ = Vector3.TransformNormal(Vector3.UnitZ, target.WorldTransform).Length()
    SplatMap.planMap bounds.Min.X bounds.Min.Z bounds.Max.X bounds.Max.Z scaleX scaleZ density

/// The actual physical samples/m of an existing layout on the target's transformed axes.
let layoutDensity (target: PaintTarget) (layout: SplatMap.MapLayout) : float32 * float32 =
    let scaleX = max 1e-4f (Vector3.TransformNormal(Vector3.UnitX, target.WorldTransform).Length())
    let scaleZ = max 1e-4f (Vector3.TransformNormal(Vector3.UnitZ, target.WorldTransform).Length())
    let dx = float32 layout.Width / max (layout.ExtentX * scaleX) 1e-4f
    let dz = float32 layout.Height / max (layout.ExtentZ * scaleZ) 1e-4f
    dx, dz

/// The actual physical samples/m of an existing map on the target's transformed axes.
let mapDensity (target: PaintTarget) (map: Map) : float32 * float32 =
    layoutDensity target (SplatMap.layoutOf map)

/// Valid layout metadata of one paint entry: a damaged map keeps its intended dimensions and
/// footprint in its reference, so it still fixes the target's shared layout.
let private paintLayoutOf (paint: Paint) : SplatMap.MapLayout option =
    match paint with
    | SplatMap.Painted map -> Some (SplatMap.layoutOf map)
    | SplatMap.Damaged (reference, _) ->
        match SplatMap.validateLayout reference.OriginX reference.OriginZ reference.ExtentX reference.ExtentZ reference.Width reference.Height with
        | Ok () ->
            Some
                { OriginX = reference.OriginX
                  OriginZ = reference.OriginZ
                  ExtentX = reference.ExtentX
                  ExtentZ = reference.ExtentZ
                  Width = reference.Width
                  Height = reference.Height }
        | Error _ -> None

/// The target's shared paint layout: the first painted or damaged map in canonical ID order. Every
/// map of a target inherits this exact layout, including when the first map is dormant or damaged;
/// None while no map on the target carries valid layout metadata.
let targetLayout (target: PaintTarget) : SplatMap.MapLayout option =
    target.Paint
    |> Map.toList
    |> List.sortWith (fun (left, _) (right, _) -> SplatMap.compareMapIds left right)
    |> List.tryPick (fun (_, paint) -> paintLayoutOf paint)

let private layoutPlan (target: PaintTarget) (layout: SplatMap.MapLayout) : MapPlan =
    { OriginX = layout.OriginX
      OriginZ = layout.OriginZ
      ExtentX = layout.ExtentX
      ExtentZ = layout.ExtentZ
      Width = layout.Width
      Height = layout.Height
      Density = fst (layoutDensity target layout)
      Reduced = false }

/// Pre-creation density is tracked per target map; an existing map or an established target layout
/// fixes the resolution every later map inherits.
let targetDensity (state: GameplayState.GameplayState) (target: PaintTarget) (mapId: SplatMap.PaintMapId) : float32 =
    match PaintTarget.paintFor mapId target with
    | Some (Painted map) -> fst (mapDensity target map)
    | _ ->
    match targetLayout target with
    | Some layout -> fst (layoutDensity target layout)
    | None ->
    let key = PaintStore.paintKeyOf target.Key mapId
    match Map.tryFind key state.Editor.PaintDensities with
    | Some density -> density
    | None -> state.Editor.PaintDensity

/// The planned footprint for an unpainted target map: the target's established layout when any map
/// exists, otherwise a new plan at its tracked density (for the Inspector preview).
let plannedFootprint (state: GameplayState.GameplayState) (target: PaintTarget) (mapId: SplatMap.PaintMapId) : Result<MapPlan, string> =
    match targetLayout target with
    | Some layout -> Ok (layoutPlan target layout)
    | None -> planForTarget (targetDensity state target mapId) target

let private applyTargetPaint (zone: Zone.Zone) (target: PaintTarget) (mapId: SplatMap.PaintMapId) (paint: Paint option) : Result<unit, string> =
    let paints = withPaintEntry mapId paint (Zone.getPaint zone (targetScope target))
    Zone.setPaintUnchecked zone (targetScope target) paints

let private attachDraft (zone: Zone.Zone) (target: PaintTarget) (mapId: SplatMap.PaintMapId) (draft: Map) : unit =
    let paint = Some (Painted draft)
    match applyTargetPaint zone target mapId paint with
    | Ok () -> ()
    | Error reason -> failwith reason

let private sampleLocalPoint (map: Map) (ix: int) (iz: int) : Vector3 =
    let x = map.OriginX + (float32 ix + 0.5f) * map.ExtentX / float32 map.Width
    let z = map.OriginZ + (float32 iz + 0.5f) * map.ExtentZ / float32 map.Height
    Vector3(x, 0.0f, z)

/// World XZ displacement of a local-XZ point under the full transform (including non-orthogonal axes).
let private toWorldXZ (world: Matrix4x4) (localX: float32) (localZ: float32) : Vector2 =
    let p = Vector3.Transform(Vector3(localX, 0.0f, localZ), world)
    Vector2(p.X, p.Z)

let applyHitToStroke (zone: Zone.Zone) (target: PaintTarget) (stroke: PaintStrokeState) (hit: Vector3 option) : unit =
    match hit with
    | None -> stroke.LastHit <- None
    | Some hit ->
    let brush = stroke.Brush
    if brush.Strength <= 0.0f then stroke.LastHit <- Some hit else
    let ensureDraft () : Map =
        match stroke.Draft with
        | Some map -> map
        | None ->
        match stroke.Plan with
        | None -> failwith "paint stroke has no planned footprint"
        | Some plan ->
        let baseMap = SplatMap.createMapWithRoles plan stroke.Roles
        let draft, copiedFrom =
            match stroke.StartMap with
            | Some startMap when startMap.Weights.Length = baseMap.Weights.Length ->
                { baseMap with Weights = Array.copy startMap.Weights; Roles = stroke.Roles }, Some startMap
            | _ -> baseMap, Option.None
        match copiedFrom with
        | Some startMap when not (obj.ReferenceEquals(startMap, draft)) ->
            // The draft copies the committed map's weights, so cached grass coverage carries over
            // and only the region edited by this stroke is invalidated afterwards.
            do Zone.noteGrassPaintCopy zone startMap draft
        | _ -> ()
        stroke.Draft <- Some draft
        attachDraft zone target stroke.Map draft
        draft
    let layout =
        match stroke.Draft with
        | Some map -> map
        | None ->
        match stroke.StartMap with
        | Some map -> map
        | None ->
        match stroke.Plan with
        | None -> failwith "paint stroke has no planned footprint"
        | Some plan ->
            { OriginX = plan.OriginX
              OriginZ = plan.OriginZ
              ExtentX = plan.ExtentX
              ExtentZ = plan.ExtentZ
              Width = plan.Width
              Height = plan.Height
              Weights = Array.empty
              Roles = stroke.Roles }

    let world = target.WorldTransform
    let radius = max 0.0001f brush.Radius
    // Cover the full transformed local-XZ basis, including non-orthogonal axes from a rotated
    // part inside a non-uniformly scaled layer: an upper bound on |A^-1| maps the world radius
    // to a conservative local bound.
    let localRadiusX = localBrushRadius world radius
    let localRadiusZ = localRadiusX
    let centerWorld = toWorldXZ world hit.X hit.Z
    let segmentStart =
        match stroke.LastHit with
        | Some previous -> toWorldXZ world previous.X previous.Z
        | None -> centerWorld
    let minLocalX = match stroke.LastHit with Some previous -> min hit.X previous.X | None -> hit.X
    let maxLocalX = match stroke.LastHit with Some previous -> max hit.X previous.X | None -> hit.X
    let minLocalZ = match stroke.LastHit with Some previous -> min hit.Z previous.Z | None -> hit.Z
    let maxLocalZ = match stroke.LastHit with Some previous -> max hit.Z previous.Z | None -> hit.Z
    let minIx = max 0 (int (MathF.Floor((minLocalX - localRadiusX - layout.OriginX) / layout.ExtentX * float32 layout.Width)))
    let maxIx = min (layout.Width - 1) (int (MathF.Ceiling((maxLocalX + localRadiusX - layout.OriginX) / layout.ExtentX * float32 layout.Width)))
    let minIz = max 0 (int (MathF.Floor((minLocalZ - localRadiusZ - layout.OriginZ) / layout.ExtentZ * float32 layout.Height)))
    let maxIz = min (layout.Height - 1) (int (MathF.Ceiling((maxLocalZ + localRadiusZ - layout.OriginZ) / layout.ExtentZ * float32 layout.Height)))
    let mutable changed = false
    for iz in minIz .. maxIz do
        for ix in minIx .. maxIx do
            let sampleIndex = ix + iz * layout.Width
            let local = sampleLocalPoint layout ix iz
            let worldPoint = toWorldXZ world local.X local.Z
            let distance = SplatMap.distanceToSegment worldPoint.X worldPoint.Y segmentStart.X segmentStart.Y centerWorld.X centerWorld.Y
            let influence = brush.Strength * SplatMap.falloff distance radius brush.Hardness
            if influence > stroke.MaxInfluence.[sampleIndex] + 0.0001f then
                stroke.MaxInfluence.[sampleIndex] <- influence
                let before =
                    match stroke.StartMap with
                    | Some startMap -> SplatMap.sampleUInt32 startMap.Weights sampleIndex
                    | None -> 0u
                let struct (after, sampleChanged) =
                    SplatMap.applyPackedSampleWithRoles before stroke.Roles brush.Channel brush.Erase influence stroke.TargetCoverage
                if sampleChanged then
                    let map = ensureDraft ()
                    if SplatMap.sampleUInt32 map.Weights sampleIndex <> after then
                        let offset = sampleIndex * 4
                        map.Weights.[offset] <- byte (after &&& 0xFFu)
                        map.Weights.[offset + 1] <- byte ((after >>> 8) &&& 0xFFu)
                        map.Weights.[offset + 2] <- byte ((after >>> 16) &&& 0xFFu)
                        map.Weights.[offset + 3] <- byte ((after >>> 24) &&& 0xFFu)
                        changed <- true
                        stroke.DirtyMinX <- min stroke.DirtyMinX ix
                        stroke.DirtyMaxX <- max stroke.DirtyMaxX ix
                        stroke.DirtyMinZ <- min stroke.DirtyMinZ iz
                        stroke.DirtyMaxZ <- max stroke.DirtyMaxZ iz
                        stroke.PendingMinX <- min stroke.PendingMinX ix
                        stroke.PendingMaxX <- max stroke.PendingMaxX ix
                        stroke.PendingMinZ <- min stroke.PendingMinZ iz
                        stroke.PendingMaxZ <- max stroke.PendingMaxZ iz
    if changed then
        stroke.Changed <- true
        // A live stroke mutates the draft map in place. Blend painting also re-scales every other
        // Blend-role channel's weight, while erase and Independent painting touch only the painted
        // byte, so the invalidation marks exactly the channels whose weights could have changed.
        let blendMask =
            (if stroke.Roles.Red = SplatMap.Blend then 1 else 0)
            ||| (if stroke.Roles.Green = SplatMap.Blend then 2 else 0)
            ||| (if stroke.Roles.Blue = SplatMap.Blend then 4 else 0)
            ||| (if stroke.Roles.Alpha = SplatMap.Blend then 8 else 0)
        let channelMask =
            if brush.Erase || SplatMap.roleOf brush.Channel stroke.Roles = SplatMap.Independent then
                1 <<< SplatMap.channelIndex brush.Channel
            else blendMask
        // The dirty texel rectangle is already in the paint map's local XZ space, matching the patch
        // local bounds, so tilted placements need no world-space height assumption. It is expanded
        // by one texel for the bilinear filtering margin the coverage inspector uses.
        let struct (lx0, lz0, lx1, lz1) = texelRegion (SplatMap.layoutOf layout) minIx minIz maxIx maxIz
        do Zone.noteGrassPaintChange zone channelMask target.Key lx0 lz0 lx1 lz1
    // Keep interpolation anchored on the valid hit whether or not this frame changed coverage.
    stroke.LastHit <- Some hit

let startStroke (state: byref<GameplayState.GameplayState>) : Result<unit, string> =
    if state.Editor.PaintStroke.IsSome then Error "a paint stroke is already active" else
    match activeTarget state with
    | Error reason -> Error reason
    | Ok target ->
    let mapId = selectedPaintMap state target
    let mapPaint = PaintTarget.paintFor mapId target
    match mapPaint with
    | Some (Damaged (_, reason)) -> Error (sprintf "paint is damaged: %s" reason)
    | _ ->
    let brush = state.Editor.PaintBrush
    let channels = PaintTarget.channelsFor mapId target
    if target.Slots.Length = 0 then
        Error "paint target has no layered shader; assign a layered shader before painting"
    elif not (List.contains brush.Channel channels) then
        match PaintTarget.channelSummariesFor mapId target |> Array.tryFind (fun summary -> summary.Channel = brush.Channel) with
        | Some _ ->
            Error (sprintf "paint channel %s has no consumer and is not enabled on the selected map" (SplatMap.channelName brush.Channel))
        | None ->
            Error (sprintf "paint channel %s is not enabled on the selected map" (SplatMap.channelName brush.Channel))
    else
    let startMap =
        match mapPaint with
        | Some (Painted map) -> Some map
        | _ -> None
    let density = targetDensity state target mapId
    let plan =
        match startMap with
        | Some map -> Some (layoutPlan target (SplatMap.layoutOf map))
        | None ->
        match targetLayout target with
        | Some layout -> Some (layoutPlan target layout)
        | None ->
        match planForTarget density target with
        | Ok plan -> Some plan
        | Error _ -> None
    match plan with
    | None ->
        let errorPlan = planForTarget density target
        match errorPlan with
        | Error reason -> Error reason
        | Ok _ -> Error "paint footprint could not be planned"
    | Some plan ->
    if state.Editor.PaintMap <> mapId then state.Editor <- { state.Editor with PaintMap = mapId }
    let stroke =
        { Key = target.Key
          Scope = targetScope target
          Map = mapId
          StartPaint = mapPaint
          StartMap = startMap
          Plan = Some plan
          Density = density
          Draft = None
          LastHit = None
          MaxInfluence = Array.zeroCreate (plan.Width * plan.Height)
          DirtyMinX = plan.Width
          DirtyMinZ = plan.Height
          DirtyMaxX = -1
          DirtyMaxZ = -1
          PendingMinX = plan.Width
          PendingMinZ = plan.Height
          PendingMaxX = -1
          PendingMaxZ = -1
          Changed = false
          Brush = brush
          Roles = PaintTarget.roleVectorFor mapId target
          TargetCoverage = brush.TargetCoverage }
    state.Editor <- { state.Editor with PaintStroke = Some stroke; PaintDiagnostic = None }
    Ok ()

let cancelStroke (state: byref<GameplayState.GameplayState>) : unit =
    GameplayState.cancelPaintStroke &state
    state.Editor <- { state.Editor with PaintPreview = None }

/// Cancel an affected stroke, release/invalidate its GPU paint binding and restore the pre-stroke
/// paint after a texture creation/upload failure. History is untouched.
let handlePaintFailure (state: byref<GameplayState.GameplayState>) (store: PaintStore.PaintStore) (key: string) (mapId: SplatMap.PaintMapId) (reason: string) : unit =
    let paintKey = PaintStore.paintKeyOf key mapId
    do Diagnostics.reportf "paint texture '%s': %s" paintKey reason
    PaintStore.removePaint store paintKey
    match state.Editor.PaintStroke with
    | Some stroke when stroke.Key = key && stroke.Map = mapId ->
        let startPaint = stroke.StartPaint
        GameplayState.cancelPaintStroke &state
        state.Editor <- { state.Editor with PaintPreview = GameplayState.noPaintPreview }
        match startPaint with
        | Some (SplatMap.Painted map) ->
            match PaintStore.syncPaint store key mapId map with
            | Ok () -> ()
            | Error restoreReason ->
                do Diagnostics.reportf "paint texture '%s': %s" paintKey restoreReason
                PaintStore.removePaint store paintKey
        | _ -> ()
    | _ -> ()

/// A completed stroke needs the GPU allocation preflight only when it changes map membership: a
/// slice no resident binding exposes yet. Edits to an already-resident map keep their array and
/// rely on the dirty-region upload path instead of rebuilding every layer on each stroke, and
/// bindings of definitions that do not consume the edited map are never a membership change.
let private strokeNeedsAllocation (library: ShaderLibrary.ShaderLibrary) (store: PaintStore.PaintStore) (pairs: struct (string * string) array) (stroke: PaintStrokeState) : bool =
    let mutable bound = false
    let mutable pending = false
    for struct (definitionName, paintKey) in pairs do
        if paintKey = stroke.Key then
            let consumes =
                match ShaderLibrary.tryFind definitionName library with
                | Some definition -> List.contains stroke.Map (Surface.consumedMaps definition.Program)
                | None -> true
            if consumes then
                bound <- true
                let resident =
                    match store.Layered.TryGetValue((definitionName, paintKey)) with
                    | true, binding ->
                        binding.PaintArrayKey <> ""
                        && binding.Slices.ContainsKey stroke.Map
                        && store.PaintArrays.ContainsKey binding.PaintArrayKey
                    | false, _ -> false
                if not resident then pending <- true
    bound && pending

/// Ensure the GPU paint arrays and layered bindings for the stroke's draft can be created before
/// history records it: a first-time map allocation failure rolls the stroke back through the
/// paint-failure path instead of leaving the committed paint without a GPU representation.
let private ensurePaintArrays (state: byref<GameplayState.GameplayState>) (stroke: PaintStrokeState) : bool =
    match state.PaintStore with
    | None -> true
    | Some store ->
    let zone = GameplayState.activeZone state
    let requirements = PaintRequirements.collect zone
    if not (strokeNeedsAllocation zone.Library store requirements.Pairs stroke) then true else
    match PaintStore.preflightLayeredWithPaints store zone.Library state.Textures state.TextureStore requirements.Pairs (PaintRequirements.requiredPaintMaps requirements) with
    | Ok () -> true
    | Error reasons ->
    let reason =
        match reasons with
        | head :: _ -> head
        | [] -> "paint array could not be created"
    handlePaintFailure &state store stroke.Key stroke.Map reason
    false

/// Upload the pending draft region before a release commits the stroke. Returns false when the
/// upload failed and the handler already cancelled the stroke.
let private flushPendingStroke (state: byref<GameplayState.GameplayState>) (stroke: PaintStrokeState) : bool =
    match state.PaintStore, stroke.Draft with
    | Some store, Some draft when stroke.PendingMaxX >= stroke.PendingMinX && stroke.PendingMaxZ >= stroke.PendingMinZ ->
        let minX, minZ, maxX, maxZ = stroke.PendingMinX, stroke.PendingMinZ, stroke.PendingMaxX, stroke.PendingMaxZ
        match PaintStore.syncPaintRegion store stroke.Key stroke.Map draft minX minZ maxX maxZ with
        | Ok () ->
            stroke.PendingMinX <- System.Int32.MaxValue
            stroke.PendingMinZ <- System.Int32.MaxValue
            stroke.PendingMaxX <- -1
            stroke.PendingMaxZ <- -1
            true
        | Error reason ->
            handlePaintFailure &state store stroke.Key stroke.Map reason
            false
    | _ -> true

let completeStroke (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) : unit =
    match state.Editor.PaintStroke with
    | None -> ()
    | Some stroke ->
    let targetResult =
        match activeTarget state with
        | Ok target -> Some target
        | Error _ -> None
    match targetResult with
    | None -> cancelStroke &state
    | Some _ ->
    if not stroke.Changed then
        match stroke.Draft with
        | Some _ -> cancelStroke &state
        | None -> state.Editor <- { state.Editor with PaintStroke = None }
    else
    match stroke.Draft with
    | None -> cancelStroke &state
    | Some draft ->
    let hadPaint = match stroke.StartPaint with Some (Painted _) -> true | _ -> false
    let readWord (index: int) =
        let offset = index * 4
        if hadPaint then
            match stroke.StartMap with
            | Some startMap -> SplatMap.sampleUInt32 startMap.Weights index
            | None -> 0u
        else 0u
    let changes = ResizeArray<SampleChange>()
    let minX = max 0 stroke.DirtyMinX
    let maxX = min (draft.Width - 1) stroke.DirtyMaxX
    let minZ = max 0 stroke.DirtyMinZ
    let maxZ = min (draft.Height - 1) stroke.DirtyMaxZ
    for iz in minZ .. maxZ do
        for ix in minX .. maxX do
            let index = ix + iz * draft.Width
            let before = readWord index
            let after = SplatMap.sampleUInt32 draft.Weights index
            if before <> after then
                changes.Add { Index = index; Before = before; After = after }
    if changes.Count = 0 then cancelStroke &state else
    if not (ensurePaintArrays &state stroke) then () else
    let layout = SplatMap.layoutOf draft
    let cmd =
        match stroke.Scope with
        | Zone.PropPaintTarget ref -> PropPaintPatch (state.ActiveZone, ref, stroke.Map, hadPaint, layout, stroke.Roles, changes.ToArray())
        | Zone.PartPaintTarget (layerId, name, submeshIndex, submeshCount) ->
            PartPaintPatch (state.ActiveZone, layerId, name, submeshIndex, submeshCount, stroke.Map, hadPaint, layout, stroke.Roles, changes.ToArray())
    // The live draft is already the resulting paint (and its GPU texture is up to date),
    // so record the compact patch history without re-applying or re-uploading it.
    state.Editor <-
        { state.Editor with
            PaintStroke = None
            PaintPreview = None
            Undo = UndoStack.push state.Editor.Undo cmd }

let private projectRoot () : string =
    match System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath Project.projectPath) with
    | null | "" -> "."
    | directory -> directory

let resetPaint (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) : Result<unit, string> =
    if state.Editor.PaintStroke.IsSome then GameplayState.cancelPaintStroke &state
    match selectedPaint state with
    | Error reason -> Error reason
    | Ok (scope, mapId, paint) ->
    match paint with
    | None -> Error "target has no stored paint on this map"
    | Some stored ->
    let cmd = paintSetCommand state scope mapId (Some stored) None
    Undo.commit shared &state cmd
    Ok ()

let private recoveredRoleTarget (state: GameplayState.GameplayState) (scope: Zone.PaintTargetScope) (paints: SplatMap.PaintSet) : Result<PaintRoles.RoleTarget, string> =
    let zone = GameplayState.activeZone state
    match scope with
    | Zone.PropPaintTarget ref ->
        if not (zone.Props.IsAlive(handleOf ref)) then Error "paint target is missing" else
        let prop = &zone.Props.Get(handleOf ref)
        let r = prop.Renderer
        let membership =
            if not (isNull (box r.Asset)) && EnvironmentAsset.isResident r.Asset then
                PaintRoles.Resident(EnvironmentAsset.submeshes r.Asset, r.SubmeshIndex, r.SubmeshCount)
            else PaintRoles.Unavailable "target geometry is not resident"
        Ok
            { Context = sprintf "zone '%s' prop '%s'" state.ActiveZone prop.State.Base.Name
              Parent = None
              Assignments = prop.State.Surfaces
              Paint = paints
              Membership = membership }
    | Zone.PartPaintTarget (layerId, name, submeshIndex, submeshCount) ->
        match Zone.tryLayer zone layerId with
        | ValueNone -> Error "paint target layer is missing"
        | ValueSome layer ->
        let resolution = EnvironmentLayer.partResolutionIn layer.Parts name submeshIndex submeshCount
        match resolution with
        | EnvironmentLayer.Unique ->
            let mutable found = None
            let slots = layer.Parts.Slots
            let mutable i = 0
            while found.IsNone && i < slots.Length do
                let slot = &slots.[i]
                if slot.Alive then
                    let part = slot.Value
                    let partState = part.State
                    if partState.Base.Name = name && partState.SubmeshIndex = submeshIndex && partState.SubmeshCount = submeshCount then
                        found <- Some part
                i <- i + 1
            match found with
            | None -> Error "paint target is missing"
            | Some part ->
            let r = part.Renderer
            let membership =
                if layer.State = Active && not (isNull (box r.Asset)) && EnvironmentAsset.isResident r.Asset then
                    PaintRoles.Resident(EnvironmentAsset.submeshes r.Asset, r.SubmeshIndex, r.SubmeshCount)
                else PaintRoles.Unavailable (sprintf "layer '%s' is not loaded" layer.Name)
            let lookup = EnvironmentLayer.buildPartLookup layer
            let assignments = EnvironmentLayer.assignmentsAt lookup name submeshIndex submeshCount
            Ok
                { Context = sprintf "zone '%s' layer '%s' part '%s' (submeshes %d..%d)" state.ActiveZone layer.Name name submeshIndex (submeshIndex + submeshCount - 1)
                  Parent = Some layer.Settings.Shader
                  Assignments = assignments
                  Paint = paints
                  Membership = membership }
        | EnvironmentLayer.Missing | EnvironmentLayer.Ambiguous ->
            let assignments =
                match Surface.findPart layer.Settings.PartSurfaces name submeshIndex submeshCount with
                | ValueSome entry -> entry.Assignments
                | ValueNone -> Surface.emptyAssignments
            let membership = PaintRoles.Unavailable (sprintf "layer '%s' part is missing or ambiguous" layer.Name)
            Ok
                { Context = sprintf "zone '%s' layer '%s' part '%s' (submeshes %d..%d)" state.ActiveZone layer.Name name submeshIndex (submeshIndex + submeshCount - 1)
                  Parent = Some layer.Settings.Shader
                  Assignments = assignments
                  Paint = paints
                  Membership = membership }

/// A recovered map must share the layout of the target's other maps (including the intended layout
/// recorded by a still-damaged map), or recovery would leave the target's maps incompatible.
let private validateRecoveredLayout (mapId: SplatMap.PaintMapId) (map: Map) (paints: SplatMap.PaintSet) : Result<unit, string> =
    let layout = SplatMap.layoutOf map
    let mismatch =
        paints
        |> Map.toList
        |> List.tryPick (fun (id, paint) ->
            if id = mapId then None else
            match paintLayoutOf paint with
            | Some other when other <> layout -> Some id
            | _ -> None)
    match mismatch with
    | Some other ->
        Error (sprintf "paint map '%s' layout does not match map '%s'; recovery would leave the target's maps incompatible" (SplatMap.mapIdName mapId) (SplatMap.mapIdName other))
    | None -> Ok ()

let private validateRecoveredPaint (state: GameplayState.GameplayState) (scope: Zone.PaintTargetScope) (mapId: SplatMap.PaintMapId) (map: Map) : Result<SplatMap.PaintSet, string> =
    let zone = GameplayState.activeZone state
    let paints = withPaintEntry mapId (Some (Painted map)) (Zone.getPaint zone scope)
    match validateRecoveredLayout mapId map paints with
    | Error reason -> Error reason
    | Ok () ->
    match recoveredRoleTarget state scope paints with
    | Error reason -> Error reason
    | Ok target ->
    match PaintRoles.validateTargetTransition zone.Library zone.Library false target target with
    | Error reason -> Error reason
    | Ok result -> Ok result.UpdatedPaint

let retryLoad (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) : Result<unit, string> =
    if state.Editor.PaintStroke.IsSome then GameplayState.cancelPaintStroke &state
    match selectedPaint state with
    | Error reason -> Error reason
    | Ok (scope, mapId, paint) ->
    match paint with
    | Some (Damaged (reference, _)) ->
        match PaintStore.readMap (projectRoot ()) reference with
        | Error reason ->
            state.Editor <- { state.Editor with PaintDiagnostic = Some reason }
            Error reason
        | Ok map ->
            match validateRecoveredPaint state scope mapId map with
            | Error reason ->
                state.Editor <- { state.Editor with PaintDiagnostic = Some reason }
                Error reason
            | Ok recoveredPaint ->
            // Recovery updates the live target directly: it must preserve both history stacks
            // and unregistered work rather than adding or clearing history.
            match Zone.setPaint (GameplayState.activeZone state) scope recoveredPaint with
            | Error reason ->
                state.Editor <- { state.Editor with PaintDiagnostic = Some reason }
                Error reason
            | Ok () ->
                state.Editor <- { state.Editor with PaintDiagnostic = None }
                Ok ()
    | _ -> Error "paint is not damaged"

let resetStoredPartPaint (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (layerId: uint32) (name: string) (submeshIndex: int) (submeshCount: int) (mapId: SplatMap.PaintMapId) : Result<unit, string> =
    if state.Editor.PaintStroke.IsSome then cancelStroke &state
    let zone = GameplayState.activeZone state
    match Zone.tryLayer zone layerId with
    | ValueNone -> Error "paint target layer is missing"
    | ValueSome layer ->
    match EnvironmentLayer.findPartPaint layer.Settings.PartPaints name submeshIndex submeshCount with
    | ValueNone -> Error "target has no stored paint"
    | ValueSome entry ->
    match Map.tryFind mapId entry.Paints with
    | None -> Error "target has no stored paint on this map"
    | Some paint ->
    let cmd = PartPaintSet (state.ActiveZone, layerId, name, submeshIndex, submeshCount, mapId, Some paint, None)
    Undo.commit shared &state cmd
    Ok ()

let retryStoredPartPaint (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (layerId: uint32) (name: string) (submeshIndex: int) (submeshCount: int) (mapId: SplatMap.PaintMapId) : Result<unit, string> =
    if state.Editor.PaintStroke.IsSome then cancelStroke &state
    let zone = GameplayState.activeZone state
    match Zone.tryLayer zone layerId with
    | ValueNone -> Error "paint target layer is missing"
    | ValueSome layer ->
    match EnvironmentLayer.findPartPaint layer.Settings.PartPaints name submeshIndex submeshCount with
    | ValueNone -> Error "paint is not damaged"
    | ValueSome entry ->
    match Map.tryFind mapId entry.Paints with
    | Some (Damaged (reference, _)) ->
        match PaintStore.readMap (projectRoot ()) reference with
        | Error reason ->
            state.Editor <- { state.Editor with PaintDiagnostic = Some reason }
            Error reason
        | Ok map ->
            let scope = Zone.PartPaintTarget (layerId, name, submeshIndex, submeshCount)
            match validateRecoveredPaint state scope mapId map with
            | Error reason ->
                state.Editor <- { state.Editor with PaintDiagnostic = Some reason }
                Error reason
            | Ok paint ->
            match Zone.setPartPaint (GameplayState.activeZone state) layerId name submeshIndex submeshCount paint with
            | Error reason ->
                state.Editor <- { state.Editor with PaintDiagnostic = Some reason }
                Error reason
            | Ok () ->
                state.Editor <- { state.Editor with PaintDiagnostic = None }
                Ok ()
    | _ -> Error "paint is not damaged"

let private nearestOtherDistance (zone: Zone.Zone) (target: PaintTarget) (ray: Raycast.Ray) : float32 option =
    let mutable best = None
    let consider (world: Matrix4x4) (renderer: EnvironmentRender.EnvironmentRender) =
        match PaintTarget.rayHitGeometry renderer.Asset renderer.SubmeshIndex renderer.SubmeshCount world ray.Origin ray.Dir with
        | Some (_, distance) ->
            match best with
            | Some current when current <= distance -> ()
            | _ -> best <- Some distance
        | None -> ()
    // Occluder traversal is deliberately separate from paint-target construction: it checks only
    // visibility/residency and geometry (no part resolution, channel summaries or paint entries),
    // and rayHitGeometry rejects by submesh bounds before triangle testing.
    zone.Props.IteriAlive (fun index generation prop ->
        if prop.State.Base.Visible && EnvironmentAsset.isResident prop.Renderer.Asset then
            let ref = Entity.propRef index generation
            let key = PaintTarget.targetKey zone.Instance (PaintTarget.PropScope ref)
            if key <> target.Key then
                let world = EnvironmentRender.worldMatrix (Entity.modelMatrix (Entity.effectiveTransform prop)) prop.Renderer Matrix4x4.Identity
                consider world prop.Renderer)
    for li in 0 .. zone.LayerCount - 1 do
        let layer = zone.Layers.[li]
        if layer.State = Active && layer.Settings.Visible then
            let layerPlacement = Entity.modelMatrix layer.Placement
            layer.Parts.IteriAlive (fun _ _ part ->
                let state = part.State
                if state.Base.Visible && EnvironmentAsset.isResident part.Renderer.Asset then
                    let key = PaintTarget.targetKey zone.Instance (PaintTarget.PartScope (layer.Id, state.Base.Name, state.SubmeshIndex, state.SubmeshCount))
                    if key <> target.Key then
                        let world = EnvironmentRender.worldMatrix (Entity.modelMatrix (Entity.effectiveTransform part)) part.Renderer layerPlacement
                        consider world part.Renderer)
    best

let private hitTarget (zone: Zone.Zone) (target: PaintTarget) (ray: Raycast.Ray) : Vector3 option =
    match PaintTarget.rayHit target ray.Origin ray.Dir with
    | None -> None
    | Some (localHit, distance) ->
    match nearestOtherDistance zone target ray with
    | Some other when other < distance - 1e-4f -> None
    | _ -> Some localHit

let private previewFor (mapId: SplatMap.PaintMapId) (target: PaintTarget) (hit: Vector3 option) : PaintPreview option =
    match hit with
    | None -> None
    | Some local ->
    let world = Vector3.Transform(local, target.WorldTransform)
    let xAxis = Vector3.TransformNormal(Vector3.UnitX, target.WorldTransform)
    let zAxis = Vector3.TransformNormal(Vector3.UnitZ, target.WorldTransform)
    let xLen = xAxis.Length()
    let zLen = zAxis.Length()
    if xLen > 1e-6f && zLen > 1e-6f then
        Some { Center = world; U = xAxis / xLen; V = zAxis / zLen; Map = mapId }
    else None

let private overlayColor : DebugDraw.Color = { R = 1.0f; G = 0.85f; B = 0.2f; A = 1.0f }
let private overlayCore : DebugDraw.Color = { R = 1.0f; G = 0.4f; B = 0.3f; A = 1.0f }

let private drawRing (dd: byref<DebugDraw.DebugDraw>) (center: Vector3) (u: Vector3) (v: Vector3) (radius: float32) (color: DebugDraw.Color) : unit =
    let segments = 28
    let mutable previous = center + u * radius
    for i in 1 .. segments do
        let angle = 2.0f * MathF.PI * float32 i / float32 segments
        let next = center + (u * MathF.Cos angle + v * MathF.Sin angle) * radius
        do DebugDraw.line &dd previous next color
        previous <- next

/// Draw the brush footprint ring at the current preview hit (and while a stroke is active).
let buildOverlay (state: byref<GameplayState.GameplayState>) : unit =
    if state.Editor.PaintMode then
        match state.Editor.PaintPreview with
        | None -> ()
        | Some preview ->
        let brush = state.Editor.PaintBrush
        let mutable dd = state.GizmoDraw
        do drawRing &dd preview.Center preview.U preview.V brush.Radius overlayColor
        let core = brush.Radius * max 0.0f (min 1.0f brush.Hardness)
        if core > 0.001f then do drawRing &dd preview.Center preview.U preview.V core overlayCore
        state.GizmoDraw <- dd


let private updatePreview (state: byref<GameplayState.GameplayState>) (target: PaintTarget) (mapId: SplatMap.PaintMapId) (hit: Vector3 option) : unit =
    let next = previewFor mapId target hit
    if state.Editor.PaintPreview <> next then state.Editor <- { state.Editor with PaintPreview = next }

let update (shared: SharedState.SharedState) (input: Input.Input) (viewportW: float32) (viewportH: float32) (state: byref<GameplayState.GameplayState>) : unit =
    if not state.Editor.PaintMode then () else
    let zone = GameplayState.activeZone state
    let brush = state.Editor.PaintBrush
    let mutable nextBrush = brush
    let mutable radiusChanged = false
    if Input.isPressed Input.Key.LeftBracket input then
        nextBrush <- { nextBrush with Radius = max 0.05f (brush.Radius * 0.9f) }
        radiusChanged <- true
    if Input.isPressed Input.Key.RightBracket input then
        nextBrush <- { nextBrush with Radius = min 100.0f (brush.Radius * 1.1f) }
        radiusChanged <- true
    if radiusChanged then state.Editor <- { state.Editor with PaintBrush = nextBrush }
    if Input.isPressed Input.Key.Escape input then
        cancelStroke &state
    else
    if state.Editor.PaintStroke.IsSome then
        match activeTarget state with
        | Error _ -> cancelStroke &state
        | Ok target ->
        match state.Editor.PaintStroke with
        | Some stroke when stroke.Key <> target.Key || not (Map.containsKey stroke.Map target.Maps) -> cancelStroke &state
        | Some stroke ->
            if input.LeftReleased then
                let ray = Viewport.ray state.Camera viewportW viewportH input.MouseX input.MouseY
                let hit = hitTarget zone target ray
                updatePreview &state target stroke.Map hit
                match hit with
                | Some _ -> applyHitToStroke zone target stroke hit
                | None -> ()
                if flushPendingStroke &state stroke then completeStroke shared &state
            else
                let ray = Viewport.ray state.Camera viewportW viewportH input.MouseX input.MouseY
                let hit = hitTarget zone target ray
                updatePreview &state target stroke.Map hit
                applyHitToStroke zone target stroke hit
        | None -> ()
    elif input.LeftPressed && not (ImGui.wantCaptureMouse()) then
        match activeTarget state with
        | Error reason -> state.Editor <- { state.Editor with PaintDiagnostic = Some reason; PaintPreview = None }
        | Ok target ->
        let ray = Viewport.ray state.Camera viewportW viewportH input.MouseX input.MouseY
        let hit = hitTarget zone target ray
        let mapId = selectedPaintMap state target
        updatePreview &state target mapId hit
        match hit with
        | None -> ()
        | Some _ ->
        match startStroke &state with
        | Error reason -> state.Editor <- { state.Editor with PaintDiagnostic = Some reason; PaintPreview = None }
        | Ok () ->
        match state.Editor.PaintStroke with
        | Some stroke -> applyHitToStroke zone target stroke hit
        | None -> ()
    else
        if ImGui.wantCaptureMouse() then
            if state.Editor.PaintPreview.IsSome then state.Editor <- { state.Editor with PaintPreview = None }
        else
        match activeTarget state with
        | Ok target ->
            let mapId = selectedPaintMap state target
            let channels = PaintTarget.channelsFor mapId target
            if not channels.IsEmpty && List.contains state.Editor.PaintBrush.Channel channels then
                let ray = Viewport.ray state.Camera viewportW viewportH input.MouseX input.MouseY
                let hit = hitTarget zone target ray
                updatePreview &state target mapId hit
            elif state.Editor.PaintPreview.IsSome then
                state.Editor <- { state.Editor with PaintPreview = None }
        | Error _ ->
            if state.Editor.PaintPreview.IsSome then state.Editor <- { state.Editor with PaintPreview = None }
