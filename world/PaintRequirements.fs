module PaintRequirements

// Live GPU paint requirements (spec 127): one traversal over resolved renderer slices collects
// the painted targets that need textures and the actual (layered definition, paint key) binding
// combinations. Environment part paints resolve through a per-layer PartIndex so the pass is O(n).

open System
open System.Collections.Generic
open System.Runtime.CompilerServices
open Entity
open EnvironmentLayer
open Surface

[<Struct>]
type RequiredPaint =
    { Key : string
      Map : SplatMap.Map }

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

let collect (zone: Zone.Zone) : Requirements =
    let targets = ResizeArray<RequiredPaint>()
    let pairs = HashSet<struct (string * string)>()
    let addSlice (key: string) (slice: ResolvedEntry array) : bool =
        let mutable used = false
        for entry in slice do
            if entry.PaintKey = key then
                used <- true
                if entry.LayeredKey <> "" then
                    pairs.Add(struct (entry.LayeredKey, entry.PaintKey)) |> ignore
        used
    zone.Props.IteriAlive (fun index generation prop ->
        match prop.State.Paint with
        | Some (SplatMap.Painted map) ->
            let key = PaintTarget.targetKey zone.Instance (PaintTarget.PropScope (Entity.propRef index generation))
            if EnvironmentAsset.isResident prop.Renderer.Asset && addSlice key prop.Renderer.Slice then
                targets.Add { Key = key; Map = map }
        | _ -> ())
    for li in 0 .. zone.LayerCount - 1 do
        let layer = zone.Layers.[li]
        if layer.State = Active && layer.Settings.Visible && layer.Settings.PartPaints.Length > 0 then
            let index = buildPartIndex layer.Parts
            for entry in layer.Settings.PartPaints do
                match entry.Paint with
                | Some (SplatMap.Painted map) ->
                    match index.TryGetValue(partKey entry.Name entry.SubmeshIndex entry.SubmeshCount) with
                    | true, found when found.Count = 1 ->
                        let part = layer.Parts.Get found.First
                        if EnvironmentAsset.isResident part.Renderer.Asset then
                            let key = PaintTarget.targetKey zone.Instance (PaintTarget.PartScope (layer.Id, entry.Name, entry.SubmeshIndex, entry.SubmeshCount))
                            if addSlice key part.Renderer.Slice then
                                targets.Add { Key = key; Map = map }
                    | _ -> ()
                | _ -> ()
    { Targets = targets.ToArray()
      Pairs = sortPairs pairs }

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

let private mixHash (acc: uint64) (value: uint64) : uint64 =
    (acc ^^^ value) * 1099511628211UL

let private mixRef (acc: uint64) (value: obj) : uint64 =
    if isNull value then mixHash acc 0UL
    else mixHash acc (uint64 (uint32 (RuntimeHelpers.GetHashCode value)))

let private mixString (acc: uint64) (value: string) : uint64 =
    mixHash acc (uint64 (uint32 (String.GetHashCode value)))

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
            match prop.State.Paint with
            | Some (SplatMap.Painted map) ->
                h <- mixHash h 1UL
                h <- mixRef h map
            | Some (SplatMap.Damaged _) -> h <- mixHash h 2UL
            | None -> h <- mixHash h 0UL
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
        if layer.Settings.PartPaints.Length > 0 then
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
        if requirementCaches.TryGetValue(zone, &existing) then existing
        else
            let created =
                { Fingerprint = 0UL
                  Valid = false
                  Requirements = { Targets = Array.empty; Pairs = Array.empty } }
            requirementCaches.Add(zone, created)
            created
    let value = fingerprint zone
    if cache.Valid && cache.Fingerprint = value then cache.Requirements
    else
        let requirements = collect zone
        cache.Fingerprint <- value
        cache.Requirements <- requirements
        cache.Valid <- true
        requirements
