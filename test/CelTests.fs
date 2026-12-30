module CelTests

// The pure logic of the cel actor shading (spec 040): the face-mesh name rule and the idealized
// face-light direction. The shading itself needs a GPU and is the quickstart's interactive
// walkthrough.

open System
open System.Numerics
open Xunit

// ── the face-mesh name rule (FR-007) ──

[<Theory>]
[<InlineData("Face", true)>]
[<InlineData("Body", false)>]
[<InlineData("Hair", false)>]
[<InlineData("face", false)>]
[<InlineData("Face.001", false)>]
[<InlineData("", false)>]
let ``isFaceMeshName matches only the exact name Face`` (name: string) (expected: bool) =
    Assert.Equal(expected, Mesh.isFaceMeshName name)

// ── the idealized face-light direction (FR-007) ──

[<Fact>]
let ``faceLightDir of the identity model is level +Z with the elevation`` () =
    let d = ActorRender.faceLightDir Matrix4x4.Identity
    Assert.True(MathF.Abs(d.X) < 1e-4f)
    Assert.True(MathF.Abs(d.Y - 0.25f) < 1e-4f)
    Assert.True(MathF.Abs(d.Z - 1.0f) < 1e-4f)

[<Fact>]
let ``faceLightDir follows the actor's heading`` () =
    // A quarter turn about Y takes local +Z onto +X.
    let m = Matrix4x4.CreateRotationY(MathF.PI / 2.0f)
    let d = ActorRender.faceLightDir m
    Assert.True(MathF.Abs(d.X - 1.0f) < 1e-4f)
    Assert.True(MathF.Abs(d.Y - 0.25f) < 1e-4f)
    Assert.True(MathF.Abs(d.Z) < 1e-4f)

[<Fact>]
let ``faceLightDir normalizes the horizontal part before the elevation`` () =
    // A non-uniform scale must not change the tilt: the horizontal facing is normalized first.
    let m = Matrix4x4.CreateScale(5.0f, 1.0f, 2.0f)
    let d = ActorRender.faceLightDir m
    Assert.True(MathF.Abs(d.X) < 1e-4f)
    Assert.True(MathF.Abs(d.Y - 0.25f) < 1e-4f)
    Assert.True(MathF.Abs(d.Z - 1.0f) < 1e-4f)

// ── body and face lighting reference cases (spec 123: shared cel rule, spec 085 face response) ──

let private smoothstep (edge0: float32) (edge1: float32) (x: float32) : float32 =
    let t = max 0.0f (min 1.0f ((x - edge0) / (edge1 - edge0)))
    t * t * (3.0f - 2.0f * t)

let private celBand (n: Vector3) (l: Vector3) : float32 =
    smoothstep (0.5f - 0.05f) (0.5f + 0.05f) (Vector3.Dot(Vector3.Normalize n, Vector3.Normalize l) * 0.5f + 0.5f)

let private faceBand (n: Vector3) (faceDir: Vector3) (sun: Vector3) : float32 =
    let band = celBand n faceDir
    let faceH = Vector3(faceDir.X, 0.0f, faceDir.Z)
    let sunH = Vector3(sun.X, 0.0f, sun.Z)
    let faceLen = faceH.Length()
    let sunLen = sunH.Length()
    let toward =
        if faceLen > 1e-4f && sunLen > 1e-4f then Vector3.Dot(faceH, sunH) / (faceLen * sunLen)
        else 1.0f
    band * smoothstep (-0.05f) 0.05f toward

[<Fact>]
let ``the body band is full lit toward the sun and shadow away from it`` () =
    Assert.Equal(1.0f, celBand Vector3.UnitZ Vector3.UnitZ)
    Assert.Equal(0.0f, celBand Vector3.UnitZ -Vector3.UnitZ)
    Assert.Equal(0.5f, celBand Vector3.UnitZ Vector3.UnitX, 6)
    let bands =
        [ for degrees in [ 0.0f; 45.0f; 90.0f; 135.0f; 180.0f ] ->
            let angle = degrees * MathF.PI / 180.0f
            celBand Vector3.UnitZ (Vector3(MathF.Sin angle, 0.0f, MathF.Cos angle)) ]
    for i in 1 .. bands.Length - 1 do
        Assert.True(bands.[i] <= bands.[i - 1] + 1e-4f, sprintf "band should not rise while turning away at sample %d" i)

[<Fact>]
let ``the face keeps its front band direction and switches amount across the azimuth crossing`` () =
    let face = Vector3.UnitZ
    let n = Vector3.UnitZ
    Assert.Equal(1.0f, faceBand n face face)
    Assert.Equal(0.5f, faceBand n face Vector3.UnitX, 6)
    Assert.Equal(0.0f, faceBand n face -face)
    // Through the 90-degree crossing the amount changes smoothly, not as a hard step.
    let high = faceBand n face (Vector3(1.0f, 0.0f, 0.025f))
    let low = faceBand n face (Vector3(1.0f, 0.0f, -0.025f))
    Assert.True(high > 0.0f && high < 1.0f, sprintf "expected a soft crossing, got %g" high)
    Assert.True(low > 0.0f && low < 1.0f, sprintf "expected a soft crossing, got %g" low)
    Assert.True(high > low, "the switch should favour the side pointing toward the sun")

[<Fact>]
let ``a vertical sun retains the face front-light fallback`` () =
    let face = Vector3.UnitZ
    Assert.Equal(1.0f, faceBand Vector3.UnitZ face Vector3.UnitY)
    Assert.Equal(0.0f, faceBand -Vector3.UnitZ face Vector3.UnitY)

// ── static cel is invariant under actor settings (spec 125) ──

[<Fact>]
let ``static cel technique and static required programs ignore actor face and outline choices`` () =
    let composition = Surface.actorDefault
    Assert.Equal(Surface.StaticCel, Surface.technique Surface.Static composition)
    Assert.Equal(Surface.ActorCel, Surface.technique Surface.Skinned composition)
    Assert.Equal<Set<Surface.Technique>>(Set.ofList [ Surface.StaticCel ], ShaderLibrary.techniquesForComposition composition)
    for faceLighting in [ true; false ] do
        for outlines in [ true; false ] do
            let settings : Surface.ActorSettings = { FaceLighting = faceLighting; Outlines = outlines }
            let library =
                ShaderLibrary.empty
                |> ShaderLibrary.tryCreate "Cel" composition
                |> Result.bind (fun library -> ShaderLibrary.trySetActorSettings "Cel" settings library)
                |> function Ok library -> library | Error reason -> failwith reason
            let programs = ShaderLibrary.requiredPrograms library
            Assert.True(programs.Contains Surface.StaticCel)
            Assert.True(programs.Contains Surface.ActorCel)
            Assert.Equal(outlines, programs.Contains Surface.ActorOutline)
            Assert.Equal(Surface.StaticCel, Surface.technique Surface.Static composition)
