module PaintRequirements

// Live GPU paint requirements (spec 127, extended spec 128, maps spec 132): one traversal over
// resolved renderer slices collects the painted target maps that need textures and the actual
// (layered definition, paint key) binding combinations, including map-less parameterized layered
// PBR bindings (empty paint key / shared zero sampler). Environment part paints resolve through a
// per-layer PartIndex so the pass is O(n). Proposed-state helpers re-resolve candidate
// libraries/assignments without mutating live zones or caches.

open System
open System.Collections.Generic
open System.Runtime.CompilerServices
open Entity
open EnvironmentLayer
open Surface

[<Struct>]
type RequiredPaint =
    { Key : string
      Map : SplatMap.PaintMapId
      Data : SplatMap.Map }

type Requirements =
    { Targets : RequiredPaint array
      Pairs : struct (string * string) array }

let private sortPairs (pairs: HashSet<struct (string * string)>) : struct (string * string) array =
    pairs
    |> Seq.toArray
    |> Array.sortWith (fun (struct (a1, b1)) (struct (a2, b2)) ->
        match System.String.CompareOrdinal(a1, a2) with
        | 0 -> System.String.CompareOrdinal(b1, b2)
        | result -> result)

/// Collect (definition, paint key) pairs for every layered slice entry, including the empty paint
/// key used by map-less parameterized bindings. Returns whether any entry binds this target's paint.
let private addSlicePairs (key: string) (slice: ResolvedEntry array) (pairs: HashSet<struct (string * string)>) : bool =
    let mutable usesPaint = false
    for entry in slice do
        if entry.LayeredKey <> "" then
            pairs.Add(struct (entry.LayeredKey, entry.PaintKey)) |> ignore
            if entry.PaintKey = key then usesPaint <- true
    usesPaint

let private addPaintedTargets
    (seen: HashSet<struct (string * SplatMap.PaintMapId)>)
    (key: string)
    (paints: SplatMap.PaintSet)
    (targets: ResizeArray<RequiredPaint>) : unit =
    let ordered =
        paints
        |> Map.toList
        |> List.sortWith (fun (left, _) (right, _) -> SplatMap.compareMapIds left right)
    for mapId, paint in ordered do
        match paint with
        | SplatMap.Painted data ->
            if seen.Add (struct (key, mapId)) then
                targets.Add { Key = key; Map = mapId; Data = data }
        | SplatMap.Damaged _ -> ()

let private partPaintsFor (resolution: PartResolution) (settings: LayerSettings) (state: PropState) : SplatMap.PaintSet =
    match resolution with
    | EnvironmentLayer.Unique ->
        match EnvironmentLayer.findPartPaint settings.PartPaints state.Base.Name state.SubmeshIndex state.SubmeshCount with
        | ValueSome entry -> entry.Paints
        | ValueNone -> state.Paints
    | EnvironmentLayer.Missing | EnvironmentLayer.Ambiguous -> state.Paints

let collect (zone: Zone.Zone) : Requirements =
    let targets = ResizeArray<RequiredPaint>()
    let pairs = HashSet<struct (string * string)>()
    let seen = HashSet<struct (string * SplatMap.PaintMapId)>()
    zone.Props.IteriAlive (fun index generation prop ->
        if EnvironmentAsset.isResident prop.Renderer.Asset then
            let key = PaintTarget.targetKey zone.Instance (PaintTarget.PropScope (Entity.propRef index generation))
            if addSlicePairs key prop.Renderer.Slice pairs then
                addPaintedTargets seen key prop.State.Paints targets)
    for li in 0 .. zone.LayerCount - 1 do
        let layer = zone.Layers.[li]
        if layer.State = Active && layer.Settings.Visible then
            let lookup = buildPartLookup layer
            let slots = layer.Parts.Slots
            for k in 0 .. slots.Length - 1 do
                let slot = &slots.[k]
                if slot.Alive then
                    let part = &layer.Parts.Get { Index = uint32 k; Generation = slot.Generation }
                    if EnvironmentAsset.isResident part.Renderer.Asset then
                        let state = part.State
                        let resolution = EnvironmentLayer.partResolution lookup.Parts state.Base.Name state.SubmeshIndex state.SubmeshCount
                        let key = PaintTarget.targetKey zone.Instance (PaintTarget.PartScope (layer.Id, state.Base.Name, state.SubmeshIndex, state.SubmeshCount))
                        if addSlicePairs key part.Renderer.Slice pairs then
                            match resolution with
                            | EnvironmentLayer.Unique ->
                                addPaintedTargets seen key (partPaintsFor resolution layer.Settings state) targets
                            | EnvironmentLayer.Missing | EnvironmentLayer.Ambiguous -> ()
    { Targets = targets.ToArray()
      Pairs = sortPairs pairs }

let private mixHash (acc: uint64) (value: uint64) : uint64 =
    (acc ^^^ value) * 1099511628211UL

let private mixRef (acc: uint64) (value: obj) : uint64 =
    if isNull value then mixHash acc 0UL
    else mixHash acc (uint64 (uint32 (RuntimeHelpers.GetHashCode value)))

let private mixString (acc: uint64) (value: string) : uint64 =
    mixHash acc (uint64 (uint32 (String.GetHashCode value)))

let private mixPaintSet (acc: uint64) (paints: SplatMap.PaintSet) : uint64 =
    if Map.isEmpty paints then mixHash acc 0UL else
    let mutable h = mixHash acc 1UL
    for KeyValue (mapId, paint) in paints do
        h <- mixString h (SplatMap.mapIdKey mapId)
        match paint with
        | SplatMap.Painted map ->
            h <- mixHash h 1UL
            h <- mixRef h map
        | SplatMap.Damaged _ -> h <- mixHash h 2UL
    h

let private fingerprint (zone: Zone.Zone) : uint64 =
    let mutable h = 14695981039346656037UL
    h <- mixHash h (uint64 zone.Instance)
    h <- mixHash h zone.LayersRevision
    let propSlots = zone.Props.Slots
    for i in 0 .. propSlots.Length - 1 do
        let slot = &propSlots.[i]
        if slot.Alive then
            let prop = slot.Value
            h <- mixHash h (uint64 (uint32 i))
            h <- mixHash h (uint64 slot.Generation)
            h <- mixPaintSet h prop.State.Paints
            h <- mixRef h prop.Renderer.Slice
            h <- mixRef h prop.Renderer.Asset
            h <- mixHash h (if EnvironmentAsset.isResident prop.Renderer.Asset then 1UL else 0UL)
    for li in 0 .. zone.LayerCount - 1 do
        let layer = zone.Layers.[li]
        h <- mixHash h (uint64 layer.Id)
        h <- mixHash h (uint64 layer.PartEpoch)
        h <- mixHash h (uint64 (match layer.State with Active -> 1 | Unloaded -> 2 | Loading -> 3 | Failed _ -> 4 | Incompatible _ -> 5))
        h <- mixHash h (if layer.Settings.Visible then 1UL else 0UL)
        h <- mixRef h layer.Settings.PartPaints
        h <- mixHash h (uint64 layer.Settings.PartPaints.Length)
        h <- mixHash h (uint64 (layer.Parts.Count))
        // Every alive part contributes its resolved renderer slice/asset/residency regardless of
        // whether the layer has any PartPaints entries, so adding/removing a parameter binding on
        // a never-painted layer invalidates cached requirements immediately.
        let slots = layer.Parts.Slots
        for pi in 0 .. slots.Length - 1 do
            let slot = &slots.[pi]
            if slot.Alive then
                let part = slot.Value
                let state = part.State
                h <- mixHash h (uint64 (uint32 pi))
                h <- mixHash h (uint64 slot.Generation)
                h <- mixString h state.Base.Name
                h <- mixHash h (uint64 (uint32 state.SubmeshIndex))
                h <- mixHash h (uint64 (uint32 state.SubmeshCount))
                // Unloaded layers clear their renderer attachments; never inspect them.
                if layer.State = Active then
                    h <- mixRef h part.Renderer.Slice
                    h <- mixRef h part.Renderer.Asset
                    h <- mixHash h (if EnvironmentAsset.isResident part.Renderer.Asset then 1UL else 0UL)
    h

type private RequirementsCache =
    { mutable Fingerprint : uint64
      mutable Valid : bool
      mutable Requirements : Requirements }

let private requirementCaches = ConditionalWeakTable<Zone.Zone, RequirementsCache>()

/// Cached requirements for one zone: recomputed only when topology, residency, paint ownership
/// or effective surface assignments change. Ordinary in-place brush updates reuse the cached view.
let cached (zone: Zone.Zone) : Requirements =
    let cache =
        let mutable existing = Unchecked.defaultof<RequirementsCache>
        if requirementCaches.TryGetValue(zone, &existing) then existing else
        let created =
            { Fingerprint = 0UL
              Valid = false
              Requirements = { Targets = Array.empty; Pairs = Array.empty } }
        requirementCaches.Add(zone, created)
        created
    let value = fingerprint zone
    if cache.Valid && cache.Fingerprint = value then cache.Requirements else
    let requirements = collect zone
    cache.Fingerprint <- value
    cache.Requirements <- requirements
    cache.Valid <- true
    requirements

/// Side-effect-free proposed-state requirements over a candidate shader library plus proposed prop
/// assignments/paints and layer settings. Current stored maps/state are used where no override is
/// supplied. Does not mutate live zones, slices or caches.
let collectWith
    (library: ShaderLibrary.ShaderLibrary)
    (propAssignments: Map<EntityRef, Surface.Assignments>)
    (propPaints: Map<EntityRef, SplatMap.PaintSet>)
    (layerSettings: Map<uint32, LayerSettings>)
    (zone: Zone.Zone) : Requirements =
    let targets = ResizeArray<RequiredPaint>()
    let pairs = HashSet<struct (string * string)>()
    let seen = HashSet<struct (string * SplatMap.PaintMapId)>()
    zone.Props.IteriAlive (fun index generation prop ->
        if EnvironmentAsset.isResident prop.Renderer.Asset then
            let ref = Entity.propRef index generation
            let assignments =
                match Map.tryFind ref propAssignments with
                | Some value -> value
                | None -> prop.State.Surfaces
            let paints =
                match Map.tryFind ref propPaints with
                | Some value -> value
                | None -> prop.State.Paints
            let key = PaintTarget.targetKey zone.Instance (PaintTarget.PropScope ref)
            let state = { prop.State with Surfaces = assignments; Paints = paints }
            let slice = SurfaceResolver.propSliceWithKey library state prop.Renderer key
            if addSlicePairs key slice pairs then
                addPaintedTargets seen key paints targets)
    for li in 0 .. zone.LayerCount - 1 do
        let layer = zone.Layers.[li]
        let settings =
            match Map.tryFind layer.Id layerSettings with
            | Some value -> value
            | None -> layer.Settings
        if layer.State = Active && settings.Visible then
            let proposedLayer = { layer with Settings = settings }
            let lookup = buildPartLookup proposedLayer
            let slots = proposedLayer.Parts.Slots
            for k in 0 .. slots.Length - 1 do
                let slot = &slots.[k]
                if slot.Alive then
                    let part = &proposedLayer.Parts.Get { Index = uint32 k; Generation = slot.Generation }
                    if EnvironmentAsset.isResident part.Renderer.Asset then
                        let state = part.State
                        let key = PaintTarget.targetKey zone.Instance (PaintTarget.PartScope (layer.Id, state.Base.Name, state.SubmeshIndex, state.SubmeshCount))
                        let resolution = EnvironmentLayer.partResolution lookup.Parts state.Base.Name state.SubmeshIndex state.SubmeshCount
                        let paints = partPaintsFor resolution settings state
                        let slice = SurfaceResolver.partSliceWithKey library proposedLayer lookup state part.Renderer key
                        if addSlicePairs key slice pairs then
                            match resolution with
                            | EnvironmentLayer.Unique -> addPaintedTargets seen key paints targets
                            | EnvironmentLayer.Missing | EnvironmentLayer.Ambiguous -> ()
    { Targets = targets.ToArray()
      Pairs = sortPairs pairs }

/// Proposed-state requirements for a candidate shader library with unchanged assignments/maps.
let collectWithLibrary (library: ShaderLibrary.ShaderLibrary) (zone: Zone.Zone) : Requirements =
    collectWith library Map.empty Map.empty Map.empty zone

let collectProposed (library: ShaderLibrary.ShaderLibrary) (zone: Zone.Zone) : Requirements =
    collectWithLibrary library zone

/// The proposed required non-empty paint maps as preflight input, keyed by composite target/map key.
let requiredPaintMaps (requirements: Requirements) : struct (string * SplatMap.Map) array =
    requirements.Targets
    |> Array.map (fun target -> struct (PaintStore.paintKeyOf target.Key target.Map, target.Data))

/// The union of required binding pairs across zones (preflight/undo validation).
let collectPairs (zones: seq<Zone.Zone>) : struct (string * string) array =
    let pairs = HashSet<struct (string * string)>()
    for zone in zones do
        let requirements = collect zone
        for pair in requirements.Pairs do
            pairs.Add pair |> ignore
    sortPairs pairs

/// Project binding pairs through a definition rename that is about to be committed/preflighted.
let renamePairs (oldName: string) (newName: string) (pairs: struct (string * string) array) : struct (string * string) array =
    let renamed = HashSet<struct (string * string)>()
    for struct (definitionName, paintKey) in pairs do
        let nextName = if definitionName = oldName then newName else definitionName
        renamed.Add(struct (nextName, paintKey)) |> ignore
    sortPairs renamed
