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
    | Project

type ShaderUse =
    { Definition : string
      Origin : UseOrigin
      Scenario : string option
      Zone : string option
      Owner : string
      Scope : int voption
      TargetStatus : string }

let private staticReferenceName (reference: Surface.StaticShaderReference option) : string option =
    match reference with
    | Some (Surface.StaticShaderReference name) -> Some name
    | None -> None

/// Resolve a static assignment chain, refusing a definition in the actor family.
let private resolveStaticChain (library: ShaderLibrary.ShaderLibrary) (scopes: Surface.StaticAssignment option list) : Result<ShaderLibrary.ResolvedShader, string> =
    match ShaderLibrary.resolveChain library scopes with
    | Error reason -> Error reason
    | Ok resolved ->
    match resolved.Definition.Program with
    | Surface.Actor _ ->
        Error (sprintf "shader definition '%s' is not compatible with static targets; static targets require a Standard, Window or Grass definition" resolved.Definition.Name)
    | Surface.Static _ -> Ok resolved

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
        match staticReferenceName assignment.Shader with
        | Some name ->
            match assignmentUse name origin scenario zone owner ValueNone "Whole" with
            | Some item -> collected.Add item
            | None -> ()
        | None -> ()
    | None -> ()
    for slot in assignments.Slots do
        match staticReferenceName slot.Assignment.Shader with
        | Some name ->
            match assignmentUse name origin scenario zone owner (ValueSome slot.MaterialIndex) (sprintf "Slot %d" slot.MaterialIndex) with
            | Some item -> collected.Add item
            | None -> ()
        | None -> ()
    List.ofSeq collected

let private usesInLayer (origin: UseOrigin) (scenario: string option) (zoneName: string option) (layerName: string) (settings: LayerSettings) : ShaderUse list =
    let collected = ResizeArray<ShaderUse>()
    let layerOwner = sprintf "layer '%s'" layerName
    match staticReferenceName settings.Shader.Shader with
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

let private actorUse (origin: UseOrigin) (scenario: string option) (zoneName: string option) (placementIndex: int) (state: ActorState) : ShaderUse list =
    match state.Shader with
    | None -> []
    | Some (Surface.ActorShaderReference name) ->
        let owner = sprintf "actor '%s' (placement %d)" state.Base.Name placementIndex
        match assignmentUse name origin scenario zoneName owner ValueNone "Actor" with
        | Some item -> [ item ]
        | None -> []

let private defaultUse (defaultActorShader: Surface.ActorShaderReference option) : ShaderUse list =
    match defaultActorShader with
    | None -> []
    | Some (Surface.ActorShaderReference name) ->
        match assignmentUse name Project None None "default actor shader" ValueNone "Default" with
        | Some item -> [ item ]
        | None -> []

/// Reference uses in one live zone (including unresolved targets and unloaded layers).
let usesInZone (zoneName: string option) (zone: Zone.Zone) : ShaderUse list =
    let collected = ResizeArray<ShaderUse>()
    for layer in Zone.captureLayers zone do
        for item in usesInLayer Live None zoneName layer.Name layer.Settings do
            collected.Add item
    for _, state in Zone.captureProps zone do
        for item in usesInProp Live None zoneName state.Base.Name state do
            collected.Add item
    let actorSlots = zone.Actors.Slots
    for i in 0 .. actorSlots.Length - 1 do
        let slot = &actorSlots.[i]
        if slot.Alive then
            for item in actorUse Live None zoneName i slot.Value.State do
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
        for i in 0 .. zone.Actors.Length - 1 do
            for item in actorUse Scenario (Some scenario) (Some zoneName) i zone.Actors.[i] do
                collected.Add item
    List.ofSeq collected

/// All references across live zones and every registered scenario.
let allUses (regions: (string * Zone.Zone) seq) (registry: Registry) (defaultActorShader: Surface.ActorShaderReference option) : ShaderUse list =
    let collected = ResizeArray<ShaderUse>()
    for item in defaultUse defaultActorShader do collected.Add item
    for zoneName, zone in regions do
        for item in usesInZone (Some zoneName) zone do collected.Add item
    for name in ScenarioRegistry.names registry do
        match ScenarioRegistry.tryContents name registry with
        | Some contents ->
            for item in usesInContents name contents do collected.Add item
        | None -> ()
    List.ofSeq collected

/// Uses of one definition, across live zones, registered scenarios and the project default.
let usesOfDefinition (definition: string) (regions: (string * Zone.Zone) seq) (registry: Registry) (defaultActorShader: Surface.ActorShaderReference option) : ShaderUse list =
    let trimmed = definition.Trim()
    allUses regions registry defaultActorShader
    |> List.filter (fun item -> String.Equals(item.Definition, trimmed, StringComparison.Ordinal))

// ── validation ──

let private shouldValidate (assignment: Surface.StaticAssignment) : bool =
    assignment.Shader.IsSome || assignment.Overrides.Inside.IsSome

let private validateLiveAssignments (library: ShaderLibrary.ShaderLibrary) (context: string) (parent: Surface.StaticAssignment option) (requireSelection: bool) (assignments: Surface.Assignments) : Result<unit, string> =
    let checkWhole =
        match assignments.Whole with
        | None when requireSelection -> Error (sprintf "%s: no shader definition selected" context)
        | None -> Ok ()
        | Some assignment when requireSelection && assignment.Shader.IsNone ->
            Error (sprintf "%s: no shader definition selected" context)
        | Some assignment when shouldValidate assignment || requireSelection ->
            match resolveStaticChain library [ Some assignment; parent ] with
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
            match resolveStaticChain library [ Some slot.Assignment; assignments.Whole; parent ] with
            | Ok _ -> ()
            | Error reason -> failure <- Some (sprintf "%s slot %d: %s" context slot.MaterialIndex reason)
        i <- i + 1
    match failure with
    | Some reason -> Error reason
    | None -> Ok ()

/// Whether a scope's effective definition changed between two libraries. An independent child
/// (explicit shader selection) stops inheritance, so an unrelated parent change does not mark it.
let private chainAffected (previousLibrary: ShaderLibrary.ShaderLibrary) (nextLibrary: ShaderLibrary.ShaderLibrary) (changed: Set<string>) (chain: Surface.StaticAssignment option list) : bool =
    let oldName = ShaderLibrary.effectiveDefinitionName previousLibrary chain
    let newName = ShaderLibrary.effectiveDefinitionName nextLibrary chain
    (oldName |> Option.exists changed.Contains) || (newName |> Option.exists changed.Contains)

let private checkChain (record: string -> unit) (previousLibrary: ShaderLibrary.ShaderLibrary) (nextLibrary: ShaderLibrary.ShaderLibrary) (changed: Set<string>) (context: string) (chain: Surface.StaticAssignment option list) : unit =
    if chainAffected previousLibrary nextLibrary changed chain then
        match resolveStaticChain nextLibrary chain with
        | Ok _ -> ()
        | Error reason -> record (sprintf "%s: %s" context reason)

let private checkLayer (record: string -> unit) (previousLibrary: ShaderLibrary.ShaderLibrary) (nextLibrary: ShaderLibrary.ShaderLibrary) (changed: Set<string>) (context: string) (settings: LayerSettings) : unit =
    if chainAffected previousLibrary nextLibrary changed [ Some settings.Shader ] then
        match resolveStaticChain nextLibrary [ Some settings.Shader ] with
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

/// Validate geometry eligibility for the live scene using resident renderers, matching the editing
/// rules used by assignments (fade blends and opaque-only texture surfaces). Unavailable geometry
/// defers.
let validateLiveEligibility (library: ShaderLibrary.ShaderLibrary) (regions: (string * Zone.Zone) seq) : Result<unit, string> =
    let mutable failure = None
    let record reason = if failure.IsNone then failure <- Some reason
    for zoneName, zone in regions do
        for layer in Zone.captureLayers zone do
            if failure.IsNone then
                let lookup = EnvironmentLayer.buildPartLookup layer
                let ranges = liveLayerRangesFrom layer lookup
                if not ranges.IsEmpty then
                    let context = sprintf "zone '%s' layer '%s'" zoneName layer.Name
                    match resolveStaticChain library [ Some layer.Settings.Shader ] with
                    | Ok resolved when (Surface.windowInside resolved.Effective).IsSome || Surface.requiresOpaqueGeometry resolved.Effective ->
                        match SurfaceResolver.validateLayerEligibilityWith library layer.Settings.Shader ranges with
                        | Ok () -> ()
                        | Error reason -> record (sprintf "%s: %s" context reason)
                    | _ -> ()
                    for (subs, start, count, assignments) in ranges do
                        if failure.IsNone then
                            match SurfaceResolver.validateTargetEligibilityForRange library (Some layer.Settings.Shader) false subs start count assignments with
                            | Ok () -> ()
                            | Error reason -> record (sprintf "%s: %s" context reason)
        let propSlots = zone.Props.Slots
        let mutable i = 0
        while failure.IsNone && i < propSlots.Length do
            let slot = &propSlots.[i]
            if slot.Alive then
                let prop = slot.Value
                let r = prop.Renderer
                if not (isNull (box r.Asset)) && EnvironmentAsset.isResident r.Asset then
                    let subs = EnvironmentAsset.submeshes r.Asset
                    let context = sprintf "zone '%s' prop '%s'" zoneName prop.State.Base.Name
                    match SurfaceResolver.validateTargetEligibilityForRange library None false subs r.SubmeshIndex r.SubmeshCount prop.State.Surfaces with
                    | Ok () -> ()
                    | Error reason -> record (sprintf "%s: %s" context reason)
            i <- i + 1
    match failure with
    | Some reason -> Error reason
    | None -> Ok ()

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
                        match resolveStaticChain newLibrary [ Some layer.Settings.Shader ] with
                        | Ok resolved when (Surface.windowInside resolved.Effective).IsSome || Surface.requiresOpaqueGeometry resolved.Effective ->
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
                                        if chainAffected previousLibrary newLibrary changed [ Some layer.Settings.Shader ] && (match resolveStaticChain newLibrary [ Some layer.Settings.Shader ] with Ok resolved -> (Surface.windowInside resolved.Effective).IsSome || Surface.requiresOpaqueGeometry resolved.Effective | Error _ -> false) then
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
                                            match SurfaceResolver.validateWholeTargetEligibilityForRange newLibrary None subs 0 subs.Length assignments with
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
                                                    match SurfaceResolver.validateSlotTargetEligibilityForRange newLibrary None subs 0 subs.Length assignments propSlot.MaterialIndex with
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
                                    match resolveStaticChain library [ Some layer.Settings.Shader ] with
                                    | Ok resolved when (Surface.windowInside resolved.Effective).IsSome || Surface.requiresOpaqueGeometry resolved.Effective ->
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
                                            match SurfaceResolver.validateTargetEligibilityForRange library None false subs 0 subs.Length prop.Surfaces with
                                            | Ok () -> ()
                                            | Error reason -> record (sprintf "scenario '%s' zone '%s' prop '%s': %s" scenario zoneName prop.Base.Name reason)
    match failure with
    | Some reason -> Error reason
    | None -> Ok ()

// ── Stored-metadata paint role validation and retained-role planning (spec 128) ──

/// One live retained-role update produced by a shared library change.
type LiveRoleUpdate =
    | PropRoleUpdate of ZoneName : string * Ref : EntityRef * Before : SplatMap.PaintSet * After : SplatMap.PaintSet
    | PartRoleUpdate of ZoneName : string * LayerId : uint32 * Name : string * SubmeshIndex : int * SubmeshCount : int * Before : SplatMap.PaintSet * After : SplatMap.PaintSet

type LibraryRolePlan =
    { LiveUpdates : LiveRoleUpdate list
      Scenarios : Registry
      ScenariosChanged : bool }

type private LiveLocator =
    | PropLocator of ZoneName : string * Ref : EntityRef
    | PartLocator of ZoneName : string * LayerId : uint32 * Name : string * SubmeshIndex : int * SubmeshCount : int * EntryBefore : SplatMap.PaintSet

type private LiveTarget =
    { Target : PaintRoles.RoleTarget
      Locator : LiveLocator }

let private propMembership (prop: Prop) : PaintRoles.MaterialMembership =
    let r = prop.Renderer
    if not (isNull (box r.Asset)) && EnvironmentAsset.isResident r.Asset then
        PaintRoles.Resident(EnvironmentAsset.submeshes r.Asset, r.SubmeshIndex, r.SubmeshCount)
    else PaintRoles.Unavailable "target geometry is not resident"

let private partMembership (layer: EnvironmentLayer) (part: Prop) : PaintRoles.MaterialMembership =
    let r = part.Renderer
    if layer.State = Active && not (isNull (box r.Asset)) && EnvironmentAsset.isResident r.Asset then
        PaintRoles.Resident(EnvironmentAsset.submeshes r.Asset, r.SubmeshIndex, r.SubmeshCount)
    else PaintRoles.Unavailable (sprintf "layer '%s' is not loaded" layer.Name)

let private livePartPaint (layer: EnvironmentLayer) (state: PropState) : SplatMap.PaintSet * SplatMap.PaintSet =
    let entry = EnvironmentLayer.findPartPaint layer.Settings.PartPaints state.Base.Name state.SubmeshIndex state.SubmeshCount
    let resolution = EnvironmentLayer.partResolutionIn layer.Parts state.Base.Name state.SubmeshIndex state.SubmeshCount
    let paints =
        match resolution with
        | EnvironmentLayer.Unique ->
            match entry with
            | ValueSome found -> found.Paints
            | ValueNone -> state.Paints
        | EnvironmentLayer.Missing | EnvironmentLayer.Ambiguous -> state.Paints
    let entryBefore =
        match entry with
        | ValueSome found -> found.Paints
        | ValueNone -> Map.empty
    paints, entryBefore

let private liveTargets (regions: (string * Zone.Zone) seq) : LiveTarget list =
    let collected = ResizeArray<LiveTarget>()
    for zoneName, zone in regions do
        let propSlots = zone.Props.Slots
        let mutable i = 0
        while i < propSlots.Length do
            let slot = &propSlots.[i]
            if slot.Alive then
                let prop = slot.Value
                let state = prop.State
                collected.Add
                    { Target =
                        { Context = sprintf "zone '%s' prop '%s'" zoneName state.Base.Name
                          Parent = None
                          Assignments = state.Surfaces
                          Paint = state.Paints
                          Membership = propMembership prop }
                      Locator = PropLocator (zoneName, propRef (uint32 i) slot.Generation) }
            i <- i + 1
        for layer in Zone.captureLayers zone do
            let lookup = EnvironmentLayer.buildPartLookup layer
            let seen = System.Collections.Generic.HashSet<struct (string * int * int)>()
            let slots = layer.Parts.Slots
            let mutable k = 0
            while k < slots.Length do
                let slot = &slots.[k]
                if slot.Alive then
                    let part = slot.Value
                    let state = part.State
                    let key = struct (state.Base.Name, state.SubmeshIndex, state.SubmeshCount)
                    let resolution =
                        match EnvironmentLayer.partResolutionIn layer.Parts state.Base.Name state.SubmeshIndex state.SubmeshCount with
                        | EnvironmentLayer.Unique -> true
                        | EnvironmentLayer.Ambiguous | EnvironmentLayer.Missing -> false
                    if resolution && seen.Add key then
                        let assignments = EnvironmentLayer.assignmentsAt lookup state.Base.Name state.SubmeshIndex state.SubmeshCount
                        let paints, entryBefore = livePartPaint layer state
                        let context = sprintf "zone '%s' layer '%s' part '%s' (submeshes %d..%d)" zoneName layer.Name state.Base.Name state.SubmeshIndex (state.SubmeshIndex + state.SubmeshCount - 1)
                        collected.Add
                            { Target =
                                { Context = context
                                  Parent = Some layer.Settings.Shader
                                  Assignments = assignments
                                  Paint = paints
                                  Membership = partMembership layer part }
                              Locator = PartLocator (zoneName, layer.Id, state.Base.Name, state.SubmeshIndex, state.SubmeshCount, entryBefore) }
                k <- k + 1
            let unavailable = PaintRoles.Unavailable (sprintf "layer '%s' is not loaded" layer.Name)
            let addStored (name: string) (submeshIndex: int) (submeshCount: int) (paint: SplatMap.PaintSet) (entryPaint: SplatMap.PaintSet) =
                if seen.Add (struct (name, submeshIndex, submeshCount)) then
                    let assignments =
                        match Surface.findPart layer.Settings.PartSurfaces name submeshIndex submeshCount with
                        | ValueSome entry -> entry.Assignments
                        | ValueNone -> Surface.emptyAssignments
                    collected.Add
                        { Target =
                            { Context = sprintf "zone '%s' layer '%s' part '%s' (submeshes %d..%d)" zoneName layer.Name name submeshIndex (submeshIndex + submeshCount - 1)
                              Parent = Some layer.Settings.Shader
                              Assignments = assignments
                              Paint = paint
                              Membership = unavailable }
                          Locator = PartLocator (zoneName, layer.Id, name, submeshIndex, submeshCount, entryPaint) }
            for entry in layer.Settings.PartPaints do
                addStored entry.Name entry.SubmeshIndex entry.SubmeshCount entry.Paints entry.Paints
            for entry in layer.Settings.PartSurfaces do
                addStored entry.Name entry.SubmeshIndex entry.SubmeshCount Map.empty Map.empty
    List.ofSeq collected

let private scenarioAssetSubmeshes (assets: Assets.AssetManager) (assetId: string) : EnvironmentAsset.EnvironmentAsset option =
    match assets.Environments.TryGetValue assetId with
    | true, asset when EnvironmentAsset.isResident asset -> Some asset
    | _ -> None

let private scenarioPartMembership
    (layer: LayerTemplate)
    (assets: Assets.AssetManager option)
    (name: string)
    (submeshIndex: int)
    (submeshCount: int) : PaintRoles.MaterialMembership =
    let assetOpt = assets |> Option.bind (fun manager -> scenarioAssetSubmeshes manager layer.AssetId)
    let validRange (asset: EnvironmentAsset.EnvironmentAsset) =
        submeshIndex >= 0 && submeshCount > 0 && submeshIndex + submeshCount <= (EnvironmentAsset.submeshes asset).Length
    let residentOrUnavailable (asset: EnvironmentAsset.EnvironmentAsset) =
        if validRange asset && (EnvironmentAsset.tryPart asset submeshIndex submeshCount).IsSome then
            PaintRoles.Resident(EnvironmentAsset.submeshes asset, submeshIndex, submeshCount)
        else
            PaintRoles.Unavailable
                (sprintf "layer '%s' part '%s' (submeshes %d..%d) does not resolve to a part in asset '%s'"
                    layer.Name name submeshIndex (submeshIndex + submeshCount - 1) layer.AssetId)
    match layer.Link, assetOpt with
    | Linked, Some asset ->
        let matches =
            EnvironmentAsset.parts asset
            |> Array.filter (fun part -> part.Name = name && part.SubmeshIndex = submeshIndex && part.SubmeshCount = submeshCount)
        if matches.Length = 1 then residentOrUnavailable asset
        else
            PaintRoles.Unavailable
                (sprintf "layer '%s' part '%s' (submeshes %d..%d) is not uniquely present in asset '%s'"
                    layer.Name name submeshIndex (submeshIndex + submeshCount - 1) layer.AssetId)
    | Editable, Some asset ->
        let matches =
            layer.Parts
            |> Array.filter (fun part -> part.Base.Name = name && part.SubmeshIndex = submeshIndex && part.SubmeshCount = submeshCount)
        if matches.Length = 1 then residentOrUnavailable asset
        else
            PaintRoles.Unavailable
                (sprintf "layer '%s' part '%s' (submeshes %d..%d) is not uniquely present in the editable layer"
                    layer.Name name submeshIndex (submeshIndex + submeshCount - 1))
    | _, _ -> PaintRoles.Unavailable (sprintf "layer '%s' part geometry is not resident" layer.Name)

let private scenarioPropAsset (assets: Assets.AssetManager) (assetId: string option) : EnvironmentAsset.EnvironmentAsset option =
    match assetId with
    | None -> None
    | Some id ->
    match assets.Props.TryGetValue id with
    | true, asset when EnvironmentAsset.isResident asset -> Some asset
    | _ -> None

let private scenarioPartIdentities (layer: LayerTemplate) (assetOpt: EnvironmentAsset.EnvironmentAsset option) : (string * int * int) list =
    let collected = ResizeArray<string * int * int>()
    let seen = System.Collections.Generic.HashSet<struct (string * int * int)>()
    let add (name: string) (submeshIndex: int) (submeshCount: int) =
        if seen.Add (struct (name, submeshIndex, submeshCount)) then collected.Add(name, submeshIndex, submeshCount)
    match layer.Link with
    | Linked ->
        match assetOpt with
        | Some asset ->
            for part in EnvironmentAsset.parts asset do add part.Name part.SubmeshIndex part.SubmeshCount
        | None -> ()
    | Editable -> ()
    for state in layer.Parts do add state.Base.Name state.SubmeshIndex state.SubmeshCount
    for entry in layer.Settings.PartSurfaces do add entry.Name entry.SubmeshIndex entry.SubmeshCount
    for entry in layer.Settings.PartPaints do add entry.Name entry.SubmeshIndex entry.SubmeshCount
    List.ofSeq collected

let private samePropIdentity (a: PropState) (b: PropState) : bool =
    a.Base.Name = b.Base.Name && a.AssetId = b.AssetId

let private sameLayerIdentity (a: LayerTemplate) (b: LayerTemplate) : bool =
    a.Name = b.Name && a.AssetId = b.AssetId

let private sameLayerSurfaceSignature (a: LayerTemplate) (b: LayerTemplate) : bool =
    a.Settings.Shader = b.Settings.Shader
    && a.Settings.PartSurfaces = b.Settings.PartSurfaces
    && a.Settings.PartPaints = b.Settings.PartPaints

/// Match current placements to previous placements one-to-one: first by identity plus unchanged
/// content signature, then by occurrence order among remaining same-identity placements.
let private matchPreviousPlacements
    (sameIdentity: 'a -> 'a -> bool)
    (sameSignature: 'a -> 'a -> bool)
    (previous: 'a array)
    (current: 'a array) : 'a option array =
    let used = Array.zeroCreate<bool> previous.Length
    let matches = Array.create current.Length None
    for i in 0 .. current.Length - 1 do
        let currentItem = current.[i]
        let mutable j = 0
        let mutable found = false
        while not found && j < previous.Length do
            if not used.[j] && sameIdentity previous.[j] currentItem && sameSignature previous.[j] currentItem then
                matches.[i] <- Some previous.[j]
                used.[j] <- true
                found <- true
            j <- j + 1
    for i in 0 .. current.Length - 1 do
        if matches.[i].IsNone then
            let currentItem = current.[i]
            let mutable j = 0
            let mutable found = false
            while not found && j < previous.Length do
                if not used.[j] && sameIdentity previous.[j] currentItem then
                    matches.[i] <- Some previous.[j]
                    used.[j] <- true
                    found <- true
                j <- j + 1
    matches

let private matchPreviousProps (previous: PropState array) (current: PropState array) : PropState option array =
    matchPreviousPlacements samePropIdentity (fun a b -> a.Surfaces = b.Surfaces && a.Paints = b.Paints) previous current

let private matchPreviousLayers (previous: LayerTemplate array) (current: LayerTemplate array) : LayerTemplate option array =
    matchPreviousPlacements sameLayerIdentity sameLayerSurfaceSignature previous current

let private validateLiveRoleTargets (previousLibrary: ShaderLibrary.ShaderLibrary) (nextLibrary: ShaderLibrary.ShaderLibrary) (regions: (string * Zone.Zone) seq) : LiveRoleUpdate list * string list =
    let errors = ResizeArray<string>()
    let updates = ResizeArray<LiveRoleUpdate>()
    for item in liveTargets regions do
        match PaintRoles.validateLibraryRoleChange previousLibrary nextLibrary item.Target with
        | Error reason -> errors.Add reason
        | Ok result when result.Changed ->
            match item.Locator with
            | PropLocator (zoneName, ref) ->
                updates.Add(PropRoleUpdate (zoneName, ref, item.Target.Paint, result.UpdatedPaint))
            | PartLocator (zoneName, layerId, name, submeshIndex, submeshCount, entryBefore) ->
                updates.Add(PartRoleUpdate (zoneName, layerId, name, submeshIndex, submeshCount, entryBefore, result.UpdatedPaint))
        | Ok _ -> ()
    List.ofSeq updates, List.ofSeq errors

let private replacePartPaints (layer: LayerTemplate) (name: string) (submeshIndex: int) (submeshCount: int) (paints: SplatMap.PaintSet) : LayerTemplate =
    let existing = EnvironmentLayer.findPartPaint layer.Settings.PartPaints name submeshIndex submeshCount
    let partPaints =
        if Map.isEmpty paints then
            match existing with
            | ValueSome _ -> EnvironmentLayer.removePartPaint layer.Settings.PartPaints name submeshIndex submeshCount
            | ValueNone -> layer.Settings.PartPaints
        else
        let entry =
            match existing with
            | ValueSome current -> { current with Paints = paints }
            | ValueNone -> { Name = name; SubmeshIndex = submeshIndex; SubmeshCount = submeshCount; Paints = paints }
        EnvironmentLayer.upsertPartPaint layer.Settings.PartPaints entry
    { layer with Settings = { layer.Settings with PartPaints = partPaints } }

let private planScenarioContents
    (previousLibrary: ShaderLibrary.ShaderLibrary)
    (nextLibrary: ShaderLibrary.ShaderLibrary)
    (assets: Assets.AssetManager option)
    (scenarioName: string)
    (previousContents: ScenarioContents option)
    (contents: ScenarioContents) : ScenarioContents * bool * string list =
    let errors = ResizeArray<string>()
    let mutable changed = false

    let planProp (zoneName: string) (previousProp: PropState option) (prop: PropState) : PropState =
        let membership =
            match assets |> Option.bind (fun manager -> scenarioPropAsset manager prop.AssetId) with
            | Some asset -> PaintRoles.Resident(EnvironmentAsset.submeshes asset, 0, (EnvironmentAsset.submeshes asset).Length)
            | None -> PaintRoles.Unavailable "target geometry is not resident"
        let target : PaintRoles.RoleTarget =
            { Context = sprintf "scenario '%s' zone '%s' prop '%s'" scenarioName zoneName prop.Base.Name
              Parent = None
              Assignments = prop.Surfaces
              Paint = prop.Paints
              Membership = membership }
        let previousTarget : PaintRoles.RoleTarget option =
            previousProp
            |> Option.map (fun previousProp ->
                let previousMembership =
                    match assets |> Option.bind (fun manager -> scenarioPropAsset manager previousProp.AssetId) with
                    | Some asset -> PaintRoles.Resident(EnvironmentAsset.submeshes asset, 0, (EnvironmentAsset.submeshes asset).Length)
                    | None -> PaintRoles.Unavailable "target geometry is not resident"
                { Context = target.Context
                  Parent = None
                  Assignments = previousProp.Surfaces
                  Paint = previousProp.Paints
                  Membership = previousMembership })
        let result =
            match previousTarget with
            | Some before ->
                let sameTarget = before.Assignments = target.Assignments && before.Paint = target.Paint
                PaintRoles.validateTargetTransition previousLibrary nextLibrary sameTarget before target
            | None -> PaintRoles.validateTargetTransition nextLibrary nextLibrary false target target
        match result with
        | Error reason -> errors.Add reason; prop
        | Ok result when result.Changed ->
            changed <- true
            { prop with Paints = result.UpdatedPaint }
        | Ok _ -> prop

    let planLayer (zoneName: string) (previousLayer: LayerTemplate option) (layer: LayerTemplate) : LayerTemplate =
        let assetOpt = assets |> Option.bind (fun manager -> scenarioAssetSubmeshes manager layer.AssetId)
        let mutable current = layer
        for (name, submeshIndex, submeshCount) in scenarioPartIdentities layer assetOpt do
            let assignments =
                match Surface.findPart current.Settings.PartSurfaces name submeshIndex submeshCount with
                | ValueSome entry -> entry.Assignments
                | ValueNone -> Surface.emptyAssignments
            let stateOpt = current.Parts |> Array.tryFind (fun state -> state.Base.Name = name && state.SubmeshIndex = submeshIndex && state.SubmeshCount = submeshCount)
            let paint =
                match EnvironmentLayer.findPartPaint current.Settings.PartPaints name submeshIndex submeshCount with
                | ValueSome entry -> entry.Paints
                | ValueNone -> stateOpt |> Option.map (fun state -> state.Paints) |> Option.defaultValue Map.empty
            let membership = scenarioPartMembership layer assets name submeshIndex submeshCount
            let target : PaintRoles.RoleTarget =
                { Context = sprintf "scenario '%s' zone '%s' layer '%s' part '%s' (submeshes %d..%d)" scenarioName zoneName layer.Name name submeshIndex (submeshIndex + submeshCount - 1)
                  Parent = Some layer.Settings.Shader
                  Assignments = assignments
                  Paint = paint
                  Membership = membership }
            let previousTarget : PaintRoles.RoleTarget option =
                previousLayer
                |> Option.bind (fun prev ->
                    let previousAssignments =
                        match Surface.findPart prev.Settings.PartSurfaces name submeshIndex submeshCount with
                        | ValueSome entry -> Some entry.Assignments
                        | ValueNone -> None
                    let previousPaint =
                        match EnvironmentLayer.findPartPaint prev.Settings.PartPaints name submeshIndex submeshCount with
                        | ValueSome entry -> entry.Paints
                        | ValueNone ->
                            prev.Parts
                            |> Array.tryFind (fun state -> state.Base.Name = name && state.SubmeshIndex = submeshIndex && state.SubmeshCount = submeshCount)
                            |> Option.map (fun state -> state.Paints)
                            |> Option.defaultValue Map.empty
                    let previousMembership = scenarioPartMembership prev assets name submeshIndex submeshCount
                    previousAssignments
                    |> Option.map (fun previousAssignments ->
                        { Context = target.Context
                          Parent = Some prev.Settings.Shader
                          Assignments = previousAssignments
                          Paint = previousPaint
                          Membership = previousMembership }))
            let result =
                match previousTarget with
                | Some before ->
                    let sameTarget = before.Assignments = target.Assignments && before.Paint = target.Paint && before.Parent = target.Parent
                    PaintRoles.validateTargetTransition previousLibrary nextLibrary sameTarget before target
                | None -> PaintRoles.validateTargetTransition nextLibrary nextLibrary false target target
            match result with
            | Error reason -> errors.Add reason
            | Ok result when result.Changed ->
                changed <- true
                current <- replacePartPaints current name submeshIndex submeshCount result.UpdatedPaint
            | Ok _ -> ()
        current

    let planZone (zoneName: string) (zone: ScenarioZone) : ScenarioZone =
        let previousZone = previousContents |> Option.bind (fun prev -> match prev.Zones.TryGetValue zoneName with | true, value -> Some value | _ -> None)
        let previousProps = previousZone |> Option.map (fun prev -> prev.Staging.Props) |> Option.defaultValue [||]
        let propMatches = matchPreviousProps previousProps zone.Staging.Props
        let props = zone.Staging.Props |> Array.mapi (fun index prop -> planProp zoneName propMatches.[index] prop)
        let previousLayers = previousZone |> Option.map (fun prev -> prev.Staging.Layers) |> Option.defaultValue [||]
        let layerMatches = matchPreviousLayers previousLayers zone.Staging.Layers
        let layers = zone.Staging.Layers |> Array.mapi (fun index layer -> planLayer zoneName layerMatches.[index] layer)
        { zone with Staging = { zone.Staging with Props = props; Layers = layers } }

    let zones = contents.Zones |> Map.map (fun zoneName zone -> planZone zoneName zone)
    ({ contents with Zones = zones }, changed, List.ofSeq errors)

let private validateScenarioRoleTargets
    (previousLibrary: ShaderLibrary.ShaderLibrary)
    (nextLibrary: ShaderLibrary.ShaderLibrary)
    (previousRegistry: Registry)
    (registry: Registry)
    (assets: Assets.AssetManager option) : Registry * bool * string list =
    let errors = ResizeArray<string>()
    let mutable changed = false
    let mutable planned = registry
    for scenario in ScenarioRegistry.names registry do
        match ScenarioRegistry.tryContents scenario registry with
        | None -> ()
        | Some contents ->
        let previousContents = ScenarioRegistry.tryContents scenario previousRegistry
        let updated, scenarioChanged, scenarioErrors = planScenarioContents previousLibrary nextLibrary assets scenario previousContents contents
        for error in scenarioErrors do errors.Add error
        if scenarioChanged then
            changed <- true
            planned <- ScenarioRegistry.setContents scenario (Some updated) planned
    planned, changed, List.ofSeq errors

let private validateLiveTargetStates (library: ShaderLibrary.ShaderLibrary) (regions: (string * Zone.Zone) seq) : Result<unit, string> =
    let mutable failure = None
    for item in liveTargets regions do
        if failure.IsNone then
            match PaintRoles.validateTarget library item.Target with
            | Error reason -> failure <- Some reason
            | Ok () -> ()
    match failure with
    | Some reason -> Error reason
    | None -> Ok ()

let private validateScenarioTargetStates (previousLibrary: ShaderLibrary.ShaderLibrary option) (previousRegistry: Registry option) (library: ShaderLibrary.ShaderLibrary) (registry: Registry) (assets: Assets.AssetManager option) : Result<unit, string> =
    let mutable failure = None
    for scenario in ScenarioRegistry.names registry do
        if failure.IsNone then
            match ScenarioRegistry.tryContents scenario registry with
            | None -> ()
            | Some contents ->
            let previousContents = previousRegistry |> Option.bind (fun reg -> ScenarioRegistry.tryContents scenario reg)
            for KeyValue (zoneName, zone) in contents.Zones do
                let previousZone =
                    previousContents
                    |> Option.bind (fun prev -> match prev.Zones.TryGetValue zoneName with | true, value -> Some value | _ -> None)
                if failure.IsNone then
                    let previousProps = previousZone |> Option.map (fun prev -> prev.Staging.Props) |> Option.defaultValue [||]
                    let propMatches = matchPreviousProps previousProps zone.Staging.Props
                    for index in 0 .. zone.Staging.Props.Length - 1 do
                        let prop = zone.Staging.Props.[index]
                        if failure.IsNone then
                            let membership =
                                match assets |> Option.bind (fun manager -> scenarioPropAsset manager prop.AssetId) with
                                | Some asset -> PaintRoles.Resident(EnvironmentAsset.submeshes asset, 0, (EnvironmentAsset.submeshes asset).Length)
                                | None -> PaintRoles.Unavailable "target geometry is not resident"
                            let target : PaintRoles.RoleTarget =
                                { Context = sprintf "scenario '%s' zone '%s' prop '%s'" scenario zoneName prop.Base.Name
                                  Parent = None
                                  Assignments = prop.Surfaces
                                  Paint = prop.Paints
                                  Membership = membership }
                            let previousTarget = propMatches.[index]
                            let result =
                                match previousLibrary, previousTarget with
                                | Some prevLibrary, Some prev when prev.Surfaces = prop.Surfaces && prev.Paints = prop.Paints ->
                                    PaintRoles.validateLibraryRoleChange prevLibrary library target |> Result.map ignore
                                | _ -> PaintRoles.validateTarget library target
                            match result with
                            | Error reason -> failure <- Some reason
                            | Ok () -> ()
                    let previousLayers = previousZone |> Option.map (fun prev -> prev.Staging.Layers) |> Option.defaultValue [||]
                    let layerMatches = matchPreviousLayers previousLayers zone.Staging.Layers
                    for layerIndex in 0 .. zone.Staging.Layers.Length - 1 do
                        let layer = zone.Staging.Layers.[layerIndex]
                        if failure.IsNone then
                            let assetOpt = assets |> Option.bind (fun manager -> scenarioAssetSubmeshes manager layer.AssetId)
                            let previousLayer = layerMatches.[layerIndex]
                            for (name, submeshIndex, submeshCount) in scenarioPartIdentities layer assetOpt do
                                if failure.IsNone then
                                    let assignments =
                                        match Surface.findPart layer.Settings.PartSurfaces name submeshIndex submeshCount with
                                        | ValueSome entry -> entry.Assignments
                                        | ValueNone -> Surface.emptyAssignments
                                    let stateOpt = layer.Parts |> Array.tryFind (fun state -> state.Base.Name = name && state.SubmeshIndex = submeshIndex && state.SubmeshCount = submeshCount)
                                    let paint =
                                        match EnvironmentLayer.findPartPaint layer.Settings.PartPaints name submeshIndex submeshCount with
                                        | ValueSome entry -> entry.Paints
                                        | ValueNone -> stateOpt |> Option.map (fun state -> state.Paints) |> Option.defaultValue Map.empty
                                    let membership = scenarioPartMembership layer assets name submeshIndex submeshCount
                                    let target : PaintRoles.RoleTarget =
                                        { Context = sprintf "scenario '%s' zone '%s' layer '%s' part '%s' (submeshes %d..%d)" scenario zoneName layer.Name name submeshIndex (submeshIndex + submeshCount - 1)
                                          Parent = Some layer.Settings.Shader
                                          Assignments = assignments
                                          Paint = paint
                                          Membership = membership }
                                    let previousPart =
                                        previousLayer
                                        |> Option.bind (fun prev ->
                                            let prevAssignments =
                                                match Surface.findPart prev.Settings.PartSurfaces name submeshIndex submeshCount with
                                                | ValueSome entry -> Some entry.Assignments
                                                | ValueNone -> None
                                            let prevPaint =
                                                match EnvironmentLayer.findPartPaint prev.Settings.PartPaints name submeshIndex submeshCount with
                                                | ValueSome entry -> entry.Paints
                                                | ValueNone ->
                                                    prev.Parts
                                                    |> Array.tryFind (fun state -> state.Base.Name = name && state.SubmeshIndex = submeshIndex && state.SubmeshCount = submeshCount)
                                                    |> Option.map (fun state -> state.Paints)
                                                    |> Option.defaultValue Map.empty
                                            prevAssignments
                                            |> Option.map (fun pa -> pa, prevPaint, prev.Settings.Shader))
                                    let result =
                                        match previousLibrary, previousPart with
                                        | Some prevLibrary, Some (prevAssignments, prevPaint, prevShader)
                                            when prevAssignments = assignments && prevPaint = paint && prevShader = layer.Settings.Shader ->
                                            PaintRoles.validateLibraryRoleChange prevLibrary library target |> Result.map ignore
                                        | _ -> PaintRoles.validateTarget library target
                                    match result with
                                    | Error reason -> failure <- Some reason
                                    | Ok () -> ()
    match failure with
    | Some reason -> Error reason
    | None -> Ok ()

let planLibraryChangeWithPrevious (previousLibrary: ShaderLibrary.ShaderLibrary) (nextLibrary: ShaderLibrary.ShaderLibrary) (regions: (string * Zone.Zone) seq) (previousRegistry: Registry) (registry: Registry) (assets: Assets.AssetManager option) : Result<LibraryRolePlan, string> =
    let liveUpdates, liveErrors = validateLiveRoleTargets previousLibrary nextLibrary regions
    let scenarios, scenariosChanged, scenarioErrors = validateScenarioRoleTargets previousLibrary nextLibrary previousRegistry registry assets
    let errors = liveErrors @ scenarioErrors
    match errors with
    | [] ->
        Ok { LiveUpdates = liveUpdates; Scenarios = scenarios; ScenariosChanged = scenariosChanged }
    | _ -> Error (String.concat "; " errors)

/// Validate shared-edit role transitions and plan retained-role updates for live targets and
/// registered scenarios. Uses stored metadata; resident geometry narrows material membership.
let planLibraryChangeWith (previousLibrary: ShaderLibrary.ShaderLibrary) (nextLibrary: ShaderLibrary.ShaderLibrary) (regions: (string * Zone.Zone) seq) (registry: Registry) (assets: Assets.AssetManager option) : Result<LibraryRolePlan, string> =
    planLibraryChangeWithPrevious previousLibrary nextLibrary regions registry registry assets

let planLibraryChange (previousLibrary: ShaderLibrary.ShaderLibrary) (nextLibrary: ShaderLibrary.ShaderLibrary) (regions: (string * Zone.Zone) seq) (registry: Registry) (assets: Assets.AssetManager) : Result<LibraryRolePlan, string> =
    planLibraryChangeWith previousLibrary nextLibrary regions registry (Some assets)

/// Validate and plan live-target retained-role updates alone (no scenario templates).
let planLiveRoleUpdates (previousLibrary: ShaderLibrary.ShaderLibrary) (nextLibrary: ShaderLibrary.ShaderLibrary) (regions: (string * Zone.Zone) seq) : Result<LiveRoleUpdate list, string> =
    let updates, errors = validateLiveRoleTargets previousLibrary nextLibrary regions
    match errors with
    | [] -> Ok updates
    | _ -> Error (String.concat "; " errors)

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
                match resolveStaticChain library [ Some layer.Settings.Shader ] with
                | Ok _ -> ()
                | Error reason -> check (Error (sprintf "%s: %s" layerContext reason))
            for part in layer.Settings.PartSurfaces do
                let partContext = sprintf "%s part '%s' (submeshes %d..%d)" layerContext part.Name part.SubmeshIndex (part.SubmeshIndex + part.SubmeshCount - 1)
                check (validateLiveAssignments library partContext (Some layer.Settings.Shader) false part.Assignments)
        for _, prop in Zone.captureProps zone do
            let propContext = sprintf "zone '%s' prop '%s'" zoneName prop.Base.Name
            check (validateLiveAssignments library propContext None requireSelections prop.Surfaces)
        let actorSlots = zone.Actors.Slots
        for i in 0 .. actorSlots.Length - 1 do
            let slot = &actorSlots.[i]
            if slot.Alive then
                let actor = slot.Value.State
                let actorContext = sprintf "zone '%s' actor '%s' (placement %d)" zoneName actor.Base.Name i
                match actor.Shader with
                | None when requireSelections -> check (Error (sprintf "%s: no shader definition selected" actorContext))
                | None -> ()
                | Some reference ->
                    match ShaderLibrary.resolveActor library (Some reference) with
                    | Ok _ -> ()
                    | Error reason -> check (Error (sprintf "%s: %s" actorContext reason))
    if failure.IsNone then check (validateLiveTargetStates library regions)
    match failure with
    | Some reason -> Error reason
    | None -> Ok ()

/// Validate references/overrides in a registered scenario set (already structurally decoded).
let private validateRegistryCore (previousLibrary: ShaderLibrary.ShaderLibrary option) (previousRegistry: Registry option) (library: ShaderLibrary.ShaderLibrary) (registry: Registry) (assets: Assets.AssetManager option) : Result<unit, string> =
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
                        match resolveStaticChain library [ Some layer.Settings.Shader ] with
                        | Ok _ -> ()
                        | Error reason -> check (Error (sprintf "%s: %s" layerContext reason))
                    for part in layer.Settings.PartSurfaces do
                        let partContext = sprintf "%s part '%s' (submeshes %d..%d)" layerContext part.Name part.SubmeshIndex (part.SubmeshIndex + part.SubmeshCount - 1)
                        check (validateLiveAssignments library partContext (Some layer.Settings.Shader) false part.Assignments)
                for prop in zone.Staging.Props do
                    let propContext = sprintf "scenario '%s' zone '%s' prop '%s'" scenario zoneName prop.Base.Name
                    check (validateLiveAssignments library propContext None true prop.Surfaces)
                for i in 0 .. zone.Actors.Length - 1 do
                    let actor = zone.Actors.[i]
                    let actorContext = sprintf "scenario '%s' zone '%s' actor '%s' (placement %d)" scenario zoneName actor.Base.Name i
                    match actor.Shader with
                    | None -> check (Error (sprintf "%s: no shader definition selected" actorContext))
                    | Some reference ->
                        match ShaderLibrary.resolveActor library (Some reference) with
                        | Ok _ -> ()
                        | Error reason -> check (Error (sprintf "%s: %s" actorContext reason))
    if failure.IsNone then check (validateScenarioTargetStates previousLibrary previousRegistry library registry assets)
    match failure with
    | Some reason -> Error reason
    | None -> Ok ()

/// Validate references/overrides in a registered scenario set (already structurally decoded).
let validateRegistry (library: ShaderLibrary.ShaderLibrary) (registry: Registry) : Result<unit, string> =
    validateRegistryCore None None library registry None

/// Validate registered scenarios including resident source-asset material membership.
let validateRegistryWith (library: ShaderLibrary.ShaderLibrary) (registry: Registry) (assets: Assets.AssetManager) : Result<unit, string> =
    validateRegistryCore None None library registry (Some assets)

/// Validate an external reload's registry against the previously accepted library/assignments while
/// keeping strict validation for newly added or changed assignments.
let validateRegistryWithPrevious (previousLibrary: ShaderLibrary.ShaderLibrary) (nextLibrary: ShaderLibrary.ShaderLibrary) (previousRegistry: Registry) (registry: Registry) (assets: Assets.AssetManager) : Result<unit, string> =
    validateRegistryCore (Some previousLibrary) (Some previousRegistry) nextLibrary registry (Some assets)

/// Validate actor and project-default references against a candidate library. Unassigned live actors are
/// allowed; saved actors and an explicit default must resolve to a compatible definition.
let validateActorUses (library: ShaderLibrary.ShaderLibrary) (defaultActorShader: Surface.ActorShaderReference option) (regions: (string * Zone.Zone) seq) (registry: Registry) : Result<unit, string> =
    let mutable failure = None
    let check (result: Result<unit, string>) = if failure.IsNone then match result with Error reason -> failure <- Some reason | Ok () -> ()
    check (ShaderLibrary.validateDefaultActorShader library defaultActorShader)
    for zoneName, zone in regions do
        if failure.IsNone then
            let actorSlots = zone.Actors.Slots
            for i in 0 .. actorSlots.Length - 1 do
                let slot = &actorSlots.[i]
                if failure.IsNone && slot.Alive then
                    let actor = slot.Value.State
                    match actor.Shader with
                    | None -> ()
                    | Some reference ->
                        match ShaderLibrary.resolveActor library (Some reference) with
                        | Ok _ -> ()
                        | Error reason -> check (Error (sprintf "zone '%s' actor '%s' (placement %d): %s" zoneName actor.Base.Name i reason))
    for scenario in ScenarioRegistry.names registry do
        if failure.IsNone then
            match ScenarioRegistry.tryContents scenario registry with
            | None -> ()
            | Some contents ->
                for KeyValue (zoneName, zone) in contents.Zones do
                    if failure.IsNone then
                        for i in 0 .. zone.Actors.Length - 1 do
                            let actor = zone.Actors.[i]
                            let context = sprintf "scenario '%s' zone '%s' actor '%s' (placement %d)" scenario zoneName actor.Base.Name i
                            match actor.Shader with
                            | None -> check (Error (sprintf "%s: no shader definition selected" context))
                            | Some reference ->
                                match ShaderLibrary.resolveActor library (Some reference) with
                                | Ok _ -> ()
                                | Error reason -> check (Error (sprintf "%s: %s" context reason))
    match failure with
    | Some reason -> Error reason
    | None -> Ok ()

let private validateLibraryChangeCore (previousLibrary: ShaderLibrary.ShaderLibrary) (nextLibrary: ShaderLibrary.ShaderLibrary) (regions: (string * Zone.Zone) seq) (previousRegistry: Registry) (registry: Registry) (assets: Assets.AssetManager) (defaultActorShader: Surface.ActorShaderReference option) : Result<unit, string> =
    let changed = ShaderLibrary.changedDefinitions previousLibrary nextLibrary
    let planCheck () =
        match planLibraryChangeWithPrevious previousLibrary nextLibrary regions previousRegistry registry (Some assets) with
        | Error reason -> Error reason
        | Ok _ -> Ok ()
    if changed.IsEmpty then planCheck () else
    let changedPrograms = ShaderLibrary.changedPrograms previousLibrary nextLibrary
    match validateActorUses nextLibrary defaultActorShader regions registry with
    | Error reason -> Error reason
    | Ok () ->
    match validateLiveChange previousLibrary nextLibrary changedPrograms regions with
    | Error reason -> Error reason
    | Ok () ->
    match validateRegistryChange previousLibrary nextLibrary changedPrograms registry assets with
    | Error reason -> Error reason
    | Ok () -> planCheck ()

/// Validate a shared library change (edit or external reload) with one policy: only affected uses are
/// checked for references, overrides and parameter compatibility, known-target fade eligibility is
/// evaluated for live and registered resident targets, and actor/default references are checked whole.
/// Settings-only changes do not invalidate static eligibility and skip static resolution.
let validateLibraryChange (previousLibrary: ShaderLibrary.ShaderLibrary) (nextLibrary: ShaderLibrary.ShaderLibrary) (regions: (string * Zone.Zone) seq) (registry: Registry) (assets: Assets.AssetManager) (defaultActorShader: Surface.ActorShaderReference option) : Result<unit, string> =
    validateLibraryChangeCore previousLibrary nextLibrary regions registry registry assets defaultActorShader

/// Validate an external reload comparing the previous accepted registry/assignments with the incoming ones.
let validateLibraryChangeWithPrevious (previousLibrary: ShaderLibrary.ShaderLibrary) (nextLibrary: ShaderLibrary.ShaderLibrary) (regions: (string * Zone.Zone) seq) (previousRegistry: Registry) (registry: Registry) (assets: Assets.AssetManager) (defaultActorShader: Surface.ActorShaderReference option) : Result<unit, string> =
    validateLibraryChangeCore previousLibrary nextLibrary regions previousRegistry registry assets defaultActorShader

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

let private rewriteActorState (oldName: string) (newName: string) (state: ActorState) : ActorState =
    let shader = ShaderLibrary.rewriteActorReference oldName newName state.Shader
    if shader = state.Shader then state else { state with Shader = shader }

let private rewriteContents (oldName: string) (newName: string) (contents: ScenarioContents) : ScenarioContents =
    { contents with
        Zones =
            contents.Zones
            |> Map.map (fun _ zone ->
                { zone with
                    Staging = rewriteStaging oldName newName zone.Staging
                    Actors = zone.Actors |> Array.map (rewriteActorState oldName newName) }) }

/// Rewrite the project default actor shader reference for a rename.
let rewriteDefaultActorShader (oldName: string) (newName: string) (current: Surface.ActorShaderReference option) : Surface.ActorShaderReference option =
    ShaderLibrary.rewriteActorReference oldName newName current

/// Rewrite every reference in a registry, preserving order and contents.
let rewriteRegistry (oldName: string) (newName: string) (registry: Registry) : Registry =
    ScenarioRegistry.names registry
    |> List.fold (fun current name ->
        match ScenarioRegistry.tryContents name current with
        | Some contents -> ScenarioRegistry.setContents name (Some (rewriteContents oldName newName contents)) current
        | None -> current) registry

/// Rewrite every reference in a live zone's layers, props and actors. Renderers are refreshed by the caller.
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
    let actorSlots = zone.Actors.Slots
    for i in 0 .. actorSlots.Length - 1 do
        let slot = &actorSlots.[i]
        if slot.Alive then
            let a = &zone.Actors.Get { Index = uint32 i; Generation = slot.Generation }
            let state = rewriteActorState oldName newName a.State
            if state <> a.State then a <- { a with State = state }
