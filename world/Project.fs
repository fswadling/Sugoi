module Project

// Automatically persist the scenario library as s-syntax (spec 095): the authored value — every scenario's
// name, whether it is registered, and a registered scenario's zones, entities and cue — is written to
// `project.manifest` at the launch working directory and read back at startup. There is no save command and
// no load command; a change to the library is written, and startup reads it.
//
// Prime's symbolic serializer maps records, unions, options, lists, arrays, maps and its own deque directly,
// but it cannot carry `System.Numerics.Vector3`/`Quaternion` (written as unreadable text) nor its own ordered
// `OMap` (unsupported). The record tree below therefore mirrors the authored records, flattening the vectors
// to scalars and the library to an ordered list, and `encode`/`decode` convert at that one boundary. The cue
// and each zone's `Map` are carried as-is.
//
// Listed after `world/ScenarioRegistry.fs`, whose library it files, and after every `world/` type the tree
// mirrors (`Entity`, `ZoneTemplate`, `ScenarioZone`, `Cue`). Its two entry points take the library by value,
// so the module needs nothing from the state layer.

open System.IO
open System.Numerics
open Prime
open Entity
open ScenarioZone
open ScenarioRegistry
open ZoneTemplate

// ── the serializable record tree ──

[<SymbolicExpansion>]
type Vec3Dto = { X : float32; Y : float32; Z : float32 }

[<SymbolicExpansion>]
type QuatDto = { X : float32; Y : float32; Z : float32; W : float32 }

[<SymbolicExpansion>]
type LightDto = { Pitch : float32; Yaw : float32; Color : Vec3Dto; Ambient : float32 }

[<SymbolicExpansion>]
type SkydomeDto =
    { Enabled : bool
      Zenith : Vec3Dto
      Horizon : Vec3Dto
      Mode : Skydome.SkyMode option
      Panorama : string option
      Rotation : float32 option
      Brightness : float32 option }

[<SymbolicExpansion>]
type EntityDto =
    { Name : string
      Position : Vec3Dto
      Rotation : QuatDto
      Scale : Vec3Dto
      Enabled : bool
      Visible : bool
      Selectable : bool
      Draggable : bool }

[<SymbolicExpansion>]
type ActorPhysicsDto =
    { Mobility : ActorMobility
      Mass : float32
      Friction : float32
      Restitution : float32
      GravityFactor : float32 }

[<SymbolicExpansion>]
type ActorDto = { Base : EntityDto; AssetId : string; ShowCollider : bool; Physics : ActorPhysicsDto option }

[<SymbolicExpansion>]
type PropDto = { Base : EntityDto; AssetId : string option; SubmeshIndex : int; SubmeshCount : int }

[<SymbolicExpansion>]
type TriggerCuesDto =
    { Enter : Cue.Cue
      Exit : Cue.Cue
      Interact : Cue.Cue }

[<SymbolicExpansion>]
type TriggerDto =
    { Base : EntityDto
      Radius : float32
      Height : float32
      Prompt : string
      Cues : TriggerCuesDto }

[<SymbolicExpansion>]
type WaypointDto = { Base : EntityDto; Next : int option }

[<SymbolicExpansion>]
type TemplateDto =
    { AssetId : string
      Base : EntityDto
      Orientation : QuatDto
      Light : LightDto
      Skydome : SkydomeDto
      Parts : PropDto array
      Props : PropDto array }

[<SymbolicExpansion>]
type TransformDto =
    { Position : Vec3Dto
      Rotation : QuatDto
      Scale : Vec3Dto }

[<SymbolicExpansion>]
type LayerProximityDto =
    { LoadDistance : float32
      UnloadDistance : float32
      DwellSeconds : float32 }

type LayerStreamingDto =
    | Manual of Loaded : bool
    | Proximity of Proximity : LayerProximityDto

[<SymbolicExpansion>]
type PaneSelectionDto =
    { Name : string
      SubmeshIndex : int
      SubmeshCount : int
      Inside : Vec3Dto }

[<SymbolicExpansion>]
type LayerSettingsDto =
    { Visible : bool
      Collision : bool
      Streaming : LayerStreamingDto
      Panes : PaneSelectionDto array option }

[<SymbolicExpansion>]
type PartMotionDto =
    | Slide of Offset : Vec3Dto
    | Swing of Axis : Vec3Dto * Degrees : float32

[<SymbolicExpansion>]
type LayerDto =
    { Name : string
      AssetId : string
      Placement : TransformDto
      Settings : LayerSettingsDto
      Link : LayerLink
      Parts : PropDto array
      PartMotions : Map<string, PartMotionDto> option }

[<SymbolicExpansion>]
type StagingDto =
    { Layers : LayerDto array option
      Environment : TemplateDto option
      Light : LightDto
      Skydome : SkydomeDto
      Props : PropDto array }

[<SymbolicExpansion>]
type ZoneDto =
    { Staging : StagingDto
      Actors : ActorDto array
      Waypoints : WaypointDto array
      Triggers : TriggerDto array }

[<SymbolicExpansion>]
type ContentsDto = { Zones : Map<string, ZoneDto>; Cue : Cue.Cue }

[<SymbolicExpansion>]
type EntryDto = { Name : string; Contents : ContentsDto option }

/// The file root: the format version and the library as an ordered list of entries.
[<SymbolicExpansion>]
type Project = { Version : int; Scenarios : EntryDto array }

// ── the file ──

/// The project file's name, at the launch working directory (FR-007).
[<Literal>]
let projectPath = "project.manifest"

/// The current format version (FR-010; spec 122 part-authored motion).
[<Literal>]
let projectVersion = 5

// ── the boundary conversions ──

let private toVec3 (v: Vector3) : Vec3Dto = { X = v.X; Y = v.Y; Z = v.Z }
let private ofVec3 (v: Vec3Dto) : Vector3 = Vector3(v.X, v.Y, v.Z)

let private toQuat (q: Quaternion) : QuatDto = { X = q.X; Y = q.Y; Z = q.Z; W = q.W }
let private ofQuat (q: QuatDto) : Quaternion = Quaternion(q.X, q.Y, q.Z, q.W)

let private toLightDto (l: Texture.LightSettings) : LightDto =
    { Pitch = l.Pitch; Yaw = l.Yaw; Color = toVec3 l.Color; Ambient = l.Ambient }

let private ofLightDto (l: LightDto) : Texture.LightSettings =
    { Pitch = l.Pitch; Yaw = l.Yaw; Color = ofVec3 l.Color; Ambient = l.Ambient }

let private toSkydomeDto (s: Skydome.Settings) : SkydomeDto =
    { Enabled = s.Mode <> Skydome.Disabled
      Zenith = toVec3 s.Zenith
      Horizon = toVec3 s.Horizon
      Mode = Some s.Mode
      Panorama = s.Panorama
      Rotation = Some s.Rotation
      Brightness = Some s.Brightness }

let private ofSkydomeDto (s: SkydomeDto) : Skydome.Settings =
    let mode = defaultArg s.Mode (if s.Enabled then Skydome.Procedural else Skydome.Disabled)
    let raw : Skydome.Settings =
        { Mode = mode
          Zenith = ofVec3 s.Zenith
          Horizon = ofVec3 s.Horizon
          Panorama = s.Panorama
          Rotation = defaultArg s.Rotation 0.0f
          Brightness = defaultArg s.Brightness 1.0f }
    match Skydome.validateSettings raw with
    | Ok settings -> settings
    | Error message -> invalidArg "Skydome" message

let private toEntityDto (e: Entity) : EntityDto =
    { Name = e.Name
      Position = toVec3 e.Transform.Position
      Rotation = toQuat e.Transform.Rotation
      Scale = toVec3 e.Transform.Scale
      Enabled = e.Enabled
      Visible = e.Visible
      Selectable = e.Selectable
      Draggable = e.Draggable }

let private ofEntityDto (e: EntityDto) : Entity =
    { Name = e.Name
      Transform =
        { Position = ofVec3 e.Position
          Rotation = ofQuat e.Rotation
          Scale = ofVec3 e.Scale }
      Enabled = e.Enabled
      Visible = e.Visible
      Selectable = e.Selectable
      Draggable = e.Draggable }

let private toPropDto (p: PropState) : PropDto =
    { Base = toEntityDto p.Base; AssetId = p.AssetId; SubmeshIndex = p.SubmeshIndex; SubmeshCount = p.SubmeshCount }

let private ofPropDto (p: PropDto) : PropState =
    { Base = ofEntityDto p.Base; AssetId = p.AssetId; SubmeshIndex = p.SubmeshIndex; SubmeshCount = p.SubmeshCount }

let private toTransformDto (t: Transform) : TransformDto =
    { Position = toVec3 t.Position; Rotation = toQuat t.Rotation; Scale = toVec3 t.Scale }

let private ofTransformDto (t: TransformDto) : Transform =
    { Position = ofVec3 t.Position; Rotation = ofQuat t.Rotation; Scale = ofVec3 t.Scale }

let private toLayerStreamingDto (s: LayerStreaming) : LayerStreamingDto =
    match s with
    | Entity.Manual loaded -> LayerStreamingDto.Manual loaded
    | Entity.Proximity proximity ->
        LayerStreamingDto.Proximity
            { LoadDistance = proximity.LoadDistance
              UnloadDistance = proximity.UnloadDistance
              DwellSeconds = proximity.DwellSeconds }

let private ofLayerStreamingDto (s: LayerStreamingDto) : LayerStreaming =
    match s with
    | LayerStreamingDto.Manual loaded -> Entity.Manual loaded
    | LayerStreamingDto.Proximity dto ->
        let proximity: LayerProximity =
            { LoadDistance = dto.LoadDistance
              UnloadDistance = dto.UnloadDistance
              DwellSeconds = dto.DwellSeconds }
        match EnvironmentLayer.validateProximity proximity with
        | Ok () -> Entity.Proximity proximity
        | Error reason -> invalidArg "LayerSettings.Streaming" reason

let private toPaneSelectionDto (p: SelectedPane) : PaneSelectionDto =
    { Name = p.Name
      SubmeshIndex = p.SubmeshIndex
      SubmeshCount = p.SubmeshCount
      Inside = toVec3 p.Inside }

let private ofPaneSelectionDto (p: PaneSelectionDto) : SelectedPane =
    { Name = p.Name
      SubmeshIndex = p.SubmeshIndex
      SubmeshCount = p.SubmeshCount
      Inside = ofVec3 p.Inside }

let private toLayerSettingsDto (s: LayerSettings) : LayerSettingsDto =
    { Visible = s.Visible
      Collision = s.Collision
      Streaming = toLayerStreamingDto s.Streaming
      Panes = if s.Panes.Length = 0 then None else Some (Array.map toPaneSelectionDto s.Panes) }

let private ofLayerSettingsDto (s: LayerSettingsDto) : LayerSettings =
    let panes =
        match s.Panes with
        | Some panes -> Array.map ofPaneSelectionDto panes
        | None -> [||]
    match EnvironmentLayer.validatePanes panes with
    | Error reason -> invalidArg "LayerSettings.Panes" reason
    | Ok () ->
        { Visible = s.Visible
          Collision = s.Collision
          Streaming = ofLayerStreamingDto s.Streaming
          Panes = panes }

let private toPartMotionDto (m: PartMotionDefinition) : PartMotionDto =
    match m with
    | Entity.Slide offset -> PartMotionDto.Slide(toVec3 offset)
    | Entity.Swing (axis, degrees) -> PartMotionDto.Swing(toVec3 axis, degrees)

let private ofPartMotionDto (m: PartMotionDto) : PartMotionDefinition =
    let definition =
        match m with
        | PartMotionDto.Slide offset -> Entity.Slide (ofVec3 offset)
        | PartMotionDto.Swing (axis, degrees) -> Entity.Swing (ofVec3 axis, degrees)
    match PartMotion.validate definition with
    | Ok () -> definition
    | Error reason -> invalidArg "Layer.PartMotions" (sprintf "%s" reason)

let private toLayerDto (l: LayerTemplate) : LayerDto =
    { Name = l.Name
      AssetId = l.AssetId
      Placement = toTransformDto l.Placement
      Settings = toLayerSettingsDto l.Settings
      Link = l.Link
      Parts = Array.map toPropDto l.Parts
      PartMotions =
        if l.PartMotions.IsEmpty then None
        else Some (Map.map (fun _ m -> toPartMotionDto m) l.PartMotions) }

let private ofLayerDto (l: LayerDto) : LayerTemplate =
    let motions =
        match l.PartMotions with
        | None -> Map.empty
        | Some map -> Map.map (fun _ m -> ofPartMotionDto m) map
    { Name = l.Name
      AssetId = l.AssetId
      Placement = ofTransformDto l.Placement
      Settings = ofLayerSettingsDto l.Settings
      Link = l.Link
      Parts = Array.map ofPropDto l.Parts
      PartMotions = motions }

let private ofLegacyTemplate (t: TemplateDto) : LayerTemplate =
    let placement = ofEntityDto t.Base
    { Name = (if placement.Name = "" then t.AssetId else placement.Name)
      AssetId = t.AssetId
      Placement = placement.Transform
      Settings = defaultLayerSettings
      Link = Entity.Editable
      Parts = Array.map ofPropDto t.Parts
      PartMotions = Map.empty }

let private toStagingDto (s: ZoneStaging) : StagingDto =
    { Layers = Some (Array.map toLayerDto s.Layers)
      Environment = None
      Light = toLightDto s.Light
      Skydome = toSkydomeDto s.Skydome
      Props = Array.map toPropDto s.Props }

let private ofStagingDto (legacy: bool) (s: StagingDto) : ZoneStaging =
    let layers =
        match s.Layers with
        | Some layers -> Array.map ofLayerDto layers
        | None when legacy ->
            match s.Environment with
            | Some template -> [| ofLegacyTemplate template |]
            | None -> [||]
        | None -> [||]
    { Layers = layers
      Light = ofLightDto s.Light
      Skydome = ofSkydomeDto s.Skydome
      Props = Array.map ofPropDto s.Props }

let private toActorDto (a: ActorState) : ActorDto =
    { Base = toEntityDto a.Base
      AssetId = a.AssetId
      ShowCollider = a.ShowCollider
      Physics = Some { Mobility = a.Physics.Mobility
                       Mass = a.Physics.Mass
                       Friction = a.Physics.Friction
                       Restitution = a.Physics.Restitution
                       GravityFactor = a.Physics.GravityFactor } }

let private ofActorDto (a: ActorDto) : ActorState =
    let physics =
        match a.Physics with
        | None -> dynamicPhysics
        | Some p ->
            if not (p.Mass >= minMass && p.Mass <= maxMass) then invalidArg "Physics.Mass" (sprintf "%g is outside [%g, %g]" p.Mass minMass maxMass)
            if not (p.Friction >= minFriction && p.Friction <= maxFriction) then invalidArg "Physics.Friction" (sprintf "%g is outside [%g, %g]" p.Friction minFriction maxFriction)
            if not (p.Restitution >= minRestitution && p.Restitution <= maxRestitution) then invalidArg "Physics.Restitution" (sprintf "%g is outside [%g, %g]" p.Restitution minRestitution maxRestitution)
            if not (p.GravityFactor >= minGravityFactor && p.GravityFactor <= maxGravityFactor) then invalidArg "Physics.GravityFactor" (sprintf "%g is outside [%g, %g]" p.GravityFactor minGravityFactor maxGravityFactor)
            { Mobility = p.Mobility; Mass = p.Mass; Friction = p.Friction; Restitution = p.Restitution; GravityFactor = p.GravityFactor }
    { Base = ofEntityDto a.Base; AssetId = a.AssetId; ShowCollider = a.ShowCollider; Physics = physics }

let private toWaypointDto (w: ScenarioWaypoint) : WaypointDto =
    { Base = toEntityDto w.Base; Next = w.Next }

let private ofWaypointDto (w: WaypointDto) : ScenarioWaypoint =
    { Base = ofEntityDto w.Base; Next = w.Next }

let private toTriggerCuesDto (c: TriggerCues) : TriggerCuesDto =
    { Enter = c.Enter; Exit = c.Exit; Interact = c.Interact }

let private ofTriggerCuesDto (c: TriggerCuesDto) : TriggerCues =
    { Enter = c.Enter; Exit = c.Exit; Interact = c.Interact }

let private toTriggerDto (t: TriggerState) : TriggerDto =
    { Base = toEntityDto t.Base; Radius = t.Radius; Height = t.Height; Prompt = t.Prompt; Cues = toTriggerCuesDto t.Cues }

let private ofTriggerDto (t: TriggerDto) : TriggerState =
    { Base = ofEntityDto t.Base; Radius = t.Radius; Height = t.Height; Prompt = t.Prompt; Cues = ofTriggerCuesDto t.Cues }

let private toZoneDto (z: ScenarioZone) : ZoneDto =
    { Staging = toStagingDto z.Staging
      Actors = Array.map toActorDto z.Actors
      Waypoints = Array.map toWaypointDto z.Waypoints
      Triggers = Array.map toTriggerDto z.Triggers }

let private ofZoneDto (legacy: bool) (z: ZoneDto) : ScenarioZone =
    { Staging = ofStagingDto legacy z.Staging
      Actors = Array.map ofActorDto z.Actors
      Waypoints = Array.map ofWaypointDto z.Waypoints
      Triggers = Array.map ofTriggerDto z.Triggers }

let private toContentsDto (c: ScenarioContents) : ContentsDto =
    { Zones = Map.map (fun _ z -> toZoneDto z) c.Zones; Cue = c.Cue }

let private ofContentsDto (legacy: bool) (c: ContentsDto) : ScenarioContents =
    { Zones = Map.map (fun _ z -> ofZoneDto legacy z) c.Zones; Cue = c.Cue }

// The library is ordered, so it becomes an ordered list of entries (a `Map` would sort by name and lose the
// authored order); `ofProject` rebuilds the `OMap` in that order (FR-004).
let private toProject (registry: Registry) : Project =
    { Version = projectVersion
      Scenarios =
        registry
        |> OMap.toSeq
        |> Seq.map (fun (name, contents) -> { Name = name; Contents = Option.map toContentsDto contents })
        |> Seq.toArray }

let private ofProject (project: Project) : Registry =
    if project.Version <> 1 && project.Version <> projectVersion then
        failwithf "project: unsupported version %d (expected %d or 1)" project.Version projectVersion
    else
    let legacy = project.Version = 1
    project.Scenarios
    |> Seq.map (fun entry -> entry.Name, Option.map (ofContentsDto legacy) entry.Contents)
    |> OMap.ofSeq1

// ── the codec ──

/// Pretty-printing always emits every record field, including `None`. Pane selections are optional
/// and absent in most layers, so strip an empty `Panes` field to keep existing project text unchanged.
let rec private stripEmptyPanes (symbol: Symbol) : Symbol =
    match symbol with
    | Symbol.Symbols (items, origin) ->
        let filtered =
            items
            |> List.map stripEmptyPanes
            |> List.filter (fun item ->
                match item with
                | Symbol.Symbols ([ Symbol.Atom (name, _); Symbol.Atom ("None", _) ], _) when name = "Panes" || name = "PartMotions" -> false
                | _ -> true)
        Symbol.Symbols(filtered, origin)
    | Symbol.Quote (inner, origin) -> Symbol.Quote(stripEmptyPanes inner, origin)
    | other -> other

let private prettyPrintProject (value: 'a) : string =
    let symbol = valueToSymbol value |> stripEmptyPanes
    PrettyPrinter.prettyPrintSymbol symbol PrettyPrinter.defaultPrinter

/// The library as s-syntax text (FR-002).
let encode (registry: Registry) : string =
    prettyPrintProject (toProject registry)

/// Text back to a library. Raises on malformed text or an unsupported version — both are the loader's to report.
let decode (text: string) : Registry =
    scvalue<Project> text |> ofProject

/// One scenario's bare contents as s-syntax (the MCP scenario fragment, spec 108).
let encodeContents (contents: ScenarioContents) : string =
    prettyPrintProject (toContentsDto contents)

/// Bare scenario-contents fragment text back to contents, or the failure's message when it cannot be read.
let tryDecodeContents (text: string) : Result<ScenarioContents, string> =
    try Ok (scvalue<ContentsDto> text |> ofContentsDto false) with ex -> Error ex.Message

/// One cue value as s-syntax (the MCP cue payload, spec 108).
let encodeCue (cue: Cue.Cue) : string =
    PrettyPrinter.prettyPrintValue cue PrettyPrinter.defaultPrinter

/// Cue s-syntax back to a cue value, or the failure's message when it cannot be read.
let tryDecodeCue (text: string) : Result<Cue.Cue, string> =
    try Ok (scvalue<Cue.Cue> text) with ex -> Error ex.Message

// ── the file read and write ──

/// The file's text, or `None` when it is absent (the expected first run, not an error).
let private readText (path: string) : string option =
    if File.Exists path then Some (File.ReadAllText path) else None

/// Text back to a library, or the failure's message when it cannot be read. The caller decides the policy.
let private tryDecode (text: string) : Result<Registry, string> =
    try Ok (decode text) with ex -> Error ex.Message

/// Write `text` atomically: a temporary file, then a rename over the target, so an interrupted write cannot
/// corrupt the last good file (FR-006). Reports a failure, leaving the last good file; true when it wrote.
let private writeAtomic (path: string) (text: string) : bool =
    let temporary = path + ".tmp"
    try
        do File.WriteAllText(temporary, text)
        do File.Move(temporary, path, true)
        true
    with ex ->
        do Diagnostics.reportf "project: '%s' could not be written (%s); keeping the previous file" path ex.Message
        if File.Exists temporary then
            try File.Delete temporary with _ -> ()
        false

/// Decode with the **startup** policy: a good file's library, or a reported empty library for a damaged one (FR-009).
let private decodeStartup (path: string) (text: string) : Registry =
    match tryDecode text with
    | Ok registry -> registry
    | Error message ->
        do Diagnostics.reportf "project: '%s' could not be read (%s); starting with an empty library" path message
        ScenarioRegistry.create ()

/// Read a project file. A missing file is the empty library — the expected first run, not an error (FR-008). A
/// file that cannot be read or parsed, or whose version is not understood, is reported and yields the empty
/// library, leaving the file untouched (FR-009).
let loadFrom (path: string) : Registry =
    match readText path with
    | None -> ScenarioRegistry.create ()
    | Some text -> decodeStartup path text

/// Write the library atomically (FR-006). A failure is reported and the write skipped, leaving the last good file.
let saveTo (path: string) (registry: Registry) : unit =
    ignore (writeAtomic path (encode registry))

// ── the store and the watch (spec 096, spec 105) ──

/// The persistence/watch state for one gameplay state: the library as last written (or loaded), the
/// last attempt, the file text, the poll/retry timers, and the failed-write flag. A reference type so
/// copies of the gameplay state share one watch state rather than forking it.
type Store =
    { // The library as last written (or loaded): the reference the change comparison is against.
      mutable LastWritten : Registry
      // The library of the last write **attempt**, successful or not. `LastWritten` records only success,
      // so this is what tells `persistFrame` that a failed attempt is the same edit rather than a new one.
      mutable LastAttempted : Registry
      // The file's text as last written or read: the reference an external change is compared against. It
      // closes the feedback loop — the game's own saves read back identical, so they are never reloaded.
      mutable LastText : string
      // The frame time banked toward the next poll, so the file is read once per interval, not once per frame.
      mutable Accumulator : float
      // A failed write is retried, but not once per frame: the edit is still pending and `LastWritten` must
      // not advance until it lands (FR-003, research D6).
      mutable WriteFailed : bool
      mutable RetryAccumulator : float }

let createStore () : Store =
    let empty = ScenarioRegistry.create ()
    { LastWritten = empty
      LastAttempted = empty
      LastText = ""
      Accumulator = 0.0
      WriteFailed = false
      RetryAccumulator = 0.0 }

// The poll interval: at most one read of the file per this many seconds (FR-001).
let private pollSeconds = 0.25

// The retry interval after a failed write: at most one attempt (and one report) per this many seconds.
let private retrySeconds = 0.5

/// Load the project file once, remembering it (FR-007).
let load (store: Store) : Registry =
    let text = readText projectPath
    let registry =
        match text with
        | None -> ScenarioRegistry.create ()
        | Some text -> decodeStartup projectPath text
    match text with Some text -> store.LastText <- text | None -> ()
    do store.LastWritten <- registry
    do store.LastAttempted <- registry
    store.WriteFailed <- false
    store.RetryAccumulator <- 0.0
    registry

/// Write the project file: one immediate attempt when `registry` is not the value last written, and a
/// retry of a previously failed attempt. The library is immutable, so every change — an add, clear,
/// register or delete, and the undo or redo of any of them — yields a new instance, so the comparison
/// is one reference check and an unchanged library writes nothing (FR-015). `LastWritten` and the
/// file's text advance only when the write succeeded, so a failed write is never mistaken for the
/// file's content (FR-006).
let persist (store: Store) (registry: Registry) : unit =
    if obj.ReferenceEquals (registry, store.LastWritten) && not store.WriteFailed then () else

    let text = encode registry
    store.LastAttempted <- registry
    if writeAtomic projectPath text then
        do store.LastText <- text
        do store.LastWritten <- registry
        store.WriteFailed <- false
        store.RetryAccumulator <- 0.0
    else
        store.WriteFailed <- true

/// Persist from the frame loop (FR-003): a new edit attempts immediately, and a failed attempt is
/// retried at most once per `retrySeconds`, so a persistent failure neither loses the edit nor writes
/// and reports every frame.
let persistFrame (store: Store) (dt: float) (registry: Registry) : unit =
    if not (obj.ReferenceEquals (registry, store.LastAttempted)) then
        do persist store registry
    elif store.WriteFailed then
        store.RetryAccumulator <- store.RetryAccumulator + dt
        if store.RetryAccumulator >= retrySeconds then
            store.RetryAccumulator <- 0.0
            do persist store registry

/// Whether the poll may run: only while the author is **editing**, and only when live reload is **on**. A pure
/// predicate, so the gate the frame applies is itself testable (FR-008).
let pollEnabled (editing: bool) (liveReload: bool) : bool = editing && liveReload

/// Read the file at most once per interval; when an **external** change is found and decodes, return the reloaded
/// library. `None` means nothing to do — not yet due, unchanged (the game's own write, or a no-op rewrite), absent,
/// or undecodable; the last is reported and retried next interval, leaving the running library alone
/// (FR-001–FR-005, FR-007).
let pollExternal (store: Store) (dt: float) : Registry option =
    store.Accumulator <- store.Accumulator + dt
    if store.Accumulator < pollSeconds then None else

    do store.Accumulator <- 0.0
    match readText projectPath with
    | None -> None
    | Some text ->
    if text = store.LastText then None else

    match tryDecode text with
    | Ok registry ->
        do store.LastText <- text
        do store.LastWritten <- registry
        do store.LastAttempted <- registry
        store.WriteFailed <- false
        store.RetryAccumulator <- 0.0
        Some registry
    | Error message ->
        do Diagnostics.reportf "project: '%s' changed but could not be read (%s); keeping the running library" projectPath message
        None
