module PaintRoles

// Channel declaration/role resolution, consumer summaries, map-role validation and stored-metadata
// role-change validation (spec 128). Pure over authored values; no renderer residency is required
// beyond the material-membership evidence the caller can provide.

open System
open SplatMap
open Surface

type ChannelConsumer =
    | TextureLayer of Slot : int * Resource : string
    | ScalarSetting of Slot : int * Setting : string * Zero : ScalarEndpoint * Full : float32
    | GrassSetting of Slot : int * Setting : string * Zero : float32 * Full : float32

type TargetChannel =
    { Channel : PaintChannel
      Role : ChannelRole
      Names : string list
      Consumers : ChannelConsumer list
      Used : bool }

let channelOrder : PaintChannel array = [| Red; Green; Blue; Alpha |]

let roleName (role: ChannelRole) : string =
    match role with
    | Blend -> "Blend"
    | Independent -> "Independent"

/// Effective role declared by a layered definition (including an implicit texture Blend declaration).
let effectiveRole (layered: LayeredSurface) (channel: PaintChannel) : ChannelRole =
    match declarationFor layered channel with
    | Some declaration -> declaration.Role
    | None -> Blend

let private declarationRows (slots: (int * LayeredSurface) list) (channel: PaintChannel) : (int * ChannelRole) list =
    slots
    |> List.choose (fun (slot, layered) ->
        declarationFor layered channel |> Option.map (fun declaration -> slot, declaration.Role))

/// Combine declarations across effective slots. Returns the shared role vector or a conflict naming
/// the channel and the conflicting slot definitions.
let targetRoles (slots: (int * LayeredSurface) list) : Result<ChannelRoles, string> =
    let mutable failure = None
    let mutable roles = allBlendRoles
    for channel in channelOrder do
        if failure.IsNone then
            match declarationRows slots channel with
            | [] -> ()
            | (slot, role) :: rest ->
                match rest |> List.tryFind (fun (_, other) -> other <> role) with
                | Some (otherSlot, otherRole) ->
                    failure <-
                        Some (sprintf "channel %s has conflicting roles across slot %d (%s) and slot %d (%s)"
                                (channelName channel) slot (roleName role) otherSlot (roleName otherRole))
                | None -> roles <- withRole channel role roles
    match failure with
    | Some reason -> Error reason
    | None -> Ok roles

/// Declared role per channel, with `None` when no slot declares the channel. A conflict is an error.
let declaredRoles (slots: (int * LayeredSurface) list) : Result<ChannelRole option array, string> =
    let mutable failure = None
    let result = Array.zeroCreate<ChannelRole option> 4
    let mutable i = 0
    while failure.IsNone && i < 4 do
        let channel = channelOrder.[i]
        match declarationRows slots channel with
        | [] -> result.[i] <- None
        | (slot, role) :: rest ->
            match rest |> List.tryFind (fun (_, other) -> other <> role) with
            | Some (otherSlot, otherRole) ->
                failure <-
                    Some (sprintf "channel %s has conflicting roles across slot %d (%s) and slot %d (%s)"
                            (channelName channel) slot (roleName role) otherSlot (roleName otherRole))
            | None -> result.[i] <- Some role
        i <- i + 1
    match failure with
    | Some reason -> Error reason
    | None -> Ok result

/// Target role vector: active declarations override retained (possibly dormant) map roles; channels
/// with no declaration keep their retained role, or Blend when the target has no paint.
let targetRoleVector (slots: (int * LayeredSurface) list) (retained: ChannelRoles option) : Result<ChannelRoles, string> =
    match declaredRoles slots with
    | Error reason -> Error reason
    | Ok declared ->
        let baseline = defaultArg retained allBlendRoles
        let mutable roles = allBlendRoles
        for i in 0 .. 3 do
            let channel = channelOrder.[i]
            let role =
                match declared.[i] with
                | Some role -> role
                | None -> roleOf channel baseline
            roles <- withRole channel role roles
        Ok roles

let targetRolesWithRetained = targetRoleVector
let resolveTargetRoles = targetRoleVector
let dormantRoles (slots: (int * LayeredSurface) list) (retained: ChannelRoles) : Result<ChannelRoles, string> =
    targetRoleVector slots (Some retained)

/// Channels with no declaration across the target's effective slots (dormant candidates).
let dormantChannels (slots: (int * LayeredSurface) list) : PaintChannel list =
    match declaredRoles slots with
    | Error _ -> []
    | Ok declared ->
        [ for i in 0 .. 3 do
            if declared.[i].IsNone then yield channelOrder.[i] ]

/// Channels whose role differs between two vectors.
let changedRoleChannels (before: ChannelRoles) (after: ChannelRoles) : PaintChannel list =
    [ for channel in channelOrder do
        if roleOf channel before <> roleOf channel after then yield channel ]

let roleChanges (before: ChannelRoles) (after: ChannelRoles) : bool =
    not (List.isEmpty (changedRoleChannels before after))

let tryRolesOfPaint (paint: Paint option) : ChannelRoles option =
    match paint with
    | Some (SplatMap.Painted map) -> Some map.Roles
    | Some (SplatMap.Damaged (reference, _)) -> Some reference.Roles
    | None -> None

let rolesOfPaint (paint: Paint option) : ChannelRoles =
    match tryRolesOfPaint paint with
    | Some roles -> roles
    | None -> allBlendRoles

/// Replace only the retained role metadata of a paint value, leaving every stored sample untouched.
let paintWithRoles (roles: ChannelRoles) (paint: Paint option) : Paint option =
    match paint with
    | Some (SplatMap.Painted map) -> Some (SplatMap.Painted { map with Roles = roles })
    | Some (SplatMap.Damaged (reference, reason)) -> Some (SplatMap.Damaged ({ reference with Roles = roles }, reason))
    | None -> None

/// The first sample whose Blend-role bytes exceed the shared 255 budget.
let blendBudgetViolation (roles: ChannelRoles) (map: Map) : int option =
    SplatMap.blendBudgetViolation roles map

let mapWithinRoles (roles: ChannelRoles) (map: Map) : bool =
    (blendBudgetViolation roles map).IsNone

let validateMapAgainstRoles (roles: ChannelRoles) (map: Map) : Result<unit, string> =
    match validateLayout map.OriginX map.OriginZ map.ExtentX map.ExtentZ map.Width map.Height with
    | Error reason -> Error reason
    | Ok () ->
    if isNull map.Weights then Error "paint weights are missing"
    elif map.Weights.Length <> map.Width * map.Height * 4 then Error "paint weights length does not match dimensions"
    else
    match blendBudgetViolation roles map with
    | Some sample -> Error (sprintf "paint sample %d exceeds the Blend channel budget" sample)
    | None -> Ok ()

let validateMapRoles (map: Map) : Result<unit, string> =
    validateMap map

let mapFitsRoles = mapWithinRoles
let validateRoleBudget = validateMapAgainstRoles
let blendSumAt (roles: ChannelRoles) (map: Map) (sample: int) : int =
    if isNull map.Weights || sample < 0 || sample * 4 + 3 >= map.Weights.Length then 0 else
    let offset = sample * 4
    let mutable sum = 0
    if roles.Red = Blend then sum <- sum + int map.Weights.[offset]
    if roles.Green = Blend then sum <- sum + int map.Weights.[offset + 1]
    if roles.Blue = Blend then sum <- sum + int map.Weights.[offset + 2]
    if roles.Alpha = Blend then sum <- sum + int map.Weights.[offset + 3]
    sum

/// Consumers for one definition: texture layers and scalar bindings.
let consumersOfWithLighting (lighting: Surface.Lighting) (slot: int) (layered: LayeredSurface) : (PaintChannel * ChannelConsumer) list =
    let textures =
        layeredChannels layered
        |> List.map (fun (channel, texture) -> channel, TextureLayer (slot, texture.Resource.Trim()))
    let settings =
        match lighting with
        | Surface.Cel -> []
        | Surface.Pbr ->
        [ for name, binding in [ "Roughness", layered.Roughness; "Metallic", layered.Metallic ] do
              match binding with
              | Some (ScalarBinding.Painted (channel, zero, full)) ->
                  yield channel, ScalarSetting (slot, name, zero, full)
              | _ -> () ]
    let grass =
        match layered.Grass with
        | None -> []
        | Some effect ->
            [ for name, binding in [ "Density", effect.Density; "Height", effect.Height; "Width", effect.Width; "Curvature", effect.Curvature; "Variation", effect.Variation; "WindResponse", effect.WindResponse ] do
                  match binding with
                  | Grass.Painted (channel, zero, full) -> yield channel, GrassSetting (slot, name, zero, full)
                  | Grass.Constant _ -> () ]
    textures @ settings @ grass

let consumersOf (slot: int) (layered: LayeredSurface) : (PaintChannel * ChannelConsumer) list =
    consumersOfWithLighting Surface.Pbr slot layered

let targetChannelsWith (slots: (int * LayeredSurface * Surface.Lighting) list) : Result<TargetChannel array, string> =
    let plain = slots |> List.map (fun (slot, layered, _) -> slot, layered)
    match targetRoles plain with
    | Error reason -> Error reason
    | Ok roles ->
        let channels =
            channelOrder
            |> Array.choose (fun channel ->
                let consumers =
                    slots
                    |> List.collect (fun (slot, layered, lighting) ->
                        consumersOfWithLighting lighting slot layered
                        |> List.filter (function (c, _) -> c = channel)
                        |> List.map snd)
                let names =
                    slots
                    |> List.choose (fun (_, layered, _) -> declarationFor layered channel |> Option.map (fun declaration -> declaration.Name))
                    |> List.distinct
                let declared = slots |> List.exists (fun (_, layered, _) -> (declarationFor layered channel).IsSome)
                if declared || not consumers.IsEmpty then
                    Some
                        { Channel = channel
                          Role = roleOf channel roles
                          Names = names
                          Consumers = consumers
                          Used = not consumers.IsEmpty }
                else None)
        Ok channels

let targetChannels (slots: (int * LayeredSurface) list) : Result<TargetChannel array, string> =
    targetChannelsWith (slots |> List.map (fun (slot, layered) -> slot, layered, Surface.Pbr))

// ── Effective material membership and stored targets ──

/// One effective slot definition for a target: either an actual submesh slot (resident) or a stored
/// assignment candidate (unavailable). `Slot` is the submesh index for resident slots, or the stored
/// material index (and -1 for the whole-object/inherited candidate) when membership is unavailable.
[<Struct>]
type EffectiveSlot =
    { Slot : int
      MaterialIndex : int
      Definition : string
      Layered : LayeredSurface option }

type MaterialMembership =
    | Resident of Submeshes : EnvironmentAsset.LoadedSubmesh array * SubmeshIndex : int * SubmeshCount : int
    | Unavailable of Reason : string

/// One stored target as validation sees it: assignments, inherited parent (for an environment part),
/// stored paint and the material-membership evidence available without depending on residency.
type RoleTarget =
    { Context : string
      Parent : Surface.ShaderAssignment option
      Assignments : Surface.Assignments
      Paint : SplatMap.Paint option
      Membership : MaterialMembership }

type RoleValidationResult =
    { UpdatedPaint : SplatMap.Paint option
      Changed : bool
      Roles : ChannelRoles
      ChangedChannels : PaintChannel list }

/// Distinct material indices actually used by a resident submesh range.
let submeshMaterialIndices (subs: EnvironmentAsset.LoadedSubmesh array) (submeshIndex: int) (submeshCount: int) : int array =
    if isNull subs || submeshCount <= 0 then [||] else
    let last = min (subs.Length - 1) (submeshIndex + submeshCount - 1)
    let collected = ResizeArray<int>()
    for i in max 0 submeshIndex .. last do
        if not (List.contains subs.[i].MaterialIndex (List.ofSeq collected)) then collected.Add subs.[i].MaterialIndex
    collected.ToArray()

let residentMaterialIndices = submeshMaterialIndices

let private slotAssignmentFor (assignments: Surface.Assignments) (materialIndex: int) : Surface.ShaderAssignment option =
    match Surface.findSlot assignments materialIndex with
    | ValueSome slot -> Some slot.Assignment
    | ValueNone -> None

let private resolveEffective (library: ShaderLibrary.ShaderLibrary) (parent: Surface.ShaderAssignment option) (whole: Surface.ShaderAssignment option) (slot: Surface.ShaderAssignment option) : string * LayeredSurface option =
    let chain =
        match parent with
        | Some layer -> [ slot; whole; Some layer ]
        | None -> [ slot; whole ]
    match ShaderLibrary.resolveChain library chain with
    | Error _ -> "", None
    | Ok resolved ->
        match resolved.Effective.Surface with
        | Surface.Layered layered -> resolved.Definition.Name, Some layered
        | _ -> resolved.Definition.Name, None

/// Actual effective slots for resident geometry, following material indices in the loaded submesh range.
let residentSlots
    (library: ShaderLibrary.ShaderLibrary)
    (parent: Surface.ShaderAssignment option)
    (assignments: Surface.Assignments)
    (subs: EnvironmentAsset.LoadedSubmesh array)
    (submeshIndex: int)
    (submeshCount: int) : EffectiveSlot array =
    if isNull subs || submeshCount <= 0 then [||] else
    let last = min (subs.Length - 1) (submeshIndex + submeshCount - 1)
    [| for i in max 0 submeshIndex .. last ->
        let materialIndex = subs.[i].MaterialIndex
        let slot = slotAssignmentFor assignments materialIndex
        let definition, layered = resolveEffective library parent assignments.Whole slot
        { Slot = i
          MaterialIndex = materialIndex
          Definition = definition
          Layered = layered } |]

/// Conservative candidate slots for unloaded/damaged/inactive targets: every stored slot override
/// plus the whole-object/inherited assignment for any material index not overridden.
let candidateSlots
    (library: ShaderLibrary.ShaderLibrary)
    (parent: Surface.ShaderAssignment option)
    (assignments: Surface.Assignments) : EffectiveSlot array =
    let slots =
        assignments.Slots
        |> Array.map (fun slot ->
            let definition, layered = resolveEffective library parent assignments.Whole (Some slot.Assignment)
            { Slot = slot.MaterialIndex
              MaterialIndex = slot.MaterialIndex
              Definition = definition
              Layered = layered })
    let wholeDefinition, wholeLayered = resolveEffective library parent assignments.Whole None
    let whole =
        { Slot = -1
          MaterialIndex = -1
          Definition = wholeDefinition
          Layered = wholeLayered }
    Array.append slots [| whole |]

let effectiveSlots
    (library: ShaderLibrary.ShaderLibrary)
    (parent: Surface.ShaderAssignment option)
    (assignments: Surface.Assignments)
    (membership: MaterialMembership) : EffectiveSlot array =
    match membership with
    | Resident (subs, submeshIndex, submeshCount) ->
        residentSlots library parent assignments subs submeshIndex submeshCount
    | Unavailable _ -> candidateSlots library parent assignments

let private describeSlot (slot: EffectiveSlot) : string =
    let name = if String.IsNullOrEmpty slot.Definition then "no shader" else sprintf "'%s'" slot.Definition
    if slot.Slot < 0 then sprintf "whole assignment (%s)" name else sprintf "slot %d (%s)" slot.Slot name

let hasTextureOn (layered: LayeredSurface) (channel: PaintChannel) : bool =
    match channel with
    | Red -> layered.Red.IsSome
    | Green -> layered.Green.IsSome
    | Blue -> layered.Blue.IsSome
    | Alpha -> layered.Alpha.IsSome

let private distinctRoles (roles: ChannelRole seq) : ChannelRole array =
    let mutable blend = false
    let mutable independent = false
    for role in roles do
        match role with
        | Blend -> blend <- true
        | Independent -> independent <- true
    let result = ResizeArray<ChannelRole>()
    if blend then result.Add Blend
    if independent then result.Add Independent
    result.ToArray()

let private sameRoles (a: ChannelRole array) (b: ChannelRole array) : bool =
    a.Length = b.Length && Array.forall2 (=) a b

let private roleSetsForChannel (context: string) (slots: EffectiveSlot array) (channel: PaintChannel) (currentRole: ChannelRole) : Result<ChannelRole array, string> =
    let textureViolation =
        slots
        |> Array.tryPick (fun slot ->
            match slot.Layered with
            | Some layered when hasTextureOn layered channel && (declarationFor layered channel |> Option.exists (fun declaration -> declaration.Role <> Blend)) -> Some slot
            | _ -> None)
    match textureViolation with
    | Some slot -> Error (sprintf "%s: channel %s texture layer in %s requires a Blend role" context (channelName channel) (describeSlot slot))
    | None ->
    let declared =
        slots
        |> Array.choose (fun slot ->
            match slot.Layered with
            | None -> None
            | Some layered ->
            match declarationFor layered channel with
            | None -> None
            | Some declaration -> Some (slot, declaration.Role))
    match declared with
    | [||] -> Ok [| currentRole |]
    | entries ->
        let roles = distinctRoles (entries |> Array.map snd)
        if roles.Length > 1 then
            let firstSlot, firstRole = entries.[0]
            let secondSlot, secondRole = entries |> Array.find (fun (_, role) -> role <> firstRole)
            Error (sprintf "%s: channel %s has conflicting roles across %s (%s) and %s (%s)"
                    context (channelName channel) (describeSlot firstSlot) (roleName firstRole) (describeSlot secondSlot) (roleName secondRole))
        else Ok roles

let private possibleRolesOf
    (context: string)
    (library: ShaderLibrary.ShaderLibrary)
    (target: RoleTarget)
    (currentRoles: ChannelRoles) : Result<ChannelRole array array, string> =
    match target.Membership with
    | Resident (subs, submeshIndex, submeshCount) ->
        let slots = residentSlots library target.Parent target.Assignments subs submeshIndex submeshCount
        let mutable failure = None
        let result = Array.zeroCreate<ChannelRole array> 4
        let mutable i = 0
        while failure.IsNone && i < 4 do
            let channel = channelOrder.[i]
            let current = roleOf channel currentRoles
            match roleSetsForChannel context slots channel current with
            | Error reason -> failure <- Some reason
            | Ok roles -> result.[i] <- roles
            i <- i + 1
        match failure with
        | Some reason -> Error reason
        | None -> Ok result
    | Unavailable _ ->
        let candidates = candidateSlots library target.Parent target.Assignments
        let result = Array.zeroCreate<ChannelRole array> 4
        for i in 0 .. 3 do
            let channel = channelOrder.[i]
            let current = roleOf channel currentRoles
            let roles =
                candidates
                |> Array.map (fun slot ->
                    match slot.Layered with
                    | None -> current
                    | Some layered ->
                    match declarationFor layered channel with
                    | Some declaration -> declaration.Role
                    | None -> current)
            let distinct = distinctRoles roles
            result.[i] <- if distinct.Length = 0 then [| current |] else distinct
        Ok result

let private membershipReason (membership: MaterialMembership) : string =
    match membership with
    | Resident _ -> "resident"
    | Unavailable reason -> reason

let private definitionNamesForChannel (library: ShaderLibrary.ShaderLibrary) (target: RoleTarget) (channel: PaintChannel) : string =
    let slots =
        match target.Membership with
        | Resident (subs, submeshIndex, submeshCount) -> residentSlots library target.Parent target.Assignments subs submeshIndex submeshCount
        | Unavailable _ -> candidateSlots library target.Parent target.Assignments
    let names =
        slots
        |> Array.choose (fun slot ->
            match slot.Layered with
            | Some layered when (declarationFor layered channel).IsSome -> Some slot.Definition
            | _ -> None)
        |> Array.distinct
    if names.Length = 0 then "" else sprintf " in shader %s" (names |> Array.map (sprintf "'%s'") |> String.concat ", ")

/// Validate a transition between two libraries/assignments on one target. A role-changing edit must
/// prove every affected sample's Blend budget; damaged/unreadable paint or unresolved candidate
/// membership rejects the change. Non-role edits remain allowed when candidate roles are unchanged.
let validateTargetTransition
    (previousLibrary: ShaderLibrary.ShaderLibrary)
    (nextLibrary: ShaderLibrary.ShaderLibrary)
    (allowAmbiguousUnchanged: bool)
    (before: RoleTarget)
    (after: RoleTarget) : Result<RoleValidationResult, string> =
    let beforeRoles = rolesOfPaint before.Paint
    let afterRoles = rolesOfPaint after.Paint
    match possibleRolesOf after.Context nextLibrary after afterRoles with
    | Error reason -> Error reason
    | Ok newSets ->
    let oldSets =
        match possibleRolesOf before.Context previousLibrary before beforeRoles with
        | Ok value -> value
        | Error _ -> newSets
    let mutable failure = None
    let mutable roles = afterRoles
    let changed = ResizeArray<PaintChannel>()
    let mutable i = 0
    while failure.IsNone && i < 4 do
        let channel = channelOrder.[i]
        let oldSet = oldSets.[i]
        let newSet = newSets.[i]
        let beforeRole = roleOf channel beforeRoles
        let afterRole = roleOf channel afterRoles
        let candidateRolesUnchanged =
            match before.Membership, after.Membership with
            | Unavailable _, Unavailable _ ->
                let entriesOf (library: ShaderLibrary.ShaderLibrary) (target: RoleTarget) =
                    candidateSlots library target.Parent target.Assignments
                    |> Array.map (fun slot ->
                        let role =
                            match slot.Layered with
                            | None -> afterRole
                            | Some layered ->
                                match declarationFor layered channel with
                                | Some declaration -> declaration.Role
                                | None -> afterRole
                        slot.Slot, role)
                let beforeEntries = entriesOf previousLibrary before
                let afterEntries = entriesOf nextLibrary after
                beforeEntries.Length = afterEntries.Length
                && Array.forall2 (fun (beforeSlot, beforeRole) (afterSlot, afterRole) -> beforeSlot = afterSlot && beforeRole = afterRole) beforeEntries afterEntries
            | _ -> sameRoles oldSet newSet
        if newSet.Length > 1 then
            if not allowAmbiguousUnchanged || not candidateRolesUnchanged then
                failure <-
                    Some (sprintf "%s: channel %s%s cannot change role: material-membership-unavailable (%s; candidates disagree)"
                            after.Context (channelName channel) (definitionNamesForChannel nextLibrary after channel) (membershipReason after.Membership))
        else
            let next = newSet.[0]
            if next <> afterRole then
                changed.Add channel
                roles <- withRole channel next roles
        i <- i + 1
    match failure with
    | Some reason -> Error reason
    | None ->
    if changed.Count = 0 then
        Ok { UpdatedPaint = after.Paint; Changed = false; Roles = afterRoles; ChangedChannels = [] }
    else
    let changedList = List.ofSeq changed
    let channelList = changedList |> List.map channelName |> String.concat ", "
    let definitions =
        changedList
        |> List.map (fun channel -> definitionNamesForChannel nextLibrary after channel)
        |> List.distinct
        |> String.concat ""
    match after.Paint with
    | None ->
        Ok { UpdatedPaint = None; Changed = false; Roles = roles; ChangedChannels = changedList }
    | Some (SplatMap.Damaged (_, damageReason)) ->
        Error (sprintf "%s: channel %s%s cannot change role because paint is damaged (%s)" after.Context channelList definitions damageReason)
    | Some (SplatMap.Painted map) ->
        match blendBudgetViolation roles map with
        | Some sample ->
            Error (sprintf "%s: channel %s%s cannot change role: paint sample %d exceeds the 100%% Blend budget" after.Context channelList definitions sample)
        | None ->
            Ok { UpdatedPaint = Some (SplatMap.Painted { map with Roles = roles }); Changed = true; Roles = roles; ChangedChannels = changedList }

/// Validate a shared library change on one stored target.
let validateLibraryRoleChange
    (previousLibrary: ShaderLibrary.ShaderLibrary)
    (nextLibrary: ShaderLibrary.ShaderLibrary)
    (target: RoleTarget) : Result<RoleValidationResult, string> =
    validateTargetTransition previousLibrary nextLibrary true target target

/// Validate an assignment/parent change on one live target. Ambiguous candidate membership is always
/// rejected because the edit changes which candidate assignments can apply.
let validateAssignmentRoleChange
    (library: ShaderLibrary.ShaderLibrary)
    (before: RoleTarget)
    (after: RoleTarget) : Result<RoleValidationResult, string> =
    let sameAssignment = before.Parent = after.Parent && before.Assignments = after.Assignments
    validateTargetTransition library library sameAssignment before after

/// Validate a target's stored state against the current library (used for registration/reload checks):
/// target role agreement and the stored map's own Blend budget.
let validateTarget (library: ShaderLibrary.ShaderLibrary) (target: RoleTarget) : Result<unit, string> =
    match validateTargetTransition library library false target target with
    | Error reason -> Error reason
    | Ok _ ->
    match target.Paint with
    | Some (SplatMap.Painted map) ->
        match validateMapAgainstRoles map.Roles map with
        | Error reason -> Error (sprintf "%s: %s" target.Context reason)
        | Ok () -> Ok ()
    | Some (SplatMap.Damaged (reference, _)) ->
        match validateReference reference with
        | Error reason -> Error (sprintf "%s: %s" target.Context reason)
        | Ok () -> Ok ()
    | None -> Ok ()

/// Human-readable channel label list for diagnostics.
let channelListLabel (channels: PaintChannel list) : string =
    channels |> List.map channelName |> String.concat ", "

// ── convenience aliases used by callers and tests ──

let rolesForTarget = targetRoleVector
let targetSummaries = targetChannels
let targetConsumers = consumersOf
let materialCandidates = candidateSlots
let residentMembership = submeshMaterialIndices
let mapRolesValid = mapWithinRoles
let validateRoleChange = validateTargetTransition
let effectiveRoles = targetRoleVector
let retainedRoles = targetRoleVector
let paintRoles = rolesOfPaint
let blendBudget = blendBudgetViolation
