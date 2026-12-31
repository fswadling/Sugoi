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
        Assert.True(part.State.Paint = None)
        let map = emptyMap 2 1
        let updated = withPartPaint part.State.Base.Name part.State.SubmeshIndex part.State.SubmeshCount (Some (Painted map)) layer.Settings
        let entry = EnvironmentLayer.findPartPaint updated.PartPaints part.State.Base.Name part.State.SubmeshIndex part.State.SubmeshCount
        Assert.True(entry.IsSome)
        let resolved = paintOfPart updated part.State.Base.Name part.State.SubmeshIndex part.State.SubmeshCount
        Assert.Equal(Some (Painted map), resolved)
        Assert.Equal(None, paintOfProp part.State)
        let cleared = withPartPaint part.State.Base.Name part.State.SubmeshIndex part.State.SubmeshCount None updated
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
              Paint = None }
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
          Width = 1; Height = 1; Weights = Array.zeroCreate 4 }
    let target : PaintTarget =
        { Key = "k"; ZoneInstance = 1UL; Scope = PropScope (propRef 0u 0u); Name = "p"
          Bounds = bounds; WorldTransform = System.Numerics.Matrix4x4.Identity
          Asset = crateAsset (); SubmeshIndex = 0; SubmeshCount = 1
          Slots = [||]; Channels = []; Paint = Some (Painted map) }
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
          Slots = [||]; Channels = []; Paint = None }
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
          Slots = [||]; Channels = []; Paint = None }
    // The shared crate fixture is a triangle on the XY plane at z = 0.
    match rayHit target (System.Numerics.Vector3(0.25f, 0.25f, -1.0f)) (System.Numerics.Vector3.UnitZ) with
    | Some (local, distance) ->
        Assert.InRange(local.X, 0.0f, 1.0f)
        Assert.InRange(local.Y, 0.0f, 1.0f)
        Assert.InRange(distance, 0.9f, 1.1f)
    | None -> Assert.Fail "expected a hit on the triangle"
    Assert.True(rayHit target (System.Numerics.Vector3(-1.0f, -1.0f, -1.0f)) (System.Numerics.Vector3.UnitZ) = None)
