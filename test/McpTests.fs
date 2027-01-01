module McpTests

// The in-process MCP editor server (spec 108), asserted headlessly: wire codecs, the frame-thread queue,
// tool/resource dispatch against a device-free state, scenario persistence over a temp directory and
// the loopback Streamable HTTP host driven by the SDK client. No window or GPU is opened.

open System
open System.Collections.Generic
open System.IO
open System.Net
open System.Net.Sockets
open System.Numerics
open System.Text.Json
open System.Text.Json.Nodes
open System.Threading
open System.Threading.Tasks
open Xunit
open Prime
open Entity
open TestSupport
open Mcp.Wire
open Mcp.Service
open ModelContextProtocol.Client
open ModelContextProtocol.Protocol

// ── helpers ──

let private parseJson (text: string) : JsonElement =
    use doc = JsonDocument.Parse text
    doc.RootElement.Clone()

let private outcomeJson (outcome: Outcome) : JsonElement = parseJson outcome.Json

let private okJson (outcome: Outcome) : JsonElement =
    Assert.False(outcome.IsError, sprintf "expected success, got: %s" outcome.Json)
    let root = outcomeJson outcome
    Assert.True(root.GetProperty("ok").GetBoolean(), sprintf "expected ok: %s" outcome.Json)
    root

let private errorText (outcome: Outcome) : string =
    Assert.True(outcome.IsError, sprintf "expected error, got: %s" outcome.Json)
    let root = outcomeJson outcome
    Assert.False(root.GetProperty("ok").GetBoolean(), sprintf "expected not-ok: %s" outcome.Json)
    root.GetProperty("error").GetString()

let private call (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (name: string) (args: string) : Outcome =
    Mcp.Tools.invoke shared &state name args

let private callOk (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (name: string) (args: string) : JsonElement =
    okJson (call shared &state name args)

let private callErr (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (name: string) (args: string) : string =
    errorText (call shared &state name args)

let private str (el: JsonElement) (name: string) : string = el.GetProperty(name).GetString()
let private intOf (el: JsonElement) (name: string) : int = el.GetProperty(name).GetInt32()
let private boolOf (el: JsonElement) (name: string) : bool = el.GetProperty(name).GetBoolean()
let private arrLen (el: JsonElement) (name: string) : int = el.GetProperty(name).GetArrayLength()
let private arrItems (el: JsonElement) (name: string) : JsonElement list =
    el.GetProperty(name).EnumerateArray() |> Seq.toList

let private arrStrings (el: JsonElement) (name: string) : string list =
    el.GetProperty(name).EnumerateArray() |> Seq.map (fun item -> item.GetString()) |> Seq.toList

let private nodeFloat (node: JsonNode) : float32 = float32 (node.GetValue<double>())

let private undoDepth (state: GameplayState.GameplayState) : int = List.length state.Editor.Undo.Applied
let private redoDepth (state: GameplayState.GameplayState) : int = List.length state.Editor.Undo.Redo

let private expectOk (result: Result<'T, string>) : 'T =
    match result with
    | Ok value -> value
    | Error message -> failwith message

let private refOf (text: string) : EntityRef = expectOk (tryParseRef text)

// ── fixtures ──

let private audioAsset (id: string) (name: string) (classOf: AudioAsset.Class) : AudioAsset.AudioAsset =
    { Id = id; Name = name; Path = ""; Class = classOf; Residency = AudioAsset.Reference }

let private anim (name: string) : Iqm.Anim =
    { Name = name; FirstFrame = 0; NumFrames = 0; FrameRate = 1.0f; Loop = true }

let private testAssets () : Assets.AssetManager =
    let model = { emptyModel () with Anims = [| anim "Idle"; anim "Run" |] }
    let playback : Actor.MorphPlayback = { AutomaticCount = 1; Samples = [||]; ClipOffsets = [||] }
    let morphs : ActorAsset.ActorMorphs option =
        Some { Names = [| "Fit"; "Smile"; "Blink" |]
               Count = 3
               Playback = Some playback
               EntryBase = 0u
               Buffer = 0n }
    let portraits = Some Unchecked.defaultof<ActorAsset.ActorPortraits>
    let akane =
        { actorAsset "akane" with
            Name = "Akane"
            Model = Actor.createModel model
            Morphs = morphs
            Portraits = portraits }
    let yuki = { actorAsset "yuki" with Name = "Yuki" }
    let assets =
        managerWith
            [ "akane", akane; "yuki", yuki ]
            [ "crate", { crateAsset () with Name = "Crate" } ]
            [ "room", { roomAsset () with Name = "Room" } ]
    assets.AudioAssets.["theme"] <- audioAsset "theme" "Theme" AudioAsset.Music
    assets.AudioAssets.["beep"] <- audioAsset "beep" "Beep" AudioAsset.Sound
    assets

let private fixture () : SharedState.SharedState * GameplayState.GameplayState =
    headlessSharedWith (testAssets ()), headlessState ()

/// A fixture whose active start zone has the resident `room` environment loaded (one `wall` part).
let private withRoom () : SharedState.SharedState * GameplayState.GameplayState =
    let shared, initial = fixture ()
    let mutable state = initial
    do ignore (callOk shared &state "set_zone_environment" """{"zone":"start","assetId":"room"}""")
    shared, state

/// A minimal registered scenario: one zone with a named actor and a printed cue.
let private scenarioContents () : ScenarioRegistry.ScenarioContents =
    let actorState : ActorState =
        { Base = entity "Hero"
          AssetId = "akane"
          ShowCollider = false
          Physics = dynamicPhysics
          Shader = Some (Surface.ActorShaderReference "Anime") }
    let zone : ScenarioZone.ScenarioZone =
        { Staging =
            { Layers = [||]
              Wind = Grass.defaultWind
              Light = Texture.defaultLight
              Skydome = Skydome.defaultSettings
              Props = [||] }
          Actors = [| actorState |]
          Waypoints = [||]
          Triggers = [||] }
    { Zones = Map.ofList [ "start", zone ]; Cue = Cue.Print "scenario" }

/// A scenario exercising every authored shape: environment staging, light/skydome/props, actor
/// transform/physics, chained waypoints, a trigger with a cue, and a multi-step scenario cue.
let private richScenarioContents () : ScenarioRegistry.ScenarioContents =
    let light : Texture.LightSettings =
        { Pitch = 31.0f
          Yaw = 47.0f
          Color = Vector3(1.0f, 0.5f, 0.25f)
          Ambient = 0.2f }
    let sky : Skydome.Settings =
        { Mode = Skydome.Procedural
          Zenith = Vector3(0.1f, 0.2f, 0.3f)
          Horizon = Vector3(0.4f, 0.5f, 0.6f)
          Panorama = None
          Rotation = 0.0f
          Brightness = 1.0f }
    let propState : PropState =
        { Base = { entity "Crate" with Transform = { transformIdentity with Position = Vector3(1.0f, 0.5f, 0.0f) } }
          AssetId = Some "crate"
          SubmeshIndex = 0
          SubmeshCount = 1
          Surfaces = { Whole = Some (TestSupport.testAssignment "Standard"); Slots = [||] }; Paints = Map.empty }
    let layer : ZoneTemplate.LayerTemplate =
        { Name = "room"
          AssetId = "room"
          Placement = transformIdentity
          Settings = TestSupport.testLayerSettings
          Link = Linked
          Parts = [||]
          PartMotions = Map.empty }
    let staging : ZoneTemplate.ZoneStaging =
        { Layers = [| layer |]
          Wind = Grass.defaultWind
          Light = light
          Skydome = sky
          Props = [| propState |] }
    let actorState : ActorState =
        { Base =
            { entity "Hero" with
                Transform = { transformIdentity with Position = Vector3(2.0f, 3.0f, 4.0f) }
                Visible = false
                Draggable = false }
          AssetId = "akane"
          ShowCollider = true
          Physics = { Mobility = Dynamic; Mass = 25.0f; Friction = 0.25f; Restitution = 0.5f; GravityFactor = 1.5f }
          Shader = Some (Surface.ActorShaderReference "Anime") }
    let waypoints : ScenarioZone.ScenarioWaypoint array =
        [| { Base = entity "a"; Next = Some 1 }
           { Base = entity "b"; Next = None } |]
    let trigger : TriggerState =
        { Base = { entity "Area" with Transform = { transformIdentity with Position = Vector3(0.0f, 1.0f, 0.0f) } }
          Radius = 2.5f
          Height = 3.0f
          Prompt = "Inspect"
          Cues =
            { Enter = Cue.Exposit("trigger", Dialogue.Kind.Dialogue)
              Exit = Cue.Print "exit"
              Interact = Cue.Wait 1.0 } }
    let startZone : ScenarioZone.ScenarioZone =
        { Staging = staging
          Actors = [| actorState |]
          Waypoints = waypoints
          Triggers = [| trigger |] }
    let islandZone : ScenarioZone.ScenarioZone =
        { Staging = ZoneTemplate.empty
          Actors = [||]
          Waypoints = [||]
          Triggers = [||] }
    { Zones = Map.ofList [ "start", startZone; "island", islandZone ]
      Cue = Cue.Sequence(Cue.Wait 1.0, FDeque.ofList [ Cue.Print "scenario" ]) }

// ── a device-free loopback service driver ──

let private freePort () : int =
    let listener = new TcpListener(IPAddress.Loopback, 0)
    listener.Start()
    let port = (listener.LocalEndpoint :?> IPEndPoint).Port
    listener.Stop()
    listener.Dispose()
    port

let private transportFor (port: int) : HttpClientTransport =
    let options =
        HttpClientTransportOptions(
            Endpoint = Uri(sprintf "http://127.0.0.1:%d/mcp" port),
            TransportMode = HttpTransportMode.StreamableHttp)
    new HttpClientTransport(options)

let private clientFor (port: int) : McpClient =
    McpClient.CreateAsync(transportFor port).GetAwaiter().GetResult()

/// Pump the service until `task` completes, so an SDK client call waiting on the frame thread makes progress.
let private drive (task: Task<'T>) (service: Service) (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (canServe: bool) : 'T =
    let deadline = DateTime.UtcNow.AddSeconds 5.0
    while not task.IsCompleted && DateTime.UtcNow < deadline do
        Mcp.Service.pump canServe service shared &state
        Thread.Sleep 2
    Assert.True(task.IsCompleted, "the MCP call did not complete in time")
    task.GetAwaiter().GetResult()

let private toolText (result: CallToolResult) : JsonElement =
    let block = result.Content.[0] :?> TextContentBlock
    parseJson block.Text

let private callThroughHost (client: McpClient) (service: Service) (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (canServe: bool) (tool: string) (arguments: IReadOnlyDictionary<string, obj>) : CallToolResult =
    let task = client.CallToolAsync(tool, arguments).AsTask()
    drive task service shared &state canServe

let private args (pairs: (string * obj) list) : IReadOnlyDictionary<string, obj> =
    let dictionary = Dictionary<string, obj>()
    for (key, value) in pairs do dictionary.[key] <- value
    dictionary :> IReadOnlyDictionary<string, obj>

// ══════ T008: wire codecs ══════

[<Fact>]
let ``entity refs round-trip through their wire string and reject malformed forms`` () =
    let ref = { Kind = EntityKind.Part; Index = 7u; Generation = 3u; Epoch = 2u }
    Assert.Equal("part:7:3:2", refString ref)
    let parsed = expectOk (tryParseRef (refString ref))
    Assert.Equal(ref, parsed)

    for text in [ "actor:1:2"; "environment:0:0:0"; "actor:x:0:0"; "actor:-1:0:0"; "not a ref" ] do
        match tryParseRef text with
        | Ok _ -> Assert.Fail(sprintf "'%s' should not parse" text)
        | Error _ -> ()

[<Fact>]
let ``transforms read both quaternion and Euler degrees and reject a conflicting pair`` () =
    let built = quatOfEulerDegrees 30.0f 45.0f 60.0f
    let rotation = rotationJson built
    let quaternion = rotation.["quaternion"]
    let euler = rotation.["eulerDegrees"]
    assertNear 0.0001f 30.0f (nodeFloat euler.["pitch"])
    assertNear 0.0001f 45.0f (nodeFloat euler.["yaw"])
    assertNear 0.0001f 60.0f (nodeFloat euler.["roll"])

    let identity = parseJson """{"quaternion":{"x":0,"y":0,"z":0,"w":1},"eulerDegrees":{"pitch":0,"yaw":0,"roll":0}}"""
    Assert.Equal(Quaternion.Identity, expectOk (tryRotation identity))

    let conflict = parseJson """{"quaternion":{"x":0,"y":0,"z":0,"w":1},"eulerDegrees":{"pitch":15,"yaw":0,"roll":0}}"""
    Assert.True((tryRotation conflict).IsError)

    let eulerOnly = parseJson """{"eulerDegrees":{"pitch":10,"yaw":20,"roll":30}}"""
    Assert.Equal(quatOfEulerDegrees 10.0f 20.0f 30.0f, expectOk (tryRotation eulerOnly))
    let quaternionOnly = parseJson """{"quaternion":{"x":0,"y":0,"z":0,"w":1}}"""
    Assert.Equal(Quaternion.Identity, expectOk (tryRotation quaternionOnly))
    Assert.True((tryRotation (parseJson """{}""")).IsError)

    let baseTransform = { transformIdentity with Position = Vector3(1.0f, 2.0f, 3.0f); Scale = Vector3(2.0f, 2.0f, 2.0f) }
    let partial = parseJson """{"position":{"x":4,"y":5,"z":6}}"""
    let updated = expectOk (tryTransformInput baseTransform partial)
    Assert.Equal(Vector3(4.0f, 5.0f, 6.0f), updated.Position)
    Assert.Equal(baseTransform.Rotation, updated.Rotation)
    Assert.Equal(baseTransform.Scale, updated.Scale)

    let spawnDefault = expectOk (trySpawnTransform (parseJson """{}"""))
    Assert.Equal(transformIdentity, spawnDefault)

[<Fact>]
let ``actor physics validates its ranges and vocabulary`` () =
    let physics = expectOk (tryActorPhysics dynamicPhysics (parseJson """{"mobility":"Kinematic","mass":25.0}"""))
    Assert.Equal(Kinematic, physics.Mobility)
    assertNear 0.0001f 25.0f physics.Mass
    assertNear 0.0001f dynamicPhysics.Friction physics.Friction

    Assert.True((tryActorPhysics dynamicPhysics (parseJson """{"mass":0.0}""")).IsError)
    Assert.True((tryActorPhysics dynamicPhysics (parseJson """{"gravityFactor":9.0}""")).IsError)
    Assert.True((tryActorPhysics dynamicPhysics (parseJson """{"mobility":"Bouncy"}""")).IsError)
    Assert.True((tryActorPhysics dynamicPhysics (parseJson """{"mass":"heavy"}""")).IsError)

// ══════ T008: service queue/pump/timeout ══════

let private toolRequest (name: string) (arguments: string) : Request =
    { Kind = RequestKind.ToolRequest; Name = name; Arguments = arguments }

[<Fact>]
let ``pump serves queued calls in arrival order and a late call waits for the next pump`` () =
    let shared, initialState = fixture ()
    let mutable state = initialState
    let service = Mcp.Service.createDefault ()
    let first = Mcp.Service.submit service (toolRequest "add_zone" """{"name":"A"}""")
    let second = Mcp.Service.submit service (toolRequest "switch_zone" """{"zone":"A"}""")
    Assert.False(first.IsCompleted)
    Assert.False(second.IsCompleted)

    // One pump drains both synchronously; the second call sees the zone the first added.
    Mcp.Service.pump true service shared &state
    Assert.True(first.Wait 1000)
    Assert.True(second.Wait 1000)
    Assert.False((first.GetAwaiter().GetResult()).IsError)
    Assert.False((second.GetAwaiter().GetResult()).IsError)
    Assert.Equal("A", state.ActiveZone)

    // A call enqueued after the pump waits for the next frame.
    let third = Mcp.Service.submit service (toolRequest "get_state" "{}")
    Thread.Sleep 20
    Assert.False(third.IsCompleted)
    Mcp.Service.pump true service shared &state
    Assert.True(third.Wait 1000)
    Assert.False((third.GetAwaiter().GetResult()).IsError)

[<Fact>]
let ``two concurrent submits complete in arrival order without interleaving`` () =
    let shared, initialState = fixture ()
    let mutable state = initialState
    let service = Mcp.Service.createDefault ()
    let spawn = Mcp.Service.submit service (toolRequest "spawn_actor" """{"zone":"start","assetId":"akane","name":"Concurrent"}""")
    let rename = Mcp.Service.submit service (toolRequest "rename_entity" """{"zone":"start","ref":"actor:0:0:0","name":"Renamed"}""")
    Mcp.Service.pump true service shared &state
    let spawnOutcome = spawn.GetAwaiter().GetResult()
    let renameOutcome = rename.GetAwaiter().GetResult()
    Assert.False(spawnOutcome.IsError, spawnOutcome.Json)
    Assert.False(renameOutcome.IsError, renameOutcome.Json)

    let zone = GameplayState.activeZone state
    Assert.Equal(1u, zone.Actors.Count)
    Assert.Equal("Renamed", (Zone.tryEntityAt zone (actorRef 0u 0u)).Value.Name)
    Assert.Equal(2, undoDepth state)

[<Fact>]
let ``an edit-mode pump drains calls with a structured error and no state change`` () =
    let shared, initialState = fixture ()
    let mutable state = initialState
    let service = Mcp.Service.createDefault ()
    let spawn = Mcp.Service.submit service (toolRequest "spawn_actor" """{"zone":"start","assetId":"akane"}""")
    let resource = Mcp.Service.submit service { Kind = RequestKind.ResourceRequest; Name = "sugoi://state"; Arguments = "{}" }
    Mcp.Service.pump false service shared &state

    let spawnOutcome = spawn.GetAwaiter().GetResult()
    Assert.True(spawnOutcome.IsError)
    Assert.Contains("edit mode", spawnOutcome.Json)
    let resourceOutcome = resource.GetAwaiter().GetResult()
    Assert.True(resourceOutcome.IsError)
    Assert.Contains("edit mode", resourceOutcome.Json)
    Assert.Equal(0u, (GameplayState.activeZone state).Actors.Count)
    Assert.Equal(0, undoDepth state)

[<Fact>]
let ``a timed-out call is cancelled and is never applied when a pump later runs`` () =
    let shared, initialState = fixture ()
    let mutable state = initialState
    let service = Mcp.Service.create 30
    let spawn = Mcp.Service.submit service (toolRequest "spawn_actor" """{"zone":"start","assetId":"akane"}""")
    let outcome = spawn.GetAwaiter().GetResult()
    Assert.True(outcome.IsError)
    Assert.Contains("timed out", outcome.Json)

    // The stale call is still in the queue; the pump must skip it rather than applying a mutation.
    Mcp.Service.pump true service shared &state
    Assert.Equal(0u, (GameplayState.activeZone state).Actors.Count)
    Assert.Equal(0, undoDepth state)
    Assert.True(state.Editor.Selection.IsNone)

[<Fact>]
let ``a call claimed by a pump returns its real result instead of a timeout`` () =
    let shared, initialState = fixture ()
    let mutable state = initialState
    let service = Mcp.Service.create 200
    let add = Mcp.Service.submit service (toolRequest "add_zone" """{"name":"Claimed"}""")
    Mcp.Service.pump true service shared &state
    let outcome = add.GetAwaiter().GetResult()
    Assert.False(outcome.IsError, outcome.Json)
    Assert.True(state.Zones.ContainsKey "Claimed")
    Assert.Equal("Claimed", state.ActiveZone)

[<Fact>]
let ``an idle pump allocates nothing`` () =
    let shared, initialState = fixture ()
    let mutable state = initialState
    let service = Mcp.Service.createDefault ()
    assertAllocatesNothing 100 1000 (fun () -> Mcp.Service.pump true service shared &state)

// ══════ T008: loopback protocol ══════

[<Fact>]
let ``the loopback host serves initialize and tools/list and survives a closed client`` () =
    let shared, initialState = fixture ()
    let mutable state = initialState
    let service = Mcp.Service.createDefault ()
    let port = freePort ()
    let host = Mcp.Server.start service port
    Assert.True(host.IsSome, "the loopback host should start on a free port")
    try
        let client = clientFor port
        Assert.Equal("sugoi", client.ServerInfo.Name)
        let tools = client.ListToolsAsync().AsTask().GetAwaiter().GetResult()
        let names = tools |> Seq.map (fun t -> t.Name) |> Seq.toList
        Assert.Contains("get_state", names)
        Assert.Contains("spawn_actor", names)
        Assert.Equal(Mcp.Tools.tools |> List.map (fun t -> t.Name), names)

        // A client disconnecting leaves the service healthy for another caller.
        (client :> IAsyncDisposable).DisposeAsync().AsTask().GetAwaiter().GetResult()
        let second = clientFor port
        let tool = callThroughHost second service shared &state true "get_state" (args [])
        Assert.False(tool.IsError)
        (second :> IAsyncDisposable).DisposeAsync().AsTask().GetAwaiter().GetResult()
        Assert.Equal(0, undoDepth state)
    finally
        Mcp.Server.stop host.Value

// ══════ T009: US1 editor, zones and entities ══════

[<Fact>]
let ``get_state and the history track edits and undo/redo`` () =
    let shared, initial = fixture ()
    let mutable state = initial
    let root = callOk shared &state "get_state" "{}"
    let st = root.GetProperty "state"
    Assert.Equal("gameplay", str st "screen")
    Assert.Equal("editing", str st "mode")
    Assert.Equal("start", str st "activeZone")
    Assert.Equal(JsonValueKind.Null, st.GetProperty("selection").ValueKind)
    Assert.Equal(0, intOf st "undoDepth")
    Assert.Equal(0, intOf st "redoDepth")
    Assert.Equal(0, arrLen st "advents")
    Assert.False(boolOf (st.GetProperty "cue") "executing")

    let hist = (callOk shared &state "get_history" "{}").GetProperty "history"
    Assert.Equal(0, arrLen hist "undo")
    Assert.Equal(0, arrLen hist "redo")

    // Reads leave the history and the scene alone.
    let depth = undoDepth state
    do ignore (callOk shared &state "list_assets" "{}")
    do ignore (callOk shared &state "list_zones" "{}")
    do ignore (callOk shared &state "list_entities" """{"zone":"start"}""")
    do ignore (callOk shared &state "get_zone" """{"zone":"start"}""")
    do ignore (callOk shared &state "get_cue" "{}")
    do ignore (callOk shared &state "list_scenarios" "{}")
    Assert.Equal(depth, undoDepth state)

    // An empty history's step is a no-op.
    Assert.False(boolOf (callOk shared &state "undo" "{}") "changed")
    Assert.False(boolOf (callOk shared &state "redo" "{}") "changed")

    // A spawn is one ActorCreate step and selects the new entity.
    let spawned = callOk shared &state "spawn_actor" """{"zone":"start","assetId":"akane","name":"Akane"}"""
    Assert.False(boolOf spawned "persisted")
    let actorRef = str spawned "ref"
    Assert.Equal("actor:0:0:0", actorRef)
    Assert.Equal(1, undoDepth state)
    Assert.Equal(0, redoDepth state)
    Assert.Equal(Some (refOf actorRef), state.Editor.Selection)
    Assert.Equal(actorRef, str ((callOk shared &state "get_state" "{}").GetProperty("state")) "selection")

    let hist = (callOk shared &state "get_history" "{}").GetProperty "history"
    Assert.Equal<string list>([ "ActorCreate (start)" ], arrStrings hist "undo")
    Assert.Empty(arrStrings hist "redo")

    let undone = callOk shared &state "undo" "{}"
    Assert.True(boolOf undone "changed")
    Assert.Equal("ActorCreate (start)", str undone "label")
    Assert.Equal(0, undoDepth state)
    Assert.Equal(1, redoDepth state)
    Assert.Equal(0u, (GameplayState.activeZone state).Actors.Count)

    let redone = callOk shared &state "redo" "{}"
    Assert.True(boolOf redone "changed")
    Assert.Equal("ActorCreate (start)", str redone "label")
    Assert.Equal(1, undoDepth state)
    Assert.Equal(0, redoDepth state)
    Assert.Equal(1u, (GameplayState.activeZone state).Actors.Count)

[<Fact>]
let ``zones can be listed, read, added, switched and deleted with one step each`` () =
    let shared, initial = fixture ()
    let mutable state = initial
    let zones = arrItems (callOk shared &state "list_zones" "{}") "zones"
    Assert.Equal(1, List.length zones)
    let startSummary = List.head zones
    Assert.Equal("start", str startSummary "name")
    Assert.True(boolOf startSummary "active")
    Assert.Equal(0, intOf startSummary "actorCount")
    Assert.Equal(JsonValueKind.Null, startSummary.GetProperty("environment").ValueKind)
    Assert.Equal(JsonValueKind.Null, startSummary.GetProperty("player").ValueKind)

    let z =
        (callOk shared &state "get_zone" """{"zone":"start"}""").GetProperty "zone"
    Assert.Equal("start", str z "name")
    Assert.True(boolOf z "active")
    Assert.Equal(0, arrLen z "actors")
    Assert.Equal(0, arrLen z "props")
    Assert.Equal(0, arrLen z "parts")
    Assert.Equal(0, arrLen z "waypoints")
    Assert.Equal(0, arrLen z "triggers")
    Assert.Equal(JsonValueKind.Null, z.GetProperty("environment").ValueKind)
    Assert.True(z.GetProperty("light").TryGetProperty("pitch") |> fst)
    Assert.True(z.GetProperty("skydome").TryGetProperty("enabled") |> fst)

    // Add and activate a zone: one ZoneAdd step.
    let added = callOk shared &state "add_zone" """{"name":"B"}"""
    Assert.True(boolOf added "changed")
    Assert.False(boolOf added "persisted")
    Assert.Equal("B", str added "zone")
    Assert.True(boolOf added "active")
    Assert.Equal("B", state.ActiveZone)
    Assert.Equal(1, undoDepth state)
    let sorted = arrItems (callOk shared &state "list_zones" "{}") "zones" |> List.map (fun n -> str n "name")
    Assert.Equal<string list>([ "B"; "start" ], sorted)

    // Blank and duplicate adds are refused without a step.
    Assert.Contains("must not be blank", callErr shared &state "add_zone" """{"name":"   "}""")
    Assert.Contains("already present", callErr shared &state "add_zone" """{"name":"start"}""")
    Assert.Equal(1, undoDepth state)

    // Switch back: one ZoneMove step; switching to the active zone is a no-op.
    let switched = callOk shared &state "switch_zone" """{"zone":"start"}"""
    Assert.True(boolOf switched "changed")
    Assert.Equal("start", state.ActiveZone)
    Assert.Equal(2, undoDepth state)
    let same = callOk shared &state "switch_zone" """{"zone":"start"}"""
    Assert.False(boolOf same "changed")
    Assert.Equal(2, undoDepth state)
    Assert.Contains("not present", callErr shared &state "switch_zone" """{"zone":"Nope"}""")

    // Delete an inactive zone: one ZoneDelete step; the active one is refused.
    Assert.Contains("active zone", callErr shared &state "delete_zone" """{"zone":"start"}""")
    let deleted = callOk shared &state "delete_zone" """{"zone":"B"}"""
    Assert.True(boolOf deleted "changed")
    Assert.False(state.Zones.ContainsKey "B")
    Assert.Equal(3, undoDepth state)
    Assert.Contains("not present", callErr shared &state "delete_zone" """{"zone":"B"}""")
    do ignore (callOk shared &state "undo" "{}")
    Assert.True(state.Zones.ContainsKey "B")
    do ignore (callOk shared &state "redo" "{}")
    Assert.False(state.Zones.ContainsKey "B")

[<Fact>]
let ``zone staging edits require the active zone and undo in one step`` () =
    let shared, initial = fixture ()
    let mutable state = initial
    // With a second zone active, edits naming `start` are refused before touching anything.
    do ignore (callOk shared &state "add_zone" """{"name":"B"}""")
    let depth = undoDepth state
    Assert.Contains("not the active zone", callErr shared &state "set_zone_environment" """{"zone":"start","assetId":"room"}""")
    Assert.Contains("not the active zone", callErr shared &state "set_zone_light" """{"zone":"start","pitch":10}""")
    Assert.Contains("not the active zone", callErr shared &state "set_zone_skydome" """{"zone":"start","enabled":true}""")
    Assert.Equal(depth, undoDepth state)
    do ignore (callOk shared &state "switch_zone" """{"zone":"start"}""")

    // Environment layers: set_zone_environment adds one layer and stages the resident asset's parts.
    let depth = undoDepth state
    let env = callOk shared &state "set_zone_environment" """{"zone":"start","assetId":"room"}"""
    Assert.True(boolOf env "changed")
    Assert.False(boolOf env "persisted")
    Assert.Equal("room", str env "environment")
    Assert.Equal(depth + 1, undoDepth state)
    let zone = GameplayState.activeZone state
    Assert.Equal(1, zone.LayerCount)
    Assert.Equal("room", zone.Layers.[0].AssetId)
    Assert.Equal(1u, zone.Layers.[0].Parts.Count)
    Assert.Contains("unknown environment", callErr shared &state "set_zone_environment" """{"zone":"start","assetId":"nope"}""")
    Assert.Equal(1, arrLen ((callOk shared &state "get_zone" """{"zone":"start"}""").GetProperty("zone")) "parts")
    do ignore (callOk shared &state "undo" "{}")
    Assert.Equal(0, (GameplayState.activeZone state).LayerCount)
    do ignore (callOk shared &state "redo" "{}")
    Assert.Equal(1, (GameplayState.activeZone state).LayerCount)

    // Light: a partial edit keeps the other fields and is one SetLight step.
    let depth = undoDepth state
    let beforeLight = (GameplayState.activeZone state).Light
    let light = callOk shared &state "set_zone_light" """{"zone":"start","pitch":60.0,"ambient":0.4}"""
    Assert.True(boolOf light "changed")
    Assert.False(boolOf light "persisted")
    let lightNode = light.GetProperty "light"
    assertNear 0.0001f 60.0f (lightNode.GetProperty("pitch").GetSingle())
    assertNear 0.0001f 0.4f (lightNode.GetProperty("ambient").GetSingle())
    assertNear 0.0001f beforeLight.Yaw (lightNode.GetProperty("yaw").GetSingle())
    Assert.Equal(depth + 1, undoDepth state)
    let sameLight = callOk shared &state "set_zone_light" """{"zone":"start","pitch":60.0,"ambient":0.4}"""
    Assert.False(boolOf sameLight "changed")
    Assert.Equal(depth + 1, undoDepth state)
    Assert.Contains("color", callErr shared &state "set_zone_light" """{"zone":"start","color":{"x":1,"y":2}}""")

    // Skydome: a partial edit is one SetSkydome step.
    let depth = undoDepth state
    let sky = callOk shared &state "set_zone_skydome" """{"zone":"start","enabled":true,"zenith":{"x":0.1,"y":0.2,"z":0.3}}"""
    Assert.True(boolOf sky "changed")
    Assert.False(boolOf sky "persisted")
    let skyNode = sky.GetProperty "skydome"
    Assert.True(boolOf skyNode "enabled")
    Assert.Equal("Procedural", str skyNode "mode")
    assertNear 0.0001f 0.1f (skyNode.GetProperty("zenith").GetProperty("x").GetSingle())
    Assert.Equal(depth + 1, undoDepth state)
    Assert.Contains("zenith.z", callErr shared &state "set_zone_skydome" """{"zone":"start","zenith":{"x":1,"y":2}}""")
    // Mode, wrapped rotation and brightness: one step; a missing panorama or bad value is rejected.
    let depth = undoDepth state
    let shaped = callOk shared &state "set_zone_skydome" """{"zone":"start","mode":"Procedural","rotation":450,"brightness":1.5}"""
    Assert.True(boolOf shaped "changed")
    let shapedNode = shaped.GetProperty "skydome"
    assertNear 0.0001f 90.0f (shapedNode.GetProperty("rotation").GetSingle())
    assertNear 0.0001f 1.5f (shapedNode.GetProperty("brightness").GetSingle())
    Assert.Equal(depth + 1, undoDepth state)
    Assert.Contains("panorama image reference", callErr shared &state "set_zone_skydome" """{"zone":"start","mode":"Panoramic"}""")
    Assert.Contains("between 0 and 2", callErr shared &state "set_zone_skydome" """{"zone":"start","brightness":3}""")

[<Fact>]
let ``entities can be spawned, listed and read by ref, name and filter`` () =
    let shared, initial = fixture ()
    let mutable state = initial
    let spawned =
        callOk shared &state "spawn_actor"
            """{"zone":"start","assetId":"akane","name":"Akane","transform":{"position":{"x":1,"y":2,"z":3},"rotation":{"eulerDegrees":{"pitch":10,"yaw":20,"roll":30}},"scale":{"x":2,"y":2,"z":2}}}"""
    Assert.False(boolOf spawned "persisted")
    let actorRef = str spawned "ref"
    Assert.Equal("actor:0:0:0", actorRef)
    Assert.Equal(1, undoDepth state)
    Assert.Equal(Some (refOf actorRef), state.Editor.Selection)

    let entityRoot = callOk shared &state "get_entity" (sprintf """{"zone":"start","ref":"%s"}""" actorRef)
    let ent = entityRoot.GetProperty "entity"
    Assert.Equal("actor", str ent "kind")
    Assert.Equal(actorRef, str ent "ref")
    Assert.Equal("Akane", str ent "name")
    Assert.Equal("akane", str ent "assetId")
    Assert.False(boolOf ent "showCollider")
    Assert.Equal("Kinematic", str (ent.GetProperty "physics") "mobility")
    let tr = ent.GetProperty "transform"
    assertNear 0.0001f 1.0f (tr.GetProperty("position").GetProperty("x").GetSingle())
    assertNear 0.0001f 2.0f (tr.GetProperty("position").GetProperty("y").GetSingle())
    assertNear 0.0001f 3.0f (tr.GetProperty("position").GetProperty("z").GetSingle())
    assertNear 0.001f 10.0f (tr.GetProperty("rotation").GetProperty("eulerDegrees").GetProperty("pitch").GetSingle())
    assertNear 0.001f 20.0f (tr.GetProperty("rotation").GetProperty("eulerDegrees").GetProperty("yaw").GetSingle())
    assertNear 0.001f 30.0f (tr.GetProperty("rotation").GetProperty("eulerDegrees").GetProperty("roll").GetSingle())
    Assert.True(tr.GetProperty("rotation").GetProperty("quaternion").TryGetProperty("w") |> fst)
    assertNear 0.0001f 2.0f (tr.GetProperty("scale").GetProperty("x").GetSingle())

    // Lookup by name and filter by kind/name.
    let byName = callOk shared &state "get_entity" """{"zone":"start","name":"Akane"}"""
    Assert.Equal(actorRef, str (byName.GetProperty "entity") "ref")
    Assert.Contains("requires 'ref' or 'name'", callErr shared &state "get_entity" """{"zone":"start"}""")
    Assert.Contains("no entity named", callErr shared &state "get_entity" """{"zone":"start","name":"Nobody"}""")

    // The default name is the asset's display name.
    let yuki = callOk shared &state "spawn_actor" """{"zone":"start","assetId":"yuki"}"""
    let yukiRef = str yuki "ref"
    Assert.Equal("Yuki", str ((callOk shared &state "get_entity" (sprintf """{"zone":"start","ref":"%s"}""" yukiRef)).GetProperty "entity") "name")

    // Duplicate names are a legitimate scene; a name lookup then errors as ambiguous.
    do ignore (callOk shared &state "spawn_actor" """{"zone":"start","assetId":"yuki","name":"Akane"}""")
    Assert.Contains("ambiguous", callErr shared &state "get_entity" """{"zone":"start","name":"Akane"}""")
    let listed = callOk shared &state "list_entities" """{"zone":"start"}"""
    Assert.Equal(3, arrLen listed "entities")
    let actorsOnly = callOk shared &state "list_entities" """{"zone":"start","kind":"actor"}"""
    Assert.Equal(3, arrLen actorsOnly "entities")
    let named = callOk shared &state "list_entities" """{"zone":"start","name":"Akane"}"""
    Assert.Equal(2, arrLen named "entities")
    Assert.Contains("unknown entity kind", callErr shared &state "list_entities" """{"zone":"start","kind":"ghost"}""")
    Assert.Contains("not present", callErr shared &state "list_entities" """{"zone":"Nope"}""")
    Assert.Contains("unknown actor asset", callErr shared &state "spawn_actor" """{"zone":"start","assetId":"nope"}""")
    Assert.Contains("not live", callErr shared &state "get_entity" """{"zone":"start","ref":"actor:5:0:0"}""")

[<Fact>]
let ``spawns refuse full capacity without changing state`` () =
    let shared, initial = fixture ()
    let mutable state = initial
    let zone = GameplayState.activeZone state
    for _ in 1 .. int zone.Actors.Capacity do ignore (zone.Actors.Add(actor "fill"))
    let depth = undoDepth state
    Assert.Contains("at actor capacity", callErr shared &state "spawn_actor" """{"zone":"start","assetId":"akane"}""")
    Assert.Equal(depth, undoDepth state)

    for _ in 1 .. int zone.Props.Capacity do ignore (zone.Props.Add(TestSupport.prop "fill"))
    Assert.Contains("at prop capacity", callErr shared &state "spawn_prop" """{"zone":"start","assetId":"crate"}""")
    Assert.Equal(depth, undoDepth state)

    for _ in 1 .. int zone.Waypoints.Capacity do ignore (zone.Waypoints.Add({ Base = entity "w"; Next = None }))
    Assert.Contains("at waypoint capacity", callErr shared &state "spawn_waypoint" """{"zone":"start"}""")
    Assert.Equal(depth, undoDepth state)

    for _ in 1 .. int zone.Triggers.Capacity do ignore (Zone.spawnTrigger zone (entity "t"))
    Assert.Contains("at trigger capacity", callErr shared &state "spawn_trigger" """{"zone":"start"}""")
    Assert.Equal(depth, undoDepth state)

[<Fact>]
let ``entities can be renamed, transformed, flagged, duplicated and deleted with one step each`` () =
    let shared, initial = fixture ()
    let mutable state = initial
    let actorRef = str (callOk shared &state "spawn_actor" """{"zone":"start","assetId":"akane","name":"Hero"}""") "ref"
    let propRef = str (callOk shared &state "spawn_prop" """{"zone":"start","assetId":"crate","name":"Box"}""") "ref"
    Assert.Equal("prop:0:0:0", propRef)
    let wpRef = str (callOk shared &state "spawn_waypoint" """{"zone":"start","name":"A"}""") "ref"
    let trigRef = str (callOk shared &state "spawn_trigger" """{"zone":"start","name":"Area"}""") "ref"
    Assert.Equal("waypoint:0:0:0", wpRef)
    Assert.Equal("trigger:0:0:0", trigRef)
    Assert.Contains("unknown prop asset", callErr shared &state "spawn_prop" """{"zone":"start","assetId":"nope"}""")

    // Rename trims, is one Rename step, and a same-name call is a no-op.
    let depth = undoDepth state
    let renamed = callOk shared &state "rename_entity" (sprintf """{"zone":"start","ref":"%s","name":"  Heroine  "}""" actorRef)
    Assert.True(boolOf renamed "changed")
    Assert.False(boolOf renamed "persisted")
    Assert.Equal("Heroine", str renamed "name")
    Assert.Equal(depth + 1, undoDepth state)
    let same = callOk shared &state "rename_entity" (sprintf """{"zone":"start","ref":"%s","name":"Heroine"}""" actorRef)
    Assert.False(boolOf same "changed")
    Assert.Equal(depth + 1, undoDepth state)
    Assert.Contains("must not be blank", callErr shared &state "rename_entity" (sprintf """{"zone":"start","ref":"%s","name":"  "}""" actorRef))
    Assert.Contains("not live", callErr shared &state "rename_entity" """{"zone":"start","ref":"actor:9:0:0","name":"X"}""")

    // Transform: partial update preserves the other components and is one Transform step.
    let depth = undoDepth state
    let moved = callOk shared &state "set_transform" (sprintf """{"zone":"start","ref":"%s","position":{"x":5,"y":6,"z":7}}""" actorRef)
    Assert.True(boolOf moved "changed")
    Assert.False(boolOf moved "persisted")
    let movedTransform = moved.GetProperty "transform"
    assertNear 0.0001f 5.0f (movedTransform.GetProperty("position").GetProperty("x").GetSingle())
    assertNear 0.0001f 1.0f (movedTransform.GetProperty("scale").GetProperty("x").GetSingle())
    Assert.Equal(depth + 1, undoDepth state)
    let sameTransform = callOk shared &state "set_transform" (sprintf """{"zone":"start","ref":"%s","position":{"x":5,"y":6,"z":7}}""" actorRef)
    Assert.False(boolOf sameTransform "changed")
    Assert.Equal(depth + 1, undoDepth state)

    // Rotation: agreeing quaternion + Euler is accepted; a conflict errors.
    let q = quatOfEulerDegrees 15.0f 25.0f 35.0f
    let rotateArgs =
        sprintf
            "{\"zone\":\"start\",\"ref\":\"%s\",\"rotation\":{\"quaternion\":{\"x\":%.6f,\"y\":%.6f,\"z\":%.6f,\"w\":%.6f},\"eulerDegrees\":{\"pitch\":15,\"yaw\":25,\"roll\":35}}}"
            actorRef q.X q.Y q.Z q.W
    let rotated = callOk shared &state "set_transform" rotateArgs
    let euler = rotated.GetProperty("transform").GetProperty("rotation").GetProperty("eulerDegrees")
    assertNear 0.01f 15.0f (euler.GetProperty("pitch").GetSingle())
    assertNear 0.01f 25.0f (euler.GetProperty("yaw").GetSingle())
    assertNear 0.01f 35.0f (euler.GetProperty("roll").GetSingle())
    Assert.Equal(depth + 2, undoDepth state)
    let conflict =
        sprintf """{"zone":"start","ref":"%s","rotation":{"quaternion":{"x":0,"y":0,"z":0,"w":1},"eulerDegrees":{"pitch":20,"yaw":0,"roll":0}}}""" actorRef
    Assert.Contains("disagree", callErr shared &state "set_transform" conflict)
    Assert.Equal(depth + 2, undoDepth state)

    // Flags: partial edit, one EntityFlags step, undo/redo.
    let depth = undoDepth state
    let flags = callOk shared &state "set_entity_flags" (sprintf """{"zone":"start","ref":"%s","visible":false,"selectable":false}""" actorRef)
    Assert.True(boolOf flags "changed")
    Assert.False(boolOf flags "persisted")
    let flagNode = flags.GetProperty "flags"
    Assert.True(boolOf flagNode "enabled")
    Assert.False(boolOf flagNode "visible")
    Assert.False(boolOf flagNode "selectable")
    Assert.True(boolOf flagNode "draggable")
    Assert.Equal(depth + 1, undoDepth state)
    let sameFlags = callOk shared &state "set_entity_flags" (sprintf """{"zone":"start","ref":"%s","visible":false,"selectable":false}""" actorRef)
    Assert.False(boolOf sameFlags "changed")
    Assert.Equal(depth + 1, undoDepth state)
    do ignore (callOk shared &state "undo" "{}")
    Assert.True(boolOf ((callOk shared &state "get_entity" (sprintf """{"zone":"start","ref":"%s"}""" actorRef)).GetProperty("entity").GetProperty("flags")) "visible")
    do ignore (callOk shared &state "redo" "{}")

    // Duplicate: copies authored values, selects the copy, one create step.
    let depth = undoDepth state
    let dup = callOk shared &state "duplicate_entity" (sprintf """{"zone":"start","ref":"%s","name":"Hero Copy"}""" actorRef)
    let copyRef = str dup "ref"
    Assert.NotEqual(actorRef, copyRef)
    Assert.False(boolOf dup "persisted")
    Assert.Equal(depth + 1, undoDepth state)
    Assert.Equal(Some (refOf copyRef), state.Editor.Selection)
    let copy = (callOk shared &state "get_entity" (sprintf """{"zone":"start","ref":"%s"}""" copyRef)).GetProperty "entity"
    Assert.Equal("Hero Copy", str copy "name")
    Assert.False(boolOf (copy.GetProperty "flags") "visible")
    Assert.Equal("Kinematic", str (copy.GetProperty "physics") "mobility")
    Assert.Equal(5.0f, copy.GetProperty("transform").GetProperty("position").GetProperty("x").GetSingle())

    // A prop copy keeps its asset binding.
    let propCopy = callOk shared &state "duplicate_entity" (sprintf """{"zone":"start","ref":"%s"}""" propRef)
    let propEnt = (callOk shared &state "get_entity" (sprintf """{"zone":"start","ref":"%s"}""" (str propCopy "ref"))).GetProperty "entity"
    Assert.Equal("prop", str propEnt "kind")
    Assert.Equal("crate", str propEnt "assetId")
    Assert.Equal("Box", str propEnt "name")

    // Trigger shape is copied.
    do ignore (callOk shared &state "set_trigger" (sprintf """{"zone":"start","ref":"%s","radius":3.5,"height":2.5,"prompt":"Use"}""" trigRef))
    let trigCopy = callOk shared &state "duplicate_entity" (sprintf """{"zone":"start","ref":"%s","name":"Area Copy"}""" trigRef)
    let trigEnt = (callOk shared &state "get_entity" (sprintf """{"zone":"start","ref":"%s"}""" (str trigCopy "ref"))).GetProperty "entity"
    Assert.Equal(3.5f, trigEnt.GetProperty("radius").GetSingle())
    Assert.Equal(2.5f, trigEnt.GetProperty("height").GetSingle())
    Assert.Equal("Use", str trigEnt "prompt")
    let copiedCues = trigEnt.GetProperty "cues"
    Assert.Equal(Project.encodeCue Cue.Fin, str copiedCues "enter")
    Assert.Equal(Project.encodeCue Cue.Fin, str copiedCues "exit")
    Assert.Equal(Project.encodeCue Cue.Fin, str copiedCues "interact")

    // Delete the selected copy: one step, selection cleared, stale ref refused.
    let selectedRef = str trigCopy "ref"
    Assert.Equal(Some (refOf selectedRef), state.Editor.Selection)
    let depth = undoDepth state
    let deleted = callOk shared &state "delete_entity" (sprintf """{"zone":"start","ref":"%s"}""" selectedRef)
    Assert.True(boolOf deleted "changed")
    Assert.False(boolOf deleted "persisted")
    Assert.Equal(depth + 1, undoDepth state)
    Assert.True(state.Editor.Selection.IsNone)
    Assert.Contains("not live", callErr shared &state "delete_entity" (sprintf """{"zone":"start","ref":"%s"}""" selectedRef))
    do ignore (callOk shared &state "undo" "{}")
    Assert.True(Zone.isAlive (GameplayState.activeZone state) (refOf selectedRef))

[<Fact>]
let ``actor physics, trigger shape, waypoint links and the player are one step each`` () =
    let shared, initial = fixture ()
    let mutable state = initial
    let actorRef = str (callOk shared &state "spawn_actor" """{"zone":"start","assetId":"akane","name":"Hero"}""") "ref"
    let propRef = str (callOk shared &state "spawn_prop" """{"zone":"start","assetId":"crate"}""") "ref"
    let wpRef = str (callOk shared &state "spawn_waypoint" """{"zone":"start","name":"A"}""") "ref"
    let wp2Ref = str (callOk shared &state "spawn_waypoint" """{"zone":"start","name":"B"}""") "ref"
    let trigRef = str (callOk shared &state "spawn_trigger" """{"zone":"start","name":"Area"}""") "ref"

    // Actor physics: validated range and one ActorPhysicsSet step.
    let depth = undoDepth state
    let phys = callOk shared &state "set_actor_physics" (sprintf """{"zone":"start","ref":"%s","mobility":"NoPhysics","mass":12.5,"friction":0.5}""" actorRef)
    Assert.True(boolOf phys "changed")
    Assert.False(boolOf phys "persisted")
    let physics = phys.GetProperty "physics"
    Assert.Equal("NoPhysics", str physics "mobility")
    assertNear 0.0001f 12.5f (physics.GetProperty("mass").GetSingle())
    Assert.Equal(depth + 1, undoDepth state)
    Assert.Contains("outside", callErr shared &state "set_actor_physics" (sprintf """{"zone":"start","ref":"%s","mass":0}""" actorRef))
    Assert.Contains("requires an actor", callErr shared &state "set_actor_physics" (sprintf """{"zone":"start","ref":"%s","mass":5}""" propRef))
    Assert.Equal(depth + 1, undoDepth state)

    // Trigger shape and prompt; cues are preserved and there is no interactable field.
    let depth = undoDepth state
    let trigger = callOk shared &state "set_trigger" (sprintf """{"zone":"start","ref":"%s","radius":2.0,"height":3.0,"prompt":"Use"}""" trigRef)
    Assert.True(boolOf trigger "changed")
    Assert.False(boolOf trigger "persisted")
    let triggerNode = trigger.GetProperty "trigger"
    Assert.Equal(2.0f, triggerNode.GetProperty("radius").GetSingle())
    Assert.Equal(3.0f, triggerNode.GetProperty("height").GetSingle())
    Assert.Equal("Use", str triggerNode "prompt")
    Assert.False(triggerNode.TryGetProperty("interactable") |> fst)
    let triggerCues = triggerNode.GetProperty "cues"
    Assert.Equal(Project.encodeCue Cue.Fin, str triggerCues "enter")
    Assert.Equal(Project.encodeCue Cue.Fin, str triggerCues "exit")
    Assert.Equal(Project.encodeCue Cue.Fin, str triggerCues "interact")
    Assert.Equal(depth + 1, undoDepth state)
    let sameTrigger = callOk shared &state "set_trigger" (sprintf """{"zone":"start","ref":"%s","radius":2.0,"height":3.0,"prompt":"Use"}""" trigRef)
    Assert.False(boolOf sameTrigger "changed")
    Assert.Equal(depth + 1, undoDepth state)
    Assert.Contains("requires a trigger", callErr shared &state "set_trigger" (sprintf """{"zone":"start","ref":"%s","radius":1}""" actorRef))

    // Waypoint links: set, no-op, clear, and validate the target.
    let depth = undoDepth state
    let linked = callOk shared &state "link_waypoint" (sprintf """{"zone":"start","ref":"%s","next":"%s"}""" wpRef wp2Ref)
    Assert.True(boolOf linked "changed")
    Assert.False(boolOf linked "persisted")
    Assert.Equal(wp2Ref, str linked "next")
    Assert.Equal(depth + 1, undoDepth state)
    let sameLink = callOk shared &state "link_waypoint" (sprintf """{"zone":"start","ref":"%s","next":"%s"}""" wpRef wp2Ref)
    Assert.False(boolOf sameLink "changed")
    Assert.Equal(depth + 1, undoDepth state)
    Assert.Contains("must be a waypoint", callErr shared &state "link_waypoint" (sprintf """{"zone":"start","ref":"%s","next":"%s"}""" wpRef actorRef))
    Assert.Contains("'next' is required", callErr shared &state "link_waypoint" (sprintf """{"zone":"start","ref":"%s"}""" wpRef))
    Assert.Contains("requires a waypoint", callErr shared &state "link_waypoint" (sprintf """{"zone":"start","ref":"%s","next":null}""" actorRef))
    let cleared = callOk shared &state "link_waypoint" (sprintf """{"zone":"start","ref":"%s","next":null}""" wpRef)
    Assert.True(boolOf cleared "changed")
    Assert.Equal(JsonValueKind.Null, cleared.GetProperty("next").ValueKind)

    // Player designation: promotes the actor to Dynamic, is one Batch step, and null clears.
    let depth = undoDepth state
    let player = callOk shared &state "set_player" (sprintf """{"zone":"start","ref":"%s"}""" actorRef)
    Assert.True(boolOf player "changed")
    Assert.False(boolOf player "persisted")
    Assert.Equal(actorRef, str player "player")
    Assert.Equal(depth + 1, undoDepth state)
    let zone = GameplayState.activeZone state
    Assert.Equal(Dynamic, (Zone.captureActor zone (refOf actorRef)).Physics.Mobility)
    Assert.Equal(actorRef, str ((callOk shared &state "get_zone" """{"zone":"start"}""").GetProperty("zone")) "player")
    let clearedPlayer = callOk shared &state "set_player" """{"zone":"start","ref":null}"""
    Assert.True(boolOf clearedPlayer "changed")
    Assert.Equal(JsonValueKind.Null, clearedPlayer.GetProperty("player").ValueKind)
    let samePlayer = callOk shared &state "set_player" """{"zone":"start","ref":null}"""
    Assert.False(boolOf samePlayer "changed")
    Assert.Contains("requires an actor ref or null", callErr shared &state "set_player" (sprintf """{"zone":"start","ref":"%s"}""" wpRef))
    Assert.Contains("'ref' is required", callErr shared &state "set_player" """{"zone":"start"}""")
    do ignore (callOk shared &state "undo" "{}")
    Assert.Equal(actorRef, str ((callOk shared &state "get_zone" """{"zone":"start"}""").GetProperty("zone")) "player")

[<Fact>]
let ``environment parts are addressable, editable and epoch-scoped`` () =
    let shared, initial = withRoom ()
    let mutable state = initial
    let zone = GameplayState.activeZone state
    let layer = zone.Layers.[0]
    let partRefText = refString (partRef layer.PartEpoch 0u 0u)

    // A linked layer refuses part edits until made editable.
    Assert.Contains("linked", callErr shared &state "rename_entity" (sprintf """{"zone":"start","ref":"%s","name":"Nope"}""" partRefText))
    do Selection.makeLayerEditable shared &state layer.Id
    Assert.Equal(Editable, (GameplayState.activeZone state).Layers.[0].Link)

    let listed = callOk shared &state "list_entities" """{"zone":"start","kind":"part"}"""
    Assert.Equal(1, arrLen listed "entities")
    let listedPart = List.head (arrItems listed "entities")
    Assert.Equal(partRefText, str listedPart "ref")
    Assert.Equal("part", str listedPart "kind")
    Assert.Equal("wall", str listedPart "name")
    let part = (callOk shared &state "get_entity" (sprintf """{"zone":"start","ref":"%s"}""" partRefText)).GetProperty "entity"
    Assert.Equal("part", str part "kind")
    Assert.False(part.TryGetProperty("assetId") |> fst)
    Assert.Equal(0, intOf part "submeshIndex")
    Assert.Equal(1, intOf part "submeshCount")
    Assert.Equal("wall", str part "name")

    // Rename, flag, transform and duplicate the part.
    let depth = undoDepth state
    let renamed = callOk shared &state "rename_entity" (sprintf """{"zone":"start","ref":"%s","name":"Wall Renamed"}""" partRefText)
    Assert.True(boolOf renamed "changed")
    Assert.Equal(depth + 1, undoDepth state)
    let flags = callOk shared &state "set_entity_flags" (sprintf """{"zone":"start","ref":"%s","visible":false}""" partRefText)
    Assert.True(boolOf flags "changed")
    Assert.Equal(depth + 2, undoDepth state)
    let moved = callOk shared &state "set_transform" (sprintf """{"zone":"start","ref":"%s","position":{"x":4,"y":5,"z":6}}""" partRefText)
    Assert.True(boolOf moved "changed")
    Assert.Equal(depth + 3, undoDepth state)
    let dup = callOk shared &state "duplicate_entity" (sprintf """{"zone":"start","ref":"%s","name":"Wall Copy"}""" partRefText)
    let copyRef = str dup "ref"
    Assert.False(boolOf dup "persisted")
    Assert.Equal(depth + 4, undoDepth state)
    Assert.Equal(2u, layer.Parts.Count)
    Assert.Equal(Some (refOf copyRef), state.Editor.Selection)
    let copy = (callOk shared &state "get_entity" (sprintf """{"zone":"start","ref":"%s"}""" copyRef)).GetProperty "entity"
    Assert.Equal("Wall Copy", str copy "name")
    Assert.Equal("part", str copy "kind")
    Assert.False(boolOf (copy.GetProperty "flags") "visible")
    Assert.Equal(4.0f, copy.GetProperty("transform").GetProperty("position").GetProperty("x").GetSingle())
    let deleted = callOk shared &state "delete_entity" (sprintf """{"zone":"start","ref":"%s"}""" copyRef)
    Assert.True(boolOf deleted "changed")
    Assert.Equal(1u, layer.Parts.Count)

    // A second environment adds another layer with its own part epoch; older layers and refs stay live.
    do ignore (callOk shared &state "set_zone_environment" """{"zone":"start","assetId":"room"}""")
    let zone = GameplayState.activeZone state
    Assert.Equal(2, zone.LayerCount)
    Assert.NotEqual(zone.Layers.[0].PartEpoch, zone.Layers.[1].PartEpoch)
    Assert.Equal(1u, zone.Layers.[1].Parts.Count)
    do Selection.makeLayerEditable shared &state zone.Layers.[1].Id
    let secondPartRefText = refString (partRef zone.Layers.[1].PartEpoch 0u 0u)
    Assert.NotEqual(partRefText, secondPartRefText)
    let moved = callOk shared &state "set_transform" (sprintf """{"zone":"start","ref":"%s","position":{"x":1,"y":0,"z":0}}""" secondPartRefText)
    Assert.True(boolOf moved "changed")
    let deleted = callOk shared &state "delete_entity" (sprintf """{"zone":"start","ref":"%s"}""" secondPartRefText)
    Assert.True(boolOf deleted "changed")
    Assert.Equal(0u, zone.Layers.[1].Parts.Count)
    Assert.Equal(1u, zone.Layers.[0].Parts.Count)

[<Fact>]
let ``part motion definitions are read and written over MCP with validation and undo`` () =
    let shared, initial = withRoom ()
    let mutable state = initial
    let zone = GameplayState.activeZone state
    let layer = zone.Layers.[0]
    let partRefText = refString (partRef layer.PartEpoch 0u 0u)

    // Initially no definition: the part JSON carries a null motion and the layer count is zero.
    let initialEntity = (callOk shared &state "get_entity" (sprintf """{"zone":"start","ref":"%s"}""" partRefText)).GetProperty "entity"
    Assert.Equal(JsonValueKind.Null, initialEntity.GetProperty("motion").ValueKind)
    let initialZone = (callOk shared &state "get_zone" """{"zone":"start"}""").GetProperty "zone"
    Assert.Equal(JsonValueKind.Null, (List.head (arrItems initialZone "parts")).GetProperty("motion").ValueKind)
    let layerSummary () =
        let summary = List.head (arrItems (callOk shared &state "list_zones" "{}") "zones")
        List.head (arrItems summary "layers")
    Assert.Equal(0, intOf (layerSummary ()) "partMotionCount")

    // Slide on a linked resident layer: accepted as one step and readable from entity and zone JSON.
    let depth = undoDepth state
    let slideArgs = sprintf """{"zone":"start","ref":"%s","kind":"Slide","offset":{"x":0,"y":0,"z":1.5}}""" partRefText
    let setSlide = callOk shared &state "set_part_motion" slideArgs
    Assert.True(boolOf setSlide "changed")
    Assert.False(boolOf setSlide "persisted")
    Assert.Equal(depth + 1, undoDepth state)
    let slideMotion = (setSlide.GetProperty "entity").GetProperty "motion"
    Assert.Equal("Slide", str slideMotion "kind")
    assertNear 0.0001f 1.5f (slideMotion.GetProperty("offset").GetProperty("z").GetSingle())
    let readEntity = (callOk shared &state "get_entity" (sprintf """{"zone":"start","ref":"%s"}""" partRefText)).GetProperty "entity"
    Assert.Equal("Slide", str (readEntity.GetProperty "motion") "kind")
    let readZone = (callOk shared &state "get_zone" """{"zone":"start"}""").GetProperty "zone"
    let readPart = arrItems readZone "parts" |> List.find (fun p -> str p "ref" = partRefText)
    Assert.Equal("Slide", str (readPart.GetProperty "motion") "kind")
    Assert.Equal(1, intOf (layerSummary ()) "partMotionCount")

    // Re-applying the same definition changes nothing and records no step.
    let same = callOk shared &state "set_part_motion" slideArgs
    Assert.False(boolOf same "changed")
    Assert.Equal(depth + 1, undoDepth state)

    // Swing replaces the definition as one step; invalid payloads are refused.
    let swingArgs = sprintf """{"zone":"start","ref":"%s","kind":"Swing","axis":{"x":0,"y":1,"z":0},"degrees":-90}""" partRefText
    let setSwing = callOk shared &state "set_part_motion" swingArgs
    Assert.True(boolOf setSwing "changed")
    Assert.Equal(depth + 2, undoDepth state)
    let swingMotion = (setSwing.GetProperty "entity").GetProperty "motion"
    Assert.Equal("Swing", str swingMotion "kind")
    assertNear 0.0001f -90.0f (swingMotion.GetProperty("degrees").GetSingle())
    assertNear 0.0001f 1.0f (swingMotion.GetProperty("axis").GetProperty("y").GetSingle())
    let payload (body: string) = sprintf """{"zone":"start","ref":"%s",%s}""" partRefText body
    Assert.Contains("between -180 and 180", callErr shared &state "set_part_motion" (payload "\"kind\":\"Swing\",\"axis\":{\"x\":0,\"y\":1,\"z\":0},\"degrees\":180"))
    Assert.Contains("between -180 and 180", callErr shared &state "set_part_motion" (payload "\"kind\":\"Swing\",\"axis\":{\"x\":0,\"y\":1,\"z\":0},\"degrees\":270"))
    Assert.Contains("non-zero", callErr shared &state "set_part_motion" (payload "\"kind\":\"Slide\",\"offset\":{\"x\":0,\"y\":0,\"z\":0}"))
    Assert.Contains("'offset' is required", callErr shared &state "set_part_motion" (payload "\"kind\":\"Slide\""))
    Assert.Contains("'degrees' is required", callErr shared &state "set_part_motion" (payload "\"kind\":\"Swing\",\"axis\":{\"x\":0,\"y\":1,\"z\":0}"))
    Assert.Contains("unknown motion kind", callErr shared &state "set_part_motion" (payload "\"kind\":\"Spin\""))
    Assert.Equal(depth + 2, undoDepth state)

    // Clear with None, then undo/redo across the steps.
    let cleared = callOk shared &state "set_part_motion" (payload "\"kind\":\"None\"")
    Assert.True(boolOf cleared "changed")
    Assert.Equal(depth + 3, undoDepth state)
    Assert.Equal(JsonValueKind.Null, ((cleared.GetProperty "entity").GetProperty "motion").ValueKind)
    Assert.Equal(0, intOf (layerSummary ()) "partMotionCount")
    let clearAgain = callOk shared &state "set_part_motion" (payload "\"kind\":\"None\"")
    Assert.False(boolOf clearAgain "changed")
    Assert.Equal(depth + 3, undoDepth state)
    let motionNow () =
        (callOk shared &state "get_entity" (sprintf """{"zone":"start","ref":"%s"}""" partRefText)).GetProperty("entity").GetProperty("motion")
    do ignore (callOk shared &state "undo" "{}")
    Assert.Equal("Swing", str (motionNow ()) "kind")
    do ignore (callOk shared &state "undo" "{}")
    Assert.Equal("Slide", str (motionNow ()) "kind")
    do ignore (callOk shared &state "redo" "{}")
    Assert.Equal("Swing", str (motionNow ()) "kind")
    do ignore (callOk shared &state "redo" "{}")
    Assert.Equal(JsonValueKind.Null, (motionNow ()).ValueKind)

    // A non-part reference and a missing kind are refused.
    Assert.Contains("requires a part ref", callErr shared &state "set_part_motion" """{"zone":"start","ref":"actor:0:0:0","kind":"None"}""")
    Assert.Contains("kind", callErr shared &state "set_part_motion" (sprintf """{"zone":"start","ref":"%s"}""" partRefText))

[<Fact>]
let ``set_part_motion refuses an ambiguous part name and rename_entity propagates refusals`` () =
    // Two parts sharing one name make the target ambiguous and the intent unexecutable.
    let dupRoom =
        residentAsset "room" [| triangleSubmesh (); triangleSubmesh () |]
            [| environmentPart "wall" 0 1; environmentPart "wall" 1 1 |]
    let shared = headlessSharedWith (managerWith [] [ "crate", { crateAsset () with Name = "Crate" } ] [ "room", dupRoom ])
    let mutable state = headlessState ()
    do ignore (callOk shared &state "set_zone_environment" """{"zone":"start","assetId":"room"}""")
    let zone = GameplayState.activeZone state
    let layer = zone.Layers.[0]
    let firstRef = refString (partRef layer.PartEpoch 0u 0u)
    let depth = undoDepth state
    Assert.Contains("ambiguous", callErr shared &state "set_part_motion" (sprintf """{"zone":"start","ref":"%s","kind":"Slide","offset":{"x":1,"y":0,"z":0}}""" firstRef))
    Assert.Equal(depth, undoDepth state)

    // A refused rename reports an error outcome rather than success.
    let shared2, initial = withRoom ()
    let mutable state2 = initial
    let zone2 = GameplayState.activeZone state2
    let layer2 = zone2.Layers.[0]
    do Selection.makeLayerEditable shared2 &state2 layer2.Id
    let wallRef = refString (partRef layer2.PartEpoch 0u 0u)
    let dup = callOk shared2 &state2 "duplicate_entity" (sprintf """{"zone":"start","ref":"%s"}""" wallRef)
    let copyRef = str dup "ref"
    let copyName = str ((callOk shared2 &state2 "get_entity" (sprintf """{"zone":"start","ref":"%s"}""" copyRef)).GetProperty "entity") "name"
    Assert.Equal("wall (copy)", copyName)
    let depthRename = undoDepth state2
    Assert.Contains("already used", callErr shared2 &state2 "rename_entity" (sprintf """{"zone":"start","ref":"%s","name":"wall"}""" copyRef))
    Assert.Equal(depthRename, undoDepth state2)
    // A retained motion definition also blocks rename after the live part is deleted.
    do ignore (callOk shared2 &state2 "set_part_motion" (sprintf """{"zone":"start","ref":"%s","kind":"Slide","offset":{"x":0,"y":0,"z":1}}""" wallRef))
    do ignore (callOk shared2 &state2 "delete_entity" (sprintf """{"zone":"start","ref":"%s"}""" wallRef))
    let depthRetained = undoDepth state2
    Assert.Contains("already used", callErr shared2 &state2 "rename_entity" (sprintf """{"zone":"start","ref":"%s","name":"wall"}""" copyRef))
    Assert.Equal(depthRetained, undoDepth state2)

[<Fact>]
let ``zones expose ordered layers and MCP edits respect linked and capacity gates`` () =
    let shared, initial = fixture ()
    let mutable state = initial
    let first = callOk shared &state "set_zone_environment" """{"zone":"start","assetId":"room"}"""
    let firstId = intOf first "layerId"
    let second = callOk shared &state "set_zone_environment" """{"zone":"start","assetId":"room"}"""
    let secondId = intOf second "layerId"
    Assert.NotEqual(firstId, secondId)
    Assert.Equal("room", str second "environment")
    let zone = GameplayState.activeZone state
    Assert.Equal(2, zone.LayerCount)

    // Ordered layer JSON in the zone summary and detail, with states/settings/part counts.
    let summary = List.head (arrItems (callOk shared &state "list_zones" "{}") "zones")
    let layerItems = arrItems summary "layers"
    Assert.Equal(2, List.length layerItems)
    Assert.Equal(firstId, intOf layerItems.[0] "id")
    Assert.Equal(secondId, intOf layerItems.[1] "id")
    Assert.Equal("room", str layerItems.[0] "assetId")
    Assert.Equal("Resident", str layerItems.[0] "state")
    Assert.Equal("Linked", str layerItems.[0] "link")
    Assert.True(boolOf layerItems.[0] "visible")
    Assert.True(boolOf layerItems.[0] "collision")
    Assert.Equal(1, intOf layerItems.[0] "partCount")
    let zoneJson = (callOk shared &state "get_zone" """{"zone":"start"}""").GetProperty("zone")
    Assert.Equal(2, arrLen zoneJson "layers")
    Assert.Equal(2, arrLen zoneJson "parts")
    let listedParts = arrItems (callOk shared &state "list_entities" """{"zone":"start","kind":"part"}""") "entities"
    Assert.Equal(2, List.length listedParts)
    let firstRefText = str listedParts.[0] "ref"
    let secondRefText = str listedParts.[1] "ref"
    Assert.NotEqual(firstRefText, secondRefText)
    Assert.Equal(zone.Layers.[0].PartEpoch, (refOf firstRefText).Epoch)
    Assert.Equal(zone.Layers.[1].PartEpoch, (refOf secondRefText).Epoch)

    // Linked layer parts refuse MCP edits with a reason.
    for (tool, args) in
        [ "rename_entity", sprintf """{"zone":"start","ref":"%s","name":"nope"}""" firstRefText
          "set_transform", sprintf """{"zone":"start","ref":"%s","position":{"x":1,"y":0,"z":0}}""" firstRefText
          "set_entity_flags", sprintf """{"zone":"start","ref":"%s","visible":false}""" firstRefText
          "delete_entity", sprintf """{"zone":"start","ref":"%s"}""" firstRefText
          "duplicate_entity", sprintf """{"zone":"start","ref":"%s"}""" firstRefText ] do
        Assert.Contains("linked", callErr shared &state tool args)
    Assert.Equal(1u, zone.Layers.[0].Parts.Count)
    Assert.Equal("wall", (Zone.tryEntityAt zone (refOf firstRefText)).Value.Name)

    // Make editable: edits are now allowed.
    do Selection.makeLayerEditable shared &state zone.Layers.[0].Id
    let renamed = callOk shared &state "rename_entity" (sprintf """{"zone":"start","ref":"%s","name":"renamed"}""" firstRefText)
    Assert.True(boolOf renamed "changed")
    Assert.Equal("renamed", (Zone.tryEntityAt zone (refOf firstRefText)).Value.Name)

    // Capacity refusal on duplicate uses the owning layer's capacity and leaves it unchanged.
    let sample = (zone.Layers.[0].Parts.Get { Index = 0u; Generation = 0u }).State
    let baseLayer = Zone.createLayer zone "room" "small"
    let smallParts = SlotMap.SlotMap<Prop>(1u)
    do smallParts.Add({ State = sample; Physics = None; Renderer = Unchecked.defaultof<EnvironmentRender.EnvironmentRender>; Runtime = noPartRuntimePose }) |> ignore
    let smallLayer = { baseLayer with Link = Editable; Parts = smallParts }
    do Zone.installLayerNamed "start" zone state.Physics shared.Assets smallLayer
    let smallRef = partRef smallLayer.PartEpoch 0u 0u
    let beforeParts = (Zone.tryLayer zone smallLayer.Id).Value.Parts.Count
    let duplicateErr = callErr shared &state "duplicate_entity" (sprintf """{"zone":"start","ref":"%s"}""" (refString smallRef))
    Assert.Contains("capacity", duplicateErr)
    Assert.Equal(beforeParts, (Zone.tryLayer zone smallLayer.Id).Value.Parts.Count)

[<Fact>]
let ``layer JSON exposes loaded and MCP part edits respect the unloaded gate`` () =
    let shared, initial = fixture ()
    let mutable state = initial
    let created = callOk shared &state "set_zone_environment" """{"zone":"start","assetId":"room"}"""
    let layerId = uint32 (intOf created "layerId")
    let zone = GameplayState.activeZone state
    let summary = List.head (arrItems (callOk shared &state "list_zones" "{}") "zones")
    let firstLayer = List.head (arrItems summary "layers")
    Assert.True(boolOf firstLayer "loaded")

    do Selection.makeLayerEditable shared &state layerId
    let layer = (Zone.tryLayer zone layerId).Value
    let partText = refString (partRef layer.PartEpoch 0u 0u)
    do Zone.setLayerSettings zone state.Physics shared.Assets layerId { TestSupport.testLayerSettings with Streaming = Manual false }
    do Zone.reconcileLayers GameplayState.startZone zone state.Physics shared.Assets
    let summaryAfter = List.head (arrItems (callOk shared &state "list_zones" "{}") "zones")
    let layerAfter = List.head (arrItems summaryAfter "layers")
    Assert.False(boolOf layerAfter "loaded")
    Assert.Equal("Unloaded", str layerAfter "state")

    for (tool, args) in
        [ "rename_entity", sprintf """{"zone":"start","ref":"%s","name":"nope"}""" partText
          "set_transform", sprintf """{"zone":"start","ref":"%s","position":{"x":1,"y":0,"z":0}}""" partText
          "set_entity_flags", sprintf """{"zone":"start","ref":"%s","visible":false}""" partText
          "delete_entity", sprintf """{"zone":"start","ref":"%s"}""" partText
          "duplicate_entity", sprintf """{"zone":"start","ref":"%s"}""" partText ] do
        Assert.Contains("unloaded", callErr shared &state tool args)
    Assert.Equal(1u, (Zone.tryLayer zone layerId).Value.Parts.Count)
    Assert.Equal("wall", (Zone.tryEntityAt zone (refOf partText)).Value.Name)

[<Fact>]
let ``layer JSON exposes streaming runtime loaded and proximity settings and gates parts when unwanted`` () =
    let shared, initial = withRoom ()
    let mutable state = initial
    let zone = GameplayState.activeZone state
    let layer = zone.Layers.[0]
    let layerId = layer.Id
    do Selection.makeLayerEditable shared &state layerId
    let layerJson () =
        let summary = List.head (arrItems (callOk shared &state "list_zones" "{}") "zones")
        List.head (arrItems summary "layers")

    let manual = layerJson ()
    Assert.Equal("Manual", str manual "streaming")
    Assert.True(boolOf manual "loaded")
    Assert.Equal(JsonValueKind.Null, manual.GetProperty("proximity").ValueKind)

    let proximity = { LoadDistance = 3.0f; UnloadDistance = 5.0f; DwellSeconds = 1.5f }
    do Zone.setLayerSettings zone state.Physics shared.Assets layerId { TestSupport.testLayerSettings with Streaming = Proximity proximity }
    let proxied = layerJson ()
    Assert.Equal("Proximity", str proxied "streaming")
    Assert.True(boolOf proxied "loaded")
    let p = proxied.GetProperty("proximity")
    Assert.Equal(3.0f, p.GetProperty("loadDistance").GetSingle())
    Assert.Equal(5.0f, p.GetProperty("unloadDistance").GetSingle())
    Assert.Equal(1.5f, p.GetProperty("dwellSeconds").GetSingle())

    // The runtime wanted bit drives `loaded` and the part-edit refusal.
    let carried = (Zone.tryLayer zone layerId).Value
    zone.Layers.[0] <- { carried with Wanted = false }
    do Zone.reconcileLayers GameplayState.startZone zone state.Physics shared.Assets
    let unwanted = layerJson ()
    Assert.False(boolOf unwanted "loaded")
    Assert.Equal("Unloaded", str unwanted "state")
    let partText = refString (partRef carried.PartEpoch 0u 0u)
    Assert.Contains("unloaded", callErr shared &state "rename_entity" (sprintf """{"zone":"start","ref":"%s","name":"nope"}""" partText))

[<Fact>]
let ``set_layer_settings authors streaming and flags with defaults validation and undo`` () =
    let shared, initial = withRoom ()
    let mutable state = initial
    let zone = GameplayState.activeZone state
    let layerId = int zone.Layers.[0].Id
    let layerJson () =
        let summary = List.head (arrItems (callOk shared &state "list_zones" "{}") "zones")
        List.head (arrItems summary "layers")
    let depth0 = undoDepth state
    let proxied =
        callOk shared &state "set_layer_settings"
            (sprintf """{"zone":"start","layerId":%d,"streaming":{"mode":"Proximity","loadDistance":3,"unloadDistance":5,"dwellSeconds":1.5}}""" layerId)
    Assert.True(boolOf proxied "changed")
    Assert.False(boolOf proxied "persisted")
    Assert.Equal(depth0 + 1, undoDepth state)
    Assert.Equal("Proximity", str (layerJson ()) "streaming")
    let proximity () = (layerJson ()).GetProperty("proximity")
    Assert.Equal(3.0f, proximity().GetProperty("loadDistance").GetSingle())
    Assert.Equal(5.0f, proximity().GetProperty("unloadDistance").GetSingle())
    Assert.Equal(1.5f, proximity().GetProperty("dwellSeconds").GetSingle())

    // Partial edits keep the current mode and unspecified fields.
    let partial = callOk shared &state "set_layer_settings" (sprintf """{"zone":"start","layerId":%d,"streaming":{"loadDistance":4}}""" layerId)
    Assert.True(boolOf partial "changed")
    Assert.Equal(4.0f, proximity().GetProperty("loadDistance").GetSingle())
    Assert.Equal(5.0f, proximity().GetProperty("unloadDistance").GetSingle())
    Assert.Equal(1.5f, proximity().GetProperty("dwellSeconds").GetSingle())

    // Invalid values and mismatched fields are refused without a history step.
    let depthInvalid = undoDepth state
    Assert.Contains("at least load distance", callErr shared &state "set_layer_settings"
        (sprintf """{"zone":"start","layerId":%d,"streaming":{"mode":"Proximity","loadDistance":10,"unloadDistance":5}}""" layerId))
    Assert.Contains("non-negative", callErr shared &state "set_layer_settings"
        (sprintf """{"zone":"start","layerId":%d,"streaming":{"dwellSeconds":-1}}""" layerId))
    Assert.Contains("proximity fields require", callErr shared &state "set_layer_settings"
        (sprintf """{"zone":"start","layerId":%d,"streaming":{"mode":"Manual","loadDistance":2}}""" layerId))
    Assert.Equal(depthInvalid, undoDepth state)

    // Switching to Manual defaults loaded true; explicit loaded and visible edits share one step.
    let manual = callOk shared &state "set_layer_settings" (sprintf """{"zone":"start","layerId":%d,"streaming":{"mode":"Manual"}}""" layerId)
    Assert.True(boolOf manual "changed")
    Assert.Equal("Manual", str (layerJson ()) "streaming")
    Assert.Equal(JsonValueKind.Null, (layerJson ()).GetProperty("proximity").ValueKind)
    Assert.True(boolOf (layerJson ()) "loaded")
    let unloaded =
        callOk shared &state "set_layer_settings"
            (sprintf """{"zone":"start","layerId":%d,"streaming":{"mode":"Manual","loaded":false},"visible":false}""" layerId)
    Assert.True(boolOf unloaded "changed")
    Assert.False(boolOf (layerJson ()) "loaded")
    Assert.False(boolOf (layerJson ()) "visible")
    Assert.True(boolOf (layerJson ()) "collision")

    // No-op and unknown layer.
    let depthNoOp = undoDepth state
    let same = callOk shared &state "set_layer_settings" (sprintf """{"zone":"start","layerId":%d,"visible":false}""" layerId)
    Assert.False(boolOf same "changed")
    Assert.Equal(depthNoOp, undoDepth state)
    Assert.Contains("not present in zone", callErr shared &state "set_layer_settings"
        """{"zone":"start","layerId":999,"visible":true}""")

    // Undo unwinds the Manual toggle and the mode switch to the prior Proximity payload.
    do ignore (callOk shared &state "undo" "{}")
    Assert.Equal("Manual", str (layerJson ()) "streaming")
    Assert.True(boolOf (layerJson ()) "visible")
    do ignore (callOk shared &state "undo" "{}")
    Assert.Equal("Proximity", str (layerJson ()) "streaming")
    Assert.True(boolOf (layerJson ()) "visible")
    Assert.Equal(4.0f, proximity().GetProperty("loadDistance").GetSingle())

[<Fact>]
let ``layer rename placement link reset and removal tools mirror editor gates with one step each`` () =
    let shared, initial = withRoom ()
    let mutable state = initial
    let zone = GameplayState.activeZone state
    let layerId = int zone.Layers.[0].Id
    let layerJson () =
        let summary = List.head (arrItems (callOk shared &state "list_zones" "{}") "zones")
        List.head (arrItems summary "layers")
    let partRefText =
        str (List.head (arrItems (callOk shared &state "list_entities" """{"zone":"start","kind":"part"}""") "entities")) "ref"

    // Linked part edits are refused until the layer is made editable; a repeat is a no-op.
    Assert.Contains("linked", callErr shared &state "rename_entity" (sprintf """{"zone":"start","ref":"%s","name":"nope"}""" partRefText))
    let depth0 = undoDepth state
    let editable = callOk shared &state "make_layer_editable" (sprintf """{"zone":"start","layerId":%d}""" layerId)
    Assert.True(boolOf editable "changed")
    Assert.Equal("Editable", str (layerJson ()) "link")
    Assert.Equal(depth0 + 1, undoDepth state)
    let again = callOk shared &state "make_layer_editable" (sprintf """{"zone":"start","layerId":%d}""" layerId)
    Assert.False(boolOf again "changed")
    Assert.Equal(depth0 + 1, undoDepth state)
    Assert.True(boolOf (callOk shared &state "rename_entity" (sprintf """{"zone":"start","ref":"%s","name":"renamed"}""" partRefText)) "changed")

    // Rename trims, refuses blank and records one step only when the name changes.
    let depthRename = undoDepth state
    let renamed = callOk shared &state "rename_layer" (sprintf """{"zone":"start","layerId":%d,"name":"  Annex  "}""" layerId)
    Assert.True(boolOf renamed "changed")
    Assert.Equal("Annex", str (layerJson ()) "name")
    Assert.Equal(depthRename + 1, undoDepth state)
    Assert.False(boolOf (callOk shared &state "rename_layer" (sprintf """{"zone":"start","layerId":%d,"name":"Annex"}""" layerId)) "changed")
    Assert.Contains("must not be blank", callErr shared &state "rename_layer" (sprintf """{"zone":"start","layerId":%d,"name":"  "}""" layerId))

    // Placement is a partial edit; a non-uniform scale is refused without a step.
    let depthPlace = undoDepth state
    let moved = callOk shared &state "set_layer_placement" (sprintf """{"zone":"start","layerId":%d,"position":{"x":2,"y":0,"z":0}}""" layerId)
    Assert.True(boolOf moved "changed")
    Assert.Equal(2.0f, (layerJson ()).GetProperty("placement").GetProperty("position").GetProperty("x").GetSingle())
    Assert.Equal(depthPlace + 1, undoDepth state)
    Assert.Contains("uniform", callErr shared &state "set_layer_placement" (sprintf """{"zone":"start","layerId":%d,"scale":{"x":2,"y":1,"z":1}}""" layerId))
    Assert.Equal(depthPlace + 1, undoDepth state)
    Assert.False(boolOf (callOk shared &state "set_layer_placement" (sprintf """{"zone":"start","layerId":%d,"position":{"x":2,"y":0,"z":0}}""" layerId)) "changed")

    // Reset rebuilds the source layout, keeps placement/link, and refuses a linked layer.
    let reset = callOk shared &state "reset_layer" (sprintf """{"zone":"start","layerId":%d}""" layerId)
    Assert.True(boolOf reset "changed")
    let afterReset = layerJson ()
    Assert.Equal("Editable", str afterReset "link")
    Assert.Equal(2.0f, afterReset.GetProperty("placement").GetProperty("position").GetProperty("x").GetSingle())
    let second = callOk shared &state "set_zone_environment" """{"zone":"start","assetId":"room"}"""
    let secondId = intOf second "layerId"
    Assert.Contains("linked", callErr shared &state "reset_layer" (sprintf """{"zone":"start","layerId":%d}""" secondId))

    // Remove drops the layer, rejects later targets, and undo restores it.
    let depthRemove = undoDepth state
    let removed = callOk shared &state "remove_layer" (sprintf """{"zone":"start","layerId":%d}""" secondId)
    Assert.True(boolOf removed "changed")
    Assert.Equal(secondId, intOf removed "layerId")
    Assert.Equal(depthRemove + 1, undoDepth state)
    Assert.Equal(1, arrLen ((callOk shared &state "get_zone" """{"zone":"start"}""").GetProperty("zone")) "layers")
    Assert.Contains("not present in zone", callErr shared &state "remove_layer" (sprintf """{"zone":"start","layerId":%d}""" secondId))
    do ignore (callOk shared &state "undo" "{}")
    Assert.Equal(2, arrLen ((callOk shared &state "get_zone" """{"zone":"start"}""").GetProperty("zone")) "layers")

[<Fact>]
let ``reads may inspect any present zone while mutations require the active one`` () =
    let shared, initial = fixture ()
    let mutable state = initial
    let actorRef = str (callOk shared &state "spawn_actor" """{"zone":"start","assetId":"akane","name":"A"}""") "ref"
    do ignore (callOk shared &state "add_zone" """{"name":"B"}""")
    let depth = undoDepth state

    Assert.Equal(1, arrLen (callOk shared &state "list_entities" """{"zone":"start"}""") "entities")
    let ent = (callOk shared &state "get_entity" (sprintf """{"zone":"start","ref":"%s"}""" actorRef)).GetProperty "entity"
    Assert.Equal("A", str ent "name")
    Assert.Equal(1, arrLen ((callOk shared &state "get_zone" """{"zone":"start"}""").GetProperty "zone") "actors")

    let mutations =
        [ "spawn_actor", sprintf """{"zone":"start","assetId":"akane"}"""
          "rename_entity", sprintf """{"zone":"start","ref":"%s","name":"B"}""" actorRef
          "set_zone_light", """{"zone":"start","pitch":1}"""
          "delete_entity", sprintf """{"zone":"start","ref":"%s"}""" actorRef ]
    for (tool, arguments) in mutations do
        Assert.Contains("not the active zone", callErr shared &state tool arguments)
    Assert.Equal(depth, undoDepth state)
    Assert.Equal(1, arrLen (callOk shared &state "list_entities" """{"zone":"start"}""") "entities")
    Assert.Contains("not present", callErr shared &state "get_zone" """{"zone":"Nope"}""")
    Assert.Contains("not present", callErr shared &state "list_entities" """{"zone":"Nope"}""")

[<Fact>]
let ``the loopback host drives get_state, spawn_actor and undo through the frame queue`` () =
    let shared, initial = fixture ()
    let mutable state = initial
    let service = Mcp.Service.createDefault ()
    let port = freePort ()
    let host = Mcp.Server.start service port
    Assert.True(host.IsSome)
    try
        let client = clientFor port
        let stateResult = callThroughHost client service shared &state true "get_state" (args [])
        Assert.False(stateResult.IsError)
        let stateJson = toolText stateResult
        Assert.True(boolOf stateJson "ok")
        Assert.Equal("start", str (stateJson.GetProperty "state") "activeZone")

        let spawnResult =
            callThroughHost client service shared &state true "spawn_actor" (args [ "zone", box "start"; "assetId", box "akane"; "name", box "Hosted" ])
        Assert.False(spawnResult.IsError)
        let spawnJson = toolText spawnResult
        Assert.True(boolOf spawnJson "ok")
        let actorRef = str spawnJson "ref"
        Assert.Equal(1, undoDepth state)
        let zone = GameplayState.activeZone state
        Assert.Equal(1u, zone.Actors.Count)
        Assert.Equal("Hosted", (Zone.tryEntityAt zone (refOf actorRef)).Value.Name)

        let undoResult = callThroughHost client service shared &state true "undo" (args [])
        Assert.False(undoResult.IsError)
        let undoJson = toolText undoResult
        Assert.True(boolOf undoJson "changed")
        Assert.Equal(0, undoDepth state)
        Assert.Equal(0u, (GameplayState.activeZone state).Actors.Count)

        let cueRefResult = callThroughHost client service shared &state true "get_cue_reference" (args [])
        Assert.False(cueRefResult.IsError)
        let cueRefJson = toolText cueRefResult
        Assert.True(boolOf cueRefJson "ok")
        Assert.Equal(Mcp.Tools.cueReference, str cueRefJson "text")
        (client :> IAsyncDisposable).DisposeAsync().AsTask().GetAwaiter().GetResult()
    finally
        Mcp.Server.stop host.Value

// ══════ T010: US1 cue and advents ══════

[<Fact>]
let ``the screen cue reads and writes as s-syntax and refuses malformed or run-state text`` () =
    let shared, initial = fixture ()
    let mutable state = initial
    let initialCue = callOk shared &state "get_cue" "{}"
    Assert.False(boolOf initialCue "executing")
    Assert.Equal(Cue.Fin, Project.tryDecodeCue (str initialCue "cue") |> expectOk)
    Assert.Contains("takes either no arguments", callErr shared &state "get_cue" """{"zone":"start"}""")
    Assert.Contains("takes either no arguments", callErr shared &state "get_cue" """{"ref":"trigger:0:0:0"}""")

    let authoredText = Project.encodeCue (Cue.Print "hello")
    let depth = undoDepth state
    let set =
        callOk shared &state "set_cue" (sprintf """{"cue":%s}""" (JsonSerializer.Serialize authoredText))
    Assert.True(boolOf set "changed")
    Assert.False(boolOf set "persisted")
    Assert.False(boolOf set "executing")
    Assert.Equal(depth + 1, undoDepth state)
    Assert.Equal(Cue.Print "hello", state.Cue)
    let read = callOk shared &state "get_cue" "{}"
    Assert.Equal(authoredText, str read "cue")
    Assert.False(boolOf read "executing")

    // Malformed and run-state inputs are rejected without a step or a state change.
    let depth = undoDepth state
    Assert.Contains("invalid cue", callErr shared &state "set_cue" """{"cue":"not a cue"}""")
    Assert.Contains("'cue' is required", callErr shared &state "set_cue" "{}")
    let runText = Project.encodeCue (Cue.WaitState(2.0, 10.0))
    let runArg = sprintf """{"cue":%s}""" (JsonSerializer.Serialize runText)
    Assert.Contains("run-state", callErr shared &state "set_cue" runArg)
    let motionRunArg = sprintf """{"cue":%s}""" (JsonSerializer.Serialize (Project.encodeCue (Cue.PartMotionState("Open part", "start", 7UL))))
    Assert.Contains("run-state", callErr shared &state "set_cue" motionRunArg)
    Assert.Equal(depth, undoDepth state)
    Assert.Equal(Cue.Print "hello", state.Cue)

    // Reading a mid-run cue succeeds and reports executing; authored input replaces it as one step.
    state.Cue <- Cue.WaitState(2.0, 10.0)
    let executing = callOk shared &state "get_cue" "{}"
    Assert.True(boolOf executing "executing")
    Assert.True(boolOf ((callOk shared &state "get_state" "{}").GetProperty("state").GetProperty("cue")) "executing")
    let finArg = sprintf """{"cue":%s}""" (JsonSerializer.Serialize (Project.encodeCue Cue.Fin))
    let replaced = callOk shared &state "set_cue" finArg
    Assert.True(boolOf replaced "changed")
    Assert.False(boolOf replaced "executing")
    Assert.Equal(depth + 1, undoDepth state)
    Assert.True(state.Cue.IsFin)
    let after = callOk shared &state "get_cue" "{}"
    Assert.False(boolOf after "executing")
    do ignore (callOk shared &state "undo" "{}")
    Assert.True(boolOf (callOk shared &state "get_cue" "{}") "executing")
    do ignore (callOk shared &state "redo" "{}")
    Assert.False(boolOf (callOk shared &state "get_cue" "{}") "executing")

[<Fact>]
let ``trigger cues read and write as s-syntax with the same guards`` () =
    let shared, initial = fixture ()
    let mutable state = initial
    let trigRef = str (callOk shared &state "spawn_trigger" """{"zone":"start","name":"Zone"}""") "ref"
    let trigCue = Project.encodeCue (Cue.Exposit("hi", Dialogue.Kind.Dialogue))
    let depth = undoDepth state
    let set =
        callOk shared &state "set_trigger_cue"
            (sprintf """{"zone":"start","ref":"%s","event":"enter","cue":%s}""" trigRef (JsonSerializer.Serialize trigCue))
    Assert.True(boolOf set "changed")
    Assert.False(boolOf set "persisted")
    Assert.Equal(depth + 1, undoDepth state)
    let read = callOk shared &state "get_cue" (sprintf """{"zone":"start","ref":"%s","event":"enter"}""" trigRef)
    Assert.Equal(trigCue, str read "cue")
    Assert.False(boolOf read "executing")

    // An identical cue is a reported no-op: one step per accepted edit, zero for an unchanged value.
    let same = callOk shared &state "set_trigger_cue" (sprintf """{"zone":"start","ref":"%s","event":"enter","cue":%s}""" trigRef (JsonSerializer.Serialize trigCue))
    Assert.False(boolOf same "changed")
    Assert.Equal(depth + 1, undoDepth state)

    let depth = undoDepth state
    Assert.Contains("invalid cue", callErr shared &state "set_trigger_cue" (sprintf """{"zone":"start","ref":"%s","event":"enter","cue":"nope"}""" trigRef))
    let runText = Project.encodeCue (Cue.WaitState(1.0, 2.0))
    Assert.Contains(
        "run-state",
        callErr shared &state "set_trigger_cue"
            (sprintf """{"zone":"start","ref":"%s","event":"enter","cue":%s}""" trigRef (JsonSerializer.Serialize runText)))
    Assert.Contains(
        "run-state",
        callErr shared &state "set_trigger_cue"
            (sprintf """{"zone":"start","ref":"%s","event":"enter","cue":%s}""" trigRef (JsonSerializer.Serialize (Project.encodeCue (Cue.PartMotionState("Open part", "start", 7UL))))))
    Assert.Equal(depth, undoDepth state)
    Assert.Contains("requires a trigger", callErr shared &state "set_trigger_cue" """{"zone":"start","ref":"actor:0:0:0","event":"enter","cue":"Fin"}""")
    Assert.Contains("not live", callErr shared &state "set_trigger_cue" """{"zone":"start","ref":"trigger:5:0:0","event":"enter","cue":"Fin"}""")
    Assert.Contains("requires a trigger", callErr shared &state "get_cue" """{"zone":"start","ref":"actor:0:0:0","event":"enter"}""")

    // A trigger cue read on a non-active zone works; its write is refused.
    do ignore (callOk shared &state "add_zone" """{"name":"B"}""")
    let readOther = callOk shared &state "get_cue" (sprintf """{"zone":"start","ref":"%s","event":"enter"}""" trigRef)
    Assert.Equal(trigCue, str readOther "cue")
    Assert.Contains("not the active zone", callErr shared &state "set_trigger_cue" (sprintf """{"zone":"start","ref":"%s","event":"enter","cue":"Fin"}""" trigRef))

[<Fact>]
let ``part motion cues are authored and round-trip over MCP through undo and redo`` () =
    let shared, initial = fixture ()
    let mutable state = initial
    let openCue = Cue.OpenPart("start", "Midori School", "door01_1.001", 0.5)
    let openText = Project.encodeCue openCue
    let depth = undoDepth state
    let set = callOk shared &state "set_cue" (sprintf """{"cue":%s}""" (JsonSerializer.Serialize openText))
    Assert.True(boolOf set "changed")
    Assert.Equal(depth + 1, undoDepth state)
    Assert.Equal(openText, str (callOk shared &state "get_cue" "{}") "cue")
    Assert.Equal(describe openCue, describe state.Cue)
    do ignore (callOk shared &state "undo" "{}")
    Assert.True(state.Cue.IsFin)
    do ignore (callOk shared &state "redo" "{}")
    Assert.Equal(openText, str (callOk shared &state "get_cue" "{}") "cue")

    // Hinged leaves use Parallel; trigger cues round-trip the close and openness forms too.
    let trigRef = str (callOk shared &state "spawn_trigger" """{"zone":"start","name":"Door"}""") "ref"
    let hinged = Cue.Parallel(Cue.OpenPart("start", "Midori School", "door04_door1.001", 0.5), Cue.OpenPart("start", "Midori School", "door04_door2.001", 0.5))
    let hingedText = Project.encodeCue hinged
    let setTrigger = callOk shared &state "set_trigger_cue" (sprintf """{"zone":"start","ref":"%s","event":"enter","cue":%s}""" trigRef (JsonSerializer.Serialize hingedText))
    Assert.True(boolOf setTrigger "changed")
    Assert.Equal(hingedText, str (callOk shared &state "get_cue" (sprintf """{"zone":"start","ref":"%s","event":"enter"}""" trigRef)) "cue")
    let closedText = Project.encodeCue (Cue.ClosePart("start", "Midori School", "door04_door1.001", 0.5))
    do ignore (callOk shared &state "set_trigger_cue" (sprintf """{"zone":"start","ref":"%s","event":"exit","cue":%s}""" trigRef (JsonSerializer.Serialize closedText)))
    Assert.Equal(closedText, str (callOk shared &state "get_cue" (sprintf """{"zone":"start","ref":"%s","event":"exit"}""" trigRef)) "cue")
    let opennessText = Project.encodeCue (Cue.SetPartOpenness("start", "Midori School", "door01_1.001", 0.25, 1.25))
    do ignore (callOk shared &state "set_cue" (sprintf """{"cue":%s}""" (JsonSerializer.Serialize opennessText)))
    Assert.Equal(opennessText, str (callOk shared &state "get_cue" "{}") "cue")

[<Fact>]
let ``adventure flags add, list and remove by exact name with one step each`` () =
    let shared, initial = fixture ()
    let mutable state = initial
    Assert.Empty(arrStrings (callOk shared &state "list_advents" "{}") "advents")
    Assert.Equal(0, undoDepth state)
    let added = callOk shared &state "add_advent" """{"name":"  MetAiko  "}"""
    Assert.True(boolOf added "changed")
    Assert.False(boolOf added "persisted")
    Assert.Equal("MetAiko", str added "name")
    Assert.Equal(1, undoDepth state)
    Assert.Equal<string list>([ "MetAiko" ], arrStrings (callOk shared &state "list_advents" "{}") "advents")
    Assert.True(Prime.OSet.contains "MetAiko" shared.Advents)
    Assert.Contains("already present", callErr shared &state "add_advent" """{"name":"MetAiko"}""")
    Assert.Contains("must not be blank", callErr shared &state "add_advent" """{"name":"   "}""")

    // Matching is exact; a different case is a different flag.
    do ignore (callOk shared &state "add_advent" """{"name":"metaiko"}""")
    Assert.Equal<string list>([ "MetAiko"; "metaiko" ], arrStrings (callOk shared &state "list_advents" "{}") "advents")
    Assert.Equal(2, undoDepth state)
    Assert.Equal<string list>([ "MetAiko"; "metaiko" ], arrStrings ((callOk shared &state "get_state" "{}").GetProperty("state")) "advents")

    let depth = undoDepth state
    let removed = callOk shared &state "remove_advent" """{"name":" MetAiko "}"""
    Assert.True(boolOf removed "changed")
    Assert.False(boolOf removed "persisted")
    Assert.Equal(depth + 1, undoDepth state)
    Assert.False(Prime.OSet.contains "MetAiko" shared.Advents)
    Assert.Contains("not present", callErr shared &state "remove_advent" """{"name":"MetAiko"}""")
    do ignore (callOk shared &state "undo" "{}")
    Assert.True(Prime.OSet.contains "MetAiko" shared.Advents)
    do ignore (callOk shared &state "redo" "{}")
    Assert.False(Prime.OSet.contains "MetAiko" shared.Advents)

// ══════ T016: US2 scenarios ══════

let private scenarioText () : string =
    Project.encodeContents (scenarioContents ())

let private setContentsArgs (name: string) (text: string) : string =
    sprintf """{"name":%s,"contents":%s}""" (JsonSerializer.Serialize name) (JsonSerializer.Serialize text)

[<Fact>]
let ``scenarios list and read, including unregistered entries, without changing history`` () =
    let shared, initial = fixture ()
    let mutable state = initial
    Assert.Empty(arrItems (callOk shared &state "list_scenarios" "{}") "scenarios")
    let added = callOk shared &state "add_scenario" """{"name":"  Intro  "}"""
    Assert.True(boolOf added "changed")
    Assert.True(boolOf added "persisted")
    Assert.Equal("Intro", str added "name")
    Assert.Equal(1, undoDepth state)
    Assert.True(ScenarioRegistry.exists "Intro" state.Scenarios)
    Assert.True((ScenarioRegistry.tryContents "Intro" state.Scenarios).IsNone)

    let listed = arrItems (callOk shared &state "list_scenarios" "{}") "scenarios"
    Assert.Equal(1, List.length listed)
    Assert.Equal("Intro", str (List.head listed) "name")
    Assert.False(boolOf (List.head listed) "registered")
    Assert.Equal(0, intOf (List.head listed) "zoneCount")

    let read = callOk shared &state "get_scenario" """{"name":"Intro"}"""
    Assert.Equal("Intro", str read "name")
    Assert.False(boolOf read "registered")
    Assert.False(read.TryGetProperty("contents") |> fst)
    Assert.Contains("does not exist", callErr shared &state "get_scenario" """{"name":"Nope"}""")
    Assert.Contains("must not be blank", callErr shared &state "get_scenario" """{"name":"  "}""")
    Assert.Contains("already exists", callErr shared &state "add_scenario" """{"name":"Intro"}""")
    Assert.Contains("must not be blank", callErr shared &state "add_scenario" """{"name":"   "}""")
    Assert.Equal(1, undoDepth state)

    let depth = undoDepth state
    do ignore (callOk shared &state "list_scenarios" "{}")
    do ignore (callOk shared &state "get_scenario" """{"name":"Intro"}""")
    Assert.Equal(depth, undoDepth state)

[<Fact>]
let ``set_scenario_contents creates or replaces in place and rejects invalid fragments`` () =
    let shared, initial = fixture ()
    let mutable state = initial
    let contents = scenarioContents ()
    let text = scenarioText ()
    do ignore (callOk shared &state "add_scenario" """{"name":"First"}""")
    let depth = undoDepth state
    let set = callOk shared &state "set_scenario_contents" (setContentsArgs "Second" text)
    Assert.True(boolOf set "changed")
    Assert.True(boolOf set "persisted")
    Assert.Equal("Second", str set "name")
    Assert.Equal(1, intOf set "zoneCount")
    Assert.Equal(depth + 1, undoDepth state)
    Assert.Equal<string list>([ "First"; "Second" ], ScenarioRegistry.names state.Scenarios)
    let read = callOk shared &state "get_scenario" """{"name":"Second"}"""
    Assert.True(boolOf read "registered")
    Assert.Equal(text, str read "contents")
    Assert.Equal(contents, Project.tryDecodeContents (str read "contents") |> expectOk)

    // Replacing an existing entry keeps its place in the authored order.
    let modified = { contents with Cue = Cue.Wait 2.0 }
    let replaced = callOk shared &state "set_scenario_contents" (setContentsArgs "First" (Project.encodeContents modified))
    Assert.True(boolOf replaced "changed")
    Assert.Equal<string list>([ "First"; "Second" ], ScenarioRegistry.names state.Scenarios)
    Assert.Equal(Some modified, ScenarioRegistry.tryContents "First" state.Scenarios)

    // Malformed, run-state and out-of-range fragments leave the library unchanged.
    let depth = undoDepth state
    let snapshot = Project.encode state.Shaders state.DefaultActorShader state.Scenarios
    Assert.Contains("invalid scenario contents", callErr shared &state "set_scenario_contents" (setContentsArgs "First" "not contents"))
    let runContents = { contents with Cue = Cue.WaitState(1.0, 2.0) }
    Assert.Contains("run-state cue", callErr shared &state "set_scenario_contents" (setContentsArgs "First" (Project.encodeContents runContents)))
    let badZone =
        { Map.find "start" contents.Zones with
            Actors = [| { (Map.find "start" contents.Zones).Actors.[0] with Physics = { dynamicPhysics with Mass = 1000.0f } } |] }
    let badContents = { contents with Zones = Map.ofList [ "start", badZone ] }
    Assert.Contains("invalid scenario contents", callErr shared &state "set_scenario_contents" (setContentsArgs "First" (Project.encodeContents badContents)))
    Assert.Equal(depth, undoDepth state)
    Assert.Equal(snapshot, Project.encode state.Shaders state.DefaultActorShader state.Scenarios)
    Assert.Contains("must not be blank", callErr shared &state "set_scenario_contents" (setContentsArgs "   " text))

[<Fact>]
let ``clearing, deleting and registering scenarios follow the library rules`` () =
    let shared, initial = fixture ()
    let mutable state = initial
    let text = scenarioText ()
    do ignore (callOk shared &state "set_scenario_contents" (setContentsArgs "Intro" text))
    Assert.True(boolOf (callOk shared &state "get_scenario" """{"name":"Intro"}""") "registered")

    // Clear keeps the name but removes contents; unregistered and absent names error.
    let depth = undoDepth state
    let cleared = callOk shared &state "clear_scenario" """{"name":"Intro"}"""
    Assert.True(boolOf cleared "changed")
    Assert.True(boolOf cleared "persisted")
    Assert.Equal(depth + 1, undoDepth state)
    Assert.True(ScenarioRegistry.exists "Intro" state.Scenarios)
    Assert.True((ScenarioRegistry.tryContents "Intro" state.Scenarios).IsNone)
    Assert.Contains("not registered", callErr shared &state "clear_scenario" """{"name":"Intro"}""")
    Assert.Contains("does not exist", callErr shared &state "clear_scenario" """{"name":"Nope"}""")
    Assert.Equal(depth + 1, undoDepth state)
    do ignore (callOk shared &state "undo" "{}")
    Assert.True((ScenarioRegistry.tryContents "Intro" state.Scenarios).IsSome)
    do ignore (callOk shared &state "redo" "{}")

    // Delete removes an unregistered name; absent names error.
    let depth = undoDepth state
    let deleted = callOk shared &state "delete_scenario" """{"name":"Intro"}"""
    Assert.True(boolOf deleted "changed")
    Assert.True(boolOf deleted "persisted")
    Assert.Equal(depth + 1, undoDepth state)
    Assert.False(ScenarioRegistry.exists "Intro" state.Scenarios)
    Assert.Contains("does not exist", callErr shared &state "delete_scenario" """{"name":"Intro"}""")
    do ignore (callOk shared &state "undo" "{}")
    Assert.True(ScenarioRegistry.exists "Intro" state.Scenarios)

    // Register captures all present zones and the screen cue under an existing name.
    do ignore (callOk shared &state "spawn_actor" """{"zone":"start","assetId":"akane","name":"Hero","shader":"Anime"}""")
    let cueText = Project.encodeCue (Cue.Print "registered")
    do ignore (callOk shared &state "set_cue" (sprintf """{"cue":%s}""" (JsonSerializer.Serialize cueText)))
    do ignore (callOk shared &state "add_scenario" """{"name":"Scene"}""")
    let depth = undoDepth state
    let registered = callOk shared &state "register_scenario" """{"name":"Scene"}"""
    Assert.True(boolOf registered "changed")
    Assert.True(boolOf registered "persisted")
    Assert.Equal(1, intOf registered "zoneCount")
    Assert.Equal(depth + 1, undoDepth state)
    let read = callOk shared &state "get_scenario" """{"name":"Scene"}"""
    Assert.True(boolOf read "registered")
    let decoded = Project.tryDecodeContents (str read "contents") |> expectOk
    let zone = Map.find "start" decoded.Zones
    Assert.Equal(1, Array.length zone.Actors)
    Assert.Equal("Hero", zone.Actors.[0].Base.Name)
    Assert.Equal(Cue.Print "registered", decoded.Cue)
    do ignore (callOk shared &state "undo" "{}")
    Assert.False(boolOf (callOk shared &state "get_scenario" """{"name":"Scene"}""") "registered")
    do ignore (callOk shared &state "redo" "{}")
    Assert.True(boolOf (callOk shared &state "get_scenario" """{"name":"Scene"}""") "registered")

    // Register is refused while the screen cue is mid-run, leaving the library alone.
    let depth = undoDepth state
    let snapshot = Project.encode state.Shaders state.DefaultActorShader state.Scenarios
    state.Cue <- Cue.WaitState(1.0, 2.0)
    Assert.Contains("still running", callErr shared &state "register_scenario" """{"name":"Scene"}""")
    Assert.Equal(depth, undoDepth state)
    Assert.Equal(snapshot, Project.encode state.Shaders state.DefaultActorShader state.Scenarios)
    state.Cue <- Cue.Fin
    Assert.Contains("does not exist", callErr shared &state "register_scenario" """{"name":"Nope"}""")

[<Fact>]
let ``set_scenario_contents rejects a scenario whose shader reference cannot be reopened`` () =
    withTempDir (fun _ ->
        let shared, initial = fixture ()
        let mutable state = initial
        do ignore (callOk shared &state "add_scenario" """{"name":"Broken"}""")
        let layer : ZoneTemplate.LayerTemplate =
            { Name = "a"; AssetId = "room"; Placement = transformIdentity
              Settings = { TestSupport.testLayerSettings with Shader = Surface.staticShaderOnly "UnknownShader" }
              Link = Linked; Parts = [||]; PartMotions = Map.empty }
        let zone : ScenarioZone.ScenarioZone =
            { Staging = { ZoneTemplate.empty with Layers = [| layer |] }
              Actors = [||]; Waypoints = [||]; Triggers = [||] }
        let contents : ScenarioRegistry.ScenarioContents = { Zones = Map.ofList [ "start", zone ]; Cue = Cue.Fin }
        Project.persistFrame state.Project 0.0 state.Shaders state.DefaultActorShader state.Scenarios
        let beforeFile = File.ReadAllText Project.projectPath
        let beforeLibrary = Project.encode state.Shaders state.DefaultActorShader state.Scenarios
        let depth = undoDepth state
        let error = callErr shared &state "set_scenario_contents" (setContentsArgs "Broken" (Project.encodeContents contents))
        Assert.Contains("UnknownShader", error)
        Assert.Equal(depth, undoDepth state)
        Assert.Equal(beforeLibrary, Project.encode state.Shaders state.DefaultActorShader state.Scenarios)
        Project.persistFrame state.Project 0.0 state.Shaders state.DefaultActorShader state.Scenarios
        Assert.Equal(beforeFile, File.ReadAllText Project.projectPath))

[<Fact>]
let ``set_scenario_contents validates texture geometry eligibility and availability`` () =
    withTempDir (fun _ ->
        let shared, initial = fixture ()
        let mutable state = initial
        let textures =
            match TextureLibrary.tryCreate "Meadow" "textures/grass.png" None None None None TextureLibrary.empty with
            | Ok value -> value
            | Error reason -> failwith reason
        state.Textures <- textures
        let definition : ShaderLibrary.ShaderDefinition =
            { Name = "TexturedGround"
              Program = TestSupport.standardProgram (TestSupport.layeredSurface (Surface.ProjectBase { Resource = "Meadow"; TileMetres = 1.0f }) Map.empty [||] None None) }
        state.Shaders <-
            match ShaderLibrary.tryAddDefinition definition state.Shaders with
            | Ok value -> value
            | Error reason -> failwith reason
        let baseSub = triangleSubmesh ()
        let blendedSub = { baseSub with Material = { baseSub.Material with AlphaMode = Gltf.Blend } }
        shared.Assets.Environments.["blendroom"] <-
            residentAsset "blendroom" [| blendedSub |] [| environmentPart "wall" 0 1 |]
        let contentsWith (assetId: string) : ScenarioRegistry.ScenarioContents =
            let layer : ZoneTemplate.LayerTemplate =
                { Name = "a"; AssetId = assetId; Placement = transformIdentity
                  Settings = { TestSupport.testLayerSettings with Shader = Surface.staticShaderOnly "TexturedGround" }
                  Link = Linked; Parts = [||]; PartMotions = Map.empty }
            let zone : ScenarioZone.ScenarioZone =
                { Staging = { ZoneTemplate.empty with Layers = [| layer |] }
                  Actors = [||]; Waypoints = [||]; Triggers = [||] }
            { Zones = Map.ofList [ "start", zone ]; Cue = Cue.Fin }
        do ignore (callOk shared &state "add_scenario" "{\"name\":\"Scene\"}")
        let depth = undoDepth state
        let snapshot = Project.encode state.Shaders state.DefaultActorShader state.Scenarios
        let blendedError = callErr shared &state "set_scenario_contents" (setContentsArgs "Scene" (Project.encodeContents (contentsWith "blendroom")))
        Assert.Contains("opaque static geometry", blendedError)
        Assert.Equal(depth, undoDepth state)
        Assert.Equal(snapshot, Project.encode state.Shaders state.DefaultActorShader state.Scenarios)
        let notReadyError = callErr shared &state "set_scenario_contents" (setContentsArgs "Scene" (Project.encodeContents (contentsWith "room")))
        Assert.Contains("not ready", notReadyError)
        Assert.Equal(depth, undoDepth state)
        Assert.Equal(snapshot, Project.encode state.Shaders state.DefaultActorShader state.Scenarios)
        state.TextureStore.Statuses <-
            Map.ofList [ "Meadow", ProjectTextures.Unavailable [ (TextureLibrary.Albedo, "textures/grass.png", "missing") ] ]
        let unavailableError = callErr shared &state "set_scenario_contents" (setContentsArgs "Scene" (Project.encodeContents (contentsWith "room")))
        Assert.Contains("missing", unavailableError)
        let slotContents : ScenarioRegistry.ScenarioContents =
            let prop : PropState =
                { Base = entity "glass"
                  AssetId = Some "crate"
                  SubmeshIndex = 0
                  SubmeshCount = 1
                  Surfaces =
                    { Whole = Some (TestSupport.testAssignment "Standard")
                      Slots = [| { Surface.MaterialIndex = 0; Assignment = TestSupport.testAssignment "TexturedGround" } |] }
                  Paints = Map.empty }
            let zone : ScenarioZone.ScenarioZone =
                { Staging = { ZoneTemplate.empty with Props = [| prop |] }
                  Actors = [||]; Waypoints = [||]; Triggers = [||] }
            { Zones = Map.ofList [ "start", zone ]; Cue = Cue.Fin }
        let slotError = callErr shared &state "set_scenario_contents" (setContentsArgs "Scene" (Project.encodeContents slotContents))
        Assert.Contains("zone 'start'", slotError)
        Assert.Contains("slot 0", slotError)
        Assert.Contains("missing", slotError)
        Assert.Equal(depth, undoDepth state)
        Assert.Equal(snapshot, Project.encode state.Shaders state.DefaultActorShader state.Scenarios)
        let readyBinding : ProjectTextures.Binding =
            { Bindings = [||]; NormalMode = 0.0f; HasEmissive = false; HasRoughness = false; HasMetallic = false }
        state.TextureStore.Statuses <- Map.ofList [ "Meadow", ProjectTextures.Ready readyBinding ]
        do ignore (callOk shared &state "set_scenario_contents" (setContentsArgs "Scene" (Project.encodeContents (contentsWith "room"))))
        Assert.True((ScenarioRegistry.tryContents "Scene" state.Scenarios).IsSome))

[<Fact>]
let ``register_scenario refuses an unselected layer and leaves the manifest unchanged`` () =
    withTempDir (fun _ ->
        let shared, initial = fixture ()
        let mutable state = initial
        let staged = callOk shared &state "set_zone_environment" """{"zone":"start","assetId":"room"}"""
        let layerId = uint32 (intOf staged "layerId")
        do ignore (callOk shared &state "add_scenario" """{"name":"Scene"}""")
        Project.persistFrame state.Project 0.0 state.Shaders state.DefaultActorShader state.Scenarios
        let beforeFile = File.ReadAllText Project.projectPath
        let depth = undoDepth state
        let snapshot = Project.encode state.Shaders state.DefaultActorShader state.Scenarios
        let refused = callErr shared &state "register_scenario" """{"name":"Scene"}"""
        Assert.Contains("no shader definition selected", refused)
        Assert.Equal(depth, undoDepth state)
        Assert.Equal(snapshot, Project.encode state.Shaders state.DefaultActorShader state.Scenarios)
        Project.persistFrame state.Project 0.0 state.Shaders state.DefaultActorShader state.Scenarios
        Assert.Equal(beforeFile, File.ReadAllText Project.projectPath)
        let zone = GameplayState.activeZone state
        let layer = (Zone.tryLayer zone layerId).Value
        do Zone.setLayerSettings zone state.Physics shared.Assets layerId { layer.Settings with Shader = Surface.staticShaderOnly "Standard" }
        let registered = callOk shared &state "register_scenario" """{"name":"Scene"}"""
        Assert.True(boolOf registered "changed")
        let decoded = Project.tryDecodeContents (str (callOk shared &state "get_scenario" """{"name":"Scene"}""") "contents") |> expectOk
        Assert.Equal(Some (Surface.StaticShaderReference "Standard"), (Map.find "start" decoded.Zones).Staging.Layers.[0].Settings.Shader.Shader))

[<Fact>]
let ``forking materialises a registered scenario and refuses when a zone is full`` () =
    let shared, initial = fixture ()
    let mutable state = initial
    do ignore (callOk shared &state "set_scenario_contents" (setContentsArgs "Intro" (scenarioText ())))
    let depth = undoDepth state
    let forked = callOk shared &state "fork_scenario" """{"name":"Intro"}"""
    Assert.True(boolOf forked "changed")
    Assert.False(boolOf forked "persisted")
    Assert.Equal(depth + 1, undoDepth state)
    let zone = GameplayState.activeZone state
    Assert.Equal(1u, zone.Actors.Count)
    Assert.Equal("Hero", (Zone.tryEntityAt zone (actorRef 0u 0u)).Value.Name)
    Assert.Equal(Cue.Print "scenario", state.Cue)

    do ignore (callOk shared &state "undo" "{}")
    Assert.Equal(0u, (GameplayState.activeZone state).Actors.Count)
    Assert.True(state.Cue.IsFin)
    do ignore (callOk shared &state "redo" "{}")
    Assert.Equal(1u, (GameplayState.activeZone state).Actors.Count)

    do ignore (callOk shared &state "add_scenario" """{"name":"Draft"}""")
    Assert.Contains("not registered", callErr shared &state "fork_scenario" """{"name":"Draft"}""")
    Assert.Contains("does not exist", callErr shared &state "fork_scenario" """{"name":"Nope"}""")

    let zone = GameplayState.activeZone state
    for _ in 1 .. int zone.Actors.Capacity - int zone.Actors.Count do ignore (zone.Actors.Add(actor "fill"))
    let depth = undoDepth state
    let actorsBefore = zone.Actors.Count
    let cueBefore = state.Cue
    let diagnosticsBefore = Diagnostics.errorCount ()
    Assert.Contains("could not be forked", callErr shared &state "fork_scenario" """{"name":"Intro"}""")
    Assert.Equal(diagnosticsBefore, Diagnostics.errorCount ())
    Assert.Equal(depth, undoDepth state)
    Assert.Equal(actorsBefore, zone.Actors.Count)
    Assert.Equal(cueBefore, state.Cue)

[<Fact>]
let ``scenario library edits auto-persist to the manifest and undo/redo keeps it current`` () =
    withTempDir (fun _ ->
        let shared, initial = fixture ()
        let mutable state = initial
        let contents = scenarioContents ()
        let text = scenarioText ()
        do ignore (callOk shared &state "add_scenario" """{"name":"Intro"}""")
        Project.persistFrame state.Project 0.0 state.Shaders state.DefaultActorShader state.Scenarios
        Assert.True(File.Exists Project.projectPath)
        Assert.Contains("Intro", File.ReadAllText Project.projectPath)

        do ignore (callOk shared &state "set_scenario_contents" (setContentsArgs "Intro" text))
        Project.persistFrame state.Project 0.0 state.Shaders state.DefaultActorShader state.Scenarios
        Assert.Equal(Some contents, ScenarioRegistry.tryContents "Intro" ((Project.loadFrom Project.projectPath).Scenarios))

        // Undo/redo of a library step is written too: the manifest always matches the running library.
        do ignore (callOk shared &state "undo" "{}")
        Project.persistFrame state.Project 0.0 state.Shaders state.DefaultActorShader state.Scenarios
        Assert.True((ScenarioRegistry.tryContents "Intro" ((Project.loadFrom Project.projectPath).Scenarios)).IsNone)
        do ignore (callOk shared &state "redo" "{}")
        Project.persistFrame state.Project 0.0 state.Shaders state.DefaultActorShader state.Scenarios
        Assert.Equal(Some contents, ScenarioRegistry.tryContents "Intro" ((Project.loadFrom Project.projectPath).Scenarios))

        let cleared = callOk shared &state "clear_scenario" """{"name":"Intro"}"""
        Assert.True(boolOf cleared "persisted")
        Project.persistFrame state.Project 0.0 state.Shaders state.DefaultActorShader state.Scenarios
        let afterClear = (Project.loadFrom Project.projectPath).Scenarios
        Assert.True(ScenarioRegistry.exists "Intro" afterClear)
        Assert.True((ScenarioRegistry.tryContents "Intro" afterClear).IsNone)
        do ignore (callOk shared &state "undo" "{}")
        Project.persistFrame state.Project 0.0 state.Shaders state.DefaultActorShader state.Scenarios
        Assert.Equal(Some contents, ScenarioRegistry.tryContents "Intro" ((Project.loadFrom Project.projectPath).Scenarios))

        let deleted = callOk shared &state "delete_scenario" """{"name":"Intro"}"""
        Assert.True(boolOf deleted "persisted")
        Project.persistFrame state.Project 0.0 state.Shaders state.DefaultActorShader state.Scenarios
        Assert.False(ScenarioRegistry.exists "Intro" ((Project.loadFrom Project.projectPath).Scenarios))
        do ignore (callOk shared &state "undo" "{}")
        Project.persistFrame state.Project 0.0 state.Shaders state.DefaultActorShader state.Scenarios
        Assert.Equal(Some contents, ScenarioRegistry.tryContents "Intro" ((Project.loadFrom Project.projectPath).Scenarios))

        let depth = undoDepth state
        do ignore (callOk shared &state "list_scenarios" "{}")
        do ignore (callOk shared &state "get_scenario" """{"name":"Intro"}""")
        Assert.Equal(depth, undoDepth state))

// ══════ T019: US3 assets, cue reference, diagnostics and resources ══════

[<Fact>]
let ``the asset catalogue lists actors, clips, morphs, portraits and named assets`` () =
    let shared, initial = fixture ()
    let mutable state = initial
    let root = callOk shared &state "list_assets" "{}"
    let assets = root.GetProperty "assets"
    let actors = arrItems assets "actors"
    Assert.Equal<string list>([ "akane"; "yuki" ], actors |> List.map (fun a -> str a "id"))
    let akane = actors |> List.find (fun a -> str a "id" = "akane")
    Assert.Equal("Akane", str akane "name")
    Assert.Equal<string list>([ "Idle"; "Run" ], arrStrings akane "clips")
    Assert.Equal<string list>([ "Fit"; "Smile"; "Blink" ], arrStrings akane "morphs")
    Assert.Equal<string list>([ "Smile"; "Blink" ], arrStrings akane "manualMorphs")
    Assert.Equal<string list>([ "Neutral"; "Happy"; "Sad"; "Angry"; "Surprised" ], arrStrings akane "portraits")
    let yuki = actors |> List.find (fun a -> str a "id" = "yuki")
    Assert.Equal("Yuki", str yuki "name")
    Assert.Empty(arrStrings yuki "clips")
    Assert.Empty(arrStrings yuki "morphs")
    Assert.Empty(arrStrings yuki "manualMorphs")
    Assert.Empty(arrStrings yuki "portraits")

    Assert.Equal<string list>([ "room" ], arrItems assets "environments" |> List.map (fun a -> str a "id"))
    Assert.Equal("Room", str (List.head (arrItems assets "environments")) "name")
    Assert.Equal<string list>([ "crate" ], arrItems assets "props" |> List.map (fun a -> str a "id"))
    Assert.Equal("Crate", str (List.head (arrItems assets "props")) "name")
    Assert.Equal<string list>([ "theme" ], arrItems assets "music" |> List.map (fun a -> str a "id"))
    Assert.Equal("Theme", str (List.head (arrItems assets "music")) "name")
    Assert.Equal<string list>([ "beep" ], arrItems assets "sounds" |> List.map (fun a -> str a "id"))
    Assert.Equal("Beep", str (List.head (arrItems assets "sounds")) "name")

    // get_asset returns the same entry for each kind; unknown ids and kinds error.
    let actorEntry = callOk shared &state "get_asset" """{"kind":"actor","id":"akane"}"""
    Assert.Equal("Akane", str (actorEntry.GetProperty "asset") "name")
    Assert.Equal(3, arrLen (actorEntry.GetProperty "asset") "morphs")
    let envEntry = callOk shared &state "get_asset" """{"kind":"environment","id":"room"}"""
    Assert.Equal("Room", str (envEntry.GetProperty "asset") "name")
    let propEntry = callOk shared &state "get_asset" """{"kind":"prop","id":"crate"}"""
    Assert.Equal("Crate", str (propEntry.GetProperty "asset") "name")
    let musicEntry = callOk shared &state "get_asset" """{"kind":"music","id":"theme"}"""
    Assert.Equal("Theme", str (musicEntry.GetProperty "asset") "name")
    let soundEntry = callOk shared &state "get_asset" """{"kind":"sound","id":"beep"}"""
    Assert.Equal("Beep", str (soundEntry.GetProperty "asset") "name")
    Assert.Contains("unknown actor asset", callErr shared &state "get_asset" """{"kind":"actor","id":"nope"}""")
    Assert.Contains("unknown environment asset", callErr shared &state "get_asset" """{"kind":"environment","id":"nope"}""")
    Assert.Contains("unknown prop asset", callErr shared &state "get_asset" """{"kind":"prop","id":"nope"}""")
    Assert.Contains("unknown music asset", callErr shared &state "get_asset" """{"kind":"music","id":"nope"}""")
    Assert.Contains("unknown sound asset", callErr shared &state "get_asset" """{"kind":"sound","id":"nope"}""")
    Assert.Contains("unknown asset kind", callErr shared &state "get_asset" """{"kind":"vehicle","id":"nope"}""")
    Assert.Equal(0, undoDepth state)

[<Fact>]
let ``the cue reference describes the vocabulary and authored forms`` () =
    let shared, initial = fixture ()
    let mutable state = initial
    let outcome = Mcp.Tools.invoke shared &state "get_cue_reference" "{}"
    Assert.False(outcome.IsError)
    let root = okJson outcome
    let text = str root "text"
    for needle in
        [ "Cue reference"; "Control flow"; "[Wait"; "[Exposit"; "[PlaySound"; "[Loop"; "[AddActor";
          "Run-state forms"; "WaitState"; "rejected" ] do
        Assert.Contains(needle, text)
    for operation in
        [ "Fin"; "Sequence"; "Parallel"; "Fork"; "Wait"; "FadeOut"; "FadeIn"; "Exposit"; "ExpositWith";
          "ExpositWait"; "CloseExposition"; "Print"; "SetZone"; "RemoveZone"; "AddActor"; "RemoveActor";
          "Animate"; "CrossFadeAnimation"; "Morph"; "CrossFadeMorph"; "MoveActor"; "RotateActor";
          "EnablePlayer"; "DisablePlayer"; "EnableTrigger"; "DisableTrigger"; "SetCamera"; "FlyCamera";
          "AddAdvent"; "RemoveAdvent"; "Await"; "If"; "ForkScenario"; "AddMusic"; "RemoveMusic";
          "PlayMusic"; "StopMusic"; "PlayBed"; "StopBed"; "SetMusicLevel"; "SetMusicMaster";
          "CrossFadeMusic"; "PlaySound"; "Loop"; "OpenPart"; "ClosePart"; "SetPartOpenness";
          "PartMotionState" ] do
        Assert.Contains(operation, text)
    Assert.Equal(Mcp.Tools.cueReference, text)
    Assert.Equal(0, undoDepth state)

[<Fact>]
let ``diagnostics expose recent reports and the total count`` () =
    let shared, initial = fixture ()
    let mutable state = initial
    Diagnostics.clear ()
    do Diagnostics.report "alpha"
    do Diagnostics.report "alpha"
    do Diagnostics.report "beta"
    let root = callOk shared &state "get_diagnostics" "{}"
    Assert.Equal(3, intOf root "total")
    let reports = arrItems root "reports"
    Assert.Equal(2, List.length reports)
    Assert.Equal("beta", str (List.item 0 reports) "message")
    Assert.Equal(1, intOf (List.item 0 reports) "count")
    Assert.Equal("alpha", str (List.item 1 reports) "message")
    Assert.Equal(2, intOf (List.item 1 reports) "count")
    Diagnostics.clear ()
    let cleared = callOk shared &state "get_diagnostics" "{}"
    Assert.Equal(0, intOf cleared "total")
    Assert.Empty(arrItems cleared "reports")
    Assert.Equal(0, undoDepth state)

[<Fact>]
let ``every resource reads through the same dispatch path and leaves history alone`` () =
    let shared, initial = fixture ()
    let mutable state = initial
    do ignore (callOk shared &state "set_scenario_contents" (setContentsArgs "Intro" (scenarioText ())))
    let depth = undoDepth state
    let stateResource = Mcp.Tools.readResource shared &state "sugoi://state"
    Assert.False(stateResource.IsError)
    let stateJson = okJson stateResource
    Assert.Equal("start", str (stateJson.GetProperty "state") "activeZone")
    Assert.Equal(stateJson.GetRawText(), (callOk shared &state "get_state" "{}").GetRawText())

    let assetsResource = Mcp.Tools.readResource shared &state "sugoi://assets"
    Assert.False(assetsResource.IsError)
    Assert.Equal((okJson assetsResource).GetRawText(), (callOk shared &state "list_assets" "{}").GetRawText())

    let projectResource = Mcp.Tools.readResource shared &state "sugoi://project"
    Assert.False(projectResource.IsError)
    Assert.Equal(Project.encode state.Shaders state.DefaultActorShader state.Scenarios, projectResource.Json)
    Assert.Contains("Intro", projectResource.Json)

    let diagnosticsResource = Mcp.Tools.readResource shared &state "sugoi://diagnostics"
    Assert.False(diagnosticsResource.IsError)
    Assert.True((okJson diagnosticsResource).TryGetProperty("reports") |> fst)
    Assert.True((okJson diagnosticsResource).TryGetProperty("total") |> fst)

    let cueResource = Mcp.Tools.readResource shared &state "sugoi://cue-reference"
    Assert.False(cueResource.IsError)
    Assert.Equal(Mcp.Tools.cueReference, cueResource.Json)

    let unknown = Mcp.Tools.readResource shared &state "sugoi://nope"
    Assert.True(unknown.IsError)
    Assert.Contains("unknown resource", unknown.Json)
    Assert.Equal(depth, undoDepth state)

    let uris = Mcp.Tools.resources |> List.map (fun r -> r.Uri) |> List.sort
    Assert.Equal<string list>(
        [ "sugoi://assets"; "sugoi://cue-reference"; "sugoi://diagnostics"; "sugoi://project"; "sugoi://state" ],
        uris)
    for resource in Mcp.Tools.resources do
        Assert.False(String.IsNullOrWhiteSpace resource.Name)
        Assert.False(String.IsNullOrWhiteSpace resource.Description)
        Assert.False(String.IsNullOrWhiteSpace resource.MimeType)

[<Fact>]
let ``the loopback host lists and reads resources through the frame queue`` () =
    let shared, initial = fixture ()
    let mutable state = initial
    let service = Mcp.Service.createDefault ()
    let port = freePort ()
    let host = Mcp.Server.start service port
    Assert.True(host.IsSome)
    try
        let client = clientFor port
        let resources = client.ListResourcesAsync().AsTask().GetAwaiter().GetResult()
        Assert.Equal(5, resources.Count)
        Assert.Contains(resources, fun r -> r.Uri = "sugoi://state")
        Assert.Contains(resources, fun r -> r.Uri = "sugoi://project")

        let readTask = client.ReadResourceAsync("sugoi://state").AsTask()
        let read = drive readTask service shared &state true
        let contents = read.Contents.[0] :?> TextResourceContents
        Assert.Equal("sugoi://state", contents.Uri)
        Assert.Equal("application/json", contents.MimeType)
        let root = parseJson contents.Text
        Assert.True(boolOf root "ok")
        Assert.Equal("start", str (root.GetProperty "state") "activeZone")
        Assert.Equal(0, undoDepth state)
        (client :> IAsyncDisposable).DisposeAsync().AsTask().GetAwaiter().GetResult()
    finally
        Mcp.Server.stop host.Value

// ══════ T023: US4 local, opt-in, edit-mode only ══════

[<Fact>]
let ``the CLI parses --mcp and --mcp=port and rejects invalid ports`` () =
    Assert.Equal(Mcp.Server.defaultPort, 7317)
    Assert.Equal<Result<int option, string>>(Ok None, Mcp.Server.parseArgs [||])
    Assert.Equal<Result<int option, string>>(Ok None, Mcp.Server.parseArgs [| "--other" |])
    Assert.Equal<Result<int option, string>>(Ok (Some 7317), Mcp.Server.parseArgs [| "--mcp" |])
    Assert.Equal<Result<int option, string>>(Ok (Some 7399), Mcp.Server.parseArgs [| "--mcp=7399" |])
    Assert.Equal<Result<int option, string>>(Ok (Some 1), Mcp.Server.parseArgs [| "--mcp=1" |])
    Assert.Equal<Result<int option, string>>(Ok (Some 65535), Mcp.Server.parseArgs [| "--mcp=65535" |])
    for bad in [ "--mcp=0"; "--mcp=65536"; "--mcp=-1"; "--mcp=abc"; "--mcp=" ] do
        match Mcp.Server.parseArgs [| bad |] with
        | Error message -> Assert.Contains("invalid --mcp port", message)
        | Ok _ -> Assert.Fail(sprintf "'%s' should be rejected" bad)

[<Fact>]
let ``a busy port is reported and yields no host`` () =
    let listener = new TcpListener(IPAddress.Loopback, 0)
    listener.Start()
    try
        let port = (listener.LocalEndpoint :?> IPEndPoint).Port
        let service = Mcp.Service.createDefault ()
        let before = Diagnostics.errorCount ()
        let host = Mcp.Server.start service port
        Assert.True(host.IsNone)
        Assert.True(Diagnostics.errorCount () > before)
    finally
        listener.Stop()
        listener.Dispose()

[<Fact>]
let ``calls are refused outside edit mode and served again when editing resumes`` () =
    let shared, initial = fixture ()
    let mutable state = initial
    let service = Mcp.Service.createDefault ()
    state.Editing <- false
    let depth = undoDepth state
    let refused = Mcp.Service.submit service (toolRequest "spawn_actor" """{"zone":"start","assetId":"akane"}""")
    Mcp.Service.pump state.Editing service shared &state
    let refusedOutcome = refused.GetAwaiter().GetResult()
    Assert.True(refusedOutcome.IsError)
    Assert.Contains("edit mode", refusedOutcome.Json)
    Assert.Equal(depth, undoDepth state)
    Assert.Equal(0u, (GameplayState.activeZone state).Actors.Count)
    Assert.True(state.Editor.Selection.IsNone)

    state.Editing <- true
    let accepted = Mcp.Service.submit service (toolRequest "spawn_actor" """{"zone":"start","assetId":"akane"}""")
    Mcp.Service.pump state.Editing service shared &state
    let acceptedOutcome = accepted.GetAwaiter().GetResult()
    Assert.False(acceptedOutcome.IsError, acceptedOutcome.Json)
    Assert.Equal(1u, (GameplayState.activeZone state).Actors.Count)
    Assert.Equal(depth + 1, undoDepth state)

[<Fact>]
let ``the loopback host serves tools only in edit mode`` () =
    let shared, initial = fixture ()
    let mutable state = initial
    let service = Mcp.Service.createDefault ()
    let port = freePort ()
    let host = Mcp.Server.start service port
    Assert.True(host.IsSome)
    try
        let client = clientFor port

        // While playing (canServe = false) the call is refused with a structured edit-mode error.
        let refused =
            callThroughHost client service shared &state false "spawn_actor" (args [ "zone", box "start"; "assetId", box "akane" ])
        Assert.True(refused.IsError)
        let refusedJson = toolText refused
        Assert.False(boolOf refusedJson "ok")
        Assert.Contains("edit mode", str refusedJson "error")
        Assert.Equal(0u, (GameplayState.activeZone state).Actors.Count)

        // In edit mode the same call succeeds.
        let accepted =
            callThroughHost client service shared &state true "spawn_actor" (args [ "zone", box "start"; "assetId", box "akane" ])
        Assert.False(accepted.IsError)
        let acceptedJson = toolText accepted
        Assert.True(boolOf acceptedJson "ok")
        Assert.Equal(1u, (GameplayState.activeZone state).Actors.Count)
        Assert.Equal(1, undoDepth state)
        (client :> IAsyncDisposable).DisposeAsync().AsTask().GetAwaiter().GetResult()
    finally
        Mcp.Server.stop host.Value

[<Fact>]
let ``an abandoned caller times out without being applied and leaves the service healthy`` () =
    let shared, initial = fixture ()
    let mutable state = initial
    let service = Mcp.Service.create 300
    let port = freePort ()
    let host = Mcp.Server.start service port
    Assert.True(host.IsSome)
    try
        let client = clientFor port
        let task = client.CallToolAsync("spawn_actor", args [ "zone", box "start"; "assetId", box "akane" ]).AsTask()
        Thread.Sleep 120
        (client :> IAsyncDisposable).DisposeAsync().AsTask().GetAwaiter().GetResult()
        Thread.Sleep 350
        Mcp.Service.pump true service shared &state
        Assert.Equal(0u, (GameplayState.activeZone state).Actors.Count)
        Assert.Equal(0, undoDepth state)
        Assert.True(state.Editor.Selection.IsNone)
        if not task.IsCompleted then try ignore (task.Wait 1000) with _ -> ()

        let second = clientFor port
        let tool = callThroughHost second service shared &state true "get_state" (args [])
        Assert.False(tool.IsError)
        (second :> IAsyncDisposable).DisposeAsync().AsTask().GetAwaiter().GetResult()
    finally
        Mcp.Server.stop host.Value

[<Fact>]
let ``two concurrent clients are serialised and each call is atomic`` () =
    let shared, initial = fixture ()
    let mutable state = initial
    let service = Mcp.Service.createDefault ()
    let port = freePort ()
    let host = Mcp.Server.start service port
    Assert.True(host.IsSome)
    try
        let client1 = clientFor port
        let client2 = clientFor port
        let t1 = client1.CallToolAsync("spawn_actor", args [ "zone", box "start"; "assetId", box "akane"; "name", box "One" ]).AsTask()
        let t2 = client2.CallToolAsync("spawn_actor", args [ "zone", box "start"; "assetId", box "akane"; "name", box "Two" ]).AsTask()
        let deadline = DateTime.UtcNow.AddSeconds 5.0
        while (not t1.IsCompleted || not t2.IsCompleted) && DateTime.UtcNow < deadline do
            Mcp.Service.pump true service shared &state
            Thread.Sleep 2
        Assert.True(t1.IsCompleted && t2.IsCompleted)
        Assert.False(t1.GetAwaiter().GetResult().IsError)
        Assert.False(t2.GetAwaiter().GetResult().IsError)
        let zone = GameplayState.activeZone state
        Assert.Equal(2u, zone.Actors.Count)
        Assert.Equal(2, undoDepth state)
        let names =
            [ for i in 0u .. 1u -> (Zone.tryEntityAt zone (actorRef i 0u)).Value.Name ]
            |> List.sort
        Assert.Equal<string list>([ "One"; "Two" ], names)

        // A refused call interleaved with a valid one changes nothing of its own.
        let t3 = client1.CallToolAsync("spawn_actor", args [ "zone", box "start"; "assetId", box "nope" ]).AsTask()
        let t4 = client2.CallToolAsync("spawn_prop", args [ "zone", box "start"; "assetId", box "crate" ]).AsTask()
        let deadline = DateTime.UtcNow.AddSeconds 5.0
        while (not t3.IsCompleted || not t4.IsCompleted) && DateTime.UtcNow < deadline do
            Mcp.Service.pump true service shared &state
            Thread.Sleep 2
        Assert.True(t3.IsCompleted && t4.IsCompleted)
        Assert.True(t3.GetAwaiter().GetResult().IsError)
        Assert.False(t4.GetAwaiter().GetResult().IsError)
        Assert.Equal(2u, zone.Actors.Count)
        Assert.Equal(1u, zone.Props.Count)
        Assert.Equal(3, undoDepth state)
        (client1 :> IAsyncDisposable).DisposeAsync().AsTask().GetAwaiter().GetResult()
        (client2 :> IAsyncDisposable).DisposeAsync().AsTask().GetAwaiter().GetResult()
    finally
        Mcp.Server.stop host.Value

[<Fact>]
let ``the tool catalog exposes exactly the editor surface and no play, runtime, audio or camera controls`` () =
    let names = Mcp.Tools.tools |> List.map (fun t -> t.Name)
    let expected =
        [ "get_state"; "get_diagnostics"; "get_history"; "undo"; "redo"; "list_assets"; "get_asset";
          "get_cue_reference"; "list_zones"; "get_zone"; "add_zone"; "switch_zone"; "delete_zone";
          "set_zone_environment"; "set_zone_light"; "set_zone_skydome"; "set_layer_settings";
          "rename_layer"; "set_layer_placement"; "make_layer_editable"; "reset_layer"; "remove_layer";
          "list_entities"; "get_entity";
          "list_actor_shaders"; "spawn_actor"; "spawn_prop"; "spawn_waypoint"; "spawn_trigger"; "delete_entity";
          "set_actor_shader";
          "duplicate_entity"; "rename_entity"; "set_transform"; "set_entity_flags"; "set_actor_physics";
          "set_part_motion"; "set_trigger"; "link_waypoint"; "set_player"; "get_cue"; "set_cue";
          "set_trigger_cue"; "list_advents"; "add_advent"; "remove_advent"; "list_scenarios";
          "get_scenario"; "add_scenario"; "clear_scenario"; "delete_scenario"; "register_scenario";
          "fork_scenario"; "set_scenario_contents" ]
    Assert.Equal<string list>(List.sort expected, List.sort names)
    Assert.Equal(names.Length, (names |> List.distinct |> List.length))
    for tool in Mcp.Tools.tools do
        Assert.False(String.IsNullOrWhiteSpace tool.Description)
        let schema = parseJson tool.InputSchema
        Assert.Equal("object", str schema "type")
        Assert.True(schema.TryGetProperty("properties") |> fst)
    for forbidden in [ "play"; "pause"; "step"; "audio"; "sound"; "camera"; "mix"; "input" ] do
        Assert.DoesNotContain(names, fun name -> name = forbidden || name.StartsWith(forbidden + "_") || name.EndsWith("_" + forbidden))

    // Accepted edge-case arguments are described by the schemas.
    let propsOf name =
        let def = Mcp.Tools.tools |> List.find (fun t -> t.Name = name)
        (parseJson def.InputSchema).GetProperty("properties")
    let typeNames (el: JsonElement) : string list =
        let t = el.GetProperty "type"
        if t.ValueKind = JsonValueKind.Array then
            t.EnumerateArray() |> Seq.map (fun n -> n.GetString()) |> Seq.toList
        else [ t.GetString() ]
    let playerProps = propsOf "set_player"
    Assert.True(playerProps.TryGetProperty("ref") |> fst)
    Assert.Equal<string list>([ "null"; "string" ], typeNames (playerProps.GetProperty "ref") |> List.sort)
    let linkProps = propsOf "link_waypoint"
    Assert.True(linkProps.TryGetProperty("next") |> fst)
    Assert.Equal<string list>([ "null"; "string" ], typeNames (linkProps.GetProperty "next") |> List.sort)

[<Fact>]
let ``rich scenario contents round-trip and refusals leave the manifest unchanged`` () =
    withTempDir (fun _ ->
        let shared, initial = fixture ()
        let mutable state = initial
        let contents = richScenarioContents ()
        let text = Project.encodeContents contents
        let set = callOk shared &state "set_scenario_contents" (setContentsArgs "Rich" text)
        Assert.True(boolOf set "changed")
        Assert.True(boolOf set "persisted")
        Assert.Equal(2, intOf set "zoneCount")

        let read = callOk shared &state "get_scenario" """{"name":"Rich"}"""
        Assert.True(boolOf read "registered")
        let readText = str read "contents"
        Assert.Equal(text, readText)
        Assert.Equal(contents, Project.tryDecodeContents readText |> expectOk)

        // Writing the read fragment back unchanged is one step and reproduces identical contents.
        let depth = undoDepth state
        let again = callOk shared &state "set_scenario_contents" (setContentsArgs "Rich" readText)
        Assert.True(boolOf again "changed")
        Assert.Equal(depth + 1, undoDepth state)
        Assert.Equal(text, str (callOk shared &state "get_scenario" """{"name":"Rich"}""") "contents")

        Project.persistFrame state.Project 0.0 state.Shaders state.DefaultActorShader state.Scenarios
        let beforeFile = File.ReadAllText Project.projectPath
        let beforeLibrary = Project.encode state.Shaders state.DefaultActorShader state.Scenarios
        let depth = undoDepth state
        Assert.Contains("invalid scenario contents", callErr shared &state "set_scenario_contents" (setContentsArgs "Rich" "not contents"))
        let badZone =
            { Map.find "start" contents.Zones with
                Actors =
                    [| { (Map.find "start" contents.Zones).Actors.[0] with
                            Physics = { dynamicPhysics with Mass = 1000.0f } } |] }
        let badContents = { contents with Zones = Map.ofList [ "start", badZone ] }
        Assert.Contains(
            "invalid scenario contents",
            callErr shared &state "set_scenario_contents" (setContentsArgs "Rich" (Project.encodeContents badContents)))
        Assert.Contains(
            "run-state cue",
            callErr shared &state "set_scenario_contents" (setContentsArgs "Rich" (Project.encodeContents { contents with Cue = Cue.WaitState(1.0, 2.0) })))
        Assert.Equal(depth, undoDepth state)
        Assert.Equal(beforeLibrary, Project.encode state.Shaders state.DefaultActorShader state.Scenarios)
        Project.persistFrame state.Project 0.0 state.Shaders state.DefaultActorShader state.Scenarios
        Assert.Equal(beforeFile, File.ReadAllText Project.projectPath))

[<Fact>]
let ``painted scenario contents round-trip through get and set without becoming damaged`` () =
    withTempDir (fun _ ->
        let shared, initial = fixture ()
        let mutable state = initial
        let map : SplatMap.Map =
            { OriginX = 0.0f; OriginZ = 0.0f; ExtentX = 1.0f; ExtentZ = 1.0f
              Width = 1; Height = 1; Weights = [| 40uy; 0uy; 0uy; 0uy |]; Roles = SplatMap.allBlendRoles }
        let reference =
            match PaintStore.writeMap "." map with
            | Ok reference -> reference
            | Error reason -> failwith reason
        Assert.True(File.Exists(PaintStore.blobPath "." reference.Hash))
        let baseContents = scenarioContents ()
        let zone = Map.find "start" baseContents.Zones
        let prop : PropState =
            { Base = entity "Painted"
              AssetId = Some "crate"
              SubmeshIndex = 0
              SubmeshCount = 1
              Surfaces = { Whole = Some (testAssignment "Standard"); Slots = [||] }
              Paints = TestSupport.paintSetOf (Some (SplatMap.Painted map)) }
        let contents =
            { baseContents with
                Zones = Map.add "start" { zone with Staging = { zone.Staging with Props = [| prop |] } } baseContents.Zones }
        Assert.False(Project.hasDamagedPaintInContents contents)
        do ignore (callOk shared &state "set_scenario_contents" (setContentsArgs "Painted" (Project.encodeContents contents)))
        let read = callOk shared &state "get_scenario" """{"name":"Painted"}"""
        let readText = str read "contents"
        let decoded = Project.tryDecodeContents readText |> expectOk
        Assert.False(Project.hasDamagedPaintInContents decoded)
        let decodedProp = (Map.find "start" decoded.Zones).Staging.Props.[0]
        Assert.True(SplatMap.samePaint (Some (SplatMap.Painted map)) (TestSupport.paintOf decodedProp.Paints))
        // A client making an unrelated change and writing the fragment back preserves the paint.
        let updated = { decoded with Cue = Cue.Wait 2.0 }
        let depth = undoDepth state
        let replaced = callOk shared &state "set_scenario_contents" (setContentsArgs "Painted" (Project.encodeContents updated))
        Assert.True(boolOf replaced "changed")
        Assert.Equal(depth + 1, undoDepth state)
        let stored = (ScenarioRegistry.tryContents "Painted" state.Scenarios).Value
        Assert.False(Project.hasDamagedPaintInContents stored)
        let storedProp = (Map.find "start" stored.Zones).Staging.Props.[0]
        Assert.True(SplatMap.samePaint (Some (SplatMap.Painted map)) (TestSupport.paintOf storedProp.Paints))
        // An unresolved reference is rejected with its target identity, leaving the library intact.
        let missing : SplatMap.Reference =
            { Hash = String.replicate 64 "f"
              OriginX = 0.0f; OriginZ = 0.0f; ExtentX = 1.0f; ExtentZ = 1.0f; Width = 1; Height = 1; Roles = SplatMap.allBlendRoles }
        let damagedProp = { prop with Paints = TestSupport.paintSetOf (Some (SplatMap.Damaged (missing, "payload is missing"))) }
        let damagedContents =
            { baseContents with
                Zones = Map.add "start" { zone with Staging = { zone.Staging with Props = [| damagedProp |] } } baseContents.Zones }
        let error = callErr shared &state "set_scenario_contents" (setContentsArgs "Painted" (Project.encodeContents damagedContents))
        Assert.Contains("zone 'start' prop 'Painted'", error)
        Assert.Contains("payload", error)
        Assert.Equal(Some stored, ScenarioRegistry.tryContents "Painted" state.Scenarios)
        Assert.Equal(depth + 1, undoDepth state))

// ══════ spec 121: trigger event cues ══════

[<Fact>]
let ``trigger JSON emits a cues object with all three events and no interactable flag`` () =
    let trigger =
        { Base = entity "area"
          Radius = 1.0f
          Height = 2.0f
          Prompt = "Look"
          Cues =
            { Enter = Cue.Wait 1.0
              Exit = Cue.Print "exit"
              Interact = Cue.Exposit("look", Dialogue.Kind.Dialogue) } }
    let el = parseJson ((triggerJson (triggerRef 0u 0u) trigger).ToJsonString())
    Assert.False(el.TryGetProperty("interactable") |> fst)
    Assert.False(el.TryGetProperty("cue") |> fst)
    let cues = el.GetProperty "cues"
    Assert.Equal(Project.encodeCue (Cue.Wait 1.0), str cues "enter")
    Assert.Equal(Project.encodeCue (Cue.Print "exit"), str cues "exit")
    Assert.Equal(Project.encodeCue (Cue.Exposit("look", Dialogue.Kind.Dialogue)), str cues "interact")

[<Fact>]
let ``trigger cue events are addressed individually with a required selector`` () =
    let shared, initial = fixture ()
    let mutable state = initial
    let trigRef = str (callOk shared &state "spawn_trigger" """{"zone":"start","name":"Zone"}""") "ref"
    let enter = Project.encodeCue (Cue.Wait 1.0)
    let exit = Project.encodeCue (Cue.Print "exit")
    let interact = Project.encodeCue (Cue.Print "look")
    let depth = undoDepth state

    // Missing or invalid selectors fail loudly naming the accepted values.
    for args in
        [ sprintf """{"zone":"start","ref":"%s"}""" trigRef
          sprintf """{"zone":"start","ref":"%s","event":"jump"}""" trigRef ] do
        let message = callErr shared &state "get_cue" args
        Assert.Contains("enter, exit, or interact", message)
    for args in
        [ sprintf """{"zone":"start","ref":"%s","cue":"Fin"}""" trigRef
          sprintf """{"zone":"start","ref":"%s","event":"jump","cue":"Fin"}""" trigRef ] do
        let message = callErr shared &state "set_trigger_cue" args
        Assert.Contains("enter, exit, or interact", message)
    Assert.Equal(depth, undoDepth state)

    let setEvent (event: string) (text: string) =
        callOk shared &state "set_trigger_cue"
            (sprintf """{"zone":"start","ref":"%s","event":"%s","cue":%s}""" trigRef event (JsonSerializer.Serialize text))
    let readEvent (event: string) =
        str (callOk shared &state "get_cue" (sprintf """{"zone":"start","ref":"%s","event":"%s"}""" trigRef event)) "cue"

    Assert.True(boolOf (setEvent "enter" enter) "changed")
    Assert.Equal(depth + 1, undoDepth state)
    Assert.True(boolOf (setEvent "exit" exit) "changed")
    Assert.Equal(depth + 2, undoDepth state)
    Assert.True(boolOf (setEvent "interact" interact) "changed")
    Assert.Equal(depth + 3, undoDepth state)
    Assert.Equal(enter, readEvent "enter")
    Assert.Equal(exit, readEvent "exit")
    Assert.Equal(interact, readEvent "interact")

    // Each edit is its own step: undoing restores only the interact event.
    do ignore (callOk shared &state "undo" "{}")
    Assert.Equal(enter, readEvent "enter")
    Assert.Equal(exit, readEvent "exit")
    Assert.Equal(Project.encodeCue Cue.Fin, readEvent "interact")
    do ignore (callOk shared &state "redo" "{}")
    Assert.Equal(interact, readEvent "interact")

    // set_trigger preserves all cues and no longer reports an interactable flag.
    let shape = callOk shared &state "set_trigger" (sprintf """{"zone":"start","ref":"%s","radius":2.5,"prompt":"Look"}""" trigRef)
    Assert.True(boolOf shape "changed")
    let node = shape.GetProperty "trigger"
    Assert.False(node.TryGetProperty("interactable") |> fst)
    let cues = node.GetProperty "cues"
    Assert.Equal(enter, str cues "enter")
    Assert.Equal(exit, str cues "exit")
    Assert.Equal(interact, str cues "interact")

[<Fact>]
let ``scenario contents reject a run-state cue in any trigger event`` () =
    let shared, initial = fixture ()
    let mutable state = initial
    let contents = richScenarioContents ()
    let start = Map.find "start" contents.Zones
    let trigger = start.Triggers.[0]
    for event in [ Entity.Enter; Entity.Exit; Entity.Interact ] do
        let bad = { trigger with Cues = withEventCue event (Cue.WaitState(1.0, 2.0)) trigger.Cues }
        let badZone = { start with Triggers = [| bad |] }
        let badContents = { contents with Zones = Map.ofList [ "start", badZone ] }
        Assert.Contains(
            "run-state cue",
            callErr shared &state "set_scenario_contents"
                (setContentsArgs "Rich" (Project.encodeContents badContents)))
    Assert.True((ScenarioRegistry.tryContents "Rich" state.Scenarios).IsNone)

[<Fact>]
let ``nested part motion run-state cues are rejected by every authoring path`` () =
    let shared, initial = fixture ()
    let mutable state = initial
    let run = Cue.PartMotionState("Open part", "start", 7UL)
    let nested : Cue.Cue list =
        [ Cue.Loop(Cue.LoopCondition.Always, run)
          Cue.If("advent", Cue.Fin, run)
          Cue.Sequence(Cue.Fin, FDeque.ofList [ run ]) ]
    let trigRef = str (callOk shared &state "spawn_trigger" """{"zone":"start","name":"Door"}""") "ref"
    let baseContents = scenarioContents ()
    let depth = undoDepth state
    for cue in nested do
        let text = Project.encodeCue cue
        Assert.Contains("run-state", callErr shared &state "set_cue" (sprintf """{"cue":%s}""" (JsonSerializer.Serialize text)))
        Assert.Contains("run-state", callErr shared &state "set_trigger_cue" (sprintf """{"zone":"start","ref":"%s","event":"enter","cue":%s}""" trigRef (JsonSerializer.Serialize text)))
        let badContents = { baseContents with Cue = cue }
        Assert.Contains("run-state cue", callErr shared &state "set_scenario_contents" (setContentsArgs "Nested" (Project.encodeContents badContents)))
        let badTrigger = { Base = entity "area"; Radius = 1.0f; Height = 2.0f; Prompt = ""; Cues = { noTriggerCues with Enter = cue } }
        let start = Map.find "start" baseContents.Zones
        let badWithTrigger = { baseContents with Zones = Map.ofList [ "start", { start with Triggers = [| badTrigger |] } ] }
        Assert.Contains("run-state cue", callErr shared &state "set_scenario_contents" (setContentsArgs "Nested" (Project.encodeContents badWithTrigger)))
    Assert.Equal(depth, undoDepth state)
    Assert.True(state.Cue.IsFin)

[<Fact>]
let ``trigger automation schemas require the event selector and omit interactable`` () =
    let propsOf name =
        let def = Mcp.Tools.tools |> List.find (fun t -> t.Name = name)
        (parseJson def.InputSchema).GetProperty "properties"
    Assert.True((propsOf "get_cue").TryGetProperty("event") |> fst)
    Assert.True((propsOf "set_trigger_cue").TryGetProperty("event") |> fst)
    Assert.False((propsOf "set_trigger").TryGetProperty("interactable") |> fst)
    Assert.Contains("'event' = \"enter\" | \"exit\" | \"interact\"", Mcp.Tools.cueReference)

// ── MCP actor shader authoring and history outcomes (spec 125) ──

let private withAltActor (state: byref<GameplayState.GameplayState>) : unit =
    let library =
        ShaderLibrary.tryCreate "AltActor" Surface.defaultActor state.Shaders
        |> function Ok library -> library | Error reason -> failwith reason
    GameplayState.setShaderLibrary library &state

let private actorCount (state: GameplayState.GameplayState) : uint32 =
    (GameplayState.activeZone state).Actors.Count

let private entityShader (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (refText: string) : JsonElement =
    (callOk shared &state "get_entity" (sprintf """{"zone":"start","ref":"%s"}""" refText)).GetProperty("entity").GetProperty("shader")

[<Fact>]
let ``list_actor_shaders filters incompatible definitions and reports the default`` () =
    let shared, initial = fixture ()
    let mutable state = initial
    withAltActor &state
    let listed = callOk shared &state "list_actor_shaders" "{}"
    Assert.Equal<string list>([ "AltActor"; "Anime" ], arrStrings listed "shaders")
    Assert.Equal(JsonValueKind.Null, listed.GetProperty("default").ValueKind)
    state.DefaultActorShader <- Some (Surface.ActorShaderReference "AltActor")
    let withDefault = callOk shared &state "list_actor_shaders" "{}"
    Assert.Equal("AltActor", str withDefault "default")
    let depth = undoDepth state
    let snapshot = Project.encode state.Shaders state.DefaultActorShader state.Scenarios
    do ignore (callOk shared &state "list_actor_shaders" "{}")
    Assert.Equal(depth, undoDepth state)
    Assert.Equal(snapshot, Project.encode state.Shaders state.DefaultActorShader state.Scenarios)

[<Fact>]
let ``spawn_actor follows the default accepts an explicit shader and rejects invalid choices`` () =
    let shared, initial = fixture ()
    let mutable state = initial
    withAltActor &state
    state.DefaultActorShader <- Some (Surface.ActorShaderReference "Anime")
    let first = callOk shared &state "spawn_actor" """{"zone":"start","assetId":"akane","name":"First"}"""
    let firstRef = str first "ref"
    let firstShader = entityShader shared &state firstRef
    Assert.Equal(JsonValueKind.String, firstShader.ValueKind)
    Assert.Equal("Anime", firstShader.GetString())
    Assert.Equal(1, undoDepth state)
    let explicitSpawn = callOk shared &state "spawn_actor" """{"zone":"start","assetId":"akane","name":"Second","shader":"AltActor"}"""
    let secondRef = str explicitSpawn "ref"
    Assert.Equal("AltActor", (entityShader shared &state secondRef).GetString())
    Assert.Equal("Anime", (entityShader shared &state firstRef).GetString())
    state.DefaultActorShader <- Some (Surface.ActorShaderReference "AltActor")
    let third = callOk shared &state "spawn_actor" """{"zone":"start","assetId":"yuki","name":"Third"}"""
    Assert.Equal("AltActor", (entityShader shared &state (str third "ref")).GetString())
    // No default leaves the actor unassigned, observable as JSON null.
    state.DefaultActorShader <- None
    let unassigned = callOk shared &state "spawn_actor" """{"zone":"start","assetId":"yuki","name":"Unassigned"}"""
    let unassignedRef = str unassigned "ref"
    Assert.Equal(JsonValueKind.Null, (entityShader shared &state unassignedRef).ValueKind)
    // Invalid explicit choices fail without falling back, changing the scene or adding history.
    let count = actorCount state
    let depth = undoDepth state
    let snapshot = Project.encode state.Shaders state.DefaultActorShader state.Scenarios
    for bad in [ "Missing"; "Standard"; "SchoolGlass"; "  " ] do
        let args = sprintf """{"zone":"start","assetId":"akane","name":"Bad","shader":"%s"}""" bad
        let error = callErr shared &state "spawn_actor" args
        Assert.Contains("invalid actor shader", error)
    // An explicitly supplied JSON null is a supplied invalid value, not an omitted choice.
    let nullError = callErr shared &state "spawn_actor" """{"zone":"start","assetId":"akane","name":"Null","shader":null}"""
    Assert.Contains("'shader' must be a string", nullError)
    let numberError = callErr shared &state "spawn_actor" """{"zone":"start","assetId":"akane","name":"Number","shader":7}"""
    Assert.Contains("'shader' must be a string", numberError)
    Assert.Equal(count, actorCount state)
    Assert.Equal(depth, undoDepth state)
    Assert.Equal(snapshot, Project.encode state.Shaders state.DefaultActorShader state.Scenarios)
    Assert.Equal(JsonValueKind.Null, (entityShader shared &state unassignedRef).ValueKind)
    // Spawning with a shader is one undoable action and restores its assignment on redo.
    let beforeUndo = actorCount state
    do ignore (callOk shared &state "undo" "{}")
    Assert.Equal(beforeUndo - 1u, actorCount state)
    do ignore (callOk shared &state "redo" "{}")
    Assert.Equal(JsonValueKind.Null, (entityShader shared &state unassignedRef).ValueKind)

[<Fact>]
let ``set_actor_shader validates before mutation is one undo step and stays local`` () =
    withTempDir (fun _ ->
        let shared, initial = fixture ()
        let mutable state = initial
        withAltActor &state
        do Project.persistFrame state.Project 0.0 state.Shaders state.DefaultActorShader state.Scenarios
        let beforeFile = File.ReadAllText Project.projectPath
        let beforeTime = File.GetLastWriteTimeUtc Project.projectPath
        let spawned = callOk shared &state "spawn_actor" """{"zone":"start","assetId":"akane","name":"Hero","shader":"Anime"}"""
        let actorRef = str spawned "ref"
        let depth = undoDepth state
        let changed = callOk shared &state "set_actor_shader" (sprintf """{"zone":"start","ref":"%s","shader":" AltActor "}""" actorRef)
        Assert.True(boolOf changed "changed")
        Assert.False(boolOf changed "persisted")
        Assert.Equal("AltActor", (changed.GetProperty("entity")).GetProperty("shader").GetString())
        Assert.Equal(depth + 1, undoDepth state)
        Assert.Equal("AltActor", (entityShader shared &state actorRef).GetString())
        // Same value is a no-op with no history step.
        let same = callOk shared &state "set_actor_shader" (sprintf """{"zone":"start","ref":"%s","shader":"AltActor"}""" actorRef)
        Assert.False(boolOf same "changed")
        Assert.Equal(depth + 1, undoDepth state)
        // Invalid and missing references are rejected side-effect free.
        let count = actorCount state
        let snapshot = Project.encode state.Shaders state.DefaultActorShader state.Scenarios
        for bad in [ "Missing"; "Standard"; "SchoolGlass"; "  " ] do
            let args = sprintf """{"zone":"start","ref":"%s","shader":"%s"}""" actorRef bad
            let error = callErr shared &state "set_actor_shader" args
            Assert.NotEqual("", error)
            if not (String.IsNullOrWhiteSpace bad) then Assert.Contains(bad.Trim(), error)
        Assert.Contains("requires an actor ref", callErr shared &state "set_actor_shader" (sprintf """{"zone":"start","ref":"waypoint:0:0:0","shader":"AltActor"}"""))
        Assert.Contains("not present", callErr shared &state "set_actor_shader" (sprintf """{"zone":"Nope","ref":"%s","shader":"AltActor"}""" actorRef))
        Assert.Equal(depth + 1, undoDepth state)
        Assert.Equal(count, actorCount state)
        Assert.Equal("AltActor", (entityShader shared &state actorRef).GetString())
        Assert.Equal(snapshot, Project.encode state.Shaders state.DefaultActorShader state.Scenarios)
        // Local assignment and spawn do not write the project manifest.
        do Project.persistFrame state.Project 0.0 state.Shaders state.DefaultActorShader state.Scenarios
        Assert.Equal(beforeFile, File.ReadAllText Project.projectPath)
        Assert.Equal(beforeTime, File.GetLastWriteTimeUtc Project.projectPath)
        // Undo and redo move only this actor's assignment.
        do ignore (callOk shared &state "undo" "{}")
        Assert.Equal("Anime", (entityShader shared &state actorRef).GetString())
        do ignore (callOk shared &state "redo" "{}")
        Assert.Equal("AltActor", (entityShader shared &state actorRef).GetString()))

[<Fact>]
let ``registration and scenario fragments refuse unassigned or invalid actor shaders`` () =
    let shared, initial = fixture ()
    let mutable state = initial
    let spawned = callOk shared &state "spawn_actor" """{"zone":"start","assetId":"akane","name":"Unassigned"}"""
    let actorRef = refOf (str spawned "ref")
    do ignore (callOk shared &state "add_scenario" """{"name":"Scene"}""")
    let depth = undoDepth state
    let snapshot = Project.encode state.Shaders state.DefaultActorShader state.Scenarios
    Assert.Contains("no shader definition selected", callErr shared &state "register_scenario" """{"name":"Scene"}""")
    Assert.Equal(depth, undoDepth state)
    Assert.Equal(snapshot, Project.encode state.Shaders state.DefaultActorShader state.Scenarios)
    // A scenario fragment with an unknown or incompatible actor reference is rejected.
    let contents = scenarioContents ()
    let start = Map.find "start" contents.Zones
    let badActor = { start.Actors.[0] with Shader = Some (Surface.ActorShaderReference "Standard") }
    let badContents = { contents with Zones = Map.ofList [ "start", { start with Actors = [| badActor |] } ] }
    Assert.Contains("invalid scenario contents", callErr shared &state "set_scenario_contents" (setContentsArgs "Scene" (Project.encodeContents badContents)))
    let unassignedActor = { start.Actors.[0] with Shader = None }
    let unassignedContents = { contents with Zones = Map.ofList [ "start", { start with Actors = [| unassignedActor |] } ] }
    Assert.Contains("invalid scenario contents", callErr shared &state "set_scenario_contents" (setContentsArgs "Scene" (Project.encodeContents unassignedContents)))
    Assert.Equal(depth, undoDepth state)
    Assert.Equal(snapshot, Project.encode state.Shaders state.DefaultActorShader state.Scenarios)
    // A valid assigned actor registers and round-trips its reference.
    let zone = GameplayState.activeZone state
    match Selection.setActorShader shared &state actorRef (Some (Surface.ActorShaderReference "Anime")) with
    | Ok true -> ()
    | other -> Assert.Fail(sprintf "expected actor assignment, got %A" other)
    let registered = callOk shared &state "register_scenario" """{"name":"Scene"}"""
    Assert.True(boolOf registered "changed")
    let decoded = Project.tryDecodeContents (str (callOk shared &state "get_scenario" """{"name":"Scene"}""") "contents") |> expectOk
    Assert.Equal(Some (Surface.ActorShaderReference "Anime"), (Map.find "start" decoded.Zones).Actors.[0].Shader)
    Assert.True(Zone.isAlive zone actorRef)

[<Fact>]
let ``MCP undo and redo report refusals without changing scene or history`` () =
    let shared, initial = fixture ()
    let mutable state = initial
    Assert.False(boolOf (callOk shared &state "undo" "{}") "changed")
    Assert.False(boolOf (callOk shared &state "redo" "{}") "changed")
    Assert.True(Selection.createShaderDefinition shared &state "Extra" Surface.defaultActor)
    let zone = GameplayState.activeZone state
    let handle =
        zone.Actors.Add
            { State = actorStateWithShader "CueHero" (Some "Extra")
              Physics = None
              Renderer = Unchecked.defaultof<ActorRender.ActorRender> }
    let gameplayActor = actorRef handle.Index handle.Generation
    let depth = undoDepth state
    let snapshot = Project.encode state.Shaders state.DefaultActorShader state.Scenarios
    let error = callErr shared &state "undo" "{}"
    Assert.Contains("undo refused", error)
    Assert.Contains("Extra", error)
    Assert.Equal(depth, undoDepth state)
    Assert.Equal(0, redoDepth state)
    Assert.Equal(snapshot, Project.encode state.Shaders state.DefaultActorShader state.Scenarios)
    Assert.True(Zone.isAlive zone gameplayActor)
    Assert.Equal(Some (Surface.ActorShaderReference "Extra"), (Zone.captureActor zone gameplayActor).Shader)
    // Redo of a removal is refused the same way.
    Assert.True(Selection.createShaderDefinition shared &state "Gone" Surface.defaultActor)
    Assert.True(Selection.deleteShaderDefinition shared &state "Gone")
    do ignore (callOk shared &state "undo" "{}")
    let lateHandle =
        zone.Actors.Add
            { State = actorStateWithShader "LateHero" (Some "Gone")
              Physics = None
              Renderer = Unchecked.defaultof<ActorRender.ActorRender> }
    let lateActor = actorRef lateHandle.Index lateHandle.Generation
    let applied = undoDepth state
    let redo = redoDepth state
    let redoError = callErr shared &state "redo" "{}"
    Assert.Contains("redo refused", redoError)
    Assert.Contains("Gone", redoError)
    Assert.Equal(applied, undoDepth state)
    Assert.Equal(redo, redoDepth state)
    Assert.True((ShaderLibrary.tryFind "Gone" state.Shaders).IsSome)
    Assert.True(Zone.isAlive zone lateActor)

[<Fact>]
let ``MCP undo and redo refuse a shader assignment whose actor no longer exists`` () =
    let shared, initial = fixture ()
    let mutable state = initial
    let spawned = callOk shared &state "spawn_actor" """{"zone":"start","assetId":"akane","name":"Hero"}"""
    let actorRef = refOf (str spawned "ref")
    do ignore (callOk shared &state "set_actor_shader" (sprintf """{"zone":"start","ref":"%s","shader":"Anime"}""" (str spawned "ref")))
    let zone = GameplayState.activeZone state
    do Zone.removeActor zone state.Physics actorRef
    let applied = undoDepth state
    let redo = redoDepth state
    let undoError = callErr shared &state "undo" "{}"
    Assert.Contains("undo refused", undoError)
    Assert.Contains("no longer live", undoError)
    Assert.Equal(applied, undoDepth state)
    Assert.Equal(redo, redoDepth state)
    Assert.False(Zone.isAlive zone actorRef)
    // Redo: assign, undo while live, remove the actor, then redo the assignment step.
    let shared2, initial2 = fixture ()
    let mutable second = initial2
    let spawned2 = callOk shared2 &second "spawn_actor" """{"zone":"start","assetId":"akane","name":"Hero"}"""
    let actorRef2 = refOf (str spawned2 "ref")
    do ignore (callOk shared2 &second "set_actor_shader" (sprintf """{"zone":"start","ref":"%s","shader":"Anime"}""" (str spawned2 "ref")))
    do ignore (callOk shared2 &second "undo" "{}")
    let zone2 = GameplayState.activeZone second
    do Zone.removeActor zone2 second.Physics actorRef2
    let applied2 = undoDepth second
    let redo2 = redoDepth second
    let redoError = callErr shared2 &second "redo" "{}"
    Assert.Contains("redo refused", redoError)
    Assert.Contains("no longer live", redoError)
    Assert.Equal(applied2, undoDepth second)
    Assert.Equal(redo2, redoDepth second)
    Assert.False(Zone.isAlive zone2 actorRef2)

// ── spec 128 retained roles through MCP scenario contents ──

[<Fact>]
let ``set_scenario_contents preserves paint reference roles and rejects invalid role budgets`` () =
    withTempDir (fun _ ->
        let shared, initial = fixture ()
        let mutable state = initial
        let roles = TestSupport.rolesOf SplatMap.Blend SplatMap.Independent SplatMap.Blend SplatMap.Blend
        let validMap =
            TestSupport.mapWith 1 1 [| 40uy; 0uy; 60uy; 0uy |] roles
        let validReference =
            match PaintStore.writeMap "." validMap with
            | Ok reference -> reference
            | Error reason -> failwith reason
        Assert.Equal(roles, validReference.Roles)
        let baseContents = scenarioContents ()
        let zone = Map.find "start" baseContents.Zones
        let prop : PropState =
            { Base = entity "PaintedRoles"
              AssetId = Some "crate"
              SubmeshIndex = 0
              SubmeshCount = 1
              Surfaces = { Whole = Some (testAssignment "Standard"); Slots = [||] }
              Paints = TestSupport.paintSetOf (Some (SplatMap.Painted validMap)) }
        let contents =
            { baseContents with
                Zones = Map.add "start" { zone with Staging = { zone.Staging with Props = [| prop |] } } baseContents.Zones }
        do ignore (callOk shared &state "set_scenario_contents" (setContentsArgs "PaintedRoles" (Project.encodeContents contents)))
        let read = callOk shared &state "get_scenario" """{"name":"PaintedRoles"}"""
        let decoded = Project.tryDecodeContents (str read "contents") |> expectOk
        let decodedProp = (Map.find "start" decoded.Zones).Staging.Props.[0]
        match TestSupport.paintOf decodedProp.Paints with
        | Some (SplatMap.Painted decodedMap) ->
            Assert.Equal(roles, decodedMap.Roles)
            Assert.Equal<byte array>(validMap.Weights, decodedMap.Weights)
        | _ -> Assert.Fail "expected the mixed-role paint to round-trip through MCP contents"
        let stored = (ScenarioRegistry.tryContents "PaintedRoles" state.Scenarios).Value
        let depth = undoDepth state
        // An over-budget payload is rejected and leaves the accepted scenario and history intact.
        let overMap = TestSupport.mapWith 1 1 [| 200uy; 200uy; 0uy; 0uy |] SplatMap.allBlendRoles
        // The bytes are invalid under all-Blend roles, so write the payload directly for the
        // decoder to retain as damaged rather than letting PaintStore validate the map first.
        let overBytes = overMap.Weights
        let overHash = SplatMap.hashBytes overBytes
        do System.IO.Directory.CreateDirectory "paint" |> ignore
        do System.IO.File.WriteAllBytes(PaintStore.blobPath "." overHash, overBytes)
        let overProp = { prop with Paints = TestSupport.paintSetOf (Some (SplatMap.Painted overMap)) }
        let overContents =
            { baseContents with
                Zones = Map.add "start" { zone with Staging = { zone.Staging with Props = [| overProp |] } } baseContents.Zones }
        let error = callErr shared &state "set_scenario_contents" (setContentsArgs "PaintedRoles" (Project.encodeContents overContents))
        Assert.Contains("invalid scenario contents", error)
        Assert.Contains("Blend", error)
        Assert.Equal(Some stored, ScenarioRegistry.tryContents "PaintedRoles" state.Scenarios)
        Assert.Equal(depth, undoDepth state))
