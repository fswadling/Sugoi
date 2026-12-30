module ShaderUses

// Reference discovery, validation and scenario/live rewrite for the project shader library
// (spec 124). Pure over authored values; live zone mutation is limited to reference rewriting.

open System
open Entity
open ZoneTemplate
open ScenarioZone
open ScenarioRegistry

type UseOrigin =
    | Live
    | Scenario

type ShaderUse =
    { Definition : string
      Origin : UseOrigin
      Scenario : string option
      Zone : string option
      Owner : string
      Scope : int voption
      TargetStatus : string }

let private assignmentUse (definition: string) (origin: UseOrigin) (scenario: string option) (zone: string option) (owner: string) (scope: int voption) (status: string) : ShaderUse option =
    if String.IsNullOrWhiteSpace definition then None else
    Some
        { Definition = definition.Trim()
          Origin = origin
          Scenario = scenario
          Zone = zone
          Owner = owner
          Scope = scope
          TargetStatus = status }

let private usesInAssignments (origin: UseOrigin) (scenario: string option) (zone: string option) (owner: string) (assignments: Surface.Assignments) : ShaderUse list =
    let collected = ResizeArray<ShaderUse>()
    match assignments.Whole with
    | Some assignment ->
        match assignment.Shader with
        | Some name ->
            match assignmentUse name origin scenario zone owner ValueNone "Whole" with
            | Some item -> collected.Add item
            | None -> ()
        | None -> ()
    | None -> ()
    for slot in assignments.Slots do
        match slot.Assignment.Shader with
        | Some name ->
            match assignmentUse name origin scenario zone owner (ValueSome slot.MaterialIndex) (sprintf "Slot %d" slot.MaterialIndex) with
            | Some item -> collected.Add item
            | None -> ()
        | None -> ()
    List.ofSeq collected

let private usesInLayer (origin: UseOrigin) (scenario: string option) (zoneName: string option) (layerName: string) (settings: LayerSettings) : ShaderUse list =
    let collected = ResizeArray<ShaderUse>()
    let layerOwner = sprintf "layer '%s'" layerName
    match settings.Shader.Shader with
    | Some name ->
        match assignmentUse name origin scenario zoneName layerOwner ValueNone "Layer" with
        | Some item -> collected.Add item
        | None -> ()
    | None -> ()
    for part in settings.PartSurfaces do
        let owner = sprintf "layer '%s' part '%s' (submeshes %d..%d)" layerName part.Name part.SubmeshIndex (part.SubmeshIndex + part.SubmeshCount - 1)
        for item in usesInAssignments origin scenario zoneName owner part.Assignments do
            collected.Add item
    List.ofSeq collected

let private usesInProp (origin: UseOrigin) (scenario: string option) (zoneName: string option) (owner: string) (state: PropState) : ShaderUse list =
    usesInAssignments origin scenario zoneName (sprintf "prop '%s'" owner) state.Surfaces

/// Reference uses in one live zone (including unresolved targets and unloaded layers).
let usesInZone (zoneName: string option) (zone: Zone.Zone) : ShaderUse list =
    let collected = ResizeArray<ShaderUse>()
    for layer in Zone.captureLayers zone do
        for item in usesInLayer Live None zoneName layer.Name layer.Settings do
            collected.Add item
    for _, state in Zone.captureProps zone do
        for item in usesInProp Live None zoneName state.Base.Name state do
            collected.Add item
    List.ofSeq collected

let private usesInZoneStaging (scenario: string option) (zoneName: string) (staging: ZoneStaging) : ShaderUse list =
    let collected = ResizeArray<ShaderUse>()
    for layer in staging.Layers do
        for item in usesInLayer Scenario scenario (Some zoneName) layer.Name layer.Settings do
            collected.Add item
    for prop in staging.Props do
        for item in usesInProp Scenario scenario (Some zoneName) prop.Base.Name prop do
            collected.Add item
    List.ofSeq collected

let private usesInContents (scenario: string) (contents: ScenarioContents) : ShaderUse list =
    let collected = ResizeArray<ShaderUse>()
    for KeyValue (zoneName, zone) in contents.Zones do
        for item in usesInZoneStaging (Some scenario) zoneName zone.Staging do
            collected.Add item
    List.ofSeq collected

/// All references across live zones and every registered scenario.
let allUses (regions: (string * Zone.Zone) seq) (registry: Registry) : ShaderUse list =
    let collected = ResizeArray<ShaderUse>()
    for zoneName, zone in regions do
        for item in usesInZone (Some zoneName) zone do collected.Add item
    for name in ScenarioRegistry.names registry do
        match ScenarioRegistry.tryContents name registry with
        | Some contents ->
            for item in usesInContents name contents do collected.Add item
        | None -> ()
    List.ofSeq collected

/// Uses of one definition, across live zones and registered scenarios.
let usesOfDefinition (definition: string) (regions: (string * Zone.Zone) seq) (registry: Registry) : ShaderUse list =
    let trimmed = definition.Trim()
    allUses regions registry
    |> List.filter (fun item -> String.Equals(item.Definition, trimmed, StringComparison.Ordinal))

// ── validation ──

let private shouldValidate (assignment: Surface.ShaderAssignment) : bool =
    assignment.Shader.IsSome || assignment.Overrides.Inside.IsSome

let private validateLiveAssignments (library: ShaderLibrary.ShaderLibrary) (context: string) (parent: Surface.ShaderAssignment option) (requireSelection: bool) (assignments: Surface.Assignments) : Result<unit, string> =
    let checkWhole =
        match assignments.Whole with
        | None when requireSelection -> Error (sprintf "%s: no shader definition selected" context)
        | None -> Ok ()
        | Some assignment when requireSelection && assignment.Shader.IsNone ->
            Error (sprintf "%s: no shader definition selected" context)
        | Some assignment when shouldValidate assignment || requireSelection ->
            match ShaderLibrary.resolveChain library [ Some assignment; parent ] with
            | Ok _ -> Ok ()
            | Error reason -> Error (sprintf "%s: %s" context reason)
        | Some _ -> Ok ()
    match checkWhole with
    | Error reason -> Error reason
    | Ok () ->
    let mutable failure = None
    let mutable i = 0
    while failure.IsNone && i < assignments.Slots.Length do
        let slot = assignments.Slots.[i]
        if shouldValidate slot.Assignment then
            match ShaderLibrary.resolveChain library [ Some slot.Assignment; assignments.Whole; parent ] with
            | Ok _ -> ()
            | Error reason -> failure <- Some (sprintf "%s slot %d: %s" context slot.MaterialIndex reason)
        i <- i + 1
    match failure with
    | Some reason -> Error reason
    | None -> Ok ()

/// Validate live mandatory selections and references before scenario registration or an external reload.
/// `requireSelections` is true for registration (every layer/prop must select) and false for reload
/// (which validates references/overrides against the incoming library).
let validateLive (library: ShaderLibrary.ShaderLibrary) (regions: (string * Zone.Zone) seq) (requireSelections: bool) : Result<unit, string> =
    let mutable failure = None
    let check (result: Result<unit, string>) =
        if failure.IsNone then
            match result with
            | Ok () -> ()
            | Error reason -> failure <- Some reason
    for zoneName, zone in regions do
        for layer in Zone.captureLayers zone do
            let layerContext = sprintf "zone '%s' layer '%s'" zoneName layer.Name
            if requireSelections && layer.Settings.Shader.Shader.IsNone then
                check (Error (sprintf "%s: no shader definition selected" layerContext))
            elif layer.Settings.Shader.Shader.IsSome || layer.Settings.Shader.Overrides.Inside.IsSome then
                match ShaderLibrary.resolveLayer library layer.Settings.Shader with
                | Ok _ -> ()
                | Error reason -> check (Error (sprintf "%s: %s" layerContext reason))
            for part in layer.Settings.PartSurfaces do
                let partContext = sprintf "%s part '%s' (submeshes %d..%d)" layerContext part.Name part.SubmeshIndex (part.SubmeshIndex + part.SubmeshCount - 1)
                check (validateLiveAssignments library partContext (Some layer.Settings.Shader) false part.Assignments)
        for _, prop in Zone.captureProps zone do
            let propContext = sprintf "zone '%s' prop '%s'" zoneName prop.Base.Name
            check (validateLiveAssignments library propContext None requireSelections prop.Surfaces)
    match failure with
    | Some reason -> Error reason
    | None -> Ok ()

/// Validate references/overrides in a registered scenario set (already structurally decoded).
let validateRegistry (library: ShaderLibrary.ShaderLibrary) (registry: Registry) : Result<unit, string> =
    let mutable failure = None
    let check (result: Result<unit, string>) =
        if failure.IsNone then
            match result with
            | Ok () -> ()
            | Error reason -> failure <- Some reason
    for scenario in ScenarioRegistry.names registry do
        match ScenarioRegistry.tryContents scenario registry with
        | None -> ()
        | Some contents ->
            for KeyValue (zoneName, zone) in contents.Zones do
                for layer in zone.Staging.Layers do
                    let layerContext = sprintf "scenario '%s' zone '%s' layer '%s'" scenario zoneName layer.Name
                    if layer.Settings.Shader.Shader.IsNone then
                        check (Error (sprintf "%s: no shader definition selected" layerContext))
                    else
                        match ShaderLibrary.resolveLayer library layer.Settings.Shader with
                        | Ok _ -> ()
                        | Error reason -> check (Error (sprintf "%s: %s" layerContext reason))
                    for part in layer.Settings.PartSurfaces do
                        let partContext = sprintf "%s part '%s' (submeshes %d..%d)" layerContext part.Name part.SubmeshIndex (part.SubmeshIndex + part.SubmeshCount - 1)
                        check (validateLiveAssignments library partContext (Some layer.Settings.Shader) false part.Assignments)
                for prop in zone.Staging.Props do
                    let propContext = sprintf "scenario '%s' zone '%s' prop '%s'" scenario zoneName prop.Base.Name
                    check (validateLiveAssignments library propContext None true prop.Surfaces)
    match failure with
    | Some reason -> Error reason
    | None -> Ok ()

/// Whether a scope's effective definition changed between two libraries. An independent child
/// (explicit shader selection) stops inheritance, so an unrelated parent change does not mark it.
let private chainAffected (previousLibrary: ShaderLibrary.ShaderLibrary) (nextLibrary: ShaderLibrary.ShaderLibrary) (changed: Set<string>) (chain: Surface.ShaderAssignment option list) : bool =
    let oldName = ShaderLibrary.effectiveDefinitionName previousLibrary chain
    let newName = ShaderLibrary.effectiveDefinitionName nextLibrary chain
    (oldName |> Option.exists changed.Contains) || (newName |> Option.exists changed.Contains)

let private checkChain (record: string -> unit) (previousLibrary: ShaderLibrary.ShaderLibrary) (nextLibrary: ShaderLibrary.ShaderLibrary) (changed: Set<string>) (context: string) (chain: Surface.ShaderAssignment option list) : unit =
    if chainAffected previousLibrary nextLibrary changed chain then
        match ShaderLibrary.resolveChain nextLibrary chain with
        | Ok _ -> ()
        | Error reason -> record (sprintf "%s: %s" context reason)

let private checkLayer (record: string -> unit) (previousLibrary: ShaderLibrary.ShaderLibrary) (nextLibrary: ShaderLibrary.ShaderLibrary) (changed: Set<string>) (context: string) (settings: LayerSettings) : unit =
    if chainAffected previousLibrary nextLibrary changed [ Some settings.Shader ] then
        match ShaderLibrary.resolveLayer nextLibrary settings.Shader with
        | Ok _ -> ()
        | Error reason -> record (sprintf "%s: %s" context reason)

let private checkPartSurface (record: string -> unit) (previousLibrary: ShaderLibrary.ShaderLibrary) (nextLibrary: ShaderLibrary.ShaderLibrary) (changed: Set<string>) (context: string) (settings: LayerSettings) (entry: Surface.PartSurface) : unit =
    let partContext = sprintf "%s part '%s' (submeshes %d..%d)" context entry.Name entry.SubmeshIndex (entry.SubmeshIndex + entry.SubmeshCount - 1)
    checkChain record previousLibrary nextLibrary changed partContext [ entry.Assignments.Whole; Some settings.Shader ]
    for slot in entry.Assignments.Slots do
        checkChain record previousLibrary nextLibrary changed (sprintf "%s slot %d" partContext slot.MaterialIndex) [ Some slot.Assignment; entry.Assignments.Whole; Some settings.Shader ]

let private liveLayerRangesFrom (layer: EnvironmentLayer) (lookup: EnvironmentLayer.PartLookup) : (EnvironmentAsset.LoadedSubmesh array * int * int * Surface.Assignments) list =
    let collected = ResizeArray<EnvironmentAsset.LoadedSubmesh array * int * int * Surface.Assignments>()
    let slots = layer.Parts.Slots
    let mutable i = 0
    while i < slots.Length do
        let slot = &slots.[i]
        if slot.Alive then
            let part = slot.Value
            let r = part.Renderer
            if not (isNull (box r.Asset)) && EnvironmentAsset.isResident r.Asset then
                let assignments = EnvironmentLayer.assignmentsAt lookup part.State.Base.Name part.State.SubmeshIndex part.State.SubmeshCount
                collected.Add(EnvironmentAsset.submeshes r.Asset, r.SubmeshIndex, r.SubmeshCount, assignments)
        i <- i + 1
    List.ofSeq collected

let private templatePartKeys (template: LayerTemplate) (asset: EnvironmentAsset.EnvironmentAsset) : (string * int * int) array =
    match template.Link with
    | Linked -> EnvironmentAsset.parts asset |> Array.map (fun p -> p.Name, p.SubmeshIndex, p.SubmeshCount)
    | Editable -> template.Parts |> Array.map (fun p -> p.Base.Name, p.SubmeshIndex, p.SubmeshCount)

let private keyCounts (keys: (string * int * int) array) : Map<string * int * int, int> =
    keys |> Array.countBy id |> Map.ofArray

let private isUniqueKey (counts: Map<string * int * int, int>) (name: string) (index: int) (count: int) : bool =
    match Map.tryFind (name, index, count) counts with
    | Some occurrences -> occurrences = 1
    | None -> false

let private templateLayerRanges (template: LayerTemplate) (asset: EnvironmentAsset.EnvironmentAsset) : (EnvironmentAsset.LoadedSubmesh array * int * int * Surface.Assignments) list =
    let subs = EnvironmentAsset.submeshes asset
    let partKeys = templatePartKeys template asset
    let counts = keyCounts partKeys
    [ for (name, index, count) in partKeys ->
        let assignments =
            if isUniqueKey counts name index count then
                match Surface.findPart template.Settings.PartSurfaces name index count with
                | ValueSome entry -> entry.Assignments
                | ValueNone -> Surface.emptyAssignments
            else Surface.emptyAssignments
        subs, index, count, assignments ]

let private validateLiveChange (previousLibrary: ShaderLibrary.ShaderLibrary) (newLibrary: ShaderLibrary.ShaderLibrary) (changed: Set<string>) (regions: (string * Zone.Zone) seq) : Result<unit, string> =
    let mutable failure = None
    let record reason = if failure.IsNone then failure <- Some reason
    for zoneName, zone in regions do
        if failure.IsNone then
            for layer in Zone.captureLayers zone do
                if failure.IsNone then
                    let context = sprintf "zone '%s' layer '%s'" zoneName layer.Name
                    let lookup = EnvironmentLayer.buildPartLookup layer
                    checkLayer record previousLibrary newLibrary changed context layer.Settings
                    if failure.IsNone then
                        for entry in layer.Settings.PartSurfaces do
                            if failure.IsNone then checkPartSurface record previousLibrary newLibrary changed context layer.Settings entry
                    if failure.IsNone && chainAffected previousLibrary newLibrary changed [ Some layer.Settings.Shader ] then
                        match ShaderLibrary.resolveLayer newLibrary layer.Settings.Shader with
                        | Ok resolved when (Surface.windowInside resolved.Effective).IsSome ->
                            match SurfaceResolver.validateLayerEligibilityWith newLibrary layer.Settings.Shader (liveLayerRangesFrom layer lookup) with
                            | Ok () -> ()
                            | Error reason -> record (sprintf "%s: %s" context reason)
                        | _ -> ()
                    if failure.IsNone then
                        let slots = layer.Parts.Slots
                        let mutable i = 0
                        while failure.IsNone && i < slots.Length do
                            let slot = &slots.[i]
                            if slot.Alive then
                                let part = slot.Value
                                let assignments = EnvironmentLayer.assignmentsAt lookup part.State.Base.Name part.State.SubmeshIndex part.State.SubmeshCount
                                if Surface.hasAssignments assignments then
                                    let parent = Some layer.Settings.Shader
                                    let wholeChain = [ assignments.Whole; parent ]
                                    if chainAffected previousLibrary newLibrary changed wholeChain then
                                        match SurfaceResolver.validateWholeTargetEligibility newLibrary parent part.Renderer assignments with
                                        | Ok () -> ()
                                        | Error reason -> record (sprintf "%s part '%s': %s" context part.State.Base.Name reason)
                                    for partSlot in assignments.Slots do
                                        if failure.IsNone then
                                            let slotChain = [ Some partSlot.Assignment; assignments.Whole; parent ]
                                            if chainAffected previousLibrary newLibrary changed slotChain then
                                                match SurfaceResolver.validateSlotTargetEligibility newLibrary parent part.Renderer assignments partSlot.MaterialIndex with
                                                | Ok () -> ()
                                                | Error reason -> record (sprintf "%s part '%s' slot %d: %s" context part.State.Base.Name partSlot.MaterialIndex reason)
                            i <- i + 1
            if failure.IsNone then
                let propSlots = zone.Props.Slots
                let mutable i = 0
                while failure.IsNone && i < propSlots.Length do
                    let slot = &propSlots.[i]
                    if slot.Alive then
                        let prop = &zone.Props.Get { Index = uint32 i; Generation = slot.Generation }
                        let assignments = prop.State.Surfaces
                        let context = sprintf "zone '%s' prop '%s'" zoneName prop.State.Base.Name
                        let wholeChain = [ assignments.Whole ]
                        if chainAffected previousLibrary newLibrary changed wholeChain then
                            checkChain record previousLibrary newLibrary changed context wholeChain
                            match SurfaceResolver.validateWholeTargetEligibility newLibrary None prop.Renderer assignments with
                            | Ok () -> ()
                            | Error reason -> record (sprintf "%s: %s" context reason)
                        for propSlot in assignments.Slots do
                            if failure.IsNone then
                                let slotChain = [ Some propSlot.Assignment; assignments.Whole ]
                                if chainAffected previousLibrary newLibrary changed slotChain then
                                    checkChain record previousLibrary newLibrary changed (sprintf "%s slot %d" context propSlot.MaterialIndex) slotChain
                                    match SurfaceResolver.validateSlotTargetEligibility newLibrary None prop.Renderer assignments propSlot.MaterialIndex with
                                    | Ok () -> ()
                                    | Error reason -> record (sprintf "%s: %s" context reason)
                    i <- i + 1
    match failure with
    | Some reason -> Error reason
    | None -> Ok ()

let private validateRegistryChange (previousLibrary: ShaderLibrary.ShaderLibrary) (newLibrary: ShaderLibrary.ShaderLibrary) (changed: Set<string>) (registry: Registry) (assets: Assets.AssetManager) : Result<unit, string> =
    let mutable failure = None
    let record reason = if failure.IsNone then failure <- Some reason
    let lookupEnvironment assetId =
        match assets.Environments.TryGetValue assetId with
        | true, asset when EnvironmentAsset.isResident asset -> Some asset
        | _ -> None
    let lookupProp assetId =
        match assets.Props.TryGetValue assetId with
        | true, asset when EnvironmentAsset.isResident asset -> Some asset
        | _ -> None
    for scenario in ScenarioRegistry.names registry do
        if failure.IsNone then
            match ScenarioRegistry.tryContents scenario registry with
            | None -> ()
            | Some contents ->
                for KeyValue (zoneName, zone) in contents.Zones do
                    if failure.IsNone then
                        let staging = zone.Staging
                        for layer in staging.Layers do
                            if failure.IsNone then
                                let context = sprintf "scenario '%s' zone '%s' layer '%s'" scenario zoneName layer.Name
                                checkLayer record previousLibrary newLibrary changed context layer.Settings
                                if failure.IsNone then
                                    for entry in layer.Settings.PartSurfaces do
                                        if failure.IsNone then checkPartSurface record previousLibrary newLibrary changed context layer.Settings entry
                                if failure.IsNone then
                                    match lookupEnvironment layer.AssetId with
                                    | None -> ()
                                    | Some asset ->
                                        let subs = EnvironmentAsset.submeshes asset
                                        if chainAffected previousLibrary newLibrary changed [ Some layer.Settings.Shader ] && (match ShaderLibrary.resolveLayer newLibrary layer.Settings.Shader with Ok resolved -> (Surface.windowInside resolved.Effective).IsSome | Error _ -> false) then
                                            match SurfaceResolver.validateLayerEligibilityWith newLibrary layer.Settings.Shader (templateLayerRanges layer asset) with
                                            | Ok () -> ()
                                            | Error reason -> record (sprintf "%s: %s" context reason)
                                        if failure.IsNone then
                                            let partKeys = templatePartKeys layer asset
                                            let counts = keyCounts partKeys
                                            for entry in layer.Settings.PartSurfaces do
                                                if failure.IsNone then
                                                    let present = isUniqueKey counts entry.Name entry.SubmeshIndex entry.SubmeshCount
                                                    if present then
                                                        let parent = Some layer.Settings.Shader
                                                        let wholeChain = [ entry.Assignments.Whole; parent ]
                                                        if chainAffected previousLibrary newLibrary changed wholeChain then
                                                            match SurfaceResolver.validateWholeTargetEligibilityForRange newLibrary parent subs entry.SubmeshIndex entry.SubmeshCount entry.Assignments with
                                                            | Ok () -> ()
                                                            | Error reason -> record (sprintf "%s part '%s': %s" context entry.Name reason)
                                                        for partSlot in entry.Assignments.Slots do
                                                            if failure.IsNone then
                                                                let slotChain = [ Some partSlot.Assignment; entry.Assignments.Whole; parent ]
                                                                if chainAffected previousLibrary newLibrary changed slotChain then
                                                                    match SurfaceResolver.validateSlotTargetEligibilityForRange newLibrary parent subs entry.SubmeshIndex entry.SubmeshCount entry.Assignments partSlot.MaterialIndex with
                                                                    | Ok () -> ()
                                                                    | Error reason -> record (sprintf "%s part '%s' slot %d: %s" context entry.Name partSlot.MaterialIndex reason)
                        if failure.IsNone then
                            for prop in staging.Props do
                                if failure.IsNone then
                                    let assignments = prop.Surfaces
                                    let context = sprintf "scenario '%s' zone '%s' prop '%s'" scenario zoneName prop.Base.Name
                                    let assetSubmeshes =
                                        match prop.AssetId with
                                        | None -> None
                                        | Some assetId ->
                                            match lookupProp assetId with
                                            | None -> None
                                            | Some asset -> Some (EnvironmentAsset.submeshes asset)
                                    let wholeChain = [ assignments.Whole ]
                                    if chainAffected previousLibrary newLibrary changed wholeChain then
                                        checkChain record previousLibrary newLibrary changed context wholeChain
                                        match assetSubmeshes with
                                        | None -> ()
                                        | Some subs ->
                                            let count = if prop.SubmeshCount <= 0 then max 0 (subs.Length - prop.SubmeshIndex) else prop.SubmeshCount
                                            match SurfaceResolver.validateWholeTargetEligibilityForRange newLibrary None subs prop.SubmeshIndex count assignments with
                                            | Ok () -> ()
                                            | Error reason -> record (sprintf "%s: %s" context reason)
                                    for propSlot in assignments.Slots do
                                        if failure.IsNone then
                                            let slotChain = [ Some propSlot.Assignment; assignments.Whole ]
                                            if chainAffected previousLibrary newLibrary changed slotChain then
                                                checkChain record previousLibrary newLibrary changed (sprintf "%s slot %d" context propSlot.MaterialIndex) slotChain
                                                match assetSubmeshes with
                                                | None -> ()
                                                | Some subs ->
                                                    let count = if prop.SubmeshCount <= 0 then max 0 (subs.Length - prop.SubmeshIndex) else prop.SubmeshCount
                                                    match SurfaceResolver.validateSlotTargetEligibilityForRange newLibrary None subs prop.SubmeshIndex count assignments propSlot.MaterialIndex with
                                                    | Ok () -> ()
                                                    | Error reason -> record (sprintf "%s: %s" context reason)
    match failure with
    | Some reason -> Error reason
    | None -> Ok ()

/// Validate known-target fade eligibility for every registered scenario whose asset is resident;
/// unavailable assets defer. Used by external reload, whose scenario assignments may change even
/// when the shader library does not.
let validateRegistryEligibility (library: ShaderLibrary.ShaderLibrary) (registry: Registry) (assets: Assets.AssetManager) : Result<unit, string> =
    let mutable failure = None
    let record reason = if failure.IsNone then failure <- Some reason
    let lookupEnvironment assetId =
        match assets.Environments.TryGetValue assetId with
        | true, asset when EnvironmentAsset.isResident asset -> Some asset
        | _ -> None
    let lookupProp assetId =
        match assets.Props.TryGetValue assetId with
        | true, asset when EnvironmentAsset.isResident asset -> Some asset
        | _ -> None
    for scenario in ScenarioRegistry.names registry do
        if failure.IsNone then
            match ScenarioRegistry.tryContents scenario registry with
            | None -> ()
            | Some contents ->
                for KeyValue (zoneName, zone) in contents.Zones do
                    if failure.IsNone then
                        let staging = zone.Staging
                        for layer in staging.Layers do
                            if failure.IsNone then
                                let context = sprintf "scenario '%s' zone '%s' layer '%s'" scenario zoneName layer.Name
                                match lookupEnvironment layer.AssetId with
                                | None -> ()
                                | Some asset ->
                                    let subs = EnvironmentAsset.submeshes asset
                                    match ShaderLibrary.resolveLayer library layer.Settings.Shader with
                                    | Ok resolved when (Surface.windowInside resolved.Effective).IsSome ->
                                        match SurfaceResolver.validateLayerEligibilityWith library layer.Settings.Shader (templateLayerRanges layer asset) with
                                        | Ok () -> ()
                                        | Error reason -> record (sprintf "%s: %s" context reason)
                                    | _ -> ()
                                    if failure.IsNone then
                                        let partKeys = templatePartKeys layer asset
                                        let counts = keyCounts partKeys
                                        for entry in layer.Settings.PartSurfaces do
                                            if failure.IsNone then
                                                let present = isUniqueKey counts entry.Name entry.SubmeshIndex entry.SubmeshCount
                                                if present then
                                                    match SurfaceResolver.validateTargetEligibilityForRange library (Some layer.Settings.Shader) false subs entry.SubmeshIndex entry.SubmeshCount entry.Assignments with
                                                    | Ok () -> ()
                                                    | Error reason -> record (sprintf "%s part '%s': %s" context entry.Name reason)
                        if failure.IsNone then
                            for prop in staging.Props do
                                if failure.IsNone then
                                    match prop.AssetId with
                                    | None -> ()
                                    | Some assetId ->
                                        match lookupProp assetId with
                                        | None -> ()
                                        | Some asset ->
                                            let subs = EnvironmentAsset.submeshes asset
                                            let count = if prop.SubmeshCount <= 0 then max 0 (subs.Length - prop.SubmeshIndex) else prop.SubmeshCount
                                            match SurfaceResolver.validateTargetEligibilityForRange library None false subs prop.SubmeshIndex count prop.Surfaces with
                                            | Ok () -> ()
                                            | Error reason -> record (sprintf "scenario '%s' zone '%s' prop '%s': %s" scenario zoneName prop.Base.Name reason)
    match failure with
    | Some reason -> Error reason
    | None -> Ok ()

/// Validate a shared library change (edit or external reload) with one policy: only affected uses are
/// checked for references, overrides and parameter compatibility, and known-target fade eligibility is
/// evaluated for live and registered resident targets; unavailable geometry defers until layout load.
let validateLibraryChange (previousLibrary: ShaderLibrary.ShaderLibrary) (nextLibrary: ShaderLibrary.ShaderLibrary) (regions: (string * Zone.Zone) seq) (registry: Registry) (assets: Assets.AssetManager) : Result<unit, string> =
    let changed = ShaderLibrary.changedDefinitions previousLibrary nextLibrary
    if changed.IsEmpty then Ok () else
    match validateLiveChange previousLibrary nextLibrary changed regions with
    | Error reason -> Error reason
    | Ok () -> validateRegistryChange previousLibrary nextLibrary changed registry assets

// ── reference rewriting ──

let private rewritePropState (oldName: string) (newName: string) (state: PropState) : PropState =
    { state with Surfaces = ShaderLibrary.rewriteAssignments oldName newName state.Surfaces }

let private rewriteLayerSettings (oldName: string) (newName: string) (settings: LayerSettings) : LayerSettings =
    { settings with
        Shader = ShaderLibrary.rewriteAssignment oldName newName settings.Shader
        PartSurfaces = ShaderLibrary.rewritePartSurfaces oldName newName settings.PartSurfaces }

let private rewriteLayerTemplate (oldName: string) (newName: string) (layer: LayerTemplate) : LayerTemplate =
    { layer with Settings = rewriteLayerSettings oldName newName layer.Settings }

let private rewriteStaging (oldName: string) (newName: string) (staging: ZoneStaging) : ZoneStaging =
    { staging with
        Layers = staging.Layers |> Array.map (rewriteLayerTemplate oldName newName)
        Props = staging.Props |> Array.map (rewritePropState oldName newName) }

let private rewriteContents (oldName: string) (newName: string) (contents: ScenarioContents) : ScenarioContents =
    { contents with
        Zones = contents.Zones |> Map.map (fun _ zone -> { zone with Staging = rewriteStaging oldName newName zone.Staging }) }

/// Rewrite every reference in a registry, preserving order and contents.
let rewriteRegistry (oldName: string) (newName: string) (registry: Registry) : Registry =
    ScenarioRegistry.names registry
    |> List.fold (fun current name ->
        match ScenarioRegistry.tryContents name current with
        | Some contents -> ScenarioRegistry.setContents name (Some (rewriteContents oldName newName contents)) current
        | None -> current) registry

/// Rewrite every reference in a live zone's layers and props. Renderers are refreshed by the caller.
let rewriteZone (oldName: string) (newName: string) (zone: Zone.Zone) : unit =
    for i in 0 .. zone.LayerCount - 1 do
        let layer = zone.Layers.[i]
        let settings = rewriteLayerSettings oldName newName layer.Settings
        if settings <> layer.Settings then zone.Layers.[i] <- { layer with Settings = settings }
    let slots = zone.Props.Slots
    for i in 0 .. slots.Length - 1 do
        let slot = &slots.[i]
        if slot.Alive then
            let p = &zone.Props.Get { Index = uint32 i; Generation = slot.Generation }
            let state = rewritePropState oldName newName p.State
            if state <> p.State then p <- { p with State = state }
