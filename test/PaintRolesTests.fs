module PaintRolesTests

open System
open Xunit
open SplatMap
open Surface
open PaintRoles
open TestSupport

// Channel roles are more common in this suite than the Surface channel-definition cases.
let private Blend = ChannelRole.Blend
let private Independent = ChannelRole.Independent

let private layered (textures: (PaintChannel * string) list) (declarations: TestSupport.Declaration array) (roughness: ScalarBinding option) (metallic: ScalarBinding option) : Ground =
    let map =
        textures
        |> List.map (fun (channel, resource) -> channel, ({ Resource = resource; TileMetres = 1.0f } : LayeredTexture))
        |> Map.ofList
    TestSupport.layeredSurface ImportedBase map declarations roughness metallic

let private libraryOf (definitions: (string * Ground) list) : ShaderLibrary.ShaderLibrary =
    definitions
    |> List.fold (fun library (name, surface) -> addLayeredDefinition name (TestSupport.standardProgram surface) library) ShaderLibrary.empty

let private resident (subs: EnvironmentAsset.LoadedSubmesh array) (paint: SplatMap.Paint option) (shaderName: string) : RoleTarget =
    { Context = "zone 'start' prop 'prop'"
      Parent = None
      Assignments = { Whole = Some (TestSupport.testAssignment shaderName); Slots = [||] }
      Paint = TestSupport.paintSetOf paint
      Membership = Resident(subs, 0, subs.Length) }

let private unavailable (paint: SplatMap.Paint option) (whole: string) (slots: (int * string) array) : RoleTarget =
    { Context = "zone 'start' layer 'L' part 'wall'"
      Parent = None
      Assignments =
        { Whole = Some (TestSupport.testAssignment whole)
          Slots = slots |> Array.map (fun (index, name) -> { MaterialIndex = index; Assignment = TestSupport.testAssignment name }) }
      Paint = TestSupport.paintSetOf paint
      Membership = Unavailable "layer 'L' is not loaded" }

// ── target channel resolution ──

[<Fact>]
let ``target roles agree across slots or report conflicting slots`` () =
    let red = TestSupport.declaration Red "Dirt" Blend
    let blue = TestSupport.declaration Blue "Polish" Independent
    let blueConflict = TestSupport.declaration Blue "Moss" Blend
    let a = TestSupport.noTextureLayered [| red; blue |] None None
    let b = TestSupport.noTextureLayered [| red; blue |] None None
    match PaintRoles.targetRoles [ 0, a; 1, b ] Primary with
    | Error reason -> Assert.Fail reason
    | Ok roles ->
        Assert.Equal(Independent, roleOf Blue roles)
        Assert.Equal(Blend, roleOf Red roles)
        Assert.Equal(allBlendRoles, withRole Blue Blend roles)
    let conflicting = TestSupport.noTextureLayered [| red; blueConflict |] None None
    match PaintRoles.targetRoles [ 0, a; 1, conflicting ] Primary with
    | Ok _ -> Assert.Fail "conflicting slot roles must be rejected"
    | Error reason ->
        Assert.Contains("Blue", reason)
        Assert.Contains("slot 0", reason)
        Assert.Contains("slot 1", reason)
        Assert.Contains("Independent", reason)
        Assert.Contains("Blend", reason)
    Assert.True(PaintRoles.declaredRoles [ 0, a; 1, conflicting ] Primary |> Result.isError)

[<Fact>]
let ``target channels report consumers labels settings and exclude declared-but-unused`` () =
    let surface =
        layered
            [ Red, "dirt" ]
            [| TestSupport.declaration Blue "Polish" Independent
               TestSupport.declaration Alpha "Metal" Independent
               TestSupport.declaration Green "Unused" Blend |]
            (Some (PaintedValue (TestSupport.primarySource Blue, OriginalMaterial, 0.2f)))
            (Some (PaintedValue (TestSupport.primarySource Alpha, Explicit 0.0f, 1.0f)))
    match PaintRoles.targetChannelsFor Primary [ 0, surface, None ] with
    | Error reason -> Assert.Fail reason
    | Ok channels ->
        Assert.Equal(4, channels.Length)
        let red = channels |> Array.find (fun c -> c.Channel = Red)
        Assert.Equal(Blend, red.Role)
        Assert.Equal<string list>([ "Red" ], red.Names)
        Assert.True(red.Used)
        Assert.Equal<ChannelConsumer list>([ TextureLayer(0, "dirt") ], red.Consumers)
        let blue = channels |> Array.find (fun c -> c.Channel = Blue)
        Assert.Equal(Independent, blue.Role)
        Assert.Equal<string list>([ "Polish" ], blue.Names)
        Assert.True(blue.Used)
        Assert.Equal<ChannelConsumer list>([ ScalarSetting(0, "Roughness", OriginalMaterial, 0.2f) ], blue.Consumers)
        let alpha = channels |> Array.find (fun c -> c.Channel = Alpha)
        Assert.Equal<ChannelConsumer list>([ ScalarSetting(0, "Metallic", Explicit 0.0f, 1.0f) ], alpha.Consumers)
        let green = channels |> Array.find (fun c -> c.Channel = Green)
        Assert.Equal<string list>([ "Unused" ], green.Names)
        Assert.False(green.Used)
        Assert.Empty(green.Consumers)
        Assert.True(PaintRoles.consumersOf 0 surface None |> List.exists (fun (source, _) -> source = TestSupport.primarySource Red))
        Assert.True(PaintRoles.hasTextureOn surface Red)
        Assert.False(PaintRoles.hasTextureOn surface Blue)
    // Channels neither declared nor consumed are not reported at all.
    let onlyTexture = layered [ Red, "dirt" ] [||] None None
    match PaintRoles.targetChannelsFor Primary [ 0, onlyTexture, None ] with
    | Error reason -> Assert.Fail reason
    | Ok channels -> Assert.Equal<PaintChannel array>([| Red |], channels |> Array.map (fun c -> c.Channel))

[<Fact>]
let ``target role vector retains dormant roles while active declarations override`` () =
    let surface = TestSupport.noTextureLayered [| TestSupport.declaration Blue "Polish" Independent |] None None
    let retained = rolesOf Independent Blend Independent Blend
    match PaintRoles.targetRoleVector [ 0, surface ] Primary (Some retained) with
    | Error reason -> Assert.Fail reason
    | Ok roles ->
        // Dormant Red keeps its retained Independent role; Blue's declaration overrides retained.
        Assert.Equal(Independent, roleOf Red roles)
        Assert.Equal(Independent, roleOf Blue roles)
        Assert.Equal(Blend, roleOf Green roles)
        Assert.Equal(Blend, roleOf Alpha roles)
    match PaintRoles.targetRoleVector [ 0, surface ] Primary None with
    | Error reason -> Assert.Fail reason
    | Ok roles -> Assert.Equal(Independent, roleOf Blue roles)
    Assert.Equal<PaintChannel list>([ Red; Green; Alpha ], PaintRoles.dormantChannels [ 0, surface ] Primary)
    Assert.Equal<PaintChannel list>([ Blue ], PaintRoles.changedRoleChannels allBlendRoles (rolesOf Blend Blend Independent Blend))
    Assert.True(PaintRoles.roleChanges allBlendRoles (rolesOf Blend Blend Independent Blend))
    Assert.False(PaintRoles.roleChanges allBlendRoles allBlendRoles)

// ── map role validation and retained role payloads ──

[<Fact>]
let ``role budget validation identifies the first violating sample and role conversion`` () =
    let map = mapWith 2 1 [| 100uy; 150uy; 0uy; 0uy; 200uy; 100uy; 0uy; 0uy |] (rolesOf Independent Blend Blend Blend)
    let independentRed = rolesOf Independent Blend Blend Blend
    Assert.True(PaintRoles.mapWithinRoles independentRed map)
    Assert.Equal(150, PaintRoles.blendSumAt independentRed map 0)
    Assert.Equal(100, PaintRoles.blendSumAt independentRed map 1)
    Assert.Equal(None, PaintRoles.blendBudgetViolation independentRed map)
    Assert.Equal(Some 1, PaintRoles.blendBudgetViolation allBlendRoles map)
    Assert.Equal(250, PaintRoles.blendSumAt allBlendRoles map 0)
    Assert.Equal(300, PaintRoles.blendSumAt allBlendRoles map 1)
    match PaintRoles.validateMapAgainstRoles allBlendRoles map with
    | Error reason ->
        Assert.Contains("Blend", reason)
        Assert.Contains("1", reason)
    | Ok () -> Assert.Fail "sample 1 exceeds the Blend budget"
    Assert.Equal(Ok (), PaintRoles.validateMapAgainstRoles independentRed map)
    Assert.True(PaintRoles.validateMapRoles { map with Roles = allBlendRoles } |> Result.isError)
    Assert.True(PaintRoles.validateMapRoles map |> Result.isOk)

[<Fact>]
let ``paintWithRoles updates only retained role metadata`` () =
    let map = mapWith 1 1 [| 10uy; 20uy; 30uy; 40uy |] allBlendRoles
    let roles = rolesOf Blend Blend Independent Blend
    match PaintRoles.paintWithRoles roles (Some (SplatMap.Painted map)) with
    | Some (SplatMap.Painted updated) ->
        Assert.Equal(roles, updated.Roles)
        Assert.Equal<byte array>(map.Weights, updated.Weights)
    | _ -> Assert.Fail "expected the painted map to keep its bytes"
    let damaged : Reference =
        { Hash = System.String('a', 64)
          OriginX = 0.0f; OriginZ = 0.0f; ExtentX = 1.0f; ExtentZ = 1.0f
          Width = 1; Height = 1; Roles = allBlendRoles }
    match PaintRoles.paintWithRoles roles (Some (SplatMap.Damaged (damaged, "missing"))) with
    | Some (SplatMap.Damaged (updated, reason)) ->
        Assert.Equal(roles, updated.Roles)
        Assert.Equal("missing", reason)
    | _ -> Assert.Fail "expected the damaged reference to keep its reason"
    Assert.Equal(None, PaintRoles.paintWithRoles roles None)
    Assert.Equal(allBlendRoles, PaintRoles.rolesOfPaint (Some (SplatMap.Painted map)))
    Assert.Equal(allBlendRoles, PaintRoles.rolesOfPaint None)

// ── stored-metadata role transitions and material membership ──

[<Fact>]
let ``library role change preserves bytes when within budget and rejects over budget`` () =
    let blueIndependent = TestSupport.noTextureLayered [| TestSupport.declaration Blue "Polish" Independent |] None None
    let blueBlend = TestSupport.noTextureLayered [| TestSupport.declaration Blue "Moss" Blend |] None None
    let previous = libraryOf [ "L", blueIndependent ]
    let next = libraryOf [ "L", blueBlend ]
    let subs : EnvironmentAsset.LoadedSubmesh array = [| { triangleSubmesh () with MaterialIndex = 0 } |]
    let map = mapWith 1 1 [| 100uy; 0uy; 100uy; 0uy |] (rolesOf Blend Blend Independent Blend)
    match PaintRoles.validateLibraryRoleChange previous next (resident subs (Some (SplatMap.Painted map)) "L") with
    | Error reason -> Assert.Fail reason
    | Ok result ->
        Assert.True(result.Changed)
        Assert.Equal<PaintChannel list>([ Blue ], result.ChangedChannels)
        Assert.Equal(Blend, roleOf Blue result.Roles)
        match TestSupport.paintOf result.UpdatedPaint with
        | Some (SplatMap.Painted updated) ->
            Assert.Equal<byte array>(map.Weights, updated.Weights)
            Assert.Equal(Blend, updated.Roles.Blue)
        | _ -> Assert.Fail "expected updated role metadata on the painted map"
    let overMap = mapWith 1 1 [| 100uy; 0uy; 200uy; 0uy |] (rolesOf Blend Blend Independent Blend)
    match PaintRoles.validateLibraryRoleChange previous next (resident subs (Some (SplatMap.Painted overMap)) "L") with
    | Ok _ -> Assert.Fail "an over-budget Independent->Blend conversion must be rejected"
    | Error reason ->
        Assert.Contains("prop", reason)
        Assert.Contains("Blue", reason)
        Assert.Contains("Blend budget", reason)
        Assert.Contains("sample", reason)
    // Damaged paint refuses a role-changing edit but allows a non-role edit.
    let damaged : Reference =
        { Hash = System.String('b', 64)
          OriginX = 0.0f; OriginZ = 0.0f; ExtentX = 1.0f; ExtentZ = 1.0f
          Width = 1; Height = 1; Roles = rolesOf Blend Blend Independent Blend }
    let damagedTarget = resident subs (Some (SplatMap.Damaged (damaged, "payload is missing"))) "L"
    match PaintRoles.validateLibraryRoleChange previous next damagedTarget with
    | Error reason -> Assert.Contains("damaged", reason)
    | Ok _ -> Assert.Fail "a damaged map must reject a role change"
    match PaintRoles.validateLibraryRoleChange previous previous damagedTarget with
    | Error reason -> Assert.Fail reason
    | Ok result -> Assert.False(result.Changed)

[<Fact>]
let ``material membership resident excludes inert whole assignment while unloaded candidates disagree`` () =
    let aOld = TestSupport.noTextureLayered [| TestSupport.declaration Blue "A" Independent |] None None
    let aNew = TestSupport.noTextureLayered [| TestSupport.declaration Blue "A" Blend |] None None
    let b = TestSupport.noTextureLayered [| TestSupport.declaration Blue "B" Independent |] None None
    let previous = libraryOf [ "A", aOld; "B", b ]
    let next = libraryOf [ "A", aNew; "B", b ]
    let map = mapWith 1 1 [| 0uy; 0uy; 200uy; 0uy |] (rolesOf Blend Blend Independent Blend)
    // Candidate membership: whole A and slot 0 B now disagree on Blue.
    let unloaded = unavailable (Some (SplatMap.Painted map)) "A" [| 0, "B" |]
    match PaintRoles.validateLibraryRoleChange previous next unloaded with
    | Ok _ -> Assert.Fail "unresolved candidate membership must reject the role change"
    | Error reason ->
        Assert.Contains("material-membership-unavailable", reason)
        Assert.Contains("Blue", reason)
        Assert.Contains("candidates disagree", reason)
    // A resident target whose only actual material index is covered by the slot override has A inert.
    let subs : EnvironmentAsset.LoadedSubmesh array = [| { triangleSubmesh () with MaterialIndex = 0 } |]
    let residentTarget =
        { Context = "zone 'start' prop 'prop'"
          Parent = None
          Assignments = unloaded.Assignments
          Paint = TestSupport.paintSetOf (Some (SplatMap.Painted map))
          Membership = Resident(subs, 0, 1) }
    match PaintRoles.validateLibraryRoleChange previous next residentTarget with
    | Error reason -> Assert.Fail reason
    | Ok result -> Assert.False(result.Changed)
    // Candidate disagreement across two stored slot overrides also rejects.
    let three = libraryOf [ "A", aOld; "B", b; "C", aNew ]
    let prevThree = libraryOf [ "A", aOld; "B", b; "C", aOld ]
    let candidateThree = unavailable (Some (SplatMap.Painted map)) "B" [| 0, "C" |]
    match PaintRoles.validateLibraryRoleChange prevThree three candidateThree with
    | Error reason -> Assert.Contains("material-membership-unavailable", reason)
    | Ok _ -> Assert.Fail "disagreeing candidates must reject"
    // Duplicate material indices collapse.
    let dupSubs : EnvironmentAsset.LoadedSubmesh array =
        [| { triangleSubmesh () with MaterialIndex = 0 }
           { triangleSubmesh () with MaterialIndex = 0 }
           { triangleSubmesh () with MaterialIndex = 1 } |]
    Assert.Equal<int array>([| 0; 1 |], PaintRoles.submeshMaterialIndices dupSubs 0 3)

[<Fact>]
let ``validateTarget checks slot agreement stored budget and damaged reference metadata`` () =
    let blueIndependent = TestSupport.noTextureLayered [| TestSupport.declaration Blue "Polish" Independent |] None None
    let blueBlend = TestSupport.noTextureLayered [| TestSupport.declaration Blue "Moss" Blend |] None None
    let library = libraryOf [ "Ind", blueIndependent; "Blend", blueBlend ]
    let subs : EnvironmentAsset.LoadedSubmesh array =
        [| { triangleSubmesh () with MaterialIndex = 0 }
           { triangleSubmesh () with MaterialIndex = 1 } |]
    let conflicting =
        { Context = "zone 'start' prop 'conflict'"
          Parent = None
          Assignments =
            { Whole = Some (TestSupport.testAssignment "Ind")
              Slots = [| { MaterialIndex = 1; Assignment = TestSupport.testAssignment "Blend" } |] }
          Paint = Map.empty
          Membership = Resident(subs, 0, 2) }
    match PaintRoles.validateTarget library conflicting with
    | Ok () -> Assert.Fail "conflicting slot roles must be rejected"
    | Error reason ->
        Assert.Contains("Blue", reason)
        Assert.Contains("conflicting roles", reason)
    let badMap = mapWith 1 1 [| 200uy; 200uy; 0uy; 0uy |] allBlendRoles
    let one : EnvironmentAsset.LoadedSubmesh array = [| { triangleSubmesh () with MaterialIndex = 0 } |]
    match PaintRoles.validateTarget library (resident one (Some (SplatMap.Painted badMap)) "Ind") with
    | Ok () -> Assert.Fail "a stored map exceeding the Blend budget must be rejected"
    | Error reason ->
        Assert.Contains("prop", reason)
        Assert.Contains("Blend budget", reason)
    let invalidReference : Reference =
        { Hash = System.String('c', 64)
          OriginX = 0.0f; OriginZ = 0.0f; ExtentX = 1.0f; ExtentZ = 1.0f
          Width = 0; Height = 1; Roles = allBlendRoles }
    match PaintRoles.validateTarget (libraryOf [ "Blend", blueBlend ]) (resident one (Some (SplatMap.Damaged (invalidReference, "damaged"))) "Blend") with
    | Ok () -> Assert.Fail "a damaged reference with invalid metadata must be rejected"
    | Error reason -> Assert.Contains("dimensions", reason)

[<Fact>]
let ``unloaded candidate role validation compares assignment identities not role sets`` () =
    let red role name = TestSupport.noTextureLayered [| TestSupport.declaration Red name role |] None None
    let previous = libraryOf [ "Whole", red Blend "Dirt"; "SlotA", red Independent "Polish"; "SlotB", red Independent "Polish2" ]
    let next = libraryOf [ "Whole", red Blend "Dirt"; "SlotA", red Blend "Polish"; "SlotB", red Independent "Polish2" ]
    let target =
        { Context = "zone 'start' layer 'L' part 'wall'"
          Parent = None
          Assignments =
            { Whole = Some (TestSupport.testAssignment "Whole")
              Slots =
                [| { MaterialIndex = 0; Assignment = TestSupport.testAssignment "SlotA" }
                   { MaterialIndex = 1; Assignment = TestSupport.testAssignment "SlotB" } |] }
          Paint = Map.empty
          Membership = Unavailable "layer 'L' is not loaded" }
    match PaintRoles.validateLibraryRoleChange previous next target with
    | Ok _ -> Assert.Fail "a slot role change must not be hidden by an unchanged set of candidate roles"
    | Error reason ->
        Assert.Contains("material-membership-unavailable", reason)
        Assert.Contains("Red", reason)
    // A label-only change keeps every assignment identity's role and is accepted.
    let relabelled = libraryOf [ "Whole", red Blend "Dirt"; "SlotA", red Independent "PolishRenamed"; "SlotB", red Independent "Polish2" ]
    match PaintRoles.validateLibraryRoleChange previous relabelled target with
    | Ok result -> Assert.False(result.Changed)
    | Error reason -> Assert.Fail reason

[<Fact>]
let ``pbr consumer summaries include active bindings and preserve declarations`` () =
    let surface =
        TestSupport.noTextureLayered
            [| TestSupport.declaration Blue "Polish" Independent |]
            (Some (PaintedValue (TestSupport.primarySource Blue, Explicit 0.0f, 0.2f)))
            None
    match PaintRoles.targetChannelsFor Primary [ 0, surface, None ] with
    | Error reason -> Assert.Fail reason
    | Ok channels ->
        let blue = channels |> Array.find (fun channel -> channel.Channel = Blue)
        Assert.True(blue.Used)
        Assert.Single(blue.Consumers) |> ignore
        Assert.Equal<string list>([ "Polish" ], blue.Names)
    // An Unused channel declares nothing: no role, no name and no consumer on an untouched map.
    let unusedSurface =
        TestSupport.noTextureLayered [||] None None
    match PaintRoles.targetChannelsFor Primary [ 0, unusedSurface, None ] with
    | Error reason -> Assert.Fail reason
    | Ok channels -> Assert.Empty channels

[<Fact>]
let ``incoming replacement paint keeps its dormant channel roles`` () =
    let blue = TestSupport.noTextureLayered [| TestSupport.declaration Blue "Polish" Independent |] None None
    let library = libraryOf [ "L", blue ]
    let map =
        TestSupport.mapWith 1 1 [| 0uy; 0uy; 10uy; 0uy |]
            (TestSupport.rolesOf Independent Independent Independent Independent)
    let before : RoleTarget =
        { Context = "scenario 'Intro' zone 'start' prop 'p'"
          Parent = None
          Assignments = { Whole = Some (TestSupport.testAssignment "L"); Slots = [||] }
          Paint = Map.empty
          Membership = Unavailable "target geometry is not resident" }
    let after = { before with Paint = TestSupport.paintSetOf (Some (SplatMap.Painted map)) }
    match PaintRoles.validateTargetTransition library library true before after with
    | Error reason -> Assert.Fail reason
    | Ok result ->
        Assert.Equal(Independent, result.Roles.Red)
        Assert.Equal(Independent, result.Roles.Blue)
        match TestSupport.paintOf result.UpdatedPaint with
        | Some (SplatMap.Painted updated) ->
            Assert.Equal(Independent, updated.Roles.Red)
            Assert.Equal(Independent, updated.Roles.Blue)
        | _ -> Assert.Fail "incoming painted map must be retained"

[<Fact>]
let ``an existing conflicting assignment can be repaired by the proposed assignment`` () =
    let red name role = TestSupport.noTextureLayered [| TestSupport.declaration Red name role |] None None
    let library = libraryOf [ "Blend", red "Dirt" Blend; "Ind", red "Polish" Independent ]
    let subs : EnvironmentAsset.LoadedSubmesh array =
        [| { triangleSubmesh () with MaterialIndex = 0 }
           { triangleSubmesh () with MaterialIndex = 1 } |]
    let map = mapWith 1 1 [| 60uy; 0uy; 0uy; 0uy |] allBlendRoles
    let conflicting : RoleTarget =
        { Context = "zone 'start' prop 'legacy'"
          Parent = None
          Assignments =
            { Whole = Some (TestSupport.testAssignment "Blend")
              Slots = [| { MaterialIndex = 1; Assignment = TestSupport.testAssignment "Ind" } |] }
          Paint = TestSupport.paintSetOf (Some (SplatMap.Painted map))
          Membership = Resident(subs, 0, subs.Length) }
    let repaired =
        { conflicting with
            Assignments =
                { Whole = Some (TestSupport.testAssignment "Blend")
                  Slots = [| { MaterialIndex = 1; Assignment = TestSupport.testAssignment "Blend" } |] } }
    match PaintRoles.validateAssignmentRoleChange library conflicting repaired with
    | Error reason -> Assert.Fail reason
    | Ok result ->
        Assert.Equal(Blend, result.Roles.Red)
        match TestSupport.paintOf result.UpdatedPaint with
        | Some (SplatMap.Painted updated) -> Assert.Equal<byte array>(map.Weights, updated.Weights)
        | _ -> Assert.Fail "repair must preserve the stored paint"

[<Fact>]
let ``grass painted settings are listed as consumers for a disabled effect`` () =
    let effect =
        { Grass.defaultEffect with
            Enabled = false
            Density = PaintedValue (TestSupport.primarySource Red, 0.0f, 400.0f)
            Height = PaintedValue (TestSupport.primarySource Red, 0.1f, 0.7f) }
    let ground = TestSupport.grassGround ImportedBase [| TestSupport.declaration Red "Density" Independent |]
    let consumers = PaintRoles.consumersOf 0 ground (Some effect)
    Assert.Contains((TestSupport.primarySource Red, PaintRoles.GrassSetting (0, "density", 0.0f, 400.0f)), consumers)
    Assert.Contains((TestSupport.primarySource Red, PaintRoles.GrassSetting (0, "height", 0.1f, 0.7f)), consumers)
    match PaintRoles.targetChannelsFor Primary [ 0, ground, Some effect ] with
    | Ok channels ->
        let red = channels |> Array.find (fun channel -> channel.Channel = Red)
        Assert.True(red.Used)
        Assert.Contains(PaintRoles.GrassSetting (0, "density", 0.0f, 400.0f), red.Consumers)
    | Error reason -> Assert.Fail reason
