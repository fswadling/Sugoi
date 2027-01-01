module PaintRoles

// Channel declaration/role resolution, consumer summaries, map-role validation and stored-metadata
// role-change validation (spec 128, maps spec 132). Declarations come from `Ground` channel
// definitions: `Unused` declares nothing, so a channel no slot declares keeps the map's retained
// (possibly dormant) role. Extra maps are always physically Independent. Pure over authored
// values; no renderer residency is required beyond the material-membership evidence the caller
// can provide.

open System
open SplatMap

type ChannelConsumer =
    | TextureLayer of Slot : int * Resource : string
    | ScalarSetting of Slot : int * Setting : string * Zero : Surface.ScalarEndpoint * Full : float32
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

let allIndependentRoles : ChannelRoles =
    { Red = Independent; Green = Independent; Blue = Independent; Alpha = Independent }

let allIndependent = allIndependentRoles

// ── declarations across slots and maps ──

let private groundChannelName (ground: Surface.Ground) (map: PaintMapId) (channel: PaintChannel) : string option =
    match map with
    | Primary ->
        match Surface.channelDefinition ground.Channels channel with
        | Surface.Unused -> None
        | Surface.Blend (name, _) -> Some name
        | Surface.Independent name -> Some name
    | Extra id ->
        ground.ExtraMaps
        |> Array.tryFind (fun extra -> extra.Id = id)
        |> Option.bind (fun extra ->
            match channel with
            | Red -> extra.Channels.Red
            | Green -> extra.Channels.Green
            | Blue -> extra.Channels.Blue
            | Alpha -> extra.Channels.Alpha)

/// Role one slot's ground declares for a map/channel. `Unused` (and an absent extra lane) declares
/// nothing; an active extra lane is always Independent.
let private groundDeclaration (ground: Surface.Ground) (map: PaintMapId) (channel: PaintChannel) : ChannelRole option =
    match map with
    | Primary -> Surface.definitionRole (Surface.channelDefinition ground.Channels channel)
    | Extra _ -> groundChannelName ground map channel |> Option.map (fun _ -> Independent)

let private declarationRows (slots: (int * Surface.Ground) list) (map: PaintMapId) (channel: PaintChannel) : (int * ChannelRole) list =
    slots
    |> List.choose (fun (slot, ground) ->
        groundDeclaration ground map channel |> Option.map (fun role -> slot, role))

/// Declared role per channel, with `None` when no slot declares the channel. A conflict is an error.
let declaredRoles (slots: (int * Surface.Ground) list) (map: PaintMapId) : Result<ChannelRole option array, string> =
    let mutable failure = None
    let result = Array.zeroCreate<ChannelRole option> 4
    let mutable i = 0
    while failure.IsNone && i < 4 do
        let channel = channelOrder.[i]
        match declarationRows slots map channel with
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

/// Map role vector: active declarations override retained (possibly dormant) map roles; channels
/// with no declaration keep their retained role, or Blend when the target has no paint. Extra maps
/// are always physically Independent.
let targetRoleVector (slots: (int * Surface.Ground) list) (map: PaintMapId) (retained: ChannelRoles option) : Result<ChannelRoles, string> =
    match map with
    | Extra _ -> Ok allIndependentRoles
    | Primary ->
        match declaredRoles slots map with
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

/// Target role vector for a map (undeclared channels default to Blend).
let targetRoles (slots: (int * Surface.Ground) list) (map: PaintMapId) : Result<ChannelRoles, string> =
    targetRoleVector slots map None

let targetRolesWithRetained = targetRoleVector
let resolveTargetRoles = targetRoleVector
let dormantRoles (slots: (int * Surface.Ground) list) (map: PaintMapId) (retained: ChannelRoles) : Result<ChannelRoles, string> =
    targetRoleVector slots map (Some retained)

/// Channels with no declaration across the target's effective slots (dormant candidates).
let dormantChannels (slots: (int * Surface.Ground) list) (map: PaintMapId) : PaintChannel list =
    match declaredRoles slots map with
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

// ── stored retained role metadata ──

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

// ── consumers and per-map channel summaries ──

let hasTextureOn (ground: Surface.Ground) (channel: PaintChannel) : bool =
    (Surface.blendTexture (Surface.channelDefinition ground.Channels channel)).IsSome

/// Consumers for one slot: primary Blend textures, painted roughness/metallic bindings and all 21
/// painted grass bindings (including a disabled effect), each keyed by its PaintSource.
let consumersOf (slot: int) (ground: Surface.Ground) (effect: Grass.GrassEffect option) : (PaintSource * ChannelConsumer) list =
    let textures =
        Surface.channelDefinitions ground.Channels
        |> List.choose (fun (channel, definition) ->
            match definition with
            | Surface.Blend (_, Some texture) ->
                Some ({ Map = Primary; Channel = channel }, TextureLayer (slot, texture.Resource.Trim()))
            | _ -> None)
    let settings =
        [ for name, binding in [ "Roughness", ground.Roughness; "Metallic", ground.Metallic ] do
              match binding with
              | Some (PaintedValue (source, zero, full)) ->
                  yield source, ScalarSetting (slot, name, zero, full)
              | _ -> () ]
    let grass =
        match effect with
        | None -> []
        | Some effect ->
            [ for name, _, binding in Grass.bindingFields effect do
                  match binding with
                  | PaintedValue (source, zero, full) -> yield source, GrassSetting (slot, name, zero, full)
                  | ConstantValue _ -> () ]
    textures @ settings @ grass

let targetChannelsFor (map: PaintMapId) (slots: (int * Surface.Ground * Grass.GrassEffect option) list) : Result<TargetChannel array, string> =
    let groundSlots = slots |> List.map (fun (slot, ground, _) -> slot, ground)
    match targetRoles groundSlots map with
    | Error reason -> Error reason
    | Ok roles ->
        let channels =
            channelOrder
            |> Array.choose (fun channel ->
                let consumers =
                    slots
                    |> List.collect (fun (slot, ground, effect) ->
                        consumersOf slot ground effect
                        |> List.choose (fun (source, consumer) ->
                            if source.Map = map && source.Channel = channel then Some consumer else None))
                let names =
                    slots
                    |> List.choose (fun (_, ground, _) -> groundChannelName ground map channel)
                    |> List.distinct
                let declared = slots |> List.exists (fun (_, ground, _) -> (groundDeclaration ground map channel).IsSome)
                if declared || not consumers.IsEmpty then
                    Some
                        { Channel = channel
                          Role = roleOf channel roles
                          Names = names
                          Consumers = consumers
                          Used = not consumers.IsEmpty }
                else None)
        Ok channels

let targetChannels (slots: (int * Surface.Ground * Grass.GrassEffect option) list) : Result<TargetChannel array, string> =
    targetChannelsFor Primary slots

// ── effective material membership and stored targets ──

/// One effective slot definition for a target: either an actual submesh slot (resident) or a stored
/// assignment candidate (unavailable). `Slot` is the submesh index for resident slots, or the stored
/// material index (and -1 for the whole-object/inherited candidate) when membership is unavailable.
[<Struct>]
type EffectiveSlot =
    { Slot : int
      MaterialIndex : int
      Definition : string
      Ground : Surface.Ground option
      Grass : Grass.GrassEffect option }

type MaterialMembership =
    | Resident of Submeshes : EnvironmentAsset.LoadedSubmesh array * SubmeshIndex : int * SubmeshCount : int
    | Unavailable of Reason : string

/// One stored target as validation sees it: assignments, inherited parent (for an environment part),
/// stored paint and the material-membership evidence available without depending on residency.
type RoleTarget =
    { Context : string
      Parent : Surface.StaticAssignment option
      Assignments : Surface.Assignments
      Paint : SplatMap.PaintSet
      Membership : MaterialMembership }

type RoleValidationResult =
    { UpdatedPaint : SplatMap.PaintSet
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

let private slotAssignmentFor (assignments: Surface.Assignments) (materialIndex: int) : Surface.StaticAssignment option =
    match Surface.findSlot assignments materialIndex with
    | ValueSome slot -> Some slot.Assignment
    | ValueNone -> None

let private resolveEffective (library: ShaderLibrary.ShaderLibrary) (parent: Surface.StaticAssignment option) (whole: Surface.StaticAssignment option) (slot: Surface.StaticAssignment option) : string * Surface.Ground option * Grass.GrassEffect option =
    let chain =
        match parent with
        | Some layer -> [ slot; whole; Some layer ]
        | None -> [ slot; whole ]
    match ShaderLibrary.resolveChain library chain with
    | Error _ -> "", None, None
    | Ok resolved ->
        match resolved.Effective with
        | Surface.Static (Surface.Standard ground) -> resolved.Definition.Name, Some ground, None
        | Surface.Static (Surface.Grass (ground, effect)) -> resolved.Definition.Name, Some ground, Some effect
        | Surface.Static (Surface.Window _) | Surface.Actor Surface.AnimeActor -> resolved.Definition.Name, None, None

/// Actual effective slots for resident geometry, following material indices in the loaded submesh range.
let residentSlots
    (library: ShaderLibrary.ShaderLibrary)
    (parent: Surface.StaticAssignment option)
    (assignments: Surface.Assignments)
    (subs: EnvironmentAsset.LoadedSubmesh array)
    (submeshIndex: int)
    (submeshCount: int) : EffectiveSlot array =
    if isNull subs || submeshCount <= 0 then [||] else
    let last = min (subs.Length - 1) (submeshIndex + submeshCount - 1)
    [| for i in max 0 submeshIndex .. last ->
        let materialIndex = subs.[i].MaterialIndex
        let slot = slotAssignmentFor assignments materialIndex
        let definition, ground, grass = resolveEffective library parent assignments.Whole slot
        { Slot = i
          MaterialIndex = materialIndex
          Definition = definition
          Ground = ground
          Grass = grass } |]

/// Conservative candidate slots for unloaded/damaged/inactive targets: every stored slot override
/// plus the whole-object/inherited assignment for any material index not overridden.
let candidateSlots
    (library: ShaderLibrary.ShaderLibrary)
    (parent: Surface.StaticAssignment option)
    (assignments: Surface.Assignments) : EffectiveSlot array =
    let slots =
        assignments.Slots
        |> Array.map (fun slot ->
            let definition, ground, grass = resolveEffective library parent assignments.Whole (Some slot.Assignment)
            { Slot = slot.MaterialIndex
              MaterialIndex = slot.MaterialIndex
              Definition = definition
              Ground = ground
              Grass = grass })
    let wholeDefinition, wholeGround, wholeGrass = resolveEffective library parent assignments.Whole None
    let whole =
        { Slot = -1
          MaterialIndex = -1
          Definition = wholeDefinition
          Ground = wholeGround
          Grass = wholeGrass }
    Array.append slots [| whole |]

let effectiveSlots
    (library: ShaderLibrary.ShaderLibrary)
    (parent: Surface.StaticAssignment option)
    (assignments: Surface.Assignments)
    (membership: MaterialMembership) : EffectiveSlot array =
    match membership with
    | Resident (subs, submeshIndex, submeshCount) ->
        residentSlots library parent assignments subs submeshIndex submeshCount
    | Unavailable _ -> candidateSlots library parent assignments

let private describeSlot (slot: EffectiveSlot) : string =
    let name = if String.IsNullOrEmpty slot.Definition then "no shader" else sprintf "'%s'" slot.Definition
    if slot.Slot < 0 then sprintf "whole assignment (%s)" name else sprintf "slot %d (%s)" slot.Slot name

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
    let declared =
        slots
        |> Array.choose (fun slot ->
            match slot.Ground with
            | None -> None
            | Some ground ->
                groundDeclaration ground Primary channel |> Option.map (fun role -> slot, role))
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
    (map: PaintMapId)
    (currentRoles: ChannelRoles) : Result<ChannelRole array array, string> =
    match map with
    | Extra _ ->
        Ok [| [| Independent |]; [| Independent |]; [| Independent |]; [| Independent |] |]
    | Primary ->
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
                        match slot.Ground with
                        | None -> current
                        | Some ground ->
                            match groundDeclaration ground Primary channel with
                            | Some role -> role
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
            match slot.Ground with
            | Some ground when (groundDeclaration ground Primary channel).IsSome -> Some slot.Definition
            | _ -> None)
        |> Array.distinct
    if names.Length = 0 then "" else sprintf " in shader %s" (names |> Array.map (sprintf "'%s'") |> String.concat ", ")

/// Extra maps carry no Blend role metadata: every lane is physically Independent. Role changes are
/// never required there; any stale non-independent metadata is replaced without touching samples.
let private normalizeExtraRoles (paints: SplatMap.PaintSet) : SplatMap.PaintSet * bool =
    let mutable changed = false
    let normalized =
        Map.map (fun mapId paint ->
            match mapId with
            | Primary -> paint
            | Extra _ ->
                match paint with
                | SplatMap.Painted map when map.Roles <> allIndependentRoles ->
                    changed <- true
                    SplatMap.Painted { map with Roles = allIndependentRoles }
                | SplatMap.Damaged (reference, reason) when reference.Roles <> allIndependentRoles ->
                    changed <- true
                    SplatMap.Damaged ({ reference with Roles = allIndependentRoles }, reason)
                | other -> other) paints
    if changed then (normalized, true) else (paints, false)

/// Validate a transition between two libraries/assignments on one target. A primary role-changing
/// edit must prove every affected sample's Blend budget; damaged/unreadable primary paint or
/// unresolved candidate membership rejects the change. Extra-map entries keep independent roles and
/// never require a role change. Replacement of stored role metadata never touches samples.
let validateTargetTransition
    (previousLibrary: ShaderLibrary.ShaderLibrary)
    (nextLibrary: ShaderLibrary.ShaderLibrary)
    (allowAmbiguousUnchanged: bool)
    (before: RoleTarget)
    (after: RoleTarget) : Result<RoleValidationResult, string> =
    let beforeRoles = rolesOfPaint (Map.tryFind Primary before.Paint)
    let afterRoles = rolesOfPaint (Map.tryFind Primary after.Paint)
    match possibleRolesOf after.Context nextLibrary after Primary afterRoles with
    | Error reason -> Error reason
    | Ok newSets ->
    let oldSets =
        match possibleRolesOf before.Context previousLibrary before Primary beforeRoles with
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
                            match slot.Ground with
                            | None -> afterRole
                            | Some ground ->
                                match groundDeclaration ground Primary channel with
                                | Some role -> role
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
    let extras, extraChanged = normalizeExtraRoles after.Paint
    if changed.Count = 0 then
        Ok { UpdatedPaint = extras; Changed = extraChanged; Roles = afterRoles; ChangedChannels = [] }
    else
    let changedList = List.ofSeq changed
    let channelList = changedList |> List.map channelName |> String.concat ", "
    let definitions =
        changedList
        |> List.map (fun channel -> definitionNamesForChannel nextLibrary after channel)
        |> List.distinct
        |> String.concat ""
    match Map.tryFind Primary after.Paint with
    | None ->
        Ok { UpdatedPaint = extras; Changed = extraChanged; Roles = roles; ChangedChannels = changedList }
    | Some (SplatMap.Damaged (_, damageReason)) ->
        Error (sprintf "%s: channel %s%s cannot change role because paint is damaged (%s)" after.Context channelList definitions damageReason)
    | Some (SplatMap.Painted map) ->
        match blendBudgetViolation roles map with
        | Some sample ->
            Error (sprintf "%s: channel %s%s cannot change role: paint sample %d exceeds the 100%% Blend budget" after.Context channelList definitions sample)
        | None ->
            let updatedPrimary = SplatMap.Painted { map with Roles = roles }
            Ok { UpdatedPaint = Map.add Primary updatedPrimary extras; Changed = true; Roles = roles; ChangedChannels = changedList }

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
/// target role agreement, every map's own Blend budget and damaged reference metadata. Extra maps must
/// carry independent roles.
let validateTarget (library: ShaderLibrary.ShaderLibrary) (target: RoleTarget) : Result<unit, string> =
    match validateTargetTransition library library false target target with
    | Error reason -> Error reason
    | Ok _ ->
    let mutable failure = None
    for KeyValue (mapId, paint) in target.Paint do
        if failure.IsNone then
            let storedRoles =
                match paint with
                | SplatMap.Painted map -> map.Roles
                | SplatMap.Damaged (reference, _) -> reference.Roles
            let invalidExtra =
                match mapId with
                | Primary -> false
                | Extra _ -> storedRoles <> allIndependentRoles
            if invalidExtra then
                failure <- Some (sprintf "%s: map '%s' channels must all be Independent" target.Context (SplatMap.mapIdName mapId))
            else
            match paint with
            | SplatMap.Painted map ->
                let roles =
                    match mapId with
                    | Primary -> map.Roles
                    | Extra _ -> allIndependentRoles
                match validateMapAgainstRoles roles map with
                | Error reason -> failure <- Some (sprintf "%s: %s" target.Context reason)
                | Ok () -> ()
            | SplatMap.Damaged (reference, _) ->
                match validateReference reference with
                | Error reason -> failure <- Some (sprintf "%s: %s" target.Context reason)
                | Ok () -> ()
    match failure with
    | Some reason -> Error reason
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
