module Command

// Undoable editor commands. Each content command names the **place** it acts on and stores the data
// needed to apply and undo a mutation there, plus the affected `EntityRef` (kind, index, generation, and
// — for a part — its environment epoch). The generation and epoch are what let a restored entity be told
// apart from one that reused its slot; the place is what lets a step act on its own zone rather than
// whichever place is active, so a `Batch` may span places (spec 077).
//
// A create and a delete exist per entity kind, each carrying that kind's own authored
// value — what `Zone.capture*` reads off a live entity. There is no kind-agnostic payload:
// the base entity every kind shares could not carry a kind's own authored state, which is
// what this shape exists to fix. A `*Create` serves both spawning a new entity and
// duplicating an existing one, since the two were always the same operation and differ
// only in where the payload came from.
//
// A payload is the authored record itself, so it cannot express a physics attachment, a
// renderer, or a runtime flag: those are different types, held by the entity beside its
// `State` and rebuilt by `Zone.occupy*`.
//
// A command may also be several mutations that were one gesture (`Batch`), which keeps the
// rule that one command is one undo step true for a gesture that has to replace a zone's
// environment and every prop in it at once.

open Prime
open Entity
open Zone
open Texture
open SlotMap
open ZoneTemplate

type Command =
    // An edit of the properties every kind shares. The `Place` names the zone the command acts on.
    | Transform of ZoneId : string * Ref : EntityRef * Before : Transform * After : Transform
    | Rename of ZoneId : string * Ref : EntityRef * Before : string * After : string
    // The four authored base flags of an entity (spec 108): enabled, visible, selectable, draggable.
    | EntityFlags of ZoneId : string * Ref : EntityRef * Before : EntityFlags * After : EntityFlags
    // One create and one delete per kind, carrying the kind's own authored value. Actor steps also keep
    // the zone incarnation they were recorded against, so undo/redo cannot touch a recreated zone's actor.
    | ActorCreate of ZoneId : string * Ref : EntityRef * Actor : ActorState * Instance : uint64
    | ActorDelete of ZoneId : string * Ref : EntityRef * Actor : ActorState * Instance : uint64
    | PropCreate of ZoneId : string * Ref : EntityRef * Prop : PropState
    | PropDelete of ZoneId : string * Ref : EntityRef * Prop : PropState
    | PartCreate of ZoneId : string * Ref : EntityRef * Part : PropState
    // Explicit part deletion removes its layer-owned surface entry too; undo restores that entry
    // with the part. A source that merely lost the part keeps its entry as unresolved.
    | PartDelete of ZoneId : string * Ref : EntityRef * Part : PropState * Surface : Surface.PartSurface option * Paint : SplatMap.PartPaint option
    | WaypointCreate of ZoneId : string * Ref : EntityRef * Waypoint : Waypoint
    | WaypointDelete of ZoneId : string * Ref : EntityRef * Waypoint : Waypoint
    | TriggerCreate of ZoneId : string * Ref : EntityRef * Trigger : TriggerState
    | TriggerDelete of ZoneId : string * Ref : EntityRef * Trigger : TriggerState
    // A property edit that belongs to one kind: a waypoint's link, a trigger's shape.
    | Link of ZoneId : string * Ref : EntityRef * Before : EntityRef option * After : EntityRef option
    | TriggerSet of ZoneId : string * Ref : EntityRef * Before : TriggerState * After : TriggerState
    | ActorPhysicsSet of ZoneId : string * Ref : EntityRef * Before : ActorPhysics * After : ActorPhysics
    // Actor shader references (spec 125): one placement's optional named definition, before/after.
    | ActorShaderSet of ZoneId : string * Ref : EntityRef * Before : Surface.ActorShaderReference option * After : Surface.ActorShaderReference option * Instance : uint64
    // Standalone prop surface assignments (spec 123): a stable entity ref and immutable before/after.
    | PropSurfacesSet of ZoneId : string * Ref : EntityRef * Before : Surface.Assignments * After : Surface.Assignments
    // Placement paint edits (spec 127, maps spec 132): one unified undo step for strokes, map creation
    // and Reset Paint; `Map` selects the entry of the target's sparse paint set.
    | PropPaintSet of ZoneId : string * Ref : EntityRef * Map : SplatMap.PaintMapId * Before : SplatMap.Paint option * After : SplatMap.Paint option
    | PartPaintSet of ZoneId : string * LayerId : uint32 * Name : string * SubmeshIndex : int * SubmeshCount : int * Map : SplatMap.PaintMapId * Before : SplatMap.Paint option * After : SplatMap.Paint option
    // Ordinary stroke history: compact sample patches instead of retaining whole map versions.
    | PropPaintPatch of ZoneId : string * Ref : EntityRef * Map : SplatMap.PaintMapId * HadPaint : bool * Layout : SplatMap.MapLayout * Roles : SplatMap.ChannelRoles * Changes : SplatMap.SampleChange array
    | PartPaintPatch of ZoneId : string * LayerId : uint32 * Name : string * SubmeshIndex : int * SubmeshCount : int * Map : SplatMap.PaintMapId * HadPaint : bool * Layout : SplatMap.MapLayout * Roles : SplatMap.ChannelRoles * Changes : SplatMap.SampleChange array
    // The extend gesture as one step: create `Ref` from `Waypoint` and point `From` at it.
    | LinkSpawn of ZoneId : string * From : EntityRef * Before : EntityRef option * Ref : EntityRef * Waypoint : Waypoint
    // Environment layers (spec 114). Add/remove/reset are state-level because they reassess
    // source residency across every present zone; the rest carry before/after values for a layer id.
    | LayerAdd of ZoneId : string * Layer : EnvironmentLayer
    | LayerRemove of ZoneId : string * Index : int * Layer : EnvironmentLayer
    | LayerTransform of ZoneId : string * LayerId : uint32 * Before : Transform * After : Transform
    | LayerRename of ZoneId : string * LayerId : uint32 * Before : string * After : string
    | LayerSettingsSet of ZoneId : string * LayerId : uint32 * Before : LayerSettings * After : LayerSettings
    | LayerLinkSet of ZoneId : string * LayerId : uint32 * Before : LayerLink * After : LayerLink
    | PartMotionSet of ZoneId : string * LayerId : uint32 * Part : string * Before : PartMotionDefinition option * After : PartMotionDefinition option
    | LayerReset of ZoneId : string * Before : EnvironmentLayer * Next : EnvironmentLayer
    // Zone-level rather than an entity: the authored light (spec 043). Pushed by the Inspector's
    // committed edits and carried by an instantiate, so a light change is reversible like any other.
    | SetLight of ZoneId : string * Previous : LightSettings * Next : LightSettings
    // Zone-level rather than an entity: the authored sky (spec 092), the pendant of `SetLight`. Pushed by
    // the Inspector's committed edits, so tuning the sky is reversible like the light.
    | SetSkydome of ZoneId : string * Previous : Skydome.Settings * Next : Skydome.Settings
    // Zone-level grass wind (spec 129), the pendant of `SetSkydome`.
    | SetWind of ZoneId : string * Previous : Grass.WindSettings * Next : Grass.WindSettings
    // Zone-level rather than an entity: the player designation (spec 045) — which of the zone's actors is
    // the avatar. The payload is the value `Player` already holds, so no fourth spelling of it is
    // introduced, and `Previous` is what makes undoing a re-designation restore the *previous actor*
    // rather than no player at all.
    | SetPlayer of ZoneId : string * Previous : Handle voption * Next : Handle voption
    // Several mutations that were one gesture: applied forwards, reversed backwards, so a create and
    // the delete that preceded it cannot come apart. One entry on the stack, like any other command,
    // and a step that puts a zone back exactly is what needs it (spec 035 FR-005). Not itself a place's:
    // each sub-command names its own, so a batch may span places.
    | Batch of Commands : Command list
    // The active place moved (spec 048, spec 077). A content command now names its own place, so this is no
    // longer load-bearing for undo's correctness; it stays because switching the active place is itself an
    // edit the author can undo.
    | ZoneMove of Previous : string * Next : string
    // A place was made present, and made active (spec 048, 061). `Previous` is the place active before the
    // add, which its undo restores: an add and the active change it causes are **one** step, so one click is
    // one undo.
    | ZoneAdd of Previous : string * Name : string * Instance : uint64
    // A place was made absent (spec 048, 061), carrying everything needed to put its zone back. The removed
    // place is never the active one (spec 061 FR-011), so `Previous` is the active place and is unchanged by
    // the delete; its undo rebuilds the zone in place without switching (spec 077 FR-014).
    | ZoneDelete of Previous : string * Name : string * Contents : ZoneContents
    // A place was made present **without** entering it (spec 078); its staging rides the command (spec 079) so
    // redo needs no store. `ZoneAdd` makes a place present *and active*, but a fork must not switch the layout. It
    // carries no `Previous` — it never changes the active place. Apply makes the place present and stages it from
    // `Staging`; undo removes the place.
    | ZonePresent of Name : string * Staging : ZoneStaging * Instance : uint64
    // A present zone's staging was replaced (spec 079): a fork into a zone the scene already holds. State-level
    // like `ZonePresent`, because only the state-level runner knows the active place and can detach an inactive
    // zone's built bodies. Apply stages to `Next`; undo stages back to `Previous`.
    | ZoneStage of Name : string * Previous : ZoneStaging * Next : ZoneStaging * Instance : uint64
    // Every zone was retired and the world returned to its start (spec 084). The payload is the whole previous
    // world — each present zone's name and authored contents, and which was active — so undo rebuilds it in place.
    // State-level like `ZoneDelete`: only the state knows the physics world, the GPU device and the active place,
    // and a `Batch` cannot express it (a delete may not name the active zone, and the step must also install the
    // fresh start). The running cue is reset by a sibling `SetCue` in the same batch, so this case stays zones-only.
    | ZonesClear of Previous : (string * ZoneContents) list * PreviousActive : string * Fresh : uint64
    // The screen's cue was edited (spec 049). It is not a zone's — a cue spans zones (spec 046 FR-013) — so, like
    // a zone step, it is carried out against the gameplay state and not by the zone-level runner. The payload is
    // the two cue values: a cue is immutable, so a snapshot is a reference, and that is exactly what the cue's
    // own history stored before this feature. `Cue.Cue` is module-qualified because the module and the type share
    // the name; `state/EditorState.fs` writes it the same way.
    | SetCue of Previous : Cue.Cue * Next : Cue.Cue
    // The named adventure flags were edited (spec 055; a string set since spec 082). Like `SetCue`, it is not a
    // zone's — the set is project state on `SharedState` (`specs/055` FR-002) — so it is a state-level step carried
    // by `Undo` and never by the zone-level runner. The payload is the two set values: the set is immutable, so a
    // snapshot is the set itself, and a before/after pair makes undo total (an add and a remove are the same shape).
    | Advent of Previous : OSet<string> * Next : OSet<string>
    // The scenario library was edited (spec 070; string-keyed since spec 083): an add, delete, clear or register,
    // as a before/after pair of the whole library. Like `SetCue` and `Advent`, it is not a zone's — a scenario spans
    // zones — so it is a state-level step carried by `Undo` and never by the zone-level runner. The library is a
    // persistent ordered map, so the pair is a reference snapshot, and one shape covers every kind of edit.
    | SetScenario of Previous : ScenarioRegistry.Registry * Next : ScenarioRegistry.Registry
    // The project shader library was edited (spec 124): a create, edit, duplicate, delete or undo/redo
    // persists immediately; a rename also rewrites every live and registered reference atomically.
    | SetTextureLibrary of Previous : TextureLibrary.TextureLibrary * Next : TextureLibrary.TextureLibrary
    | TextureRename of OldName : string * NewName : string * PreviousTextures : TextureLibrary.TextureLibrary * NextTextures : TextureLibrary.TextureLibrary * PreviousShaders : ShaderLibrary.ShaderLibrary * NextShaders : ShaderLibrary.ShaderLibrary
    | SetShaderLibrary of Previous : ShaderLibrary.ShaderLibrary * Next : ShaderLibrary.ShaderLibrary
    | SetDefaultActorShader of Previous : Surface.ActorShaderReference option * Next : Surface.ActorShaderReference option
    | ShaderRename of OldName : string * NewName : string * PreviousLibrary : ShaderLibrary.ShaderLibrary * NextLibrary : ShaderLibrary.ShaderLibrary * PreviousScenarios : ScenarioRegistry.Registry * NextScenarios : ScenarioRegistry.Registry * PreviousDefault : Surface.ActorShaderReference option * NextDefault : Surface.ActorShaderReference option
    // The music mix was edited (spec 087): a weight, loop, master or row-set change, as a before/after pair
    // of the whole mix — the mix is immutable, so the pair is a reference snapshot. Like `SetCue`, `Advent`
    // and `SetScenario`, it is not a zone's (the mix is project-wide), so it is a state-level step carried by
    // `Undo` and never by the zone-level runner.
    | SetMix of Previous : Music.Mix * Next : Music.Mix

// ── the place a command acts on ──

/// The place a content command acts on, or `None` for a state-level step and for a `Batch` (whose sub-commands
/// each name their own place). The state-level runner resolves `Some place` to its zone before handing the
/// command to the zone-level runner, so a step acts on its own place, not the active one. Total: a case either
/// names its place or is one of the state-level steps listed below.
let placeOf (cmd: Command) : string option =
    match cmd with
    | Transform (place, _, _, _)
    | Rename (place, _, _, _)
    | EntityFlags (place, _, _, _)
    | ActorCreate (place, _, _, _)
    | ActorDelete (place, _, _, _)
    | PropCreate (place, _, _)
    | PropDelete (place, _, _)
    | PartCreate (place, _, _)
    | PartDelete (place, _, _, _, _)
    | WaypointCreate (place, _, _)
    | WaypointDelete (place, _, _)
    | TriggerCreate (place, _, _)
    | TriggerDelete (place, _, _)
    | Link (place, _, _, _)
    | TriggerSet (place, _, _, _)
    | ActorPhysicsSet (place, _, _, _)
    | ActorShaderSet (place, _, _, _, _)
    | PropSurfacesSet (place, _, _, _)
    | PropPaintSet (place, _, _, _, _)
    | PartPaintSet (place, _, _, _, _, _, _, _)
    | PropPaintPatch (place, _, _, _, _, _, _)
    | PartPaintPatch (place, _, _, _, _, _, _, _, _, _)
    | LinkSpawn (place, _, _, _, _)
    | LayerTransform (place, _, _, _)
    | LayerRename (place, _, _, _)
    | LayerSettingsSet (place, _, _, _)
    | LayerLinkSet (place, _, _, _)
    | PartMotionSet (place, _, _, _, _)
    | SetLight (place, _, _)
    | SetSkydome (place, _, _)
    | SetWind (place, _, _)
    | SetPlayer (place, _, _) ->
        Some place
    | LayerAdd _
    | LayerRemove _
    | LayerReset _
    | Batch _
    | ZoneMove _
    | ZoneAdd _
    | ZoneDelete _
    | ZonePresent _
    | ZoneStage _
    | ZonesClear _
    | SetCue _
    | Advent _
    | SetScenario _
    | SetTextureLibrary _
    | TextureRename _
    | SetShaderLibrary _
    | SetDefaultActorShader _
    | ShaderRename _
    | SetMix _ ->
        None

/// Whether `cmd` is carried out by the state-level runner (`Undo`) rather than by a zone. One classifier:
/// placement (`placeOf`) answers it, and application/inversion refuse a state-level step through it, so a new
/// state-level case cannot be classified in one dispatcher and forgotten in the others.
let isStateLevel (cmd: Command) : bool =
    Option.isNone (placeOf cmd)

// ── apply / undo a single command ──

// Layer settings snapshots predate later live paint changes (e.g. Retry Load). Merge paint per part
// identity: entries the command did not change keep the current authored value, while entries the
// command added, removed or modified take their recorded target value.
let private mergePartPaints (current: SplatMap.PartPaint array) (source: SplatMap.PartPaint array) (target: SplatMap.PartPaint array) : SplatMap.PartPaint array =
    if obj.ReferenceEquals(source, target) then current else
    let changed (entry: SplatMap.PartPaint) =
        let sourceEntry = EnvironmentLayer.findPartPaint source entry.Name entry.SubmeshIndex entry.SubmeshCount
        let targetEntry = EnvironmentLayer.findPartPaint target entry.Name entry.SubmeshIndex entry.SubmeshCount
        sourceEntry <> targetEntry
    let mutable merged = current
    for entry in target do
        if changed entry then merged <- EnvironmentLayer.upsertPartPaint merged entry
    for entry in source do
        let targetEntry = EnvironmentLayer.findPartPaint target entry.Name entry.SubmeshIndex entry.SubmeshCount
        if targetEntry.IsNone && changed entry then
            merged <- EnvironmentLayer.removePartPaint merged entry.Name entry.SubmeshIndex entry.SubmeshCount
    merged

let private settingsWithMergedPaint (zone: Zone) (layerId: uint32) (source: LayerSettings) (target: LayerSettings) (stored: LayerSettings) : LayerSettings =
    match tryLayer zone layerId with
    | ValueNone -> stored
    | ValueSome layer -> { stored with PartPaints = mergePartPaints layer.Settings.PartPaints source.PartPaints target.PartPaints }

// Replace one map entry of a target's sparse paint set; `None` removes the entry (a missing entry
// reads zero). Applied paint edits only touch the entry the command names.
let private withPaintEntry (mapId: SplatMap.PaintMapId) (paint: SplatMap.Paint option) (paints: SplatMap.PaintSet) : SplatMap.PaintSet =
    match paint with
    | Some value -> Map.add mapId value paints
    | None -> Map.remove mapId paints

let rec apply (zone: Zone) (physics: Physics.World) (assets: Assets.AssetManager) (cmd: Command) : unit =
    match cmd with
    | Transform (_, r, _, after) ->
        setTransform zone physics r after
    | Rename (_, r, _, after) ->
        setName zone r after
    | EntityFlags (_, r, _, after) ->
        setFlags zone r after
    | ActorCreate (_, r, actor, _) ->
        occupyActor zone physics assets r actor
    | ActorDelete (_, r, _, _) ->
        removeActor zone physics r
    | PropCreate (place, r, prop) ->
        occupyPropWith (EnvironmentLayer.diagnosticContext (ValueSome place)) zone physics assets r prop
    | PropDelete (_, r, _) ->
        removeProp zone physics r
    | PartCreate (_, r, part) ->
        occupyPart zone physics assets r part
    | PartDelete (_, r, _, _, paintEntry) ->
        let layer = tryLayerForPart zone r
        removePart zone physics r
        match layer, paintEntry with
        | ValueSome layer, Some entry ->
            match tryLayerIndex zone layer.Id with
            | Some index ->
                // removePart updated PartSurfaces on the live layer; read the latest layer so
                // removing paint does not write the pre-removal settings back.
                let current = zone.Layers.[index]
                let settings = { current.Settings with PartPaints = EnvironmentLayer.removePartPaint current.Settings.PartPaints entry.Name entry.SubmeshIndex entry.SubmeshCount }
                zone.Layers.[index] <- { current with Settings = settings }
                do EnvironmentBatch.markDirty zone.Batch
            | None -> ()
        | _ -> ()
    | WaypointCreate (_, r, waypoint) ->
        occupyWaypoint zone r waypoint
    | WaypointDelete (_, r, _) ->
        removeWaypoint zone r
    | TriggerCreate (_, r, trigger) ->
        occupyTrigger zone r trigger
    | TriggerDelete (_, r, _) ->
        removeTrigger zone r
    | Link (_, r, _, after) ->
        setWaypointNext zone r after
    | TriggerSet (_, r, _, after) ->
        setTrigger zone r after
    | ActorPhysicsSet (_, r, _, after) ->
        setActorPhysics zone physics assets r after
    | ActorShaderSet (_, r, _, after, _) ->
        setActorShader zone r after
    | PropSurfacesSet (place, r, _, after) ->
        setPropSurfacesWith (EnvironmentLayer.diagnosticContext (ValueSome place)) zone r after
    | PropPaintSet (_, r, mapId, _, after) ->
        let paints = withPaintEntry mapId after (getPropPaint zone r)
        match setPropPaint zone r paints with
        | Ok () -> ()
        | Error reason -> failwith reason
    | PartPaintSet (_, layerId, name, submeshIndex, submeshCount, mapId, _, after) ->
        let paints = withPaintEntry mapId after (getPartPaint zone layerId name submeshIndex submeshCount)
        match setPartPaint zone layerId name submeshIndex submeshCount paints with
        | Ok () -> ()
        | Error reason -> failwith reason
    | PropPaintPatch (_, r, mapId, hadPaint, layout, roles, changes) ->
        let paints = getPropPaint zone r
        let current = Map.tryFind mapId paints
        let result =
            if hadPaint then SplatMap.applyStrokePatchWithRoles true current layout roles changes
            elif current.IsNone then SplatMap.applyStrokePatchWithRoles true None layout roles changes
            else Error "paint patch expected an unpainted prop"
        match result with
        | Ok paint ->
            match setPropPaint zone r (withPaintEntry mapId paint paints) with
            | Ok () -> ()
            | Error reason -> failwith reason
        | Error reason -> failwith reason
    | PartPaintPatch (_, layerId, name, submeshIndex, submeshCount, mapId, hadPaint, layout, roles, changes) ->
        let paints = getPartPaint zone layerId name submeshIndex submeshCount
        let current = Map.tryFind mapId paints
        let result =
            if hadPaint then SplatMap.applyStrokePatchWithRoles true current layout roles changes
            elif current.IsNone then SplatMap.applyStrokePatchWithRoles true None layout roles changes
            else Error "paint patch expected an unpainted part"
        match result with
        | Ok paint ->
            match setPartPaint zone layerId name submeshIndex submeshCount (withPaintEntry mapId paint paints) with
            | Ok () -> ()
            | Error reason -> failwith reason
        | Error reason -> failwith reason
    | LinkSpawn (_, from, _, r, waypoint) ->
        occupyWaypoint zone r waypoint
        setWaypointNext zone from (Some r)
    | LayerTransform (_, layerId, _, after) ->
        setLayerPlacement zone physics assets layerId after
    | LayerRename (_, layerId, _, after) ->
        renameLayer zone layerId after
    | LayerSettingsSet (place, layerId, before, after) ->
        let settings = settingsWithMergedPaint zone layerId before after after
        setLayerSettingsWith (EnvironmentLayer.diagnosticContext (ValueSome place)) zone physics assets layerId settings
    | LayerLinkSet (_, layerId, _, after) ->
        setLayerLink zone physics layerId after
    | PartMotionSet (_, layerId, part, _, after) ->
        setPartMotion zone layerId part after
    | SetLight (_, _, next) ->
        zone.Light <- next
    | SetSkydome (_, _, next) ->
        zone.Skydome <- next
    | SetWind (_, _, next) ->
        zone.Wind <- next
    | SetPlayer (_, _, next) ->
        zone.Player <- next
        ensurePlayerDynamic zone physics assets
    // A zone move is not an edit to one zone, so the zone-level runner cannot carry it out: `Undo.apply`
    // does, against the state (spec 048). The cue is the same kind of step (spec 049) — it is not a zone's
    // either. Reaching one of these here is a broken invariant, not a value to ignore.
    | Batch commands ->
        for cmd in commands do apply zone physics assets cmd
    | cmd when isStateLevel cmd ->
        invalidOp "Command.apply: a state-level step is on the gameplay state's history, not a zone edit"
    | _ -> invalidOp "Command.apply: an unclassified command"

let rec undo (zone: Zone) (physics: Physics.World) (assets: Assets.AssetManager) (cmd: Command) : unit =
    match cmd with
    | Transform (_, r, before, _) ->
        setTransform zone physics r before
    | Rename (_, r, before, _) ->
        setName zone r before
    | EntityFlags (_, r, before, _) ->
        setFlags zone r before
    | ActorCreate (_, r, _, _) ->
        removeActor zone physics r
    | ActorDelete (_, r, actor, _) ->
        occupyActor zone physics assets r actor
    | PropCreate (_, r, _) ->
        removeProp zone physics r
    | PropDelete (place, r, prop) ->
        occupyPropWith (EnvironmentLayer.diagnosticContext (ValueSome place)) zone physics assets r prop
    | PartCreate (_, r, _) ->
        removePart zone physics r
    | PartDelete (place, r, part, surface, paintEntry) ->
        occupyPart zone physics assets r part
        let layer = tryLayerForPart zone r
        match layer with
        | ValueNone -> ()
        | ValueSome layer ->
            let surfaces =
                match surface with
                | Some entry -> Surface.upsertPart layer.Settings.PartSurfaces entry
                | None -> layer.Settings.PartSurfaces
            let paints =
                match paintEntry with
                | Some entry -> EnvironmentLayer.upsertPartPaint layer.Settings.PartPaints entry
                | None -> layer.Settings.PartPaints
            if surfaces <> layer.Settings.PartSurfaces || paints <> layer.Settings.PartPaints then
                // Restore both entries through the paint-aware settings path so the revived part's
                // renderer slice is re-resolved with its restored surface and paint.
                setLayerSettingsWith (EnvironmentLayer.diagnosticContext (ValueSome place)) zone physics assets layer.Id { layer.Settings with PartSurfaces = surfaces; PartPaints = paints }
    | WaypointCreate (_, r, _) ->
        removeWaypoint zone r
    | WaypointDelete (_, r, waypoint) ->
        occupyWaypoint zone r waypoint
    | TriggerCreate (_, r, _) ->
        removeTrigger zone r
    | TriggerDelete (_, r, trigger) ->
        occupyTrigger zone r trigger
    | Link (_, r, before, _) ->
        setWaypointNext zone r before
    | TriggerSet (_, r, before, _) ->
        setTrigger zone r before
    | ActorPhysicsSet (_, r, before, _) ->
        setActorPhysics zone physics assets r before
    | ActorShaderSet (_, r, before, _, _) ->
        setActorShader zone r before
    | PropSurfacesSet (place, r, before, _) ->
        setPropSurfacesWith (EnvironmentLayer.diagnosticContext (ValueSome place)) zone r before
    | PropPaintSet (_, r, mapId, before, _) ->
        let paints = withPaintEntry mapId before (getPropPaint zone r)
        match setPropPaint zone r paints with
        | Ok () -> ()
        | Error reason -> failwith reason
    | PartPaintSet (_, layerId, name, submeshIndex, submeshCount, mapId, before, _) ->
        let paints = withPaintEntry mapId before (getPartPaint zone layerId name submeshIndex submeshCount)
        match setPartPaint zone layerId name submeshIndex submeshCount paints with
        | Ok () -> ()
        | Error reason -> failwith reason
    | PropPaintPatch (_, r, mapId, hadPaint, layout, roles, changes) ->
        let paints = getPropPaint zone r
        if not hadPaint then
            match setPropPaint zone r (withPaintEntry mapId None paints) with
            | Ok () -> ()
            | Error reason -> failwith reason
        else
            let current = Map.tryFind mapId paints
            match SplatMap.applyStrokePatchWithRoles false current layout roles changes with
            | Ok paint ->
                match setPropPaint zone r (withPaintEntry mapId paint paints) with
                | Ok () -> ()
                | Error reason -> failwith reason
            | Error reason -> failwith reason
    | PartPaintPatch (_, layerId, name, submeshIndex, submeshCount, mapId, hadPaint, layout, roles, changes) ->
        let paints = getPartPaint zone layerId name submeshIndex submeshCount
        if not hadPaint then
            match setPartPaint zone layerId name submeshIndex submeshCount (withPaintEntry mapId None paints) with
            | Ok () -> ()
            | Error reason -> failwith reason
        else
            let current = Map.tryFind mapId paints
            match SplatMap.applyStrokePatchWithRoles false current layout roles changes with
            | Ok paint ->
                match setPartPaint zone layerId name submeshIndex submeshCount (withPaintEntry mapId paint paints) with
                | Ok () -> ()
                | Error reason -> failwith reason
            | Error reason -> failwith reason
    | LinkSpawn (_, from, before, r, _) ->
        setWaypointNext zone from before
        removeWaypoint zone r
    | LayerTransform (_, layerId, before, _) ->
        setLayerPlacement zone physics assets layerId before
    | LayerRename (_, layerId, before, _) ->
        renameLayer zone layerId before
    | LayerSettingsSet (place, layerId, before, after) ->
        let settings = settingsWithMergedPaint zone layerId after before before
        setLayerSettingsWith (EnvironmentLayer.diagnosticContext (ValueSome place)) zone physics assets layerId settings
    | LayerLinkSet (_, layerId, before, _) ->
        setLayerLink zone physics layerId before
    | PartMotionSet (_, layerId, part, before, _) ->
        setPartMotion zone layerId part before
    | SetLight (_, previous, _) ->
        zone.Light <- previous
    | SetSkydome (_, previous, _) ->
        zone.Skydome <- previous
    | SetWind (_, previous, _) ->
        zone.Wind <- previous
    | SetPlayer (_, previous, _) ->
        zone.Player <- previous
        ensurePlayerDynamic zone physics assets
    | Batch commands ->
        // Backwards, so the reversal of a mutation happens before the reversal of what it depended on.
        for cmd in List.rev commands do undo zone physics assets cmd
    | cmd when isStateLevel cmd ->
        invalidOp "Command.undo: a state-level step is on the gameplay state's history, not a zone edit"
    | _ -> invalidOp "Command.undo: an unclassified command"

// ── undo stack ──

type UndoStack =
    { Applied : Command list
      Redo : Command list }

module UndoStack =

    let create () : UndoStack =
        { Applied = []; Redo = [] }

    let push (t: UndoStack) (cmd: Command) : UndoStack =
        match t.Applied with
        | [] -> { Applied = [ cmd ]; Redo = [] }
        | prev :: rest ->

        // Coalesce consecutive transforms to the same entity into one step so a continuous gizmo drag / held
        // nudge undoes as a single action. `Place` is part of the key: an `EntityRef` index is per-zone, so two
        // places can hold the same index and must not merge (spec 077). Only a non-merge push clears the redo
        // stack (a merged step extends the same in-progress gesture).
        let merge (prev: Command) (newCmd: Command) : Command option =
            match prev, newCmd with
            | Transform (pa, a, before, _), Transform (pb, b, _, after) ->
                if a = b && pa = pb then
                    Some (Transform (pa, a, before, after))
                else None
            | _ -> None

        match merge prev cmd with
        | Some merged -> { t with Applied = merged :: rest }
        | None -> { Applied = cmd :: t.Applied; Redo = [] }

    /// Push a step that must stand on its own: unlike `push`, consecutive transforms never coalesce
    /// (used by the MCP editor server, where one tool call is one step on the history).
    let pushDistinct (t: UndoStack) (cmd: Command) : UndoStack =
        { Applied = cmd :: t.Applied; Redo = [] }
