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
type LightingDto =
    | Pbr
    | Cel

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
type LayeredBaseDto =
    | ImportedBase
    | ProjectBase of LayeredTextureDto

[<SymbolicExpansion>]
type ChannelDeclarationDto =
    { Channel : SplatMap.PaintChannel
      Name : string
      Role : SplatMap.ChannelRole }

[<SymbolicExpansion>]
type ScalarEndpointDto =
    | Explicit of float32
    | OriginalMaterial

[<SymbolicExpansion>]
type ScalarBindingDto =
    | Constant of float32
    | Painted of PaintChannel : SplatMap.PaintChannel * Zero : ScalarEndpointDto * Full : float32

[<SymbolicExpansion>]
type GrassBindingDto =
    | Constant of Value : float32
    | Painted of Channel : SplatMap.PaintChannel * Zero : float32 * Full : float32

[<SymbolicExpansion>]
type GrassColourModeDto =
    | Surface
    | Tinted
    | Custom

[<SymbolicExpansion>]
type GrassShadingDto =
    { RootShadeSparse : float32
      RootShadeDense : float32
      TipLighten : float32
      Transmission : float32
      LeafGain : float32
      PerBladeLean : float32
      CurvatureLean : float32
      ClumpLean : float32
      BandLow : float32
      BandHigh : float32
      BandSoftness : float32
      DiffuseFloor : float32
      SlopeBias : float32 }

[<SymbolicExpansion>]
type GrassContrastDto =
    { ClumpBrightness : float32
      ClumpContrast : float32
      ColourGrouping : float32
      ColourPatchScale : float32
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
      MaxSlopeDegrees : float32
      ColourMode : GrassColourModeDto
      Tint : Vec3Dto
      Custom : Vec3Dto
      Contrast : GrassContrastDto option }

[<SymbolicExpansion>]
type LayeredSurfaceDto =
    { Base : LayeredBaseDto
      Red : LayeredTextureDto option
      Green : LayeredTextureDto option
      Blue : LayeredTextureDto option
      Alpha : LayeredTextureDto option
      Channels : ChannelDeclarationDto array
      Roughness : ScalarBindingDto option
      Metallic : ScalarBindingDto option
      Grass : GrassDto option }

[<SymbolicExpansion>]
type ExpressionDto =
    | Imported
    | WindowFade of ExpressionDto * Vec3Dto
    | Texture of string * float32
    | Layered of LayeredSurfaceDto

[<SymbolicExpansion>]
type CompositionDto =
    { Lighting : LightingDto
      Surface : ExpressionDto }

[<SymbolicExpansion>]
type ActorSettingsDto =
    { FaceLighting : bool option
      Outlines : bool option }

[<SymbolicExpansion>]
type ShaderDefinitionDto =
    { Name : string
      Composition : CompositionDto
      ActorSettings : ActorSettingsDto option }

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
type PartPaintDto =
    { Name : string
      SubmeshIndex : int
      SubmeshCount : int
      Paint : PaintRefDto option }

[<SymbolicExpansion>]
type PropDto =
    { Base : EntityDto
      AssetId : string option
      SubmeshIndex : int
      SubmeshCount : int
      Surfaces : AssignmentsDto
      Paint : PaintRefDto option }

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

/// The current format version (FR-010; spec 131 grass colour contrast).
[<Literal>]
let projectVersion = 13

/// The previous format still loads: it has no grass contrast block, so the defaults apply.
[<Literal>]
let previousProjectVersion = 12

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

let private toLightingDto (lighting: Surface.Lighting) : LightingDto =
    match lighting with
    | Surface.Pbr -> LightingDto.Pbr
    | Surface.Cel -> LightingDto.Cel

let private ofLightingDto (lighting: LightingDto) : Surface.Lighting =
    match lighting with
    | LightingDto.Pbr -> Surface.Pbr
    | LightingDto.Cel -> Surface.Cel

let private toLayeredTextureDto (texture: Surface.LayeredTexture) : LayeredTextureDto =
    { Resource = texture.Resource; TileMetres = texture.TileMetres }

let private ofLayeredTextureDto (texture: LayeredTextureDto) : Surface.LayeredTexture =
    { Resource = texture.Resource.Trim(); TileMetres = texture.TileMetres }

let private toLayeredBaseDto (baseValue: Surface.LayeredBase) : LayeredBaseDto =
    match baseValue with
    | Surface.ImportedBase -> LayeredBaseDto.ImportedBase
    | Surface.ProjectBase texture -> LayeredBaseDto.ProjectBase (toLayeredTextureDto texture)

let private ofLayeredBaseDto (baseValue: LayeredBaseDto) : Surface.LayeredBase =
    match baseValue with
    | LayeredBaseDto.ImportedBase -> Surface.ImportedBase
    | LayeredBaseDto.ProjectBase texture -> Surface.ProjectBase (ofLayeredTextureDto texture)

let private toChannelDeclarationDto (declaration: Surface.ChannelDeclaration) : ChannelDeclarationDto =
    { Channel = declaration.Channel; Name = declaration.Name; Role = declaration.Role }

let private ofChannelDeclarationDto (declaration: ChannelDeclarationDto) : Surface.ChannelDeclaration =
    { Channel = declaration.Channel; Name = declaration.Name; Role = declaration.Role }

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
    | Surface.Constant value -> ScalarBindingDto.Constant value
    | Surface.Painted (channel, zero, full) -> ScalarBindingDto.Painted (channel, toScalarEndpointDto zero, full)

let private ofScalarBindingDto (binding: ScalarBindingDto) : Surface.ScalarBinding =
    match binding with
    | ScalarBindingDto.Constant value -> Surface.Constant value
    | ScalarBindingDto.Painted (channel, zero, full) -> Surface.Painted (channel, ofScalarEndpointDto zero, full)

let private toGrassBindingDto (binding: Grass.GrassBinding) : GrassBindingDto =
    match binding with
    | Grass.Constant value -> GrassBindingDto.Constant value
    | Grass.Painted (channel, zero, full) -> GrassBindingDto.Painted (channel, zero, full)

let private ofGrassBindingDto (binding: GrassBindingDto) : Grass.GrassBinding =
    match binding with
    | GrassBindingDto.Constant value -> Grass.Constant value
    | GrassBindingDto.Painted (channel, zero, full) -> Grass.Painted (channel, zero, full)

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
    { RootShadeSparse = shading.RootShadeSparse
      RootShadeDense = shading.RootShadeDense
      TipLighten = shading.TipLighten
      Transmission = shading.Transmission
      LeafGain = shading.LeafGain
      PerBladeLean = shading.PerBladeLean
      CurvatureLean = shading.CurvatureLean
      ClumpLean = shading.ClumpLean
      BandLow = shading.BandLow
      BandHigh = shading.BandHigh
      BandSoftness = shading.BandSoftness
      DiffuseFloor = shading.DiffuseFloor
      SlopeBias = shading.SlopeBias }

let private ofGrassShadingDto (shading: GrassShadingDto) : Grass.GrassShading =
    { RootShadeSparse = shading.RootShadeSparse
      RootShadeDense = shading.RootShadeDense
      TipLighten = shading.TipLighten
      Transmission = shading.Transmission
      LeafGain = shading.LeafGain
      PerBladeLean = shading.PerBladeLean
      CurvatureLean = shading.CurvatureLean
      ClumpLean = shading.ClumpLean
      BandLow = shading.BandLow
      BandHigh = shading.BandHigh
      BandSoftness = shading.BandSoftness
      DiffuseFloor = shading.DiffuseFloor
      SlopeBias = shading.SlopeBias }

let private toGrassContrastDto (contrast: Grass.GrassContrast) : GrassContrastDto =
    { ClumpBrightness = contrast.ClumpBrightness
      ClumpContrast = contrast.ClumpContrast
      ColourGrouping = contrast.ColourGrouping
      ColourPatchScale = contrast.ColourPatchScale
      WarmTint = toVec3 contrast.WarmTint
      Shading = toGrassShadingDto contrast.Shading }

let private ofGrassContrastDto (contrast: GrassContrastDto) : Grass.GrassContrast =
    { ClumpBrightness = contrast.ClumpBrightness
      ClumpContrast = contrast.ClumpContrast
      ColourGrouping = contrast.ColourGrouping
      ColourPatchScale = contrast.ColourPatchScale
      WarmTint = ofVec3 contrast.WarmTint
      Shading = ofGrassShadingDto contrast.Shading }

let private toGrassDto (grass: Grass.GrassEffect) : GrassDto =
    { Enabled = grass.Enabled
      Density = toGrassBindingDto grass.Density
      Height = toGrassBindingDto grass.Height
      Width = toGrassBindingDto grass.Width
      Curvature = toGrassBindingDto grass.Curvature
      Variation = toGrassBindingDto grass.Variation
      WindResponse = toGrassBindingDto grass.WindResponse
      MaxSlopeDegrees = grass.MaxSlopeDegrees
      ColourMode = toGrassColourModeDto grass.ColourMode
      Tint = toVec3 grass.Tint
      Custom = toVec3 grass.Custom
      Contrast = Some (toGrassContrastDto grass.Contrast) }

let private ofGrassDto (version: int) (grass: GrassDto) : Grass.GrassEffect =
    let contrast =
        match grass.Contrast with
        | None when version >= projectVersion -> invalidArg "Grass.Contrast" "grass contrast is required in this format"
        | None -> Grass.defaultContrast
        | Some dto -> ofGrassContrastDto dto
    { Enabled = grass.Enabled
      Density = ofGrassBindingDto grass.Density
      Height = ofGrassBindingDto grass.Height
      Width = ofGrassBindingDto grass.Width
      Curvature = ofGrassBindingDto grass.Curvature
      Variation = ofGrassBindingDto grass.Variation
      WindResponse = ofGrassBindingDto grass.WindResponse
      MaxSlopeDegrees = grass.MaxSlopeDegrees
      ColourMode = ofGrassColourModeDto grass.ColourMode
      Tint = ofVec3 grass.Tint
      Custom = ofVec3 grass.Custom
      Contrast = contrast }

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

let private toLayeredSurfaceDto (layered: Surface.LayeredSurface) : LayeredSurfaceDto =
    let orderedChannels =
        [ for channel in [| SplatMap.Red; SplatMap.Green; SplatMap.Blue; SplatMap.Alpha |] do
            match layered.Channels |> Array.tryFind (fun declaration -> declaration.Channel = channel) with
            | Some declaration -> yield toChannelDeclarationDto declaration
            | None -> () ]
        |> List.toArray
    { Base = toLayeredBaseDto layered.Base
      Red = Option.map toLayeredTextureDto layered.Red
      Green = Option.map toLayeredTextureDto layered.Green
      Blue = Option.map toLayeredTextureDto layered.Blue
      Alpha = Option.map toLayeredTextureDto layered.Alpha
      Channels = orderedChannels
      Roughness = Option.map toScalarBindingDto layered.Roughness
      Metallic = Option.map toScalarBindingDto layered.Metallic
      Grass = Option.map toGrassDto layered.Grass }

let private ofLayeredSurfaceDto (version: int) (layered: LayeredSurfaceDto) : Surface.LayeredSurface =
    let value : Surface.LayeredSurface =
        { Base = ofLayeredBaseDto layered.Base
          Red = Option.map ofLayeredTextureDto layered.Red
          Green = Option.map ofLayeredTextureDto layered.Green
          Blue = Option.map ofLayeredTextureDto layered.Blue
          Alpha = Option.map ofLayeredTextureDto layered.Alpha
          Channels = layered.Channels |> Array.map ofChannelDeclarationDto
          Roughness = Option.map ofScalarBindingDto layered.Roughness
          Metallic = Option.map ofScalarBindingDto layered.Metallic
          Grass = Option.map (ofGrassDto version) layered.Grass }
    match Surface.validateLayeredSurface value with
    | Ok () -> value
    | Error reason -> invalidArg "LayeredSurface" reason

let rec private toExpressionDto (expression: Surface.Expression) : ExpressionDto =
    match expression with
    | Surface.Imported -> ExpressionDto.Imported
    | Surface.WindowFade (input, inside) -> ExpressionDto.WindowFade (toExpressionDto input, toVec3 inside)
    | Surface.Texture (resource, tileMetres) -> ExpressionDto.Texture (resource, tileMetres)
    | Surface.Layered layered -> ExpressionDto.Layered (toLayeredSurfaceDto layered)

let rec private ofExpressionDto (version: int) (expression: ExpressionDto) : Surface.Expression =
    match expression with
    | ExpressionDto.Imported -> Surface.Imported
    | ExpressionDto.WindowFade (input, inside) -> Surface.WindowFade (ofExpressionDto version input, ofVec3 inside)
    | ExpressionDto.Texture (resource, tileMetres) -> Surface.Texture (resource.Trim(), tileMetres)
    | ExpressionDto.Layered layered -> Surface.Layered (ofLayeredSurfaceDto version layered)

let private toTextureResourceDto (resource: TextureLibrary.TextureResource) : TextureResourceDto =
    { Name = resource.Name; Albedo = resource.Albedo; Normal = resource.Normal; Roughness = resource.Roughness; Metallic = resource.Metallic; Emissive = resource.Emissive }

let private ofTextureResourceDto (resource: TextureResourceDto) : TextureLibrary.TextureResource =
    { Name = resource.Name; Albedo = resource.Albedo; Normal = resource.Normal; Roughness = resource.Roughness; Metallic = resource.Metallic; Emissive = resource.Emissive }

let private toCompositionDto (composition: Surface.Composition) : CompositionDto =
    { Lighting = toLightingDto composition.Lighting
      Surface = toExpressionDto composition.Surface }

let private ofCompositionDto (version: int) (composition: CompositionDto) : Surface.Composition =
    { Lighting = ofLightingDto composition.Lighting
      Surface = ofExpressionDto version composition.Surface }

let private toActorSettingsDto (settings: Surface.ActorSettings) : ActorSettingsDto =
    { FaceLighting = Some settings.FaceLighting
      Outlines = Some settings.Outlines }

let private toShaderDefinitionDto (definition: ShaderLibrary.ShaderDefinition) : ShaderDefinitionDto =
    { Name = definition.Name
      Composition = toCompositionDto definition.Composition
      ActorSettings = Option.map toActorSettingsDto definition.ActorSettings }

let private ofShaderDefinitionDto (version: int) (definition: ShaderDefinitionDto) : ShaderLibrary.ShaderDefinition =
    let composition =
        try ofCompositionDto version definition.Composition
        with ex -> invalidArg (sprintf "shader definition '%s'" (definition.Name.Trim())) ex.Message
    let actorSettings =
        if Surface.isActorEligible composition then
            match definition.ActorSettings with
            | None -> Some Surface.defaultActorSettings
            | Some dto ->
                Some { FaceLighting = defaultArg dto.FaceLighting true
                       Outlines = defaultArg dto.Outlines true }
        else
            match definition.ActorSettings with
            | None -> None
            | Some _ -> invalidArg "ActorSettings" "actor settings are only valid on imported cel definitions"
    { Name = definition.Name
      Composition = composition
      ActorSettings = actorSettings }

let private toShaderAssignmentDto (assignment: Surface.ShaderAssignment) : ShaderAssignmentDto =
    { Shader = assignment.Shader
      Overrides =
        { Inside =
            match assignment.Overrides.Inside with
            | None -> None
            | Some inside -> Some (toVec3 inside) } }

let private ofShaderAssignmentDto (owner: string) (assignment: ShaderAssignmentDto) : Surface.ShaderAssignment =
    let overrides : Surface.ParameterOverrides =
        { Inside =
            match assignment.Overrides.Inside with
            | None -> None
            | Some inside -> Some (ofVec3 inside) }
    let value : Surface.ShaderAssignment =
        { Shader =
            match assignment.Shader with
            | None -> None
            | Some name -> Some (name.Trim())
          Overrides = overrides }
    let validation = Surface.validateAssignment value
    match validation with
    | Ok () -> value
    | Error reason -> invalidArg owner reason

let private toAssignmentsDto (assignments: Surface.Assignments) : AssignmentsDto =
    let sorted = Surface.sortedAssignments assignments
    { Whole = Option.map toShaderAssignmentDto sorted.Whole
      Slots = sorted.Slots |> Array.map (fun (slot: Surface.SlotAssignment) -> { MaterialIndex = slot.MaterialIndex; Assignment = toShaderAssignmentDto slot.Assignment }) }

let private ofAssignmentsDto (owner: string) (assignments: AssignmentsDto) : Surface.Assignments =
    let value : Surface.Assignments =
        { Whole = Option.map (ofShaderAssignmentDto (owner + ".Whole")) assignments.Whole
          Slots =
            assignments.Slots
            |> Array.map (fun (slot: SlotAssignmentDto) ->
                { MaterialIndex = slot.MaterialIndex
                  Assignment = ofShaderAssignmentDto (sprintf "%s.Slot %d" owner slot.MaterialIndex) slot.Assignment }) }
    let validation = Surface.validateAssignments value
    match validation with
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

let private toPaintDto (paint: SplatMap.Paint option) : PaintRefDto option =
    match paint with
    | None -> None
    | Some (SplatMap.Painted map) -> Some (toPaintRefDto (paintIdentity map).Reference)
    | Some (SplatMap.Damaged (reference, _)) -> Some (toPaintRefDto reference)

let private ofPaintDto (paint: PaintRefDto option) : SplatMap.Paint option =
    match paint with
    | None -> None
    | Some dto ->
        let reference = ofPaintRefDto dto
        match SplatMap.validateReference reference with
        | Error reason -> Some (SplatMap.Damaged (reference, reason))
        | Ok () ->
            match paintLoader reference with
            | Error reason -> Some (SplatMap.Damaged (reference, reason))
            | Ok bytes ->
                match SplatMap.decode reference bytes with
                | Error reason -> Some (SplatMap.Damaged (reference, reason))
                | Ok map ->
                match SplatMap.validateMap map with
                | Ok () -> Some (SplatMap.Painted map)
                | Error reason -> Some (SplatMap.Damaged (reference, reason))

let private toPropDto (p: PropState) : PropDto =
    { Base = toEntityDto p.Base
      AssetId = p.AssetId
      SubmeshIndex = p.SubmeshIndex
      SubmeshCount = p.SubmeshCount
      Surfaces = toAssignmentsDto p.Surfaces
      Paint = toPaintDto p.Paint }

let private ofPropDto (p: PropDto) : PropState =
    { Base = ofEntityDto p.Base
      AssetId = p.AssetId
      SubmeshIndex = p.SubmeshIndex
      SubmeshCount = p.SubmeshCount
      Surfaces = ofAssignmentsDto (sprintf "Prop '%s'.Surfaces" p.Base.Name) p.Surfaces
      Paint = ofPaintDto p.Paint }

/// Layer part snapshots must not carry standalone surfaces; the layer owns their assignments.
let private ofPartSnapshotDto (p: PropDto) : PropState =
    let assignments = ofAssignmentsDto (sprintf "Layer part '%s'.Surfaces" p.Base.Name) p.Surfaces
    if Surface.hasAssignments assignments then
        invalidArg "Layer.Parts" (sprintf "part '%s' carries standalone surfaces; layer parts are owned by LayerSettings.PartSurfaces" p.Base.Name)
    { Base = ofEntityDto p.Base
      AssetId = p.AssetId
      SubmeshIndex = p.SubmeshIndex
      SubmeshCount = p.SubmeshCount
      Surfaces = Surface.emptyAssignments
      Paint = None }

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

let private ofPartSurfaceDto (part: PartSurfaceDto) : Surface.PartSurface =
    let owner = sprintf "PartSurfaces['%s' submeshes %d..%d]" part.Name part.SubmeshIndex (part.SubmeshIndex + part.SubmeshCount - 1)
    { Name = part.Name
      SubmeshIndex = part.SubmeshIndex
      SubmeshCount = part.SubmeshCount
      Assignments = ofAssignmentsDto owner part.Assignments }

let private toPartPaintDto (entry: SplatMap.PartPaint) : PartPaintDto =
    { Name = entry.Name
      SubmeshIndex = entry.SubmeshIndex
      SubmeshCount = entry.SubmeshCount
      Paint = toPaintDto entry.Paint }

let private ofPartPaintDto (entry: PartPaintDto) : SplatMap.PartPaint =
    { Name = entry.Name
      SubmeshIndex = entry.SubmeshIndex
      SubmeshCount = entry.SubmeshCount
      Paint = ofPaintDto entry.Paint }

let private toLayerSettingsDto (s: LayerSettings) : LayerSettingsDto =
    { Visible = s.Visible
      Collision = s.Collision
      Streaming = toLayerStreamingDto s.Streaming
      Shader = toShaderAssignmentDto s.Shader
      PartSurfaces = Array.map toPartSurfaceDto s.PartSurfaces
      PartPaints = Array.map toPartPaintDto s.PartPaints }

let private ofLayerSettingsDto (layerName: string) (s: LayerSettingsDto) : LayerSettings =
    let surfaces = Array.map ofPartSurfaceDto s.PartSurfaces
    let validation = Surface.validatePartSurfaces surfaces
    match validation with
    | Error reason -> invalidArg "LayerSettings.PartSurfaces" (sprintf "layer '%s': %s" layerName reason)
    | Ok () ->
        let partPaints = Array.map ofPartPaintDto s.PartPaints
        match EnvironmentLayer.validateRetainedPartPaints partPaints with
        | Error reason -> invalidArg "LayerSettings.PartPaints" (sprintf "layer '%s': %s" layerName reason)
        | Ok () ->
            { Visible = s.Visible
              Collision = s.Collision
              Streaming = ofLayerStreamingDto s.Streaming
              Shader = ofShaderAssignmentDto (sprintf "layer '%s'.Shader" layerName) s.Shader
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

let private ofLayerDto (l: LayerDto) : LayerTemplate =
    let motions =
        match l.PartMotions with
        | None -> Map.empty
        | Some map -> Map.map (fun _ m -> ofPartMotionDto m) map
    { Name = l.Name
      AssetId = l.AssetId
      Placement = ofTransformDto l.Placement
      Settings = ofLayerSettingsDto l.Name l.Settings
      Link = l.Link
      Parts = Array.map ofPartSnapshotDto l.Parts
      PartMotions = motions }

let private ofLegacyTemplate (t: TemplateDto) : LayerTemplate =
    let placement = ofEntityDto t.Base
    { Name = (if placement.Name = "" then t.AssetId else placement.Name)
      AssetId = t.AssetId
      Placement = placement.Transform
      Settings = defaultLayerSettings
      Link = Entity.Editable
      Parts = Array.map ofPartSnapshotDto t.Parts
      PartMotions = Map.empty }

let private toStagingDto (s: ZoneStaging) : StagingDto =
    { Layers = Some (Array.map toLayerDto s.Layers)
      Environment = None
      Light = toLightDto s.Light
      Skydome = toSkydomeDto s.Skydome
      Wind = if s.Wind = Grass.defaultWind then None else Some (toWindDto s.Wind)
      Props = Array.map toPropDto s.Props }

let private ofStagingDto (s: StagingDto) : ZoneStaging =
    let layers =
        match s.Layers with
        | Some layers -> Array.map ofLayerDto layers
        | None -> [||]
    { Layers = layers
      Light = ofLightDto s.Light
      Skydome = ofSkydomeDto s.Skydome
      Wind = match s.Wind with | Some wind -> ofWindDto wind | None -> Grass.defaultWind
      Props = Array.map ofPropDto s.Props }

let private toActorDto (a: ActorState) : ActorDto =
    { Base = toEntityDto a.Base
      AssetId = a.AssetId
      ShowCollider = a.ShowCollider
      Physics = Some { Mobility = a.Physics.Mobility
                       Mass = a.Physics.Mass
                       Friction = a.Physics.Friction
                       Restitution = a.Physics.Restitution
                       GravityFactor = a.Physics.GravityFactor }
      Shader = a.Shader }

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
    { Base = ofEntityDto a.Base
      AssetId = a.AssetId
      ShowCollider = a.ShowCollider
      Physics = physics
      Shader = Option.map (fun (name: string) -> name.Trim()) a.Shader }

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

let private ofZoneDto (z: ZoneDto) : ScenarioZone =
    { Staging = ofStagingDto z.Staging
      Actors = Array.map ofActorDto z.Actors
      Waypoints = Array.map ofWaypointDto z.Waypoints
      Triggers = Array.map ofTriggerDto z.Triggers }

let private toContentsDto (c: ScenarioContents) : ContentsDto =
    { Zones = Map.map (fun _ z -> toZoneDto z) c.Zones; Cue = c.Cue }

let private ofContentsDto (c: ContentsDto) : ScenarioContents =
    { Zones = Map.map (fun _ z -> ofZoneDto z) c.Zones; Cue = c.Cue }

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
let private toProject (textures: TextureLibrary.TextureLibrary) (library: ShaderLibrary.ShaderLibrary) (defaultActorShader: string option) (registry: Registry) : Project =
    let textureDtos =
        if Map.isEmpty textures then None
        else Some (textures |> TextureLibrary.definitions |> List.map toTextureResourceDto |> List.toArray)
    { Version = projectVersion
      Textures = textureDtos
      Shaders = library |> ShaderLibrary.definitions |> List.map toShaderDefinitionDto |> List.toArray
      DefaultActorShader = defaultActorShader
      Scenarios =
        registry
        |> OMap.toSeq
        |> Seq.map (fun (name, contents) -> { Name = name; Contents = Option.map toContentsDto contents })
        |> Seq.toArray }

// ── paint payloads ──

let private stagingPaintEntries (staging: ZoneStaging) : SplatMap.Paint option seq =
    seq {
        for prop in staging.Props do
            yield prop.Paint
        for layer in staging.Layers do
            for entry in layer.Settings.PartPaints do
                yield entry.Paint
    }

let private registryPaintEntries (registry: Registry) : SplatMap.Paint option seq =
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
            match prop.Paint with
            | Some (SplatMap.Damaged (_, reason)) -> Some (sprintf "zone '%s' prop '%s': %s" zoneName prop.Base.Name reason)
            | _ -> None)
    match propFailure with
    | Some _ -> propFailure
    | None ->
        staging.Layers
        |> Array.tryPick (fun layer ->
            layer.Settings.PartPaints
            |> Array.tryPick (fun entry ->
                match entry.Paint with
                | Some (SplatMap.Damaged (_, reason)) ->
                    Some (sprintf "zone '%s' layer '%s' part '%s' (submeshes %d..%d): %s" zoneName layer.Name entry.Name entry.SubmeshIndex (entry.SubmeshIndex + entry.SubmeshCount - 1) reason)
                | _ -> None))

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
    for entry in registryPaintEntries registry do
        if result.IsOk then
            match entry with
            | Some (SplatMap.Painted map) ->
                match write root map with
                | Error reason -> result <- Error reason
                | Ok _ -> ()
            | Some (SplatMap.Damaged _) | None -> ()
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

let private validateChain (library: ShaderLibrary.ShaderLibrary) (context: string) (chain: Surface.ShaderAssignment option list) : Result<unit, string> =
    match ShaderLibrary.resolveChain library chain with
    | Ok _ -> Ok ()
    | Error reason -> Error (sprintf "%s: %s" context reason)

let private validateAssignmentsFor (library: ShaderLibrary.ShaderLibrary) (context: string) (parent: Surface.ShaderAssignment option) (requireSelection: bool) (assignments: Surface.Assignments) : Result<unit, string> =
    let wholeResult =
        match assignments.Whole with
        | None when requireSelection -> Error (sprintf "%s: no shader definition selected" context)
        | None -> Ok ()
        | Some assignment when requireSelection && assignment.Shader.IsNone ->
            Error (sprintf "%s: no shader definition selected" context)
        | Some assignment ->
            match ShaderLibrary.resolveChain library [ Some assignment; parent ] with
            | Ok _ -> Ok ()
            | Error reason -> Error (sprintf "%s: %s" context reason)
    match wholeResult with
    | Error reason -> Error reason
    | Ok () ->
    let mutable failure = None
    let mutable i = 0
    while failure.IsNone && i < assignments.Slots.Length do
        let slot = assignments.Slots.[i]
        if Surface.hasAssignment slot.Assignment then
            match ShaderLibrary.resolveChain library [ Some slot.Assignment; assignments.Whole; parent ] with
            | Ok _ -> ()
            | Error reason -> failure <- Some (sprintf "%s slot %d: %s" context slot.MaterialIndex reason)
        i <- i + 1
    match failure with
    | Some reason -> Error reason
    | None -> Ok ()

/// Whole-project validation for format 9: texture references, default actor shader, actor references,
/// mandatory layer/prop selections, definition references, override compatibility and parameter values.
let validateProjectWith (textures: TextureLibrary.TextureLibrary) (library: ShaderLibrary.ShaderLibrary) (defaultActorShader: string option) (registry: Registry) : Result<unit, string> =
    let mutable failure = None
    let check (context: string) (result: Result<unit, string>) =
        if failure.IsNone then
            match result with
            | Ok () -> ()
            | Error reason -> failure <- Some reason
    check "project shader texture references" <| ShaderLibrary.validateTextureReferences textures library
    check "project layered definitions" <|
        (let mutable failure = None
         for definition in ShaderLibrary.definitions library do
             if failure.IsNone then
                 match Surface.validateComposition definition.Composition with
                 | Ok () -> ()
                 | Error reason -> failure <- Some (sprintf "shader definition '%s': %s" (definition.Name.Trim()) reason)
         match failure with Some reason -> Error reason | None -> Ok ())
    check "project default actor shader" <|
        match ShaderLibrary.validateDefaultActorShader library defaultActorShader with
        | Ok () -> Ok ()
        | Error reason -> Error reason
    if failure.IsNone then
        check "project actors" <| ShaderUses.validateActorUses library defaultActorShader Seq.empty registry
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
                        match ShaderLibrary.resolveLayer library layer.Settings.Shader with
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

let validateProject (library: ShaderLibrary.ShaderLibrary) (defaultActorShader: string option) (registry: Registry) : Result<unit, string> =
    validateProjectWith TextureLibrary.empty library defaultActorShader registry

let private ofProject (project: Project) : TextureLibrary.TextureLibrary * ShaderLibrary.ShaderLibrary * string option * Registry =
    if project.Version <> projectVersion && project.Version <> previousProjectVersion then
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
    let library = project.Shaders |> Array.toList |> List.map (ofShaderDefinitionDto project.Version) |> ShaderLibrary.ofList
    match library with
    | Error reason -> failwithf "project: %s" reason
    | Ok library ->
    let registry =
        project.Scenarios
        |> Seq.map (fun entry -> entry.Name, Option.map ofContentsDto entry.Contents)
        |> OMap.ofSeq1
    let defaultActorShader = Option.map (fun (name: string) -> name.Trim()) project.DefaultActorShader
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
                | Symbol.Symbols ([ Symbol.Atom (name, _); Symbol.Atom ("None", _) ], _) when name = "PartMotions" || name = "ActorSettings" || name = "DefaultActorShader" -> false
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

let private isSymbolField (node: Symbol) : bool =
    symbolFieldName node |> Option.isSome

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

let private validateGrassBindingSymbol (label: string) (minimum: float32) (maximum: float32) (node: Symbol) : unit =
    match node with
    | Symbol.Symbols (Symbol.Atom ("Constant", _) :: [ value ], _) -> grassNumber label minimum maximum value
    | Symbol.Symbols (Symbol.Atom ("Painted", _) :: [ channel; zero; full ], _) ->
        let validChannels = Set.ofList [ "Red"; "Green"; "Blue"; "Alpha" ]
        match symbolAtomName channel with
        | Some name when validChannels.Contains name -> ()
        | Some name -> failwithf "grass: %s references undeclared or unknown channel '%s'" label name
        | None -> failwithf "grass: %s channel must be a name" label
        grassNumber (label + " zero endpoint") minimum maximum zero
        grassNumber (label + " full endpoint") minimum maximum full
    | _ -> failwithf "grass: %s must be Constant or Painted" label

/// Prime's decoder ignores unknown fields, takes the last of a duplicate and defaults a missing
/// number to zero, so each authored grass group checks its own fields before conversion.
let private validateGrassGroup (context: string) (required: string list) (fields: Symbol list) : unit =
    let seen = System.Collections.Generic.HashSet<string>()
    for field in fields do
        match symbolFieldName field with
        | None -> failwithf "grass: %s has a malformed field" context
        | Some name ->
        if not (List.contains name required) then failwithf "grass: %s has unknown field '%s'" context name
        if not (seen.Add name) then failwithf "grass: %s has duplicate field '%s'" context name
    for name in required do
        if not (seen.Contains name) then failwithf "grass: %s is missing required field '%s'" context name

let private grassFiniteNumber (label: string) (node: Symbol) : unit =
    match symbolAtomName node with
    | None -> failwithf "grass: %s must be a number" label
    | Some text ->
    match Double.TryParse (text, Globalization.NumberStyles.Float, Globalization.CultureInfo.InvariantCulture) with
    | true, value when Double.IsFinite value -> ()
    | true, _ -> failwithf "grass: %s must be finite" label
    | false, _ -> failwithf "grass: %s must be a number" label

let private validateGrassContrastFields (fields: Symbol list) : unit =
    let numeric = [ "ClumpBrightness"; "ClumpContrast"; "ColourGrouping"; "ColourPatchScale" ]
    let shadingRequired =
        [ "RootShadeSparse"; "RootShadeDense"; "TipLighten"; "Transmission"; "LeafGain"; "PerBladeLean"
          "CurvatureLean"; "ClumpLean"; "BandLow"; "BandHigh"; "BandSoftness"; "DiffuseFloor"; "SlopeBias" ]
    validateGrassGroup "contrast" (numeric @ [ "WarmTint"; "Shading" ]) fields
    let value name =
        match fields |> List.find (fun field -> symbolFieldName field = Some name) |> symbolFieldPayload with
        | Some payload -> payload
        | None -> failwithf "grass: contrast %s is missing its value" name
    for name in numeric do
        grassFiniteNumber ("contrast " + name) (value name)
    let tint = value "WarmTint"
    let components = symbolItems tint |> List.choose symbolFieldName |> List.sort
    if components <> [ "X"; "Y"; "Z" ] then failwith "grass: contrast WarmTint must be an XYZ colour"
    for component in symbolItems tint do
        match symbolFieldPayload component with
        | Some number -> grassNumber "contrast WarmTint component" 0.0f 1.0f number
        | None -> failwith "grass: contrast WarmTint component is missing its value"
    match value "Shading" with
    | Symbol.Symbols (entries, _) ->
        validateGrassGroup "shading" shadingRequired entries
        let shadingValue name =
            match entries |> List.find (fun entry -> symbolFieldName entry = Some name) |> symbolFieldPayload with
            | Some payload -> payload
            | None -> failwithf "grass: shading %s is missing its value" name
        for name in shadingRequired do
            grassFiniteNumber ("shading " + name) (shadingValue name)
    | _ -> failwith "grass: contrast Shading must be a record"

let private validateGrassContrastValue (value: Symbol) : unit =
    match value with
    | Symbol.Atom ("None", _) -> ()
    | Symbol.Symbols (Symbol.Atom ("Some", _) :: [ inner ], _) ->
        match inner with
        | Symbol.Symbols (fields, _) -> validateGrassContrastFields fields
        | _ -> failwith "grass: contrast has malformed fields"
    | _ -> failwith "grass: contrast must be None or Some"

let private validateGrassFields (fields: Symbol list) : unit =
    let allowed = Set.ofList [ "Enabled"; "Density"; "Height"; "Width"; "Curvature"; "Variation"; "WindResponse"; "MaxSlopeDegrees"; "ColourMode"; "Tint"; "Custom"; "Contrast" ]
    let seen = System.Collections.Generic.HashSet<string>()
    for field in fields do
        match symbolFieldName field with
        | None -> failwith "grass: malformed field"
        | Some name ->
            if not (allowed.Contains name) then failwithf "grass: unknown field '%s'" name
            if not (seen.Add name) then failwithf "grass: duplicate field '%s'" name
    for required in allowed do
        if required <> "Contrast" && not (seen.Contains required) then failwithf "grass: missing required field '%s'" required
    let get name = fields |> List.find (fun field -> symbolFieldName field = Some name) |> symbolFieldPayload
    match get "Density" with
    | Some value -> validateGrassBindingSymbol "density" 0.0f 400.0f value
    | None -> failwith "grass: Density is missing its value"
    match get "Height" with
    | Some value -> validateGrassBindingSymbol "height" 0.02f 2.0f value
    | None -> failwith "grass: Height is missing its value"
    match get "Width" with
    | Some value -> validateGrassBindingSymbol "width" 0.005f 0.25f value
    | None -> failwith "grass: Width is missing its value"
    match get "Curvature" with
    | Some value -> validateGrassBindingSymbol "curvature" 0.0f 1.0f value
    | None -> failwith "grass: Curvature is missing its value"
    match get "Variation" with
    | Some value -> validateGrassBindingSymbol "variation" 0.0f 1.0f value
    | None -> failwith "grass: Variation is missing its value"
    match get "WindResponse" with
    | Some value -> validateGrassBindingSymbol "wind response" 0.0f 1.0f value
    | None -> failwith "grass: WindResponse is missing its value"
    match get "MaxSlopeDegrees" with
    | Some value -> grassNumber "max slope" 0.0f 90.0f value
    | None -> failwith "grass: MaxSlopeDegrees is missing its value"
    match get "ColourMode" with
    | Some value ->
        match symbolAtomName value with
        | Some name when name = "Surface" || name = "Tinted" || name = "Custom" -> ()
        | Some name -> failwithf "grass: unknown colour mode '%s'" name
        | None -> failwith "grass: malformed ColourMode"
    | None -> failwith "grass: ColourMode is missing its value"
    for colour in [ "Tint"; "Custom" ] do
        match get colour with
        | Some value ->
            let components = symbolItems value |> List.choose symbolFieldName |> List.sort
            if components <> [ "X"; "Y"; "Z" ] then failwithf "grass: %s must be an XYZ colour" colour
            for component in symbolItems value do
                match symbolFieldPayload component with
                | Some number -> grassNumber (sprintf "%s component" colour) 0.0f 1.0f number
                | None -> failwithf "grass: %s component is missing its value" colour
        | None -> failwithf "grass: %s is missing its value" colour
    // Absent in format 12; when present it is validated here, and its absence is refused at decode.
    match fields |> List.tryFind (fun field -> symbolFieldName field = Some "Contrast") with
    | None -> ()
    | Some field ->
    match symbolFieldPayload field with
    | Some value -> validateGrassContrastValue value
    | None -> failwith "grass: Contrast is missing its value"

let private validateGrassField (field: Symbol) : unit =
    match symbolFieldPayload field with
    | None -> failwith "grass: option is missing its value"
    | Some value ->
    match value with
    | Symbol.Atom ("None", _) -> ()
    | Symbol.Symbols (Symbol.Atom ("Some", _) :: [ inner ], _) ->
        match inner with
        | Symbol.Symbols (fields, _) -> validateGrassFields fields
        | _ -> failwith "grass: malformed fields"
    | _ -> failwith "grass: option must be None or Some"

let private validateLayeredFields (fields: Symbol list) : unit =
    let allowed = Set.ofList [ "Base"; "Red"; "Green"; "Blue"; "Alpha"; "Channels"; "Roughness"; "Metallic"; "Grass" ]
    let seen = System.Collections.Generic.HashSet<string>()
    for field in fields do
        match symbolFieldName field with
        | None -> failwith "layered surface has a malformed field"
        | Some name ->
            if not (allowed.Contains name) then
                failwithf "layered surface: unknown field '%s'" name
            if not (seen.Add name) then
                failwithf "layered surface: duplicate field '%s'" name
    let channelCount =
        fields
        |> List.countBy (fun field -> symbolFieldName field |> Option.defaultValue "")
        |> List.sumBy (fun (name, count) -> if name = "Red" || name = "Green" || name = "Blue" || name = "Alpha" then count else 0)
    if channelCount > 4 then failwith "layered surface: a fifth channel is not supported"
    match fields |> List.tryFind (fun field -> symbolFieldName field = Some "Channels") with
    | None -> ()
    | Some channelsField ->
        let declarations =
            match symbolFieldPayload channelsField with
            | None -> failwith "layered surface: Channels entry is missing its list"
            | Some value when not (symbolIsArray value) -> failwith "layered surface: malformed Channels list"
            | Some value -> symbolItems value
        if declarations.Length > 4 then failwith "layered surface: a fifth channel is not supported"
        let validChannels = Set.ofList [ "Red"; "Green"; "Blue"; "Alpha" ]
        let validRoles = Set.ofList [ "Blend"; "Independent" ]
        let mutable seenChannels = Set.empty
        for declaration in declarations do
            match declaration with
            | Symbol.Symbols _ | Symbol.Quote _ -> ()
            | _ -> failwith "layered surface: malformed Channels entry"
            let declarationFields = symbolItems declaration
            if declarationFields.IsEmpty then failwith "layered surface: malformed Channels entry"
            let allowedDeclaration = Set.ofList [ "Channel"; "Name"; "Role" ]
            let seenDeclarationFields = System.Collections.Generic.HashSet<string>()
            for field in declarationFields do
                match symbolFieldName field with
                | Some name when allowedDeclaration.Contains name ->
                    if not (seenDeclarationFields.Add name) then
                        failwithf "layered surface: duplicate Channels field '%s'" name
                | Some name -> failwithf "layered surface: unknown Channels field '%s'" name
                | None -> failwith "layered surface: malformed Channels entry"
            match symbolFieldValue "Channel" declaration with
            | None -> failwith "layered surface: Channels entry is missing Channel"
            | Some channel ->
                match symbolAtomName channel with
                | Some key when validChannels.Contains key ->
                    if seenChannels.Contains key then failwithf "layered surface: duplicate channel '%s'" key
                    seenChannels <- seenChannels.Add key
                | Some key -> failwithf "layered surface: unknown channel '%s'" key
                | None -> failwith "layered surface: malformed Channels Channel"
            match symbolFieldValue "Name" declaration with
            | None -> failwith "layered surface: Channels entry is missing Name"
            | Some _ -> ()
            match symbolFieldValue "Role" declaration with
            | None -> failwith "layered surface: Channels entry is missing Role"
            | Some role ->
                match symbolAtomName role with
                | Some key when validRoles.Contains key -> ()
                | Some key -> failwithf "layered surface: unknown channel role '%s'" key
                | None -> failwith "layered surface: malformed Channels Role"
    match fields |> List.tryFind (fun field -> symbolFieldName field = Some "Grass") with
    | None -> ()
    | Some grassField -> validateGrassField grassField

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

let rec private validateLayeredSymbolNode (node: Symbol) : unit =
    match node with
    | Symbol.Symbols (items, _) ->
        match items with
        | Symbol.Atom ("Layered", _) :: rest ->
            let fields =
                match rest with
                | [ Symbol.Symbols (inner, _) ] when inner |> List.forall isSymbolField -> inner
                | _ when rest |> List.forall isSymbolField -> rest
                | _ -> failwith "layered surface has malformed fields"
            validateLayeredFields fields
            List.iter validateLayeredSymbolNode fields
        | _ -> List.iter validateLayeredSymbolNode items
    | Symbol.Quote (inner, _) -> validateLayeredSymbolNode inner
    | _ -> ()

/// Validate raw layered surfaces only in shader definitions' Composition.Surface expressions;
/// unrelated authored names elsewhere (zones, parts, textures) are not surface expressions.
let private validateLayeredShaders (root: Symbol) : unit =
    match symbolFieldValue "Shaders" root with
    | None -> ()
    | Some shaders ->
        for definition in symbolItems shaders do
            let name =
                match symbolFieldValue "Name" definition with
                | Some node -> symbolAtomName node |> Option.defaultValue "?"
                | None -> "?"
            match symbolFieldValue "Composition" definition with
            | None -> ()
            | Some composition ->
            match symbolFieldValue "Surface" composition with
            | None -> ()
            | Some surface ->
            try validateLayeredSymbolNode surface
            with ex -> failwithf "shader definition '%s': %s" name ex.Message

/// One decoded project document: the shared texture and shader libraries, default actor shader and scenario library.
[<Struct>]
type Snapshot =
    { Textures : TextureLibrary.TextureLibrary
      Shaders : ShaderLibrary.ShaderLibrary
      DefaultActorShader : string option
      Scenarios : Registry }

/// The project as s-syntax text (FR-002), including texture resources.
let encodeWith (textures: TextureLibrary.TextureLibrary) (library: ShaderLibrary.ShaderLibrary) (defaultActorShader: string option) (registry: Registry) : string =
    prettyPrintProject (toProject textures library defaultActorShader registry)

/// The project as s-syntax text with an empty texture library.
let encode (library: ShaderLibrary.ShaderLibrary) (defaultActorShader: string option) (registry: Registry) : string =
    encodeWith TextureLibrary.empty library defaultActorShader registry

let private withPaintLoader (loader: SplatMap.Reference -> Result<byte[], string>) (action: unit -> 'T) : 'T =
    let previous = paintLoader
    paintLoader <- loader
    try action ()
    finally paintLoader <- previous

/// Text back to a project with an explicit paint payload loader. Raises on malformed text,
/// duplicate/unknown layered fields or an unsupported version — the loader's to report.
let decodeWithLoader (loader: SplatMap.Reference -> Result<byte[], string>) (text: string) : Snapshot =
    withDecodeContext text (fun () ->
        let symbol = scvalue<Symbol> text
        validateLayeredShaders symbol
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
                withPaintLoader loader (fun () -> scvalue<ContentsDto> text |> ofContentsDto)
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
let saveToWith (path: string) (textures: TextureLibrary.TextureLibrary) (library: ShaderLibrary.ShaderLibrary) (defaultActorShader: string option) (registry: Registry) : unit =
    match ensurePaintsWritten (projectRootFor path) registry with
    | Error reason -> Diagnostics.reportf "project: paint payloads could not be written (%s); keeping the previous file" reason
    | Ok () -> ignore (writeAtomic path (encodeWith textures library defaultActorShader registry))

let saveTo (path: string) (library: ShaderLibrary.ShaderLibrary) (defaultActorShader: string option) (registry: Registry) : unit =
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
let persistWith (store: Store) (textures: TextureLibrary.TextureLibrary) (library: ShaderLibrary.ShaderLibrary) (defaultActorShader: string option) (registry: Registry) : unit =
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

let persist (store: Store) (library: ShaderLibrary.ShaderLibrary) (defaultActorShader: string option) (registry: Registry) : unit =
    persistWith store TextureLibrary.empty library defaultActorShader registry

/// Persist from the frame loop (FR-003): a new edit attempts immediately, and a failed attempt is
/// retried at most once per `retrySeconds`, so a persistent failure neither loses the edit nor writes
/// and reports every frame.
let persistFrameWith (store: Store) (dt: float) (textures: TextureLibrary.TextureLibrary) (library: ShaderLibrary.ShaderLibrary) (defaultActorShader: string option) (registry: Registry) : unit =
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

let persistFrame (store: Store) (dt: float) (library: ShaderLibrary.ShaderLibrary) (defaultActorShader: string option) (registry: Registry) : unit =
    persistFrameWith store dt TextureLibrary.empty library defaultActorShader registry

/// Whether the poll may run: only while the author is **editing**, and only when live reload is **on**. A pure
/// predicate, so the gate the frame applies is itself testable (FR-008).
let pollEnabled (editing: bool) (liveReload: bool) : bool = editing && liveReload

/// Read the file at most once per interval; when an **external** change is found and decodes and the caller's
/// validation accepts it, return the reloaded project. `validate` runs before the persistence tracker is
/// advanced, so a rejected reload leaves the open project, tracker and external file untouched. `None` means
/// nothing to do — not yet due, unchanged (the game's own write, or a no-op rewrite), absent, undecodable or
/// rejected; the last two are reported and retried next interval, leaving the running project alone.
let pollExternalWithTextures (store: Store) (dt: float) (validate: TextureLibrary.TextureLibrary -> ShaderLibrary.ShaderLibrary -> string option -> Registry -> Result<unit, string>) : Snapshot option =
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

let pollExternalWith (store: Store) (dt: float) (validate: ShaderLibrary.ShaderLibrary -> string option -> Registry -> Result<unit, string>) : Snapshot option =
    pollExternalWithTextures store dt (fun _ library defaultActorShader registry -> validate library defaultActorShader registry)

/// Reload without extra live-reference validation (used by tests and contexts with no live scene).
let pollExternal (store: Store) (dt: float) : Snapshot option =
    pollExternalWith store dt (fun _ _ _ -> Ok ())
