module ZoneTemplate

// Authored zone staging (spec 079, layers by spec 114): a zone's ordered environment layers,
// its light, its sky and its placed standalone props. Ref-free — this is what a scenario stores
// and what a fork/restage installs, while `ZoneContents` (world/Zone.fs) is the identity-
// preserving snapshot a zone delete carries.
//
// Listed before `world/Zone.fs` in the compile list. This module must not name `Zone`; live-zone
// capture lives in `world/ScenarioZone.fs` and maps `Zone.captureLayers` through `layerTemplateOf`.

open Entity

/// One layer's authored recipe. `Parts` are empty for a Linked layer (it materializes from the
/// source asset on load) and are the authored part states in slot order for an Editable layer.
type LayerTemplate =
    { Name : string
      AssetId : string
      Placement : Transform
      Settings : LayerSettings
      Link : LayerLink
      Parts : PropState array
      PartMotions : Map<string, PartMotionDefinition> }

/// A zone's authored staging: ordered layers plus its own light, sky and placed props.
type ZoneStaging =
    { Layers : LayerTemplate array
      Light : Texture.LightSettings
      Skydome : Skydome.Settings
      Wind : Grass.WindSettings
      Props : PropState array }

/// The staging of a zone with no layers: default light and sky, no props.
let empty : ZoneStaging =
    { Layers = [||]; Light = Texture.defaultLight; Skydome = Skydome.defaultSettings; Wind = Grass.defaultWind; Props = [||] }

/// Capture one layer as a template: Linked emits only link/placement/settings; Editable captures
/// its live authored part states in slot order.
let layerTemplateOf (layer: EnvironmentLayer) : LayerTemplate =
    let parts =
        match layer.Link with
        | Linked -> [||]
        | Editable ->
            let collected = ResizeArray<PropState>(int layer.Parts.Count)
            layer.Parts.IteriAlive (fun _ _ part -> collected.Add part.State)
            collected.ToArray()
    { Name = layer.Name
      AssetId = layer.AssetId
      Placement = layer.Placement
      Settings = layer.Settings
      Link = layer.Link
      Parts = parts
      PartMotions = layer.PartMotions }

/// Default per-layer part capacity; enough headroom for part duplication, sized larger only when
/// an editable template or materialized asset needs it.
[<Literal>]
let PartsCapacity = 512u

/// Build a live layer's parts map from authored states (fresh slots, no resources yet).
let layerPartsFromTemplate (parts: PropState array) : SlotMap.SlotMap<Prop> =
    let capacity = max PartsCapacity (uint32 parts.Length)
    let map = SlotMap.SlotMap<Prop>(capacity)
    for state in parts do
        let prop =
            { Prop.State = state
              Physics = None
              Renderer = Unchecked.defaultof<EnvironmentRender.EnvironmentRender>
              Runtime = noPartRuntimePose }
        map.Add prop |> ignore
    map
