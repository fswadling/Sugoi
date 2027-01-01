module EditorState

// Transient editor UI state. A struct so copy-and-update (the editor rebuilds it
// on every input event) is a stack copy rather than a heap allocation; it is
// still updated functionally. The camera and scene are owned by GameplayState.

open System.Numerics
open Entity
open Command

// The channels in the Inspector's light-colour buffer (spec 043): one reused `float[3]` the colour
// picker draws over, so editing the light allocates nothing per frame.
[<Literal>]
let lightColorChannels = 3

// The Inspector's text-field buffers and the longest value each accepts. Sized for
// UTF-8's worst case (3 bytes for a BMP character) so encoding a value of up to
// `entityNameMaxChars` characters always fits and never needs a clamp mid-character. The
// prompt shares the name field's size, which is what the reference projects use for it.
[<Literal>]
let entityNameBufferSize = 256

[<Literal>]
let entityNameMaxChars = 63

// The Dialogue panel's line buffer (spec 038). Dialogue lines are prose, so this is
// generous; UTF-8's worst case is 3 bytes per BMP character.
[<Literal>]
let dialogueTextBufferSize = 1023

// The Cue panel's text field (spec 047): the selected node's text — an `Exposit`'s line, which is the same
// prose a dialogue line is — so it shares the Dialogue panel's size.
[<Literal>]
let cueTextBufferSize = 1023

// The editor-only placement anchors shared by waypoint, trigger, actor, and prop spawning (spec 099-101).
type SpawnAnchor =
    | Origin
    | Camera
    | Player

/// The ordered anchor palette both the creation menus and the Asset Browser's spawn selector draw.
let spawnAnchors : SpawnAnchor list = [ Origin; Camera; Player ]

let anchorName (anchor: SpawnAnchor) : string =
    match anchor with
    | Origin -> "Origin"
    | Camera -> "Camera"
    | Player -> "Player"

// The active transform tool, selected with 1/2/3.
type Tool =
    | Move
    | Rotate
    | Scale

// The Inspector's morph ownership filter (spec 107 FR-004).
type MorphOwnership =
    | AllControls
    | ManualControls
    | AutomaticControls

// Which gizmo axis a drag is operating on.
type GizmoAxis =
    | XAxis
    | YAxis
    | ZAxis

// State recorded when a gizmo drag begins: the grabbed axis, the pre-drag
// transform (the undo "before"), and the mouse hit on the drag plane.
type Drag =
    { Axis : GizmoAxis
      Start : Transform
      Grab : Vector3 }

// The Inspector's in-progress lighting edit (spec 043): the active zone's light as its numeric
// controls currently show it. Retained across frames while a drag is live so ImGui's drag
// accumulation is not reset from the committed light, then committed once on release.
[<Struct>]
type LightEdit =
    { Zone : string
      Working : Texture.LightSettings }

// The Inspector's in-progress layer edit (spec 118): the selected layer's placement and settings
// as its numeric controls currently show them. Retained across frames while a control is live so
// ImGui's drag accumulation is not reset from the committed layer, then committed once on release.
// `Euler` is the working rotation in degrees, kept alongside the quaternion for the rotation fields.
// Transient editor state: not undoable and not persisted.
[<Struct>]
type LayerEdit =
    { LayerId : uint32
      Placement : Transform
      Euler : Vector3
      Settings : LayerSettings }

/// The Inspector's in-progress motion-definition edit (spec 122): the selected part's motion as
/// its numeric controls currently show it, retained across frames while a drag is live and
/// committed once on release.
[<Struct>]
type PartMotionEdit =
    { Ref : EntityRef
      Definition : PartMotionDefinition option }

/// The Inspector's in-progress surface direction edit (spec 123): the selected assignment/node,
/// the committed direction and history depth it was opened against, and the direction its numeric
/// controls currently show, retained while a drag is live and committed once on release.
type SurfaceEdit =
    { Owner : EntityRef
      LayerId : uint32
      PartEpoch : uint32
      Scope : int option
      NodePath : int list
      Committed : Vector3
      History : int * int
      Inside : Vector3 }

/// The Shaders panel's in-progress shared default direction edit (spec 124).
type ShaderEdit =
    { Name : string
      Committed : Vector3
      History : int * int
      Inside : Vector3 }

/// The Shaders panel's in-progress repeat-size gesture (spec 126).
type TileEdit =
    { Name : string
      Committed : float32
      History : int * int
      Value : float32 }

/// The Layer Inspector's in-progress shader direction edit (spec 124).
type LayerShaderEdit =
    { LayerId : uint32
      Committed : Vector3
      History : int * int
      Inside : Vector3 }

/// Cached shader usage discovery for the Shaders panel (spec 124), invalidated when a relevant
/// authored input (library, scenarios, undo stack or zone count) changes.
type ShaderUsageCache =
    { Library : ShaderLibrary.ShaderLibrary
      DefaultActorShader : Surface.ActorShaderReference option
      Scenarios : ScenarioRegistry.Registry
      Undo : UndoStack
      ZoneCount : int
      Uses : ShaderUses.ShaderUse list
      FormattedDefinition : string option
      FormattedLines : string list
      FormattedHeader : string }

/// Cached unresolved authored part-surface entries for the selected layer, keyed on the layer's
/// identity/state/revision, its parts count and the current history depth.
type LayerSurfaceDiagnostics =
    { LayerId : uint32
      PartEpoch : uint32
      SourceRevision : uint64
      State : LayerState
      PartCount : uint32
      History : int * int
      Surfaces : Surface.PartSurface array
      Entries : Surface.PartSurface array }

/// One trigger event cue's transient inline-editor state (spec 121): the selected node, text
/// editing fields and reused text buffers. Retained per event so co-visible cue trees cannot
/// share a selection or buffer; cleared when the selected trigger changes.
[<Struct>]
type TriggerCueEdit =
    { Selection : int list option
      TextBuffer : byte[]
      TextPath : int list option
      Editing : bool
      TextBuffer2 : byte[]
      TextPath2 : int list option
      TextEditing2 : bool }

let createTriggerCueEdit () : TriggerCueEdit =
    { Selection = None
      TextBuffer = Array.zeroCreate cueTextBufferSize
      TextPath = None
      Editing = false
      TextBuffer2 = Array.zeroCreate cueTextBufferSize
      TextPath2 = None
      TextEditing2 = false }

[<Struct>]
type PaintBrush =
    { Radius : float32
      Strength : float32
      Hardness : float32
      Channel : SplatMap.PaintChannel
      Erase : bool
      // Independent-channel paint target, 0..1 (spec 128). Ignored by Blend channels and erase.
      TargetCoverage : float32 }

let defaultPaintBrush : PaintBrush =
    { Radius = 1.0f
      Strength = 1.0f
      Hardness = 0.5f
      Channel = SplatMap.Red
      Erase = false
      TargetCoverage = 1.0f }

[<Struct>]
type PaintPreview =
    { Center : Vector3
      U : Vector3
      V : Vector3
      Map : SplatMap.PaintMapId }

type PaintStrokeState =
    { Key : string
      Scope : Zone.PaintTargetScope
      Map : SplatMap.PaintMapId
      StartPaint : SplatMap.Paint option
      StartMap : SplatMap.Map option
      Plan : SplatMap.MapPlan option
      Density : float32
      mutable Draft : SplatMap.Map option
      mutable LastHit : Vector3 option
      mutable MaxInfluence : float32 array
      mutable DirtyMinX : int
      mutable DirtyMinZ : int
      mutable DirtyMaxX : int
      mutable DirtyMaxZ : int
      mutable PendingMinX : int
      mutable PendingMinZ : int
      mutable PendingMaxX : int
      mutable PendingMaxZ : int
      mutable Changed : bool
      Brush : PaintBrush
      // Stroke-start target role vector and independent target coverage (spec 128); mid-stroke edits
      // affect only the preview and the next stroke.
      Roles : SplatMap.ChannelRoles
      TargetCoverage : float32 }

[<Struct>]
type EditorState =
    { Selection : EntityRef option
      PendingFocus : string option
      Tool : Tool
      Snap : bool
      // The Asset Browser's shared placement anchor for actor and prop spawning (spec 101). Transient editor
      // state: not undoable and not persisted.
      SpawnAt : SpawnAnchor
      // Whether an external edit to the project file is picked up live while editing (spec 096). Transient editor
      // state, like `Snap`: not persisted, and not a step on the undo history.
      LiveReload : bool
      // Session-only camera frustum culling toggle (spec 113), default on; direct write, never persisted.
      FrustumCulling : bool
      // Last-completed-frame diagnostics readout cache (spec 113): reused while the stats value is unchanged.
      mutable FrameStatsCache : FrameStats.FrameStats
      mutable FrameStatsLines : string array
      Drag : Drag option
      DockingInitialized : bool
      Undo : UndoStack
      NudgeBefore : Transform option
      // The Inspector's entity-name field: the text, the ref that text belongs to, and
      // whether the field was live as of the last draw. The buffer is re-seeded — and the ref
      // re-pointed — only while the field is not live, so an edit in progress is never
      // overwritten and its text can never be applied to a different entity.
      NameBuffer : byte[]
      NameEditRef : EntityRef option
      NameEditing : bool
      // The Inspector's trigger-prompt field. The same shape as the name field, in its
      // own buffer because a selected trigger draws both.
      PromptBuffer : byte[]
      PromptEditRef : EntityRef option
      PromptEditing : bool
      // The Dialogue panel's line field (spec 038): transient UI scaffolding for a text
      // field, not dialogue state, which is why FR-009's "stores nothing beyond the state
      // itself" holds — no command is recorded and nothing is persisted.
      DialogueTextBuffer : byte[]
      DialogueTextEditing : bool
      // The Inspector's light-colour picker (spec 043): the reused `float[3]` a colour edit draws
      // over, seeded from the zone's colour while the picker is not live.
      LightColorBuffer : float32 array
      LightColorEditing : bool
      LightEdit : LightEdit option
      // The Inspector's sky-colour pickers (spec 092): a reused `float[3]` per colour, seeded from the zone's
      // zenith/horizon colour while its picker is not live, exactly as the light-colour buffer above.
      ZenithColorBuffer : float32 array
      ZenithColorEditing : bool
      HorizonColorBuffer : float32 array
      HorizonColorEditing : bool
      // The Shaders panel's grass colour pickers (spec 129/131): a reused `float[3]` per colour (tint,
      // custom and backlight), seeded from the definition's colour while its picker is not live, so a
      // drag or open popup is never overwritten mid-gesture.
      GrassTintColorBuffer : float32 array
      GrassTintColorEditing : bool
      GrassCustomColorBuffer : float32 array
      GrassCustomColorEditing : bool
      GrassBacklightColorBuffer : float32 array
      GrassBacklightColorEditing : bool
      // The Inspector's sky picker (spec 112): the zone whose sky controls were drawn (to reset transient
      // state on a zone change), the last rejected panorama selection's reason, and whether Panoramic
      // was chosen without a reference and is awaiting a valid image pick. Not persisted, not undoable.
      SkyUiZone : string option
      SkyPickError : string option
      SkyPendingPanoramic : bool
      // The active live sky gesture (spec 112): the edited zone and its sky before the drag, so one
      // released drag is one `SetSkydome` step. Not persisted, not itself undoable.
      SkyGesture : (string * Skydome.Settings) option
      // The active live grass wind gesture (spec 129): the edited zone and its wind before the drag,
      // so one released drag is one `SetWind` step. Not persisted, not itself undoable.
      WindGesture : (string * Grass.WindSettings) option
      // The Cue panel (spec 047): which node is selected, and the reused buffer for the selected node's text.
      // The selection is the panel's and is never written into a cue; the text buffer belongs to the node
      // `CueTextPath` names — not always the selected one — and is re-seeded only while the field is not live,
      // so an edit in progress is never overwritten and its text can never be applied to a different node
      // (the Inspector's `NameBuffer` rule). The cue's edits are steps on `Undo` above (spec 049), so the panel
      // keeps no history of its own.
      CueSelection : int list option
      CueTextBuffer : byte[]
      CueTextPath : int list option
      CueTextEditing : bool
      // A second text field for the ops that carry two editable strings (a cross-fade's two clips, a move's two
      // clips); the buffer/path/editing above are the first field, and they follow the same re-seed rule.
      CueTextBuffer2 : byte[]
      CueTextPath2 : int list option
      CueTextEditing2 : bool
      // The open filtered dropdown's text (spec 068): one reused buffer, since only one popup is open at a
      // time; it is cleared when a dropdown appears, so a newly opened combo starts unfiltered. The cue's
      // choosers and the Inspector's waypoint-next chooser share it.
      ComboFilter : byte[]
      // A structural cue edit (Add Child / Remove) in the last frame asked the Cue panel to re-focus the newly
      // selected node's row on the next one, so ImGui's keyboard-nav position is restored (rather than sent back
      // to the top of the panel, which is what a vanished focused widget and a hidden nav cursor otherwise do).
      CueRefocus : bool
      // The Outliner's add-zone name field (spec 079): a zone is named rather than chosen from a closed vocabulary,
      // so the name is typed into a reused buffer.
      ZoneNameBuffer : byte[]
      // The selected environment layer (spec 114), mutually exclusive with `Selection`; transient editor state.
      SelectedLayer : uint32 option
      LayerNameBuffer : byte[]
      LayerNameEditLayer : uint32 option
      LayerNameEditing : bool
      // The Inspector's in-progress numeric layer edit (spec 118); transient UI scaffolding, cleared when
      // the layer is left or a control finishes.
      LayerEdit : LayerEdit option
      // The Inspector's in-progress motion-definition edit (spec 122); transient UI scaffolding.
      PartMotionEdit : PartMotionEdit option
      // The Inspector's in-progress surface direction edit (spec 123); transient UI scaffolding.
      SurfaceEdit : SurfaceEdit option
      // The Shaders panel selection and in-progress shared default edit (spec 124); transient.
      SelectedShader : string option
      ShaderEdit : ShaderEdit option
      LayerShaderEdit : LayerShaderEdit option
      ShaderUsageCache : ShaderUsageCache option
      ShaderNameBuffer : byte[]
      ShaderRenameBuffer : byte[]
      // Reused buffers for the selected shader definition's channel-declaration label fields (spec 128).
      ShaderDeclarationBuffers : byte[] array
      ShaderDeclarationKey : string option
      ShaderDeclarationEditing : bool
      // Textures panel selection, buffers and the live repeat-size gesture (spec 126).
      SelectedTexture : string option
      TextureTileEdit : TileEdit option
      TextureNameBuffer : byte[]
      TextureRenameBuffer : byte[]
      TextureNewAlbedo : string option
      // Cached unresolved layer part-surface entries for the Layer Inspector (spec 123); transient.
      LayerSurfaceDiagnostics : LayerSurfaceDiagnostics option
      // The Advent panel's name field (spec 082): a milestone is named rather than chosen from a closed vocabulary,
      // so it is typed into a reused buffer, as the add-zone field is.
      AdventNameBuffer : byte[]
      // The Scenario panel's name field (spec 083): a scenario is named rather than chosen from a closed vocabulary,
      // so it is typed into a reused buffer, as the advent field is.
      ScenarioNameBuffer : byte[]
      // The Inspector's inline trigger-event cue editors (specs 058, 121): the trigger the per-event
      // fields belong to and three `TriggerCueEdit` entries indexed by `TriggerEvent` order
      // (Enter, Exit, Interact). Kept apart from the Cue panel's fields above so editors cannot share a
      // selection or buffer; all three reset when `TriggerCueRef` changes, so a path or text typed for
      // one trigger is never applied to another (the `NameEditRef` rule). Each commit is one `TriggerSet`
      // step on `Undo` above.
      TriggerCueRef : EntityRef option
      TriggerCueEdits : TriggerCueEdit array
      // The Songs panel's picker (spec 087): the music asset chosen in the dropdown but not yet added to the
      // mix. Transient UI scaffolding for the widget; the mix it edits is a `SetMix` step on `Undo` above.
      SongPick : string
      // The Inspector's morph filter (spec 107): a reused search buffer, ownership choice and
      // independent Active toggle. Transient UI state; filtering only affects row visibility.
      MorphFilterBuffer : byte[]
      MorphOwnership : MorphOwnership
      MorphActiveOnly : bool
      // The Inspector's transform readout, formatted only when the transform changes: a selection that is not
      // being moved reuses the three strings instead of rebuilding them every frame.
      mutable TransformCache : Transform voption
      mutable TransformText : string * string * string
      // The cue tree's built-row cache, keyed by drawing surface (`"cue"`, `"triggerenter"`, etc.), so the Cue panel
      // and each trigger event inline editor never evict each other (spec 105).
      CueRows : CueView.Cache
      // The cue editor's live numeric drag values, keyed by widget id (spec 122).
      CueNumbers : CueView.NumberCache
      // Transient paint authoring state (spec 127): paint mode, brush settings, density and
      // active stroke/preview. Never authored except through explicit paint commands.
      PaintMode : bool
      PaintMap : SplatMap.PaintMapId
      PaintBrush : PaintBrush
      PaintDensity : float32
      PaintDensities : Map<string, float32>
      PaintStroke : PaintStrokeState option
      PaintPreview : PaintPreview option
      PaintDiagnostic : string option }

/// Queue the Textures panel to focus the named resource without changing scene selection or history.
let openTexture (name: string) (editor: EditorState) : EditorState =
    { editor with PendingFocus = Some "Textures"; SelectedTexture = Some name }

let create () : EditorState =
    { Selection = None
      PendingFocus = None
      Tool = Move
      Snap = false
      SpawnAt = Origin
      LiveReload = true
      FrustumCulling = true
      FrameStatsCache = FrameStats.empty
      FrameStatsLines = [||]
      Drag = None
      DockingInitialized = false
      Undo = UndoStack.create ()
      NudgeBefore = None
      NameBuffer = Array.zeroCreate entityNameBufferSize
      NameEditRef = None
      NameEditing = false
      PromptBuffer = Array.zeroCreate entityNameBufferSize
      PromptEditRef = None
      PromptEditing = false
      DialogueTextBuffer = Array.zeroCreate dialogueTextBufferSize
      DialogueTextEditing = false
      LightColorBuffer = Array.zeroCreate lightColorChannels
      LightColorEditing = false
      LightEdit = None
      ZenithColorBuffer = Array.zeroCreate lightColorChannels
      ZenithColorEditing = false
      HorizonColorBuffer = Array.zeroCreate lightColorChannels
      HorizonColorEditing = false
      GrassTintColorBuffer = Array.zeroCreate lightColorChannels
      GrassTintColorEditing = false
      GrassCustomColorBuffer = Array.zeroCreate lightColorChannels
      GrassCustomColorEditing = false
      GrassBacklightColorBuffer = Array.zeroCreate lightColorChannels
      GrassBacklightColorEditing = false
      SkyUiZone = None
      SkyPickError = None
      SkyPendingPanoramic = false
      SkyGesture = None
      WindGesture = None
      CueSelection = None
      CueTextBuffer = Array.zeroCreate cueTextBufferSize
      CueTextPath = None
      CueTextEditing = false
      CueTextBuffer2 = Array.zeroCreate cueTextBufferSize
      CueTextPath2 = None
      CueTextEditing2 = false
      ComboFilter = Array.zeroCreate cueTextBufferSize
      CueRefocus = false
      ZoneNameBuffer = Array.zeroCreate entityNameBufferSize
      SelectedLayer = None
      LayerNameBuffer = Array.zeroCreate entityNameBufferSize
      LayerNameEditLayer = None
      LayerNameEditing = false
      LayerEdit = None
      PartMotionEdit = None
      SurfaceEdit = None
      SelectedShader = None
      ShaderEdit = None
      LayerShaderEdit = None
      ShaderUsageCache = None
      ShaderNameBuffer = Array.zeroCreate entityNameBufferSize
      ShaderRenameBuffer = Array.zeroCreate entityNameBufferSize
      ShaderDeclarationBuffers = Array.init 4 (fun _ -> Array.zeroCreate entityNameBufferSize)
      ShaderDeclarationKey = None
      ShaderDeclarationEditing = false
      SelectedTexture = None
      TextureTileEdit = None
      TextureNameBuffer = Array.zeroCreate entityNameBufferSize
      TextureRenameBuffer = Array.zeroCreate entityNameBufferSize
      TextureNewAlbedo = None
      LayerSurfaceDiagnostics = None
      AdventNameBuffer = Array.zeroCreate entityNameBufferSize
      ScenarioNameBuffer = Array.zeroCreate entityNameBufferSize
      TriggerCueRef = None
      TriggerCueEdits = [| createTriggerCueEdit (); createTriggerCueEdit (); createTriggerCueEdit () |]
      SongPick = ""
      MorphFilterBuffer = Array.zeroCreate entityNameBufferSize
      MorphOwnership = AllControls
      MorphActiveOnly = false
      TransformCache = ValueNone
      TransformText = ("", "", "")
      CueRows = CueView.createCache ()
      CueNumbers = CueView.createNumberCache ()
      PaintMode = false
      PaintMap = SplatMap.Primary
      PaintBrush = defaultPaintBrush
      PaintDensity = 32.0f
      PaintDensities = Map.empty
      PaintStroke = None
      PaintPreview = None
      PaintDiagnostic = None }
