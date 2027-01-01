module ProjectTests

// The project file (spec 095), asserted headlessly: the round trip, the file handling (absent / damaged /
// unknown version / atomic write / failed write), and the change-driven persist. Nothing here opens a window,
// a GPU or a device — the codec is pure and the file I/O is `System.IO` over a temp directory. The suite is
// serialized (`xunit.runner.json`), so the persist test may set the current directory to a temp dir.

open System
open System.Collections.Generic
open System.Globalization
open System.IO
open System.Numerics
open Xunit
open Prime
open Cue
open Dialogue
open Entity
open ScenarioZone
open ScenarioRegistry
open ZoneTemplate
open TextureCompression
open TestSupport

// ── spec 132 shader program fixtures ──

let private testLibrary : ShaderLibrary.ShaderLibrary =
    ([ { ShaderLibrary.Name = "Standard"; Program = Surface.defaultStandard }
       { Name = "Anime"; Program = Surface.defaultActor }
       { Name = "SchoolGlass"; Program = TestSupport.windowProgram Surface.canonicalInside }
       { Name = "SchoolGlassCel"; Program = TestSupport.windowProgram Surface.canonicalInside } ] : ShaderLibrary.ShaderDefinition list)
    |> ShaderLibrary.ofList
    |> function Ok library -> library | Error reason -> failwith reason

let private enc (registry: Registry) : string = Project.encode testLibrary None registry
let private dec (text: string) : Registry = (Project.decode text).Scenarios
let private loadFrom (path: string) : Registry = (Project.loadFrom path).Scenarios
let private standardSettings : LayerSettings = { TestSupport.testLayerSettings with Shader = Surface.staticShaderOnly "Standard" }

// ── fixtures ──

// An authored zone: a light and prop in its staging, an actor, a chained waypoint pair, and a trigger whose cue
// does something — every shape the file must carry.
let private authoredZone () : ScenarioZone =
    { Staging =
        { Layers = [||]
          Wind = Grass.defaultWind
          Light = { Pitch = 30.0f; Yaw = 45.0f; Color = Vector3(1.0f, 0.5f, 0.25f); Ambient = 0.2f }
          Skydome = { Mode = Skydome.Procedural; Zenith = Vector3(0.1f, 0.2f, 0.3f); Horizon = Vector3(0.4f, 0.5f, 0.6f); Panorama = None; Rotation = 0.0f; Brightness = 1.0f }
          Props = [| { Base = entity "crate"; AssetId = Some "crate"; SubmeshIndex = 0; SubmeshCount = 1; Surfaces = { Whole = Some (Surface.staticShaderOnly "Standard"); Slots = [||] }; Paints = Map.empty } |] }
      Actors = [| { Base = entity "aiko"; AssetId = "aiko"; ShowCollider = false; Physics = dynamicPhysics; Shader = Some (Surface.ActorShaderReference "Anime") } |]
      Waypoints = [| { Base = entity "a"; Next = Some 1 }; { Base = entity "b"; Next = None } |]
      Triggers = [| { Base = entity "area"
                      Radius = 1.5f
                      Height = 2.0f
                      Prompt = "Look"
                      Cues = { Enter = Exposit("hi", Kind.Dialogue); Exit = Print "bye"; Interact = Wait 1.0 } } |] }

/// A library with a registered scenario (two zones, a cue) and a named-but-unregistered one.
let private library () : Registry =
    let contents =
        { Zones = Map.ofList [ "start", authoredZone (); "island", { authoredZone () with Actors = [||] } ]
          Cue = Sequence(Wait 1.0, FDeque.ofList [ Exposit("hello", Kind.Dialogue) ]) }
    setContents "Intro" (Some contents) (add "Draft" (create ()))

/// A zone whose one trigger's enter cue is `cue`, so a cue alone can be put through the file.
let private zoneWithCue (cue: Cue) : ScenarioZone =
    { authoredZone () with
        Triggers = [| { Base = entity "area"
                        Radius = 1.0f
                        Height = 1.0f
                        Prompt = ""
                        Cues = { noTriggerCues with Enter = cue } } |] }

/// Encode and decode `cue` as a registered scenario's trigger enter cue.
let private cueRoundTrip (cue: Cue) : Cue =
    let contents = { Zones = Map.ofList [ "start", zoneWithCue cue ]; Cue = Fin }
    let registry = setContents "Intro" (Some contents) (create ())
    let reloaded = dec (enc registry)
    (Map.find "start" (Option.get (tryContents "Intro" reloaded)).Zones).Triggers.[0].Cues.Enter

let private tempPath (stem: string) : string =
    Path.Combine(Path.GetTempPath(), sprintf "sugoi-%s-%s.manifest" stem (Guid.NewGuid().ToString "N"))

// Locate a checked-in fixture by walking up from the test output directory.
let private findRepoFile (relative: string) : string =
    let rec up (dir: DirectoryInfo) (depth: int) : string option =
        if depth > 8 then None
        else
        let candidate = Path.Combine(dir.FullName, relative)
        if File.Exists candidate then Some candidate
        elif dir.Parent = null then None
        else up dir.Parent (depth + 1)
    let found = up (DirectoryInfo(AppContext.BaseDirectory)) 0
    match found with
    | Some path -> path
    | None -> failwithf "%s not found relative to the test output directory" relative

[<Fact>]
let ``the bundled Midori School manifest converts to format 7 preserving every fade direction`` () =
    let snapshot = Project.loadFrom (findRepoFile "project.manifest")
    let registry = snapshot.Scenarios
    let contents = (tryContents "Midori School" registry).Value
    let zone = Map.find "start" contents.Zones
    let rows = ResizeArray<string>()
    for layer in zone.Staging.Layers do
        for surface in layer.Settings.PartSurfaces do
            match surface.Assignments.Whole with
            | Some assignment when assignment.Shader = Some (Surface.StaticShaderReference "SchoolGlass") ->
                match assignment.Overrides.Inside with
                | Some inside ->
                    let direction =
                        sprintf "%s,%s,%s"
                            (inside.X.ToString(CultureInfo.InvariantCulture))
                            (inside.Y.ToString(CultureInfo.InvariantCulture))
                            (inside.Z.ToString(CultureInfo.InvariantCulture))
                    rows.Add(String.Join("\t", [| "Midori School"; "start"; layer.Name; surface.Name; string surface.SubmeshIndex; string surface.SubmeshCount; direction |]))
                | None -> ()
            | _ -> ()
    let actual = rows |> Seq.sort |> Seq.toArray
    let expected =
        File.ReadAllLines(findRepoFile "test/fixtures/midori-fades.txt")
        |> Array.filter (fun line -> not (String.IsNullOrWhiteSpace line) && not (line.StartsWith "#"))
        |> Array.sort
    Assert.Equal<string array>(expected, actual)

// ── the round trip (FR-003, FR-004, FR-011) ──

[<Fact>]
let ``a library round-trips through encode and decode, equal scenario for scenario`` () =
    let registry = library ()
    let reloaded = dec (enc registry)
    // The names, their order and every authored field: the reloaded library re-encodes to the saved text.
    Assert.Equal<string list>(names registry, names reloaded)
    Assert.Equal(enc registry, enc reloaded)

    // The named-but-unregistered scenario survives as unregistered.
    Assert.True((tryContents "Draft" reloaded).IsNone)

    // The meaningful shapes: a chained waypoint pair with a real chain end, and a trigger's authored cue.
    let main = Map.find "start" (Option.get (tryContents "Intro" reloaded)).Zones
    Assert.Equal(2, Array.length main.Waypoints)
    Assert.Equal(Some 1, main.Waypoints.[0].Next)
    Assert.Equal(None, main.Waypoints.[1].Next)
    Assert.Equal(1, Array.length main.Triggers)
    Assert.Equal(Exposit("hi", Kind.Dialogue), main.Triggers.[0].Cues.Enter)
    Assert.Equal(Print "bye", main.Triggers.[0].Cues.Exit)
    Assert.Equal(Wait 1.0, main.Triggers.[0].Cues.Interact)

[<Fact>]
let ``the physics setting round-trips through the project file`` () =
    let physics = { dynamicPhysics with Mass = 123.0f; Friction = 1.5f; Restitution = 0.8f; GravityFactor = 2.0f }
    let zone = { authoredZone () with Actors = [| { Base = entity "npc"; AssetId = "aiko"; ShowCollider = false; Physics = physics; Shader = Some (Surface.ActorShaderReference "Anime") } |] }
    let contents = { Zones = Map.ofList [ "start", zone ]; Cue = Fin }
    let registry = setContents "Intro" (Some contents) (create ())
    let text = enc registry
    Assert.Contains("[Physics", text)
    let reloaded = dec text
    let actor = (Map.find "start" (Option.get (tryContents "Intro" reloaded)).Zones).Actors.[0]
    Assert.Equal(123.0f, actor.Physics.Mass)
    Assert.Equal(1.5f, actor.Physics.Friction)
    Assert.Equal(0.8f, actor.Physics.Restitution)
    Assert.Equal(2.0f, actor.Physics.GravityFactor)
    Assert.Equal(Dynamic, actor.Physics.Mobility)

[<Fact>]
let ``an actor record without a physics field decodes as dynamic`` () =
    let entityDto : Project.EntityDto =
        { Name = "aiko"; Position = { X = 0.0f; Y = 0.0f; Z = 0.0f }; Rotation = { X = 0.0f; Y = 0.0f; Z = 0.0f; W = 1.0f }
          Scale = { X = 1.0f; Y = 1.0f; Z = 1.0f }; Enabled = true; Visible = true; Selectable = true; Draggable = true }
    let staging : Project.StagingDto =
        { Layers = Some [||]
          Wind = None
          Environment = None
          Light = { Pitch = 0.0f; Yaw = 0.0f; Color = { X = 1.0f; Y = 1.0f; Z = 1.0f }; Ambient = 0.1f }
          Skydome = { Enabled = false; Zenith = { X = 0.0f; Y = 0.0f; Z = 1.0f }; Horizon = { X = 1.0f; Y = 1.0f; Z = 1.0f }; Mode = None; Panorama = None; Rotation = None; Brightness = None }
          Props = [||] }
    let zone : Project.ZoneDto =
        { Staging = staging
          Actors = [| { Base = entityDto; AssetId = "aiko"; ShowCollider = false; Physics = None; Shader = Some "Cel" } |]
          Waypoints = [||]
          Triggers = [||] }
    let project : Project.Project =
        { Version = 14
          Textures = None
          Shaders = [| { Name = "Cel"; Program = Project.AnimeActor } |]
          DefaultActorShader = None
          Scenarios = [| { Name = "Legacy"; Contents = Some { Zones = Map.ofList [ "start", zone ]; Cue = Fin } } |] }

    let text = PrettyPrinter.prettyPrintValue project PrettyPrinter.defaultPrinter
    let reloaded = dec text
    let actor = (Map.find "start" (Option.get (tryContents "Legacy" reloaded)).Zones).Actors.[0]
    Assert.Equal(Dynamic, actor.Physics.Mobility)
    Assert.Equal(dynamicPhysics, actor.Physics)

[<Fact>]
let ``an out-of-range physics value is rejected on decode`` () =
    let zone = { authoredZone () with Actors = [| { Base = entity "npc"; AssetId = "aiko"; ShowCollider = false; Physics = { dynamicPhysics with Mass = 1000.0f }; Shader = Some (Surface.ActorShaderReference "Anime") } |] }
    let contents = { Zones = Map.ofList [ "start", zone ]; Cue = Fin }
    let registry = setContents "Intro" (Some contents) (create ())
    Assert.Throws<ArgumentException>(fun () -> dec (enc registry) |> ignore) |> ignore

[<Fact>]
let ``every dialogue ending shape round-trips, and the old exposit stays cue-managed`` () =
    let cases =
        [ Exposit("hi", Kind.Dialogue)
          ExpositWith("hi", Kind.Dialogue, Set.empty, ValueNone)
          ExpositWith("hi", Kind.Dialogue, Set.singleton ByPlayer, ValueNone)
          ExpositWith("hi", Kind.Thought, Set.singleton ByTimeout, ValueSome 3.5)
          ExpositWith("hi", Kind.Dialogue, Set.ofList [ ByPlayer; ByTimeout ], ValueSome 3.5)
          ExpositWait("hi", Kind.Dialogue, Set.empty, ValueNone)
          ExpositWait("hi", Kind.Dialogue, Set.singleton ByPlayer, ValueNone)
          ExpositWait("hi", Kind.Dialogue, Set.ofList [ ByPlayer; ByTimeout ], ValueSome 3.5)
          ExpositWaitState("hi", Kind.Dialogue, Set.empty, ValueNone)
          ExpositWaitState("hi", Kind.Dialogue, Set.ofList [ ByPlayer; ByTimeout ], ValueSome 3.5)
          CloseExposition ]

    for cue in cases do
        Assert.Equal(cue, cueRoundTrip cue)

    // the two-argument form persisted by earlier projects is the empty set, exactly
    match cueRoundTrip (Exposit("hi", Kind.Dialogue)) with
    | Exposit (text, Kind.Dialogue) -> Assert.Equal("hi", text)
    | other -> Assert.Fail(sprintf "the old Exposit decoded as %A" other)

[<Fact>]
let ``every loop condition and a nested loop round-trip`` () =
    let cases =
        [ Loop(Always, Fin)
          Loop(Times 3, Exposit("hi", Kind.Dialogue))
          Loop(Until "MetAiko", Sequence(Wait 1.0, FDeque.ofList [ Exposit("hi", Kind.Dialogue) ]))
          Loop(Times 2, Loop(Until "stop", Sequence(Fin, FDeque.ofList [ Wait 0.5 ]))) ]

    for cue in cases do
        Assert.Equal(describe cue, describe (cueRoundTrip cue))

[<Fact>]
let ``a cue written before loops still round-trips`` () =
    let cue = Sequence(Wait 1.0, FDeque.ofList [ Exposit("old", Kind.Dialogue) ])
    Assert.Equal(describe cue, describe (cueRoundTrip cue))

[<Fact>]
let ``a captured scene round-trips`` () =
    let zones = Dictionary<string, Zone.Zone>()
    let main = TestSupport.newZone ()
    do ignore (Zone.spawnWaypoint main (entity "start"))
    let pupil = actor "pupil"
    do ignore (main.Actors.Add({ pupil with State = { pupil.State with Shader = Some (Surface.ActorShaderReference "Anime") } }))
    zones.[GameplayState.startZone] <- main

    let registry = setContents "Intro" (Some (ScenarioRegistry.capture zones Fin)) (create ())

    Assert.Equal(enc registry, enc (dec (enc registry)))

[<Fact>]
let ``shader names with spaces brackets semicolons and backslashes round-trip through the manifest`` () =
    let names = [ "A B"; "A[B]"; "A;B"; "A\\B" ]
    let library =
        names
        |> List.mapi (fun i name -> { ShaderLibrary.Name = name; Program = (if i % 2 = 0 then Surface.defaultStandard else TestSupport.windowProgram Vector3.UnitZ) } : ShaderLibrary.ShaderDefinition)
        |> ShaderLibrary.ofList
        |> function
            | Ok library -> library
            | Error reason -> failwith reason
    let snapshot = Project.decode (Project.encode library None (create ()))
    Assert.Equal<Set<string>>(Set.ofList names, snapshot.Shaders |> Map.keys |> Set.ofSeq)

[<Fact>]
let ``shader name acceptance agrees with the actual manifest round trip`` () =
    let candidates =
        [ "Standard"; "A B"; "A[B]"; "A;B"; "A\\B"; "#Glass"; "Glass;Edge"; "Glass #1"; "Glass'1"; "Glass(1)"; "1.5"
          "#1"; ";Glass"; "#ff"; "Cloud \"Bright\""; "Glass##Day"; "Two\nLines"; "  padded"; "" ]
    for name in candidates do
        let definition : ShaderLibrary.ShaderDefinition = { ShaderLibrary.Name = name; Program = Surface.defaultStandard }
        match ShaderLibrary.ofList [ definition ] with
        | Error _ -> ()
        | Ok library ->
            let reloaded = Project.decode (Project.encode library None (create ()))
            Assert.True((Map.containsKey name reloaded.Shaders), sprintf "accepted %A but the manifest did not round-trip" name)
    for bad in [ "#1"; ";Glass"; "#ff"; "Cloud \"Bright\""; "Glass##Day"; "Red###Glass"; "  padded"; "" ] do
        let rejected = ShaderLibrary.ofList [ { ShaderLibrary.Name = bad; Program = Surface.defaultStandard } ]
        Assert.True(Result.isError rejected, sprintf "expected %A to be rejected" bad)

[<Fact>]
let ``registered assignments using special-character shader names round-trip`` () =
    let names = [ "A B"; "Glass;Edge"; "#Glass"; "A[B]" ]
    let library =
        names
        |> List.map (fun name -> { ShaderLibrary.Name = name; Program = Surface.defaultStandard } : ShaderLibrary.ShaderDefinition)
        |> ShaderLibrary.ofList
        |> function
            | Ok library -> library
            | Error reason -> failwith reason
    let layerAt (index: int) (name: string) : LayerTemplate =
        { Name = sprintf "layer%d" index
          AssetId = "room"
          Placement = transformIdentity
          Settings = { TestSupport.testLayerSettings with Shader = Surface.staticShaderOnly name }
          Link = Linked
          Parts = [||]
          PartMotions = Map.empty }
    let propAt (index: int) (name: string) : PropState =
        { Base = entity (sprintf "prop%d" index)
          AssetId = Some "crate"
          SubmeshIndex = 0
          SubmeshCount = 1
          Surfaces = { Whole = Some (Surface.staticShaderOnly name); Slots = [||] }
          Paints = Map.empty }
    let zone =
        { authoredZone () with
            Actors = [||]
            Staging =
                { (authoredZone ()).Staging with
                    Layers = names |> List.mapi layerAt |> List.toArray
                    Props = names |> List.mapi propAt |> List.toArray } }
    let contents : ScenarioContents = { Zones = Map.ofList [ "start", zone ]; Cue = Fin }
    let registry = setContents "Intro" (Some contents) (create ())
    let snapshot = Project.decode (Project.encode library None registry)
    Assert.Equal<Set<string>>(Set.ofList names, snapshot.Shaders |> Map.keys |> Set.ofSeq)
    let reloaded = Map.find "start" (Option.get (tryContents "Intro" snapshot.Scenarios)).Zones
    for i, name in List.indexed names do
        Assert.Equal(Some (Surface.StaticShaderReference name), reloaded.Staging.Layers.[i].Settings.Shader.Shader)
        Assert.Equal(Some (Surface.StaticShaderReference name), reloaded.Staging.Props.[i].Surfaces.Whole.Value.Shader)

[<Fact>]
let ``an empty library and exact real numbers round-trip`` () =
    let empty = create ()
    Assert.Equal(enc empty, enc (dec (enc empty)))

    let reloaded = dec (enc (library ()))
    let light = (Map.find "start" (Option.get (tryContents "Intro" reloaded)).Zones).Staging.Light
    Assert.Equal(0.2f, light.Ambient)
    Assert.Equal(Vector3(1.0f, 0.5f, 0.25f), light.Color)

// ── a missing file (FR-008) ──

[<Fact>]
let ``a missing file yields the empty library, reports nothing, and is not created`` () =
    let path = tempPath "absent"
    let before = Diagnostics.errorCount ()
    let registry = loadFrom path
    Assert.Empty(names registry)
    Assert.Equal(before, Diagnostics.errorCount ())
    Assert.False(File.Exists path)

// ── change-driven persist (FR-005, FR-012, FR-013, FR-015, SC-007) ──

[<Fact>]
let ``persist writes on a change and nothing when unchanged, and touches nothing but the library`` () =
    withTempDir (fun _ ->
        // the first persist writes; the same instance again writes nothing
        let registry = library ()
        let store = Project.createStore ()
        do Project.persist store testLibrary None registry
        Assert.True(File.Exists "project.manifest")
        let written = File.GetLastWriteTimeUtc "project.manifest"
        do Project.persist store testLibrary None registry
        Assert.Equal(written, File.GetLastWriteTimeUtc "project.manifest")

        // Content-based, so a write cannot hide behind an unchanged timestamp: plant a sentinel and
        // confirm an unchanged library leaves the file byte-for-byte alone (F-80).
        do File.WriteAllText("project.manifest", "sentinel")
        do Project.persist store testLibrary None registry
        Assert.Equal("sentinel", File.ReadAllText "project.manifest")

        // a change (a new instance) is written
        do Project.persist store testLibrary None (remove "Draft" registry)
        Assert.DoesNotContain("Draft", File.ReadAllText "project.manifest")

        // an undo restores the prior instance, and the file holds the scenario again
        do Project.persist store testLibrary None registry
        Assert.Contains("Draft", File.ReadAllText "project.manifest")

        // a write and a load touch nothing but the library: the undo history and the zones are untouched
        let mutable state = headlessState ()
        let undoBefore = state.Editor.Undo
        let zonesBefore = state.Zones.Count
        do Project.persist state.Project state.Shaders state.DefaultActorShader state.Scenarios
        state.Scenarios <- loadFrom "project.manifest"
        Assert.Equal(undoBefore, state.Editor.Undo)
        Assert.Equal(zonesBefore, state.Zones.Count))

[<Fact>]
let ``a failed write is not recorded as written and is retried after the interval`` () =
    // F-03: a failure must leave the edit pending (so a retry can land it) without attempting or
    // reporting once per frame. The target is made unwritable by placing a directory where the file
    // must go; removing it restores the path.
    withTempDir (fun _ ->
        do Directory.CreateDirectory "project.manifest" |> ignore
        let registry = library ()
        let store = Project.createStore ()
        let before = Diagnostics.errorCount ()
        do Project.persist store testLibrary None registry
        Assert.True(Diagnostics.errorCount () > before)
        do Directory.Delete("project.manifest", true)
        Assert.False(File.Exists "project.manifest")

        // below the 0.5 s retry interval: no attempt, so no new report and no file
        let before = Diagnostics.errorCount ()
        do Project.persistFrame store 0.2 testLibrary None registry
        Assert.Equal(before, Diagnostics.errorCount ())
        Assert.False(File.Exists "project.manifest")

        // past the interval: the pending edit is retried and lands
        do Project.persistFrame store 0.4 testLibrary None registry
        Assert.True(File.Exists "project.manifest")
        Assert.Equal<string list>(names registry, names (loadFrom "project.manifest")))

// ── a damaged file (FR-009, FR-010) ──

[<Fact>]
let ``a malformed file is reported, yields the empty library, and is left unchanged`` () =
    let path = tempPath "malformed"
    do File.WriteAllText(path, "this is not a project file")
    try
        let before = Diagnostics.errorCount ()
        Assert.Empty(names (loadFrom path))
        Assert.True(Diagnostics.errorCount () > before)
        Assert.Equal("this is not a project file", File.ReadAllText path)
    finally
        do File.Delete path

[<Fact>]
let ``an unknown version is treated as a damaged file`` () =
    let path = tempPath "version"
    do File.WriteAllText(path, "[[Version 99] [Scenarios []]]")
    try
        let before = Diagnostics.errorCount ()
        Assert.Empty(names (loadFrom path))
        Assert.True(Diagnostics.errorCount () > before)
        Assert.Equal("[[Version 99] [Scenarios []]]", File.ReadAllText path)
    finally
        do File.Delete path

// ── the atomic write (FR-006, SC-006) ──

[<Fact>]
let ``saveTo writes atomically, leaves no temporary, and reloads`` () =
    let path = tempPath "save"
    try
        do Project.saveTo path testLibrary None (library ())
        Assert.True(File.Exists path)
        Assert.False(File.Exists(path + ".tmp"))
        Assert.Equal<string list>(names (library ()), names (loadFrom path))
    finally
        do File.Delete path

[<Fact>]
let ``a failed write is reported and leaves the existing good file`` () =
    let dir = Path.Combine(Path.GetTempPath(), sprintf "sugoi-fail-%s" (Guid.NewGuid().ToString "N"))
    do Directory.CreateDirectory dir |> ignore
    try
        let path = Path.Combine(dir, "project.manifest")
        do Project.saveTo path testLibrary None (library ())
        let good = File.ReadAllText path

        // a target whose parent directory does not exist: the write cannot complete
        let before = Diagnostics.errorCount ()
        do Project.saveTo (Path.Combine(dir, "missing-subdir", "project.manifest")) testLibrary None (library ())

        Assert.True(Diagnostics.errorCount () > before)
        Assert.Equal(good, File.ReadAllText path)
    finally
        do Directory.Delete(dir, true)

// ── live reload: an external change (spec 096 FR-001..FR-003, FR-007, SC-004) ──

[<Fact>]
let ``an external edit is picked up, a rename-over save too, and the game's own write is not`` () =
    withTempDir (fun _ ->
        // the game writes the library, so the file holds a baseline
        let registry = library ()
        let store = Project.createStore ()
        do Project.persist store testLibrary None registry
        Assert.True((Project.pollExternal store 1.0).IsNone) // our own write is not a change

        // an external rewrite is picked up
        let changed = setContents "Intro" None registry
        do File.WriteAllText("project.manifest", enc changed)
        match Project.pollExternal store 1.0 with
        | Some reloaded -> Assert.Equal(enc changed, enc reloaded.Scenarios)
        | _ -> Assert.Fail "the external rewrite was not picked up"

        // a temp-file-then-rename save is picked up the same way (a content poll, not an event)
        do File.WriteAllText("project.manifest.tmp", enc registry)
        do File.Move("project.manifest.tmp", "project.manifest", true)
        match Project.pollExternal store 1.0 with
        | Some reloaded -> Assert.Equal(enc registry, enc reloaded.Scenarios)
        | _ -> Assert.Fail "the rename-over save was not picked up"

        // an identical rewrite is not a change
        Assert.True((Project.pollExternal store 1.0).IsNone)

        // installing a reload touches nothing but the library
        let mutable state = headlessState ()
        let undoBefore = state.Editor.Undo
        let zonesBefore = state.Zones.Count
        state.Scenarios <- registry
        Assert.Equal(undoBefore, state.Editor.Undo)
        Assert.Equal(zonesBefore, state.Zones.Count))

// ── live reload: a damaged or deleted file keeps the running library (spec 096 FR-004, FR-005, SC-003) ──

[<Fact>]
let ``a damaged or deleted external file leaves the running library alone`` () =
    withTempDir (fun _ ->
        let store = Project.createStore ()
        do File.WriteAllText("project.manifest", enc (library ()))
        do ignore (Project.load store) // establish the baseline

        // a malformed write is reported and installs nothing, and the file is left alone
        do File.WriteAllText("project.manifest", "not a project")
        let before = Diagnostics.errorCount ()
        Assert.True((Project.pollExternal store 1.0).IsNone)
        Assert.True(Diagnostics.errorCount () > before)
        Assert.Equal("not a project", File.ReadAllText "project.manifest")

        // a later valid write is still picked up (the retry self-heals)
        do File.WriteAllText("project.manifest", enc (setContents "Intro" None (library ())))
        Assert.True((Project.pollExternal store 1.0).IsSome)

        // a deletion installs nothing
        do File.Delete "project.manifest"
        Assert.True((Project.pollExternal store 1.0).IsNone))

// ── the gate and the interval (spec 096 FR-001, FR-008, FR-011) ──

[<Fact>]
let ``the poll gate is pure, defaults to on, and the interval suppresses a second immediate read`` () =
    withTempDir (fun _ ->
        Assert.True((EditorState.create ()).LiveReload)
        Assert.True(Project.pollEnabled true true)
        Assert.False(Project.pollEnabled true false)
        Assert.False(Project.pollEnabled false true)
        Assert.False(Project.pollEnabled false false)

        let store = Project.createStore ()
        do File.WriteAllText("project.manifest", enc (library ()))
        do ignore (Project.load store)
        // read once to zero the interval accumulator
        do File.WriteAllText("project.manifest", enc (setContents "Intro" None (library ())))
        do ignore (Project.pollExternal store 1.0)

        // a fresh external change, just below and then past the interval
        do File.WriteAllText("project.manifest", enc (library ()))
        Assert.True((Project.pollExternal store 0.1).IsNone)
        Assert.True((Project.pollExternal store 0.1).IsNone)
        Assert.True((Project.pollExternal store 0.1).IsSome))

// ── per-store state and gameplay-state store sharing (spec 105) ──

[<Fact>]
let ``project stores are independent and a copied gameplay state shares its store`` () =
    withTempDir (fun _ ->
        let first = Project.createStore ()
        let second = Project.createStore ()
        let registry = library ()
        do Project.persist first testLibrary None registry
        Assert.True(obj.ReferenceEquals(first.LastWritten.Scenarios, registry))
        Assert.False(obj.ReferenceEquals(second.LastWritten, registry))
        Assert.False(obj.ReferenceEquals(first, second))

        let state = headlessState ()
        let copy = state
        Assert.True(obj.ReferenceEquals(state.Project, copy.Project))
        Assert.False(obj.ReferenceEquals(state.Project, second)))

// ── the MCP s-syntax helpers (spec 108 FR-010, FR-013) ──

[<Fact>]
let ``a bare scenario contents fragment round-trips and rejects malformed or out-of-range text`` () =
    let contents =
        { Zones = Map.ofList [ "start", authoredZone () ]
          Cue = Sequence(Wait 1.0, FDeque.ofList [ Exposit("hello", Kind.Dialogue) ]) }
    let text = Project.encodeContents contents
    match Project.tryDecodeContents text with
    | Ok reloaded -> Assert.Equal(Project.encodeContents contents, Project.encodeContents reloaded)
    | Error message -> Assert.Fail message
    Assert.True((Project.tryDecodeContents "not scenario contents").IsError)

    let badZone =
        { authoredZone () with
            Actors = [| { Base = entity "npc"; AssetId = "aiko"; ShowCollider = false
                          Physics = { dynamicPhysics with Mass = 1000.0f }
                          Shader = Some (Surface.ActorShaderReference "Anime") } |] }
    let bad = Project.encodeContents { Zones = Map.ofList [ "start", badZone ]; Cue = Fin }
    Assert.True((Project.tryDecodeContents bad).IsError)

[<Fact>]
let ``a cue round-trips through encodeCue and tryDecodeCue, authored and run-state`` () =
    let cues =
        [ Fin
          Exposit("hi", Kind.Dialogue)
          Sequence(Wait 1.0, FDeque.ofList [ Exposit("later", Kind.Thought) ])
          WaitState(2.0, 10.0) ]
    for cue in cues do
        let text = Project.encodeCue cue
        match Project.tryDecodeCue text with
        | Ok reloaded -> Assert.Equal(cue, reloaded)
        | Error message -> Assert.Fail message
    Assert.True((Project.tryDecodeCue "not a cue").IsError)

// ── Environment layers and legacy migration (spec 114) ──

let private layeredZone () : ScenarioZone =
    let p1 = { transformIdentity with Position = Vector3(2.0f, 3.0f, 4.0f); Scale = Vector3(2.0f, 2.0f, 2.0f) }
    let p2 =
        { Position = Vector3(-1.0f, 0.0f, 0.0f)
          Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.5f)
          Scale = Vector3.One }
    let s1 = { standardSettings with Visible = false }
    let s2 = { standardSettings with Collision = false }
    let linked : LayerTemplate =
        { Name = "Linked"; AssetId = "room"; Placement = p1; Settings = s1; Link = Linked; Parts = [||]; PartMotions = Map.empty }
    let editedPart : PropState =
        { Base = { entity "edited wall" with Transform = { transformIdentity with Position = Vector3(5.0f, 0.0f, 0.0f) } }
          AssetId = None
          SubmeshIndex = 0
          SubmeshCount = 1; Surfaces = Surface.emptyAssignments; Paints = Map.empty }
    let editable : LayerTemplate =
        { Name = "Edited"; AssetId = "twin"; Placement = p2; Settings = s2; Link = Editable; Parts = [| editedPart |]; PartMotions = Map.empty }
    { Staging =
        { Layers = [| linked; editable |]
          Wind = Grass.defaultWind
          Light = { Pitch = 31.0f; Yaw = 47.0f; Color = Vector3(1.0f, 0.5f, 0.25f); Ambient = 0.2f }
          Skydome = { Mode = Skydome.Procedural; Zenith = Vector3(0.1f, 0.2f, 0.3f); Horizon = Vector3(0.4f, 0.5f, 0.6f); Panorama = None; Rotation = 0.0f; Brightness = 1.0f }
          Props = [| { Base = entity "crate"; AssetId = Some "crate"; SubmeshIndex = 0; SubmeshCount = 0; Surfaces = { Whole = Some (Surface.staticShaderOnly "Standard"); Slots = [||] }; Paints = Map.empty } |] }
      Actors = [||]
      Waypoints = [||]
      Triggers = [||] }

[<Fact>]
let ``a v2 project round-trips ordered linked and editable layers with placement settings and parts`` () =
    let contents = { Zones = Map.ofList [ "start", layeredZone () ]; Cue = Fin }
    let text = Project.encodeContents contents
    match Project.tryDecodeContents text with
    | Error message -> Assert.Fail message
    | Ok reloaded ->
        Assert.Equal(contents, reloaded)
        let staging = (Map.find "start" reloaded.Zones).Staging
        Assert.Equal(2, staging.Layers.Length)
        Assert.Equal("Linked", staging.Layers.[0].Name)
        Assert.Equal(Linked, staging.Layers.[0].Link)
        Assert.Empty(staging.Layers.[0].Parts)
        Assert.Equal("Edited", staging.Layers.[1].Name)
        Assert.Equal(Editable, staging.Layers.[1].Link)
        Assert.Equal(1, staging.Layers.[1].Parts.Length)
        Assert.Equal("edited wall", staging.Layers.[1].Parts.[0].Base.Name)
        Assert.Equal({ standardSettings with Collision = false }, staging.Layers.[1].Settings)

let private legacyEntityDto (name: string) (x: float32) : Project.EntityDto =
    { Name = name
      Position = { X = x; Y = 0.0f; Z = 0.0f }
      Rotation = { X = 0.0f; Y = 0.0f; Z = 0.0f; W = 1.0f }
      Scale = { X = 1.0f; Y = 1.0f; Z = 1.0f }
      Enabled = true
      Visible = true
      Selectable = true
      Draggable = true }

let private legacyLight : Project.LightDto =
    { Pitch = 30.0f; Yaw = 45.0f; Color = { X = 1.0f; Y = 0.5f; Z = 0.25f }; Ambient = 0.2f }

let private legacySky : Project.SkydomeDto =
    { Enabled = true; Zenith = { X = 0.1f; Y = 0.2f; Z = 0.3f }; Horizon = { X = 0.4f; Y = 0.5f; Z = 0.6f }
      Mode = Some Skydome.Procedural; Panorama = None; Rotation = None; Brightness = None }

[<Fact>]
let ``a version 5 project is rejected by the breaking surface format change`` () =
    let raised =
        try
            dec "[[Version 5] [Scenarios []]]" |> ignore
            false
        with _ -> true
    Assert.True(raised)

let private partSurface (name: string) (submeshIndex: int) (submeshCount: int) (inside: Vector3) : Surface.PartSurface =
    { Name = name
      SubmeshIndex = submeshIndex
      SubmeshCount = submeshCount
      Assignments =
        { Whole = Some { Shader = Some (Surface.StaticShaderReference "SchoolGlass"); Overrides = { Inside = Some inside } }
          Slots = [||] } }

let private withLayerSurfaces (surfaces: Surface.PartSurface array) (contents: ScenarioContents) : ScenarioContents =
    let zone = Map.find "start" contents.Zones
    let layers = zone.Staging.Layers |> Array.map (fun layer -> { layer with Settings = { layer.Settings with PartSurfaces = surfaces } })
    { contents with Zones = contents.Zones.Add("start", { zone with Staging = { zone.Staging with Layers = layers } }) }

[<Fact>]
let ``empty part surfaces encode as an empty array and decode to empty`` () =
    let contents = withLayerSurfaces [||] { Zones = Map.ofList [ "start", layeredZone () ]; Cue = Fin }
    let text = Project.encodeContents contents
    Assert.Contains("[PartSurfaces []]", text)
    match Project.tryDecodeContents text with
    | Error message -> Assert.Fail message
    | Ok reloaded ->
        Assert.Equal(contents, reloaded)
        for layer in (Map.find "start" reloaded.Zones).Staging.Layers do
            Assert.Empty(layer.Settings.PartSurfaces)

[<Fact>]
let ``part surfaces with fade directions round-trip through scenario contents and the project file`` () =
    let surfaces =
        [| partSurface "window01_1" 2 1 (Vector3(0.0f, 0.0f, -1.0f))
           partSurface "door01_1" 0 2 (Vector3(1.0f, 0.0f, 0.0f)) |]
    let contents = withLayerSurfaces surfaces { Zones = Map.ofList [ "start", layeredZone () ]; Cue = Fin }
    let text = Project.encodeContents contents
    Assert.Contains("PartSurfaces", text)
    Assert.Contains("SchoolGlass", text)
    match Project.tryDecodeContents text with
    | Error message -> Assert.Fail message
    | Ok reloaded ->
        Assert.Equal(contents, reloaded)
        let layers = (Map.find "start" reloaded.Zones).Staging.Layers
        Assert.Equal<Surface.PartSurface array>(surfaces, layers.[0].Settings.PartSurfaces)
        Assert.Equal<Surface.PartSurface array>(surfaces, layers.[1].Settings.PartSurfaces)
    let registry = setContents "Intro" (Some contents) (create ())
    let upgraded = enc registry
    Assert.Contains("[Version 14]", upgraded)
    let reloadedRegistry = dec upgraded
    Assert.Equal(Some contents, tryContents "Intro" reloadedRegistry)

[<Fact>]
let ``decoding a scenario with invalid part surface data fails loudly`` () =
    let cases =
        [ "empty name", partSurface "" 0 1 (Vector3.UnitZ)
          "negative index", partSurface "window" -1 1 (Vector3.UnitZ)
          "zero count", partSurface "window" 0 0 (Vector3.UnitZ)
          "zero inside", partSurface "window" 0 1 Vector3.Zero
          "infinite inside", partSurface "window" 0 1 (Vector3(Single.PositiveInfinity, 0.0f, 0.0f)) ]
    for (label, surface) in cases do
        let contents = withLayerSurfaces [| surface |] { Zones = Map.ofList [ "start", layeredZone () ]; Cue = Fin }
        let text = Project.encodeContents contents
        let decoded = Project.tryDecodeContents text
        match decoded with
        | Ok _ -> Assert.Fail(sprintf "expected %s to fail decode" label)
        | Error message -> Assert.Contains("PartSurfaces", message)
    let duplicate = partSurface "window" 0 1 Vector3.UnitZ
    let duplicateContents = withLayerSurfaces [| duplicate; duplicate |] { Zones = Map.ofList [ "start", layeredZone () ]; Cue = Fin }
    let duplicateDecoded = Project.tryDecodeContents (Project.encodeContents duplicateContents)
    match duplicateDecoded with
    | Ok _ -> Assert.Fail "expected duplicate keys to fail decode"
    | Error message -> Assert.Contains("duplicated", message)

// ── Part motion definitions persistence (spec 122 US2) ──

let private withLayerMotions (motions: Map<string, PartMotionDefinition>) (contents: ScenarioContents) : ScenarioContents =
    let zone = Map.find "start" contents.Zones
    let layers = zone.Staging.Layers |> Array.map (fun layer -> { layer with PartMotions = motions })
    { contents with Zones = contents.Zones.Add("start", { zone with Staging = { zone.Staging with Layers = layers } }) }

[<Fact>]
let ``part motion definitions round-trip through scenario contents and the project file`` () =
    let motions =
        Map.ofList
            [ "door", Entity.Slide(Vector3(0.0f, 0.0f, 1.25f))
              "gate", Entity.Swing(Vector3.UnitY, -90.0f) ]
    let contents = withLayerMotions motions { Zones = Map.ofList [ "start", layeredZone () ]; Cue = Fin }
    let text = Project.encodeContents contents
    Assert.Contains("PartMotions", text)
    match Project.tryDecodeContents text with
    | Error message -> Assert.Fail message
    | Ok reloaded ->
        Assert.Equal(contents, reloaded)
        for layer in (Map.find "start" reloaded.Zones).Staging.Layers do
            Assert.Equal<Map<string, PartMotionDefinition>>(motions, layer.PartMotions)
    let registry = setContents "Intro" (Some contents) (create ())
    let upgraded = enc registry
    Assert.Contains("[Version 14]", upgraded)
    let reloadedRegistry = dec upgraded
    Assert.Equal(Some contents, tryContents "Intro" reloadedRegistry)

[<Fact>]
let ``a stored invalid part motion definition fails decode loudly`` () =
    let cases =
        [ "zero slide", Entity.Slide Vector3.Zero, "slide offset must be non-zero"
          "half turn swing", Entity.Swing(Vector3.UnitY, 180.0f), "swing degrees must be between -180 and 180"
          "zero axis swing", Entity.Swing(Vector3.Zero, 90.0f), "swing axis must be non-zero" ]
    for (label, definition, expected) in cases do
        let contents = withLayerMotions (Map.ofList [ "door", definition ]) { Zones = Map.ofList [ "start", layeredZone () ]; Cue = Fin }
        let text = Project.encodeContents contents
        match Project.tryDecodeContents text with
        | Ok _ -> Assert.Fail(sprintf "expected %s to fail decode" label)
        | Error message ->
            Assert.Contains("Layer.PartMotions", message)
            Assert.Contains(expected, message)

// ── Layer streaming mode persistence (spec 118 US4) ──

let private mixedStreamingZone () : ScenarioZone =
    let layers =
        [ for i in 0 .. 16 ->
            let settings =
                match i % 3 with
                | 0 -> { standardSettings with Streaming = Manual true }
                | 1 -> { standardSettings with Streaming = Manual false }
                | _ -> { standardSettings with Streaming = Proximity { LoadDistance = float32 i; UnloadDistance = float32 (i + 2); DwellSeconds = float32 (i % 4) } }
            { Name = sprintf "layer-%d" i
              AssetId = sprintf "asset-%d" i
              Placement = { transformIdentity with Position = Vector3(float32 i, 0.0f, 0.0f) }
              Settings = { settings with Visible = i % 3 <> 0; Collision = i % 5 <> 0 }
              Link = if i % 3 = 0 then Editable else Linked
              Parts = if i % 3 = 0 then [| { Base = entity (sprintf "part-%d" i); AssetId = None; SubmeshIndex = 0; SubmeshCount = 1; Surfaces = Surface.emptyAssignments; Paints = Map.empty } |] else [||]
              PartMotions = Map.empty } ]
        |> Array.ofList
    { Staging = { Layers = layers; Light = Texture.defaultLight; Skydome = Skydome.defaultSettings; Props = [||]; Wind = Grass.defaultWind }
      Actors = [||]
      Waypoints = [||]
      Triggers = [||] }

[<Fact>]
let ``layers mixing manual enabled disabled and proximity round-trip preserving every mode and value exactly once`` () =
    let contents = { Zones = Map.ofList [ "start", mixedStreamingZone () ]; Cue = Fin }
    let text = Project.encodeContents contents
    Assert.Contains("Streaming", text)
    Assert.DoesNotContain("Loaded =", text)
    match Project.tryDecodeContents text with
    | Error message -> Assert.Fail message
    | Ok reloaded ->
        Assert.Equal(contents, reloaded)
        let layers = (Map.find "start" reloaded.Zones).Staging.Layers
        Assert.Equal(17, layers.Length)
        for i in 0 .. 16 do
            let expected =
                match i % 3 with
                | 0 -> Manual true
                | 1 -> Manual false
                | _ -> Proximity { LoadDistance = float32 i; UnloadDistance = float32 (i + 2); DwellSeconds = float32 (i % 4) }
            Assert.Equal(expected, layers.[i].Settings.Streaming)
            Assert.Equal(i % 3 <> 0, layers.[i].Settings.Visible)
            Assert.Equal(i % 5 <> 0, layers.[i].Settings.Collision)
    let registry = setContents "Intro" (Some contents) (create ())
    let reloaded = dec (enc registry)
    Assert.Contains("Streaming", enc registry)
    Assert.Equal(Some contents, tryContents "Intro" reloaded)

[<Fact>]
let ``decoding a scenario with invalid proximity values fails loudly`` () =
    let invalid : ScenarioContents =
        let layer : LayerTemplate =
            { Name = "bad"
              AssetId = "asset"
              Placement = transformIdentity
              Settings = { standardSettings with Streaming = Proximity { LoadDistance = 10.0f; UnloadDistance = 5.0f; DwellSeconds = 1.0f } }
              Link = Linked
              Parts = [||]
              PartMotions = Map.empty }
        { Zones = Map.ofList [ "start", { Staging = { ZoneTemplate.empty with Layers = [| layer |] }; Actors = [||]; Waypoints = [||]; Triggers = [||] } ]
          Cue = Fin }
    let text = Project.encodeContents invalid
    match Project.tryDecodeContents text with
    | Ok _ -> Assert.Fail "invalid proximity values must fail decode"
    | Error message -> Assert.Contains("proximity", message)

// ── Trigger event cues persistence (spec 121 US2) ──

[<Fact>]
let ``trigger event cues round-trip through scenario contents including all-empty`` () =
    let zoneWith (eventCues: TriggerCues) : ScenarioZone =
        { authoredZone () with
            Triggers =
                [| { Base = TestSupport.entity "area"
                     Radius = 1.0f
                     Height = 2.0f
                     Prompt = ""
                     Cues = eventCues } |] }
    let distinct = { Enter = Wait 1.0; Exit = Print "exit"; Interact = Exposit("look", Kind.Dialogue) }
    for cues in [ distinct; noTriggerCues ] do
        let contents = { Zones = Map.ofList [ "start", zoneWith cues ]; Cue = Fin }
        let text = Project.encodeContents contents
        Assert.DoesNotContain("Triggered", text)
        Assert.Contains("Cues", text)
        match Project.tryDecodeContents text with
        | Error message -> Assert.Fail message
        | Ok reloaded ->
            let restored = (Map.find "start" reloaded.Zones).Triggers.[0].Cues
            Assert.Equal(describe cues.Enter, describe restored.Enter)
            Assert.Equal(describe cues.Exit, describe restored.Exit)
            Assert.Equal(describe cues.Interact, describe restored.Interact)

// ── Part motion cues persistence (spec 122 US4) ──

[<Fact>]
let ``part motion cues round-trip through cue text and scenario contents`` () =
    let openDoor = OpenPart("start", "Midori School", "door01_1.001", 0.5)
    let closeDoor = ClosePart("start", "Midori School", "door01_1.001", 0.5)
    let partOpen = SetPartOpenness("start", "Midori School", "door01_1.001", 0.25, 1.5)
    let hinged = Parallel(OpenPart("start", "Midori School", "door04_door1.001", 0.5), OpenPart("start", "Midori School", "door04_door2.001", 0.5))
    let sequence = Sequence(openDoor, FDeque.ofList [ closeDoor ])
    let cues : Cue list = [ openDoor; closeDoor; partOpen; hinged; sequence ]
    for cue in cues do
        let text = Project.encodeCue cue
        match Project.tryDecodeCue text with
        | Error message -> Assert.Fail message
        | Ok decoded -> Assert.Equal(describe cue, describe decoded)
        Assert.Equal(describe cue, describe (cueRoundTrip cue))
    let contents = { Zones = Map.ofList [ "start", zoneWithCue sequence ]; Cue = hinged }
    let registry = setContents "Intro" (Some contents) (create ())
    let reloaded = dec (enc registry)
    let restored = Option.get (tryContents "Intro" reloaded)
    Assert.Equal(describe hinged, describe restored.Cue)
    Assert.Equal(describe sequence, describe (Map.find "start" restored.Zones).Triggers.[0].Cues.Enter)

[<Fact>]
let ``the shipped Midori manifest carries all 34 definitions and 20 triggers with one operated leaf per sliding pair`` () =
    let manifestPath = Path.Combine(__SOURCE_DIRECTORY__, "..", "project.manifest")
    let registry = dec (File.ReadAllText manifestPath)
    let contents = Option.get (tryContents "Midori School" registry)
    let zone = Map.find "start" contents.Zones
    let layer = zone.Staging.Layers |> Array.find (fun l -> l.Name = "Midori School")
    let slide (x: float32) = Entity.Slide(Vector3(x, 0.0f, 0.0f))
    let swing (degrees: float32) = Entity.Swing(Vector3.UnitY, degrees)
    let expectedMotions : Map<string, PartMotionDefinition> =
        Map.ofList
            [ "door01_1.001", slide 0.92f; "door01_1_1.001", slide 0.92f
              "door01_1_door.001", swing 90.0f
              "door01_2.001", slide -0.92f; "door01_2_1.001", slide -0.92f
              "door01_2_door.001", swing -90.0f
              "door01_door.001", swing 90.0f
              "door01_door1.001", swing 90.0f; "door01_door2.001", swing -90.0f
              "door01_door_4.001", swing 90.0f
              "door02_door1.001", slide -0.92f; "door02_door1_1.001", slide -0.92f; "door02_door1_2.001", slide -0.92f
              "door02_door2.001", slide 0.92f; "door02_door2_1.001", slide 0.92f; "door02_door2_2.001", slide 0.92f
              "door04_door1.001", swing 90.0f; "door04_door2.001", swing -90.0f
              "door1.005", swing -90.0f; "door2.005", swing 90.0f
              "Main entrance left", swing -90.0f
              "Main entrance right", swing 90.0f
              "Rear entrance left", swing 90.0f
              "Rear entrance right", swing -90.0f
              "fence01_gate4_door1.001", swing -90.0f
              "fence01_gate4_door2.001", swing 90.0f
              "fence01_gate4_door1_1.001", swing 90.0f
              "fence01_gate4_door2_1.001", swing -90.0f ]
    Assert.Equal(28, layer.PartMotions.Count)
    Assert.Equal<Map<string, PartMotionDefinition>>(expectedMotions, layer.PartMotions)
    let gym = zone.Staging.Layers |> Array.find (fun l -> l.Name = "Gymnasium")
    let gymMotions =
        Map.ofList
            [ "door02_door1.004", swing -90.0f
              "door02_door2.004", swing 90.0f
              "door02_door1.002", swing -90.0f
              "door02_door2.002", swing 90.0f
              "door01_L_door.003", swing 90.0f
              "door01_L_door.002", swing 90.0f ]
    Assert.Equal<Map<string, PartMotionDefinition>>(gymMotions, gym.PartMotions)
    Assert.Equal(20, zone.Triggers.Length)

    let expectedTriggers : (string * Vector3 * float32 * float32 * string list) list =
        [ "Art room near X -20", Vector3(-20.0f, -0.5f, -3.075f), 1.1604f, 4.5f, [ "door02_door1_2.001" ]
          "Art room near X -24.75", Vector3(-24.75f, -0.5f, -3.075f), 1.1604f, 4.5f, [ "door02_door1_1.001" ]
          "Art room near X -8.25", Vector3(-8.25f, -0.5f, -3.075f), 1.1604f, 4.5f, [ "door02_door1.001" ]
          "Classroom near X 2", Vector3(2.0f, -0.5f, 0.074f), 1.1604f, 4.5f, [ "door01_1.001" ]
          "Classroom near X 9", Vector3(9.0f, -0.5f, 0.074f), 1.1604f, 4.5f, [ "door01_1_1.001" ]
          "Gym", Vector3(-13.175f, -0.5f, -34.0f), 1.7f, 4.5f, [ "door04_door1.001"; "door04_door2.001" ]
          "Infirmary near X -12.5", Vector3(-12.052f, -0.5f, -0.031f), 1.25f, 4.5f, [ "door01_door.001" ]
          "Infirmary near X -20", Vector3(-20.0f, -0.5f, -0.031f), 1.648f, 4.5f, [ "door01_door1.001"; "door01_door2.001" ]
          "Library", Vector3(6.266f, -0.5f, -3.158f), 1.664f, 4.5f, [ "door1.005"; "door2.005" ]
          "Pool clubhouse", Vector3(23.25f, -0.5f, -33.905f), 1.25f, 4.5f, [ "door01_door_4.001" ]
          "Restrooms near X 14.75", Vector3(15.209f, -0.5f, 0.181f), 1.25f, 4.5f, [ "door01_1_door.001" ]
          "Restrooms near X 18.25", Vector3(17.792f, -0.5f, 0.181f), 1.25f, 4.5f, [ "door01_2_door.001" ]
          "Main entrance", Vector3(-8.25f, -0.5f, 8.21f), 1.95f, 4.5f, [ "Main entrance left"; "Main entrance right" ]
          "Rear entrance", Vector3(-3.0f, -0.5f, -11.32f), 1.95f, 4.5f, [ "Rear entrance left"; "Rear entrance right" ]
          "Pool entry gate", Vector3(26.0f, -0.5f, -24.27f), 1.45f, 4.5f, [ "fence01_gate4_door1.001"; "fence01_gate4_door2.001" ]
          "Pool deck gate", Vector3(28.0f, -0.5f, -33.37f), 1.55f, 4.5f, [ "fence01_gate4_door1_1.001"; "fence01_gate4_door2_1.001" ]
          "Gym court", Vector3(-20.925f, -0.5f, -34.0f), 1.7f, 4.5f, [ "door02_door1.004"; "door02_door2.004" ]
          "Gym storeroom", Vector3(-20.925f, -0.5f, -28.0f), 1.7f, 4.5f, [ "door02_door1.002"; "door02_door2.002" ]
          "Gym changing room 1", Vector3(-17.735f, -0.5f, -41.5f), 1.25f, 4.5f, [ "door01_L_door.003" ]
          "Gym changing room 2", Vector3(-17.735f, -0.5f, -45.5f), 1.25f, 4.5f, [ "door01_L_door.002" ] ]
    let triggers = zone.Triggers |> Array.map (fun t -> t.Base.Name, t) |> Map.ofArray
    let expectedLayer part = if Map.containsKey part gymMotions then "Gymnasium" else "Midori School"
    let cueTargets (isClose: bool) (cue: Cue) : string list =
        let leafOf (op: Cue) =
            match op with
            | OpenPart (place, layerName, part, duration) when not isClose && place = "start" && layerName = expectedLayer part && duration = 0.5 -> part
            | ClosePart (place, layerName, part, duration) when isClose && place = "start" && layerName = expectedLayer part && duration = 0.5 -> part
            | other -> failwithf "unexpected %s cue %A" (if isClose then "close" else "open") other
        match cue with
        | Parallel (left, right) -> [ leafOf left; leafOf right ]
        | leaf -> [ leafOf leaf ]
    for (name, position, radius, height, leaves) in expectedTriggers do
        let trigger = Map.find name triggers
        assertNear 0.0001f position.X trigger.Base.Transform.Position.X
        assertNear 0.0001f position.Y trigger.Base.Transform.Position.Y
        assertNear 0.0001f position.Z trigger.Base.Transform.Position.Z
        assertNear 0.0001f radius trigger.Radius
        assertNear 0.0001f height trigger.Height
        Assert.Equal("", trigger.Prompt)
        Assert.Equal(Fin, trigger.Cues.Interact)
        Assert.True(trigger.Base.Enabled)
        Assert.Equal<string list>(List.sort leaves, List.sort (cueTargets false trigger.Cues.Enter))
        Assert.Equal<string list>(List.sort leaves, List.sort (cueTargets true trigger.Cues.Exit))

    // Only genuinely hinged double doors use Parallel; sliding bypass pairs operate one leaf.
    let parallelTriggers =
        [ for trigger in zone.Triggers do
            match trigger.Cues.Enter with
            | Parallel _ -> trigger.Base.Name
            | _ -> () ]
    Assert.Equal<string list>([ "Gym"; "Gym court"; "Gym storeroom"; "Infirmary near X -20"; "Library"; "Main entrance"; "Pool deck gate"; "Pool entry gate"; "Rear entrance" ], List.sort parallelTriggers)
    let slidingPairs : (string * string * string) list =
        [ "Art room near X -20", "door02_door1_2.001", "door02_door2_2.001"
          "Art room near X -24.75", "door02_door1_1.001", "door02_door2_1.001"
          "Art room near X -8.25", "door02_door1.001", "door02_door2.001"
          "Classroom near X 2", "door01_1.001", "door01_2.001"
          "Classroom near X 9", "door01_1_1.001", "door01_2_1.001" ]
    for (name, operated, sibling) in slidingPairs do
        let trigger = Map.find name triggers
        Assert.Equal<string list>([ operated ], cueTargets false trigger.Cues.Enter)
        Assert.Equal<string list>([ operated ], cueTargets true trigger.Cues.Exit)
        Assert.True(layer.PartMotions.ContainsKey sibling)
        let text = Project.encodeCue trigger.Cues.Enter + Project.encodeCue trigger.Cues.Exit
        Assert.DoesNotContain(sibling, text)
        match layer.PartMotions.[operated] with
        | Entity.Slide offset -> assertNear 0.0001f 0.92f (abs offset.X)
        | other -> Assert.Fail(sprintf "operated sliding leaf '%s' should slide, got %A" operated other)

[<Fact>]
let ``reference assignments survive two round trips with slot precedence and explicit defaults`` () =
    let slot : Surface.SlotAssignment =
        { MaterialIndex = 3
          Assignment = { Shader = Some (Surface.StaticShaderReference "SchoolGlass"); Overrides = { Inside = Some (Vector3.UnitZ) } } }
    let surface : Surface.PartSurface =
        { Name = "door"
          SubmeshIndex = 0
          SubmeshCount = 2
          Assignments =
            { Whole = Some (Surface.staticShaderOnly "Standard")
              Slots = [| slot |] } }
    let explicitDefault : Surface.PartSurface =
        { Name = "frame"
          SubmeshIndex = 2
          SubmeshCount = 1
          Assignments =
            { Whole = Some (Surface.staticShaderOnly "Standard")
              Slots = [||] } }
    let contents = withLayerSurfaces [| surface; explicitDefault |] { Zones = Map.ofList [ "start", layeredZone () ]; Cue = Fin }
    let text1 = Project.encodeContents contents
    let reloaded1 =
        match Project.tryDecodeContents text1 with
        | Error message -> failwith message
        | Ok value -> value
    let text2 = Project.encodeContents reloaded1
    let reloaded2 =
        match Project.tryDecodeContents text2 with
        | Error message -> failwith message
        | Ok value -> value
    Assert.Equal(contents, reloaded2)
    Assert.Equal(text1, text2)
    let layers = (Map.find "start" reloaded2.Zones).Staging.Layers
    let door = (Surface.findPart layers.[0].Settings.PartSurfaces "door" 0 2).Value
    Assert.Equal(Some (Surface.StaticShaderReference "Standard"), door.Assignments.Whole.Value.Shader)
    Assert.Equal(1, door.Assignments.Slots.Length)
    Assert.Equal(Some (Surface.StaticShaderReference "SchoolGlass"), (Surface.findSlot door.Assignments 3).Value.Assignment.Shader)
    let frame = (Surface.findPart layers.[0].Settings.PartSurfaces "frame" 2 1).Value
    Assert.Equal(Some (Surface.StaticShaderReference "Standard"), frame.Assignments.Whole.Value.Shader)

[<Fact>]
let ``an unknown program base in a definition fails project decode with its definition name`` () =
    let registry = setContents "Intro" (Some { Zones = Map.ofList [ "start", layeredZone () ]; Cue = Fin }) (create ())
    let projectText = (enc registry).Replace("[Base ImportedBase]", "[Base [Fancy ImportedBase]]")
    let failure =
        try
            dec projectText |> ignore
            None
        with ex -> Some ex.Message
    match failure with
    | None -> Assert.Fail "expected an unknown base in a project to fail decode"
    | Some message ->
        Assert.Contains("Fancy", message)
        Assert.Contains("Standard", message)

[<Fact>]
let ``a rejected external reload keeps the file and tracker untouched while an accepted one clears history`` () =
    withTempDir (fun _ ->
        let assets = managerWith [] [] [ "room", roomAsset () ]
        let mutable state = headlessState ()
        let zone = GameplayState.activeZone state
        let settings = { TestSupport.testLayerSettings with Shader = Surface.staticShaderOnly "SchoolGlass" }
        let layer = { Zone.createLayer zone "room" "room" with Settings = settings }
        do Zone.installLayer zone state.Physics assets layer
        let store = Project.createStore ()
        do Project.persist store state.Shaders state.DefaultActorShader state.Scenarios
        let stripped =
            match ShaderLibrary.tryRemove "SchoolGlass" state.Shaders with
            | Ok library -> library
            | Error reason -> failwith reason
        let externalText = Project.encode stripped None (library ())
        do File.WriteAllText(Project.projectPath, externalText)
        let poll () =
            Project.pollExternalWith store 1.0 (fun library defaultActorShader registry -> GameplayState.validateExternalReload library defaultActorShader registry assets state)
        Assert.True((poll ()).IsNone)
        Assert.Equal(externalText, File.ReadAllText Project.projectPath)
        do Project.persistFrame store 0.0 state.Shaders state.DefaultActorShader state.Scenarios
        do Project.persistFrame store 0.0 state.Shaders state.DefaultActorShader state.Scenarios
        Assert.Equal(externalText, File.ReadAllText Project.projectPath)
        Assert.True((poll ()).IsNone)
        let acceptedText = Project.encode state.Shaders state.DefaultActorShader (library ())
        do File.WriteAllText(Project.projectPath, acceptedText)
        state.Editor <-
            { state.Editor with
                Undo = Command.UndoStack.push state.Editor.Undo (Command.SetShaderLibrary (state.Shaders, state.Shaders))
                ShaderEdit = Some { Name = "SchoolGlass"; Committed = Vector3.UnitZ; History = 1, 0; Inside = Vector3.UnitX }
                SurfaceEdit = Some ({ Owner = partRef 1u 0u 0u; LayerId = 1u; PartEpoch = 1u; Scope = None; NodePath = []; Committed = Vector3.UnitZ; History = 1, 0; Inside = Vector3.UnitX } : EditorState.SurfaceEdit) }
        match poll () with
        | None -> Assert.Fail "expected the valid external reload to be accepted"
        | Some snapshot ->
            GameplayState.acceptExternalReload snapshot.Shaders snapshot.DefaultActorShader snapshot.Scenarios &state
            Assert.Empty state.Editor.Undo.Applied
            Assert.True state.Editor.ShaderEdit.IsNone
            Assert.True state.Editor.SurfaceEdit.IsNone
            Assert.Equal(acceptedText, Project.encode state.Shaders state.DefaultActorShader state.Scenarios)
            Assert.Equal(acceptedText, File.ReadAllText Project.projectPath))

[<Fact>]
let ``external reload validates fade eligibility for resident live and registered targets`` () =
    let assets = managerWith [] [] [ "room", roomAsset () ]
    let liveState = headlessState ()
    let zone = GameplayState.activeZone liveState
    let layer = { Zone.createLayer zone "room" "room" with Settings = standardSettings }
    do Zone.installLayer zone liveState.Physics assets layer
    let incoming =
        liveState.Shaders
        |> ShaderLibrary.definitions
        |> List.map (fun definition -> if definition.Name = "Standard" then { definition with Program = TestSupport.windowProgram Vector3.UnitZ } else definition)
        |> ShaderLibrary.ofList
        |> function Ok library -> library | Error reason -> failwith reason
    match GameplayState.validateExternalReload incoming None (create ()) assets liveState with
    | Error reason -> Assert.Contains("blended glass", reason)
    | Ok () -> Assert.Fail "expected an external fade on an opaque live layer to be rejected"

    // A registered scenario's resident target is validated even when its placement is not live.
    let template : LayerTemplate =
        { Name = "room"; AssetId = "room"; Placement = transformIdentity; Settings = standardSettings
          Link = Linked; Parts = [||]; PartMotions = Map.empty }
    let registeredZone : ScenarioZone =
        { Staging = { ZoneTemplate.empty with Layers = [| template |] }
          Actors = [||]; Waypoints = [||]; Triggers = [||] }
    let contents : ScenarioContents = { Zones = Map.ofList [ "start", registeredZone ]; Cue = Fin }
    let registry = setContents "Saved" (Some contents) (create ())
    let savedState = headlessState ()
    match GameplayState.validateExternalReload incoming None registry assets savedState with
    | Error reason -> Assert.Contains("blended glass", reason)
    | Ok () -> Assert.Fail "expected an external fade on a resident registered opaque layer to be rejected"

    // A scenario assignment change to a fading definition is validated even when the library is unchanged.
    let fadeTemplate = { template with Settings = { standardSettings with Shader = Surface.staticShaderOnly "SchoolGlass" } }
    let fadeZone = { registeredZone with Staging = { registeredZone.Staging with Layers = [| fadeTemplate |] } }
    let fadeContents : ScenarioContents = { Zones = Map.ofList [ "start", fadeZone ]; Cue = Fin }
    let fadeRegistry = setContents "Saved" (Some fadeContents) (create ())
    match GameplayState.validateExternalReload savedState.Shaders None fadeRegistry assets savedState with
    | Error reason -> Assert.Contains("blended glass", reason)
    | Ok () -> Assert.Fail "expected an incoming scenario fade on an opaque resident layer to be rejected"

[<Fact>]
let ``a pending write retry does not overwrite a rejected external edit`` () =
    withTempDir (fun _ ->
        let assets = managerWith [] [] [ "room", roomAsset () ]
        let state = headlessState ()
        let zone = GameplayState.activeZone state
        let layer = { Zone.createLayer zone "room" "room" with Settings = { TestSupport.testLayerSettings with Shader = Surface.staticShaderOnly "SchoolGlass" } }
        do Zone.installLayer zone state.Physics assets layer
        let store = Project.createStore ()
        let baseline = library ()
        do Project.persist store state.Shaders state.DefaultActorShader baseline
        let pending = add "Pending" baseline
        do File.Delete Project.projectPath
        do Directory.CreateDirectory Project.projectPath |> ignore
        do Project.persistFrame store 1.0 state.Shaders state.DefaultActorShader pending
        Assert.True store.WriteFailed
        do Directory.Delete(Project.projectPath, true)
        let stripped =
            match ShaderLibrary.tryRemove "SchoolGlass" state.Shaders with
            | Ok library -> library
            | Error reason -> failwith reason
        let externalText = Project.encode stripped None baseline
        do File.WriteAllText(Project.projectPath, externalText)
        // Even before the poll runs, a passive retry notices the external content and does not overwrite it.
        do Project.persistFrame store 1.0 state.Shaders state.DefaultActorShader pending
        Assert.True store.RetryBlocked
        Assert.Equal(externalText, File.ReadAllText Project.projectPath)
        let rejected = Project.pollExternalWith store 1.0 (fun library defaultActorShader registry -> GameplayState.validateExternalReload library defaultActorShader registry assets state)
        Assert.True rejected.IsNone
        // The outstanding retry still leaves the rejected external file untouched.
        do Project.persistFrame store 1.0 state.Shaders state.DefaultActorShader pending
        Assert.Equal(externalText, File.ReadAllText Project.projectPath)
        // A later deliberate author edit is still written.
        let later = add "Later" pending
        do Project.persistFrame store 1.0 state.Shaders state.DefaultActorShader later
        Assert.Equal(Project.encode state.Shaders state.DefaultActorShader later, File.ReadAllText Project.projectPath))

[<Fact>]
let ``an assignment for a missing part remains authored and round-trips`` () =
    let missing : Surface.PartSurface =
        { Name = "future_part"
          SubmeshIndex = 12
          SubmeshCount = 2
          Assignments =
            { Whole = Some (Surface.staticShaderOnly "Standard")
              Slots = [||] } }
    let contents = withLayerSurfaces [| missing |] { Zones = Map.ofList [ "start", layeredZone () ]; Cue = Fin }
    let decoded = Project.tryDecodeContents (Project.encodeContents contents)
    match decoded with
    | Error message -> Assert.Fail message
    | Ok reloaded ->
        let layers = (Map.find "start" reloaded.Zones).Staging.Layers
        Assert.Equal<Surface.PartSurface array>([| missing |], layers.[0].Settings.PartSurfaces)

// ── format 14 default actor shader and references (spec 125/132) ──

let private decodeFailure (text: string) : string =
    let mutable message = None
    try Project.decode text |> ignore with ex -> message <- Some ex.Message
    match message with
    | Some value -> value
    | None -> failwith "expected project decode to fail"

[<Fact>]
let ``default actor shader round-trips through encode and decode`` () =
    let text = Project.encode testLibrary (Some (Surface.ActorShaderReference "Anime")) (create ())
    let reloaded = Project.decode text
    Assert.Equal(Some (Surface.ActorShaderReference "Anime"), reloaded.DefaultActorShader)
    let unset = Project.encode testLibrary None (create ())
    Assert.Equal(None, (Project.decode unset).DefaultActorShader)

[<Fact>]
let ``unsupported versions and invalid default or saved actor references are rejected whole`` () =
    let old : Project.Project =
        { Version = 7
          Textures = None
          Shaders = [||]
          DefaultActorShader = None
          Scenarios = [||] }
    let oldFailure = decodeFailure (PrettyPrinter.prettyPrintValue old PrettyPrinter.defaultPrinter)
    Assert.Contains("unsupported version 7", oldFailure)
    Assert.Contains("expected 14", oldFailure)
    let missingDefault = decodeFailure (Project.encode testLibrary (Some (Surface.ActorShaderReference "Missing")) (create ()))
    Assert.Contains("default actor shader", missingDefault)
    let incompatibleDefault = decodeFailure (Project.encode testLibrary (Some (Surface.ActorShaderReference "Standard")) (create ()))
    Assert.Contains("default actor shader", incompatibleDefault)
    let badActor shader =
        let zone = { authoredZone () with Actors = [| { Base = entity "npc"; AssetId = "aiko"; ShowCollider = false; Physics = dynamicPhysics; Shader = shader } |] }
        let contents = { Zones = Map.ofList [ "start", zone ]; Cue = Fin }
        let registry = setContents "Intro" (Some contents) (create ())
        decodeFailure (Project.encode testLibrary None registry)
    Assert.Contains("no shader definition selected", badActor None)
    Assert.Contains("unknown shader definition", badActor (Some (Surface.ActorShaderReference "Missing")))
    Assert.Contains("not compatible with actors", badActor (Some (Surface.ActorShaderReference "Standard")))
    Assert.Contains("not compatible with actors", badActor (Some (Surface.ActorShaderReference "SchoolGlassCel")))

[<Fact>]
let ``scenario fragments preserve actor shader references structurally`` () =
    let actorState = { Base = entity "npc"; AssetId = "aiko"; ShowCollider = false; Physics = dynamicPhysics; Shader = Some (Surface.ActorShaderReference "Anime") }
    let zone = { authoredZone () with Actors = [| actorState |] }
    let contents : ScenarioContents = { Zones = Map.ofList [ "start", zone ]; Cue = Fin }
    let text = Project.encodeContents contents
    Assert.Contains("Shader", text)
    match Project.tryDecodeContents text with
    | Error message -> Assert.Fail message
    | Ok reloaded ->
        Assert.Equal(Some (Surface.ActorShaderReference "Anime"), (Map.find "start" reloaded.Zones).Actors.[0].Shader)
    let unassignedZone = { authoredZone () with Actors = [| { actorState with Shader = None } |] }
    let unassignedText = Project.encodeContents { Zones = Map.ofList [ "start", unassignedZone ]; Cue = Fin }
    match Project.tryDecodeContents unassignedText with
    | Error message -> Assert.Fail message
    | Ok reloaded -> Assert.Equal(None, (Map.find "start" reloaded.Zones).Actors.[0].Shader)

[<Fact>]
let ``store snapshot includes the default and startup transfer survives idle frames`` () =
    withTempDir (fun _ ->
        let registry = library ()
        let defaultActor = Some (Surface.ActorShaderReference "Anime")
        let store = Project.createStore ()
        do Project.persist store testLibrary defaultActor registry
        let written = File.GetLastWriteTimeUtc "project.manifest"
        do Project.persist store testLibrary defaultActor registry
        Assert.Equal(written, File.GetLastWriteTimeUtc "project.manifest")
        Assert.Equal(defaultActor, (Project.load store).DefaultActorShader)
        let changed = Project.createStore ()
        do Project.persist changed testLibrary None registry
        Assert.DoesNotContain("DefaultActorShader", File.ReadAllText "project.manifest")
        do Project.persist changed testLibrary defaultActor registry
        Assert.Contains("Anime", File.ReadAllText "project.manifest")
        Assert.Equal(defaultActor, (Project.load changed).DefaultActorShader)

        // Startup: the loaded snapshot is transferred through ScreenManager's helper, and four idle
        // persistence frames must not drop the saved default from state or from the file.
        do Project.saveTo "startup.manifest" testLibrary defaultActor registry
        let loaded = Project.loadFrom "startup.manifest"
        let mutable state = headlessState ()
        ScreenManager.applyLoadedProject loaded &state
        Assert.Equal(defaultActor, state.DefaultActorShader)
        Assert.True(obj.ReferenceEquals(loaded.Shaders, state.Shaders))
        let before = File.ReadAllText "startup.manifest"
        let idleStore = Project.createStore ()
        for _ in 1 .. 4 do
            do Project.persistFrame idleStore 0.0 state.Shaders state.DefaultActorShader state.Scenarios
        Assert.Equal(defaultActor, state.DefaultActorShader)
        Assert.Equal(before, File.ReadAllText "startup.manifest"))

[<Fact>]
let ``four idle frames after a texture edit add no manifest writes or history`` () =
    withTempDir (fun _ ->
        let library =
            match TextureLibrary.tryCreate "Meadow" "textures/checker.png" None None None None TextureLibrary.empty with
            | Ok value -> value
            | Error reason -> failwith reason
        let mutable state = headlessState ()
        state.Textures <- library
        let projectStore = Project.createStore ()
        do Project.persistFrameWith projectStore 0.0 state.Textures state.Shaders state.DefaultActorShader state.Scenarios
        let text = File.ReadAllText Project.projectPath
        let depth = state.Editor.Undo.Applied.Length
        for _ in 1 .. 4 do
            do Project.persistFrameWith projectStore 0.0 state.Textures state.Shaders state.DefaultActorShader state.Scenarios
        Assert.Equal(text, File.ReadAllText Project.projectPath)
        Assert.Equal(depth, state.Editor.Undo.Applied.Length))

// ── external texture manifest reload (spec 126 FR-011, FR-015) ──

let private textureLibraryOf (resources: (string * string) list) : TextureLibrary.TextureLibrary =
    resources
    |> List.fold (fun library (name, path) ->
        match TextureLibrary.tryCreate name path None None None None library with
        | Ok value -> value
        | Error reason -> failwith reason) TextureLibrary.empty

let private texturedShaders () : ShaderLibrary.ShaderLibrary =
    let ground : Surface.Ground =
        TestSupport.layeredSurface
            (Surface.ProjectBase { Resource = "Meadow"; TileMetres = 1.0f })
            Map.empty
            [||]
            None
            None
    let program = TestSupport.standardProgram ground
    match ShaderLibrary.tryCreate "Textured" program testLibrary with
    | Ok value -> value
    | Error reason -> failwith reason

let private seedProjectTextureHandles (store: ProjectTextures.Store) : unit =
    let interpretations = [ Display; Normal; Numeric ]
    let mutable next = 1
    for path in ProjectTextures.imagePaths store do
        let source = store.Images.[path]
        for interpretation in interpretations do
            let key = struct (path, interpretation)
            let residentKey : ResidentKey = { Path = path; Revision = source.Revision; Interpretation = interpretation }
            let handle = nativeint next
            next <- next + 1
            let texture : Texture.Texture =
                { Device = IntPtr.Zero
                  Handle = handle
                  Sampler = nativeint next
                  Format = Rgba8Linear
                  Bytes = 4L }
            next <- next + 1
            store.Handles.[key] <- { Texture = texture; Key = residentKey; Role = MaterialRole.Albedo }

let private textureProjectFixture (dir: string) : Assets.AssetManager * ProjectTextures.Store =
    copyProjectTextureFixtures dir
    do Texture.initNative ()
    let assets = { managerWith [] [] [ "room", roomAsset () ] with Root = dir }
    let store = ProjectTextures.openProject assets TextureLibrary.empty
    seedProjectTextureHandles store
    assets, store

let private pollTextureReload
    (assets: Assets.AssetManager)
    (state: GameplayState.GameplayState)
    (textures: TextureLibrary.TextureLibrary)
    (library: ShaderLibrary.ShaderLibrary)
    (defaultActorShader: Surface.ActorShaderReference option)
    (registry: Registry)
    : Result<unit, string> =
    GameplayState.validateExternalReloadWith textures library defaultActorShader registry assets state

[<Fact>]
let ``an external texture manifest candidate is accepted and installed`` () =
    withTempDir (fun dir ->
        let assets, store = textureProjectFixture dir
        let textures = textureLibraryOf [ "Meadow", "textures/checker.png" ]
        let shaders = texturedShaders ()
        let projectStore = Project.createStore ()
        let mutable state = headlessState ()
        state.TextureStore <- store
        do Project.persistWith projectStore TextureLibrary.empty state.Shaders state.DefaultActorShader state.Scenarios
        let candidateText = Project.encodeWith textures shaders None (create ())
        do File.WriteAllText(Project.projectPath, candidateText)
        let poll () =
            Project.pollExternalWithTextures projectStore 1.0 (fun textures library defaultActorShader registry -> pollTextureReload assets state textures library defaultActorShader registry)
        match poll () with
        | None -> Assert.Fail "expected a valid external texture manifest candidate to be accepted"
        | Some snapshot ->
            GameplayState.acceptExternalReloadWith assets snapshot.Textures snapshot.Shaders snapshot.DefaultActorShader snapshot.Scenarios &state
            Assert.Equal<TextureLibrary.TextureLibrary>(textures, state.Textures)
            Assert.True((ShaderLibrary.tryFind "Textured" state.Shaders).IsSome)
            match ProjectTextures.status "Meadow" store with
            | Some (ProjectTextures.Ready binding) -> Assert.Equal(5, binding.Bindings.Length)
            | other -> Assert.Fail(sprintf "expected a Ready texture binding, got %A" other)
            Assert.Equal(candidateText, File.ReadAllText Project.projectPath))

[<Fact>]
let ``rejected external texture manifests preserve state bindings history and file bytes`` () =
    withTempDir (fun dir ->
        let assets, store = textureProjectFixture dir
        let acceptedTextures = textureLibraryOf [ "Meadow", "textures/checker.png" ]
        let acceptedShaders = texturedShaders ()
        let projectStore = Project.createStore ()
        let mutable state = headlessState ()
        state.TextureStore <- store
        state.Textures <- acceptedTextures
        state.Shaders <- acceptedShaders
        state.Zones.[GameplayState.startZone].Library <- acceptedShaders
        ignore (ProjectTextures.reconcile assets store acceptedTextures)
        do Project.persistWith projectStore acceptedTextures acceptedShaders None state.Scenarios
        state.Editor <- { state.Editor with Undo = Command.UndoStack.push state.Editor.Undo (Command.SetShaderLibrary (state.Shaders, state.Shaders)) }
        let bindingsBefore = ProjectTextures.bindingView store
        let statusesBefore = store.Statuses
        let historyBefore = state.Editor.Undo.Applied.Length
        let poll () =
            Project.pollExternalWithTextures projectStore 1.0 (fun textures library defaultActorShader registry -> pollTextureReload assets state textures library defaultActorShader registry)
        let validText = Project.encodeWith acceptedTextures acceptedShaders None (create ())
        let candidates =
            [ "missing", Project.encodeWith (textureLibraryOf [ "Meadow", "textures/checker.png"; "Broken", "textures/missing.png" ]) acceptedShaders None (create ())
              "corrupt", Project.encodeWith (textureLibraryOf [ "Meadow", "textures/checker.png"; "Broken", "textures/corrupt.png" ]) acceptedShaders None (create ())
              "out-of-directory", validText.Replace("textures/checker.png", "actors/outside.png") ]
        for (label, text) in candidates do
            do File.WriteAllText(Project.projectPath, text)
            Assert.True((poll ()).IsNone, sprintf "expected the %s external texture manifest to be rejected" label)
            Assert.Equal(text, File.ReadAllText Project.projectPath)
            Assert.Equal<TextureLibrary.TextureLibrary>(acceptedTextures, state.Textures)
            Assert.Equal(historyBefore, state.Editor.Undo.Applied.Length)
            Assert.True(obj.ReferenceEquals(bindingsBefore, ProjectTextures.bindingView store))
            Assert.True(obj.ReferenceEquals(statusesBefore, store.Statuses))
            Assert.True((ProjectTextures.status "Meadow" store).IsSome)
            Assert.True((ProjectTextures.status "Broken" store).IsNone))

[<Fact>]
let ``a local texture edit persisted before the poll wins the external reload race`` () =
    withTempDir (fun dir ->
        let assets, store = textureProjectFixture dir
        let projectStore = Project.createStore ()
        let mutable state = headlessState ()
        state.TextureStore <- store
        do Project.persistWith projectStore TextureLibrary.empty state.Shaders state.DefaultActorShader state.Scenarios
        let externalTextures = textureLibraryOf [ "Meadow", "textures/checker.png" ]
        let externalText = Project.encodeWith externalTextures (texturedShaders ()) None (create ())
        do File.WriteAllText(Project.projectPath, externalText)
        let localTextures = textureLibraryOf [ "Local", "textures/replacement.png" ]
        ignore (ProjectTextures.reconcile assets store localTextures)
        state.Textures <- localTextures
        let localText = Project.encodeWith localTextures state.Shaders state.DefaultActorShader state.Scenarios
        do Project.persistWith projectStore localTextures state.Shaders state.DefaultActorShader state.Scenarios
        let poll () =
            Project.pollExternalWithTextures projectStore 1.0 (fun textures library defaultActorShader registry -> pollTextureReload assets state textures library defaultActorShader registry)
        Assert.True((poll ()).IsNone)
        Assert.Equal(localText, File.ReadAllText Project.projectPath)
        Assert.Equal<TextureLibrary.TextureLibrary>(localTextures, state.Textures)
        Assert.True((ProjectTextures.status "Local" store).IsSome)
        Assert.True((ProjectTextures.status "Meadow" store).IsNone))

// ── format 11 declarations, bindings, retained roles and validation (spec 128) ──

let private spec128Fixture
    (roles: SplatMap.ChannelRoles)
    (weights: byte array) =
    let grass : Surface.LayeredTexture = { Resource = "grass"; TileMetres = 1.0f }
    let surface =
        TestSupport.layeredSurface
            Surface.ImportedBase
            (Map.ofList [ SplatMap.Red, grass ])
            [| TestSupport.declaration SplatMap.Red "Dirt" SplatMap.Blend;
               TestSupport.declaration SplatMap.Blue "Polish" SplatMap.Independent |]
            (Some (SplatMap.PaintedValue (TestSupport.primarySource SplatMap.Blue, Surface.OriginalMaterial, 0.2f)))
            (Some (SplatMap.ConstantValue 0.5f))
    let library = TestSupport.addLayeredDefinition "Layered" (TestSupport.standardProgram surface) testLibrary
    let textures =
        match TextureLibrary.tryCreate "grass" "textures/grass.png" None None None None TextureLibrary.empty with
        | Ok value -> value
        | Error reason -> failwith reason
    let map = TestSupport.mapWith 1 1 weights roles
    let propState : PropState =
        { Base = entity "painted"
          AssetId = Some "crate"
          SubmeshIndex = 0
          SubmeshCount = 1
          Surfaces = { Whole = Some (Surface.staticShaderOnly "Layered"); Slots = [||] }
          Paints = TestSupport.paintSetOf (Some (SplatMap.Painted map)) }
    let zone : ScenarioZone =
        { Staging = { ZoneTemplate.empty with Props = [| propState |] }
          Actors = [||]; Waypoints = [||]; Triggers = [||] }
    let contents : ScenarioContents = { Zones = Map.ofList [ "start", zone ]; Cue = Fin }
    let registry = setContents "Intro" (Some contents) (create ())
    textures, library, map, surface, Project.encodeWith textures library None registry

[<Fact>]
let ``format 14 round-trips layered declarations bindings and paint reference roles`` () =
    let roles = TestSupport.rolesOf SplatMap.Blend SplatMap.Independent SplatMap.Blend SplatMap.Independent
    let weights = [| 10uy; 20uy; 30uy; 40uy |]
    let textures, _, map, surface, text = spec128Fixture roles weights
    Assert.Contains("[Version 14]", text)
    Assert.Contains("Channels", text)
    Assert.Contains("Roughness", text)
    Assert.Contains("Metallic", text)
    Assert.Contains("Roles", text)
    Assert.Contains("Independent", text)
    let loader (_: SplatMap.Reference) = Ok map.Weights
    let snapshot = Project.decodeWithLoader loader text
    match ShaderLibrary.tryFind "Layered" snapshot.Shaders with
    | None -> Assert.Fail "layered definition missing after decode"
    | Some definition ->
        match definition.Program with
        | Surface.Static (Surface.Standard decoded) ->
            Assert.Equal<Surface.Ground>(surface, decoded)
            Assert.Equal(2, [| decoded.Channels.Red; decoded.Channels.Green; decoded.Channels.Blue; decoded.Channels.Alpha |] |> Array.filter (fun channel -> channel <> Surface.Unused) |> Array.length)
            Assert.Equal(Some (SplatMap.PaintedValue (TestSupport.primarySource SplatMap.Blue, Surface.OriginalMaterial, 0.2f)), decoded.Roughness)
            Assert.Equal(Some (SplatMap.ConstantValue 0.5f), decoded.Metallic)
        | _ -> Assert.Fail "expected a Standard program"
    let contents = (ScenarioRegistry.tryContents "Intro" snapshot.Scenarios).Value
    let prop = (Map.find "start" contents.Zones).Staging.Props.[0]
    match TestSupport.paintOf prop.Paints with
    | Some (SplatMap.Painted decoded) ->
        Assert.Equal(roles, decoded.Roles)
        Assert.Equal<byte array>(weights, decoded.Weights)
    | _ -> Assert.Fail "expected the painted map with retained roles"
    Assert.Equal(Ok (), ShaderLibrary.validateTextureReferences textures snapshot.Shaders)

[<Fact>]
let ``raw program validation rejects unknown duplicate and malformed channel fields`` () =
    let roles = SplatMap.allBlendRoles
    let _, _, _, _, text = spec128Fixture roles [| 10uy; 20uy; 30uy; 40uy |]
    let declarationBlue = "[Blue [Independent Polish]]"
    let cases =
        [ "duplicate ground field",
          text.Replace("[Channels", "[Metallic [Some [Constant 0.5]]] [Channels");
          "unknown ground field",
          text.Replace("[Channels", "[Gloss [Some 0.5]] [Channels");
          "fifth channel field",
          text.Replace("[Alpha Unused]", "[Alpha Unused] [Purple Unused]");
          "duplicate channel field",
          text.Replace("[Green Unused]", "[Green Unused] [Green Unused]");
          "unknown channel identity",
          text.Replace("[Green Unused]", "[Purple Unused]");
          "unknown channel definition",
          text.Replace(declarationBlue, "[Blue [Weird Polish]]");
          "malformed channel declaration",
          text.Replace(declarationBlue, "[Blue [Independent Polish Extra]]") ]
    for (label, candidate) in cases do
        let message = decodeFailure candidate
        Assert.True(message.IndexOf("Standard", StringComparison.OrdinalIgnoreCase) >= 0, sprintf "%s: expected a Standard ground error, got %s" label message)
    // The baseline text itself decodes (with the injected loader) to prove only the edits fail.
    let _, _, map, _, baseline = spec128Fixture roles [| 10uy; 20uy; 30uy; 40uy |]
    ignore (Project.decodeWithLoader (fun (_: SplatMap.Reference) -> Ok map.Weights) baseline)

[<Fact>]
let ``paint reference roles are required and invalid role budgets load as retained damage`` () =
    let roles = SplatMap.allBlendRoles
    let _, _, validMap, _, text = spec128Fixture roles [| 10uy; 20uy; 30uy; 40uy |]
    // Missing Roles on a paint reference fails typed decode.
    let removeField (field: string) (source: string) : string =
        let start = source.IndexOf("[" + field, StringComparison.Ordinal)
        if start < 0 then source else
        let mutable depth = 0
        let mutable i = start
        let mutable finish = start
        let mutable scanning = true
        while scanning && i < source.Length do
            match source.[i] with
            | '[' -> depth <- depth + 1
            | ']' ->
                depth <- depth - 1
                if depth = 0 then
                    finish <- i
                    scanning <- false
            | _ -> ()
            i <- i + 1
        source.Remove(start, finish - start + 1)
    let noRoles = removeField "Roles" text
    Assert.NotEqual(text, noRoles)
    let message = decodeFailure noRoles
    Assert.Contains("Roles", message)
    // A payload whose bytes exceed the Blend budget is retained as damaged, never rescaled.
    let _, _, overMap, _, overText = spec128Fixture roles [| 200uy; 200uy; 0uy; 0uy |]
    let snapshot = Project.decodeWithLoader (fun (_: SplatMap.Reference) -> Ok overMap.Weights) overText
    let contents = (ScenarioRegistry.tryContents "Intro" snapshot.Scenarios).Value
    let prop = (Map.find "start" contents.Zones).Staging.Props.[0]
    match TestSupport.paintOf prop.Paints with
    | Some (SplatMap.Damaged (reference, reason)) ->
        Assert.Contains("Blend", reason)
        Assert.Equal(roles, reference.Roles)
    | _ -> Assert.Fail "an over-budget payload must be retained as damaged"
    Assert.True(Project.hasDamagedPaint snapshot.Scenarios)
    // The same bytes with an Independent role for the second channel load cleanly.
    let independentRoles = TestSupport.rolesOf SplatMap.Blend SplatMap.Independent SplatMap.Blend SplatMap.Blend
    let _, _, independentMap, _, independentText = spec128Fixture independentRoles [| 200uy; 200uy; 0uy; 0uy |]
    let independentSnapshot = Project.decodeWithLoader (fun (_: SplatMap.Reference) -> Ok independentMap.Weights) independentText
    Assert.False(Project.hasDamagedPaint independentSnapshot.Scenarios)
    // A valid map still round-trips through the loader.
    let validSnapshot = Project.decodeWithLoader (fun (_: SplatMap.Reference) -> Ok validMap.Weights) text
    Assert.False(Project.hasDamagedPaint validSnapshot.Scenarios)

[<Fact>]
let ``format 13 projects are rejected and format 14 is written`` () =
    let roles = SplatMap.allBlendRoles
    let _, _, _, _, text = spec128Fixture roles [| 10uy; 20uy; 30uy; 40uy |]
    let old = text.Replace("[Version 14]", "[Version 13]")
    Assert.NotEqual(text, old)
    let message = decodeFailure old
    Assert.Contains("unsupported version 13", message)
    Assert.Contains("expected 14", message)

[<Fact>]
let ``format 14 round-trips all four shader programs with their settings`` () =
    let firstId = Guid.Parse "0A1B2C3D-4E5F-4A6B-8C7D-9E0F1A2B3C4D"
    let secondId = Guid.Parse "B7F3A0C1-2D4E-4F60-8A91-C2D3E4F50617"
    let extra (id: Guid) (name: string) : SplatMap.ExtraMap =
        { Id = id; Name = name; Channels = { Red = Some "Density"; Green = None; Blue = None; Alpha = Some "Edge" } }
    let ground : Surface.Ground =
        { Base = Surface.ProjectBase { Resource = "meadow"; TileMetres = 2.0f }
          PrimaryName = "Lawn"
          ExtraMaps = [| extra firstId "Height"; extra secondId "Wear" |]
          Channels = TestSupport.channelsOf
                        [| TestSupport.declaration SplatMap.Red "Dirt" SplatMap.Blend
                           TestSupport.declaration SplatMap.Blue "Polish" SplatMap.Independent |]
                        (Map.ofList [ SplatMap.Red, { Resource = "grass"; TileMetres = 1.0f } ])
          Roughness = Some (SplatMap.PaintedValue ({ Map = SplatMap.Extra firstId; Channel = SplatMap.Red }, Surface.OriginalMaterial, 0.2f))
          Metallic = Some (SplatMap.ConstantValue 0.5f) }
    let grassEffect =
        { Grass.defaultEffect with
            Enabled = true
            Density = SplatMap.PaintedValue ({ Map = SplatMap.Primary; Channel = SplatMap.Red }, 0.0f, 400.0f)
            MaxSlopeDegrees = SplatMap.ConstantValue 55.0f
            ColourMode = Grass.Tinted
            Tint = Vector3(0.9f, 0.8f, 0.7f)
            Contrast =
                { Grass.defaultContrast with
                    ClumpContrast = SplatMap.ConstantValue 0.6f
                    Shading = { Grass.defaultShading with SlopeBias = SplatMap.ConstantValue 5.0f; TipLighten = SplatMap.ConstantValue 1.6f } } }
    let library =
        ShaderLibrary.empty
        |> TestSupport.addLayeredDefinition "LawnStandard" (TestSupport.standardProgram ground)
        |> TestSupport.addLayeredDefinition "LawnGrass" (TestSupport.grassProgram ground grassEffect)
        |> TestSupport.addLayeredDefinition "Window" (TestSupport.windowProgram Vector3.UnitX)
        |> TestSupport.addLayeredDefinition "Actor" Surface.defaultActor
    let textures =
        match TextureLibrary.tryCreate "grass" "textures/grass.png" None None None None TextureLibrary.empty with
        | Ok value ->
            match TextureLibrary.tryCreate "meadow" "textures/meadow.png" None None None None value with
            | Ok both -> both
            | Error reason -> failwith reason
        | Error reason -> failwith reason
    let text = Project.encodeWith textures library (Some (Surface.ActorShaderReference "Actor")) (create ())
    Assert.Contains("[Version 14]", text)
    let snapshot = Project.decode text
    let programOf name = (ShaderLibrary.tryFind name snapshot.Shaders).Value.Program
    Assert.Equal(TestSupport.standardProgram ground, programOf "LawnStandard")
    match programOf "LawnGrass" with
    | Surface.Static (Surface.Grass (decodedGround, decodedEffect)) ->
        Assert.Equal<Surface.Ground>(ground, decodedGround)
        Assert.Equal<SplatMap.ExtraMap array>(ground.ExtraMaps, decodedGround.ExtraMaps)
        Assert.Equal(grassEffect, decodedEffect)
    | _ -> Assert.Fail "expected a Grass program"
    Assert.Equal(TestSupport.windowProgram Vector3.UnitX, programOf "Window")
    Assert.Equal(Surface.defaultActor, programOf "Actor")
    Assert.Equal(Some (Surface.ActorShaderReference "Actor"), snapshot.DefaultActorShader)

[<Fact>]
let ``format 14 refuses malformed programs references overrides and bindings naming the owner`` () =
    let encoded = Project.encode testLibrary None (create ())
    // Unknown program tag and an unexpected field in a program record.
    let unknownTag = System.Text.RegularExpressions.Regex.Replace(encoded, @"\[Program\s+\[Standard", "[Program [Fancy Standard")
    let tagMessage = decodeFailure unknownTag
    Assert.Contains("Standard", tagMessage)
    Assert.Contains("Fancy", tagMessage)
    let badField = encoded.Replace("[X 0]", "[X 0] [Inside 1]")
    Assert.NotEqual(encoded, badField)
    let fieldMessage = decodeFailure badField
    Assert.Contains("SchoolGlass", fieldMessage)
    Assert.Contains("Inside", fieldMessage)
    let baseZone = authoredZone ()
    // Wrong-family static and actor references.
    let staticBad =
        { baseZone with
            Staging = { baseZone.Staging with Props = [| { baseZone.Staging.Props.[0] with Surfaces = { Whole = Some (testAssignment "Anime"); Slots = [||] } } |] } }
    let staticRegistry = setContents "Intro" (Some { Zones = Map.ofList [ "start", staticBad ]; Cue = Fin }) (create ())
    let staticMessage = decodeFailure (Project.encode testLibrary None staticRegistry)
    Assert.Contains("Anime", staticMessage)
    Assert.Contains("cannot be assigned to static targets", staticMessage)
    let actorBad = { baseZone with Actors = [| { baseZone.Actors.[0] with Shader = Some (Surface.ActorShaderReference "Standard") } |] }
    let actorRegistry = setContents "Intro" (Some { Zones = Map.ofList [ "start", actorBad ]; Cue = Fin }) (create ())
    let actorMessage = decodeFailure (Project.encode testLibrary None actorRegistry)
    Assert.Contains("Standard", actorMessage)
    Assert.Contains("not compatible with actors", actorMessage)
    // An inside override on a non-Window assignment is refused naming the definition.
    let overrideAssignment : Surface.StaticAssignment =
        { Shader = Some (Surface.StaticShaderReference "Standard"); Overrides = { Inside = Some Vector3.UnitZ } }
    let overrideBad =
        { baseZone with
            Staging = { baseZone.Staging with Props = [| { baseZone.Staging.Props.[0] with Surfaces = { Whole = Some overrideAssignment; Slots = [||] } } |] } }
    let overrideRegistry = setContents "Intro" (Some { Zones = Map.ofList [ "start", overrideBad ]; Cue = Fin }) (create ())
    let overrideMessage = decodeFailure (Project.encode testLibrary None overrideRegistry)
    Assert.Contains("Standard", overrideMessage)
    Assert.Contains("inside override requires a Window definition", overrideMessage)
    // A painted binding on an Unused channel and out-of-range numbers are refused naming the definition.
    let unusedGround =
        TestSupport.noTextureLayered
            [| TestSupport.declaration SplatMap.Blue "Polish" SplatMap.Independent |]
            (Some (SplatMap.PaintedValue (TestSupport.primarySource SplatMap.Red, Surface.OriginalMaterial, 0.5f)))
            None
    let unusedLibrary : ShaderLibrary.ShaderLibrary =
        Map.ofList [ "BadUnused", { ShaderLibrary.Name = "BadUnused"; Program = TestSupport.standardProgram unusedGround } ]
    let unusedMessage = decodeFailure (Project.encode unusedLibrary None (create ()))
    Assert.Contains("BadUnused", unusedMessage)
    Assert.Contains("undeclared", unusedMessage)
    Assert.Contains("Red", unusedMessage)
    let rangeLibrary : ShaderLibrary.ShaderLibrary =
        Map.ofList [ "BadRange", { ShaderLibrary.Name = "BadRange"; Program = TestSupport.standardProgram { Surface.defaultGround with Roughness = Some (SplatMap.ConstantValue 0.02f) } } ]
    let rangeMessage = decodeFailure (Project.encode rangeLibrary None (create ()))
    Assert.Contains("BadRange", rangeMessage)
    Assert.Contains("roughness", rangeMessage)

[<Fact>]
let ``format 14 round-trips sparse paint including a dormant removed map entry`` () =
    let removedId = Guid.NewGuid()
    let primaryMap = TestSupport.mapWith 1 1 [| 10uy; 20uy; 30uy; 40uy |] SplatMap.allBlendRoles
    let extraMap = TestSupport.mapWith 1 1 [| 0uy; 0uy; 60uy; 0uy |] (TestSupport.rolesOf SplatMap.Independent SplatMap.Independent SplatMap.Independent SplatMap.Independent)
    let propState : PropState =
        { Base = entity "painted"
          AssetId = Some "crate"
          SubmeshIndex = 0
          SubmeshCount = 1
          Surfaces = { Whole = Some (Surface.staticShaderOnly "Standard"); Slots = [||] }
          Paints = Map.ofList [ SplatMap.Primary, SplatMap.Painted primaryMap; SplatMap.Extra removedId, SplatMap.Painted extraMap ] }
    let zone : ScenarioZone =
        { Staging = { ZoneTemplate.empty with Props = [| propState |] }
          Actors = [||]; Waypoints = [||]; Triggers = [||] }
    let contents : ScenarioContents = { Zones = Map.ofList [ "start", zone ]; Cue = Fin }
    let registry = setContents "Intro" (Some contents) (create ())
    let text = Project.encode testLibrary None registry
    let loader (reference: SplatMap.Reference) =
        if reference.Hash = SplatMap.hashMap primaryMap then Ok primaryMap.Weights else Ok extraMap.Weights
    let snapshot = Project.decodeWithLoader loader text
    let decoded = (ScenarioRegistry.tryContents "Intro" snapshot.Scenarios).Value
    let paints = (Map.find "start" decoded.Zones).Staging.Props.[0].Paints
    match Map.tryFind SplatMap.Primary paints, Map.tryFind (SplatMap.Extra removedId) paints with
    | Some (SplatMap.Painted primary), Some (SplatMap.Painted extra) ->
        Assert.Equal(SplatMap.allBlendRoles, primary.Roles)
        Assert.Equal<byte array>(primaryMap.Weights, primary.Weights)
        Assert.Equal<byte array>(extraMap.Weights, extra.Weights)
    | _ -> Assert.Fail "expected primary and dormant extra paint entries to round-trip"


[<Fact>]
let ``a damaged reference with a mismatched layout is refused on decode`` () =
    let map = TestSupport.mapWith 1 1 [| 10uy; 20uy; 30uy; 40uy |] SplatMap.allBlendRoles
    let independentRoles = TestSupport.rolesOf SplatMap.Independent SplatMap.Independent SplatMap.Independent SplatMap.Independent
    let reference : SplatMap.Reference =
        { Hash = String.replicate 64 "c"
          OriginX = 0.0f
          OriginZ = 0.0f
          ExtentX = 2.0f
          ExtentZ = 2.0f
          Width = 2
          Height = 2
          Roles = independentRoles }
    let textures, library, _, _, _ = spec128Fixture SplatMap.allBlendRoles [| 10uy; 20uy; 30uy; 40uy |]
    let extraId = Guid.NewGuid()
    let propState : PropState =
        { Base = entity "painted"
          AssetId = Some "crate"
          SubmeshIndex = 0
          SubmeshCount = 1
          Surfaces = { Whole = Some (Surface.staticShaderOnly "Layered"); Slots = [||] }
          Paints =
            Map.ofList
                [ SplatMap.Primary, SplatMap.Painted map
                  SplatMap.Extra extraId, SplatMap.Damaged (reference, "payload is missing") ] }
    let zone : ScenarioZone =
        { Staging = { ZoneTemplate.empty with Props = [| propState |] }
          Actors = [||]; Waypoints = [||]; Triggers = [||] }
    let contents : ScenarioContents = { Zones = Map.ofList [ "start", zone ]; Cue = Fin }
    let registry = setContents "Intro" (Some contents) (create ())
    let text = Project.encodeWith textures library None registry
    let message = decodeFailure text
    Assert.Contains("layout does not match", message)
