module TestSupport

// Shared device-free fixtures. An environment asset is built in the **loaded** shape (its whole unit
// present, GPU handles defaulted) so the real `Zone`/physics/render paths run headlessly; the GPU device
// is never dereferenced on those paths. Everything here is a function rather than a module-level value,
// so no test fact can observe another's mutations.

open System
open System.Collections.Generic
open System.IO
open System.Numerics
open Xunit
open Prime
open Cue
open EnvironmentAsset

// ── environments and props ──

let bounds : Gltf.Bounds =
    { Min = Vector3.Zero; Max = Vector3.One }

// A device-free opaque material for data-only fixtures (never dereferenced on headless paths).
let opaqueMaterial () : Texture.Material =
    { PaneFinish = None
      BaseColor = Vector4.One
      Metallic = 0.0f
      Roughness = 0.8f
      Emissive = Vector3.Zero
      HasAlbedo = false
      HasNormal = false
      HasMetallicRoughness = false
      HasEmissive = false
      NormalTwoComponent = false
      Bindings = [||]
      AlphaMode = Gltf.Opaque
      AlphaCutoff = 0.5f
      DoubleSided = false }

// A submesh with data-only geometry and defaulted GPU handles (never read on these paths).
let loadedSubmesh (positions: float32 array) (indices: int array) : LoadedSubmesh =
    { LoadedSubmesh.Positions = positions
      Normals = Array.zeroCreate positions.Length
      Uvs = Array.zeroCreate (positions.Length / 3 * 2)
      Indices = indices
      MaterialIndex = -1
      Mesh = Unchecked.defaultof<StaticMesh.StaticMesh>
      Material = opaqueMaterial ()
      Bounds = Gltf.boundsOfPositions positions }

/// One triangle: the geometry every headless room/prop fixture uses.
let triangleSubmesh () : LoadedSubmesh =
    loadedSubmesh
        [| 0.0f; 0.0f; 0.0f;  1.0f; 0.0f; 0.0f;  0.0f; 1.0f; 0.0f |]
        [| 0; 1; 2 |]

/// An environment part: a named node covering `submeshCount` submeshes from `submeshIndex`.
let environmentPart (name: string) (submeshIndex: int) (submeshCount: int) : EnvironmentPart =
    { Name = name
      HierarchyPath = name
      World = Matrix4x4.Identity
      Bounds = bounds
      SubmeshIndex = submeshIndex
      SubmeshCount = submeshCount }

// An environment/prop asset in the loaded shape: its whole unit present, GPU handles defaulted.
let residentAsset (id: string) (submeshes: LoadedSubmesh array) (parts: EnvironmentPart array) : EnvironmentAsset =
    { Id = id
      Name = id
      ModelPath = ""
      Orientation = Quaternion.Identity
      LocalBounds = Some bounds
      Residency =
        Resident
            { EnvironmentLoaded.Submeshes = submeshes
              Parts = parts
              Bounds = bounds
              Materials = [||]
              SubmeshBytes = 0L
              TextureKeys = [||]
              Revision = newRevision () } }

/// An environment asset in the loaded shape derived from a parsed glTF model (GPU handles defaulted).
let residentAssetFromModel (id: string) (model: Gltf.Model) : EnvironmentAsset =
    let submeshes =
        model.Submeshes
        |> Array.map (fun s ->
            { LoadedSubmesh.Positions = s.Positions
              Normals = s.Normals
              Uvs = s.Uvs
              Indices = s.Indices
              MaterialIndex = s.Material
              Mesh = Unchecked.defaultof<StaticMesh.StaticMesh>
              Material = opaqueMaterial ()
              Bounds = Gltf.boundsOfPositions s.Positions })
    let parts =
        model.Parts
        |> Array.map (fun p ->
            { EnvironmentPart.Name = p.Name
              HierarchyPath = p.HierarchyPath
              World = p.World
              Bounds = model.Bounds
              SubmeshIndex = p.SubmeshIndex
              SubmeshCount = p.SubmeshCount })
    residentAsset id submeshes parts

/// The one-triangle room, with a single `wall` part covering its only submesh.
let roomAsset () : EnvironmentAsset =
    residentAsset "room" [| triangleSubmesh () |] [| environmentPart "wall" 0 1 |]

/// A two-part room (`left`, `right`) for motion tests that need independent leaves.
let motionRoomAsset () : EnvironmentAsset =
    residentAsset "room" [| triangleSubmesh (); triangleSubmesh () |]
        [| environmentPart "left" 0 1; environmentPart "right" 1 1 |]

/// Install a resident editable layer carrying the given motion definitions into the active zone.
let installMotionLayer
    (shared: SharedState.SharedState)
    (state: byref<GameplayState.GameplayState>)
    (assetId: string)
    (layerName: string)
    (definitions: Map<string, Entity.PartMotionDefinition>) : Entity.EnvironmentLayer =
    let zone = GameplayState.activeZone state
    let layer = Zone.createLayer zone assetId layerName
    let layer = { layer with Link = Entity.Linked; PartMotions = definitions }
    do Zone.installLayer zone state.Physics shared.Assets layer
    do Zone.setLayerLink zone state.Physics layer.Id Entity.Editable
    (Zone.tryLayer zone layer.Id).Value

/// The live part ref in `layer` with exact name `name`.
let private motionPartRef (zone: Zone.Zone) (layer: Entity.EnvironmentLayer) (name: string) : Entity.EntityRef =
    let slots = layer.Parts.Slots
    let mutable found = None
    let mutable i = 0
    while found.IsNone && i < slots.Length do
        let slot = &slots.[i]
        if slot.Alive && slot.Value.State.Base.Name = name then
            found <- Some (Entity.partRef layer.PartEpoch (uint32 i) slot.Generation)
        i <- i + 1
    match found with
    | Some ref -> ref
    | None -> failwithf "no part named '%s' in layer '%s'" name layer.Name

/// Find a live part by name in a zone's named layer.
let motionRef (zone: Zone.Zone) (layerName: string) (name: string) : Entity.EntityRef =
    let mutable layerOpt = None
    let mutable i = 0
    while layerOpt.IsNone && i < zone.LayerCount do
        if zone.Layers.[i].Name = layerName then layerOpt <- Some zone.Layers.[i]
        i <- i + 1
    match layerOpt with
    | Some layer -> motionPartRef zone layer name
    | None -> failwithf "no layer named '%s'" layerName

/// A part's live authored PhysicsAttachment (for sensor/body identity assertions).
let partAttachment (zone: Zone.Zone) (ref: Entity.EntityRef) : Entity.PhysicsAttachment<Entity.MeshCollider> =
    (Zone.tryLayerForPart zone ref).Value.Parts.Get { Index = ref.Index; Generation = ref.Generation } |> fun p -> p.Physics.Value

/// The one-triangle crate, a whole-model prop.
let crateAsset () : EnvironmentAsset =
    residentAsset "crate" [| triangleSubmesh () |] [||]

// ── managers and shared state ──

// A device-free asset manager: safe because the prop/part paths never dereference Device.
let manager
    (device: Gpu.Device)
    (actors: Dictionary<string, ActorAsset.ActorAsset>)
    (props: Dictionary<string, EnvironmentAsset>)
    (environments: Dictionary<string, EnvironmentAsset>) : Assets.AssetManager =
    { Device = device
      Root = ""
      Skies = [||]
      SkyPreparations = Dictionary()
      Actors = actors
      ActorsByName = Assets.indexByName actors
      Props = props
      Environments = environments
      Loader =
        lazy
            { Device = device
              White = Unchecked.defaultof<Texture.Texture>
              DefaultMaterial = Unchecked.defaultof<Texture.Material>
              Textures = Dictionary()
              ProjectTextures = Dictionary()
              ProjectTextureBytes = 0L
              ResidentTextureBytes = 0L
              Version = 0 }
      Cache = Lru.create ()
      ResidentBytes = 0L
      Pool = None
      Uploads = Dictionary<string, Assets.PendingUpload>()
      PinnedIds = HashSet<string>()
      AudioAssets = Dictionary<string, AudioAsset.AudioAsset>()
      Audio = Audio.unavailable
      ActorNamesCache = None
      MusicNamesCache = None
      SoundAssetsCache = None
      ReportRows = None
      ReportLines = None
      ReportTotal = None
      ReportVersion = -1
      ReportGeneration = 0
      ReportWrittenGeneration = -1 }

let private dictionaryOf (pairs: (string * 'T) list) : Dictionary<string, 'T> =
    let dictionary = Dictionary<string, 'T>()
    for (key, value) in pairs do dictionary.[key] <- value
    dictionary

/// A device-free manager with the given actors, props and environments.
let managerWith
    (actors: (string * ActorAsset.ActorAsset) list)
    (props: (string * EnvironmentAsset) list)
    (environments: (string * EnvironmentAsset) list) : Assets.AssetManager =
    manager IntPtr.Zero (dictionaryOf actors) (dictionaryOf props) (dictionaryOf environments)

/// A device-free manager with no assets at all.
let emptyManager () : Assets.AssetManager =
    manager IntPtr.Zero (Dictionary()) (Dictionary()) (Dictionary())

/// A headless `SharedState`: a device-free empty manager whose audio is `unavailable`, an empty mix, a
/// fresh rack and a device-free voice pool.
let headlessSharedWith (assets: Assets.AssetManager) : SharedState.SharedState =
    { Gpu = Unchecked.defaultof<Gpu.Gpu>
      Assets = assets
      Advents = OSet.ofSeq1 []
      Mix = Music.empty
      Rack = Music.newRack ()
      Voices = Sound.newVoices Audio.unavailable }

let headlessShared () : SharedState.SharedState =
    headlessSharedWith (emptyManager ())

// ── gameplay state ──

/// A headless gameplay state: `Unchecked.defaultof` for the GPU pieces, so every path that reads only
/// authored/runtime state runs with no device.
// ── spec 132 shader program fixtures ──

let private definition (name: string) (program: Surface.Program) : ShaderLibrary.ShaderDefinition =
    { ShaderLibrary.Name = name; Program = program }

let actorDefinition (name: string) : ShaderLibrary.ShaderDefinition =
    definition name Surface.defaultActor

let testShaderLibrary : ShaderLibrary.ShaderLibrary =
    ([ definition "Standard" Surface.defaultStandard
       definition "SchoolGlass" (Surface.Static (Surface.Window Surface.canonicalInside))
       actorDefinition "Anime" ] : ShaderLibrary.ShaderDefinition list)
    |> ShaderLibrary.ofList
    |> function Ok library -> library | Error reason -> failwith reason

let snapshotWith (library: ShaderLibrary.ShaderLibrary) (defaultActorShader: string option) (scenarios: ScenarioRegistry.Registry) : Project.Snapshot =
    { Textures = TextureLibrary.empty
      Shaders = library
      DefaultActorShader = Option.map Surface.ActorShaderReference defaultActorShader
      Scenarios = scenarios }

let testLayerSettings : Entity.LayerSettings =
    { Entity.defaultLayerSettings with Shader = Surface.staticShaderOnly "Standard" }

let testAssignment (name: string) : Surface.StaticAssignment = Surface.staticShaderOnly name

// ── spec 128/132 paint role, binding and program fixtures ──

/// Test-side declaration sugar: one primary channel's role and active name.
type Declaration =
    { Channel : SplatMap.PaintChannel
      Name : string
      Role : SplatMap.ChannelRole }

let declaration (channel: SplatMap.PaintChannel) (name: string) (role: SplatMap.ChannelRole) : Declaration =
    { Channel = channel; Name = name; Role = role }

let private channelLane
    (declarations: Declaration array)
    (textures: Map<SplatMap.PaintChannel, Surface.LayeredTexture>)
    (channel: SplatMap.PaintChannel) : Surface.ChannelDefinition =
    match declarations |> Array.tryFind (fun declaration -> declaration.Channel = channel) with
    | Some declaration ->
        match declaration.Role with
        | SplatMap.Blend -> Surface.Blend (declaration.Name, Map.tryFind channel textures)
        | SplatMap.Independent -> Surface.Independent declaration.Name
    | None ->
        match Map.tryFind channel textures with
        | Some texture -> Surface.Blend (SplatMap.channelName channel, Some texture)
        | None -> Surface.Unused

let channelsOf (declarations: Declaration array) (textures: Map<SplatMap.PaintChannel, Surface.LayeredTexture>) : Surface.GroundChannels =
    { Red = channelLane declarations textures SplatMap.Red
      Green = channelLane declarations textures SplatMap.Green
      Blue = channelLane declarations textures SplatMap.Blue
      Alpha = channelLane declarations textures SplatMap.Alpha }

let layeredSurface
    (base': Surface.GroundBase)
    (textures: Map<SplatMap.PaintChannel, Surface.LayeredTexture>)
    (declarations: Declaration array)
    (roughness: Surface.ScalarBinding option)
    (metallic: Surface.ScalarBinding option) : Surface.Ground =
    { Base = base'
      PrimaryName = "Ground"
      ExtraMaps = [||]
      Channels = channelsOf declarations textures
      Roughness = roughness
      Metallic = metallic }

/// A texture-free layered ground over an imported base with the given declarations/bindings.
let noTextureLayered
    (declarations: Declaration array)
    (roughness: Surface.ScalarBinding option)
    (metallic: Surface.ScalarBinding option) : Surface.Ground =
    layeredSurface Surface.ImportedBase Map.empty declarations roughness metallic

let standardProgram (ground: Surface.Ground) : Surface.Program =
    Surface.Static (Surface.Standard ground)

let grassProgram (ground: Surface.Ground) (effect: Grass.GrassEffect) : Surface.Program =
    Surface.Static (Surface.Grass (ground, effect))

let windowProgram (inside: Vector3) : Surface.Program =
    Surface.Static (Surface.Window inside)

let addLayeredDefinition (name: string) (program: Surface.Program) (library: ShaderLibrary.ShaderLibrary) : ShaderLibrary.ShaderLibrary =
    match ShaderLibrary.tryCreate name program library with
    | Ok value -> value
    | Error reason -> failwith reason

let rolesOf
    (red: SplatMap.ChannelRole)
    (green: SplatMap.ChannelRole)
    (blue: SplatMap.ChannelRole)
    (alpha: SplatMap.ChannelRole) : SplatMap.ChannelRoles =
    { Red = red; Green = green; Blue = blue; Alpha = alpha }

let mapWith (width: int) (height: int) (weights: byte array) (roles: SplatMap.ChannelRoles) : SplatMap.Map =
    { OriginX = 0.0f; OriginZ = 0.0f; ExtentX = 1.0f; ExtentZ = 1.0f
      Width = width; Height = height; Weights = weights; Roles = roles }

let paintSetOf (paint: SplatMap.Paint option) : SplatMap.PaintSet =
    match paint with
    | Some value -> Map.ofList [ SplatMap.Primary, value ]
    | None -> Map.empty

let paintOf (paints: SplatMap.PaintSet) : SplatMap.Paint option =
    Map.tryFind SplatMap.Primary paints

let primarySource (channel: SplatMap.PaintChannel) : SplatMap.PaintSource =
    { Map = SplatMap.Primary; Channel = channel }

let paintMap (width: int) (height: int) (weights: byte array) : SplatMap.Map =
    mapWith width height weights SplatMap.allBlendRoles

let withInside (inside: Vector3) (assignment: Surface.StaticAssignment) : Surface.StaticAssignment =
    { assignment with Overrides = { Inside = Some inside } }

let newZone () : Zone.Zone =
    let zone = Zone.create ()
    zone.Library <- testShaderLibrary
    zone

let headlessState () : GameplayState.GameplayState =
    let mutable state =
        GameplayState.create
            (Unchecked.defaultof<DebugDraw.DebugDraw>)
            (Unchecked.defaultof<DebugDraw.DebugDraw>)
            (Unchecked.defaultof<Ui.Ui>)
            (Unchecked.defaultof<Skydome.Skydome>)
    state.Shaders <- testShaderLibrary
    state.Zones.[GameplayState.startZone].Library <- testShaderLibrary
    state

/// A gameplay state whose start zone is `zone`, ready for the real `Zone`/`Spawning` paths.
let stateWithZone (zone: Zone.Zone) : GameplayState.GameplayState =
    let state = headlessState ()
    if obj.ReferenceEquals(zone.Library, ShaderLibrary.empty) then zone.Library <- testShaderLibrary
    state.Zones.[GameplayState.startZone] <- zone
    state

// ── entity constructors ──

let entity (name: string) : Entity.Entity =
    Entity.baseEntity name Entity.transformIdentity

// An actor value with no body or renderer: enough for the authored/state paths, which never touch them.
let actor (name: string) : Entity.Actor =
    { State =
        { Base = entity name
          AssetId = ""
          ShowCollider = false
          Physics = Entity.dynamicPhysics
          Shader = None }
      Physics = None
      Renderer = Unchecked.defaultof<ActorRender.ActorRender> }

let actorStateWithShader (name: string) (shader: string option) : Entity.ActorState =
    { Base = entity name
      AssetId = ""
      ShowCollider = false
      Physics = Entity.dynamicPhysics
      Shader = Option.map Surface.ActorShaderReference shader }

/// A placed actor carrying an explicit reference or an unassigned state.
let actorWithShader (name: string) (shader: string option) : Entity.Actor =
    let value = actor name
    { value with State = { value.State with Shader = Option.map Surface.ActorShaderReference shader } }

/// Repeated actor names in one zone stay distinguishable by placement index.
let actorStatesWithRepeatedName (name: string) (shaders: string option list) : Entity.ActorState array =
    [| for shader in shaders -> actorStateWithShader name shader |]

// A placed prop (a whole model) with no body or renderer.
let prop (name: string) : Entity.Prop =
    { State =
        { Base = entity name
          AssetId = Some "crate"
          SubmeshIndex = 0
          SubmeshCount = 0; Surfaces = Surface.emptyAssignments; Paints = Map.empty }
      Physics = None
      Renderer = Unchecked.defaultof<EnvironmentRender.EnvironmentRender>
      Runtime = Entity.noPartRuntimePose }

// An environment part value (a submesh range of the zone's loaded environment), with no body or renderer.
let part (name: string) : Entity.Prop =
    { State =
        { Base = entity name
          AssetId = None
          SubmeshIndex = 0
          SubmeshCount = 0; Surfaces = Surface.emptyAssignments; Paints = Map.empty }
      Physics = None
      Renderer = Unchecked.defaultof<EnvironmentRender.EnvironmentRender>
      Runtime = Entity.noPartRuntimePose }

// ── actor assets ──

/// A zero model: enough for `ActorRender.create` to hold no clip and pose nothing.
let emptyModel () : Iqm.Model =
    { Meshes = [||]
      Positions = [||]
      Normals = None
      Uvs = None
      BlendIndices = None
      BlendWeights = None
      Triangles = [||]
      Joints = [||]
      Poses = [||]
      Anims = [||]
      FrameChannels = [||]
      NumFrameChannels = 0
      PoseChannelOffsets = [||] }

/// An actor asset in the loaded shape, its GPU mesh defaulted: `ActorRender.create` builds a per-instance
/// renderer from it, and the zero-device buffers it creates are never read in these tests.
let actorAsset (id: string) : ActorAsset.ActorAsset =
    { Id = id
      Name = id
      ModelPath = ""
      Bounds = bounds
      MotionBounds = { JointBounds = [||]; Certain = false }
      Mesh = Unchecked.defaultof<Mesh.Mesh>
      Model = Actor.createModel (emptyModel ())
      Morphs = None
      Portraits = None
      SwayChains = [||]
      DiagnosticMaterial = Unchecked.defaultof<Texture.Material> }

// ── embedded morph IQM fixtures (spec 109) ──

let sugmFourCC : uint32 = 0x4D475553u // "SUGM"

let fourCC (text: string) : uint32 =
    uint32 (byte text.[0])
    ||| (uint32 (byte text.[1]) <<< 8)
    ||| (uint32 (byte text.[2]) <<< 16)
    ||| (uint32 (byte text.[3]) <<< 24)

let private alignUp (value: int) (alignment: int) : int =
    (value + alignment - 1) / alignment * alignment

let writeUInt32 (bytes: byte array) (offset: int) (value: uint32) : unit =
    BitConverter.GetBytes(value).CopyTo(bytes, offset)

let writeFloat (bytes: byte array) (offset: int) (value: float32) : unit =
    BitConverter.GetBytes(value).CopyTo(bytes, offset)

/// A minimal IQM v2 model carrying POSITION data and animation clips, for extension fixtures.
let iqmBytes (positions: float32 array) (anims: (string * int) array) : byte array =
    let text = ResizeArray<byte>()
    text.Add 0uy
    let addText (value: string) : int =
        let offset = text.Count
        for b in System.Text.Encoding.UTF8.GetBytes value do text.Add b
        text.Add 0uy
        offset
    let animOffsets = anims |> Array.map (fun (name, _) -> addText name)
    let textBytes = text.ToArray ()
    let ofsText = 124
    let ofsPositions = ofsText + alignUp textBytes.Length 4
    let positionBytes = positions |> Array.collect BitConverter.GetBytes
    let ofsVertexArrays = ofsPositions + positionBytes.Length
    let ofsAnims = ofsVertexArrays + 20
    let animBytes = Array.zeroCreate<byte> (anims.Length * 20)
    let mutable firstFrame = 0
    for i in 0 .. anims.Length - 1 do
        let (_, frames) = anims.[i]
        writeUInt32 animBytes (i * 20) (uint32 animOffsets.[i])
        writeUInt32 animBytes (i * 20 + 4) (uint32 firstFrame)
        writeUInt32 animBytes (i * 20 + 8) (uint32 frames)
        writeFloat animBytes (i * 20 + 12) 24f
        writeUInt32 animBytes (i * 20 + 16) 0u
        firstFrame <- firstFrame + frames
    let filesize = ofsAnims + animBytes.Length
    let output = Array.zeroCreate<byte> filesize
    System.Text.Encoding.ASCII.GetBytes("INTERQUAKEMODEL").CopyTo(output, 0)
    writeUInt32 output 16 2u
    writeUInt32 output 20 (uint32 filesize)
    writeUInt32 output 28 (uint32 textBytes.Length)
    writeUInt32 output 32 (uint32 ofsText)
    writeUInt32 output 40 (uint32 filesize)
    writeUInt32 output 44 1u
    writeUInt32 output 48 (uint32 (positions.Length / 3))
    writeUInt32 output 52 (uint32 ofsVertexArrays)
    writeUInt32 output 72 (uint32 filesize)
    writeUInt32 output 80 (uint32 filesize)
    writeUInt32 output 84 (uint32 anims.Length)
    writeUInt32 output 88 (uint32 ofsAnims)
    writeUInt32 output 92 (uint32 firstFrame)
    writeUInt32 output 100 (uint32 filesize)
    writeUInt32 output 108 (uint32 filesize)
    Array.blit textBytes 0 output ofsText textBytes.Length
    Array.blit positionBytes 0 output ofsPositions positionBytes.Length
    writeUInt32 output ofsVertexArrays 0u
    writeUInt32 output (ofsVertexArrays + 8) 7u
    writeUInt32 output (ofsVertexArrays + 12) 3u
    writeUInt32 output (ofsVertexArrays + 16) (uint32 ofsPositions)
    Array.blit animBytes 0 output ofsAnims animBytes.Length
    output

/// Append an IQM extension node and its payload, preserving every existing byte and offset.
let appendExtension (name: uint32) (payload: byte array) (iqm: byte array) : byte array =
    let numExtensions = BitConverter.ToUInt32(iqm, 116)
    let ofsExtensions = BitConverter.ToUInt32(iqm, 120)
    let mutable tail = 0
    let mutable node = int ofsExtensions
    for _ in 1 .. int numExtensions do
        tail <- node
        node <- int (BitConverter.ToUInt32(iqm, node + 12))
    let nodeOffset = alignUp iqm.Length 4
    let payloadOffset = alignUp (nodeOffset + 16) 16
    let output = Array.zeroCreate<byte> (payloadOffset + payload.Length)
    Array.blit iqm 0 output 0 iqm.Length
    writeUInt32 output 20 (uint32 output.Length)
    writeUInt32 output 116 (numExtensions + 1u)
    if numExtensions = 0u then writeUInt32 output 120 (uint32 nodeOffset)
    else writeUInt32 output (tail + 12) (uint32 nodeOffset)
    writeUInt32 output nodeOffset name
    writeUInt32 output (nodeOffset + 4) (uint32 payload.Length)
    writeUInt32 output (nodeOffset + 8) (uint32 payloadOffset)
    writeUInt32 output (nodeOffset + 12) 0u
    Array.blit payload 0 output payloadOffset payload.Length
    output

/// Pack sparse geometry entries `(vertex, control, position, normal)` and return `(bytes, entryBase)`.
let sugmGeometry (vertexCount: int) (entries: (int * int * Vector3 * Vector3) list) : byte array * int =
    let baseWords = alignUp (vertexCount + 1) 4
    let perVertex = Array.init vertexCount (fun _ -> ResizeArray<int * int * Vector3 * Vector3>())
    let sorted = entries |> List.sortBy (fun (vertex, control, _, _) -> vertex, control)
    for (vertex, control, pos, normal) in sorted do
        if vertex < 0 || vertex >= vertexCount then
            failwithf "fixture: vertex %d is outside %d vertices" vertex vertexCount
        perVertex.[vertex].Add(vertex, control, pos, normal)
    let offsets = Array.zeroCreate<int> (vertexCount + 1)
    let mutable recordCount = 0
    for v in 0 .. vertexCount - 1 do
        offsets.[v] <- recordCount
        recordCount <- recordCount + perVertex.[v].Count
    offsets.[vertexCount] <- recordCount
    let geometry = Array.zeroCreate<byte> (baseWords * 4 + recordCount * 32)
    for v in 0 .. vertexCount do
        writeUInt32 geometry (v * 4) (uint32 offsets.[v])
    let mutable record = 0
    for v in 0 .. vertexCount - 1 do
        for (_, control, pos, normal) in perVertex.[v] do
            let offset = baseWords * 4 + record * 32
            writeUInt32 geometry offset (uint32 control)
            writeFloat geometry (offset + 4) pos.X
            writeFloat geometry (offset + 8) pos.Y
            writeFloat geometry (offset + 12) pos.Z
            writeFloat geometry (offset + 16) normal.X
            writeFloat geometry (offset + 20) normal.Y
            writeFloat geometry (offset + 24) normal.Z
            writeUInt32 geometry (offset + 28) 0u
            record <- record + 1
    geometry, baseWords

/// Build a version-1 SUGM payload matching the extension contract.
let buildSugmPayload
    (vertexCount: int)
    (names: string array)
    (automaticCount: int)
    (frameCounts: int array)
    (clipSamples: float32 array array)
    (geometry: byte array)
    (entryBase: int) : byte array =
    let morphCount = names.Length
    let clipCount = frameCounts.Length
    if clipSamples.Length <> clipCount then
        failwith "fixture: clip sample arrays must match the clip count"
    let nameBlob = ResizeArray<byte>()
    let localOffsets = ResizeArray<int>()
    for name in names do
        localOffsets.Add nameBlob.Count
        for b in System.Text.Encoding.UTF8.GetBytes name do nameBlob.Add b
        nameBlob.Add 0uy
    let nameOffsetsOffset = alignUp 64 4
    let namesOffset = alignUp (nameOffsetsOffset + morphCount * 4) 4
    let namesLength = nameBlob.Count
    let clipsOffset = alignUp (namesOffset + namesLength) 4
    let geometryOffset = alignUp (clipsOffset + clipCount * 8) 16
    let geometryLength = geometry.Length
    let samplesOffset = alignUp (geometryOffset + geometryLength) 16
    let samples = ResizeArray<float32>()
    let clipRecords = ResizeArray<int * int>()
    let mutable running = 0
    for i in 0 .. clipCount - 1 do
        let clip = clipSamples.[i]
        let expected = if automaticCount = 0 then 0 else frameCounts.[i] * automaticCount
        if clip.Length <> expected then
            failwithf "fixture: clip %d has %d samples, expected %d" i clip.Length expected
        if automaticCount = 0 then
            clipRecords.Add(samplesOffset, 0)
        else
            clipRecords.Add(samplesOffset + running, clip.Length)
            running <- running + clip.Length * 4
            samples.AddRange clip
    let byteLength = alignUp (samplesOffset + samples.Count * 4) 4
    let payload = Array.zeroCreate<byte> byteLength
    for i in 0 .. localOffsets.Count - 1 do
        writeUInt32 payload (nameOffsetsOffset + i * 4) (uint32 (namesOffset + localOffsets.[i]))
    Array.blit (nameBlob.ToArray ()) 0 payload namesOffset namesLength
    for i in 0 .. clipRecords.Count - 1 do
        let (offset, count) = clipRecords.[i]
        writeUInt32 payload (clipsOffset + i * 8) (uint32 offset)
        writeUInt32 payload (clipsOffset + i * 8 + 4) (uint32 count)
    Array.blit geometry 0 payload geometryOffset geometryLength
    for i in 0 .. samples.Count - 1 do
        writeFloat payload (samplesOffset + i * 4) samples.[i]
    writeUInt32 payload 0 sugmFourCC
    writeUInt32 payload 4 1u
    writeUInt32 payload 8 (uint32 byteLength)
    writeUInt32 payload 12 (uint32 vertexCount)
    writeUInt32 payload 16 (uint32 morphCount)
    writeUInt32 payload 20 (uint32 automaticCount)
    writeUInt32 payload 24 (uint32 nameOffsetsOffset)
    writeUInt32 payload 28 (uint32 namesOffset)
    writeUInt32 payload 32 (uint32 namesLength)
    writeUInt32 payload 36 (uint32 clipCount)
    writeUInt32 payload 40 (uint32 clipsOffset)
    writeUInt32 payload 44 (uint32 geometryOffset)
    writeUInt32 payload 48 (uint32 geometryLength)
    writeUInt32 payload 52 (uint32 entryBase)
    writeUInt32 payload 56 (uint32 samplesOffset)
    writeUInt32 payload 60 (uint32 samples.Count)
    payload

let embeddedIqmWithPayload (positions: float32 array) (anims: (string * int) array) (payload: byte array) : byte array =
    appendExtension sugmFourCC payload (iqmBytes positions anims)

let embeddedIqm
    (positions: float32 array)
    (anims: (string * int) array)
    (names: string array)
    (automaticCount: int)
    (clipSamples: float32 array array)
    (geometry: byte array)
    (entryBase: int) : byte array =
    let frameCounts = anims |> Array.map snd
    let payload = buildSugmPayload (positions.Length / 3) names automaticCount frameCounts clipSamples geometry entryBase
    embeddedIqmWithPayload positions anims payload

// ── a populated classroom ──

/// A headless classroom rig: the `room` environment loaded into a fresh active zone, with one `crate`
/// prop placed. Returns the manager, the state and the active zone.
let populatedClassroom () : Assets.AssetManager * GameplayState.GameplayState * Zone.Zone =
    let assets = managerWith [] [ "crate", crateAsset () ] [ "room", roomAsset () ]
    let state = stateWithZone (Zone.create ())
    let zone = GameplayState.activeZone state
    let room = Zone.createLayer zone "room" "room"
    do Zone.installLayer zone state.Physics assets room
    do Zone.spawnProp zone state.Physics assets (entity "crate") "crate" |> ignore
    assets, state, zone

/// Install a fresh linked layer for `assetId` into a zone and return its layer id.
let installLinked (zone: Zone.Zone) (physics: Physics.World) (assets: Assets.AssetManager) (assetId: string) (name: string) : uint32 =
    let layer = { Zone.createLayer zone assetId name with Settings = testLayerSettings }
    do Zone.installLayer zone physics assets layer
    layer.Id

// ── assertions ──

/// Assert that `action` allocates no managed bytes on this thread. `warmup` runs first so tiered JIT
/// and one-time static initialisation fall outside the measurement; `iterations` is the measured run.
let assertAllocatesNothing (warmup: int) (iterations: int) (action: unit -> unit) : unit =
    for _ in 1 .. warmup do action ()
    let before = GC.GetAllocatedBytesForCurrentThread()
    for _ in 1 .. iterations do action ()
    let after = GC.GetAllocatedBytesForCurrentThread()
    Assert.Equal(0L, after - before)

let assertNear (tolerance: float32) (expected: float32) (actual: float32) : unit =
    Assert.True(abs (actual - expected) <= tolerance, sprintf "expected %f, got %f" expected actual)

let assertVec3 (tolerance: float32) (expected: Vector3) (actual: Vector3) : unit =
    Assert.True((expected - actual).Length() <= tolerance, sprintf "expected %A, got %A" expected actual)

/// Run `body` with a fresh temp directory as the process's current directory, deleting it recursively
/// afterwards. The suite serialises collections (`xunit.runner.json`), so the process-global directory
/// change is safe. The directory is passed to `body` as well as being the current directory.
/// Locate a checked-in repository fixture by walking up from the test output directory.
let repoFixturePath (relative: string) : string =
    let rec up (dir: DirectoryInfo) (depth: int) : string option =
        if depth > 8 then None
        else
        let candidate = Path.Combine(dir.FullName, relative)
        if File.Exists candidate then Some candidate
        elif dir.Parent = null then None
        else up dir.Parent (depth + 1)
    match up (DirectoryInfo(AppContext.BaseDirectory)) 0 with
    | Some path -> path
    | None -> failwithf "%s not found relative to the test output directory" relative

/// Whether a checked-in repository fixture exists, without throwing when absent.
let repoFixtureExists (relative: string) : bool =
    try
        ignore (repoFixturePath relative)
        true
    with _ -> false

/// Copy the project-texture fixture images into a disposable project root under `textures/`, plus
/// the out-of-directory rejection image under `actors/`.
let copyProjectTextureFixtures (root: string) : unit =
    let source = Path.GetDirectoryName(repoFixturePath "test/fixtures/textures/checker.png")
    let textures = Path.Combine(root, "textures")
    Directory.CreateDirectory textures |> ignore
    for file in Directory.GetFiles source do
        File.Copy(file, Path.Combine(textures, Path.GetFileName file))
    let actors = Path.Combine(root, "actors")
    Directory.CreateDirectory actors |> ignore
    File.Copy(repoFixturePath "test/fixtures/actors/outside.png", Path.Combine(actors, "outside.png"))

let withTempDir (body: string -> unit) : unit =
    let dir = Path.Combine(Path.GetTempPath(), sprintf "sugoi-test-%s" (Guid.NewGuid().ToString "N"))
    do Directory.CreateDirectory dir |> ignore
    let original = Directory.GetCurrentDirectory ()
    do Directory.SetCurrentDirectory dir
    try body dir
    finally
        do Directory.SetCurrentDirectory original
        do Directory.Delete(dir, true)

// ── cue authoring sugar (shared by the cue tests) ──

/// Authoring sugar: a list of ops as the cue they denote.
let seqOf (cues: Cue list) : Cue =
    match cues with
    | [] -> Fin
    | [ only ] -> only
    | head :: tail -> Sequence(head, FDeque.ofList tail)

/// A line's ending set and timeout as a test reads it: the author-facing summary, with the duration
/// appended when one is set so a timeout without `ByTimeout` is still visible.
let describeEndings (endings: Set<Dialogue.Ending>) (timeout: float voption) : string =
    let summary = Dialogue.summary endings timeout
    match timeout with
    | ValueSome seconds -> sprintf "%s@%g" summary seconds
    | ValueNone -> summary

/// The cue as a person (or the editor's panel) reads it. The in-flight `WaitState` renders as the `Wait`
/// it came from: the view is what is left to run, and its front is the running op.
let rec describe (cue: Cue) : string =
    match cue with
    | Fin -> "Fin"
    | Sequence (current, rest) ->
        let parts = Seq.append (Seq.singleton (describe current)) (FDeque.toSeq rest |> Seq.map describe)
        "Seq[" + String.concat ", " parts + "]"
    | Parallel (l, r) -> sprintf "Par(%s, %s)" (describe l) (describe r)
    | Fork c -> sprintf "Fork(%s)" (describe c)
    | Loop (condition, body) ->
        let conditionText =
            match condition with
            | Always -> "Always"
            | Times count -> sprintf "Times %d" count
            | Until advent -> sprintf "Until %s" advent
        sprintf "Loop(%s, %s)" conditionText (describe body)
    | Wait s | WaitState (s, _) -> sprintf "Wait %g" s
    | FadeOut d | FadeOutState (_, d, _) -> sprintf "FadeOut %g" d
    | FadeIn d | FadeInState (_, d, _) -> sprintf "FadeIn %g" d
    | Exposit (t, _) -> sprintf "Exposit(%s)" t
    | ExpositWith (t, _, e, tm) -> sprintf "ExpositWith(%s,%s)" t (describeEndings e tm)
    | ExpositWait (t, _, e, tm) | ExpositWaitState (t, _, e, tm) -> sprintf "ExpositWait(%s,%s)" t (describeEndings e tm)
    | CloseExposition -> "CloseExposition"
    | Print t -> sprintf "Print(%s)" t
    | SetZone z -> sprintf "Zone(%s)" (z)
    | RemoveZone z -> sprintf "RemoveZone(%s)" (z)
    | AddActor (p, a, asset, w) -> sprintf "AddActor(%s,%s,%s,%s)" (p) a asset w
    | RemoveActor (p, a) -> sprintf "RemoveActor(%s,%s)" (p) a
    | Animate (p, a, clip, _, d) -> sprintf "Animate(%s,%s,%s,%g)" (p) a clip d
    | CrossFadeAnimation (p, a, f, t, _, d) -> sprintf "CrossFadeAnimation(%s,%s,%s,%s,%g)" (p) a f t d
    | Morph (p, a, m, _, d) -> sprintf "Morph(%s,%s,%s,%g)" (p) a m d
    | CrossFadeMorph (p, a, f, t, _, d) -> sprintf "CrossFadeMorph(%s,%s,%s,%s,%g)" (p) a f t d
    | BlendState (a, _, _, morph, f, t, _, _, _, _, _) ->
        if f = t then sprintf "%s(%s,%s)" (if morph then "Morph" else "Animate") a f
        else sprintf "%s(%s,%s,%s)" (if morph then "CrossFadeMorph" else "CrossFadeAnimation") a f t
    | MoveActor (a, p, _, _, _) -> sprintf "MoveActor(%s,%s)" a p
    | MoveActorState (a, _, _, _, _, _, _, _, _, _, _, _) -> sprintf "MoveActor(%s)" a
    | RotateActor (a, w, d) -> sprintf "RotateActor(%s,%s,%g)" a w d
    | RotateActorState (a, _, _, _, _, _, _) -> sprintf "RotateActor(%s)" a
    | EnablePlayer (p, a) -> sprintf "EnablePlayer(%s,%s)" (p) a
    | DisablePlayer (p, a) -> sprintf "DisablePlayer(%s,%s)" (p) a
    | EnableTrigger (p, t) -> sprintf "EnableTrigger(%s,%s)" (p) t
    | DisableTrigger (p, t) -> sprintf "DisableTrigger(%s,%s)" (p) t
    | SetCamera (p, w) -> sprintf "SetCamera(%s,%s)" (p) w
    | FlyCamera (p, path, _) -> sprintf "FlyCamera(%s,%s)" (p) path
    | FlyCameraState (path, _, _, _, _) -> sprintf "FlyCamera(%s)" path
    | AddAdvent m -> sprintf "Add(%s)" m
    | RemoveAdvent m -> sprintf "Remove(%s)" m
    | Await m | AwaitState m -> sprintf "Await(%s)" m
    | If (m, t, e) -> sprintf "If(%s, %s, %s)" m (describe t) (describe e)
    | ForkScenario scenario -> sprintf "ForkScenario(%s)" scenario
    | AddMusic song -> sprintf "AddMusic(%s)" song
    | RemoveMusic song -> sprintf "RemoveMusic(%s)" song
    | PlayMusic song -> sprintf "PlayMusic(%s)" song
    | StopMusic song -> sprintf "StopMusic(%s)" song
    | PlayBed -> "PlayBed"
    | StopBed -> "StopBed"
    | SetMusicLevel (song, level, d) -> sprintf "SetMusicLevel(%s,%g,%g)" song level d
    | SetMusicMaster (level, d) -> sprintf "SetMusicMaster(%g,%g)" level d
    | MusicLevelState (song, _, target, d, _) -> sprintf "MusicLevelState(%s,%g,%g)" song target d
    | MusicMasterState (_, target, d, _) -> sprintf "MusicMasterState(%g,%g)" target d
    | CrossFadeMusic (fromSong, toSong, d) -> sprintf "CrossFadeMusic(%s,%s,%g)" fromSong toSong d
    | CrossFadeMusicState (fromSong, toSong, _, _, d, _) -> sprintf "CrossFadeMusicState(%s,%s,%g)" fromSong toSong d
    | PlaySound sound -> sprintf "PlaySound(%s)" sound
    | OpenPart (p, layer, part, d) -> sprintf "OpenPart(%s,%s,%s,%g)" p layer part d
    | ClosePart (p, layer, part, d) -> sprintf "ClosePart(%s,%s,%s,%g)" p layer part d
    | SetPartOpenness (p, layer, part, openness, d) -> sprintf "SetPartOpenness(%s,%s,%s,%g,%g)" p layer part openness d
    | PartMotionState (op, p, token) -> sprintf "PartMotionState(%s,%s,%d)" op p token

// Two contiguous clips, including a nonzero IQM first frame (106).
let correctiveClips : Iqm.Anim array =
    [| { Name = "Idle"; FirstFrame = 0; NumFrames = 1; FrameRate = 24f; Loop = true }
       { Name = "Sit"; FirstFrame = 1; NumFrames = 2; FrameRate = 24f; Loop = false } |]


let mixedAsset () =
    let playback : Actor.MorphPlayback = { AutomaticCount = 1; Samples = [| 0.4f; 0f; 1f |]; ClipOffsets = [| 0; 1 |] }
    let morphs : ActorAsset.ActorMorphs =
        { Names = [|"Fit"; "Smile"|]; Count = 2; Playback = Some playback; EntryBase = 0u; Buffer = Unchecked.defaultof<_> }
    { actorAsset "aiko" with
        Model = Actor.createModel {emptyModel () with Anims = correctiveClips}
        Bounds = {Min = Vector3.Zero; Max = Vector3.One}
        Morphs = Some morphs }

// ── spec 129 grass fixtures ──

let grassEffect (density: float32) (height: float32) : Grass.GrassEffect =
    { Grass.defaultEffect with Density = SplatMap.ConstantValue density; Height = SplatMap.ConstantValue height }

let grassGround
    (base': Surface.GroundBase)
    (declarations: Declaration array) : Surface.Ground =
    { Base = base'
      PrimaryName = "Ground"
      ExtraMaps = [||]
      Channels = channelsOf declarations Map.empty
      Roughness = None
      Metallic = None }

let grassSurface
    (base': Surface.GroundBase)
    (declarations: Declaration array)
    (effect: Grass.GrassEffect) : Surface.Program =
    grassProgram (grassGround base' declarations) effect
