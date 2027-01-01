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

open System
open System.IO
open System.Numerics
open SplatMap
open System.Runtime.CompilerServices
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
type ActorDto = { Base : EntityDto; AssetId : string; ShowCollider : bool; Physics : ActorPhysicsDto option; Shader : string option }

[<SymbolicExpansion>]
type TextureResourceDto =
    { Name : string
      Albedo : string
      Normal : string option
      Roughness : string option
      Metallic : string option
      Emissive : string option }

[<SymbolicExpansion>]
type LayeredTextureDto =
    { Resource : string
      TileMetres : float32 }

[<SymbolicExpansion>]
type GroundBaseDto =
    | ImportedBase
    | ProjectBase of LayeredTextureDto

[<SymbolicExpansion>]
type ChannelDefinitionDto =
    | Unused
    | Blend of Name : string * Texture : LayeredTextureDto option
    | Independent of Name : string

[<SymbolicExpansion>]
type GroundChannelsDto =
    { Red : ChannelDefinitionDto
      Green : ChannelDefinitionDto
      Blue : ChannelDefinitionDto
      Alpha : ChannelDefinitionDto }

[<SymbolicExpansion>]
type PaintMapIdDto =
    | Primary
    | Extra of Id : string

[<SymbolicExpansion>]
type PaintSourceDto =
    { Map : PaintMapIdDto
      Channel : SplatMap.PaintChannel }

[<SymbolicExpansion>]
type ExtraChannelsDto =
    { Red : string option
      Green : string option
      Blue : string option
      Alpha : string option }

[<SymbolicExpansion>]
type ExtraMapDto =
    { Id : string
      Name : string
      Channels : ExtraChannelsDto }

[<SymbolicExpansion>]
type ScalarEndpointDto =
    | Explicit of float32
    | OriginalMaterial

[<SymbolicExpansion>]
type ScalarBindingDto =
    | Constant of float32
    | Painted of PaintSourceDto * ScalarEndpointDto * float32

[<SymbolicExpansion>]
type GrassBindingDto =
    | Constant of float32
    | Painted of PaintSourceDto * float32 * float32

[<SymbolicExpansion>]
type GrassColourModeDto =
    | Surface
    | Tinted
    | Custom

[<SymbolicExpansion>]
type GrassShadingDto =
    { RootShadeSparse : GrassBindingDto
      RootShadeDense : GrassBindingDto
      TipLighten : GrassBindingDto
      Transmission : GrassBindingDto
      LeafGain : GrassBindingDto
      PerBladeLean : GrassBindingDto
      CurvatureLean : GrassBindingDto
      ClumpLean : GrassBindingDto
      DiffuseFloor : GrassBindingDto
      SlopeBias : GrassBindingDto }

[<SymbolicExpansion>]
type GrassContrastDto =
    { ClumpBrightness : GrassBindingDto
      ClumpContrast : GrassBindingDto
      ColourGrouping : GrassBindingDto
      ColourPatchScale : GrassBindingDto
      WarmTint : Vec3Dto
      Shading : GrassShadingDto }

[<SymbolicExpansion>]
type GrassDto =
    { Enabled : bool
      Density : GrassBindingDto
      Height : GrassBindingDto
      Width : GrassBindingDto
      Curvature : GrassBindingDto
      Variation : GrassBindingDto
      WindResponse : GrassBindingDto
      MaxSlopeDegrees : GrassBindingDto
      ColourMode : GrassColourModeDto
      Tint : Vec3Dto
      Custom : Vec3Dto
      Contrast : GrassContrastDto }

[<SymbolicExpansion>]
type GroundDto =
    { Base : GroundBaseDto
      PrimaryName : string
      ExtraMaps : ExtraMapDto array
      Channels : GroundChannelsDto
      Roughness : ScalarBindingDto option
      Metallic : ScalarBindingDto option }

[<SymbolicExpansion>]
type ProgramDto =
    | Standard of GroundDto
    | Window of Vec3Dto
    | Grass of GroundDto * GrassDto
    | AnimeActor

[<SymbolicExpansion>]
type ShaderDefinitionDto =
    { Name : string
      Program : ProgramDto }

[<SymbolicExpansion>]
type ParameterOverridesDto =
    { Inside : Vec3Dto option }

[<SymbolicExpansion>]
type ShaderAssignmentDto =
    { Shader : string option
      Overrides : ParameterOverridesDto }

[<SymbolicExpansion>]
type SlotAssignmentDto =
    { MaterialIndex : int
      Assignment : ShaderAssignmentDto }

[<SymbolicExpansion>]
type AssignmentsDto =
    { Whole : ShaderAssignmentDto option
      Slots : SlotAssignmentDto array }

[<SymbolicExpansion>]
type PartSurfaceDto =
    { Name : string
      SubmeshIndex : int
      SubmeshCount : int
      Assignments : AssignmentsDto }

[<SymbolicExpansion>]
type ChannelRolesDto =
    { Red : SplatMap.ChannelRole
      Green : SplatMap.ChannelRole
      Blue : SplatMap.ChannelRole
      Alpha : SplatMap.ChannelRole }

[<SymbolicExpansion>]
type PaintRefDto =
    { Hash : string
      OriginX : float32
      OriginZ : float32
      ExtentX : float32
      ExtentZ : float32
      Width : int
      Height : int
      Roles : ChannelRolesDto }

[<SymbolicExpansion>]
type MapPaintDto =
    { Map : PaintMapIdDto
      Reference : PaintRefDto }

[<SymbolicExpansion>]
type PartPaintDto =
    { Name : string
      SubmeshIndex : int
      SubmeshCount : int
      Paints : MapPaintDto array }

[<SymbolicExpansion>]
type PropDto =
    { Base : EntityDto
      AssetId : string option
      SubmeshIndex : int
      SubmeshCount : int
      Surfaces : AssignmentsDto
      Paints : MapPaintDto array }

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
type LayerSettingsDto =
    { Visible : bool
      Collision : bool
      Streaming : LayerStreamingDto
      Shader : ShaderAssignmentDto
      PartSurfaces : PartSurfaceDto array
      PartPaints : PartPaintDto array }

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
type WindDto =
    { DirectionDegrees : float32
      SpeedMetresPerSecond : float32
      Strength : float32 }

[<SymbolicExpansion>]
type StagingDto =
    { Layers : LayerDto array option
      Environment : TemplateDto option
      Light : LightDto
      Skydome : SkydomeDto
      Wind : WindDto option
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

/// The file root: the format version, the shared shader library, the default actor shader and the scenario library.
[<SymbolicExpansion>]
type Project = { Version : int; Textures : TextureResourceDto array option; Shaders : ShaderDefinitionDto array; DefaultActorShader : string option; Scenarios : EntryDto array }

// ── the file ──

/// The project file's name, at the launch working directory (FR-007).
[<Literal>]
let projectPath = "project.manifest"

/// The current format version (FR-010; spec 132 simplified shader programs).
[<Literal>]
let projectVersion = 14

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

let private parseGuidText (text: string) : Guid option =
    match Guid.TryParseExact(text, "D") with
    | true, value when value <> Guid.Empty && String.Equals(text, value.ToString("D"), StringComparison.Ordinal) -> Some value
    | _ -> None

let private parseMapIdText (context: string) (text: string) : Guid =
    match parseGuidText text with
    | Some value -> value
    | None -> invalidArg context (sprintf "malformed map id '%s'" text)

let private toLayeredTextureDto (texture: Surface.LayeredTexture) : LayeredTextureDto =
    { Resource = texture.Resource; TileMetres = texture.TileMetres }

let private ofLayeredTextureDto (texture: LayeredTextureDto) : Surface.LayeredTexture =
    { Resource = texture.Resource.Trim(); TileMetres = texture.TileMetres }

let private toGroundBaseDto (baseValue: Surface.GroundBase) : GroundBaseDto =
    match baseValue with
    | Surface.ImportedBase -> GroundBaseDto.ImportedBase
    | Surface.ProjectBase texture -> GroundBaseDto.ProjectBase (toLayeredTextureDto texture)

let private ofGroundBaseDto (baseValue: GroundBaseDto) : Surface.GroundBase =
    match baseValue with
    | GroundBaseDto.ImportedBase -> Surface.ImportedBase
    | GroundBaseDto.ProjectBase texture -> Surface.ProjectBase (ofLayeredTextureDto texture)

let private toChannelDefinitionDto (definition: Surface.ChannelDefinition) : ChannelDefinitionDto =
    match definition with
    | Surface.ChannelDefinition.Unused -> ChannelDefinitionDto.Unused
    | Surface.ChannelDefinition.Blend (name, texture) -> ChannelDefinitionDto.Blend (name, Option.map toLayeredTextureDto texture)
    | Surface.ChannelDefinition.Independent name -> ChannelDefinitionDto.Independent name

let private ofChannelDefinitionDto (definition: ChannelDefinitionDto) : Surface.ChannelDefinition =
    match definition with
    | ChannelDefinitionDto.Unused -> Surface.ChannelDefinition.Unused
    | ChannelDefinitionDto.Blend (name, texture) -> Surface.ChannelDefinition.Blend (name, Option.map ofLayeredTextureDto texture)
    | ChannelDefinitionDto.Independent name -> Surface.ChannelDefinition.Independent name

let private toGroundChannelsDto (channels: Surface.GroundChannels) : GroundChannelsDto =
    { Red = toChannelDefinitionDto channels.Red
      Green = toChannelDefinitionDto channels.Green
      Blue = toChannelDefinitionDto channels.Blue
      Alpha = toChannelDefinitionDto channels.Alpha }

let private ofGroundChannelsDto (channels: GroundChannelsDto) : Surface.GroundChannels =
    { Red = ofChannelDefinitionDto channels.Red
      Green = ofChannelDefinitionDto channels.Green
      Blue = ofChannelDefinitionDto channels.Blue
      Alpha = ofChannelDefinitionDto channels.Alpha }

let private toPaintMapIdDto (id: SplatMap.PaintMapId) : PaintMapIdDto =
    match id with
    | SplatMap.Primary -> PaintMapIdDto.Primary
    | SplatMap.Extra guid -> PaintMapIdDto.Extra (guid.ToString("D"))

let private ofPaintMapIdDto (context: string) (id: PaintMapIdDto) : SplatMap.PaintMapId =
    match id with
    | PaintMapIdDto.Primary -> SplatMap.Primary
    | PaintMapIdDto.Extra text -> SplatMap.Extra (parseMapIdText context text)

let private toPaintSourceDto (source: SplatMap.PaintSource) : PaintSourceDto =
    { Map = toPaintMapIdDto source.Map; Channel = source.Channel }

let private ofPaintSourceDto (context: string) (source: PaintSourceDto) : SplatMap.PaintSource =
    { Map = ofPaintMapIdDto (context + " map") source.Map; Channel = source.Channel }

let private toScalarEndpointDto (endpoint: Surface.ScalarEndpoint) : ScalarEndpointDto =
    match endpoint with
    | Surface.Explicit value -> ScalarEndpointDto.Explicit value
    | Surface.OriginalMaterial -> ScalarEndpointDto.OriginalMaterial

let private ofScalarEndpointDto (endpoint: ScalarEndpointDto) : Surface.ScalarEndpoint =
    match endpoint with
    | ScalarEndpointDto.Explicit value -> Surface.Explicit value
    | ScalarEndpointDto.OriginalMaterial -> Surface.OriginalMaterial

let private toScalarBindingDto (binding: Surface.ScalarBinding) : ScalarBindingDto =
    match binding with
    | ConstantValue value -> ScalarBindingDto.Constant value
    | PaintedValue (source, zero, full) -> ScalarBindingDto.Painted (toPaintSourceDto source, toScalarEndpointDto zero, full)

let private ofScalarBindingDto (context: string) (binding: ScalarBindingDto) : Surface.ScalarBinding =
    match binding with
    | ScalarBindingDto.Constant value -> ConstantValue value
    | ScalarBindingDto.Painted (source, zero, full) -> PaintedValue (ofPaintSourceDto context source, ofScalarEndpointDto zero, full)

let private toGrassBindingDto (binding: Grass.GrassBinding) : GrassBindingDto =
    match binding with
    | ConstantValue value -> GrassBindingDto.Constant value
    | PaintedValue (source, zero, full) -> GrassBindingDto.Painted (toPaintSourceDto source, zero, full)

let private ofGrassBindingDto (context: string) (binding: GrassBindingDto) : Grass.GrassBinding =
    match binding with
    | GrassBindingDto.Constant value -> ConstantValue value
    | GrassBindingDto.Painted (source, zero, full) -> PaintedValue (ofPaintSourceDto context source, zero, full)

let private toGrassColourModeDto (mode: Grass.GrassColourMode) : GrassColourModeDto =
    match mode with
    | Grass.Surface -> GrassColourModeDto.Surface
    | Grass.Tinted -> GrassColourModeDto.Tinted
    | Grass.Custom -> GrassColourModeDto.Custom

let private ofGrassColourModeDto (mode: GrassColourModeDto) : Grass.GrassColourMode =
    match mode with
    | GrassColourModeDto.Surface -> Grass.Surface
    | GrassColourModeDto.Tinted -> Grass.Tinted
    | GrassColourModeDto.Custom -> Grass.Custom

let private toGrassShadingDto (shading: Grass.GrassShading) : GrassShadingDto =
    { RootShadeSparse = toGrassBindingDto shading.RootShadeSparse
      RootShadeDense = toGrassBindingDto shading.RootShadeDense
      TipLighten = toGrassBindingDto shading.TipLighten
      Transmission = toGrassBindingDto shading.Transmission
      LeafGain = toGrassBindingDto shading.LeafGain
      PerBladeLean = toGrassBindingDto shading.PerBladeLean
      CurvatureLean = toGrassBindingDto shading.CurvatureLean
      ClumpLean = toGrassBindingDto shading.ClumpLean
      DiffuseFloor = toGrassBindingDto shading.DiffuseFloor
      SlopeBias = toGrassBindingDto shading.SlopeBias }

let private ofGrassShadingDto (context: string) (shading: GrassShadingDto) : Grass.GrassShading =
    { RootShadeSparse = ofGrassBindingDto (context + " shading RootShadeSparse") shading.RootShadeSparse
      RootShadeDense = ofGrassBindingDto (context + " shading RootShadeDense") shading.RootShadeDense
      TipLighten = ofGrassBindingDto (context + " shading TipLighten") shading.TipLighten
      Transmission = ofGrassBindingDto (context + " shading Transmission") shading.Transmission
      LeafGain = ofGrassBindingDto (context + " shading LeafGain") shading.LeafGain
      PerBladeLean = ofGrassBindingDto (context + " shading PerBladeLean") shading.PerBladeLean
      CurvatureLean = ofGrassBindingDto (context + " shading CurvatureLean") shading.CurvatureLean
      ClumpLean = ofGrassBindingDto (context + " shading ClumpLean") shading.ClumpLean
      DiffuseFloor = ofGrassBindingDto (context + " shading DiffuseFloor") shading.DiffuseFloor
      SlopeBias = ofGrassBindingDto (context + " shading SlopeBias") shading.SlopeBias }

let private toGrassContrastDto (contrast: Grass.GrassContrast) : GrassContrastDto =
    { ClumpBrightness = toGrassBindingDto contrast.ClumpBrightness
      ClumpContrast = toGrassBindingDto contrast.ClumpContrast
      ColourGrouping = toGrassBindingDto contrast.ColourGrouping
      ColourPatchScale = toGrassBindingDto contrast.ColourPatchScale
      WarmTint = toVec3 contrast.WarmTint
      Shading = toGrassShadingDto contrast.Shading }

let private ofGrassContrastDto (context: string) (contrast: GrassContrastDto) : Grass.GrassContrast =
    { ClumpBrightness = ofGrassBindingDto (context + " contrast ClumpBrightness") contrast.ClumpBrightness
      ClumpContrast = ofGrassBindingDto (context + " contrast ClumpContrast") contrast.ClumpContrast
      ColourGrouping = ofGrassBindingDto (context + " contrast ColourGrouping") contrast.ColourGrouping
      ColourPatchScale = ofGrassBindingDto (context + " contrast ColourPatchScale") contrast.ColourPatchScale
      WarmTint = ofVec3 contrast.WarmTint
      Shading = ofGrassShadingDto context contrast.Shading }

let private toGrassDto (grass: Grass.GrassEffect) : GrassDto =
    { Enabled = grass.Enabled
      Density = toGrassBindingDto grass.Density
      Height = toGrassBindingDto grass.Height
      Width = toGrassBindingDto grass.Width
      Curvature = toGrassBindingDto grass.Curvature
      Variation = toGrassBindingDto grass.Variation
      WindResponse = toGrassBindingDto grass.WindResponse
      MaxSlopeDegrees = toGrassBindingDto grass.MaxSlopeDegrees
      ColourMode = toGrassColourModeDto grass.ColourMode
      Tint = toVec3 grass.Tint
      Custom = toVec3 grass.Custom
      Contrast = toGrassContrastDto grass.Contrast }

let private ofGrassDto (context: string) (grass: GrassDto) : Grass.GrassEffect =
    { Enabled = grass.Enabled
      Density = ofGrassBindingDto (context + " density") grass.Density
      Height = ofGrassBindingDto (context + " height") grass.Height
      Width = ofGrassBindingDto (context + " width") grass.Width
      Curvature = ofGrassBindingDto (context + " curvature") grass.Curvature
      Variation = ofGrassBindingDto (context + " variation") grass.Variation
      WindResponse = ofGrassBindingDto (context + " wind response") grass.WindResponse
      MaxSlopeDegrees = ofGrassBindingDto (context + " max slope") grass.MaxSlopeDegrees
      ColourMode = ofGrassColourModeDto grass.ColourMode
      Tint = ofVec3 grass.Tint
      Custom = ofVec3 grass.Custom
      Contrast = ofGrassContrastDto context grass.Contrast }

let private toWindDto (wind: Grass.WindSettings) : WindDto =
    { DirectionDegrees = wind.DirectionDegrees
      SpeedMetresPerSecond = wind.SpeedMetresPerSecond
      Strength = wind.Strength }

let private ofWindDto (wind: WindDto) : Grass.WindSettings =
    let value : Grass.WindSettings =
        { DirectionDegrees = wind.DirectionDegrees
          SpeedMetresPerSecond = wind.SpeedMetresPerSecond
          Strength = wind.Strength }
    match Grass.validateWind value with
    | Ok () -> value
    | Error reason -> invalidArg "Wind" reason

let private toExtraMapDto (map: SplatMap.ExtraMap) : ExtraMapDto =
    { Id = map.Id.ToString("D")
      Name = map.Name
      Channels =
        { Red = map.Channels.Red
          Green = map.Channels.Green
          Blue = map.Channels.Blue
          Alpha = map.Channels.Alpha } }

let private ofExtraMapDto (context: string) (dto: ExtraMapDto) : SplatMap.ExtraMap =
    { Id = parseMapIdText context dto.Id
      Name = dto.Name
      Channels =
        { Red = dto.Channels.Red
          Green = dto.Channels.Green
          Blue = dto.Channels.Blue
          Alpha = dto.Channels.Alpha } }

let private toGroundDto (ground: Surface.Ground) : GroundDto =
    { Base = toGroundBaseDto ground.Base
      PrimaryName = ground.PrimaryName
      ExtraMaps = ground.ExtraMaps |> Array.map toExtraMapDto
      Channels = toGroundChannelsDto ground.Channels
      Roughness = Option.map toScalarBindingDto ground.Roughness
      Metallic = Option.map toScalarBindingDto ground.Metallic }

let private ofGroundDto (context: string) (dto: GroundDto) : Surface.Ground =
    { Base = ofGroundBaseDto dto.Base
      PrimaryName = dto.PrimaryName
      ExtraMaps = dto.ExtraMaps |> Array.map (ofExtraMapDto (context + " extra map"))
      Channels = ofGroundChannelsDto dto.Channels
      Roughness = Option.map (ofScalarBindingDto (context + " roughness")) dto.Roughness
      Metallic = Option.map (ofScalarBindingDto (context + " metallic")) dto.Metallic }

let private toProgramDto (program: Surface.Program) : ProgramDto =
    match program with
    | Surface.Program.Static (Surface.StaticProgram.Standard ground) -> ProgramDto.Standard (toGroundDto ground)
    | Surface.Program.Static (Surface.StaticProgram.Window inside) -> ProgramDto.Window (toVec3 inside)
    | Surface.Program.Static (Surface.StaticProgram.Grass (ground, grass)) -> ProgramDto.Grass (toGroundDto ground, toGrassDto grass)
    | Surface.Program.Actor Surface.ActorProgram.AnimeActor -> ProgramDto.AnimeActor

let private ofProgramDto (dto: ProgramDto) : Surface.Program =
    match dto with
    | ProgramDto.Standard ground -> Surface.Program.Static (Surface.StaticProgram.Standard (ofGroundDto "program Standard" ground))
    | ProgramDto.Window inside -> Surface.Program.Static (Surface.StaticProgram.Window (ofVec3 inside))
    | ProgramDto.Grass (ground, grass) ->
        Surface.Program.Static (Surface.StaticProgram.Grass (ofGroundDto "program Grass" ground, ofGrassDto "program Grass" grass))
    | ProgramDto.AnimeActor -> Surface.Program.Actor Surface.ActorProgram.AnimeActor

let private toTextureResourceDto (resource: TextureLibrary.TextureResource) : TextureResourceDto =
    { Name = resource.Name; Albedo = resource.Albedo; Normal = resource.Normal; Roughness = resource.Roughness; Metallic = resource.Metallic; Emissive = resource.Emissive }

let private ofTextureResourceDto (resource: TextureResourceDto) : TextureLibrary.TextureResource =
    { Name = resource.Name; Albedo = resource.Albedo; Normal = resource.Normal; Roughness = resource.Roughness; Metallic = resource.Metallic; Emissive = resource.Emissive }

let private toShaderDefinitionDto (definition: ShaderLibrary.ShaderDefinition) : ShaderDefinitionDto =
    { Name = definition.Name
      Program = toProgramDto definition.Program }

let private ofShaderDefinitionDto (definition: ShaderDefinitionDto) : ShaderLibrary.ShaderDefinition =
    let context = sprintf "shader definition '%s'" (definition.Name.Trim())
    try
        { Name = definition.Name
          Program = ofProgramDto definition.Program }
    with ex -> invalidArg context ex.Message

let private toActorShaderName (reference: Surface.ActorShaderReference option) : string option =
    match reference with
    | None -> None
    | Some (Surface.ActorShaderReference name) -> Some name

let private resolveStaticReference (library: ShaderLibrary.ShaderLibrary option) (owner: string) (raw: string option) : Surface.StaticShaderReference option =
    match raw with
    | None -> None
    | Some value ->
        let name = value.Trim()
        if name = "" then invalidArg owner "shader definition name must be nonblank" else
        match library with
        | None -> Some (Surface.StaticShaderReference name)
        | Some library ->
        match ShaderLibrary.tryFind name library with
        | None -> invalidArg owner (sprintf "unknown shader definition '%s'" name)
        | Some definition ->
        match definition.Program with
        | Surface.Program.Actor Surface.ActorProgram.AnimeActor ->
            invalidArg owner (sprintf "shader definition '%s' is an AnimeActor definition and cannot be assigned to static targets" definition.Name)
        | Surface.Program.Static _ -> Some (Surface.StaticShaderReference definition.Name)

let private resolveActorReference (library: ShaderLibrary.ShaderLibrary option) (owner: string) (raw: string option) : Surface.ActorShaderReference option =
    match raw with
    | None -> None
    | Some value ->
        let name = value.Trim()
        if name = "" then invalidArg owner "actor shader name must be nonblank" else
        match library with
        | None -> Some (Surface.ActorShaderReference name)
        | Some library ->
        match ShaderLibrary.tryFind name library with
        | None -> invalidArg owner (sprintf "unknown shader definition '%s'" name)
        | Some definition ->
        match definition.Program with
        | Surface.Program.Actor Surface.ActorProgram.AnimeActor -> Some (Surface.ActorShaderReference definition.Name)
        | Surface.Program.Static _ ->
            invalidArg owner (sprintf "shader definition '%s' is not compatible with actors; actors require an AnimeActor definition" definition.Name)

let private toShaderAssignmentDto (assignment: Surface.StaticAssignment) : ShaderAssignmentDto =
    { Shader =
        match assignment.Shader with
        | Some (Surface.StaticShaderReference name) -> Some name
        | None -> None
      Overrides =
        { Inside =
            match assignment.Overrides.Inside with
            | None -> None
            | Some inside -> Some (toVec3 inside) } }

let private validateAssignmentInside (library: ShaderLibrary.ShaderLibrary option) (owner: string) (value: Surface.StaticAssignment) : unit =
    match value.Shader, value.Overrides.Inside with
    | Some (Surface.StaticShaderReference name), Some _ ->
        match library with
        | Some library ->
            match ShaderLibrary.tryFind name library with
            | Some definition ->
                match Surface.windowInside definition.Program with
                | ValueSome _ -> ()
                | ValueNone ->
                    invalidArg owner (sprintf "inside override requires a Window definition; definition '%s' is not a Window" definition.Name)
            | None -> ()
        | None -> ()
    | _ -> ()

let private ofShaderAssignmentDto (library: ShaderLibrary.ShaderLibrary option) (owner: string) (assignment: ShaderAssignmentDto) : Surface.StaticAssignment =
    let overrides : Surface.ParameterOverrides =
        { Inside =
            match assignment.Overrides.Inside with
            | None -> None
            | Some inside -> Some (ofVec3 inside) }
    let value : Surface.StaticAssignment =
        { Shader = resolveStaticReference library owner assignment.Shader
          Overrides = overrides }
    match Surface.validateStaticAssignment value with
    | Error reason -> invalidArg owner reason
    | Ok () ->
        validateAssignmentInside library owner value
        value

let private toAssignmentsDto (assignments: Surface.Assignments) : AssignmentsDto =
    let sorted = Surface.sortedAssignments assignments
    { Whole = Option.map toShaderAssignmentDto sorted.Whole
      Slots = sorted.Slots |> Array.map (fun (slot: Surface.SlotAssignment) -> { MaterialIndex = slot.MaterialIndex; Assignment = toShaderAssignmentDto slot.Assignment }) }

let private ofAssignmentsDto (library: ShaderLibrary.ShaderLibrary option) (owner: string) (assignments: AssignmentsDto) : Surface.Assignments =
    let value : Surface.Assignments =
        { Whole = Option.map (ofShaderAssignmentDto library (owner + ".Whole")) assignments.Whole
          Slots =
            assignments.Slots
            |> Array.map (fun (slot: SlotAssignmentDto) ->
                { MaterialIndex = slot.MaterialIndex
                  Assignment = ofShaderAssignmentDto library (sprintf "%s.Slot %d" owner slot.MaterialIndex) slot.Assignment }) }
    match Surface.validateAssignments value with
    | Ok () -> value
    | Error reason -> invalidArg owner reason

let private toChannelRolesDto (roles: SplatMap.ChannelRoles) : ChannelRolesDto =
    { Red = roles.Red; Green = roles.Green; Blue = roles.Blue; Alpha = roles.Alpha }

let private ofChannelRolesDto (roles: ChannelRolesDto) : SplatMap.ChannelRoles =
    { Red = roles.Red; Green = roles.Green; Blue = roles.Blue; Alpha = roles.Alpha }

let private toPaintRefDto (reference: SplatMap.Reference) : PaintRefDto =
    { Hash = reference.Hash
      OriginX = reference.OriginX
      OriginZ = reference.OriginZ
      ExtentX = reference.ExtentX
      ExtentZ = reference.ExtentZ
      Width = reference.Width
      Height = reference.Height
      Roles = toChannelRolesDto reference.Roles }

let private ofPaintRefDto (dto: PaintRefDto) : SplatMap.Reference =
    if obj.ReferenceEquals(dto.Roles, null)
       || obj.ReferenceEquals(dto.Roles.Red, null)
       || obj.ReferenceEquals(dto.Roles.Green, null)
       || obj.ReferenceEquals(dto.Roles.Blue, null)
       || obj.ReferenceEquals(dto.Roles.Alpha, null) then
        failwith "paint reference Roles must specify Red, Green, Blue and Alpha"
    { Hash = dto.Hash
      OriginX = dto.OriginX
      OriginZ = dto.OriginZ
      ExtentX = dto.ExtentX
      ExtentZ = dto.ExtentZ
      Width = dto.Width
      Height = dto.Height
      Roles = ofChannelRolesDto dto.Roles }

/// Loader for paint payloads; replaced around decode/load calls with the project-rooted or injected loader.
let mutable private paintLoader : SplatMap.Reference -> Result<byte[], string> = fun _ -> Error "paint payload was not loaded"

/// Paint maps are immutable once registered; cache their content identity and the root whose blob
/// has already been verified so unrelated saves neither rehash nor reread their payloads.
type private PaintIdentity =
    { Reference : SplatMap.Reference
      mutable VerifiedRoot : string option }

let private paintIdentities = ConditionalWeakTable<SplatMap.Map, PaintIdentity>()

let private paintIdentity (map: SplatMap.Map) : PaintIdentity =
    let mutable existing = Unchecked.defaultof<PaintIdentity>
    if paintIdentities.TryGetValue(map, &existing) then existing
    else
        let entry =
            { Reference = SplatMap.referenceOf map (SplatMap.hashMap map)
              VerifiedRoot = None }
        paintIdentities.Add(map, entry)
        entry

let private toPaintReference (paint: SplatMap.Paint) : SplatMap.Reference =
    match paint with
    | SplatMap.Paint.Painted map -> (paintIdentity map).Reference
    | SplatMap.Paint.Damaged (reference, _) -> reference

let private toMapPaintDto (id: SplatMap.PaintMapId) (paint: SplatMap.Paint) : MapPaintDto =
    { Map = toPaintMapIdDto id
      Reference = toPaintRefDto (toPaintReference paint) }

let private toPaintsDto (paints: SplatMap.PaintSet) : MapPaintDto array =
    paints
    |> Map.toList
    |> List.sortWith (fun (left, _) (right, _) -> SplatMap.compareMapIds left right)
    |> List.map (fun (id, paint) -> toMapPaintDto id paint)
    |> List.toArray

let private ofPaintReferenceDto (dto: PaintRefDto) : SplatMap.Paint =
    let reference = ofPaintRefDto dto
    match SplatMap.validateReference reference with
    | Error reason -> SplatMap.Paint.Damaged (reference, reason)
    | Ok () ->
        match paintLoader reference with
        | Error reason -> SplatMap.Paint.Damaged (reference, reason)
        | Ok bytes ->
            match SplatMap.decode reference bytes with
            | Error reason -> SplatMap.Paint.Damaged (reference, reason)
            | Ok map ->
                match SplatMap.validateMap map with
                | Ok () -> SplatMap.Paint.Painted map
                | Error reason -> SplatMap.Paint.Damaged (reference, reason)

let private paintRoles (paint: SplatMap.Paint) : SplatMap.ChannelRoles =
    match paint with
    | SplatMap.Paint.Painted map -> map.Roles
    | SplatMap.Paint.Damaged (reference, _) -> reference.Roles

let private allIndependentRoles (roles: SplatMap.ChannelRoles) : bool =
    roles.Red = SplatMap.ChannelRole.Independent
    && roles.Green = SplatMap.ChannelRole.Independent
    && roles.Blue = SplatMap.ChannelRole.Independent
    && roles.Alpha = SplatMap.ChannelRole.Independent

let private paintLayout (paint: SplatMap.Paint) : (float32 * float32 * float32 * float32 * int * int) voption =
    match paint with
    | SplatMap.Paint.Painted map -> ValueSome (map.OriginX, map.OriginZ, map.ExtentX, map.ExtentZ, map.Width, map.Height)
    | SplatMap.Paint.Damaged (reference, _) ->
        // A damaged map still records its intended layout; recovering it must stay compatible.
        match SplatMap.validateLayout reference.OriginX reference.OriginZ reference.ExtentX reference.ExtentZ reference.Width reference.Height with
        | Ok () -> ValueSome (reference.OriginX, reference.OriginZ, reference.ExtentX, reference.ExtentZ, reference.Width, reference.Height)
        | Error _ -> ValueNone

let private validatePaintSet (context: string) (paints: SplatMap.PaintSet) : unit =
    let mutable expectedLayout = ValueNone
    for KeyValue (id, paint) in paints do
        if id <> SplatMap.Primary && not (allIndependentRoles (paintRoles paint)) then
            invalidArg context (sprintf "map '%s' channels must all be Independent" (SplatMap.mapIdName id))
        match paintLayout paint with
        | ValueNone -> ()
        | ValueSome layout ->
            match expectedLayout with
            | ValueNone -> expectedLayout <- ValueSome layout
            | ValueSome expected when expected = layout -> ()
            | ValueSome _ ->
                invalidArg context (sprintf "map '%s' layout does not match the target's other maps" (SplatMap.mapIdName id))

let private ofPaintsDto (context: string) (dtos: MapPaintDto array) : SplatMap.PaintSet =
    let mutable paints : SplatMap.PaintSet = Map.empty
    let mutable seen : Set<SplatMap.PaintMapId> = Set.empty
    for dto in dtos do
        let id = ofPaintMapIdDto context dto.Map
        if seen.Contains id then
            invalidArg context (sprintf "map '%s' is duplicated" (SplatMap.mapIdName id))
        else
            seen <- seen.Add id
            paints <- Map.add id (ofPaintReferenceDto dto.Reference) paints
    validatePaintSet context paints
    paints

let private toPropDto (p: PropState) : PropDto =
    { Base = toEntityDto p.Base
      AssetId = p.AssetId
      SubmeshIndex = p.SubmeshIndex
      SubmeshCount = p.SubmeshCount
      Surfaces = toAssignmentsDto p.Surfaces
      Paints = toPaintsDto p.Paints }

let private ofPropDto (library: ShaderLibrary.ShaderLibrary option) (p: PropDto) : PropState =
    { Base = ofEntityDto p.Base
      AssetId = p.AssetId
      SubmeshIndex = p.SubmeshIndex
      SubmeshCount = p.SubmeshCount
      Surfaces = ofAssignmentsDto library (sprintf "Prop '%s'.Surfaces" p.Base.Name) p.Surfaces
      Paints = ofPaintsDto (sprintf "Prop '%s'" p.Base.Name) p.Paints }

/// Layer part snapshots must not carry standalone surfaces; the layer owns their assignments.
let private ofPartSnapshotDto (library: ShaderLibrary.ShaderLibrary option) (p: PropDto) : PropState =
    let assignments = ofAssignmentsDto library (sprintf "Layer part '%s'.Surfaces" p.Base.Name) p.Surfaces
    if Surface.hasAssignments assignments then
        invalidArg "Layer.Parts" (sprintf "part '%s' carries standalone surfaces; layer parts are owned by LayerSettings.PartSurfaces" p.Base.Name)
    { Base = ofEntityDto p.Base
      AssetId = p.AssetId
      SubmeshIndex = p.SubmeshIndex
      SubmeshCount = p.SubmeshCount
      Surfaces = Surface.emptyAssignments
      Paints = Map.empty }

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

let private toPartSurfaceDto (part: Surface.PartSurface) : PartSurfaceDto =
    { Name = part.Name
      SubmeshIndex = part.SubmeshIndex
      SubmeshCount = part.SubmeshCount
      Assignments = toAssignmentsDto part.Assignments }

let private ofPartSurfaceDto (library: ShaderLibrary.ShaderLibrary option) (part: PartSurfaceDto) : Surface.PartSurface =
    let owner = sprintf "PartSurfaces['%s' submeshes %d..%d]" part.Name part.SubmeshIndex (part.SubmeshIndex + part.SubmeshCount - 1)
    { Name = part.Name
      SubmeshIndex = part.SubmeshIndex
      SubmeshCount = part.SubmeshCount
      Assignments = ofAssignmentsDto library owner part.Assignments }

let private toPartPaintDto (entry: SplatMap.PartPaint) : PartPaintDto =
    { Name = entry.Name
      SubmeshIndex = entry.SubmeshIndex
      SubmeshCount = entry.SubmeshCount
      Paints = toPaintsDto entry.Paints }

let private ofPartPaintDto (context: string) (entry: PartPaintDto) : SplatMap.PartPaint =
    let partContext = sprintf "%s part '%s' (submeshes %d..%d)" context entry.Name entry.SubmeshIndex (entry.SubmeshIndex + entry.SubmeshCount - 1)
    { Name = entry.Name
      SubmeshIndex = entry.SubmeshIndex
      SubmeshCount = entry.SubmeshCount
      Paints = ofPaintsDto partContext entry.Paints }

let private toLayerSettingsDto (s: LayerSettings) : LayerSettingsDto =
    { Visible = s.Visible
      Collision = s.Collision
      Streaming = toLayerStreamingDto s.Streaming
      Shader = toShaderAssignmentDto s.Shader
      PartSurfaces = Array.map toPartSurfaceDto s.PartSurfaces
      PartPaints = Array.map toPartPaintDto s.PartPaints }

let private ofLayerSettingsDto (library: ShaderLibrary.ShaderLibrary option) (layerName: string) (s: LayerSettingsDto) : LayerSettings =
    let surfaces = Array.map (ofPartSurfaceDto library) s.PartSurfaces
    match Surface.validatePartSurfaces surfaces with
    | Error reason -> invalidArg "LayerSettings.PartSurfaces" (sprintf "layer '%s': %s" layerName reason)
    | Ok () ->
    let partPaints = Array.map (ofPartPaintDto (sprintf "layer '%s'" layerName)) s.PartPaints
    match EnvironmentLayer.validateRetainedPartPaints partPaints with
    | Error reason -> invalidArg "LayerSettings.PartPaints" (sprintf "layer '%s': %s" layerName reason)
    | Ok () ->
        { Visible = s.Visible
          Collision = s.Collision
          Streaming = ofLayerStreamingDto s.Streaming
          Shader = ofShaderAssignmentDto library (sprintf "layer '%s'.Shader" layerName) s.Shader
          PartSurfaces = surfaces
          PartPaints = partPaints }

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

let private ofLayerDto (library: ShaderLibrary.ShaderLibrary option) (l: LayerDto) : LayerTemplate =
    let motions =
        match l.PartMotions with
        | None -> Map.empty
        | Some map -> Map.map (fun _ m -> ofPartMotionDto m) map
    { Name = l.Name
      AssetId = l.AssetId
      Placement = ofTransformDto l.Placement
      Settings = ofLayerSettingsDto library l.Name l.Settings
      Link = l.Link
      Parts = Array.map (ofPartSnapshotDto library) l.Parts
      PartMotions = motions }

let private ofLegacyTemplate (library: ShaderLibrary.ShaderLibrary option) (t: TemplateDto) : LayerTemplate =
    let placement = ofEntityDto t.Base
    { Name = (if placement.Name = "" then t.AssetId else placement.Name)
      AssetId = t.AssetId
      Placement = placement.Transform
      Settings = defaultLayerSettings
      Link = Entity.Editable
      Parts = Array.map (ofPartSnapshotDto library) t.Parts
      PartMotions = Map.empty }

let private toStagingDto (s: ZoneStaging) : StagingDto =
    { Layers = Some (Array.map toLayerDto s.Layers)
      Environment = None
      Light = toLightDto s.Light
      Skydome = toSkydomeDto s.Skydome
      Wind = if s.Wind = Grass.defaultWind then None else Some (toWindDto s.Wind)
      Props = Array.map toPropDto s.Props }

let private ofStagingDto (library: ShaderLibrary.ShaderLibrary option) (s: StagingDto) : ZoneStaging =
    let layers =
        match s.Layers with
        | Some layers -> Array.map (ofLayerDto library) layers
        | None -> [||]
    { Layers = layers
      Light = ofLightDto s.Light
      Skydome = ofSkydomeDto s.Skydome
      Wind = match s.Wind with | Some wind -> ofWindDto wind | None -> Grass.defaultWind
      Props = Array.map (ofPropDto library) s.Props }

let private toActorDto (a: ActorState) : ActorDto =
    { Base = toEntityDto a.Base
      AssetId = a.AssetId
      ShowCollider = a.ShowCollider
      Physics = Some { Mobility = a.Physics.Mobility
                       Mass = a.Physics.Mass
                       Friction = a.Physics.Friction
                       Restitution = a.Physics.Restitution
                       GravityFactor = a.Physics.GravityFactor }
      Shader = toActorShaderName a.Shader }

let private ofActorDto (library: ShaderLibrary.ShaderLibrary option) (a: ActorDto) : ActorState =
    let physics =
        match a.Physics with
        | None -> dynamicPhysics
        | Some p ->
            if not (p.Mass >= minMass && p.Mass <= maxMass) then invalidArg "Physics.Mass" (sprintf "%g is outside [%g, %g]" p.Mass minMass maxMass)
            if not (p.Friction >= minFriction && p.Friction <= maxFriction) then invalidArg "Physics.Friction" (sprintf "%g is outside [%g, %g]" p.Friction minFriction maxFriction)
            if not (p.Restitution >= minRestitution && p.Restitution <= maxRestitution) then invalidArg "Physics.Restitution" (sprintf "%g is outside [%g, %g]" p.Restitution minRestitution maxRestitution)
            if not (p.GravityFactor >= minGravityFactor && p.GravityFactor <= maxGravityFactor) then invalidArg "Physics.GravityFactor" (sprintf "%g is outside [%g, %g]" p.GravityFactor minGravityFactor maxGravityFactor)
            { Mobility = p.Mobility; Mass = p.Mass; Friction = p.Friction; Restitution = p.Restitution; GravityFactor = p.GravityFactor }
    { Base = ofEntityDto a.Base
      AssetId = a.AssetId
      ShowCollider = a.ShowCollider
      Physics = physics
      Shader = resolveActorReference library (sprintf "Actor '%s'.Shader" a.Base.Name) a.Shader }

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

let private ofZoneDto (library: ShaderLibrary.ShaderLibrary option) (z: ZoneDto) : ScenarioZone =
    { Staging = ofStagingDto library z.Staging
      Actors = Array.map (ofActorDto library) z.Actors
      Waypoints = Array.map ofWaypointDto z.Waypoints
      Triggers = Array.map ofTriggerDto z.Triggers }

let private toContentsDto (c: ScenarioContents) : ContentsDto =
    { Zones = Map.map (fun _ z -> toZoneDto z) c.Zones; Cue = c.Cue }

let private ofContentsDto (library: ShaderLibrary.ShaderLibrary option) (c: ContentsDto) : ScenarioContents =
    { Zones = Map.map (fun _ z -> ofZoneDto library z) c.Zones; Cue = c.Cue }

/// Strict part-paint validation for scenario fragments and registration paths: a retained
/// `Damaged` reference whose metadata is invalid is rejected there, while project open keeps it.
let private validateContentsPartPaints (contents: ScenarioContents) : Result<unit, string> =
    let mutable failure = None
    for KeyValue (_, zone) in contents.Zones do
        for layer in zone.Staging.Layers do
            if failure.IsNone then
                match EnvironmentLayer.validatePartPaints layer.Settings.PartPaints with
                | Ok () -> ()
                | Error reason -> failure <- Some (sprintf "LayerSettings.PartPaints: layer '%s': %s" layer.Name reason)
    match failure with
    | Some reason -> Error reason
    | None -> Ok ()

// The library is ordered, so it becomes an ordered list of entries (a `Map` would sort by name and lose the
// authored order); `ofProject` rebuilds the `OMap` in that order (FR-004).
let private toProject (textures: TextureLibrary.TextureLibrary) (library: ShaderLibrary.ShaderLibrary) (defaultActorShader: Surface.ActorShaderReference option) (registry: Registry) : Project =
    let textureDtos =
        if Map.isEmpty textures then None
        else Some (textures |> TextureLibrary.definitions |> List.map toTextureResourceDto |> List.toArray)
    { Version = projectVersion
      Textures = textureDtos
      Shaders = library |> ShaderLibrary.definitions |> List.map toShaderDefinitionDto |> List.toArray
      DefaultActorShader = toActorShaderName defaultActorShader
      Scenarios =
        registry
        |> OMap.toSeq
        |> Seq.map (fun (name, contents) -> { Name = name; Contents = Option.map toContentsDto contents })
        |> Seq.toArray }

// ── paint payloads ──

let private stagingPaintEntries (staging: ZoneStaging) : SplatMap.Paint seq =
    seq {
        for prop in staging.Props do
            for KeyValue (_, paint) in prop.Paints do
                yield paint
        for layer in staging.Layers do
            for entry in layer.Settings.PartPaints do
                for KeyValue (_, paint) in entry.Paints do
                    yield paint
    }

let private registryPaintEntries (registry: Registry) : SplatMap.Paint seq =
    seq {
        for _, contentsOpt in OMap.toSeq registry do
            match contentsOpt with
            | None -> ()
            | Some contents ->
                for KeyValue (_, zone) in contents.Zones do
                    yield! stagingPaintEntries zone.Staging
    }

let private damagedPaintDetail (zoneName: string) (staging: ZoneStaging) : string option =
    let propFailure =
        staging.Props
        |> Array.tryPick (fun prop ->
            prop.Paints
            |> Map.toSeq
            |> Seq.tryPick (fun (_, paint) ->
                match paint with
                | SplatMap.Paint.Damaged (_, reason) -> Some (sprintf "zone '%s' prop '%s': %s" zoneName prop.Base.Name reason)
                | SplatMap.Paint.Painted _ -> None))
    match propFailure with
    | Some _ -> propFailure
    | None ->
        staging.Layers
        |> Array.tryPick (fun layer ->
            layer.Settings.PartPaints
            |> Array.tryPick (fun entry ->
                entry.Paints
                |> Map.toSeq
                |> Seq.tryPick (fun (_, paint) ->
                    match paint with
                    | SplatMap.Paint.Damaged (_, reason) ->
                        Some (sprintf "zone '%s' layer '%s' part '%s' (submeshes %d..%d): %s" zoneName layer.Name entry.Name entry.SubmeshIndex (entry.SubmeshIndex + entry.SubmeshCount - 1) reason)
                    | SplatMap.Paint.Painted _ -> None)))

/// First damaged paint target in a scenario's contents, with its identity and reason.
let damagedPaintInContents (contents: ScenarioContents) : string option =
    contents.Zones
    |> Seq.tryPick (fun (KeyValue (zoneName, zone)) -> damagedPaintDetail zoneName zone.Staging)

/// First damaged paint target in a scenario registry, with its identity and reason.
let damagedPaintInRegistry (registry: Registry) : string option =
    OMap.toSeq registry
    |> Seq.tryPick (fun (scenarioName, contentsOpt) ->
        match contentsOpt with
        | None -> None
        | Some contents ->
        match damagedPaintInContents contents with
        | Some detail -> Some (sprintf "scenario '%s' %s" scenarioName detail)
        | None -> None)

let hasDamagedPaint (registry: Registry) : bool =
    damagedPaintInRegistry registry |> Option.isSome

let hasDamagedPaintInContents (contents: ScenarioContents) : bool =
    damagedPaintInContents contents |> Option.isSome

let private ensureMapWritten (root: string) (map: SplatMap.Map) : Result<unit, string> =
    let identity = paintIdentity map
    let path = PaintStore.blobPath root identity.Reference.Hash
    match identity.VerifiedRoot with
    | Some verified when verified = root && File.Exists path -> Ok ()
    | _ ->
    match PaintStore.writeMapIfMissing root map with
    | Error reason -> Error reason
    | Ok _ ->
    identity.VerifiedRoot <- Some root
    Ok ()

let private ensureMapVerified (root: string) (map: SplatMap.Map) : Result<unit, string> =
    let identity = paintIdentity map
    match PaintStore.writeMapIfMissing root map with
    | Error reason -> Error reason
    | Ok _ ->
    identity.VerifiedRoot <- Some root
    Ok ()

let private ensurePaintsWrittenUsing (write: string -> SplatMap.Map -> Result<unit, string>) (root: string) (registry: Registry) : Result<unit, string> =
    let mutable result = Ok ()
    for paint in registryPaintEntries registry do
        if result.IsOk then
            match paint with
            | SplatMap.Paint.Painted map ->
                match write root map with
                | Error reason -> result <- Error reason
                | Ok _ -> ()
            | SplatMap.Paint.Damaged _ -> ()
    result

/// Write all painted registered payloads atomically before a manifest write. Already written and
/// content-addressed blobs are left in place; a failed write stops the sequence.
let ensurePaintsWritten (root: string) (registry: Registry) : Result<unit, string> =
    ensurePaintsWrittenUsing ensureMapWritten root registry

/// Explicit registration verification: reread/repair captured payloads even when a fast save
/// previously verified the same map identity.
let ensureRegisteredPaintsWritten (registry: Registry) : Result<unit, string> =
    let full = Path.GetFullPath projectPath
    let root =
        match Path.GetDirectoryName full with
        | null | "" -> "."
        | directory -> directory
    ensurePaintsWrittenUsing ensureMapVerified root registry

let private projectRootFor (path: string) : string =
    let full = Path.GetFullPath path
    match Path.GetDirectoryName full with
    | null | "" -> "."
    | directory -> directory

let private rootPaintLoader (root: string) (reference: SplatMap.Reference) : Result<byte[], string> =
    match PaintStore.readMap root reference with
    | Ok map -> Ok (SplatMap.encode map)
    | Error reason -> Error reason

let private validateStaticReference (library: ShaderLibrary.ShaderLibrary) (reference: Surface.StaticShaderReference) : Result<unit, string> =
    match reference with
    | Surface.StaticShaderReference raw ->
        let name = raw.Trim()
        if name = "" then Error "shader definition name must be nonblank" else
        match ShaderLibrary.tryFind name library with
        | None -> Error (sprintf "unknown shader definition '%s'" name)
        | Some definition ->
        match definition.Program with
        | Surface.Program.Actor Surface.ActorProgram.AnimeActor ->
            Error (sprintf "shader definition '%s' is an AnimeActor definition and cannot be assigned to static targets" definition.Name)
        | Surface.Program.Static _ -> Ok ()

let private resolveStaticChainChecked (library: ShaderLibrary.ShaderLibrary) (scopes: Surface.StaticAssignment option list) : Result<ShaderLibrary.ResolvedShader, string> =
    let mutable failure = None
    for scope in scopes do
        if failure.IsNone then
            match scope with
            | None -> ()
            | Some assignment ->
            match assignment.Shader with
            | None -> ()
            | Some reference ->
            match validateStaticReference library reference with
            | Ok () -> ()
            | Error reason -> failure <- Some reason

    match failure with
    | Some reason -> Error reason
    | None -> ShaderLibrary.resolveChain library scopes

let private validateChain (library: ShaderLibrary.ShaderLibrary) (context: string) (chain: Surface.StaticAssignment option list) : Result<unit, string> =
    match resolveStaticChainChecked library chain with
    | Ok _ -> Ok ()
    | Error reason -> Error (sprintf "%s: %s" context reason)

let private validateAssignmentsFor (library: ShaderLibrary.ShaderLibrary) (context: string) (parent: Surface.StaticAssignment option) (requireSelection: bool) (assignments: Surface.Assignments) : Result<unit, string> =
    let wholeResult =
        match assignments.Whole with
        | None when requireSelection -> Error (sprintf "%s: no shader definition selected" context)
        | None -> Ok ()
        | Some assignment when requireSelection && assignment.Shader.IsNone ->
            Error (sprintf "%s: no shader definition selected" context)
        | Some assignment ->
            match resolveStaticChainChecked library [ Some assignment; parent ] with
            | Ok _ -> Ok ()
            | Error reason -> Error (sprintf "%s: %s" context reason)
    match wholeResult with
    | Error reason -> Error reason
    | Ok () ->
    let mutable failure = None
    let mutable i = 0
    while failure.IsNone && i < assignments.Slots.Length do
        let slot = assignments.Slots.[i]
        if Surface.hasStaticAssignment slot.Assignment then
            match resolveStaticChainChecked library [ Some slot.Assignment; assignments.Whole; parent ] with
            | Ok _ -> ()
            | Error reason -> failure <- Some (sprintf "%s slot %d: %s" context slot.MaterialIndex reason)
        i <- i + 1
    match failure with
    | Some reason -> Error reason
    | None -> Ok ()

let private validateActorUses (library: ShaderLibrary.ShaderLibrary) (defaultActorShader: Surface.ActorShaderReference option) (registry: Registry) : Result<unit, string> =
    let mutable failure = None
    let check (result: Result<unit, string>) =
        if failure.IsNone then
            match result with
            | Ok () -> ()
            | Error reason -> failure <- Some reason
    check (ShaderLibrary.validateDefaultActorShader library defaultActorShader)
    for scenario in ScenarioRegistry.names registry do
        if failure.IsNone then
            match ScenarioRegistry.tryContents scenario registry with
            | None -> ()
            | Some contents ->
                for KeyValue (zoneName, zone) in contents.Zones do
                    if failure.IsNone then
                        for i in 0 .. zone.Actors.Length - 1 do
                            if failure.IsNone then
                                let actor = zone.Actors.[i]
                                let context = sprintf "scenario '%s' zone '%s' actor '%s' (placement %d)" scenario zoneName actor.Base.Name i
                                match actor.Shader with
                                | None -> check (Error (sprintf "%s: no shader definition selected" context))
                                | Some reference ->
                                match ShaderLibrary.resolveActor library (Some reference) with
                                | Ok _ -> ()
                                | Error reason -> check (Error (sprintf "%s: %s" context reason))
    match failure with
    | Some reason -> Error reason
    | None -> Ok ()

/// Whole-project validation for format 14: texture references, default actor shader, actor references,
/// mandatory layer/prop selections, definition references, override compatibility and parameter values.
let validateProjectWith (textures: TextureLibrary.TextureLibrary) (library: ShaderLibrary.ShaderLibrary) (defaultActorShader: Surface.ActorShaderReference option) (registry: Registry) : Result<unit, string> =
    let mutable failure = None
    let check (context: string) (result: Result<unit, string>) =
        if failure.IsNone then
            match result with
            | Ok () -> ()
            | Error reason -> failure <- Some reason
    check "project shader texture references" <| ShaderLibrary.validateTextureReferences textures library
    if failure.IsNone then
        check "project actors" <| validateActorUses library defaultActorShader registry
    for scenarioName, contentsOpt in OMap.toSeq registry do
        match contentsOpt with
        | None -> ()
        | Some contents ->
            for KeyValue (zoneName, zone) in contents.Zones do
                let staging = zone.Staging
                for layer in staging.Layers do
                    let layerContext = sprintf "scenario '%s' zone '%s' layer '%s'" scenarioName zoneName layer.Name
                    match layer.Settings.Shader.Shader with
                    | None -> check layerContext (Error (sprintf "%s: no shader definition selected" layerContext))
                    | Some _ ->
                        match resolveStaticChainChecked library [ Some layer.Settings.Shader ] with
                        | Ok _ -> ()
                        | Error reason -> check layerContext (Error (sprintf "%s: %s" layerContext reason))
                    for part in layer.Settings.PartSurfaces do
                        let partContext = sprintf "%s part surface '%s' (submeshes %d..%d)" layerContext part.Name part.SubmeshIndex (part.SubmeshIndex + part.SubmeshCount - 1)
                        check partContext (validateAssignmentsFor library partContext (Some layer.Settings.Shader) false part.Assignments)
                for prop in staging.Props do
                    let propContext = sprintf "scenario '%s' zone '%s' prop '%s'" scenarioName zoneName prop.Base.Name
                    check propContext (validateAssignmentsFor library propContext None true prop.Surfaces)
    match failure with
    | Some reason -> Error reason
    | None -> Ok ()

let validateProject (library: ShaderLibrary.ShaderLibrary) (defaultActorShader: Surface.ActorShaderReference option) (registry: Registry) : Result<unit, string> =
    validateProjectWith TextureLibrary.empty library defaultActorShader registry

let private ofProject (project: Project) : TextureLibrary.TextureLibrary * ShaderLibrary.ShaderLibrary * Surface.ActorShaderReference option * Registry =
    if project.Version <> projectVersion then
        failwithf "project: unsupported version %d (expected %d)" project.Version projectVersion
    else
    let texturesResult =
        project.Textures
        |> Option.defaultValue [||]
        |> Array.toList
        |> List.map ofTextureResourceDto
        |> TextureLibrary.ofList
    match texturesResult with
    | Error reason -> failwithf "project: %s" reason
    | Ok textures ->
    let library = project.Shaders |> Array.toList |> List.map ofShaderDefinitionDto |> ShaderLibrary.ofList
    match library with
    | Error reason -> failwithf "project: %s" reason
    | Ok library ->
    let registry =
        project.Scenarios
        |> Seq.map (fun entry -> entry.Name, Option.map (ofContentsDto (Some library)) entry.Contents)
        |> OMap.ofSeq1
    let defaultActorShader = resolveActorReference (Some library) "default actor shader" project.DefaultActorShader
    match validateProjectWith textures library defaultActorShader registry with
    | Error reason -> failwithf "project: %s" reason
    | Ok () -> textures, library, defaultActorShader, registry

// ── the codec ──

// Enclosing-name extraction for a decode failure: the scenario entry and zone map key, when the
// failing text is a project file or a scenario contents fragment.
let private matchingBracket (text: string) (start: int) : int =
    let mutable depth = 0
    let mutable i = start
    let mutable result = text.Length - 1
    let mutable finished = false
    let mutable inString = false
    while not finished && i < text.Length do
        let c = text.[i]
        if inString then
            if c = '\\' then i <- i + 1
            elif c = '"' then inString <- false
        else
            match c with
            | '"' -> inString <- true
            | '[' -> depth <- depth + 1
            | ']' ->
                depth <- depth - 1
                if depth = 0 then
                    result <- i
                    finished <- true
            | _ -> ()
        i <- i + 1
    result

let private childNodes (text: string) (start: int) (finish: int) : (int * int) array =
    let collected = ResizeArray<int * int>()
    let mutable i = start + 1
    while i < finish do
        if text.[i] = '[' then
            let close = matchingBracket text i
            do collected.Add((i, close))
            i <- close + 1
        elif text.[i] = '"' then
            let mutable j = i + 1
            while j < finish && text.[j] <> '"' do
                if text.[j] = '\\' then j <- j + 1
                j <- j + 1
            i <- j + 1
        else i <- i + 1
    collected.ToArray()

let private nodeToken (text: string) (start: int) (finish: int) : string =
    let mutable i = start + 1
    while i < finish && Char.IsWhiteSpace text.[i] do i <- i + 1
    let mutable j = i
    while j < finish && not (Char.IsWhiteSpace text.[j]) && text.[j] <> '[' && text.[j] <> ']' && text.[j] <> '"' do j <- j + 1
    if j > i then text.Substring(i, j - i) else ""

let private fieldStringValue (text: string) (start: int) (finish: int) : string =
    let mutable i = start + 1
    while i < finish && not (Char.IsWhiteSpace text.[i]) && text.[i] <> '[' && text.[i] <> ']' do i <- i + 1
    while i < finish && Char.IsWhiteSpace text.[i] do i <- i + 1
    if i < finish && text.[i] = '"' then
        let stop = text.IndexOf('"', i + 1)
        if stop > i then text.Substring(i + 1, stop - i - 1) else ""
    else
        let mutable j = i
        while j < finish && not (Char.IsWhiteSpace text.[j]) && text.[j] <> '[' && text.[j] <> ']' do j <- j + 1
        if j > i then text.Substring(i, j - i) else ""

let private enclosingStarts (text: string) (index: int) : int list =
    let stack = ResizeArray<int>()
    let mutable i = 0
    let mutable inString = false
    while i < index do
        let c = text.[i]
        if inString then
            if c = '\\' then i <- i + 1
            elif c = '"' then inString <- false
        else
            match c with
            | '"' -> inString <- true
            | '[' -> do stack.Add i
            | ']' -> if stack.Count > 0 then stack.RemoveAt(stack.Count - 1)
            | _ -> ()
        i <- i + 1
    List.ofSeq stack

let private enclosingScenario (text: string) (index: int) : string option =
    let scenarioNode =
        enclosingStarts text index
        |> List.tryFind (fun start -> nodeToken text start (matchingBracket text start) = "Scenarios")
    match scenarioNode with
    | None -> None
    | Some start ->
        let finish = matchingBracket text start
        let contains (s: int, e: int) = s < index && index < e
        let listNode = childNodes text start finish |> Array.tryFind contains
        match listNode with
        | None -> None
        | Some (ls, le) ->
        let entry = childNodes text ls le |> Array.tryFind contains
        match entry with
        | None -> None
        | Some (es, ee) ->
            childNodes text es ee
            |> Array.tryPick (fun (fs, fe) ->
                if nodeToken text fs fe = "Name" then Some (fieldStringValue text fs fe) else None)

let private enclosingZone (text: string) (index: int) : string option =
    let zoneNode =
        enclosingStarts text index
        |> List.tryFind (fun start -> nodeToken text start (matchingBracket text start) = "Zones")
    match zoneNode with
    | None -> None
    | Some start ->
    let mutable found = None
    let mutable current = Some (start, matchingBracket text start)
    let mutable searching = true
    while searching do
        match current with
        | None -> searching <- false
        | Some (s, e) when s <> start && nodeToken text s e <> "" ->
            found <- Some (nodeToken text s e)
            searching <- false
        | Some (s, e) ->
            current <- childNodes text s e |> Array.tryFind (fun (cs, ce) -> cs < index && index < ce)
    found

/// Build a readable location for a decode failure from the offending conversion source and the
/// enclosing S-expression field path (scenario/zone/owner when recognisable).
let private decodeContext (text: string) (message: string) : string =
    let marker = "Conversion source: "
    let index = message.IndexOf(marker, StringComparison.Ordinal)
    let source = if index < 0 then "" else message.Substring(index + marker.Length)
    let stripWhitespace (value: string) = String(value |> Seq.filter (fun c -> not (Char.IsWhiteSpace c)) |> Seq.toArray)
    let compact = stripWhitespace text
    let compactSource = stripWhitespace source
    if compactSource.Length = 0 then "" else
    let compactIndex = compact.IndexOf(compactSource, StringComparison.Ordinal)
    if compactIndex < 0 then "" else

    // Map the compact index back to the original text.
    let mutable originalIndex = 0
    let mutable seen = 0
    while originalIndex < text.Length && seen < compactIndex do
        if not (Char.IsWhiteSpace text.[originalIndex]) then seen <- seen + 1
        originalIndex <- originalIndex + 1

    // Collect the enclosing field names from the bracket stack.
    let stack = ResizeArray<string option>()
    for i in 0 .. originalIndex - 1 do
        match text.[i] with
        | '[' ->
            let mutable j = i + 1
            while j < text.Length && Char.IsWhiteSpace text.[j] do j <- j + 1
            let mutable k = j
            while k < text.Length && not (Char.IsWhiteSpace text.[k]) && text.[k] <> '[' && text.[k] <> ']' do k <- k + 1
            let token = if k > j then text.Substring(j, k - j) else ""
            let entry = if token.Length = 0 || token.StartsWith "[" then None else Some token
            do stack.Add entry
        | ']' ->
            if stack.Count > 0 then do stack.RemoveAt(stack.Count - 1)
        | _ -> ()
    let path =
        [ for item in stack do
            match item with
            | Some name when name <> "Name" && name <> "Some" -> name
            | _ -> () ]
    let scope =
        if path |> List.contains "Slots" then "slot" else if path |> List.contains "Whole" then "Whole" else "value"
    let owner =
        let mutable found = ""
        let mutable i = text.LastIndexOf("[Name ", originalIndex, StringComparison.Ordinal)
        if i >= 0 then
            let start = i + "[Name ".Length
            if start < text.Length && text.[start] = '"' then
                let stop = text.IndexOf('"', start + 1)
                if stop > start + 1 then found <- text.Substring(start + 1, stop - start - 1)
            else
                let mutable stop = start
                while stop < text.Length && not (Char.IsWhiteSpace text.[stop]) && text.[stop] <> ']' do stop <- stop + 1
                if stop > start then found <- text.Substring(start, stop - start)
        found
    let location =
        match enclosingScenario text originalIndex, enclosingZone text originalIndex with
        | Some scenario, Some zone -> sprintf "scenario '%s' zone '%s'; " scenario zone
        | Some scenario, None -> sprintf "scenario '%s'; " scenario
        | None, Some zone -> sprintf "zone '%s'; " zone
        | None, None -> ""
    sprintf "%s%s%s; enclosing fields: %s" location (if owner = "" then "" else sprintf "in '%s' " owner) scope (String.Join(" > ", path))

let private withDecodeContext (text: string) (action: unit -> 'T) : 'T =
    try action () with ex ->
        let context = decodeContext text ex.Message
        if context = "" then reraise () else
        failwithf "%s (%s)" ex.Message context

/// Pretty-printing always emits every record field, including `None`. Part motions are optional and
/// absent in most layers, so strip an empty `PartMotions` field to keep project text compact.
let rec private stripEmptyPartMotions (symbol: Symbol) : Symbol =
    match symbol with
    | Symbol.Symbols (items, origin) ->
        let filtered =
            items
            |> List.map stripEmptyPartMotions
            |> List.filter (fun item ->
                match item with
                | Symbol.Symbols ([ Symbol.Atom (name, _); Symbol.Atom ("None", _) ], _) when name = "PartMotions" || name = "DefaultActorShader" -> false
                | _ -> true)
        Symbol.Symbols(filtered, origin)
    | Symbol.Quote (inner, origin) -> Symbol.Quote(stripEmptyPartMotions inner, origin)
    | other -> other

let private prettyPrintProject (value: 'a) : string =
    let symbol = valueToSymbol value |> stripEmptyPartMotions
    PrettyPrinter.prettyPrintSymbol symbol PrettyPrinter.defaultPrinter

// ── raw symbolic validation (Prime accepts duplicate/unknown record fields) ──

let private symbolFieldName (node: Symbol) : string option =
    match node with
    | Symbol.Symbols ([ Symbol.Atom (name, _) | Symbol.Text (name, _); _ ], _) -> Some name
    | _ -> None


let private symbolFieldPayload (field: Symbol) : Symbol option =
    match field with
    | Symbol.Symbols ([ _; value ], _) -> Some value
    | _ -> None

let private symbolFieldValue (name: string) (node: Symbol) : Symbol option =
    match node with
    | Symbol.Symbols (items, _) ->
        items
        |> List.tryPick (fun item ->
            match item with
            | Symbol.Symbols ([ (Symbol.Atom (key, _) | Symbol.Text (key, _)); value ], _) when key = name -> Some value
            | _ -> None)
    | _ -> None

let rec private symbolItems (node: Symbol) : Symbol list =
    match node with
    | Symbol.Symbols (items, _) -> items
    | Symbol.Quote (inner, _) -> symbolItems inner
    | _ -> []

let private symbolAtomName (node: Symbol) : string option =
    match node with
    | Symbol.Atom (name, _) | Symbol.Text (name, _) | Symbol.Number (name, _) -> Some name
    | _ -> None

let private symbolIsArray (node: Symbol) : bool =
    match node with
    | Symbol.Symbols _ | Symbol.Quote _ -> true
    | _ -> false

let private grassNumber (label: string) (minimum: float32) (maximum: float32) (node: Symbol) : unit =
    match symbolAtomName node with
    | None -> failwithf "grass: %s must be a number" label
    | Some text ->
    match Double.TryParse (text, Globalization.NumberStyles.Float, Globalization.CultureInfo.InvariantCulture) with
    | true, value when not (Double.IsNaN value) && not (Double.IsInfinity value) && value >= float minimum && value <= float maximum -> ()
    | true, _ -> failwithf "grass: %s %.4f must be finite and within %.3f..%.3f" label (Double.Parse (text, Globalization.CultureInfo.InvariantCulture)) minimum maximum
    | false, _ -> failwithf "grass: %s must be a number" label

let private finiteNumber (label: string) (node: Symbol) : unit =
    match symbolAtomName node with
    | None -> failwithf "%s must be a number" label
    | Some text ->
    match Double.TryParse (text, Globalization.NumberStyles.Float, Globalization.CultureInfo.InvariantCulture) with
    | true, value when Double.IsFinite value -> ()
    | true, _ -> failwithf "%s must be finite" label
    | false, _ -> failwithf "%s must be a number" label

let private grassFiniteNumber (label: string) (node: Symbol) : unit =
    match symbolAtomName node with
    | None -> failwithf "grass: %s must be a number" label
    | Some text ->
    match Double.TryParse (text, Globalization.NumberStyles.Float, Globalization.CultureInfo.InvariantCulture) with
    | true, value when Double.IsFinite value -> ()
    | true, _ -> failwithf "grass: %s must be finite" label
    | false, _ -> failwithf "grass: %s must be a number" label

/// Prime ignores unknown fields, keeps the last duplicate and defaults missing fields, so every
/// program record is checked against its exact field set before conversion.
let private checkRecordFields (context: string) (required: string list) (fields: Symbol list) : (string * Symbol) list =
    let allowed = Set.ofList required
    let seen = System.Collections.Generic.HashSet<string>()
    let values = System.Collections.Generic.Dictionary<string, Symbol>()
    for field in fields do
        match symbolFieldName field with
        | None -> failwithf "%s has a malformed field" context
        | Some name ->
        if not (allowed.Contains name) then failwithf "%s has unknown field '%s'" context name
        if not (seen.Add name) then failwithf "%s has duplicate field '%s'" context name
        match symbolFieldPayload field with
        | Some value -> values.[name] <- value
        | None -> failwithf "%s field '%s' is missing its value" context name
    for name in required do
        if not (seen.Contains name) then failwithf "%s is missing required field '%s'" context name
    [ for name in required -> name, values.[name] ]

let private recordFieldsOf (label: string) (node: Symbol) : Symbol list =
    match node with
    | Symbol.Symbols (fields, _) -> fields
    | Symbol.Quote (inner, _) ->
        match inner with
        | Symbol.Symbols (fields, _) -> fields
        | _ -> failwithf "%s must be a record" label
    | _ -> failwithf "%s must be a record" label

let private validateOptionNode (label: string) (validate: Symbol -> unit) (node: Symbol) : unit =
    match node with
    | Symbol.Atom ("None", _) -> ()
    | Symbol.Symbols (Symbol.Atom ("Some", _) :: [ inner ], _) -> validate inner
    | Symbol.Symbols (Symbol.Atom ("Some", _) :: _, _) -> failwithf "%s Some expects one value" label
    | _ -> failwithf "%s must be None or Some" label

let private validateVec3Record (label: string) (range: (float32 * float32) option) (node: Symbol) : unit =
    let fields = recordFieldsOf label node
    let entries = checkRecordFields label [ "X"; "Y"; "Z" ] fields
    for (name, value) in entries do
        match range with
        | Some (minimum, maximum) -> grassNumber (sprintf "%s %s" label name) minimum maximum value
        | None -> finiteNumber (sprintf "%s %s" label name) value

let private validateLayeredTextureNode (label: string) (node: Symbol) : unit =
    let fields = recordFieldsOf label node
    let entries = checkRecordFields label [ "Resource"; "TileMetres" ] fields
    let value name = entries |> List.find (fun (key, _) -> key = name) |> snd
    match symbolAtomName (value "Resource") with
    | Some _ -> ()
    | None -> failwithf "%s Resource must be a string" label
    finiteNumber (label + " TileMetres") (value "TileMetres")

let private validatePaintSourceNode (label: string) (node: Symbol) : unit =
    let fields = recordFieldsOf (label + " source") node
    let entries = checkRecordFields (label + " source") [ "Map"; "Channel" ] fields
    let value name = entries |> List.find (fun (key, _) -> key = name) |> snd
    match value "Map" with
    | Symbol.Atom ("Primary", _) -> ()
    | Symbol.Symbols (Symbol.Atom ("Extra", _) :: [ idNode ], _) ->
        match symbolAtomName idNode with
        | None -> failwithf "%s map id must be a string" label
        | Some id ->
        match parseGuidText id with
        | Some _ -> ()
        | None -> failwithf "%s has malformed map id '%s'" label id
    | Symbol.Symbols (Symbol.Atom ("Extra", _) :: _, _) -> failwithf "%s Extra expects one id" label
    | _ -> failwithf "%s Map must be Primary or Extra" label
    match symbolAtomName (value "Channel") with
    | Some name when name = "Red" || name = "Green" || name = "Blue" || name = "Alpha" -> ()
    | Some name -> failwithf "%s has unknown channel '%s'" label name
    | None -> failwithf "%s Channel must be a name" label

let private validateScalarBindingSymbol (label: string) (node: Symbol) : unit =
    match node with
    | Symbol.Symbols (Symbol.Atom ("Constant", _) :: [ value ], _) -> finiteNumber label value
    | Symbol.Symbols (Symbol.Atom ("Constant", _) :: _, _) -> failwithf "%s Constant expects one value" label
    | Symbol.Symbols (Symbol.Atom ("Painted", _) :: [ source; zero; full ], _) ->
        validatePaintSourceNode label source
        match zero with
        | Symbol.Atom ("OriginalMaterial", _) -> ()
        | Symbol.Symbols (Symbol.Atom ("Explicit", _) :: [ value ], _) -> finiteNumber (label + " zero endpoint") value
        | Symbol.Symbols (Symbol.Atom ("Explicit", _) :: _, _) -> failwithf "%s zero Explicit expects one value" label
        | _ -> failwithf "%s zero endpoint must be Explicit or OriginalMaterial" label
        finiteNumber (label + " full endpoint") full
    | Symbol.Symbols (Symbol.Atom ("Painted", _) :: _, _) -> failwithf "%s Painted expects three values" label
    | Symbol.Symbols (Symbol.Atom (tag, _) :: _, _) -> failwithf "%s has unknown binding '%s'" label tag
    | Symbol.Atom (tag, _) -> failwithf "%s must be Constant or Painted, got '%s'" label tag
    | _ -> failwithf "%s must be Constant or Painted" label

let private validateGrassBindingSymbol (label: string) (minimum: float32) (maximum: float32) (node: Symbol) : unit =
    match node with
    | Symbol.Symbols (Symbol.Atom ("Constant", _) :: [ value ], _) -> grassNumber label minimum maximum value
    | Symbol.Symbols (Symbol.Atom ("Constant", _) :: _, _) -> failwithf "grass: %s Constant expects one value" label
    | Symbol.Symbols (Symbol.Atom ("Painted", _) :: [ source; zero; full ], _) ->
        validatePaintSourceNode ("grass " + label) source
        let zeroIsOriginal =
            match zero with
            | Symbol.Atom ("OriginalMaterial", _) -> true
            | _ -> false
        if zeroIsOriginal then
            failwithf "grass: %s zero endpoint must be a number; OriginalMaterial is not supported on grass" label
        grassNumber (label + " zero endpoint") minimum maximum zero
        grassNumber (label + " full endpoint") minimum maximum full
    | Symbol.Symbols (Symbol.Atom ("Painted", _) :: _, _) -> failwithf "grass: %s Painted expects three values" label
    | Symbol.Symbols (Symbol.Atom (tag, _) :: _, _) -> failwithf "grass: %s has unknown binding '%s'" label tag
    | Symbol.Atom (name, _) -> failwithf "grass: %s must be Constant or Painted, got '%s'" label name
    | _ -> failwithf "grass: %s must be Constant or Painted" label

let private validateGrassShadingFields (fields: Symbol list) : unit =
    let required =
        [ "RootShadeSparse"; "RootShadeDense"; "TipLighten"; "Transmission"; "LeafGain"; "PerBladeLean"
          "CurvatureLean"; "ClumpLean"; "DiffuseFloor"; "SlopeBias" ]
    let entries = checkRecordFields "grass shading" required fields
    let value name = entries |> List.find (fun (key, _) -> key = name) |> snd
    validateGrassBindingSymbol "RootShadeSparse" (fst Grass.rootShadeRange) (snd Grass.rootShadeRange) (value "RootShadeSparse")
    validateGrassBindingSymbol "RootShadeDense" (fst Grass.rootShadeRange) (snd Grass.rootShadeRange) (value "RootShadeDense")
    validateGrassBindingSymbol "TipLighten" (fst Grass.tipLightenRange) (snd Grass.tipLightenRange) (value "TipLighten")
    validateGrassBindingSymbol "Transmission" (fst Grass.transmissionRange) (snd Grass.transmissionRange) (value "Transmission")
    validateGrassBindingSymbol "LeafGain" (fst Grass.leafGainRange) (snd Grass.leafGainRange) (value "LeafGain")
    validateGrassBindingSymbol "PerBladeLean" (fst Grass.perBladeLeanRange) (snd Grass.perBladeLeanRange) (value "PerBladeLean")
    validateGrassBindingSymbol "CurvatureLean" (fst Grass.leanRange) (snd Grass.leanRange) (value "CurvatureLean")
    validateGrassBindingSymbol "ClumpLean" (fst Grass.leanRange) (snd Grass.leanRange) (value "ClumpLean")
    validateGrassBindingSymbol "DiffuseFloor" (fst Grass.diffuseFloorRange) (snd Grass.diffuseFloorRange) (value "DiffuseFloor")
    validateGrassBindingSymbol "SlopeBias" (fst Grass.slopeBiasRange) (snd Grass.slopeBiasRange) (value "SlopeBias")

let private validateGrassContrastNode (node: Symbol) : unit =
    let fields = recordFieldsOf "grass contrast" node
    let entries = checkRecordFields "grass contrast" [ "ClumpBrightness"; "ClumpContrast"; "ColourGrouping"; "ColourPatchScale"; "WarmTint"; "Shading" ] fields
    let value name = entries |> List.find (fun (key, _) -> key = name) |> snd
    validateGrassBindingSymbol "ClumpBrightness" (fst Grass.clumpBrightnessRange) (snd Grass.clumpBrightnessRange) (value "ClumpBrightness")
    validateGrassBindingSymbol "ClumpContrast" (fst Grass.clumpContrastRange) (snd Grass.clumpContrastRange) (value "ClumpContrast")
    validateGrassBindingSymbol "ColourGrouping" (fst Grass.colourGroupingRange) (snd Grass.colourGroupingRange) (value "ColourGrouping")
    validateGrassBindingSymbol "ColourPatchScale" (fst Grass.colourPatchScaleRange) (snd Grass.colourPatchScaleRange) (value "ColourPatchScale")
    validateVec3Record "contrast WarmTint" (Some (0.0f, 1.0f)) (value "WarmTint")
    let shadingFields = recordFieldsOf "grass shading" (value "Shading")
    validateGrassShadingFields shadingFields

let private validateGrassRecord (node: Symbol) : unit =
    let fields = recordFieldsOf "grass" node
    let required = [ "Enabled"; "Density"; "Height"; "Width"; "Curvature"; "Variation"; "WindResponse"; "MaxSlopeDegrees"; "ColourMode"; "Tint"; "Custom"; "Contrast" ]
    let entries = checkRecordFields "grass" required fields
    let value name = entries |> List.find (fun (key, _) -> key = name) |> snd
    match symbolAtomName (value "Enabled") with
    | Some "True" | Some "False" -> ()
    | Some _ -> failwith "grass: Enabled must be True or False"
    | None -> failwith "grass: Enabled must be a boolean"
    validateGrassBindingSymbol "density" (fst Grass.densityRange) (snd Grass.densityRange) (value "Density")
    validateGrassBindingSymbol "height" (fst Grass.heightRange) (snd Grass.heightRange) (value "Height")
    validateGrassBindingSymbol "width" (fst Grass.widthRange) (snd Grass.widthRange) (value "Width")
    validateGrassBindingSymbol "curvature" (fst Grass.percentRange) (snd Grass.percentRange) (value "Curvature")
    validateGrassBindingSymbol "variation" (fst Grass.percentRange) (snd Grass.percentRange) (value "Variation")
    validateGrassBindingSymbol "wind response" (fst Grass.percentRange) (snd Grass.percentRange) (value "WindResponse")
    validateGrassBindingSymbol "max slope" (fst Grass.maxSlopeRange) (snd Grass.maxSlopeRange) (value "MaxSlopeDegrees")
    match symbolAtomName (value "ColourMode") with
    | Some ("Surface" | "Tinted" | "Custom") -> ()
    | Some name -> failwithf "grass: unknown colour mode '%s'" name
    | None -> failwith "grass: malformed ColourMode"
    validateVec3Record "Tint" (Some (0.0f, 1.0f)) (value "Tint")
    validateVec3Record "Custom" (Some (0.0f, 1.0f)) (value "Custom")
    validateGrassContrastNode (value "Contrast")

let private validateChannelDefinitionNode (label: string) (node: Symbol) : unit =
    match node with
    | Symbol.Atom ("Unused", _) -> ()
    | Symbol.Symbols (Symbol.Atom ("Unused", _) :: _, _) -> failwithf "%s Unused takes no arguments" label
    | Symbol.Symbols (Symbol.Atom ("Independent", _) :: [ name ], _) ->
        match symbolAtomName name with
        | Some _ -> ()
        | None -> failwithf "%s Independent name must be a string" label
    | Symbol.Symbols (Symbol.Atom ("Independent", _) :: _, _) -> failwithf "%s Independent expects one name" label
    | Symbol.Symbols (Symbol.Atom ("Blend", _) :: [ name; texture ], _) ->
        match symbolAtomName name with
        | Some _ -> ()
        | None -> failwithf "%s Blend name must be a string" label
        validateOptionNode (label + " Blend texture") (validateLayeredTextureNode (label + " Blend texture")) texture
    | Symbol.Symbols (Symbol.Atom ("Blend", _) :: _, _) -> failwithf "%s Blend expects a name and a texture" label
    | Symbol.Atom (tag, _) -> failwithf "%s has unknown channel definition '%s'" label tag
    | Symbol.Symbols (Symbol.Atom (tag, _) :: _, _) -> failwithf "%s has unknown channel definition '%s'" label tag
    | _ -> failwithf "%s has malformed channel definition" label

let private validateExtraChannelOption (label: string) (node: Symbol) : unit =
    validateOptionNode label (fun inner ->
        match symbolAtomName inner with
        | Some _ -> ()
        | None -> failwithf "%s channel name must be a string" label) node

let private validateGroundRecord (label: string) (node: Symbol) : unit =
    let fields = recordFieldsOf (label + " ground") node
    let entries = checkRecordFields (label + " ground") [ "Base"; "PrimaryName"; "ExtraMaps"; "Channels"; "Roughness"; "Metallic" ] fields
    let value name = entries |> List.find (fun (key, _) -> key = name) |> snd
    match value "Base" with
    | Symbol.Atom ("ImportedBase", _) -> ()
    | Symbol.Symbols (Symbol.Atom ("ProjectBase", _) :: [ texture ], _) -> validateLayeredTextureNode (label + " Base") texture
    | Symbol.Symbols (Symbol.Atom ("ProjectBase", _) :: _, _) -> failwithf "%s Base ProjectBase expects one texture" label
    | Symbol.Atom (tag, _) -> failwithf "%s has unknown base '%s'" label tag
    | Symbol.Symbols (Symbol.Atom (tag, _) :: _, _) -> failwithf "%s has unknown base '%s'" label tag
    | _ -> failwithf "%s Base is malformed" label
    match symbolAtomName (value "PrimaryName") with
    | Some _ -> ()
    | None -> failwithf "%s PrimaryName must be a string" label
    let mapsNode = value "ExtraMaps"
    if not (symbolIsArray mapsNode) then failwithf "%s ExtraMaps must be an array" label
    for map in symbolItems mapsNode do
        let mapFields = recordFieldsOf (label + " extra map") map
        let mapEntries = checkRecordFields (label + " extra map") [ "Id"; "Name"; "Channels" ] mapFields
        let mapValue name = mapEntries |> List.find (fun (key, _) -> key = name) |> snd
        match symbolAtomName (mapValue "Id") with
        | Some id ->
            match parseGuidText id with
            | Some _ -> ()
            | None -> failwithf "%s extra map has malformed map id '%s'" label id
        | None -> failwithf "%s extra map Id must be a string" label
        match symbolAtomName (mapValue "Name") with
        | Some _ -> ()
        | None -> failwithf "%s extra map Name must be a string" label
        let channelFields = recordFieldsOf (label + " extra map Channels") (mapValue "Channels")
        let channelEntries = checkRecordFields (label + " extra map Channels") [ "Red"; "Green"; "Blue"; "Alpha" ] channelFields
        for (channel, channelValue) in channelEntries do
            validateExtraChannelOption (sprintf "%s extra map %s" label channel) channelValue
    let channelFields = recordFieldsOf (label + " Channels") (value "Channels")
    let channelEntries = checkRecordFields (label + " Channels") [ "Red"; "Green"; "Blue"; "Alpha" ] channelFields
    for (channel, channelValue) in channelEntries do
        validateChannelDefinitionNode (sprintf "%s channel %s" label channel) channelValue
    validateOptionNode (label + " Roughness") (validateScalarBindingSymbol (label + " Roughness")) (value "Roughness")
    validateOptionNode (label + " Metallic") (validateScalarBindingSymbol (label + " Metallic")) (value "Metallic")

let private unexpectedExtraField (program: string) (rest: Symbol list) : unit =
    match rest |> List.tryPick symbolFieldName with
    | Some name -> failwithf "program %s carries unexpected field '%s'" program name
    | None -> failwithf "program %s has wrong number of arguments (%d)" program rest.Length

let private validateProgramSymbol (program: Symbol) : unit =
    match program with
    | Symbol.Atom ("AnimeActor", _) -> ()
    | Symbol.Symbols (Symbol.Atom ("AnimeActor", _) :: rest, _) -> unexpectedExtraField "AnimeActor" rest
    | Symbol.Symbols (Symbol.Atom ("Standard", _) :: rest, _) ->
        match rest with
        | [ ground ] -> validateGroundRecord "Standard" ground
        | _ -> unexpectedExtraField "Standard" rest
    | Symbol.Symbols (Symbol.Atom ("Window", _) :: rest, _) ->
        match rest with
        | [ inside ] -> validateVec3Record "Window inside" None inside
        | _ -> unexpectedExtraField "Window" rest
    | Symbol.Symbols (Symbol.Atom ("Grass", _) :: rest, _) ->
        match rest with
        | [ ground; grass ] ->
            validateGroundRecord "Grass" ground
            validateGrassRecord grass
        | _ -> unexpectedExtraField "Grass" rest
    | Symbol.Symbols (Symbol.Atom (tag, _) :: _, _) -> failwithf "program has unknown tag '%s'" tag
    | Symbol.Atom (tag, _) -> failwithf "program has unknown tag '%s'" tag
    | _ -> failwith "program is malformed"

let private validateShaderPrograms (root: Symbol) : unit =
    match symbolFieldValue "Shaders" root with
    | None -> ()
    | Some shaders ->
    for definition in symbolItems shaders do
        let name =
            match symbolFieldValue "Name" definition with
            | Some node -> symbolAtomName node |> Option.defaultValue "?"
            | None -> "?"
        try
            let definitionFields = recordFieldsOf "definition" definition
            let entries = checkRecordFields "definition" [ "Name"; "Program" ] definitionFields
            let program = entries |> List.find (fun (key, _) -> key = "Program") |> snd
            validateProgramSymbol program
        with ex -> failwithf "shader definition '%s': %s" name ex.Message

let private validateWindField (field: Symbol) : unit =
    match symbolFieldPayload field with
    | None -> failwith "wind: option is missing its value"
    | Some value ->
    match value with
    | Symbol.Atom ("None", _) -> ()
    | Symbol.Symbols (Symbol.Atom ("Some", _) :: [ inner ], _) ->
        match inner with
        | Symbol.Symbols (fields, _) ->
            let allowed = Set.ofList [ "DirectionDegrees"; "SpeedMetresPerSecond"; "Strength" ]
            let seen = System.Collections.Generic.HashSet<string>()
            for field in fields do
                match symbolFieldName field with
                | Some name when allowed.Contains name ->
                    if not (seen.Add name) then failwithf "wind: duplicate field '%s'" name
                | Some name -> failwithf "wind: unknown field '%s'" name
                | None -> failwith "wind: malformed field"
            for required in allowed do
                if not (seen.Contains required) then failwithf "wind: missing required field '%s'" required
            let get name = fields |> List.find (fun field -> symbolFieldName field = Some name) |> symbolFieldPayload
            match get "DirectionDegrees" with Some v -> grassNumber "direction" 0.0f 360.0f v | None -> failwith "wind: DirectionDegrees is missing its value"
            match get "SpeedMetresPerSecond" with Some v -> grassNumber "speed" 0.0f 20.0f v | None -> failwith "wind: SpeedMetresPerSecond is missing its value"
            match get "Strength" with Some v -> grassNumber "strength" 0.0f 1.0f v | None -> failwith "wind: Strength is missing its value"
        | _ -> failwith "wind: malformed fields"
    | _ -> failwith "wind: option must be None or Some"

let rec private validateWindNodes (node: Symbol) : unit =
    match node with
    | Symbol.Symbols (items, _) ->
        for item in items do
            match symbolFieldName item with
            | Some "Wind" -> validateWindField item
            | _ -> validateWindNodes item
    | Symbol.Quote (inner, _) -> validateWindNodes inner
    | _ -> ()

/// One decoded project document: the shared texture and shader libraries, default actor shader and scenario library.
[<Struct>]
type Snapshot =
    { Textures : TextureLibrary.TextureLibrary
      Shaders : ShaderLibrary.ShaderLibrary
      DefaultActorShader : Surface.ActorShaderReference option
      Scenarios : Registry }

/// The project as s-syntax text (FR-002), including texture resources.
let encodeWith (textures: TextureLibrary.TextureLibrary) (library: ShaderLibrary.ShaderLibrary) (defaultActorShader: Surface.ActorShaderReference option) (registry: Registry) : string =
    prettyPrintProject (toProject textures library defaultActorShader registry)

/// The project as s-syntax text with an empty texture library.
let encode (library: ShaderLibrary.ShaderLibrary) (defaultActorShader: Surface.ActorShaderReference option) (registry: Registry) : string =
    encodeWith TextureLibrary.empty library defaultActorShader registry

let private withPaintLoader (loader: SplatMap.Reference -> Result<byte[], string>) (action: unit -> 'T) : 'T =
    let previous = paintLoader
    paintLoader <- loader
    try action ()
    finally paintLoader <- previous

let private projectVersionOfSymbol (root: Symbol) : int option =
    match symbolFieldValue "Version" root with
    | None -> None
    | Some node ->
    match symbolAtomName node with
    | None -> None
    | Some text ->
    match Int32.TryParse(text, Globalization.NumberStyles.Integer, Globalization.CultureInfo.InvariantCulture) with
    | true, value -> Some value
    | false, _ -> None



/// Text back to a project with an explicit paint payload loader. Raises on malformed text,
/// duplicate/unknown program fields or an unsupported version — the loader's to report.
let decodeWithLoader (loader: SplatMap.Reference -> Result<byte[], string>) (text: string) : Snapshot =
    withDecodeContext text (fun () ->
        let symbol = scvalue<Symbol> text
        let version = projectVersionOfSymbol symbol
        match version with
        | Some value when value <> projectVersion ->
            failwithf "project: unsupported version %d (expected %d)" value projectVersion
        | _ ->
        if version = Some projectVersion then validateShaderPrograms symbol
        validateWindNodes symbol
        withPaintLoader loader (fun () ->
            let textures, library, defaultActorShader, registry = scvalue<Project> text |> ofProject
            { Textures = textures; Shaders = library; DefaultActorShader = defaultActorShader; Scenarios = registry }))

/// Text back to a project without payload files: paint references resolve to Damaged.
let decode (text: string) : Snapshot =
    decodeWithLoader (fun reference -> Error (sprintf "paint payload '%s' was not loaded" reference.Hash)) text

/// One scenario's bare contents as s-syntax (the MCP scenario fragment, spec 108).
let encodeContents (contents: ScenarioContents) : string =
    prettyPrintProject (toContentsDto contents)

/// Bare scenario-contents fragment text back to contents, or the failure's message when it cannot be read.
let tryDecodeContents (text: string) : Result<ScenarioContents, string> =
    try
        let loader = rootPaintLoader (projectRootFor projectPath)
        Ok (withDecodeContext text (fun () ->
            let contents =
                withPaintLoader loader (fun () -> scvalue<ContentsDto> text |> ofContentsDto None)
            match validateContentsPartPaints contents with
            | Error reason -> invalidArg "ScenarioContents" reason
            | Ok () -> contents))
    with ex -> Error ex.Message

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

/// Text back to a project, or the failure's message when it cannot be read. The caller decides the policy.
let private tryDecodeWith (loader: SplatMap.Reference -> Result<byte[], string>) (text: string) : Result<Snapshot, string> =
    try Ok (decodeWithLoader loader text) with ex -> Error ex.Message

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

let private emptySnapshot () : Snapshot =
    { Textures = TextureLibrary.empty; Shaders = ShaderLibrary.empty; DefaultActorShader = None; Scenarios = ScenarioRegistry.create () }

/// Decode with the **startup** policy: a good file's project, or a reported empty project for a damaged one (FR-009).
let private decodeStartupWith (loader: SplatMap.Reference -> Result<byte[], string>) (path: string) (text: string) : Snapshot =
    match tryDecodeWith loader text with
    | Ok snapshot -> snapshot
    | Error message ->
    do Diagnostics.reportf "project: '%s' could not be read (%s); starting with an empty library" path message
    emptySnapshot ()

/// Read a project file with an explicit paint loader. A missing file is the empty project.
let loadFromWith (loader: SplatMap.Reference -> Result<byte[], string>) (path: string) : Snapshot =
    match readText path with
    | None -> emptySnapshot ()
    | Some text ->
    let snapshot = decodeStartupWith loader path text
    match damagedPaintInRegistry snapshot.Scenarios with
    | Some detail ->
        do Diagnostics.reportf "project: '%s' contains damaged paint (%s); recover or reset it before registering" path detail
    | None -> ()
    snapshot

/// Read a project file rooted at its own directory. A missing file is the empty project; a file
/// that cannot be read/parsed or whose version is unsupported is reported and yields the empty
/// project, leaving the file untouched.
let loadFrom (path: string) : Snapshot =
    loadFromWith (rootPaintLoader (projectRootFor path)) path

/// Write the project atomically (FR-006). A failure is reported and the write skipped, leaving the last good file.
let saveToWith (path: string) (textures: TextureLibrary.TextureLibrary) (library: ShaderLibrary.ShaderLibrary) (defaultActorShader: Surface.ActorShaderReference option) (registry: Registry) : unit =
    match ensurePaintsWritten (projectRootFor path) registry with
    | Error reason -> Diagnostics.reportf "project: paint payloads could not be written (%s); keeping the previous file" reason
    | Ok () -> ignore (writeAtomic path (encodeWith textures library defaultActorShader registry))

let saveTo (path: string) (library: ShaderLibrary.ShaderLibrary) (defaultActorShader: Surface.ActorShaderReference option) (registry: Registry) : unit =
    saveToWith path TextureLibrary.empty library defaultActorShader registry

// ── the store and the watch (spec 096, spec 105) ──

/// The persistence/watch state for one gameplay state: the library as last written (or loaded), the
/// last attempt, the file text, the poll/retry timers, and the failed-write flag. A reference type so
/// copies of the gameplay state share one watch state rather than forking it.
type Store =
    { // The project as last written (or loaded): the reference the change comparison is against.
      mutable LastWritten : Snapshot
      // The project of the last write **attempt**, successful or not. `LastWritten` records only success,
      // so this is what tells `persistFrame` that a failed attempt is the same edit rather than a new one.
      mutable LastAttempted : Snapshot
      // The file's text as last written or read: the reference an external change is compared against. It
      // closes the feedback loop — the game's own saves read back identical, so they are never reloaded.
      mutable LastText : string
      // The frame time banked toward the next poll, so the file is read once per interval, not once per frame.
      mutable Accumulator : float
      // A failed write is retried, but not once per frame: the edit is still pending and `LastWritten` must
      // not advance until it lands (FR-003, research D6).
      mutable WriteFailed : bool
      mutable RetryAccumulator : float
      // A failed write is not retried over a file that changed externally and was rejected: the
      // pending author state stays unsaved until a later deliberate edit (spec 124).
      mutable RetryBlocked : bool }

let createStore () : Store =
    let empty = emptySnapshot ()
    { LastWritten = empty
      LastAttempted = empty
      LastText = ""
      Accumulator = 0.0
      WriteFailed = false
      RetryAccumulator = 0.0
      RetryBlocked = false }

let private sameSnapshot (a: Snapshot) (b: Snapshot) : bool =
    obj.ReferenceEquals(a.Textures, b.Textures)
    && obj.ReferenceEquals(a.Shaders, b.Shaders)
    && a.DefaultActorShader = b.DefaultActorShader
    && obj.ReferenceEquals(a.Scenarios, b.Scenarios)

// The poll interval: at most one read of the file per this many seconds (FR-001).
let private pollSeconds = 0.25

// The retry interval after a failed write: at most one attempt (and one report) per this many seconds.
let private retrySeconds = 0.5

/// Load the project file once, remembering it (FR-007).
let load (store: Store) : Snapshot =
    let text = readText projectPath
    let snapshot =
        match text with
        | None -> emptySnapshot ()
        | Some text -> decodeStartupWith (rootPaintLoader (projectRootFor projectPath)) projectPath text
    match text with Some text -> store.LastText <- text | None -> ()
    do store.LastWritten <- snapshot
    do store.LastAttempted <- snapshot
    store.WriteFailed <- false
    store.RetryAccumulator <- 0.0
    store.RetryBlocked <- false
    snapshot

/// Write the project file: one immediate attempt when either the library or the scenario registry is not the
/// value last written, and a retry of a previously failed attempt. Both are immutable, so every change — a
/// library edit, an add, clear, register or delete, and the undo or redo of any of them — yields a new
/// instance, so the comparison is two reference checks and an unchanged project writes nothing (FR-015).
/// `LastWritten` and the file's text advance only when the write succeeded, so a failed write is never
/// mistaken for the file's content (FR-006).
let persistWith (store: Store) (textures: TextureLibrary.TextureLibrary) (library: ShaderLibrary.ShaderLibrary) (defaultActorShader: Surface.ActorShaderReference option) (registry: Registry) : unit =
    let snapshot = { Textures = textures; Shaders = library; DefaultActorShader = defaultActorShader; Scenarios = registry }
    if sameSnapshot snapshot store.LastWritten && not store.WriteFailed then () else

    let text = encodeWith textures library defaultActorShader registry
    store.LastAttempted <- snapshot
    match ensurePaintsWritten (projectRootFor projectPath) registry with
    | Error reason ->
        do Diagnostics.reportf "project: paint payloads could not be written (%s); keeping the previous file" reason
        store.WriteFailed <- true
    | Ok () ->
    if writeAtomic projectPath text then
        do store.LastText <- text
        do store.LastWritten <- snapshot
        store.WriteFailed <- false
        store.RetryAccumulator <- 0.0
        store.RetryBlocked <- false
    else
        store.WriteFailed <- true

let persist (store: Store) (library: ShaderLibrary.ShaderLibrary) (defaultActorShader: Surface.ActorShaderReference option) (registry: Registry) : unit =
    persistWith store TextureLibrary.empty library defaultActorShader registry

/// Persist from the frame loop (FR-003): a new edit attempts immediately, and a failed attempt is
/// retried at most once per `retrySeconds`, so a persistent failure neither loses the edit nor writes
/// and reports every frame.
let persistFrameWith (store: Store) (dt: float) (textures: TextureLibrary.TextureLibrary) (library: ShaderLibrary.ShaderLibrary) (defaultActorShader: Surface.ActorShaderReference option) (registry: Registry) : unit =
    let snapshot = { Textures = textures; Shaders = library; DefaultActorShader = defaultActorShader; Scenarios = registry }
    if not (sameSnapshot snapshot store.LastAttempted) then
        store.RetryBlocked <- false
        do persistWith store textures library defaultActorShader registry
    elif store.WriteFailed && not store.RetryBlocked then
        store.RetryAccumulator <- store.RetryAccumulator + dt
        if store.RetryAccumulator >= retrySeconds then
            store.RetryAccumulator <- 0.0
            // A passive retry never overwrites external content changed since the last write/read;
            // a later deliberate edit is handled by the branch above.
            match readText projectPath with
            | Some text when text <> store.LastText -> store.RetryBlocked <- true
            | _ -> do persistWith store textures library defaultActorShader registry

let persistFrame (store: Store) (dt: float) (library: ShaderLibrary.ShaderLibrary) (defaultActorShader: Surface.ActorShaderReference option) (registry: Registry) : unit =
    persistFrameWith store dt TextureLibrary.empty library defaultActorShader registry

/// Whether the poll may run: only while the author is **editing**, and only when live reload is **on**. A pure
/// predicate, so the gate the frame applies is itself testable (FR-008).
let pollEnabled (editing: bool) (liveReload: bool) : bool = editing && liveReload

/// Read the file at most once per interval; when an **external** change is found and decodes and the caller's
/// validation accepts it, return the reloaded project. `validate` runs before the persistence tracker is
/// advanced, so a rejected reload leaves the open project, tracker and external file untouched. `None` means
/// nothing to do — not yet due, unchanged (the game's own write, or a no-op rewrite), absent, undecodable or
/// rejected; the last two are reported and retried next interval, leaving the running project alone.
let pollExternalWithTextures (store: Store) (dt: float) (validate: TextureLibrary.TextureLibrary -> ShaderLibrary.ShaderLibrary -> Surface.ActorShaderReference option -> Registry -> Result<unit, string>) : Snapshot option =
    store.Accumulator <- store.Accumulator + dt
    if store.Accumulator < pollSeconds then None else

    do store.Accumulator <- 0.0
    match readText projectPath with
    | None -> None
    | Some text ->
    if text = store.LastText then None else

    let root = projectRootFor projectPath
    match tryDecodeWith (rootPaintLoader root) text with
    | Ok snapshot ->
        match damagedPaintInRegistry snapshot.Scenarios with
        | Some detail ->
            store.RetryBlocked <- true
            do Diagnostics.reportf "project: '%s' changed but contains damaged paint (%s); keeping the running project" projectPath detail
            None
        | None ->
        match validate snapshot.Textures snapshot.Shaders snapshot.DefaultActorShader snapshot.Scenarios with
        | Error reason ->
            store.RetryBlocked <- true
            do Diagnostics.reportf "project: '%s' changed but was rejected (%s); keeping the running project" projectPath reason
            None
        | Ok () ->
            do store.LastText <- text
            do store.LastWritten <- snapshot
            do store.LastAttempted <- snapshot
            store.WriteFailed <- false
            store.RetryAccumulator <- 0.0
            store.RetryBlocked <- false
            Some snapshot
    | Error message ->
        store.RetryBlocked <- true
        do Diagnostics.reportf "project: '%s' changed but could not be read (%s); keeping the running project" projectPath message
        None

let pollExternalWith (store: Store) (dt: float) (validate: ShaderLibrary.ShaderLibrary -> Surface.ActorShaderReference option -> Registry -> Result<unit, string>) : Snapshot option =
    pollExternalWithTextures store dt (fun _ library defaultActorShader registry -> validate library defaultActorShader registry)

/// Reload without extra live-reference validation (used by tests and contexts with no live scene).
let pollExternal (store: Store) (dt: float) : Snapshot option =
    pollExternalWith store dt (fun _ _ _ -> Ok ())
