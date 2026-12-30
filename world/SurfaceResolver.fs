module SurfaceResolver

// Resolves authored surface assignments into per-submesh runtime entries (spec 123). Resolution
// runs when a placement attaches or its relevant authored value changes; the batch and the draw
// paths consume the resolved slice only. A window fade applies to Blend submeshes only; invalid
// bounds select the window technique with the enabled flag clear.

open System
open System.Numerics
open Entity
open EnvironmentAsset
open EnvironmentRender
open Surface

// ── resolution ──

let private entryFor (assignments: Surface.Assignments) (bounds: Gltf.Bounds) (sub: LoadedSubmesh) : ResolvedEntry =
    let composition = Surface.resolve assignments sub.MaterialIndex
    let effective =
        match composition.Surface, sub.Material.AlphaMode with
        | WindowFade _, Gltf.Blend -> composition
        | WindowFade _, _ -> { composition with Surface = Imported }
        | Imported, _ -> composition
    let technique = Surface.staticTechnique effective
    match effective.Surface with
    | WindowFade (_, inside) when Gltf.boundsValid bounds ->
        { Technique = technique
          InstanceData =
            { Data0 = Vector4(bounds.Min, 1.0f)
              Data1 = Vector4(bounds.Max, 0.0f)
              Data2 = Vector4(inside, 0.0f) } }
    | _ -> { Surface.emptyResolved with Technique = technique }

/// Resolve the submesh slice `[submeshIndex .. submeshIndex + submeshCount - 1]`.
let resolveSlice (assignments: Surface.Assignments) (bounds: Gltf.Bounds) (subs: LoadedSubmesh array) (submeshIndex: int) (submeshCount: int) : ResolvedEntry array =
    if submeshCount <= 0 then Array.empty
    elif not (Surface.hasAssignments assignments) then Array.empty
    else
    let entries = Array.zeroCreate<ResolvedEntry> submeshCount
    let last = submeshIndex + submeshCount - 1
    for i in submeshIndex .. last do
        if i >= 0 && i < subs.Length then
            entries.[i - submeshIndex] <- entryFor assignments bounds subs.[i]
    entries

/// Assignments from a prebuilt layer lookup (missing or ambiguous entries inherit the imported default).
let partAssignmentsWith (lookup: EnvironmentLayer.PartLookup) (name: string) (submeshIndex: int) (submeshCount: int) : Surface.Assignments =
    EnvironmentLayer.assignmentsAt lookup name submeshIndex submeshCount

/// Assignments for one layer part without building a lookup (editor selection).
let partAssignments (layer: EnvironmentLayer) (name: string) (submeshIndex: int) (submeshCount: int) : Surface.Assignments =
    match EnvironmentLayer.partResolutionIn layer.Parts name submeshIndex submeshCount with
    | EnvironmentLayer.Unique ->
        let found = Surface.findPart layer.Settings.PartSurfaces name submeshIndex submeshCount
        match found with
        | ValueSome part -> part.Assignments
        | ValueNone -> Surface.emptyAssignments
    | EnvironmentLayer.Missing | EnvironmentLayer.Ambiguous -> Surface.emptyAssignments

/// Resolve a standalone prop's slice.
let propSlice (state: PropState) (r: EnvironmentRender) : ResolvedEntry array =
    if not (Surface.hasAssignments state.Surfaces) then Array.empty
    else resolveSlice state.Surfaces r.Bounds (EnvironmentAsset.submeshes r.Asset) r.SubmeshIndex r.SubmeshCount

/// Resolve an environment part's slice using a prebuilt layer lookup.
let partSliceWith (lookup: EnvironmentLayer.PartLookup) (state: PropState) (r: EnvironmentRender) : ResolvedEntry array =
    let assignments = partAssignmentsWith lookup state.Base.Name state.SubmeshIndex state.SubmeshCount
    if not (Surface.hasAssignments assignments) then Array.empty
    else resolveSlice assignments r.Bounds (EnvironmentAsset.submeshes r.Asset) r.SubmeshIndex r.SubmeshCount

/// Resolve an environment part's slice from its layer's part surfaces (one-off lookup).
let partSlice (layer: EnvironmentLayer) (state: PropState) (r: EnvironmentRender) : ResolvedEntry array =
    let assignments = partAssignments layer state.Base.Name state.SubmeshIndex state.SubmeshCount
    if not (Surface.hasAssignments assignments) then Array.empty
    else resolveSlice assignments r.Bounds (EnvironmentAsset.submeshes r.Asset) r.SubmeshIndex r.SubmeshCount

// ── eligibility ──

/// The composition actually rendered for one scope: a fade is omitted when the scope has no
/// blended glass submesh. The authored composition is left for the editor to display separately.
let effectiveComposition (scope: int option) (r: EnvironmentRender) (composition: Surface.Composition) : Surface.Composition =
    let subs = EnvironmentAsset.submeshes r.Asset
    let blended =
        match scope with
        | None -> EnvironmentLayer.rangeHasBlended subs r.SubmeshIndex r.SubmeshCount None
        | Some materialIndex ->
            EnvironmentLayer.rangeHasMaterial subs r.SubmeshIndex r.SubmeshCount materialIndex
            && EnvironmentLayer.rangeHasBlended subs r.SubmeshIndex r.SubmeshCount (Some materialIndex)
    if blended then composition else
    match composition.Surface with
    | Surface.WindowFade _ -> { composition with Surface = Surface.Imported }
    | Surface.Imported -> composition

let private hasFade (composition: Surface.Composition) : bool =
    (Surface.windowInside composition).IsSome

let private scopeHasFade (assignments: Surface.Assignments) (scope: int option) : bool =
    let composition =
        match scope with
        | None -> assignments.Whole
        | Some materialIndex ->
            let slot = Surface.findSlot assignments materialIndex
            match slot with
            | ValueSome slot -> Some slot.Value
            | ValueNone -> None
    match composition with
    | Some composition -> hasFade composition
    | None -> false

/// Whether a fade newly introduced by the edit has an eligible blended submesh in the target's range.
/// A fade already present in the previous assignment is retained even when its target is currently
/// missing, so an unresolved slot cannot block unrelated edits or its own removal.
let validateEligibility (r: EnvironmentRender) (previous: Surface.Assignments) (assignments: Surface.Assignments) : Result<unit, string> =
    let subs = EnvironmentAsset.submeshes r.Asset
    let hasBlend (materialIndex: int option) = EnvironmentLayer.rangeHasBlended subs r.SubmeshIndex r.SubmeshCount materialIndex
    match assignments.Whole with
    | Some composition when hasFade composition && not (scopeHasFade previous None) && not (hasBlend None) ->
        Error (Surface.issueLabel ValueNone composition.Surface "window fade target has no blended glass submesh")
    | _ ->
        let mutable failure = None
        let mutable i = 0
        while failure.IsNone && i < assignments.Slots.Length do
            let slot = assignments.Slots.[i]
            let inside = Surface.windowInside slot.Value
            match inside with
            | ValueSome _ when not (scopeHasFade previous (Some slot.MaterialIndex)) && not (hasBlend (Some slot.MaterialIndex)) ->
                failure <- Some (Surface.issueLabel (ValueSome slot.MaterialIndex) slot.Value.Surface "window fade target has no blended glass submesh")
            | _ -> ()
            i <- i + 1
        match failure with
        | Some reason -> Error reason
        | None -> Ok ()

/// The resolved entry for one submesh index of a renderer; defaults when the slice is absent.
let entryAt (r: EnvironmentRender) (submeshIndex: int) : ResolvedEntry =
    let offset = submeshIndex - r.SubmeshIndex
    if offset >= 0 && offset < r.Slice.Length then r.Slice.[offset]
    else Surface.emptyResolved
