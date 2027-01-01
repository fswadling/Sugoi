module BenchmarkTests

open System
open System.Numerics
open Xunit
open Benchmark

[<Fact>]
let ``argv parsing recognises early and final presets and ignores others`` () =
    Assert.Equal(Some Early, parseArgs [| "--benchmark-early" |])
    Assert.Equal(Some Final, parseArgs [| "--benchmark-final" |])
    Assert.Equal(None, parseArgs [| "--mcp" |])
    Assert.Equal(None, parseArgs [||])

[<Fact>]
let ``traversal eligibility uses frame start and completion uses frame end`` () =
    Assert.True(inTraversal 69.9f)
    Assert.False(inTraversal 70.1f)
    Assert.False(traversalFinished Final 69.9f)
    Assert.True(traversalFinished Final 75.0f)
    Assert.True(traversalFinished Early 75.0f)

[<Fact>]
let ``camera traversal is fixed and spans the reference meadow`` () =
    let struct (p0, t0) = cameraAt 0.0f
    let struct (p1, t1) = cameraAt 0.0f
    Assert.Equal(p0, p1)
    Assert.Equal(t0, t1)
    Assert.Equal(Vector3(10.0f, 1.7f, 10.0f), p0)
    Assert.Equal(Vector3(11.0f, 1.7f, 10.0f), t0)
    let mutable minX = Single.MaxValue
    let mutable maxX = Single.MinValue
    for step in 0 .. 60 do
        let struct (position, _) = cameraAt (float32 (WarmUpSeconds + float step))
        minX <- min minX position.X
        maxX <- max maxX position.X
    Assert.True(maxX - minX > 20.0f)

[<Fact>]
let ``statistics and SC-005 acceptance use the 16.67 ms 95 percent rule`` () =
    let frames = Array.init 100 (fun i -> if i < 95 then 16.0f else 30.0f)
    Assert.Equal(95.0, percentWithin 16.67f frames, 4)
    Assert.True(percentile frames 50.0 <= 16.67f)
    let passing = { FrameMs = frames; ColdFirstEnableMs = 5.0f; DirectoryBuildMs = 1.5f; PatchBuildMs = 12.0f; Quality = Grass.High; ResidentBytes = 1024L; Evictions = 0; DrawCalls = 3; PeakResidentPatches = 4; FixtureValid = true; TraversalError = ""; Hardware = "reference"; Fixture = Standard; PaintLayers = 0; PaintBytes = 0L }
    Assert.True(passesSC005 Final passing)
    Assert.True(isValid passing)
    Assert.Equal(0, exitCode Final passing)
    let failing = { passing with FrameMs = Array.init 100 (fun _ -> 20.0f) }
    Assert.False(passesSC005 Final failing)
    Assert.True(isValid failing)
    Assert.Equal(2, exitCode Final failing)
    let report = report Final passing
    Assert.Contains("SC-005 pass: yes", report)
    Assert.Contains("benchmark valid: yes", report)
    Assert.Contains("within 16.67 ms: 95.00%", report)

[<Fact>]
let ``early checkpoint reports measurements without SC-005 acceptance`` () =
    let frames = Array.init 100 (fun _ -> 16.0f)
    let passing = { FrameMs = frames; ColdFirstEnableMs = 5.0f; DirectoryBuildMs = 2.5f; PatchBuildMs = 50.0f; Quality = Grass.High; ResidentBytes = 1024L; Evictions = 0; DrawCalls = 3; PeakResidentPatches = 4; FixtureValid = true; TraversalError = ""; Hardware = "reference"; Fixture = Standard; PaintLayers = 0; PaintBytes = 0L }
    let slow = { passing with FrameMs = Array.init 100 (fun _ -> 20.0f) }
    let earlyReport = report Early passing
    Assert.Contains("SC-005 acceptance: not applicable", earlyReport)
    Assert.DoesNotContain("SC-005 pass", earlyReport)
    Assert.Contains("benchmark valid: yes", earlyReport)
    Assert.Contains("directory build latency ms: 2.50", earlyReport)
    Assert.Contains("patch build latency ms: 50.00", earlyReport)
    Assert.False(passesSC005 Early passing)
    Assert.Equal(0, exitCode Early passing)
    // A slow early run is still a valid measurement: only the final preset rejects SC-005.
    Assert.Equal(0, exitCode Early slow)
    Assert.Equal(2, exitCode Final slow)
    Assert.Contains("SC-005 pass: no", report Final slow)
    // Invalid early samples still fail.
    Assert.Equal(1, exitCode Early { passing with FixtureValid = false })

[<Fact>]
let ``empty or invalid benchmark samples are rejected`` () =
    let frames = Array.init 100 (fun _ -> 16.0f)
    let valid = { FrameMs = frames; ColdFirstEnableMs = 5.0f; DirectoryBuildMs = 1.5f; PatchBuildMs = 12.0f; Quality = Grass.High; ResidentBytes = 1024L; Evictions = 0; DrawCalls = 3; PeakResidentPatches = 4; FixtureValid = true; TraversalError = ""; Hardware = "reference"; Fixture = Standard; PaintLayers = 0; PaintBytes = 0L }
    Assert.Equal(0.0, percentWithin 16.67f [||], 4)
    let empty = { valid with FrameMs = [||] }
    Assert.False(passesSC005 Final empty)
    Assert.Equal(1, exitCode Final empty)
    Assert.Contains("no frame samples recorded", String.concat "; " (validate empty))
    let noFixture = { valid with FixtureValid = false }
    Assert.False(passesSC005 Final noFixture)
    Assert.False(isValid noFixture)
    Assert.Equal(1, exitCode Final noFixture)
    Assert.Contains("fixture was not active", String.concat "; " (validate noFixture))
    let noGrass = { valid with PeakResidentPatches = 0; DrawCalls = 0; ResidentBytes = 0L }
    Assert.False(passesSC005 Final noGrass)
    Assert.Contains("no grass patches became resident", String.concat "; " (validate noGrass))
    Assert.False(passesSC005 Final { valid with ColdFirstEnableMs = 0.0f })
    Assert.Contains("benchmark valid: no", report Final empty)
    Assert.Contains("SC-005 pass: no", report Final empty)

[<Fact>]
let ``traversal frames must render gameplay at the reference resolution`` () =
    Assert.Equal(1920u, ReferenceWidth)
    Assert.Equal(1080u, ReferenceHeight)
    Assert.Equal("", traversalIssue true ReferenceWidth ReferenceHeight)
    Assert.Contains("did not render the gameplay scene", traversalIssue false ReferenceWidth ReferenceHeight)
    Assert.Contains("1280x720", traversalIssue true 1280u 720u)
    Assert.Contains("1920x1080", traversalIssue true 1280u 720u)
    let frames = Array.init 100 (fun _ -> 16.0f)
    let valid = { FrameMs = frames; ColdFirstEnableMs = 5.0f; DirectoryBuildMs = 1.5f; PatchBuildMs = 12.0f; Quality = Grass.High; ResidentBytes = 1024L; Evictions = 0; DrawCalls = 3; PeakResidentPatches = 4; FixtureValid = true; TraversalError = ""; Hardware = "reference"; Fixture = Standard; PaintLayers = 0; PaintBytes = 0L }
    let interrupted = { valid with TraversalError = traversalIssue false ReferenceWidth ReferenceHeight }
    Assert.False(isValid interrupted)
    Assert.False(passesSC005 Final interrupted)
    Assert.Equal(1, exitCode Final interrupted)
    Assert.Contains("did not render the gameplay scene", String.concat "; " (validate interrupted))
    Assert.Contains("benchmark valid: no", report Final interrupted)
    let resized = { valid with TraversalError = traversalIssue true 1280u 720u }
    Assert.False(isValid resized)
    Assert.Contains("1280x720", String.concat "; " (validate resized))

[<Fact>]
let ``reference benchmark fixture is a 100 m meadow at 400 blades per square metre`` () =
    Assert.Equal(400.0f, ReferenceDensity)
    Assert.Equal(100.0f, ReferenceMeadowMetres)
    Assert.Equal(169, referencePatchCount)
    let positions, normals, uvs, indices = fixturePlane ()
    for i in 0 .. normals.Length / 3 - 1 do
        Assert.Equal(0.0f, normals.[i * 3])
        Assert.Equal(1.0f, normals.[i * 3 + 1])
        Assert.Equal(0.0f, normals.[i * 3 + 2])
    let directory = Grass.createDirectoryWithDensity "benchmark" Matrix4x4.Identity 1UL positions uvs indices ReferenceDensity
    Assert.Equal(referencePatchCount, directory.Patches.Length)
    for triangle in directory.ClippedTriangles do Assert.True(triangle.Normal.Y > 0.9f)
    let totalRoots = directory.Patches |> Array.sumBy (fun patch -> patch.RootCount)
    Assert.InRange(totalRoots, 3_980_000, 4_020_000)
    match fixtureLibrary ShaderLibrary.empty with
    | Ok library ->
        match ShaderLibrary.tryFind fixtureShaderName library with
        | Some definition ->
            match definition.Program with
            | Surface.Static (Surface.Grass (_, grass)) ->
                Assert.True(grass.Enabled)
                Assert.Equal(SplatMap.ConstantValue ReferenceDensity, grass.Density)
            | _ -> Assert.Fail "fixture must be a Grass program"
        | None -> Assert.Fail "fixture shader missing"
    | Error reason -> Assert.Fail reason
    // Replacing an existing fixture definition is deterministic.
    match fixtureLibrary ShaderLibrary.empty with
    | Ok once -> Assert.True(Result.isOk (fixtureLibrary once))
    | Error reason -> Assert.Fail reason
    // Final benchmark runs with active deterministic wind; the early preset stays windless.
    Assert.True((fixtureWindFor Final).Strength > 0.0f)
    Assert.True((fixtureWindFor Final).SpeedMetresPerSecond > 0.0f)
    Assert.Equal(0.0f, (fixtureWindFor Early).Strength)


[<Fact>]
let ``early and final presets differ in feature switches`` () =
    let early = configOf Early Grass.High
    let final = configOf Final Grass.High
    Assert.False(early.UsesWind)
    Assert.False(early.UsesDistanceLod)
    Assert.False(early.UsesPriorityPrefix)
    Assert.False(early.UsesQualityUi)
    Assert.True(final.UsesWind)
    Assert.True(final.UsesDistanceLod)
    Assert.True(final.UsesPriorityPrefix)
    Assert.True(final.UsesQualityUi)
    Assert.Equal(Grass.High, final.GrassQuality)
    Assert.Equal(1.0f, early.QualityParams.DensityScale)
    Assert.True(early.QualityParams.MaxRange > final.QualityParams.MaxRange)
    // The early checkpoint keeps its fixed High-equivalent parameters whatever quality is selected.
    Assert.Equal(Grass.High, (configOf Early Grass.Low).GrassQuality)
    Assert.True(coldComplete 4 4)
    Assert.False(coldComplete 4 3)
    Assert.False(coldComplete 0 0)

[<Fact>]
let ``quality overrides select detail and range for the final preset`` () =
    let low = configOf Final Grass.Low
    let medium = configOf Final Grass.Medium
    let high = configOf Final Grass.High
    let ultra = configOf Final Grass.Ultra
    Assert.Equal(Grass.Low, low.GrassQuality)
    Assert.Equal(Grass.Medium, medium.GrassQuality)
    Assert.Equal(Grass.Ultra, ultra.GrassQuality)
    Assert.True(low.QualityParams.DensityScale < medium.QualityParams.DensityScale)
    Assert.True(medium.QualityParams.DensityScale < high.QualityParams.DensityScale)
    Assert.True(high.QualityParams.DensityScale <= ultra.QualityParams.DensityScale)
    Assert.True(low.QualityParams.MaxRange < high.QualityParams.MaxRange)
    Assert.True(high.QualityParams.MaxRange < ultra.QualityParams.MaxRange)
    Assert.True(medium.QualityParams.DensityScale < high.QualityParams.DensityScale)
    Assert.Equal("Low", qualityLabel Grass.Low)
    Assert.Equal("Medium", qualityLabel Grass.Medium)
    Assert.Equal("High", qualityLabel Grass.High)
    Assert.Equal("Ultra", qualityLabel Grass.Ultra)

[<Fact>]
let ``benchmark quality option is parsed from argv`` () =
    Assert.Equal(Ok None, parseQuality [||])
    Assert.Equal(Ok None, parseQuality [| "--benchmark-final" |])
    Assert.Equal(Ok (Some Grass.Low), parseQuality [| "--benchmark-final"; "--benchmark-quality"; "low" |])
    Assert.Equal(Ok (Some Grass.Medium), parseQuality [| "--benchmark-quality=medium" |])
    Assert.Equal(Ok (Some Grass.Ultra), parseQuality [| "--benchmark-quality"; "ULTRA" |])
    Assert.Equal(Ok (Some Grass.High), parseQuality [| "--benchmark-quality=high" |])
    match parseQuality [| "--benchmark-final"; "--benchmark-quality"; "extreme" |] with
    | Error message -> Assert.Contains("extreme", message)
    | Ok _ -> Assert.Fail "invalid quality must be rejected"
    match parseQuality [| "--benchmark-final"; "--benchmark-quality" |] with
    | Error message -> Assert.Contains("--benchmark-quality requires", message)
    | Ok _ -> Assert.Fail "missing quality value must be rejected"

[<Fact>]
let ``benchmark report records the resolved quality and fixed camera route`` () =
    let frames = Array.init 100 (fun _ -> 16.0f)
    let sample = { FrameMs = frames; ColdFirstEnableMs = 5.0f; DirectoryBuildMs = 1.5f; PatchBuildMs = 12.0f; Quality = Grass.Medium; ResidentBytes = 1024L; Evictions = 0; DrawCalls = 3; PeakResidentPatches = 4; FixtureValid = true; TraversalError = ""; Hardware = "reference"; Fixture = Standard; PaintLayers = 0; PaintBytes = 0L }
    let reportText = report Final sample
    Assert.Contains("quality: Medium", reportText)
    Assert.Contains("camera route: warm-up 10 s at (10.0, 1.7, 10.0) facing +X", reportText)
    Assert.Contains("30 s walk to (90.0, 1.7, 10.0), turn 180 deg, return to (10.0, 1.7, 10.0)", reportText)
    Assert.Contains("1.7 m eye height", reportText)
    // A non-High final quality records detail/range comparisons, not SC-005 acceptance.
    Assert.Contains("SC-005 acceptance: not applicable", reportText)
    Assert.DoesNotContain("SC-005 pass", reportText)
    Assert.False(passesSC005 Final sample)
    Assert.Equal(0, exitCode Final sample)
    Assert.Equal(0, exitCode Final { sample with Quality = Grass.Low; FrameMs = Array.init 100 (fun _ -> 30.0f) })
    Assert.Equal(0, exitCode Final { sample with Quality = Grass.High })
    // Invalid samples still fail regardless of quality.
    Assert.Equal(1, exitCode Final { sample with FixtureValid = false })

[<Fact>]
let ``cold completion is only accepted during the opening-camera warm-up`` () =
    Assert.True(coldInWarmUp 9.0f 4 4)
    Assert.False(coldInWarmUp 10.0f 4 4)
    Assert.False(coldInWarmUp 12.0f 4 4)
    Assert.False(coldInWarmUp 9.0f 4 3)
    let frames = Array.init 100 (fun _ -> 16.0f)
    let valid = { FrameMs = frames; ColdFirstEnableMs = 5.0f; DirectoryBuildMs = 1.5f; PatchBuildMs = 12.0f; Quality = Grass.High; ResidentBytes = 1024L; Evictions = 0; DrawCalls = 3; PeakResidentPatches = 4; FixtureValid = true; TraversalError = ""; Hardware = "reference"; Fixture = Standard; PaintLayers = 0; PaintBytes = 0L }
    let incomplete = { valid with ColdFirstEnableMs = 0.0f; TraversalError = ColdIncompleteError }
    Assert.False(isValid incomplete)
    Assert.False(passesSC005 Final incomplete)
    Assert.Equal(1, exitCode Final incomplete)
    Assert.Contains(ColdIncompleteError, String.concat "; " (validate incomplete))

[<Fact>]
let ``benchmark preview enables disabled grass effects`` () =
    let grass = TestSupport.grassSurface Surface.ImportedBase [||] { Grass.defaultEffect with Enabled = false }
    let library = TestSupport.addLayeredDefinition "G" grass ShaderLibrary.empty
    let enabled = enableGrass library
    match ShaderLibrary.tryFind "G" enabled with
    | Some definition ->
        match definition.Program with
        | Surface.Static (Surface.Grass (_, effect)) -> Assert.True(effect.Enabled)
        | _ -> Assert.Fail "grass program expected"
    | None -> Assert.Fail "definition missing"


[<Fact>]
let ``fixture selection parses standard multi-map and painted-lighting modes`` () =
    Assert.Equal(Ok Standard, parseFixture [||])
    Assert.Equal(Ok Standard, parseFixture [| "--benchmark-fixture"; "standard" |])
    Assert.Equal(Ok MultiMap, parseFixture [| "--benchmark-fixture"; "multi-map" |])
    Assert.Equal(Ok PaintedLighting, parseFixture [| "--benchmark-fixture=painted-lighting" |])
    match parseFixture [| "--benchmark-fixture"; "extreme" |] with
    | Error message -> Assert.Contains("extreme", message)
    | Ok _ -> Assert.Fail "invalid fixture must be rejected"
    match parseFixture [| "--benchmark-fixture" |] with
    | Error message -> Assert.Contains("--benchmark-fixture requires", message)
    | Ok _ -> Assert.Fail "missing fixture value must be rejected"

[<Fact>]
let ``fixture paint maps share one layout and validate`` () =
    let multi = fixturePaints 0.0f 0.0f 100.0f 100.0f MultiMap
    Assert.Equal(3, multi.Count)
    let layouts =
        multi
        |> Map.toList
        |> List.map (fun (_, paint) ->
            match paint with
            | SplatMap.Painted map -> SplatMap.layoutOf map
            | SplatMap.Damaged _ -> failwith "fixture paint must not be damaged")
    let firstLayout = layouts |> List.head
    for layout in layouts do Assert.Equal(firstLayout, layout)
    for KeyValue (_, paint) in multi do
        match paint with
        | SplatMap.Painted map -> Assert.Equal(Ok (), SplatMap.validateMap map)
        | SplatMap.Damaged _ -> Assert.Fail "damaged fixture paint"
    let lighting = fixturePaints 0.0f 0.0f 100.0f 100.0f PaintedLighting
    Assert.Equal(1, lighting.Count)
    match lighting |> Map.toList |> List.head |> snd with
    | SplatMap.Painted map -> Assert.Equal(Ok (), SplatMap.validateMap map)
    | SplatMap.Damaged _ -> Assert.Fail "damaged fixture paint"
    Assert.Empty(fixturePaints 0.0f 0.0f 100.0f 100.0f Standard)

[<Fact>]
let ``fixture benchmarks require and report resident paint layers and memory`` () =
    let frames = Array.init 100 (fun _ -> 16.0f)
    let multiSample : Sample =
        { FrameMs = frames; ColdFirstEnableMs = 5.0f; DirectoryBuildMs = 1.5f; PatchBuildMs = 12.0f; Quality = Grass.High
          Fixture = MultiMap; PaintLayers = 3; PaintBytes = 1024L; ResidentBytes = 1024L; Evictions = 0; DrawCalls = 3
          PeakResidentPatches = 4; FixtureValid = true; TraversalError = ""; Hardware = "reference" }
    Assert.True(isValid multiSample)
    let text = report Final multiSample
    Assert.Contains("fixture: multi-map", text)
    Assert.Contains("resident paint layers: 3", text)
    Assert.Contains("resident paint texture bytes: 1024", text)
    Assert.False(isValid { multiSample with PaintLayers = 2 })
    Assert.False(isValid { multiSample with PaintBytes = 0L })
    let lightingSample = { multiSample with Fixture = PaintedLighting; PaintLayers = 2 }
    Assert.True(isValid lightingSample)
    Assert.False(isValid { lightingSample with PaintLayers = 1 })


[<Fact>]
let ``informational fixtures report measurements without the SC-005 performance gate`` () =
    let slowFrames = Array.init 100 (fun _ -> 30.0f)
    let multiSample : Sample =
        { FrameMs = slowFrames; ColdFirstEnableMs = 5.0f; DirectoryBuildMs = 1.5f; PatchBuildMs = 12.0f; Quality = Grass.High
          Fixture = MultiMap; PaintLayers = 3; PaintBytes = 1024L; ResidentBytes = 1024L; Evictions = 0; DrawCalls = 3
          PeakResidentPatches = 4; FixtureValid = true; TraversalError = ""; Hardware = "reference" }
    Assert.True(isValid multiSample)
    Assert.False(passesSC005 Final multiSample)
    Assert.Equal(0, exitCode Final multiSample)
    Assert.Contains("SC-005 acceptance: not applicable (fixture multi-map is informational)", report Final multiSample)
    Assert.DoesNotContain("SC-005 pass", report Final multiSample)
    let lightingSample = { multiSample with Fixture = PaintedLighting; PaintLayers = 2 }
    Assert.False(passesSC005 Final lightingSample)
    Assert.Equal(0, exitCode Final lightingSample)
    Assert.Contains("fixture painted-lighting is informational", report Final lightingSample)
    let standardSample = { multiSample with Fixture = Standard; PaintLayers = 0; PaintBytes = 0L }
    Assert.False(passesSC005 Final standardSample)
    Assert.Equal(2, exitCode Final standardSample)


[<Fact>]
let ``multi-map fixture density channel renders full grass coverage`` () =
    let multi = fixturePaints 0.0f 0.0f 100.0f 100.0f MultiMap
    match Map.tryFind (SplatMap.Extra fixtureExtraGrassMapId) multi with
    | Some (SplatMap.Painted map) ->
        Assert.Equal(255uy, map.Weights.[0])
        Assert.Equal(1.0f, float32 map.Weights.[0] / 255.0f)
    | _ -> Assert.Fail "the multi-map fixture must paint its density map"
