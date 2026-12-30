module FrameStatsTests

// Culling statistics and session state (spec 113), asserted headlessly: invariants, totals,
// percentage, actor submission counting, timing completion, readout lines, editor default and
// the project file carrying no culling field.
open System
open Xunit
open ScenarioRegistry
open FrameStats

let private sub (indexCount : int) : Mesh.Submesh =
    { FirstIndex = 0
      IndexCount = indexCount
      Material = Unchecked.defaultof<Texture.Material>
      IsFace = false }

let private counts (eligible : int) (retained : int) : CategoryCounts =
    { Eligible = eligible; Retained = retained; Culled = eligible - retained }

let private stats (parts : CategoryCounts) (props : CategoryCounts) (actors : CategoryCounts) : FrameStats =
    { Parts = parts
      Props = props
      Actors = actors
      UncertainRetained = 0
      DrawCalls = 0
      SubmittedTriangles = 0
      FrameTimeMs = 0.0f
      Fps = 0.0f }

[<Fact>]
let ``category counts and totals obey eligible equals retained plus culled`` () =
    let s = { stats (counts 10 7) (counts 5 5) (counts 4 1) with UncertainRetained = 2 }
    Assert.Equal(19, totalEligible s)
    Assert.Equal(13, totalRetained s)
    Assert.Equal(6, totalCulled s)
    Assert.Equal(13 + 6, totalEligible s)
    Assert.Equal(100.0f * 6.0f / 19.0f, percentCulled s)
    Assert.True(s.UncertainRetained <= totalRetained s)

[<Fact>]
let ``zero eligible objects yields zero percent culled and empty stats are zero`` () =
    Assert.Equal(0.0f, percentCulled empty)
    Assert.Equal(0, totalEligible empty)
    Assert.Equal(0, totalRetained empty)
    Assert.Equal(0, totalCulled empty)

[<Fact>]
let ``actorSubmission counts two passes with outlines and one without`` () =
    let struct (d0, t0) = actorSubmission true [||]
    Assert.Equal(0, d0)
    Assert.Equal(0, t0)
    let struct (d1, t1) = actorSubmission true [| sub 9 |]
    Assert.Equal(2, d1)
    Assert.Equal(6, t1)
    let struct (d2, t2) = actorSubmission true [| sub 9; sub 3 |]
    Assert.Equal(4, d2)
    Assert.Equal(8, t2)
    let struct (d3, t3) = actorSubmission false [| sub 9 |]
    Assert.Equal(1, d3)
    Assert.Equal(3, t3)
    let struct (d4, t4) = actorSubmission false [| sub 9; sub 3 |]
    Assert.Equal(2, d4)
    Assert.Equal(4, t4)
    // A diagnostic actor never draws outlines and submits one pass even if an appearance flag were set.
    let diagnostic : ActorRender.ActorAppearance =
        { Composition = Surface.actorDefault
          FaceLighting = true
          Outlines = true
          Diagnostic = true }
    Assert.False(ActorRender.outlineEnabled diagnostic)
    let struct (d5, t5) = actorSubmission (ActorRender.outlineEnabled diagnostic) [| sub 9 |]
    Assert.Equal(1, d5)
    Assert.Equal(3, t5)

[<Fact>]
let ``withTiming preserves counts and computes CPU ms and FPS from the same frame`` () =
    let baseStats = { stats (counts 10 7) (counts 5 5) (counts 4 1) with DrawCalls = 3; SubmittedTriangles = 12 }
    let timed = withTiming baseStats 4.5f 16.0f
    Assert.Equal(4.5f, timed.FrameTimeMs)
    Assert.Equal(62.5f, timed.Fps)
    Assert.Equal(3, timed.DrawCalls)
    Assert.Equal(12, timed.SubmittedTriangles)
    Assert.Equal(19, totalEligible timed)
    Assert.Equal(0.0f, (withTiming baseStats 4.5f 0.0f).Fps)
    Assert.Equal(0.0f, (withTiming baseStats 4.5f -1.0f).Fps)

[<Fact>]
let ``formatLines exposes all required readout fields including zero percent`` () =
    let lines = formatLines empty
    let has (needle : string) = lines |> Array.exists (fun line -> line.Contains needle)
    Assert.Equal(9, lines.Length)
    Assert.True(has "Frame time:")
    Assert.True(has "FPS:")
    Assert.True(has "Parts:")
    Assert.True(has "Props:")
    Assert.True(has "Actors:")
    Assert.True(has "Culled:")
    Assert.True(has "0.0%")
    Assert.True(has "Draw calls:")
    Assert.True(has "Submitted triangles:")
    Assert.True(has "Uncertain retained:")
    let populated = formatLines { stats (counts 10 7) (counts 5 5) (counts 4 1) with DrawCalls = 3; SubmittedTriangles = 12; UncertainRetained = 4 }
    Assert.True(populated |> Array.exists (fun line -> line.Contains "7 retained" && line.Contains "Parts:"))
    Assert.True(populated |> Array.exists (fun line -> line.Contains "Uncertain retained: 4"))

[<Fact>]
let ``fresh editor state enables culling and toggling is a transient record update`` () =
    let e = EditorState.create ()
    Assert.True(e.FrustumCulling)
    let toggled = { e with FrustumCulling = false }
    Assert.True(e.FrustumCulling)
    Assert.False(toggled.FrustumCulling)
    Assert.Equal(FrameStats.empty, toggled.FrameStatsCache)

[<Fact>]
let ``project encode and decode round-trip without any culling field`` () =
    let registry = ScenarioRegistry.add "Draft" (ScenarioRegistry.create ())
    let text = Project.encode ShaderLibrary.empty None registry
    Assert.DoesNotContain("FrustumCulling", text)
    Assert.DoesNotContain("Culling", text)
    let decoded = Project.decode text
    Assert.Equal(text, Project.encode decoded.Shaders decoded.DefaultActorShader decoded.Scenarios)
