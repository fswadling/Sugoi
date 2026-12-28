module EntityTests

open Xunit
open System.Numerics
open Entity
open SlotMap

let baseEntity name =
    { Name = name
      Transform = Unchecked.defaultof<Transform>
      Enabled = true
      Visible = true
      Selectable = true
      Draggable = true }

[<Fact>]
let ``Actor composes the shared Entity base`` () =
    let actor : Actor = { State = { Base = baseEntity "akane"; AssetId = "akane"; ShowCollider = false; Physics = dynamicPhysics }; Physics = None; Renderer = Unchecked.defaultof<ActorRender.ActorRender> }
    Assert.Equal("akane", actor.State.Base.Name)
    Assert.True(actor.State.Base.Enabled)

[<Fact>]
let ``EnvironmentLayer carries identity, placement and settings`` () =
    let layer : EnvironmentLayer =
        { Id = 1u
          Name = "forest"
          AssetId = "forest"
          Placement = transformIdentity
          Settings = defaultLayerSettings
          Link = Linked
          PartEpoch = 1u
          Parts = SlotMap<Prop>(1u)
          SourceRevision = 0UL
          State = Unloaded
          Wanted = true
          ProximityDwellSeconds = 0.0f }
    Assert.Equal("forest", layer.Name)
    Assert.True(layer.Settings.Visible)
    Assert.Equal(1u, layer.Id)

[<Fact>]
let ``Prop composes the shared Entity base`` () =
    let prop : Prop = { State = { Base = baseEntity "crate"; AssetId = Some "crate"; SubmeshIndex = 0; SubmeshCount = 0 }; Physics = None; Renderer = Unchecked.defaultof<EnvironmentRender.EnvironmentRender> }
    Assert.Equal("crate", prop.State.Base.Name)
    Assert.True(prop.State.Base.Selectable)

[<Fact>]
let ``Waypoint and Trigger compose the shared Entity base`` () =
    let waypoint : Waypoint = { Base = baseEntity "start"; Next = None }
    let trigger : Trigger =
        { State =
            { Base = baseEntity "area"
              Radius = 1.5f
              Height = 2.0f
              Interactable = false
              Prompt = ""
              Cue = Cue.Fin }
          Triggered = false }
    Assert.Equal("start", waypoint.Base.Name)
    Assert.True(waypoint.Base.Selectable)
    Assert.Equal("area", trigger.State.Base.Name)
    Assert.True(trigger.State.Base.Draggable)
    Assert.Equal(1.5f, trigger.State.Radius)

[<Fact>]
let ``eulerDegrees of identity is zero`` () =
    let e = eulerDegrees Quaternion.Identity
    Assert.Equal(Vector3.Zero, e)

[<Fact>]
let ``eulerDegrees of a quarter turn about Y is about 90 degrees`` () =
    // 90° is at the gimbal-lock singularity, so float32 round-trip lands within
    // ~0.02° of 90 (not exactly) — assert with a small tolerance.
    let q = Quaternion.CreateFromAxisAngle(Vector3.UnitY, System.MathF.PI / 2.0f)
    let e = eulerDegrees q
    Assert.True(abs e.X < 0.001f)
    Assert.True(abs (e.Y - 90.0f) < 0.1f)
    Assert.True(abs e.Z < 0.001f)

[<Fact>]
let ``quaternionFromEulerDegrees round-trips eulerDegrees on each axis and combined angles`` () =
    for expected in [ Vector3(30.0f, 0.0f, 0.0f); Vector3(0.0f, 30.0f, 0.0f); Vector3(0.0f, 0.0f, 30.0f); Vector3(30.0f, 20.0f, 10.0f) ] do
        let actual = eulerDegrees (quaternionFromEulerDegrees expected)
        Assert.True(Vector3.Distance(expected, actual) < 0.01f, sprintf "expected %A, got %A" expected actual)
