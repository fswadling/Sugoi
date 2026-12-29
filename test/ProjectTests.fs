module ProjectTests

// The project file (spec 095), asserted headlessly: the round trip, the file handling (absent / damaged /
// unknown version / atomic write / failed write), and the change-driven persist. Nothing here opens a window,
// a GPU or a device — the codec is pure and the file I/O is `System.IO` over a temp directory. The suite is
// serialized (`xunit.runner.json`), so the persist test may set the current directory to a temp dir.

open System
open System.Collections.Generic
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
open TestSupport

// The pre-feature record tree: an actor with no physics field. Encoding this and decoding it with the
// current `Project` proves the optional field is backward-compatible. Kept in a nested module so its
// `Zones`/`Cue` labels do not collide with `ScenarioContents` in the rest of this file.
module LegacyDtos =
    [<SymbolicExpansion>]
    type ActorDto =
        { Base : Project.EntityDto
          AssetId : string
          ShowCollider : bool }

    [<SymbolicExpansion>]
    type ZoneDto =
        { Staging : Project.StagingDto
          Actors : ActorDto array
          Waypoints : Project.WaypointDto array
          Triggers : Project.TriggerDto array }

    [<SymbolicExpansion>]
    type ContentsDto =
        { Zones : Map<string, ZoneDto>
          Cue : Cue.Cue }

    [<SymbolicExpansion>]
    type EntryDto =
        { Name : string
          Contents : ContentsDto option }

    [<SymbolicExpansion>]
    type Project =
        { Version : int
          Scenarios : EntryDto array }

// ── fixtures ──

// An authored zone: a light and prop in its staging, an actor, a chained waypoint pair, and a trigger whose cue
// does something — every shape the file must carry.
let private authoredZone () : ScenarioZone =
    { Staging =
        { Layers = [||]
          Light = { Pitch = 30.0f; Yaw = 45.0f; Color = Vector3(1.0f, 0.5f, 0.25f); Ambient = 0.2f }
          Skydome = { Mode = Skydome.Procedural; Zenith = Vector3(0.1f, 0.2f, 0.3f); Horizon = Vector3(0.4f, 0.5f, 0.6f); Panorama = None; Rotation = 0.0f; Brightness = 1.0f }
          Props = [| { Base = entity "crate"; AssetId = Some "crate"; SubmeshIndex = 0; SubmeshCount = 1 } |] }
      Actors = [| { Base = entity "aiko"; AssetId = "aiko"; ShowCollider = false; Physics = dynamicPhysics } |]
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
    let reloaded = Project.decode (Project.encode registry)
    (Map.find "start" (Option.get (tryContents "Intro" reloaded)).Zones).Triggers.[0].Cues.Enter

let private tempPath (stem: string) : string =
    Path.Combine(Path.GetTempPath(), sprintf "sugoi-%s-%s.manifest" stem (Guid.NewGuid().ToString "N"))

// ── the round trip (FR-003, FR-004, FR-011) ──

[<Fact>]
let ``a library round-trips through encode and decode, equal scenario for scenario`` () =
    let registry = library ()
    let reloaded = Project.decode (Project.encode registry)
    // The names, their order and every authored field: the reloaded library re-encodes to the saved text.
    Assert.Equal<string list>(names registry, names reloaded)
    Assert.Equal(Project.encode registry, Project.encode reloaded)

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
    let zone = { authoredZone () with Actors = [| { Base = entity "npc"; AssetId = "aiko"; ShowCollider = false; Physics = physics } |] }
    let contents = { Zones = Map.ofList [ "start", zone ]; Cue = Fin }
    let registry = setContents "Intro" (Some contents) (create ())
    let text = Project.encode registry
    Assert.Contains("[Physics", text)
    let reloaded = Project.decode text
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
        { Layers = None
          Environment = None
          Light = { Pitch = 0.0f; Yaw = 0.0f; Color = { X = 1.0f; Y = 1.0f; Z = 1.0f }; Ambient = 0.1f }
          Skydome = { Enabled = false; Zenith = { X = 0.0f; Y = 0.0f; Z = 1.0f }; Horizon = { X = 1.0f; Y = 1.0f; Z = 1.0f }; Mode = None; Panorama = None; Rotation = None; Brightness = None }
          Props = [||] }
    let zone : LegacyDtos.ZoneDto =
        { Staging = staging
          Actors = [| { Base = entityDto; AssetId = "aiko"; ShowCollider = false } |]
          Waypoints = [||]
          Triggers = [||] }
    let legacy : LegacyDtos.Project =
        { Version = 1
          Scenarios = [| { Name = "Legacy"; Contents = Some { Zones = Map.ofList [ "start", zone ]; Cue = Fin } } |] }

    let text = PrettyPrinter.prettyPrintValue legacy PrettyPrinter.defaultPrinter
    let reloaded = Project.decode text
    let actor = (Map.find "start" (Option.get (tryContents "Legacy" reloaded)).Zones).Actors.[0]
    Assert.Equal(Dynamic, actor.Physics.Mobility)
    Assert.Equal(dynamicPhysics, actor.Physics)

[<Fact>]
let ``an out-of-range physics value is rejected on decode`` () =
    let zone = { authoredZone () with Actors = [| { Base = entity "npc"; AssetId = "aiko"; ShowCollider = false; Physics = { dynamicPhysics with Mass = 1000.0f } } |] }
    let contents = { Zones = Map.ofList [ "start", zone ]; Cue = Fin }
    let registry = setContents "Intro" (Some contents) (create ())
    Assert.Throws<ArgumentException>(fun () -> Project.decode (Project.encode registry) |> ignore) |> ignore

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
    let main = Zone.create ()
    do ignore (Zone.spawnWaypoint main (entity "start"))
    do ignore (main.Actors.Add(actor "pupil"))
    zones.[GameplayState.startZone] <- main

    let registry = setContents "Intro" (Some (ScenarioRegistry.capture zones Fin)) (create ())

    Assert.Equal(Project.encode registry, Project.encode (Project.decode (Project.encode registry)))

[<Fact>]
let ``an empty library and exact real numbers round-trip`` () =
    let empty = create ()
    Assert.Equal(Project.encode empty, Project.encode (Project.decode (Project.encode empty)))

    let reloaded = Project.decode (Project.encode (library ()))
    let light = (Map.find "start" (Option.get (tryContents "Intro" reloaded)).Zones).Staging.Light
    Assert.Equal(0.2f, light.Ambient)
    Assert.Equal(Vector3(1.0f, 0.5f, 0.25f), light.Color)

// ── a missing file (FR-008) ──

[<Fact>]
let ``a missing file yields the empty library, reports nothing, and is not created`` () =
    let path = tempPath "absent"
    let before = Diagnostics.errorCount ()
    let registry = Project.loadFrom path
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
        do Project.persist store registry
        Assert.True(File.Exists "project.manifest")
        let written = File.GetLastWriteTimeUtc "project.manifest"
        do Project.persist store registry
        Assert.Equal(written, File.GetLastWriteTimeUtc "project.manifest")

        // Content-based, so a write cannot hide behind an unchanged timestamp: plant a sentinel and
        // confirm an unchanged library leaves the file byte-for-byte alone (F-80).
        do File.WriteAllText("project.manifest", "sentinel")
        do Project.persist store registry
        Assert.Equal("sentinel", File.ReadAllText "project.manifest")

        // a change (a new instance) is written
        do Project.persist store (remove "Draft" registry)
        Assert.DoesNotContain("Draft", File.ReadAllText "project.manifest")

        // an undo restores the prior instance, and the file holds the scenario again
        do Project.persist store registry
        Assert.Contains("Draft", File.ReadAllText "project.manifest")

        // a write and a load touch nothing but the library: the undo history and the zones are untouched
        let mutable state = headlessState ()
        let undoBefore = state.Editor.Undo
        let zonesBefore = state.Zones.Count
        do Project.persist state.Project state.Scenarios
        state.Scenarios <- Project.loadFrom "project.manifest"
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
        do Project.persist store registry
        Assert.True(Diagnostics.errorCount () > before)
        do Directory.Delete("project.manifest", true)
        Assert.False(File.Exists "project.manifest")

        // below the 0.5 s retry interval: no attempt, so no new report and no file
        let before = Diagnostics.errorCount ()
        do Project.persistFrame store 0.2 registry
        Assert.Equal(before, Diagnostics.errorCount ())
        Assert.False(File.Exists "project.manifest")

        // past the interval: the pending edit is retried and lands
        do Project.persistFrame store 0.4 registry
        Assert.True(File.Exists "project.manifest")
        Assert.Equal<string list>(names registry, names (Project.loadFrom "project.manifest")))

// ── a damaged file (FR-009, FR-010) ──

[<Fact>]
let ``a malformed file is reported, yields the empty library, and is left unchanged`` () =
    let path = tempPath "malformed"
    do File.WriteAllText(path, "this is not a project file")
    try
        let before = Diagnostics.errorCount ()
        Assert.Empty(names (Project.loadFrom path))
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
        Assert.Empty(names (Project.loadFrom path))
        Assert.True(Diagnostics.errorCount () > before)
        Assert.Equal("[[Version 99] [Scenarios []]]", File.ReadAllText path)
    finally
        do File.Delete path

// ── the atomic write (FR-006, SC-006) ──

[<Fact>]
let ``saveTo writes atomically, leaves no temporary, and reloads`` () =
    let path = tempPath "save"
    try
        do Project.saveTo path (library ())
        Assert.True(File.Exists path)
        Assert.False(File.Exists(path + ".tmp"))
        Assert.Equal<string list>(names (library ()), names (Project.loadFrom path))
    finally
        do File.Delete path

[<Fact>]
let ``a failed write is reported and leaves the existing good file`` () =
    let dir = Path.Combine(Path.GetTempPath(), sprintf "sugoi-fail-%s" (Guid.NewGuid().ToString "N"))
    do Directory.CreateDirectory dir |> ignore
    try
        let path = Path.Combine(dir, "project.manifest")
        do Project.saveTo path (library ())
        let good = File.ReadAllText path

        // a target whose parent directory does not exist: the write cannot complete
        let before = Diagnostics.errorCount ()
        do Project.saveTo (Path.Combine(dir, "missing-subdir", "project.manifest")) (library ())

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
        do Project.persist store registry
        Assert.True((Project.pollExternal store 1.0).IsNone) // our own write is not a change

        // an external rewrite is picked up
        let changed = setContents "Intro" None registry
        do File.WriteAllText("project.manifest", Project.encode changed)
        match Project.pollExternal store 1.0 with
        | Some reloaded -> Assert.Equal(Project.encode changed, Project.encode reloaded)
        | _ -> Assert.Fail "the external rewrite was not picked up"

        // a temp-file-then-rename save is picked up the same way (a content poll, not an event)
        do File.WriteAllText("project.manifest.tmp", Project.encode registry)
        do File.Move("project.manifest.tmp", "project.manifest", true)
        match Project.pollExternal store 1.0 with
        | Some reloaded -> Assert.Equal(Project.encode registry, Project.encode reloaded)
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
        do File.WriteAllText("project.manifest", Project.encode (library ()))
        do ignore (Project.load store) // establish the baseline

        // a malformed write is reported and installs nothing, and the file is left alone
        do File.WriteAllText("project.manifest", "not a project")
        let before = Diagnostics.errorCount ()
        Assert.True((Project.pollExternal store 1.0).IsNone)
        Assert.True(Diagnostics.errorCount () > before)
        Assert.Equal("not a project", File.ReadAllText "project.manifest")

        // a later valid write is still picked up (the retry self-heals)
        do File.WriteAllText("project.manifest", Project.encode (setContents "Intro" None (library ())))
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
        do File.WriteAllText("project.manifest", Project.encode (library ()))
        do ignore (Project.load store)
        // read once to zero the interval accumulator
        do File.WriteAllText("project.manifest", Project.encode (setContents "Intro" None (library ())))
        do ignore (Project.pollExternal store 1.0)

        // a fresh external change, just below and then past the interval
        do File.WriteAllText("project.manifest", Project.encode (library ()))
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
        do Project.persist first registry
        Assert.True(obj.ReferenceEquals(first.LastWritten, registry))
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
                          Physics = { dynamicPhysics with Mass = 1000.0f } } |] }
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
    let s1 = { defaultLayerSettings with Visible = false }
    let s2 = { defaultLayerSettings with Collision = false }
    let linked : LayerTemplate =
        { Name = "Linked"; AssetId = "room"; Placement = p1; Settings = s1; Link = Linked; Parts = [||]; PartMotions = Map.empty }
    let editedPart : PropState =
        { Base = { entity "edited wall" with Transform = { transformIdentity with Position = Vector3(5.0f, 0.0f, 0.0f) } }
          AssetId = None
          SubmeshIndex = 0
          SubmeshCount = 1 }
    let editable : LayerTemplate =
        { Name = "Edited"; AssetId = "twin"; Placement = p2; Settings = s2; Link = Editable; Parts = [| editedPart |]; PartMotions = Map.empty }
    { Staging =
        { Layers = [| linked; editable |]
          Light = { Pitch = 31.0f; Yaw = 47.0f; Color = Vector3(1.0f, 0.5f, 0.25f); Ambient = 0.2f }
          Skydome = { Mode = Skydome.Procedural; Zenith = Vector3(0.1f, 0.2f, 0.3f); Horizon = Vector3(0.4f, 0.5f, 0.6f); Panorama = None; Rotation = 0.0f; Brightness = 1.0f }
          Props = [| { Base = entity "crate"; AssetId = Some "crate"; SubmeshIndex = 0; SubmeshCount = 0 } |] }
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
        Assert.Equal({ defaultLayerSettings with Collision = false }, staging.Layers.[1].Settings)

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

let private legacyZoneWith (environment: Project.TemplateDto option) (props: Project.PropDto array) : LegacyDtos.ZoneDto =
    { Staging =
        { Layers = None
          Environment = environment
          Light = legacyLight
          Skydome = legacySky
          Props = props }
      Actors = [||]
      Waypoints = [||]
      Triggers = [||] }

let private legacyProject (zones: (string * LegacyDtos.ZoneDto) list) : LegacyDtos.Project =
    { Version = 1
      Scenarios = [| { Name = "Legacy"; Contents = Some { Zones = Map.ofList zones; Cue = Fin } } |] }

let private decodeLegacy (project: LegacyDtos.Project) : ScenarioZone =
    let text = PrettyPrinter.prettyPrintValue project PrettyPrinter.defaultPrinter
    let registry = Project.decode text
    Map.find "start" (Option.get (tryContents "Legacy" registry)).Zones

[<Fact>]
let ``a v1 empty zone decodes to zero layers`` () =
    let zone = decodeLegacy (legacyProject [ "start", legacyZoneWith None [||] ])
    Assert.Empty(zone.Staging.Layers)

[<Fact>]
let ``a v1 single environment decodes to one editable layer preserving parts placement and prop counts`` () =
    let part : Project.PropDto =
        { Base = legacyEntityDto "legacy part" 1.0f
          AssetId = None
          SubmeshIndex = 0
          SubmeshCount = 1 }
    let prop : Project.PropDto =
        { Base = legacyEntityDto "crate" 4.0f
          AssetId = Some "crate"
          SubmeshIndex = 0
          SubmeshCount = 0 }
    let template : Project.TemplateDto =
        { AssetId = "hall"
          Base = legacyEntityDto "Hall Base" 2.0f
          Orientation = { X = 0.0f; Y = 0.7071068f; Z = 0.0f; W = 0.7071068f }
          Light = legacyLight
          Skydome = legacySky
          Parts = [| part |]
          Props = [| prop |] }
    let zone = decodeLegacy (legacyProject [ "start", legacyZoneWith (Some template) [| prop |] ])
    Assert.Equal(1, zone.Staging.Layers.Length)
    let layer = zone.Staging.Layers.[0]
    Assert.Equal("Hall Base", layer.Name)
    Assert.Equal("hall", layer.AssetId)
    Assert.Equal({ transformIdentity with Position = Vector3(2.0f, 0.0f, 0.0f) }, layer.Placement)
    Assert.Equal(defaultLayerSettings, layer.Settings)
    Assert.Equal(Editable, layer.Link)
    Assert.Equal(1, layer.Parts.Length)
    Assert.Equal("legacy part", layer.Parts.[0].Base.Name)
    Assert.Equal(0, layer.Parts.[0].SubmeshIndex)
    Assert.Equal(1, layer.Parts.[0].SubmeshCount)
    Assert.Equal(1, zone.Staging.Props.Length)
    Assert.Equal("crate", zone.Staging.Props.[0].Base.Name)
    Assert.Empty(zone.Staging.Layers.[0].PartMotions)

[<Fact>]
let ``re-encoding a decoded v1 project writes v5 and preserves the same layer arrangement`` () =
    let part : Project.PropDto =
        { Base = legacyEntityDto "legacy part" 1.0f; AssetId = None; SubmeshIndex = 0; SubmeshCount = 1 }
    let template : Project.TemplateDto =
        { AssetId = "hall"
          Base = legacyEntityDto "Hall Base" 2.0f
          Orientation = { X = 0.0f; Y = 0.0f; Z = 0.0f; W = 1.0f }
          Light = legacyLight
          Skydome = legacySky
          Parts = [| part |]
          Props = [||] }
    let legacy = legacyProject [ "start", legacyZoneWith (Some template) [||] ]
    let text = PrettyPrinter.prettyPrintValue legacy PrettyPrinter.defaultPrinter
    let registry = Project.decode text
    let upgraded = Project.encode registry
    Assert.Contains("[Version 5]", upgraded)
    let reloaded = Project.decode upgraded
    let zone = Map.find "start" (Option.get (tryContents "Legacy" reloaded)).Zones
    Assert.Equal(1, zone.Staging.Layers.Length)
    Assert.Equal("Hall Base", zone.Staging.Layers.[0].Name)
    Assert.Equal("hall", zone.Staging.Layers.[0].AssetId)
    Assert.Equal(Editable, zone.Staging.Layers.[0].Link)
    Assert.Equal(1, zone.Staging.Layers.[0].Parts.Length)
    Assert.Equal(legacyLight.Pitch, reloaded |> tryContents "Legacy" |> Option.get |> fun c -> (Map.find "start" c.Zones).Staging.Light.Pitch)

[<Fact>]
let ``a version 5 project with no layers decodes to zero layers even when a legacy environment is present`` () =
    let template : Project.TemplateDto =
        { AssetId = "hall"
          Base = legacyEntityDto "Hall Base" 2.0f
          Orientation = { X = 0.0f; Y = 0.0f; Z = 0.0f; W = 1.0f }
          Light = legacyLight
          Skydome = legacySky
          Parts = [||]
          Props = [||] }
    let zone : Project.ZoneDto =
        { Staging =
            { Layers = None
              Environment = Some template
              Light = legacyLight
              Skydome = legacySky
              Props = [||] }
          Actors = [||]
          Waypoints = [||]
          Triggers = [||] }
    let project : Project.Project =
        { Version = 5
          Scenarios = [| { Name = "V5"; Contents = Some { Zones = Map.ofList [ "start", zone ]; Cue = Fin } } |] }
    let text = PrettyPrinter.prettyPrintValue project PrettyPrinter.defaultPrinter
    let registry = Project.decode text
    let decoded = Map.find "start" (Option.get (tryContents "V5" registry)).Zones
    Assert.Empty(decoded.Staging.Layers)

[<Fact>]
let ``a version 4 project is rejected by the breaking part-motion format change`` () =
    let raised =
        try
            Project.decode "[[Version 4] [Scenarios []]]" |> ignore
            false
        with _ -> true
    Assert.True(raised)

[<Fact>]
let ``a version 2 project is rejected with no legacy loaded migration`` () =
    let raised =
        try
            Project.decode "[[Version 2] [Scenarios []]]" |> ignore
            false
        with _ -> true
    Assert.True(raised)

[<Fact>]
let ``a version 3 project is rejected because trigger cues changed shape`` () =
    let raised =
        try
            Project.decode "[[Version 3] [Scenarios []]]" |> ignore
            false
        with _ -> true
    Assert.True(raised)

[<Fact>]
let ``legacy environment migration falls back to the asset id when the base entity has no name`` () =
    let template : Project.TemplateDto =
        { AssetId = "hall"
          Base = legacyEntityDto "" 0.0f
          Orientation = { X = 0.0f; Y = 0.0f; Z = 0.0f; W = 1.0f }
          Light = legacyLight
          Skydome = legacySky
          Parts = [||]
          Props = [||] }
    let zone = decodeLegacy (legacyProject [ "start", legacyZoneWith (Some template) [||] ])
    Assert.Equal("hall", zone.Staging.Layers.[0].Name)
    Assert.Empty(zone.Staging.Layers.[0].Parts)

// ── Layer selected panes persistence (spec 120 US1) ──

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
    let upgraded = Project.encode registry
    Assert.Contains("[Version 5]", upgraded)
    let reloadedRegistry = Project.decode upgraded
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

let private selectedPane (name: string) (submeshIndex: int) (submeshCount: int) (inside: Vector3) : SelectedPane =
    { Name = name
      SubmeshIndex = submeshIndex
      SubmeshCount = submeshCount
      Inside = inside }

let private withLayerPanes (panes: SelectedPane array) (contents: ScenarioContents) : ScenarioContents =
    let zone = Map.find "start" contents.Zones
    let layers = zone.Staging.Layers |> Array.map (fun layer -> { layer with Settings = { layer.Settings with Panes = panes } })
    { contents with Zones = contents.Zones.Add("start", { zone with Staging = { zone.Staging with Layers = layers } }) }

[<Fact>]
let ``empty pane selections encode without the field and decode to empty`` () =
    let contents = withLayerPanes [||] { Zones = Map.ofList [ "start", layeredZone () ]; Cue = Fin }
    let text = Project.encodeContents contents
    Assert.DoesNotContain("Panes", text)
    match Project.tryDecodeContents text with
    | Error message -> Assert.Fail message
    | Ok reloaded ->
        Assert.Equal(contents, reloaded)
        for layer in (Map.find "start" reloaded.Zones).Staging.Layers do
            Assert.Empty(layer.Settings.Panes)

[<Fact>]
let ``selected panes with inside directions round-trip through scenario contents and the project file`` () =
    let panes =
        [| selectedPane "window01_1" 2 1 (Vector3(0.0f, 0.0f, -1.0f))
           selectedPane "door01_1" 0 2 (Vector3(1.0f, 0.0f, 0.0f)) |]
    let contents = withLayerPanes panes { Zones = Map.ofList [ "start", layeredZone () ]; Cue = Fin }
    let text = Project.encodeContents contents
    Assert.Contains("Panes", text)
    Assert.Contains("Inside", text)
    match Project.tryDecodeContents text with
    | Error message -> Assert.Fail message
    | Ok reloaded ->
        Assert.Equal(contents, reloaded)
        let layers = (Map.find "start" reloaded.Zones).Staging.Layers
        Assert.Equal<SelectedPane array>(panes, layers.[0].Settings.Panes)
        Assert.Equal<SelectedPane array>(panes, layers.[1].Settings.Panes)
    let registry = setContents "Intro" (Some contents) (create ())
    let upgraded = Project.encode registry
    Assert.Contains("[Version 5]", upgraded)
    let reloadedRegistry = Project.decode upgraded
    Assert.Equal(Some contents, tryContents "Intro" reloadedRegistry)

[<Fact>]
let ``decoding a scenario with invalid pane selection data fails loudly`` () =
    let cases =
        [ "empty name", selectedPane "" 0 1 (Vector3.UnitZ)
          "negative index", selectedPane "window" -1 1 (Vector3.UnitZ)
          "zero count", selectedPane "window" 0 0 (Vector3.UnitZ)
          "zero inside", selectedPane "window" 0 1 Vector3.Zero
          "infinite inside", selectedPane "window" 0 1 (Vector3(Single.PositiveInfinity, 0.0f, 0.0f)) ]
    for (label, pane) in cases do
        let contents = withLayerPanes [| pane |] { Zones = Map.ofList [ "start", layeredZone () ]; Cue = Fin }
        let text = Project.encodeContents contents
        match Project.tryDecodeContents text with
        | Ok _ -> Assert.Fail(sprintf "expected %s to fail decode" label)
        | Error message -> Assert.Contains("LayerSettings.Panes", message)
    let duplicate = selectedPane "window" 0 1 Vector3.UnitZ
    let duplicateContents = withLayerPanes [| duplicate; duplicate |] { Zones = Map.ofList [ "start", layeredZone () ]; Cue = Fin }
    match Project.tryDecodeContents (Project.encodeContents duplicateContents) with
    | Ok _ -> Assert.Fail "expected duplicate keys to fail decode"
    | Error message -> Assert.Contains("duplicated", message)

[<Fact>]
let ``project version is 5 with optional pane selections`` () =
    Assert.Equal(5, Project.projectVersion)
    let registry = setContents "Intro" (Some { Zones = Map.ofList [ "start", layeredZone () ]; Cue = Fin }) (create ())
    let text = Project.encode registry
    Assert.Contains("[Version 5]", text)
    Assert.DoesNotContain("Panes", text)
    let reloaded = Project.decode text
    Assert.Equal(Some { Zones = Map.ofList [ "start", layeredZone () ]; Cue = Fin }, tryContents "Intro" reloaded)

// ── Layer streaming mode persistence (spec 118 US4) ──

let private mixedStreamingZone () : ScenarioZone =
    let layers =
        [ for i in 0 .. 16 ->
            let settings =
                match i % 3 with
                | 0 -> { defaultLayerSettings with Streaming = Manual true }
                | 1 -> { defaultLayerSettings with Streaming = Manual false }
                | _ -> { defaultLayerSettings with Streaming = Proximity { LoadDistance = float32 i; UnloadDistance = float32 (i + 2); DwellSeconds = float32 (i % 4) } }
            { Name = sprintf "layer-%d" i
              AssetId = sprintf "asset-%d" i
              Placement = { transformIdentity with Position = Vector3(float32 i, 0.0f, 0.0f) }
              Settings = { settings with Visible = i % 3 <> 0; Collision = i % 5 <> 0 }
              Link = if i % 3 = 0 then Editable else Linked
              Parts = if i % 3 = 0 then [| { Base = entity (sprintf "part-%d" i); AssetId = None; SubmeshIndex = 0; SubmeshCount = 1 } |] else [||]
              PartMotions = Map.empty } ]
        |> Array.ofList
    { Staging = { Layers = layers; Light = Texture.defaultLight; Skydome = Skydome.defaultSettings; Props = [||] }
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
    let reloaded = Project.decode (Project.encode registry)
    Assert.Contains("Streaming", Project.encode registry)
    Assert.Equal(Some contents, tryContents "Intro" reloaded)

[<Fact>]
let ``decoding a scenario with invalid proximity values fails loudly`` () =
    let invalid : ScenarioContents =
        let layer : LayerTemplate =
            { Name = "bad"
              AssetId = "asset"
              Placement = transformIdentity
              Settings = { defaultLayerSettings with Streaming = Proximity { LoadDistance = 10.0f; UnloadDistance = 5.0f; DwellSeconds = 1.0f } }
              Link = Linked
              Parts = [||]
              PartMotions = Map.empty }
        { Zones = Map.ofList [ "start", { Staging = { ZoneTemplate.empty with Layers = [| layer |] }; Actors = [||]; Waypoints = [||]; Triggers = [||] } ]
          Cue = Fin }
    let text = Project.encodeContents invalid
    match Project.tryDecodeContents text with
    | Ok _ -> Assert.Fail "invalid proximity values must fail decode"
    | Error message -> Assert.Contains("proximity", message)

[<Fact>]
let ``a v1 legacy template migration defaults streaming to Manual loaded`` () =
    let template : Project.TemplateDto =
        { AssetId = "hall"
          Base = legacyEntityDto "Hall Base" 1.0f
          Orientation = { X = 0.0f; Y = 0.0f; Z = 0.0f; W = 1.0f }
          Light = legacyLight
          Skydome = legacySky
          Parts = [||]
          Props = [||] }
    let zone = decodeLegacy (legacyProject [ "start", legacyZoneWith (Some template) [||] ])
    Assert.Equal(1, zone.Staging.Layers.Length)
    Assert.Equal(Manual true, zone.Staging.Layers.[0].Settings.Streaming)
    Assert.Equal(defaultLayerSettings, zone.Staging.Layers.[0].Settings)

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
    let reloaded = Project.decode (Project.encode registry)
    let restored = Option.get (tryContents "Intro" reloaded)
    Assert.Equal(describe hinged, describe restored.Cue)
    Assert.Equal(describe sequence, describe (Map.find "start" restored.Zones).Triggers.[0].Cues.Enter)

[<Fact>]
let ``the shipped Midori manifest carries all 34 definitions and 20 triggers with one operated leaf per sliding pair`` () =
    let manifestPath = Path.Combine(__SOURCE_DIRECTORY__, "..", "project.manifest")
    let registry = Project.decode (File.ReadAllText manifestPath)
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
