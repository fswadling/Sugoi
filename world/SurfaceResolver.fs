module SurfaceResolver

// Resolves authored shader assignments into per-submesh runtime entries (spec 123; shader library
// spec 124). Resolution runs when a placement attaches or its relevant authored value/library
// changes; the batch and draw paths consume the resolved slice only. A window fade applies to Blend
// submeshes only; an unresolved selection renders the engine-owned diagnostic technique.

open System
open System.Numerics
open Entity
open EnvironmentAsset
open EnvironmentRender
open SlotMap
open Surface

let private baseTechnique (lighting: Surface.Lighting) : Surface.Technique =
    match lighting with
    | Surface.Pbr -> Surface.StaticPbr
    | Surface.Cel -> Surface.StaticCel

let private textureTechnique (lighting: Surface.Lighting) : Surface.Technique =
    match lighting with
    | Surface.Pbr -> Surface.StaticTexturePbr
    | Surface.Cel -> Surface.StaticTextureCel

/// Layered definitions carrying any active roughness/metallic binding or a grass effect must
/// stay on the layered technique even before a paint map exists (empty paint key/shared zero
/// sampler).
let hasActiveParameterBinding (composition: Surface.Composition) : bool =
    match composition.Lighting, composition.Surface with
    | Surface.Pbr, Surface.Layered layered -> layered.Roughness.IsSome || layered.Metallic.IsSome || layered.Grass.IsSome
    | Surface.Cel, Surface.Layered layered -> layered.Grass.IsSome
    | _ -> false

let private layeredEntry (resolved: ShaderLibrary.ResolvedShader) (bounds: Gltf.Bounds) (sub: LoadedSubmesh) (paint: SplatMap.Paint option) (paintKey: string) : ResolvedEntry =
    let composition = resolved.Effective
    match composition.Surface, sub.Material.AlphaMode with
    | Surface.Layered layered, Gltf.Opaque ->
        let layeredKey = resolved.Definition.Name
        match paint with
        | Some (SplatMap.Damaged _) ->
            { Surface.emptyResolved with Technique = Surface.StaticDiagnostic; LayeredKey = layeredKey }
        | Some (SplatMap.Painted map) ->
            { Surface.emptyResolved with
                Technique = Surface.staticTechnique composition
                LayeredKey = layeredKey
                PaintKey = paintKey
                InstanceData = { Surface.emptyInstanceData with Data0 = Vector4(map.OriginX, map.OriginZ, map.ExtentX, map.ExtentZ) } }
        | None ->
            if hasActiveParameterBinding composition then
                { Surface.emptyResolved with
                    Technique = Surface.staticTechnique composition
                    LayeredKey = layeredKey }
            else
            match layered.Base with
            | Surface.ImportedBase ->
                { Surface.emptyResolved with Technique = baseTechnique composition.Lighting; LayeredKey = layeredKey }
            | Surface.ProjectBase texture ->
                { Surface.emptyResolved with
                    Technique = textureTechnique composition.Lighting
                    LayeredKey = layeredKey
                    Resource = texture.Resource
                    InstanceData = { Surface.emptyInstanceData with Data0 = Vector4(texture.TileMetres, 0.0f, 0.0f, 0.0f) } }
    | Surface.Layered _, _ -> { Surface.emptyResolved with Technique = Surface.StaticDiagnostic }
    | _ ->
        match composition.Surface, sub.Material.AlphaMode with
        | Surface.Texture (resource, tileMetres), Gltf.Opaque ->
            { Surface.emptyResolved with
                Technique = textureTechnique composition.Lighting
                Resource = resource
                InstanceData = { Surface.emptyInstanceData with Data0 = Vector4(tileMetres, 0.0f, 0.0f, 0.0f) } }
        | Surface.Texture _, _ -> { Surface.emptyResolved with Technique = Surface.StaticDiagnostic }
        | Surface.WindowFade (_, inside), alpha ->
            let effective = match alpha with Gltf.Blend -> composition | _ -> { composition with Surface = Imported }
            let technique = Surface.staticTechnique effective
            match alpha with
            | Gltf.Blend when Gltf.boundsValid bounds ->
                { Surface.emptyResolved with
                    Technique = technique
                    InstanceData =
                        { Data0 = Vector4(bounds.Min, 1.0f)
                          Data1 = Vector4(bounds.Max, 0.0f)
                          Data2 = Vector4(inside, 0.0f) } }
            | _ -> { Surface.emptyResolved with Technique = technique }
        | Surface.Imported, _ ->
            { Surface.emptyResolved with Technique = baseTechnique composition.Lighting }
        | Surface.Layered _, _ ->
            { Surface.emptyResolved with Technique = Surface.StaticDiagnostic }

let private entryFor (resolved: Result<ShaderLibrary.ResolvedShader, string>) (bounds: Gltf.Bounds) (sub: LoadedSubmesh) : ResolvedEntry =
    match resolved with
    | Error _ -> { Surface.emptyResolved with Technique = Surface.StaticDiagnostic }
    | Ok resolved -> layeredEntry resolved bounds sub None ""

let private resolveSliceWith
    (library: ShaderLibrary.ShaderLibrary)
    (parent: Surface.ShaderAssignment option)
    (part: Surface.ShaderAssignment option)
    (assignments: Surface.Assignments)
    (bounds: Gltf.Bounds)
    (subs: LoadedSubmesh array)
    (submeshIndex: int)
    (submeshCount: int)
    (paint: SplatMap.Paint option)
    (paintKey: string) : ResolvedEntry array =
    if submeshCount <= 0 then Array.empty
    elif not (Surface.hasAssignments assignments) && parent.IsNone then Array.empty
    else
    let entries = Array.zeroCreate<ResolvedEntry> submeshCount
    let last = submeshIndex + submeshCount - 1
    for i in submeshIndex .. last do
        if i >= 0 && i < subs.Length then
            let sub = subs.[i]
            let slot =
                match Surface.findSlot assignments sub.MaterialIndex with
                | ValueSome slot -> Some slot.Assignment
                | ValueNone -> None
            let resolved =
                match parent with
                | Some _ -> ShaderLibrary.resolveSlot library parent.Value part slot
                | None -> ShaderLibrary.resolvePropSlot library part slot
            entries.[i - submeshIndex] <-
                match resolved with
                | Error _ -> { Surface.emptyResolved with Technique = Surface.StaticDiagnostic }
                | Ok resolved -> layeredEntry resolved bounds sub paint paintKey
    entries

let private resolvePropSliceWithPaint (library: ShaderLibrary.ShaderLibrary) (assignments: Surface.Assignments) (bounds: Gltf.Bounds) (subs: LoadedSubmesh array) (submeshIndex: int) (submeshCount: int) (paint: SplatMap.Paint option) (paintKey: string) : ResolvedEntry array =
    resolveSliceWith library None assignments.Whole assignments bounds subs submeshIndex submeshCount paint paintKey

/// Resolve the submesh slice `[submeshIndex .. submeshIndex + submeshCount - 1]` for a standalone prop.
let resolvePropSlice (library: ShaderLibrary.ShaderLibrary) (assignments: Surface.Assignments) (bounds: Gltf.Bounds) (subs: LoadedSubmesh array) (submeshIndex: int) (submeshCount: int) : ResolvedEntry array =
    resolvePropSliceWithPaint library assignments bounds subs submeshIndex submeshCount None ""

let private resolvePartSliceWithPaint (library: ShaderLibrary.ShaderLibrary) (layerShader: Surface.ShaderAssignment) (partAssignment: Surface.ShaderAssignment option) (assignments: Surface.Assignments) (bounds: Gltf.Bounds) (subs: LoadedSubmesh array) (submeshIndex: int) (submeshCount: int) (paint: SplatMap.Paint option) (paintKey: string) : ResolvedEntry array =
    resolveSliceWith library (Some layerShader) partAssignment assignments bounds subs submeshIndex submeshCount paint paintKey

/// Resolve the submesh slice for an environment part under its layer selection.
let resolvePartSlice (library: ShaderLibrary.ShaderLibrary) (layerShader: Surface.ShaderAssignment) (partAssignment: Surface.ShaderAssignment option) (assignments: Surface.Assignments) (bounds: Gltf.Bounds) (subs: LoadedSubmesh array) (submeshIndex: int) (submeshCount: int) : ResolvedEntry array =
    resolvePartSliceWithPaint library layerShader partAssignment assignments bounds subs submeshIndex submeshCount None ""

/// Keep the previous name for callers that resolve an explicit slice.
let resolveSlice (library: ShaderLibrary.ShaderLibrary) (layerShader: Surface.ShaderAssignment) (partAssignment: Surface.ShaderAssignment option) (assignments: Surface.Assignments) (bounds: Gltf.Bounds) (subs: LoadedSubmesh array) (submeshIndex: int) (submeshCount: int) : ResolvedEntry array =
    resolvePartSlice library layerShader partAssignment assignments bounds subs submeshIndex submeshCount

/// Assignments from a prebuilt layer lookup (missing or ambiguous entries inherit the layer).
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

/// Stored paint resolves only for a unique live part identity, matching surface assignments.
/// Ambiguous/missing parts keep their local state (normally unpainted) without consuming the
/// stored entry, which remains available for recovery through the layer Inspector.
let private resolvedPartPaint (layer: EnvironmentLayer) (resolution: EnvironmentLayer.PartResolution) (state: PropState) : SplatMap.Paint option =
    match resolution with
    | EnvironmentLayer.Unique ->
        match EnvironmentLayer.findPartPaint layer.Settings.PartPaints state.Base.Name state.SubmeshIndex state.SubmeshCount with
        | ValueSome entry -> entry.Paint
        | ValueNone -> state.Paint
    | EnvironmentLayer.Missing | EnvironmentLayer.Ambiguous -> state.Paint

let private submeshesIfResident (r: EnvironmentRender) : LoadedSubmesh array voption =
    if isNull (box r.Asset) || not (EnvironmentAsset.isResident r.Asset) then ValueNone
    else ValueSome (EnvironmentAsset.submeshes r.Asset)

/// Resolve a standalone prop's slice.
let propSlice (library: ShaderLibrary.ShaderLibrary) (state: PropState) (r: EnvironmentRender) : ResolvedEntry array =
    match submeshesIfResident r with
    | ValueNone -> Array.empty
    | ValueSome subs -> resolvePropSliceWithPaint library state.Surfaces r.Bounds subs r.SubmeshIndex r.SubmeshCount state.Paint ""

let propSliceWithKey (library: ShaderLibrary.ShaderLibrary) (state: PropState) (r: EnvironmentRender) (paintKey: string) : ResolvedEntry array =
    match submeshesIfResident r with
    | ValueNone -> Array.empty
    | ValueSome subs -> resolvePropSliceWithPaint library state.Surfaces r.Bounds subs r.SubmeshIndex r.SubmeshCount state.Paint paintKey

/// Resolve an environment part's slice using a prebuilt layer lookup.
let partSliceWith (library: ShaderLibrary.ShaderLibrary) (layer: EnvironmentLayer) (lookup: EnvironmentLayer.PartLookup) (state: PropState) (r: EnvironmentRender) : ResolvedEntry array =
    match submeshesIfResident r with
    | ValueNone -> Array.empty
    | ValueSome subs ->
        let assignments = partAssignmentsWith lookup state.Base.Name state.SubmeshIndex state.SubmeshCount
        let resolution = EnvironmentLayer.partResolution lookup.Parts state.Base.Name state.SubmeshIndex state.SubmeshCount
        let paint = resolvedPartPaint layer resolution state
        resolvePartSliceWithPaint library layer.Settings.Shader assignments.Whole assignments r.Bounds subs r.SubmeshIndex r.SubmeshCount paint ""

let partSliceWithKey (library: ShaderLibrary.ShaderLibrary) (layer: EnvironmentLayer) (lookup: EnvironmentLayer.PartLookup) (state: PropState) (r: EnvironmentRender) (paintKey: string) : ResolvedEntry array =
    match submeshesIfResident r with
    | ValueNone -> Array.empty
    | ValueSome subs ->
        let assignments = partAssignmentsWith lookup state.Base.Name state.SubmeshIndex state.SubmeshCount
        let resolution = EnvironmentLayer.partResolution lookup.Parts state.Base.Name state.SubmeshIndex state.SubmeshCount
        let paint = resolvedPartPaint layer resolution state
        resolvePartSliceWithPaint library layer.Settings.Shader assignments.Whole assignments r.Bounds subs r.SubmeshIndex r.SubmeshCount paint paintKey

/// Resolve an environment part's slice with explicit preview assignments, keeping its paint key.
let partSlicePreviewWithKey (library: ShaderLibrary.ShaderLibrary) (layer: EnvironmentLayer) (state: PropState) (r: EnvironmentRender) (assignments: Surface.Assignments) (paintKey: string) : ResolvedEntry array =
    match submeshesIfResident r with
    | ValueNone -> Array.empty
    | ValueSome subs ->
        let resolution = EnvironmentLayer.partResolutionIn layer.Parts state.Base.Name state.SubmeshIndex state.SubmeshCount
        let paint = resolvedPartPaint layer resolution state
        resolvePartSliceWithPaint library layer.Settings.Shader assignments.Whole assignments r.Bounds subs r.SubmeshIndex r.SubmeshCount paint paintKey

/// Resolve an environment part's slice from its layer's part surfaces (one-off lookup).
let partSlice (library: ShaderLibrary.ShaderLibrary) (layer: EnvironmentLayer) (state: PropState) (r: EnvironmentRender) : ResolvedEntry array =
    match submeshesIfResident r with
    | ValueNone -> Array.empty
    | ValueSome subs ->
        let assignments = partAssignments layer state.Base.Name state.SubmeshIndex state.SubmeshCount
        let resolution = EnvironmentLayer.partResolutionIn layer.Parts state.Base.Name state.SubmeshIndex state.SubmeshCount
        let paint = resolvedPartPaint layer resolution state
        resolvePartSliceWithPaint library layer.Settings.Shader assignments.Whole assignments r.Bounds subs r.SubmeshIndex r.SubmeshCount paint ""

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
    | Surface.Imported | Surface.Texture _ | Surface.Layered _ -> composition

let private hasEffectiveFade (library: ShaderLibrary.ShaderLibrary) (parent: Surface.ShaderAssignment option) (whole: Surface.ShaderAssignment option) (slot: Surface.ShaderAssignment option) : bool =
    let resolved =
        match parent with
        | Some _ -> ShaderLibrary.resolveChain library [ slot; whole; parent ]
        | None -> ShaderLibrary.resolveChain library [ slot; whole ]
    match resolved with
    | Ok resolved -> (Surface.windowInside resolved.Effective).IsSome
    | Error _ -> false

let private hasEffectiveTexture (library: ShaderLibrary.ShaderLibrary) (parent: Surface.ShaderAssignment option) (whole: Surface.ShaderAssignment option) (slot: Surface.ShaderAssignment option) : bool =
    let resolved =
        match parent with
        | Some _ -> ShaderLibrary.resolveChain library [ slot; whole; parent ]
        | None -> ShaderLibrary.resolveChain library [ slot; whole ]
    match resolved with
    | Ok resolved -> Surface.isTextureEligible resolved.Effective
    | Error _ -> false

let private scopeAssignment (assignments: Surface.Assignments) (scope: int option) : Surface.ShaderAssignment option =
    match scope with
    | None -> assignments.Whole
    | Some materialIndex ->
        match Surface.findSlot assignments materialIndex with
        | ValueSome slot -> Some slot.Assignment
        | ValueNone -> None

let private slotSelectsOwn (assignments: Surface.Assignments) (materialIndex: int) : bool =
    match Surface.findSlot assignments materialIndex with
    | ValueSome slot -> slot.Assignment.Shader.IsSome
    | ValueNone -> false

/// Count the submeshes in the range that inherit the parent's shader selection (a material slot
/// selecting its own definition is independent and excluded) and how many of them are blended.
let private inheritingCounts (subs: LoadedSubmesh array) (start: int) (count: int) (assignments: Surface.Assignments) : struct (int * int) =
    let mutable covered = 0
    let mutable blended = 0
    let last = min (subs.Length - 1) (start + count - 1)
    let mutable i = max 0 start
    while i <= last do
        let sub = subs.[i]
        if not (slotSelectsOwn assignments sub.MaterialIndex) then
            covered <- covered + 1
            if sub.Material.AlphaMode = Gltf.Blend then blended <- blended + 1
        i <- i + 1
    struct (covered, blended)

/// A mixed scope is eligible when at least one inheriting submesh is blended; an entirely
/// independent scope (nothing inheriting) is allowed and an entirely opaque inheriting scope is not.
let private inheritingScopeEligible (covered: int) (blended: int) : bool =
    blended > 0 || covered = 0

let private independentSlotShaders (assignments: Surface.Assignments) : Map<int, string> =
    assignments.Slots
    |> Array.choose (fun slot ->
        match slot.Assignment.Shader with
        | Some name -> Some (slot.MaterialIndex, ShaderLibrary.trimName name)
        | None -> None)
    |> Map.ofArray

let private inheritingNonOpaqueCount (subs: LoadedSubmesh array) (start: int) (count: int) (assignments: Surface.Assignments) : struct (int * int) =
    let mutable covered = 0
    let mutable nonOpaque = 0
    let last = min (subs.Length - 1) (start + count - 1)
    let mutable i = max 0 start
    while i <= last do
        let sub = subs.[i]
        if not (slotSelectsOwn assignments sub.MaterialIndex) then
            covered <- covered + 1
            if sub.Material.AlphaMode <> Gltf.Opaque then nonOpaque <- nonOpaque + 1
        i <- i + 1
    struct (covered, nonOpaque)

let private slotNonOpaqueCount (subs: LoadedSubmesh array) (start: int) (count: int) (materialIndex: int) : struct (int * int) =
    let mutable present = 0
    let mutable nonOpaque = 0
    let last = min (subs.Length - 1) (start + count - 1)
    let mutable i = max 0 start
    while i <= last do
        let sub = subs.[i]
        if sub.MaterialIndex = materialIndex then
            present <- present + 1
            if sub.Material.AlphaMode <> Gltf.Opaque then nonOpaque <- nonOpaque + 1
        i <- i + 1
    struct (present, nonOpaque)

/// Validate one explicit whole target (window fade or texture surface).
let private validateWholeFadeTarget (library: ShaderLibrary.ShaderLibrary) (parent: Surface.ShaderAssignment option) (subs: LoadedSubmesh array) (start: int) (count: int) (assignments: Surface.Assignments) : Result<unit, string> =
    match assignments.Whole with
    | Some assignment when assignment.Shader.IsSome ->
        match ShaderLibrary.resolveChain library [ Some assignment; parent ] with
        | Ok resolved when (Surface.windowInside resolved.Effective).IsSome ->
            let struct (covered, blended) = inheritingCounts subs start count assignments
            if inheritingScopeEligible covered blended then Ok ()
            else Error (Surface.assignmentIssueLabel ValueNone assignment "window fade target has no blended glass submesh")
        | Ok resolved when Surface.isTextureEligible resolved.Effective ->
            let struct (covered, nonOpaque) = inheritingNonOpaqueCount subs start count assignments
            if covered = 0 || nonOpaque = 0 then Ok ()
            else Error (Surface.assignmentIssueLabel ValueNone assignment "texture surface target must be opaque static geometry")
        | _ -> Ok ()
    | _ -> Ok ()

/// Validate one explicit slot fade target. A parameter-only override inherits the parent scope and is
/// not its own fade target; an unavailable material slot defers until its geometry exists.
let private validateSlotFadeTarget (library: ShaderLibrary.ShaderLibrary) (parent: Surface.ShaderAssignment option) (subs: LoadedSubmesh array) (start: int) (count: int) (assignments: Surface.Assignments) (materialIndex: int) : Result<unit, string> =
    match Surface.findSlot assignments materialIndex with
    | ValueSome slot when slot.Assignment.Shader.IsSome ->
        match ShaderLibrary.resolveChain library [ Some slot.Assignment; assignments.Whole; parent ] with
        | Ok resolved when (Surface.windowInside resolved.Effective).IsSome ->
            if not (EnvironmentLayer.rangeHasMaterial subs start count materialIndex) then Ok ()
            elif EnvironmentLayer.rangeHasBlended subs start count (Some materialIndex) then Ok ()
            else Error (Surface.assignmentIssueLabel (ValueSome materialIndex) slot.Assignment "window fade target has no blended glass submesh")
        | Ok resolved when Surface.isTextureEligible resolved.Effective ->
            let struct (present, nonOpaque) = slotNonOpaqueCount subs start count materialIndex
            if present = 0 || nonOpaque = 0 then Ok ()
            else Error (Surface.assignmentIssueLabel (ValueSome materialIndex) slot.Assignment "texture surface target must be opaque static geometry")
        | _ -> Ok ()
    | _ -> Ok ()

/// Whether a fade newly introduced or made explicit by the edit has an eligible blended submesh.
/// Existing independent fades are retained even when their target is unresolved, so unrelated edits
/// and removal are not blocked; parent scopes are rechecked when child shader ownership changes.
let validateEligibility (library: ShaderLibrary.ShaderLibrary) (parent: Surface.ShaderAssignment option) (r: EnvironmentRender) (previous: Surface.Assignments) (assignments: Surface.Assignments) : Result<unit, string> =
    match submeshesIfResident r with
    | ValueNone -> Ok ()
    | ValueSome subs ->
    let wholeNow = hasEffectiveFade library parent assignments.Whole None || hasEffectiveTexture library parent assignments.Whole None
    let wholeBefore = hasEffectiveFade library parent previous.Whole None || hasEffectiveTexture library parent previous.Whole None
    let wholeIndependent = assignments.Whole |> Option.exists (fun assignment -> assignment.Shader.IsSome)
    let previousWholeIndependent = previous.Whole |> Option.exists (fun assignment -> assignment.Shader.IsSome)
    let childOwnershipChanged = independentSlotShaders assignments <> independentSlotShaders previous
    let wholeDefinitionChanged =
        match assignments.Whole, previous.Whole with
        | Some now, Some before -> now.Shader <> before.Shader
        | _ -> false
    let wholeNeedsCheck =
        wholeNow && (
            not wholeBefore
            || (wholeIndependent && not previousWholeIndependent)
            || (wholeIndependent && childOwnershipChanged)
            || (wholeIndependent && wholeDefinitionChanged))
    let wholeFailure =
        if wholeNeedsCheck then validateWholeFadeTarget library parent subs r.SubmeshIndex r.SubmeshCount assignments
        else Ok ()
    match wholeFailure with
    | Error reason -> Error reason
    | Ok () ->
    let mutable failure = None
    let mutable i = 0
    while failure.IsNone && i < assignments.Slots.Length do
        let slot = assignments.Slots.[i]
        let previousSlot = scopeAssignment previous (Some slot.MaterialIndex)
        let previousShader = previousSlot |> Option.bind (fun assignment -> assignment.Shader)
        if slot.Assignment.Shader.IsSome && slot.Assignment.Shader <> previousShader then
            match validateSlotFadeTarget library parent subs r.SubmeshIndex r.SubmeshCount assignments slot.MaterialIndex with
            | Error reason -> failure <- Some reason
            | Ok () -> ()
        i <- i + 1
    match failure with
    | Some reason -> Error reason
    | None -> Ok ()

/// Validate a local assignment edit: structure, references/overrides against the current library and
/// inheritance chain, then fade eligibility on the target. `requireSelection` enforces a mandatory
/// whole selection for standalone props.
let validateAssignmentsFor (library: ShaderLibrary.ShaderLibrary) (parent: Surface.ShaderAssignment option) (requireSelection: bool) (r: EnvironmentRender) (previous: Surface.Assignments) (assignments: Surface.Assignments) : Result<unit, string> =
    match Surface.validateAssignments assignments with
    | Error reason -> Error reason
    | Ok () ->
    let wholeResult =
        match assignments.Whole with
        | None when requireSelection -> Error (Surface.assignmentIssueLabel ValueNone Surface.emptyShaderAssignment "no shader definition selected")
        | None -> Ok ()
        | Some assignment ->
            if requireSelection && assignment.Shader.IsNone then
                Error (Surface.assignmentIssueLabel ValueNone assignment "no shader definition selected")
            else
                match ShaderLibrary.resolveChain library [ Some assignment; parent ] with
                | Ok _ -> Ok ()
                | Error reason -> Error (Surface.assignmentIssueLabel ValueNone assignment reason)
    match wholeResult with
    | Error reason -> Error reason
    | Ok () ->
    let mutable failure = None
    let mutable i = 0
    while failure.IsNone && i < assignments.Slots.Length do
        let slot = assignments.Slots.[i]
        if Surface.hasAssignment slot.Assignment then
            match ShaderLibrary.resolveChain library [ Some slot.Assignment; assignments.Whole; parent ] with
            | Ok _ -> ()
            | Error reason -> failure <- Some (Surface.assignmentIssueLabel (ValueSome slot.MaterialIndex) slot.Assignment reason)
        i <- i + 1
    match failure with
    | Some reason -> Error reason
    | None -> validateEligibility library parent r previous assignments

/// Flip the effective inside direction on the scopes present (and, for a part, the inherited whole
/// scope when it has no explicit selection yet), creating or updating local overrides only.
let flipAssignments (library: ShaderLibrary.ShaderLibrary) (parent: Surface.ShaderAssignment option) (wholeRequired: bool) (assignments: Surface.Assignments) : Surface.Assignments =
    let flipFor (assignment: Surface.ShaderAssignment) (chain: Surface.ShaderAssignment option list) : Surface.ShaderAssignment =
        match ShaderLibrary.resolveChain library chain with
        | Ok resolved ->
            match Surface.windowInside resolved.Effective with
            | ValueSome inside -> { assignment with Overrides = { Inside = Some -inside } }
            | ValueNone -> assignment
        | Error _ -> assignment
    let whole =
        match assignments.Whole with
        | Some assignment ->
            let flipped = flipFor assignment [ Some assignment; parent ]
            if flipped = assignment then None else Some flipped
        | None when not wholeRequired ->
            let baseAssignment = Surface.emptyShaderAssignment
            let flipped = flipFor baseAssignment [ None; parent ]
            if flipped = baseAssignment then None else Some flipped
        | None -> None
    let slots =
        assignments.Slots
        |> Array.map (fun slot ->
            let flipped = flipFor slot.Assignment [ Some slot.Assignment; assignments.Whole; parent ]
            { slot with Assignment = flipped })
    { Whole = whole; Slots = slots }

let private validateTargetRange (library: ShaderLibrary.ShaderLibrary) (parent: Surface.ShaderAssignment option) (requireSelection: bool) (subs: LoadedSubmesh array) (start: int) (count: int) (assignments: Surface.Assignments) : Result<unit, string> =
    let wholeResult =
        match assignments.Whole with
        | None when requireSelection -> Error (Surface.assignmentIssueLabel ValueNone Surface.emptyShaderAssignment "no shader definition selected")
        | None -> Ok ()
        | Some assignment when requireSelection && assignment.Shader.IsNone -> Error (Surface.assignmentIssueLabel ValueNone assignment "no shader definition selected")
        | Some _ -> validateWholeFadeTarget library parent subs start count assignments
    match wholeResult with
    | Error reason -> Error reason
    | Ok () ->
    let mutable failure = None
    let mutable i = 0
    while failure.IsNone && i < assignments.Slots.Length do
        let slot = assignments.Slots.[i]
        if slot.Assignment.Shader.IsSome then
            match validateSlotFadeTarget library parent subs start count assignments slot.MaterialIndex with
            | Ok () -> ()
            | Error reason -> failure <- Some reason
        i <- i + 1
    match failure with
    | Some reason -> Error reason
    | None -> Ok ()

/// Check that every explicit fade scope on a known target has a blended submesh; unavailable
/// geometry and missing material slots defer to when their layout loads.
let validateTargetEligibility (library: ShaderLibrary.ShaderLibrary) (parent: Surface.ShaderAssignment option) (requireSelection: bool) (r: EnvironmentRender) (assignments: Surface.Assignments) : Result<unit, string> =
    match submeshesIfResident r with
    | ValueNone -> Ok ()
    | ValueSome subs -> validateTargetRange library parent requireSelection subs r.SubmeshIndex r.SubmeshCount assignments

/// Check a known target range directly from its submeshes (registered-scenario templates).
let validateTargetEligibilityForRange (library: ShaderLibrary.ShaderLibrary) (parent: Surface.ShaderAssignment option) (requireSelection: bool) (subs: LoadedSubmesh array) (start: int) (count: int) (assignments: Surface.Assignments) : Result<unit, string> =
    validateTargetRange library parent requireSelection subs start count assignments

/// Scope-specific target checks used when only one child/parent scope was affected by a change.
let validateWholeTargetEligibility (library: ShaderLibrary.ShaderLibrary) (parent: Surface.ShaderAssignment option) (r: EnvironmentRender) (assignments: Surface.Assignments) : Result<unit, string> =
    match submeshesIfResident r with
    | ValueNone -> Ok ()
    | ValueSome subs -> validateWholeFadeTarget library parent subs r.SubmeshIndex r.SubmeshCount assignments

let validateSlotTargetEligibility (library: ShaderLibrary.ShaderLibrary) (parent: Surface.ShaderAssignment option) (r: EnvironmentRender) (assignments: Surface.Assignments) (materialIndex: int) : Result<unit, string> =
    match submeshesIfResident r with
    | ValueNone -> Ok ()
    | ValueSome subs -> validateSlotFadeTarget library parent subs r.SubmeshIndex r.SubmeshCount assignments materialIndex

let validateWholeTargetEligibilityForRange (library: ShaderLibrary.ShaderLibrary) (parent: Surface.ShaderAssignment option) (subs: LoadedSubmesh array) (start: int) (count: int) (assignments: Surface.Assignments) : Result<unit, string> =
    validateWholeFadeTarget library parent subs start count assignments

let validateSlotTargetEligibilityForRange (library: ShaderLibrary.ShaderLibrary) (parent: Surface.ShaderAssignment option) (subs: LoadedSubmesh array) (start: int) (count: int) (assignments: Surface.Assignments) (materialIndex: int) : Result<unit, string> =
    validateSlotFadeTarget library parent subs start count assignments materialIndex

/// Layer-scope eligibility (FR-003): evaluate the effective inheriting submeshes. A mixed scope is
/// eligible when at least one inheriting submesh supports the fade; independently selected children
/// (parts or material slots) are excluded; an entirely opaque inheriting scope rejects the fade.
let validateLayerEligibilityWith (library: ShaderLibrary.ShaderLibrary) (nextShader: Surface.ShaderAssignment) (ranges: (LoadedSubmesh array * int * int * Surface.Assignments) seq) : Result<unit, string> =
    match ShaderLibrary.resolveLayer library nextShader with
    | Error reason -> Error (Surface.assignmentIssueLabel ValueNone nextShader reason)
    | Ok resolved ->
        if Surface.isTextureEligible resolved.Effective then
            let mutable nonOpaque = 0
            for (subs, start, count, assignments) in ranges do
                let partSelectsOwn = match assignments.Whole with Some assignment -> assignment.Shader.IsSome | None -> false
                if not partSelectsOwn then
                    let struct (_, n) = inheritingNonOpaqueCount subs start count assignments
                    nonOpaque <- nonOpaque + n
            if nonOpaque = 0 then Ok ()
            else Error (Surface.assignmentIssueLabel ValueNone nextShader "texture surface target must be opaque static geometry")
        elif (Surface.windowInside resolved.Effective).IsNone then Ok () else
        let mutable covered = 0
        let mutable blended = 0
        for (subs, start, count, assignments) in ranges do
            let partSelectsOwn =
                match assignments.Whole with
                | Some assignment -> assignment.Shader.IsSome
                | None -> false
            if not partSelectsOwn then
                let struct (c, b) = inheritingCounts subs start count assignments
                covered <- covered + c
                blended <- blended + b
        if covered > 0 && blended = 0 then
            Error (Surface.assignmentIssueLabel ValueNone nextShader "window fade target has no blended glass submesh")
        else Ok ()

let private liveLayerRangesFor (layer: EnvironmentLayer) (partSurfaces: Surface.PartSurface array) : ResizeArray<LoadedSubmesh array * int * int * Surface.Assignments> =
    let lookup = EnvironmentLayer.buildPartLookup { layer with Settings = { layer.Settings with PartSurfaces = partSurfaces } }
    let collected = ResizeArray<LoadedSubmesh array * int * int * Surface.Assignments>()
    let slots = layer.Parts.Slots
    let mutable i = 0
    while i < slots.Length do
        let slot = &slots.[i]
        if slot.Alive then
            let part = slot.Value
            match submeshesIfResident part.Renderer with
            | ValueSome subs ->
                // Use the same unique-part lookup as rendering: missing or ambiguous keys inherit empty.
                let assignments = EnvironmentLayer.assignmentsAt lookup part.State.Base.Name part.State.SubmeshIndex part.State.SubmeshCount
                collected.Add(subs, part.Renderer.SubmeshIndex, part.Renderer.SubmeshCount, assignments)
            | ValueNone -> ()
        i <- i + 1
    collected

let private liveLayerRanges (layer: EnvironmentLayer) : ResizeArray<LoadedSubmesh array * int * int * Surface.Assignments> =
    liveLayerRangesFor layer layer.Settings.PartSurfaces

/// Evaluate a proposed layer setting against its active renderers. A child shader-ownership change
/// revalidates the parent scope even when the layer's own selection did not change; unavailable
/// renderers defer.
let validateLayerEligibilityFor (library: ShaderLibrary.ShaderLibrary) (layer: EnvironmentLayer) (settings: LayerSettings) : Result<unit, string> =
    match ShaderLibrary.resolveLayer library settings.Shader with
    | Error reason -> Error (Surface.assignmentIssueLabel ValueNone settings.Shader reason)
    | Ok resolved ->
        if (Surface.windowInside resolved.Effective).IsNone && not (Surface.isTextureEligible resolved.Effective) then Ok () else
        let shaderChanged = settings.Shader <> layer.Settings.Shader
        // Only an override edit to the same accepted fade definition is exempt; selecting a
        // different fading definition must still prove the geometry is eligible.
        let sameDefinition =
            match ShaderLibrary.resolveLayer library layer.Settings.Shader with
            | Ok old -> old.Definition.Name = resolved.Definition.Name
            | Error _ -> false
        if shaderChanged && sameDefinition then Ok ()
        else validateLayerEligibilityWith library settings.Shader (liveLayerRangesFor layer settings.PartSurfaces)

/// Evaluate the layer's current selection against its active renderers; unlike the edit check this
/// always validates (used when a deferred assignment's layout becomes available and for diagnostics).
let validateLayerEligibilityCurrent (library: ShaderLibrary.ShaderLibrary) (layer: EnvironmentLayer) : Result<unit, string> =
    validateLayerEligibilityWith library layer.Settings.Shader (liveLayerRanges layer)

/// Evaluate a live layer's fade eligibility across its active renderers; unavailable renderers
/// (unloaded layers) defer until their layout loads.
let validateLayerEligibility (library: ShaderLibrary.ShaderLibrary) (layer: EnvironmentLayer) (nextShader: Surface.ShaderAssignment) : Result<unit, string> =
    validateLayerEligibilityFor library layer { layer.Settings with Shader = nextShader }

/// Diagnostics for one target range using the same eligibility rule as editing and reload. A
/// parameter-only override inherits its parent scope and is not a geometry target; missing material
/// slots are reported as unavailable rather than failing blended-geometry eligibility.
let unresolvedAssignments (library: ShaderLibrary.ShaderLibrary) (parent: Surface.ShaderAssignment option) (asset: EnvironmentAsset.EnvironmentAsset) (start: int) (count: int) (bounds: Gltf.Bounds) (assignments: Surface.Assignments) : string array =
    let subs = EnvironmentAsset.submeshes asset
    let issues = ResizeArray<string>()
    let boundsValid = Gltf.boundsValid bounds
    let checkWhole (assignment: Surface.ShaderAssignment) =
        match ShaderLibrary.resolveChain library [ Some assignment; parent ] with
        | Error reason -> do issues.Add (Surface.assignmentIssueLabel ValueNone assignment reason)
        | Ok resolved ->
            if assignment.Shader.IsSome then
                match Surface.windowInside resolved.Effective with
                | ValueSome _ ->
                    if not boundsValid then do issues.Add (Surface.assignmentIssueLabel ValueNone assignment "has invalid bounds")
                    match validateWholeFadeTarget library parent subs start count assignments with
                    | Ok () -> ()
                    | Error reason -> do issues.Add reason
                | ValueNone -> ()
    let checkSlot (slot: Surface.SlotAssignment) =
        let scope = ValueSome slot.MaterialIndex
        if not (EnvironmentLayer.rangeHasMaterial subs start count slot.MaterialIndex) then
            do issues.Add (Surface.assignmentIssueLabel scope slot.Assignment (sprintf "slot material %d is not present" slot.MaterialIndex))
        else
            match ShaderLibrary.resolveChain library [ Some slot.Assignment; assignments.Whole; parent ] with
            | Error reason -> do issues.Add (Surface.assignmentIssueLabel scope slot.Assignment reason)
            | Ok resolved ->
                if slot.Assignment.Shader.IsSome then
                    match Surface.windowInside resolved.Effective with
                    | ValueSome _ ->
                        if not boundsValid then do issues.Add (Surface.assignmentIssueLabel scope slot.Assignment "has invalid bounds")
                        match validateSlotFadeTarget library parent subs start count assignments slot.MaterialIndex with
                        | Ok () -> ()
                        | Error reason -> do issues.Add reason
                    | ValueNone -> ()
    match assignments.Whole with
    | Some assignment when Surface.hasAssignment assignment -> checkWhole assignment
    | Some assignment ->
        if parent.IsNone then do issues.Add (Surface.assignmentIssueLabel ValueNone assignment "no shader definition selected")
    | None ->
        if parent.IsNone then
            do issues.Add (Surface.assignmentIssueLabel ValueNone Surface.emptyShaderAssignment "no shader definition selected")
    for slot in assignments.Slots do
        if Surface.hasAssignment slot.Assignment then checkSlot slot
    issues.ToArray()

/// Part surfaces that no longer resolve to a live part, or whose assignment is unresolved in its target.
let unresolvedPartSurfaces (library: ShaderLibrary.ShaderLibrary) (layer: EnvironmentLayer) (asset: EnvironmentAsset.EnvironmentAsset) (parts: SlotMap<Prop>) : (Surface.PartSurface * string) array =
    let surfaces = layer.Settings.PartSurfaces
    if surfaces.Length = 0 then [||] else
    let issues = ResizeArray<Surface.PartSurface * string>()
    let index = EnvironmentLayer.buildPartIndex parts
    let parent = Some layer.Settings.Shader
    for entry in surfaces do
        let resolution = EnvironmentLayer.partResolution index entry.Name entry.SubmeshIndex entry.SubmeshCount
        let targetReason =
            match resolution with
            | EnvironmentLayer.Missing -> Some "has no matching part"
            | EnvironmentLayer.Ambiguous ->
                let match' = index.[EnvironmentLayer.partKey entry.Name entry.SubmeshIndex entry.SubmeshCount]
                Some (sprintf "matches %d parts (ambiguous)" match'.Count)
            | EnvironmentLayer.Unique -> None
        match targetReason with
        | Some reason ->
            match entry.Assignments.Whole with
            | Some assignment -> do issues.Add(entry, Surface.assignmentIssueLabel ValueNone assignment reason)
            | None -> ()
            for slot in entry.Assignments.Slots do
                do issues.Add(entry, Surface.assignmentIssueLabel (ValueSome slot.MaterialIndex) slot.Assignment reason)
        | None ->
            let handle = index.[EnvironmentLayer.partKey entry.Name entry.SubmeshIndex entry.SubmeshCount].First
            let bounds = (parts.Get handle).Renderer.Bounds
            for reason in unresolvedAssignments library parent asset entry.SubmeshIndex entry.SubmeshCount bounds entry.Assignments do
                do issues.Add(entry, reason)
    issues.ToArray()

/// The resolved entry for one submesh index of a renderer; defaults to the diagnostic entry when absent.
/// The configured grass effect carried by a resolved slice entry, including a disabled effect, so
/// residency can observe explicit enable/disable transitions. Damaged paint or diagnostic slices
/// resolve to `StaticDiagnostic` and are never eligible.
let grassEffectIncludingDisabled (library: ShaderLibrary.ShaderLibrary) (entry: ResolvedEntry) : Grass.GrassEffect voption =
    if entry.Technique = Surface.StaticDiagnostic || String.IsNullOrEmpty entry.LayeredKey || not (Map.containsKey entry.LayeredKey library) then ValueNone else
    let definition = library.[entry.LayeredKey]
    match definition.Composition.Surface with
    | Surface.Layered layered ->
        match layered.Grass with
        | Some grass -> ValueSome grass
        | None -> ValueNone
    | _ -> ValueNone

/// The enabled grass effect carried by a resolved slice entry, when it draws grass:
/// layered (PBR/cel) opaque non-diagnostic entry with configured + enabled grass. Damaged paint
/// or diagnostic slices resolve to `StaticDiagnostic` and are never eligible.
let grassEffectOf (library: ShaderLibrary.ShaderLibrary) (entry: ResolvedEntry) : Grass.GrassEffect voption =
    match grassEffectIncludingDisabled library entry with
    | ValueSome grass when grass.Enabled -> ValueSome grass
    | _ -> ValueNone

let grassEligible (library: ShaderLibrary.ShaderLibrary) (entry: ResolvedEntry) : bool =
    (grassEffectOf library entry).IsSome

let entryAt (r: EnvironmentRender) (submeshIndex: int) : ResolvedEntry =
    let offset = submeshIndex - r.SubmeshIndex
    if offset >= 0 && offset < r.Slice.Length then r.Slice.[offset]
    else Surface.emptyResolved
