module FrameStats

// Per-frame culling diagnostics (spec 113). All values describe one completed gameplay frame:
// counts come from `renderScene`; CPU frame time and FPS are completed by `Shell` at the next
// iteration start. Pure helpers make counting, timing and the displayed lines headless-testable.

open System
open System.Numerics

[<Struct>]
type CategoryCounts =
    { Eligible : int
      Retained : int
      Culled : int }

[<Struct>]
type FrameStats =
    { Parts : CategoryCounts
      Props : CategoryCounts
      Actors : CategoryCounts
      UncertainRetained : int
      DrawCalls : int
      SubmittedTriangles : int
      FrameTimeMs : float32
      Fps : float32 }

let private zeroCounts : CategoryCounts = { Eligible = 0; Retained = 0; Culled = 0 }

let empty : FrameStats =
    { Parts = zeroCounts
      Props = zeroCounts
      Actors = zeroCounts
      UncertainRetained = 0
      DrawCalls = 0
      SubmittedTriangles = 0
      FrameTimeMs = 0.0f
      Fps = 0.0f }

let totalEligible (s : FrameStats) : int =
    s.Parts.Eligible + s.Props.Eligible + s.Actors.Eligible

let totalRetained (s : FrameStats) : int =
    s.Parts.Retained + s.Props.Retained + s.Actors.Retained

let totalCulled (s : FrameStats) : int =
    s.Parts.Culled + s.Props.Culled + s.Actors.Culled

let percentCulled (s : FrameStats) : float32 =
    let eligible = totalEligible s
    if eligible = 0 then 0.0f
    else 100.0f * float32 (totalCulled s) / float32 eligible

/// Scene submission contribution of one retained actor: the surface pass always runs; the outline
/// pass adds a second pass only when enabled (diagnostic actors never draw outlines).
let actorSubmission (outlinesEnabled: bool) (submeshes : Mesh.Submesh array) : struct (int * int) =
    let mutable triangles = 0
    for sub in submeshes do
        triangles <- triangles + sub.IndexCount / 3
    let passes = if outlinesEnabled then 2 else 1
    struct (passes * submeshes.Length, passes * triangles)

/// Complete a frame's timing from its CPU work (ms, excluding pacing sleep) and its own
/// wall-clock interval (ms).
let withTiming (s : FrameStats) (cpuMs : float32) (wallMs : float32) : FrameStats =
    { s with
        FrameTimeMs = cpuMs
        Fps = if wallMs > 0.0f then 1000.0f / wallMs else 0.0f }

/// The Misc-panel readout lines. `MiscPanel` caches this array when the stats value is unchanged.
let formatLines (s : FrameStats) : string array =
    [| sprintf "Frame time: %.2f ms" s.FrameTimeMs
       sprintf "FPS: %.1f" s.Fps
       sprintf "Parts: %d eligible, %d retained, %d culled" s.Parts.Eligible s.Parts.Retained s.Parts.Culled
       sprintf "Props: %d eligible, %d retained, %d culled" s.Props.Eligible s.Props.Retained s.Props.Culled
       sprintf "Actors: %d eligible, %d retained, %d culled" s.Actors.Eligible s.Actors.Retained s.Actors.Culled
       sprintf "Culled: %.1f%%" (percentCulled s)
       sprintf "Draw calls: %d" s.DrawCalls
       sprintf "Submitted triangles: %d" s.SubmittedTriangles
       sprintf "Uncertain retained: %d" s.UncertainRetained |]
