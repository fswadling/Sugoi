module PaintTargetTests

open System.Numerics
open Xunit
open Entity
open PaintTarget
open SplatMap
open TestSupport

let private firstPart (layer: Entity.EnvironmentLayer) : Entity.Prop =
    let mutable found = None
    layer.Parts.IteriAlive (fun _ _ part -> if found.IsNone then found <- Some part)
    found.Value

let private installedRig (asset: EnvironmentAsset.EnvironmentAsset) =
    let assets = managerWith [] [] [ "env", asset ]
    let shared = headlessSharedWith assets
    let zone = newZone ()
    let mutable state = stateWithZone zone
    let layerId = installLinked zone state.Physics assets "env" "env"
    shared, state, zone, layerId, (Zone.tryLayer zone layerId).Value

[<Fact>]
let ``target keys distinguish zone prop and part identities`` () =
    let ref = propRef 3u 1u
    let propKey = targetKey 7UL (PropScope ref)
    let partKey = targetKey 7UL (PartScope (2u, "wall", 0, 1))
    let renamed = targetKey 7UL (PartScope (2u, "wall2", 0, 1))
    Assert.NotEqual(propKey, partKey)
    Assert.NotEqual(partKey, renamed)
    Assert.Equal(propKey, targetKey 7UL (PropScope ref))
    Assert.NotEqual(propKey, targetKey 8UL (PropScope ref))

[<Fact>]
let ``ambiguous environment parts refuse a unique paint target`` () =
    let asset =
        residentAsset "env" [| triangleSubmesh () |]
            [| environmentPart "window" 0 1; environmentPart "window" 0 1 |]
    let _, _, zone, _, layer = installedRig asset
    let part = firstPart layer
    match partTargetWith zone.Library zone.Instance layer part with
    | Error reason -> Assert.Contains("ambiguous", reason)
    | Ok _ -> Assert.Fail "an ambiguous part must not produce a paint target"

[<Fact>]
let ``unique visible environment part resolves a target and part paint stays in layer settings`` () =
    let _, _, zone, layerId, layer = installedRig (roomAsset ())
    let part = firstPart layer
    match partTargetWith zone.Library zone.Instance layer part with
    | Error reason -> Assert.Fail reason
    | Ok target ->
        Assert.Equal(part.State.Base.Name, target.Name)
        Assert.StartsWith("e|", target.Key)
        Assert.True(Map.isEmpty part.State.Paints)
        let map = emptyMap 2 1
        let updated = withPartPaint part.State.Base.Name part.State.SubmeshIndex part.State.SubmeshCount (TestSupport.paintSetOf (Some (SplatMap.Painted map))) layer.Settings
        let entry = EnvironmentLayer.findPartPaint updated.PartPaints part.State.Base.Name part.State.SubmeshIndex part.State.SubmeshCount
        Assert.True(entry.IsSome)
        let resolved = paintOfPart updated part.State.Base.Name part.State.SubmeshIndex part.State.SubmeshCount
        Assert.Equal(Some (SplatMap.Painted map), Map.tryFind SplatMap.Primary resolved)
        Assert.True(Map.isEmpty (paintOfProp part.State))
        let cleared = withPartPaint part.State.Base.Name part.State.SubmeshIndex part.State.SubmeshCount Map.empty updated
        Assert.Empty(cleared.PartPaints)

[<Fact>]
let ``part target uses renderer world matrix for rotated parts in non-uniform layers`` () =
    let _, _, zone, _, layer = installedRig (roomAsset ())
    let slots = layer.Parts.Slots
    let mutable index = -1
    for i in 0 .. slots.Length - 1 do
        if index < 0 && slots.[i].Alive then index <- i
    Assert.True(index >= 0)
    let handle : SlotMap.Handle = { Index = uint32 index; Generation = slots.[index].Generation }
    let part = layer.Parts.Get handle
    let rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, System.MathF.PI / 4.0f)
    let orientation = Matrix4x4.CreateRotationX(0.35f)
    let updatedPart =
        { part with
            State = { part.State with Base = { part.State.Base with Transform = { part.State.Base.Transform with Rotation = rotation } } }
            Renderer = { part.Renderer with OrientationMatrix = orientation } }
    let placedLayer =
        { layer with
            Placement =
                { layer.Placement with
                    Scale = Vector3(2.0f, 1.0f, 1.0f) } }
    match partTargetWith zone.Library zone.Instance placedLayer updatedPart with
    | Error reason -> Assert.Fail reason
    | Ok target ->
        let expected =
            Entity.modelMatrix (Entity.effectiveTransform updatedPart)
            * updatedPart.Renderer.OrientationMatrix
            * Entity.modelMatrix placedLayer.Placement
        Assert.Equal(expected, target.WorldTransform)
        Assert.True(abs (target.WorldTransform.GetDeterminant()) > 0.0f)

[<Fact>]
let ``prop target uses renderer world matrix including asset orientation`` () =
    let asset = crateAsset ()
    let orientation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.7f)
    let renderer = EnvironmentRender.create asset orientation 0 1 bounds
    let prop : Entity.Prop =
        { State =
            { Base = { (entity "crate") with Transform = { transformIdentity with Position = Vector3(2.0f, 0.0f, -1.0f); Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.4f) } }
              AssetId = Some "crate"
              SubmeshIndex = 0
              SubmeshCount = 1
              Surfaces = Surface.emptyAssignments
              Paints = Map.empty }
          Physics = None
          Renderer = renderer
          Runtime = Entity.noPartRuntimePose }
    let ref = propRef 0u 0u
    match propTargetWith ShaderLibrary.empty 5UL ref prop with
    | Error reason -> Assert.Fail reason
    | Ok target ->
        let expected = Entity.modelMatrix (Entity.effectiveTransform prop) * renderer.OrientationMatrix
        Assert.Equal(expected, target.WorldTransform)
        Assert.NotEqual(Matrix4x4.Identity, target.WorldTransform)

[<Fact>]
let ``occlusion uses nearest surface distance and hidden targets are misses`` () =
    let map =
        { OriginX = 0.0f; OriginZ = 0.0f; ExtentX = 1.0f; ExtentZ = 1.0f
          Width = 1; Height = 1; Weights = Array.zeroCreate 4; Roles = allBlendRoles }
    let target : PaintTarget =
        { Key = "k"; ZoneInstance = 1UL; Scope = PropScope (propRef 0u 0u); Name = "p"
          Bounds = bounds; WorldTransform = System.Numerics.Matrix4x4.Identity
          Asset = crateAsset (); SubmeshIndex = 0; SubmeshCount = 1
          Slots = [||]; Maps = Map.empty; Paint = TestSupport.paintSetOf (Some (SplatMap.Painted map)) }
    Assert.True(isOccluded target 2.0f (Some 1.0f))
    Assert.False(isOccluded target 1.0f (Some 2.0f))
    Assert.False(isOccluded target 1.0f None)

[<Fact>]
let ``rays ignore transparent geometry when testing occlusion`` () =
    let opaque = triangleSubmesh ()
    let closer = loadedSubmesh [| 0.0f; 0.0f; -0.5f;  1.0f; 0.0f; -0.5f;  0.0f; 1.0f; -0.5f |] [| 0; 1; 2 |]
    let transparent = { closer with Material = { closer.Material with AlphaMode = Gltf.Blend } }
    let asset = residentAsset "occluders" [| transparent; opaque |] [||]
    let target : PaintTarget =
        { Key = "k"; ZoneInstance = 1UL; Scope = PropScope (propRef 0u 0u); Name = "p"
          Bounds = bounds; WorldTransform = System.Numerics.Matrix4x4.Identity
          Asset = asset; SubmeshIndex = 0; SubmeshCount = 2
          Slots = [||]; Maps = Map.empty; Paint = Map.empty }
    // The transparent submesh sits in front of the opaque one; the hit must skip it.
    match rayHit target (System.Numerics.Vector3(0.25f, 0.25f, -1.0f)) (System.Numerics.Vector3.UnitZ) with
    | Some (_, distance) -> Assert.InRange(distance, 0.9f, 1.1f)
    | None -> Assert.Fail "expected the opaque submesh hit"
    let onlyTransparent = residentAsset "glass" [| transparent |] [||]
    let glassTarget = { target with Asset = onlyTransparent; SubmeshCount = 1 }
    Assert.True(rayHit glassTarget (System.Numerics.Vector3(0.25f, 0.25f, -1.0f)) (System.Numerics.Vector3.UnitZ) = None)

[<Fact>]
let ``ray hit returns local point and world distance`` () =
    let target : PaintTarget =
        { Key = "k"; ZoneInstance = 1UL; Scope = PropScope (propRef 0u 0u); Name = "p"
          Bounds = bounds; WorldTransform = System.Numerics.Matrix4x4.Identity
          Asset = crateAsset (); SubmeshIndex = 0; SubmeshCount = 1
          Slots = [||]; Maps = Map.empty; Paint = Map.empty }
    // The shared crate fixture is a triangle on the XY plane at z = 0.
    match rayHit target (System.Numerics.Vector3(0.25f, 0.25f, -1.0f)) (System.Numerics.Vector3.UnitZ) with
    | Some (local, distance) ->
        Assert.InRange(local.X, 0.0f, 1.0f)
        Assert.InRange(local.Y, 0.0f, 1.0f)
        Assert.InRange(distance, 0.9f, 1.1f)
    | None -> Assert.Fail "expected a hit on the triangle"
    Assert.True(rayHit target (System.Numerics.Vector3(-1.0f, -1.0f, -1.0f)) (System.Numerics.Vector3.UnitZ) = None)

// ── spec 128 layered target summaries, roles and conflict refusal ──

let private propTargetFor
    (library: ShaderLibrary.ShaderLibrary)
    (asset: EnvironmentAsset.EnvironmentAsset)
    (assignments: Surface.Assignments)
    (paint: SplatMap.Paint option) : Result<PaintTarget, string> =
    let assets = managerWith [] [ "crate", asset ] []
    let shared = headlessSharedWith assets
    let zone = newZone ()
    let mutable state = stateWithZone zone
    zone.Library <- library
    state.Shaders <- library
    let ref = Zone.spawnProp zone state.Physics assets (entity "crate") "crate"
    do Zone.setPropSurfaces zone ref assignments
    match paint with
    | Some value -> ignore (Zone.setPropPaint zone ref (TestSupport.paintSetOf (Some value)))
    | None -> ()
    let prop = zone.Props.Get { Index = ref.Index; Generation = ref.Generation }
    PaintTarget.propTargetWith library zone.Instance ref prop

let private grassTexture : Surface.LayeredTexture = { Resource = "grass"; TileMetres = 1.0f }

[<Fact>]
let ``target summarizes layered channels labels settings roles and excludes unused channels`` () =
    let surface =
        TestSupport.layeredSurface
            Surface.ImportedBase
            (Map.ofList [ SplatMap.Red, grassTexture ])
            [| TestSupport.declaration SplatMap.Blue "Polish" SplatMap.Independent
               TestSupport.declaration SplatMap.Green "Unused" SplatMap.Blend
               TestSupport.declaration SplatMap.Alpha "Metal" SplatMap.Independent |]
            (Some (PaintedValue (TestSupport.primarySource SplatMap.Blue, Surface.OriginalMaterial, 0.2f)))
            (Some (PaintedValue (TestSupport.primarySource SplatMap.Alpha, Surface.Explicit 0.0f, 1.0f)))
    let library = addLayeredDefinition "L" (TestSupport.standardProgram surface) ShaderLibrary.empty
    match propTargetFor library (crateAsset ()) { Whole = Some (testAssignment "L"); Slots = [||] } None with
    | Error reason -> Assert.Fail reason
    | Ok target ->
        Assert.Equal(1, target.Slots.Length)
        let slot = target.Slots.[0]
        Assert.Equal("L", slot.Definition)
        Assert.Equal<Map<PaintChannel, string>>(Map.ofList [ SplatMap.Red, "grass" ], slot.ChannelTexture)
        Assert.Equal<PaintChannel list>([ SplatMap.Red ], slot.EnabledChannels)
        Assert.Equal(Some (PaintedValue (TestSupport.primarySource SplatMap.Blue, Surface.OriginalMaterial, 0.2f)), slot.Roughness)
        Assert.Equal(Some (PaintedValue (TestSupport.primarySource SplatMap.Alpha, Surface.Explicit 0.0f, 1.0f)), slot.Metallic)
        Assert.Equal("Polish", Map.find SplatMap.Blue slot.Labels)
        Assert.Equal(SplatMap.Independent, slot.Roles.Blue)
        Assert.Equal(4, (channelSummariesFor SplatMap.Primary target).Length)
        let green = (channelSummariesFor SplatMap.Primary target) |> Array.find (fun summary -> summary.Channel = SplatMap.Green)
        Assert.False(green.Used)
        Assert.Equal<string list>([ "Unused" ], green.Names)
        Assert.Equal<PaintChannel list>([ SplatMap.Red; SplatMap.Blue; SplatMap.Alpha ], channelsFor SplatMap.Primary target)
        Assert.Equal(SplatMap.Independent, (roleVectorFor SplatMap.Primary target).Blue)
        Assert.Equal(SplatMap.Independent, (roleVectorFor SplatMap.Primary target).Alpha)
        Assert.Equal(SplatMap.Blend, (roleVectorFor SplatMap.Primary target).Red)
        Assert.Equal<PaintMapId list>([ SplatMap.Primary ], mapIds target)
    // Declared-but-unused channels are not offered; retained dormant roles stay in the role vector.
    let onlyRed = TestSupport.layeredSurface Surface.ImportedBase (Map.ofList [ SplatMap.Red, grassTexture ]) [||] None None
    let dormantLibrary = addLayeredDefinition "L" (TestSupport.standardProgram onlyRed) ShaderLibrary.empty
    let map = mapWith 1 1 [| 0uy; 0uy; 0uy; 0uy |] (rolesOf SplatMap.Blend SplatMap.Blend SplatMap.Independent SplatMap.Blend)
    match propTargetFor dormantLibrary (crateAsset ()) { Whole = Some (testAssignment "L"); Slots = [||] } (Some (SplatMap.Painted map)) with
    | Error reason -> Assert.Fail reason
    | Ok target ->
        Assert.Equal(SplatMap.Independent, (roleVectorFor SplatMap.Primary target).Blue)
        Assert.Equal(SplatMap.Independent, (rolesFor SplatMap.Primary target).Blue)
        Assert.Equal<PaintChannel list>([ SplatMap.Red ], channelsFor SplatMap.Primary target)
        Assert.Equal(1, (channelSummariesFor SplatMap.Primary target).Length)

[<Fact>]
let ``targets reject conflicting slot channel roles naming both slots`` () =
    let old = TestSupport.noTextureLayered [| TestSupport.declaration SplatMap.Blue "Old" SplatMap.Independent |] (Some (SplatMap.ConstantValue 0.5f)) None
    let blend = TestSupport.noTextureLayered [| TestSupport.declaration SplatMap.Blue "New" SplatMap.Blend |] (Some (SplatMap.ConstantValue 0.5f)) None
    let library =
        ShaderLibrary.empty
        |> addLayeredDefinition "Old" (TestSupport.standardProgram old)
        |> addLayeredDefinition "Blend" (TestSupport.standardProgram blend)
    let asset =
        residentAsset "twin"
            [| { triangleSubmesh () with MaterialIndex = 0 }
               { triangleSubmesh () with MaterialIndex = 1 } |]
            [||]
    let assignments : Surface.Assignments =
        { Whole = Some (testAssignment "Old")
          Slots = [| { MaterialIndex = 1; Assignment = testAssignment "Blend" } |] }
    match propTargetFor library asset assignments None with
    | Ok _ -> Assert.Fail "conflicting slot roles must refuse the target"
    | Error reason ->
        Assert.Contains("Blue", reason)
        Assert.Contains("slot 0", reason)
        Assert.Contains("slot 1", reason)
        Assert.Contains("conflicting roles", reason)
