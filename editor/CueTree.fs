module CueTree

// The one shared cue control (spec 047): a cue drawn as a recursive tree list — a row per container, its
// children indented beneath it — with what is executing read-only (except that any `Sequence` takes an addition,
// whose tail is ahead of the running op) and what is still to run editable.
//
// It names `Cue`, `CueView`, `Dialogue`, `Prime` and `ImGui` and nothing else: no `GameplayState`, no `EditorState`,
// no `Command`, no zone and no asset. That is what lets a trigger's cue (phase 10) and a scenario's cue (phase 11) draw it
// (`FR-006`), and it is why a zone name is typed into a field rather than chosen from a list.
//
// The readable half is pure — `rows`, `executing` and the path helpers — so what the author is told, and
// which nodes the control will let them change, are asserted headlessly (`FR-007`, `SC-004`). The drawing
// over it is thin, and needs a device. The whole thing is editor-only work: the panel that calls it draws
// only while editing, when the play chain is stopped, so nothing here is on the game loop's path.

open System
open System.Numerics
open Prime
open Cue
open CueView

// ── what the cue looks like ──


/// Whether this node is *executing* — an ancestor-or-self of a leaf that is in flight — which is when it is
/// read-only (`FR-011`): a node on the running path is not retuned, replaced or removed. (An *addition* is
/// still offered to a `Sequence` on it — see `drawEditor` — because a queue's tail is ahead of the running op.)
///
/// Read off the value rather than decided by the editor: `state/CueEngine.fs` gives a run state of its own to
/// two cases only (`WaitState`'s deadline, `FlyCameraState`'s resolved path), so a `Sequence`'s front is executing
/// when what it holds is, a `Parallel`'s sides are executing together, and everything else is either
/// structure or an op that has not begun. A suite can therefore assert the lock with no device.
let rec executing (cue: Cue) : bool =
    match cue with
    | WaitState _ | FlyCameraState _ | FadeOutState _ | FadeInState _ | AwaitState _ | ExpositWaitState _ | BlendState _ | MoveActorState _ | RotateActorState _ | MusicLevelState _ | MusicMasterState _ | CrossFadeMusicState _ | PartMotionState _ -> true
    | Sequence (current, rest) -> executing current || (FDeque.toSeq rest |> Seq.exists executing)
    | Parallel (left, right) -> executing left || executing right
    | Fork inner -> executing inner
    | Loop (_, body) -> executing body
    | If (_, thenCue, elseCue) -> executing thenCue || executing elseCue
    | Fin | Wait _ | FadeOut _ | FadeIn _ | Exposit _ | ExpositWith _ | ExpositWait _ | CloseExposition | Print _ | SetZone _ | RemoveZone _
    | AddActor _ | RemoveActor _ | Animate _ | CrossFadeAnimation _ | Morph _ | CrossFadeMorph _ | MoveActor _ | RotateActor _
    | EnablePlayer _ | DisablePlayer _ | EnableTrigger _ | DisableTrigger _
    | SetCamera _ | FlyCamera _ | AddAdvent _ | RemoveAdvent _ | Await _ | ForkScenario _
    | AddMusic _ | RemoveMusic _ | PlayMusic _ | StopMusic _ | PlayBed | StopBed
    | SetMusicLevel _ | SetMusicMaster _ | CrossFadeMusic _ | PlaySound _
    | OpenPart _ | ClosePart _ | SetPartOpenness _ -> false

/// The name a blend shows as: `from = to` is the single-slot op, otherwise the cross-fade, and `morph` picks the
/// morph family. One rule, so an op and its in-flight `BlendState` read the same.
let private blendOpName (morph: bool) (fromName: string) (toName: string) : string =
    if fromName = toName then (if morph then "Morph" else "Animate")
    else (if morph then "Cross fade morph" else "Cross fade animation")

/// A blend's row label: the op and the slot(s) it drives.
let private blendLabel (morph: bool) (fromName: string) (toName: string) : string =
    if fromName = toName then sprintf "%s: %s" (blendOpName morph fromName toName) fromName
    else sprintf "%s: %s -> %s" (blendOpName morph fromName toName) fromName toName

/// A named op's row: the op and its name (a milestone or a song), or the op alone when no name is set yet (an
/// unnamed op reads `Add` rather than a dangling `Add: `). The advent and music ops share this rule.
let private namedLabel (verb: string) (name: string) : string =
    if name = "" then verb else verb + ": " + name

/// What a row says. A leaf in flight is shown as the op it came from — a `WaitState` as its `Wait` — because
/// the view is what is left to run, never an internal state's name (`FR-004`).
let private label (cue: Cue) : string =
    match cue with
    | Fin -> "Fin"
    | Sequence _ -> "Sequence"
    | Parallel _ -> "Parallel"
    | Fork _ -> "Fork"
    | Loop (LoopCondition.Always, _) -> "Loop"
    | Loop (Times count, _) -> sprintf "Loop x%d" count
    | Loop (Until advent, _) -> namedLabel "Loop until" advent
    | Wait seconds -> sprintf "Wait %g" seconds
    | WaitState (seconds, _) -> sprintf "Wait %g" seconds
    | FadeOut duration | FadeOutState (_, duration, _) -> sprintf "Fade out %g" duration
    | FadeIn duration | FadeInState (_, duration, _) -> sprintf "Fade in %g" duration
    | Exposit (text, _) -> sprintf "Exposit: %s [%s]" text (Dialogue.summary Set.empty ValueNone)
    | ExpositWith (text, _, endings, timeout) -> sprintf "Exposit: %s [%s]" text (Dialogue.summary endings timeout)
    | ExpositWait (text, _, endings, timeout) | ExpositWaitState (text, _, endings, timeout) -> sprintf "Exposit (wait): %s [%s]" text (Dialogue.summary endings timeout)
    | CloseExposition -> "Close exposition"
    | SetZone place -> "Zone: " + place
    | RemoveZone place -> "Remove zone: " + place
    | ForkScenario scenario -> if scenario = "" then "Fork scenario" else "Fork scenario: " + scenario
    | AddActor (place, actor, asset, waypoint) ->
        sprintf "Add actor: %s/%s in %s @ %s" actor asset (place) waypoint
    | RemoveActor (place, actor) -> sprintf "Remove actor: %s in %s" actor (place)
    | Animate (place, _, clip, _, _) -> sprintf "%s in %s" (blendLabel false clip clip) (place)
    | CrossFadeAnimation (place, _, fromClip, toClip, _, _) -> sprintf "%s in %s" (blendLabel false fromClip toClip) (place)
    | Morph (place, _, morph, _, _) -> sprintf "%s in %s" (blendLabel true morph morph) (place)
    | CrossFadeMorph (place, _, fromMorph, toMorph, _, _) -> sprintf "%s in %s" (blendLabel true fromMorph toMorph) (place)
    | BlendState (_, place, _, morph, fromName, toName, _, _, _, _, _) -> sprintf "%s in %s" (blendLabel morph fromName toName) (place)
    | MoveActor (actor, _, _, _, _) | MoveActorState (actor, _, _, _, _, _, _, _, _, _, _, _) ->
        "Move actor: " + actor
    | RotateActor (actor, _, _) | RotateActorState (actor, _, _, _, _, _, _) ->
        "Rotate actor: " + actor
    | EnablePlayer (place, actor) -> sprintf "Enable player: %s in %s" actor (place)
    | DisablePlayer (place, actor) -> sprintf "Disable player: %s in %s" actor (place)
    | EnableTrigger (place, trigger) -> sprintf "Enable trigger: %s in %s" trigger (place)
    | DisableTrigger (place, trigger) -> sprintf "Disable trigger: %s in %s" trigger (place)
    | Print text -> "Print: " + text
    | SetCamera (place, waypoint) -> sprintf "Camera: %s in %s" waypoint (place)
    | FlyCamera (place, path, _) -> sprintf "Fly: %s in %s" path (place)
    | FlyCameraState (path, _, _, _, _) -> "Fly: " + path
    | AddAdvent advent -> namedLabel "Add" advent
    | RemoveAdvent advent -> namedLabel "Remove" advent
    | Await advent | AwaitState advent -> namedLabel "Await" advent
    | If (advent, _, _) -> namedLabel "If" advent
    | AddMusic song -> namedLabel "Add music" song
    | RemoveMusic song -> namedLabel "Remove music" song
    | PlayMusic song -> namedLabel "Play music" song
    | StopMusic song -> namedLabel "Stop music" song
    | PlayBed -> "Play bed"
    | StopBed -> "Stop bed"
    | SetMusicLevel (song, _, _) | MusicLevelState (song, _, _, _, _) -> namedLabel "Music level" song
    | SetMusicMaster _ | MusicMasterState _ -> "Music master"
    | CrossFadeMusic (fromSong, toSong, _) | CrossFadeMusicState (fromSong, toSong, _, _, _, _) -> sprintf "Cross fade music: %s -> %s" fromSong toSong
    | PlaySound sound -> namedLabel "Play sound" sound
    | OpenPart (_, layer, part, duration) -> sprintf "Open part %s/%s %g" layer part duration
    | ClosePart (_, layer, part, duration) -> sprintf "Close part %s/%s %g" layer part duration
    | SetPartOpenness (_, layer, part, openness, duration) -> sprintf "Set part openness %s/%s %g %g" layer part openness duration
    | PartMotionState (op, _, _) -> op

/// A `Sequence`'s children in index order: the op in flight first, then the queue behind it.
let private sequenceChildren (current: Cue) (rest: Cue FDeque) : Cue list =
    current :: (FDeque.toSeq rest |> List.ofSeq)

/// The children of a node, in the index order a path addresses them by. `[]` for a leaf or `Fin`.
let children (cue: Cue) : Cue list =
    match cue with
    | Sequence (current, rest) -> sequenceChildren current rest
    | Parallel (left, right) -> [ left; right ]
    | Fork inner -> [ inner ]
    | Loop (_, body) -> [ body ]
    | If (_, thenCue, elseCue) -> [ thenCue; elseCue ]
    | Fin | Wait _ | WaitState _ | FadeOut _ | FadeIn _ | FadeOutState _ | FadeInState _ | Exposit _ | ExpositWith _ | ExpositWait _ | ExpositWaitState _ | CloseExposition
    | SetZone _ | RemoveZone _ | AddActor _ | RemoveActor _ | SetCamera _
    | Animate _ | CrossFadeAnimation _ | Morph _ | CrossFadeMorph _ | BlendState _ | MoveActor _ | MoveActorState _
    | RotateActor _ | RotateActorState _ | EnablePlayer _ | DisablePlayer _ | EnableTrigger _ | DisableTrigger _
    | Print _
    | FlyCamera _ | FlyCameraState _ | AddAdvent _ | RemoveAdvent _ | Await _ | AwaitState _ | ForkScenario _
    | AddMusic _ | RemoveMusic _ | PlayMusic _ | StopMusic _ | PlayBed | StopBed
    | SetMusicLevel _ | SetMusicMaster _ | MusicLevelState _ | MusicMasterState _ | CrossFadeMusic _ | CrossFadeMusicState _ | PlaySound _
    | OpenPart _ | ClosePart _ | SetPartOpenness _ | PartMotionState _ -> []

/// Every row of the cue as the panel shows it, in display order: a row per container with its children
/// indented beneath it, the queue behind a running op in its own order, and `Fin` its own row. An `If`'s two
/// branches each get a label row (`then` / `else`) above them, so the author can tell them apart; the label
/// carries no node of its own. The one thing the author is *told*, so it is a function of the cue alone
/// (`FR-002`, `FR-007`).
///
/// List-based by design: an unchanged cue reuses the cached model (below), so the build runs only when the
/// cue value changes. Keeping it one function is also what stops the drawing and the assertion from drifting
/// apart.
let rows (cue: Cue) : Row list =
    let nodeRow (path: int list) (depth: int) (node: Cue) : Row =
        { Path = path; Depth = depth; Label = label node; Locked = executing node; Branch = "" }
    let branchRow (path: int list) (depth: int) (name: string) : Row =
        { Path = path; Depth = depth; Label = name; Locked = false; Branch = name }
    let rec walk (path: int list) (depth: int) (node: Cue) : Row list =
        match node with
        // An `If`'s branches are told apart by a label row above each: the label one step deeper than the `If`,
        // the branch it names one deeper again, so the label reads as heading the branch.
        | If (_, thenCue, elseCue) ->
            let thenPath = path @ [ 0 ]
            let elsePath = path @ [ 1 ]
            [ nodeRow path depth node ]
            @ [ branchRow thenPath (depth + 1) "then" ]
            @ walk thenPath (depth + 2) thenCue
            @ [ branchRow elsePath (depth + 1) "else" ]
            @ walk elsePath (depth + 2) elseCue
        | _ ->
            nodeRow path depth node
            :: (children node |> List.mapi (fun i child -> walk (path @ [ i ]) (depth + 1) child) |> List.concat)
    walk [] 0 cue

/// The ImGui id of a row: the caller's prefix and the node's path, so two cues drawn in one window cannot
/// collide and the same node keeps its id from frame to frame (`FR-006`). Pure, so the one property of the
/// sharing that would otherwise only be inspectable is asserted headlessly too.
let rowId (idPrefix: string) (path: int list) : string =
    idPrefix + "/" + String.concat "." (List.map string path)


let private rowsFor (cache: Cache) (idPrefix: string) (cue: Cue) : Row list =
    match cache.TryGetValue idPrefix with
    | true, (cached, cachedRows) when cached = cue -> cachedRows
    | _ ->
        let built = rows cue
        cache.[idPrefix] <- cue, built
        built

// ── where a node is, and how it is written back ──

/// The node a path names, or `None` when it names nothing — a stale selection, or a bug. The harmless
/// question: everything that *writes* through a path raises instead (`Principle II`).
let rec tryAt (path: int list) (cue: Cue) : Cue option =
    match path with
    | [] -> Some cue
    | index :: rest ->
        match List.tryItem index (children cue) with
        | Some child -> tryAt rest child
        | None -> None

/// A node rebuilt around a new child list, in its own constructor. The one place a child list becomes a node,
/// so replacing a child and removing one cannot disagree about what a shape means.
///
/// A child list that no longer fills the constructor is not an error: a `Sequence` with nothing left is
/// `Fin`, a `Parallel` or `Fork` with one child left collapses to it — which is the engine's own rule (`a
/// side that is Fin drops out`, `state/CueEngine.fs`), so removing a branch behaves like the run does.
let private withChildren (cue: Cue) (items: Cue list) : Cue =
    match cue, items with
    | Sequence _, current :: rest' -> Sequence(current, FDeque.ofList rest')
    | Sequence _, [] -> Fin
    | Parallel _, [ only ] -> only
    | Parallel _, [ left; right ] -> Parallel(left, right)
    | Parallel _, [] -> Fin
    | Fork _, [ inner ] -> Fork inner
    | Fork _, [] -> Fin
    // A loop keeps its condition when its body is removed, unlike the other containers which collapse to
    // `Fin`; the body becomes `Fin` and the author changes its kind to a sequence to add steps again.
    | Loop (condition, _), [ body ] -> Loop(condition, body)
    | Loop (condition, _), [] -> Loop(condition, Fin)
    // A conditional rebuilds with the engine's own branch rule: two children are `then`/`else` as they
    // stand; a single child left takes the `then` slot and the `else` collapses to `Fin` (spec 080, US3).
    | If (advent, _, _), [ thenCue; elseCue ] -> If(advent, thenCue, elseCue)
    | If (advent, _, _), [ only ] -> If(advent, only, Fin)
    | If _, [] -> Fin
    | _ -> invalidOp (sprintf "CueTree: cannot rebuild %s around %d children" (label cue) (List.length items))

/// The cue with the node at `path` replaced by `replacement`, rebuilding only the spine from the root to it.
/// Raises when the path names no node: a write to a node that is not there is a bug, not a state
/// (`Principle II`).
let withAt (path: int list) (replacement: Cue) (cue: Cue) : Cue =
    let rec go (path: int list) (node: Cue) : Cue =
        match path with
        | [] -> replacement
        | index :: rest ->
            let items = children node
            if index < 0 || index >= List.length items then invalidOp (sprintf "CueTree: no node at %A" path)
            withChildren node (List.mapi (fun i child -> if i = index then go rest child else child) items)
    go path cue

/// The cue with the node at `path` removed. The root has no parent to remove it from: raises.
let withoutAt (path: int list) (cue: Cue) : Cue =
    let rec go (path: int list) (node: Cue) : Cue =
        match path with
        | [] -> invalidOp "CueTree: the root cannot be removed"
        | [ index ] ->
            let items = children node
            if index < 0 || index >= List.length items then invalidOp (sprintf "CueTree: no node at %A" path)
            let kept = items |> List.indexed |> List.choose (fun (i, child) -> if i = index then None else Some child)
            withChildren node kept
        | index :: rest ->
            let items = children node
            if index < 0 || index >= List.length items then invalidOp (sprintf "CueTree: no node at %A" path)
            withChildren node (List.mapi (fun i child -> if i = index then go rest child else child) items)
    go path cue

/// The node at `path` with `child` appended to its queue, and the path of the child just added — so an "Add
/// Child" can hand the panel a selection that follows the new node rather than being cleared, and the two
/// cannot disagree. Raises when `path` names no `Sequence`: the control is drawn only on one.
let withAppendedChild (path: int list) (child: Cue) (cue: Cue) : Cue * int list =
    match tryAt path cue with
    | Some (Sequence (current, rest)) ->
        let queue = (FDeque.toSeq rest |> List.ofSeq) @ [ child ]
        Sequence(current, FDeque.ofList queue), path @ [ List.length (sequenceChildren current rest) ]
    | Some _ -> invalidOp (sprintf "CueTree: %A is not a Sequence, so it takes no children" path)
    | None -> invalidOp (sprintf "CueTree: no node at %A" path)

// ── what a node's editor offers ──

/// Whether the editor offers an addition at `path`. An addition lands on a `Sequence`'s queue, and a queue's
/// tail is ahead of whatever is running — so this is true even for a sequence that is *executing*, which is
/// the one operation the running path does not refuse (`FR-011`). The pure half of that rule, so the suite
/// asserts it with no device.
let canAppend (path: int list) (cue: Cue) : bool =
    match tryAt path cue with
    | Some (Sequence _) -> true
    | _ -> false

/// The kinds a node can be turned into, grouped into categories for the dropdown, in the order it lists
/// them. A separator divides each group; the group names label the grouping (they are not drawn).
let private kinds : (string * string list) array = [|
    "Structure", [ "Fin"; "Sequence"; "Parallel"; "Fork"; "Loop" ]
    "Timing",    [ "Wait"; "Fade out"; "Fade in" ]
    "Dialogue",  [ "Exposit"; "Exposit (wait)"; "Close exposition" ]
    "Zones",     [ "Set zone"; "Remove zone" ]
    "Actors",    [ "Add actor"; "Remove actor"; "Move actor"; "Rotate actor"; "Enable player"; "Disable player" ]
    "Animation", [ "Animate"; "Cross fade animation"; "Morph"; "Cross fade morph" ]
    "Camera",   [ "Set camera"; "Fly camera" ]
    "Advent",    [ "Add advent"; "Remove advent"; "Await"; "If" ]
    "Triggers",  [ "Enable trigger"; "Disable trigger" ]
    "Music",     [ "Add music"; "Remove music"; "Play music"; "Stop music"; "Play bed"; "Stop bed"; "Music level"; "Music master"; "Cross fade music" ]
    "Sound",     [ "Play sound" ]
    "Parts",     [ "Open part"; "Close part"; "Set part openness" ]
    "Scenarios", [ "Fork scenario" ]
    "Debug",     [ "Print" ]
|]

/// What the dropdown shows for a node: its authored kind. The in-flight `…State` cases show as the op they
/// came from, so re-choosing a kind never shows a name the author did not write.
let kindName (cue: Cue) : string =
    match cue with
    | Fin -> "Fin"
    | Sequence _ -> "Sequence"
    | Parallel _ -> "Parallel"
    | Fork _ -> "Fork"
    | Loop _ -> "Loop"
    | Wait _ | WaitState _ -> "Wait"
    | FadeOut _ | FadeOutState _ -> "Fade out"
    | FadeIn _ | FadeInState _ -> "Fade in"
    | Exposit _ | ExpositWith _ -> "Exposit"
    | ExpositWait _ | ExpositWaitState _ -> "Exposit (wait)"
    | CloseExposition -> "Close exposition"
    | Print _ -> "Print"
    | SetZone _ -> "Set zone"
    | RemoveZone _ -> "Remove zone"
    | AddActor _ -> "Add actor"
    | RemoveActor _ -> "Remove actor"
    | Animate (_, _, clip, _, _) -> blendOpName false clip clip
    | CrossFadeAnimation (_, _, fromClip, toClip, _, _) -> blendOpName false fromClip toClip
    | Morph (_, _, morph, _, _) -> blendOpName true morph morph
    | CrossFadeMorph (_, _, fromMorph, toMorph, _, _) -> blendOpName true fromMorph toMorph
    | BlendState (_, _, _, morph, fromName, toName, _, _, _, _, _) -> blendOpName morph fromName toName
    | MoveActor _ | MoveActorState _ -> "Move actor"
    | RotateActor _ | RotateActorState _ -> "Rotate actor"
    | EnablePlayer _ -> "Enable player"
    | DisablePlayer _ -> "Disable player"
    | EnableTrigger _ -> "Enable trigger"
    | DisableTrigger _ -> "Disable trigger"
    | SetCamera _ -> "Set camera"
    | FlyCamera _ | FlyCameraState _ -> "Fly camera"
    | AddAdvent _ -> "Add advent"
    | RemoveAdvent _ -> "Remove advent"
    | Await _ | AwaitState _ -> "Await"
    | If _ -> "If"
    | ForkScenario _ -> "Fork scenario"
    | AddMusic _ -> "Add music"
    | RemoveMusic _ -> "Remove music"
    | PlayMusic _ -> "Play music"
    | StopMusic _ -> "Stop music"
    | PlayBed -> "Play bed"
    | StopBed -> "Stop bed"
    | SetMusicLevel _ | MusicLevelState _ -> "Music level"
    | SetMusicMaster _ | MusicMasterState _ -> "Music master"
    | CrossFadeMusic _ | CrossFadeMusicState _ -> "Cross fade music"
    | PlaySound _ -> "Play sound"
    | OpenPart _ -> "Open part"
    | ClosePart _ -> "Close part"
    | SetPartOpenness _ -> "Set part openness"
    | PartMotionState (op, _, _) -> op

/// What choosing a kind replaces the node with. Every op is reachable without an editor per op.
///
/// A `Sequence` defaults deliberately to something rather than nothing: a `Fin` front and an empty queue
/// (the walk pulls the queue's front into the front in the same step, so the author can add to it and it).
/// A `Set zone` defaults to the given zone name; an `Exposit` defaults to an empty line and a plain dialogue kind.
let defaultOfKind (place: string) (kind: string) : Cue =
    match kind with
    | "Fin" -> Fin
    | "Sequence" -> Sequence(Fin, FDeque.ofList [])
    | "Parallel" -> Parallel(Fin, Fin)
    | "Fork" -> Fork Fin
    | "Loop" -> Loop(LoopCondition.Always, Sequence(Fin, FDeque.ofList []))
    | "Wait" -> Wait 1.0
    | "Fade out" -> FadeOut 1.0
    | "Fade in" -> FadeIn 1.0
    | "Exposit" -> Exposit("", Dialogue.Kind.Dialogue)
    | "Exposit (wait)" -> ExpositWait("", Dialogue.Kind.Dialogue, Set.singleton Dialogue.ByPlayer, ValueNone)
    | "Close exposition" -> CloseExposition
    | "Print" -> Print ""
    | "Set zone" -> SetZone place
    | "Remove zone" -> RemoveZone place
    | "Add actor" -> AddActor(place, "", "", "")
    | "Remove actor" -> RemoveActor(place, "")
    | "Move actor" -> MoveActor("", "", 3.5, "Jog", "Idle")
    | "Rotate actor" -> RotateActor("", "", 1.0)
    | "Enable player" -> EnablePlayer(place, "")
    | "Disable player" -> DisablePlayer(place, "")
    | "Enable trigger" -> EnableTrigger(place, "")
    | "Disable trigger" -> DisableTrigger(place, "")
    | "Animate" -> Animate(place, "", "Idle", 1.0f, 1.0)
    | "Cross fade animation" -> CrossFadeAnimation(place, "", "Idle", "Jog", 1.0f, 1.0)
    | "Morph" -> Morph(place, "", "", 1.0f, 1.0)
    | "Cross fade morph" -> CrossFadeMorph(place, "", "", "", 1.0f, 1.0)
    | "Set camera" -> SetCamera(place, "")
    | "Add advent" -> AddAdvent ""
    | "Remove advent" -> RemoveAdvent ""
    | "Await" -> Await ""
    | "If" -> If("", Fin, Fin)
    | "Fork scenario" -> ForkScenario ""
    | "Add music" -> AddMusic ""
    | "Remove music" -> RemoveMusic ""
    | "Play music" -> PlayMusic ""
    | "Stop music" -> StopMusic ""
    | "Play bed" -> PlayBed
    | "Stop bed" -> StopBed
    | "Music level" -> SetMusicLevel("", 1.0f, 1.0)
    | "Music master" -> SetMusicMaster(1.0f, 1.0)
    | "Cross fade music" -> CrossFadeMusic("", "", 1.0)
    | "Play sound" -> PlaySound ""
    | "Open part" -> OpenPart(place, "", "", 1.0)
    | "Close part" -> ClosePart(place, "", "", 1.0)
    | "Set part openness" -> SetPartOpenness(place, "", "", 0.5, 1.0)
    | _ -> FlyCamera(place, "", 1.0)

/// The node's editable text, or `ValueNone` when it has none. The field that edits it belongs to the caller
/// (the buffer is a widget's scaffolding, not the cue's), so the control names no editor state and says only
/// which nodes carry text and how to write it back. A `SetZone` carries a *place* now, chosen from the
/// closed set (`drawEditor`), not text.
///
/// The text-bearing kinds are never executing — only the two in-flight leaves are, and neither carries text —
/// so a caller drawing this field needs no lock check of its own.
let textOf (cue: Cue) : string voption =
    match cue with
    | Exposit (text, _) | ExpositWith (text, _, _, _) | ExpositWait (text, _, _, _) -> ValueSome text
    | Print text -> ValueSome text
    | AddActor (_, actor, _, _) -> ValueSome actor
    | Animate (_, _, clip, _, _) -> ValueSome clip
    | CrossFadeAnimation (_, _, fromClip, _, _, _) -> ValueSome fromClip
    | Morph (_, _, morph, _, _) -> ValueSome morph
    | CrossFadeMorph (_, _, fromMorph, _, _, _) -> ValueSome fromMorph
    | MoveActor (_, _, _, movingClip, _) -> ValueSome movingClip
    | SetCamera (_, waypoint) -> ValueSome waypoint
    | FlyCamera (_, path, _) -> ValueSome path
    | _ -> ValueNone

/// The node's **second** editable text field, or `ValueNone` when it has none. Only the ops that carry two
/// strings do: a cross-fade's target clip/morph, a move's idle clip (the first field is its moving clip), and
/// `AddActor`'s waypoint (its first field is the actor's name).
let textOf2 (cue: Cue) : string voption =
    match cue with
    | CrossFadeAnimation (_, _, _, toClip, _, _) -> ValueSome toClip
    | CrossFadeMorph (_, _, _, toMorph, _, _) -> ValueSome toMorph
    | MoveActor (_, _, _, _, idleClip) -> ValueSome idleClip
    | AddActor (_, _, _, waypoint) -> ValueSome waypoint
    | _ -> ValueNone

/// The node with its text replaced — the write the caller's field commits.
let withText (cue: Cue) (text: string) : Cue =
    match cue with
    | Exposit (_, kind) -> Exposit(text, kind)
    | ExpositWith (_, kind, endings, timeout) -> ExpositWith(text, kind, endings, timeout)
    | ExpositWait (_, kind, endings, timeout) -> ExpositWait(text, kind, endings, timeout)
    | Print _ -> Print text
    | AddActor (place, _, asset, waypoint) -> AddActor(place, text, asset, waypoint)
    | Animate (place, actor, _, weight, duration) -> Animate(place, actor, text, weight, duration)
    | CrossFadeAnimation (place, actor, _, toClip, weight, duration) -> CrossFadeAnimation(place, actor, text, toClip, weight, duration)
    | Morph (place, actor, _, weight, duration) -> Morph(place, actor, text, weight, duration)
    | CrossFadeMorph (place, actor, _, toMorph, weight, duration) -> CrossFadeMorph(place, actor, text, toMorph, weight, duration)
    | MoveActor (actor, path, speed, _, idleClip) -> MoveActor(actor, path, speed, text, idleClip)
    | SetCamera (place, _) -> SetCamera(place, text)
    | FlyCamera (place, _, speed) -> FlyCamera(place, text, speed)
    | _ -> invalidOp (sprintf "CueTree: a %s carries no text" (label cue))

/// The node with its second text field replaced — the write the caller's second field commits.
let withText2 (cue: Cue) (text: string) : Cue =
    match cue with
    | CrossFadeAnimation (place, actor, fromClip, _, weight, duration) -> CrossFadeAnimation(place, actor, fromClip, text, weight, duration)
    | CrossFadeMorph (place, actor, fromMorph, _, weight, duration) -> CrossFadeMorph(place, actor, fromMorph, text, weight, duration)
    | MoveActor (actor, path, speed, movingClip, _) -> MoveActor(actor, path, speed, movingClip, text)
    | AddActor (place, actor, asset, _) -> AddActor(place, actor, asset, text)
    | _ -> invalidOp (sprintf "CueTree: a %s carries no second text" (label cue))

/// The node with its waypoint (or path) replaced — the write the waypoint chooser commits: a camera op's
/// waypoint, the set op's waypoint, the move op's path, or the rotate op's waypoint.
let withWaypoint (name: string) (cue: Cue) : Cue =
    match cue with
    | SetCamera (place, _) -> SetCamera(place, name)
    | FlyCamera (place, _, speed) -> FlyCamera(place, name, speed)
    | AddActor (place, actor, asset, _) -> AddActor(place, actor, asset, name)
    | MoveActor (actor, _, speed, movingClip, idleClip) -> MoveActor(actor, name, speed, movingClip, idleClip)
    | RotateActor (actor, _, duration) -> RotateActor(actor, name, duration)
    | _ -> invalidOp (sprintf "CueTree: a %s carries no waypoint" (label cue))

/// The node with its trigger name replaced — the write the trigger chooser commits. Only the trigger toggles
/// carry one.
let withTrigger (name: string) (cue: Cue) : Cue =
    match cue with
    | EnableTrigger (place, _) -> EnableTrigger(place, name)
    | DisableTrigger (place, _) -> DisableTrigger(place, name)
    | _ -> invalidOp (sprintf "CueTree: a %s carries no trigger" (label cue))

/// The node with its presentation replaced — the write the choosers commit. Only an exposit carries one, and a
/// caller that reaches for it on anything else is a bug (`Principle II`), as `withText` is.
let withExpositKind (kind: Dialogue.Kind) (cue: Cue) : Cue =
    match cue with
    | Exposit (text, _) -> Exposit(text, kind)
    | ExpositWith (text, _, endings, timeout) -> ExpositWith(text, kind, endings, timeout)
    | ExpositWait (text, _, endings, timeout) -> ExpositWait(text, kind, endings, timeout)
    | _ -> invalidOp (sprintf "CueTree: a %s carries no presentation" (label cue))

/// The node with its ending set and timeout replaced — the write the ending control commits. The
/// editor normalises the empty set with `ValueNone` back to the two-argument `Exposit`.
let withEndings (endings: Set<Dialogue.Ending>) (timeout: float voption) (cue: Cue) : Cue =
    let plain =
        Set.isEmpty endings &&
        (match timeout with
         | ValueNone -> true
         | ValueSome _ -> false)
    match cue with
    | Exposit (text, kind) ->
        if plain then Exposit(text, kind) else ExpositWith(text, kind, endings, timeout)
    | ExpositWith (text, kind, _, _) ->
        if plain then Exposit(text, kind) else ExpositWith(text, kind, endings, timeout)
    | ExpositWait (text, kind, _, _) -> ExpositWait(text, kind, endings, timeout)
    | _ -> invalidOp (sprintf "CueTree: a %s carries no ending" (label cue))

/// The node with its milestone replaced — the write the chooser commits. Only the advent ops carry one.
let private withAdvent (advent: string) (cue: Cue) : Cue =
    match cue with
    | AddAdvent _ -> AddAdvent advent
    | RemoveAdvent _ -> RemoveAdvent advent
    | Await _ -> Await advent
    | AwaitState _ -> AwaitState advent
    | If (_, thenCue, elseCue) -> If(advent, thenCue, elseCue)
    | _ -> invalidOp (sprintf "CueTree: a %s carries no milestone" (label cue))

/// The node with its loop condition replaced — the write the condition/count/milestone controls commit. Only
/// a `Loop` carries one.
let private withLoopCondition (condition: LoopCondition) (cue: Cue) : Cue =
    match cue with
    | Loop (_, body) -> Loop(condition, body)
    | _ -> invalidOp (sprintf "CueTree: a %s carries no loop condition" (label cue))

/// The node with its place replaced — the write the place chooser commits. Every entity op carries one now
/// (specs 061, 062, 075).
let withPlace (place: string) (cue: Cue) : Cue =
    match cue with
    | SetZone _ -> SetZone place
    | RemoveZone _ -> RemoveZone place
    | AddActor (_, actor, asset, waypoint) -> AddActor(place, actor, asset, waypoint)
    | RemoveActor (_, actor) -> RemoveActor(place, actor)
    | Animate (_, actor, clip, weight, duration) -> Animate(place, actor, clip, weight, duration)
    | CrossFadeAnimation (_, actor, fromClip, toClip, weight, duration) -> CrossFadeAnimation(place, actor, fromClip, toClip, weight, duration)
    | Morph (_, actor, morph, weight, duration) -> Morph(place, actor, morph, weight, duration)
    | CrossFadeMorph (_, actor, fromMorph, toMorph, weight, duration) -> CrossFadeMorph(place, actor, fromMorph, toMorph, weight, duration)
    | EnablePlayer (_, actor) -> EnablePlayer(place, actor)
    | DisablePlayer (_, actor) -> DisablePlayer(place, actor)
    | EnableTrigger (_, trigger) -> EnableTrigger(place, trigger)
    | DisableTrigger (_, trigger) -> DisableTrigger(place, trigger)
    | SetCamera (_, waypoint) -> SetCamera(place, waypoint)
    | FlyCamera (_, path, speed) -> FlyCamera(place, path, speed)
    | OpenPart (_, layer, part, duration) -> OpenPart(place, layer, part, duration)
    | ClosePart (_, layer, part, duration) -> ClosePart(place, layer, part, duration)
    | SetPartOpenness (_, layer, part, openness, duration) -> SetPartOpenness(place, layer, part, openness, duration)
    | PartMotionState (op, _, token) -> PartMotionState(op, place, token)
    | _ -> invalidOp (sprintf "CueTree: a %s carries no place" (label cue))

/// The node with its layer name replaced — the write the part-motion layer chooser commits.
let withLayer (layer: string) (cue: Cue) : Cue =
    match cue with
    | OpenPart (place, _, part, duration) -> OpenPart(place, layer, part, duration)
    | ClosePart (place, _, part, duration) -> ClosePart(place, layer, part, duration)
    | SetPartOpenness (place, _, part, openness, duration) -> SetPartOpenness(place, layer, part, openness, duration)
    | _ -> invalidOp (sprintf "CueTree: a %s carries no layer" (label cue))

/// The node with its part name replaced — the write the part-motion part chooser commits.
let withPart (part: string) (cue: Cue) : Cue =
    match cue with
    | OpenPart (place, layer, _, duration) -> OpenPart(place, layer, part, duration)
    | ClosePart (place, layer, _, duration) -> ClosePart(place, layer, part, duration)
    | SetPartOpenness (place, layer, _, openness, duration) -> SetPartOpenness(place, layer, part, openness, duration)
    | _ -> invalidOp (sprintf "CueTree: a %s carries no part" (label cue))

/// The node with its scenario replaced — the write the scenario chooser commits. Only `ForkScenario` carries one.
let withScenario (scenario: string) (cue: Cue) : Cue =
    match cue with
    | ForkScenario _ -> ForkScenario scenario
    | _ -> invalidOp (sprintf "CueTree: a %s carries no scenario" (label cue))

/// The node with its actor replaced — the write the actor chooser commits. Every actor op carries one.
let withActor (actor: string) (cue: Cue) : Cue =
    match cue with
    | AddActor (place, _, asset, waypoint) -> AddActor(place, actor, asset, waypoint)
    | RemoveActor (place, _) -> RemoveActor(place, actor)
    | Animate (place, _, clip, weight, duration) -> Animate(place, actor, clip, weight, duration)
    | CrossFadeAnimation (place, _, fromClip, toClip, weight, duration) -> CrossFadeAnimation(place, actor, fromClip, toClip, weight, duration)
    | Morph (place, _, morph, weight, duration) -> Morph(place, actor, morph, weight, duration)
    | CrossFadeMorph (place, _, fromMorph, toMorph, weight, duration) -> CrossFadeMorph(place, actor, fromMorph, toMorph, weight, duration)
    | MoveActor (_, path, speed, movingClip, idleClip) -> MoveActor(actor, path, speed, movingClip, idleClip)
    | RotateActor (_, waypoint, duration) -> RotateActor(actor, waypoint, duration)
    | EnablePlayer (place, _) -> EnablePlayer(place, actor)
    | DisablePlayer (place, _) -> DisablePlayer(place, actor)
    | _ -> invalidOp (sprintf "CueTree: a %s carries no actor" (label cue))

/// The node with its asset replaced — the write the asset chooser commits. Only `AddActor` carries one.
let withAsset (asset: string) (cue: Cue) : Cue =
    match cue with
    | AddActor (place, actor, _, waypoint) -> AddActor(place, actor, asset, waypoint)
    | _ -> invalidOp (sprintf "CueTree: a %s carries no asset" (label cue))

/// The node with its one name replaced — the write a name chooser commits (a music op's song, or a sound op's
/// sound). Every single-name op carries one.
let withSong (name: string) (cue: Cue) : Cue =
    match cue with
    | AddMusic _ -> AddMusic name
    | RemoveMusic _ -> RemoveMusic name
    | PlayMusic _ -> PlayMusic name
    | StopMusic _ -> StopMusic name
    | SetMusicLevel (_, level, duration) -> SetMusicLevel(name, level, duration)
    | CrossFadeMusic (_, toSong, duration) -> CrossFadeMusic(name, toSong, duration)
    | PlaySound _ -> PlaySound name
    | _ -> invalidOp (sprintf "CueTree: a %s carries no name" (label cue))

/// The node with its **second** song replaced — the write a cross-fade's incoming-song chooser commits.
let withSong2 (song: string) (cue: Cue) : Cue =
    match cue with
    | CrossFadeMusic (fromSong, _, duration) -> CrossFadeMusic(fromSong, song, duration)
    | _ -> invalidOp (sprintf "CueTree: a %s carries no second song" (label cue))

/// The place a node's op names, or `ValueNone` when it names none — every entity op names its zone now
/// (spec 075); the physics-driven motion ops and the `…State` forms do not.
let placeOf (cue: Cue) : string voption =
    match cue with
    | SetZone p | RemoveZone p -> ValueSome p
    | AddActor (p, _, _, _) | RemoveActor (p, _) -> ValueSome p
    | Animate (p, _, _, _, _) | CrossFadeAnimation (p, _, _, _, _, _) | Morph (p, _, _, _, _) | CrossFadeMorph (p, _, _, _, _, _) -> ValueSome p
    | EnablePlayer (p, _) | DisablePlayer (p, _) -> ValueSome p
    | EnableTrigger (p, _) | DisableTrigger (p, _) -> ValueSome p
    | SetCamera (p, _) | FlyCamera (p, _, _) -> ValueSome p
    | OpenPart (p, _, _, _) | ClosePart (p, _, _, _) | SetPartOpenness (p, _, _, _, _) -> ValueSome p
    | PartMotionState (_, p, _) -> ValueSome p
    | _ -> ValueNone

// ── the drawing ──


/// Draw the cue as selectable rows, indented by depth, and return the path of the row clicked this frame, if
/// any. The rows go straight into the window, which scrolls, so a cue of any size is scrolled rather than
/// truncated (`FR-009`) — no `beginChild` and no cap.
///
/// A locked row is drawn like any other, and stays selectable: `FR-011` withholds the *editor*, not the
/// reading, so the author can still open a running op and see what it is. An `If`'s branch label row is drawn
/// as plain text above its branch: it is shown (so the author reads which branch is which) but not selectable,
/// because no node is behind it.
let drawTree (cache: Cache) (idPrefix: string) (selection: int list option) (focusPath: int list option) (cue: Cue) : int list option =
    let mutable clicked = None
    for row in rowsFor cache idPrefix cue do
        // Spaces indent the label because the binding has no `indent`.
        let indent = String.replicate (row.Depth * 2) " "
        if row.Branch <> "" then
            do ImGui.textUnformatted (indent + row.Branch)
        else
            // A structural edit re-focuses the newly selected node's row, so Tab resumes from it rather than
            // restarting at the top of the panel (the caller asks for this the frame after an Add Child / Remove).
            if focusPath = Some row.Path then do ImGui.setKeyboardFocusHere(0)
            // `##` separates what is shown from the widget's id, which is what keeps two co-visible cues apart
            // (the reference's own row idiom).
            let text = indent + row.Label + "##" + rowId idPrefix row.Path
            if ImGui.selectable text (selection = Some row.Path) then clicked <- Some row.Path
    clicked

/// One draggable number, committing when the gesture ends **and** the value actually moved — one gesture, one
/// undo step, and a click into the field and out again is not a step at all (research D4). The live value is
/// retained in `cache` while the control is active so ImGui's drag accumulation is not reset from the committed
/// cue every frame; it is dropped on release so the next frame re-seeds from the authored value.
let private dragFloatCached (cache: CueView.NumberCache) (idBase: string) (label: string) (value: float32) (speed: float32) (minimum: float32) (maximum: float32) (format: string) : float32 option =
    let key = label + "##" + idBase
    let mutable edited =
        match cache.TryGetValue key with
        | true, live -> live
        | false, _ -> value
    do ImGui.dragFloat(key, &edited, speed, minimum, maximum, format, 0) |> ignore
    // Ctrl+click allows manual entry; clamp it to the control's range before display and commit
    // (e.g. SetPartOpenness stays within 0..1, matching the runtime's clamp).
    let edited = max minimum (min maximum edited)
    let active = ImGui.isItemActive()
    let committed = ImGui.isItemDeactivatedAfterEdit()
    if active then cache.[key] <- edited else cache.Remove key |> ignore
    if committed && edited <> value then Some edited else None

let private dragNumberCached (cache: CueView.NumberCache) (idBase: string) (label: string) (value: float32) (onCommit: float32 -> unit) : unit =
    match dragFloatCached cache idBase label value 0.05f -10000.0f 10000.0f "%.2f" with
    | Some edited -> onCommit edited
    | None -> ()

/// One draggable whole number, committing when the gesture ends and the value actually moved — the integer
/// counterpart of `dragNumber`. The loop count is bounded to the spec's 0..1,000,000 range.
let private dragNumberBoundedCached (cache: CueView.NumberCache) (idBase: string) (label: string) (value: float32) (minimum: float32) (maximum: float32) (onCommit: float32 -> unit) : unit =
    match dragFloatCached cache idBase label value 0.05f minimum maximum "%.2f" with
    | Some edited -> onCommit edited
    | None -> ()

let private dragIntValueCached (cache: CueView.NumberCache) (idBase: string) (label: string) (value: int) (onCommit: int -> unit) : unit =
    let key = label + "##" + idBase
    let mutable edited =
        match cache.TryGetValue key with
        | true, live -> int live
        | false, _ -> value
    do ImGui.dragInt(key, &edited, 0.1f, 0, 1_000_000, "%d", 0) |> ignore
    let edited = max 0 (min 1_000_000 edited)
    let active = ImGui.isItemActive()
    let committed = ImGui.isItemDeactivatedAfterEdit()
    if active then cache.[key] <- float32 edited else cache.Remove key |> ignore
    if committed && edited <> value then onCommit edited

/// The shared ending control: the player and timeout conditions plus the timeout seconds. Returns
/// the next set and timeout; the caller commits or assigns. A cue can always close or replace a line,
/// so that capability is stated unconditionally rather than offered as a toggle.
let endingControls (idSuffix: string) (endings: Set<Dialogue.Ending>) (timeout: float voption) : Set<Dialogue.Ending> * float voption =
    let mutable nextEndings = endings
    let mutable nextTimeout =
        if Dialogue.timed endings then
            match timeout with
            | ValueSome _ -> timeout
            | ValueNone -> ValueSome 3.0
        else ValueNone

    let mutable player = Dialogue.playerCloses endings
    if ImGui.checkbox("Player can close##" + idSuffix, &player) then
        nextEndings <- Dialogue.withPlayer player nextEndings

    let mutable timed = Dialogue.timed endings
    if ImGui.checkbox("Closes after##" + idSuffix, &timed) then
        nextEndings <- Dialogue.withTimeout timed nextEndings
        nextTimeout <- if timed then ValueSome 3.0 else ValueNone

    if Dialogue.timed nextEndings then
        let current =
            match nextTimeout with
            | ValueSome seconds -> seconds
            | ValueNone -> 3.0
        let mutable edited = float32 current
        do ImGui.dragFloat("Seconds##" + idSuffix, &edited, 0.05f, 0.0f, 10000.0f, "%.2f", 0) |> ignore
        if ImGui.isItemDeactivatedAfterEdit() && float edited <> current then
            nextTimeout <- ValueSome(float edited)

    do ImGui.text("A cue can always close or replace this line.")
    nextEndings, nextTimeout

/// Whether `name` is offered for `filter`: a case-insensitive substring match. An empty filter offers every
/// name, which is what an unfiltered dropdown shows. Pure, so it is asserted headlessly (spec 068).
let matches (filter: string) (name: string) : bool =
    filter = "" || name.Contains(filter, StringComparison.OrdinalIgnoreCase)

/// A combo with a filter field (spec 068): type to narrow `items` by the name `nameOf` gives (case-insensitive
/// substring); Enter takes the top match and closes the dropdown; a click picks as today. `buffer` belongs to the
/// caller and is cleared when the dropdown appears, so a newly opened combo starts unfiltered.
let filteredCombo (buffer: byte[]) (label: string) (preview: string) (items: 'a list) (nameOf: 'a -> string) (current: 'a) (onPick: 'a -> unit) : unit =
    if ImGui.beginCombo(label, preview, 0) then
        if ImGui.isWindowAppearing() then
            do Array.Clear(buffer, 0, buffer.Length)
            do ImGui.setKeyboardFocusHere(0)
        let submitted = ImGui.inputText("##filter" + label, buffer, unativeint buffer.Length, ImGui.enterReturnsTrue, IntPtr.Zero, IntPtr.Zero)
        let query = ImGui.bufferText buffer
        let visible = items |> List.filter (fun item -> matches query (nameOf item))
        for item in visible do
            let name = nameOf item
            if ImGui.selectable (name + "##" + label + name) (item = current) && item <> current then
                do onPick item
        match visible with
        | top :: _ when submitted ->
            do onPick top
            do ImGui.closeCurrentPopup()
        | _ -> ()
        do ImGui.endCombo()

/// A `filteredCombo` over string names that also commits a **typed** name: Enter takes the top match, or the typed
/// text itself when it matches none, so a name may be authored before its asset exists (`specs/074` FR-009). The
/// speaker choosers use it; a plain `filteredCombo` is pick-only.
let filteredNameCombo (buffer: byte[]) (label: string) (preview: string) (items: unit -> string list) (current: string) (onPick: string -> unit) : unit =
    if ImGui.beginCombo(label, preview, 0) then
        if ImGui.isWindowAppearing() then
            do Array.Clear(buffer, 0, buffer.Length)
            do ImGui.setKeyboardFocusHere(0)
        let submitted = ImGui.inputText("##filter" + label, buffer, unativeint buffer.Length, ImGui.enterReturnsTrue, IntPtr.Zero, IntPtr.Zero)
        let query = ImGui.bufferText buffer
        let visible = items () |> List.filter (matches query)
        for item in visible do
            if ImGui.selectable (item + "##" + label + item) (item = current) && item <> current then
                do onPick item
        if submitted then
            match visible with
            | top :: _ -> do onPick top
            | [] when query <> "" -> do onPick query // the typed fallback: a name with no discovered asset
            | [] -> ()
            do ImGui.closeCurrentPopup()
        do ImGui.endCombo()

/// The one dialogue kind/speaker/expression control: the presentation is chosen from the closed vocabulary, and
/// a portrait line then offers a speaker (typed or picked from the discovered actor names) and an expression.
/// Re-choosing the current presentation does not clobber a chosen portrait pair. Returns the next kind; the caller
/// commits it (the control itself performs no edit), so the Dialogue panel and the cue editor share one rule.
let dialogueControl (filter: byte[]) (names: string list) (idSuffix: string) (kind: Dialogue.Kind) : Dialogue.Kind =
    let mutable next = kind
    let presentation =
        match kind with
        | Dialogue.Kind.PortraitDialogue _ -> "Portrait"
        | Dialogue.Kind.Dialogue -> "Dialogue"
        | Dialogue.Kind.Thought -> "Thought"

    filteredCombo filter ("Presentation##" + idSuffix) presentation [ "Dialogue"; "Thought"; "Portrait" ] id presentation (fun choice ->
        next <-
            match choice, kind with
            | "Dialogue", Dialogue.Kind.Dialogue -> kind
            | "Thought", Dialogue.Kind.Thought -> kind
            | "Portrait", Dialogue.Kind.PortraitDialogue _ -> kind
            | "Dialogue", _ -> Dialogue.Kind.Dialogue
            | "Thought", _ -> Dialogue.Kind.Thought
            | _ -> Dialogue.Kind.PortraitDialogue(List.tryHead names |> Option.defaultValue "", Dialogue.Emotion.Neutral))

    match next with
    | Dialogue.Kind.PortraitDialogue (speaker, emotion) ->
        filteredNameCombo filter ("Speaker##" + idSuffix) speaker (fun () -> names) speaker (fun candidate ->
            next <- Dialogue.Kind.PortraitDialogue(candidate, emotion))
        match next with
        | Dialogue.Kind.PortraitDialogue (speaker, emotion) ->
            filteredCombo filter ("Expression##" + idSuffix) (Dialogue.emotionName emotion) Dialogue.emotions Dialogue.emotionName emotion (fun candidate ->
                next <- Dialogue.Kind.PortraitDialogue(speaker, candidate))
        | _ -> ()
    | _ -> ()

    next

/// Draw the property editor for the node at `selection`, committing each accepted change through `commit`,
/// which is handed the **next cue** outright — the control owns the rebuild (replacing a node, appending to
/// a queue, dropping one), so removing a node is as expressible as editing one.
///
/// Returns the selection the panel should hold afterwards: `selection` itself when nothing structural
/// happened, the added child's path after an "Add Child", and `None` when the selected node is gone.
///
/// A node that is executing is offered **less** rather than guarded (`FR-011`): no kind, no numbers and no
/// removal, and a running node that is not a `Sequence` is offered nothing at all and says so. The one thing
/// the running path *does* offer is an addition — a `Sequence` takes a child whether or not it is running,
/// because a queue's tail is ahead of the running op, so appending to it cannot disturb it.
let drawEditor
    (idPrefix: string)
    (defaultPlace: string)
    (zones: string list)
    (filter: byte[])
    (numbers: CueView.NumberCache)
    (names: string list)
    (advents: string list)
    (cue: Cue)
    (selection: int list)
    (commit: Cue -> unit)
    : int list option =

    let idBase = rowId idPrefix selection
    let dragNumber idBase label value onCommit = dragNumberCached numbers idBase label value onCommit
    let dragNumberBounded idBase label value minimum maximum onCommit = dragNumberBoundedCached numbers idBase label value minimum maximum onCommit
    let dragIntValue idBase label value onCommit = dragIntValueCached numbers idBase label value onCommit

    match tryAt selection cue with
    | None -> None
    | Some node ->

    let locked = executing node

    // an addition is always safe: it lands on a queue, which is ahead of whatever is running
    let appendable = canAppend selection cue

    if locked && not appendable then
        do ImGui.text "this op is running and cannot be changed"
        Some selection
    else

    let mutable adopted = Some selection

    // ── the kind and the numbers: what is executing is never retuned or replaced ──
    if not locked then

        // Re-choosing the kind a node already is must not clobber the numbers it carries, so the node is
        // replaced only when the kind actually changes (the Dialogue panel's rule for its own kind combo).
        let current = kindName node
        if ImGui.beginCombo("Kind##" + idBase, current, 0) then
            if ImGui.isWindowAppearing() then
                do Array.Clear(filter, 0, filter.Length)
                do ImGui.setKeyboardFocusHere(0)
            let submitted = ImGui.inputText("##filterKind##" + idBase, filter, unativeint filter.Length, ImGui.enterReturnsTrue, IntPtr.Zero, IntPtr.Zero)
            let query = ImGui.bufferText filter
            let offered =
                if query = "" then
                    // categories: a separator divides each group, since ImGui combos have no submenus and the op
                    // list is long. (The group names in `kinds` label the grouping; only the divider is drawn.)
                    let mutable first = true
                    for (_, groupKinds) in kinds do
                        if not first then do ImGui.separator()
                        first <- false
                        for kind in groupKinds do
                            if ImGui.selectable kind (kind = current) && kind <> current then
                                do commit (withAt selection (defaultOfKind defaultPlace kind) cue)
                    []
                else
                    // flat while filtering
                    let visible = kinds |> Array.toList |> List.collect snd |> List.filter (matches query)
                    for kind in visible do
                        if ImGui.selectable kind (kind = current) && kind <> current then
                            do commit (withAt selection (defaultOfKind defaultPlace kind) cue)
                    visible
            match offered with
            | top :: _ when submitted ->
                do commit (withAt selection (defaultOfKind defaultPlace top) cue)
                do ImGui.closeCurrentPopup()
            | _ -> ()
            do ImGui.endCombo()

        // The zone a node names, chosen from the present zones: every entity op names its zone (spec 075); with
        // the closed vocabulary retired (spec 079) the caller supplies the names it holds.
        match placeOf node with
        | ValueSome place ->
            filteredCombo filter ("Place##" + idBase) place zones id place (fun candidate ->
                do commit (withAt selection (withPlace candidate node) cue))
        | ValueNone -> ()

        // A `…State` case is the in-flight form, so it is normally the op that is running and never reaches
        // here; an author who put one in a queue gets its authored numbers, which is the same edit.
        match node with
        | Wait seconds | WaitState (seconds, _) ->
            dragNumber idBase "Seconds" (float32 seconds) (fun v -> commit (withAt selection (Wait(float v)) cue))

        | FadeOut duration | FadeOutState (_, duration, _) ->
            // a fade's own number: how long it takes. Its endpoint is the op's, so the authored form carries
            // only the duration.
            dragNumber idBase "Seconds" (float32 duration) (fun v -> commit (withAt selection (FadeOut(float v)) cue))

        | FadeIn duration | FadeInState (_, duration, _) ->
            dragNumber idBase "Seconds" (float32 duration) (fun v -> commit (withAt selection (FadeIn(float v)) cue))

        | FlyCamera (place, path, speed) ->
            // a flight's own number: how fast to travel. Its path is text, which the caller's field edits,
            // and its start and end are the chain's, so the authored form carries neither.
            dragNumber idBase "Speed" (float32 speed) (fun v -> commit (withAt selection (FlyCamera(place, path, float v)) cue))

        | AddAdvent advent | RemoveAdvent advent | Await advent | AwaitState advent | If (advent, _, _) ->
            // the milestone, chosen from the current advents or typed — a name may be authored before it is added
            // to the set, so the combo commits a typed fallback and adds nothing to the set itself (`specs/074`'s
            // speaker rule, `specs/082` FR-007).
            filteredNameCombo filter ("Advent##" + idBase) advent (fun () -> advents) advent (fun candidate ->
                do commit (withAt selection (withAdvent (candidate.Trim()) node) cue))

        | Exposit (_, kind) | ExpositWith (_, kind, _, _) | ExpositWait (_, kind, _, _) ->
            // the shared kind/speaker/expression control (`dialogueControl`), so the Dialogue panel and this
            // editor cannot diverge. A re-chosen presentation keeps an existing portrait pair (the control's rule).
            let nextKind = dialogueControl filter names idBase kind
            if nextKind <> kind then
                do commit (withAt selection (withExpositKind nextKind node) cue)

            // the ending set and timeout: one accepted change is one `SetCue` step
            let endings, timeout =
                match node with
                | Exposit _ -> Set.empty, ValueNone
                | ExpositWith (_, _, e, t) | ExpositWait (_, _, e, t) -> e, t
                | _ -> Set.empty, ValueNone
            let nextEndings, nextTimeout = endingControls idBase endings timeout
            if nextEndings <> endings || nextTimeout <> timeout then
                do commit (withAt selection (withEndings nextEndings nextTimeout node) cue)

        | SetZone _ | RemoveZone _ | AddActor _ | RemoveActor _ ->
            // the place is drawn above (spec 075); an `AddActor`/`RemoveActor` name and asset are the caller's
            // fields (`CueEditor`); the zone ops carry no numbers or text of their own
            ()

        | Animate (place, actor, clip, weight, duration) ->
            dragNumber idBase "Weight" weight (fun v -> commit (withAt selection (Animate(place, actor, clip, v, duration)) cue))
            dragNumber idBase "Seconds" (float32 duration) (fun v -> commit (withAt selection (Animate(place, actor, clip, weight, float v)) cue))

        | CrossFadeAnimation (place, actor, fromClip, toClip, weight, duration) ->
            dragNumber idBase "Weight" weight (fun v -> commit (withAt selection (CrossFadeAnimation(place, actor, fromClip, toClip, v, duration)) cue))
            dragNumber idBase "Seconds" (float32 duration) (fun v -> commit (withAt selection (CrossFadeAnimation(place, actor, fromClip, toClip, weight, float v)) cue))

        | Morph (place, actor, morph, weight, duration) ->
            dragNumber idBase "Weight" weight (fun v -> commit (withAt selection (Morph(place, actor, morph, v, duration)) cue))
            dragNumber idBase "Seconds" (float32 duration) (fun v -> commit (withAt selection (Morph(place, actor, morph, weight, float v)) cue))

        | CrossFadeMorph (place, actor, fromMorph, toMorph, weight, duration) ->
            dragNumber idBase "Weight" weight (fun v -> commit (withAt selection (CrossFadeMorph(place, actor, fromMorph, toMorph, v, duration)) cue))
            dragNumber idBase "Seconds" (float32 duration) (fun v -> commit (withAt selection (CrossFadeMorph(place, actor, fromMorph, toMorph, weight, float v)) cue))

        | SetMusicLevel (song, level, duration) ->
            dragNumber idBase "Level" level (fun v -> commit (withAt selection (SetMusicLevel(song, v, duration)) cue))
            dragNumber idBase "Seconds" (float32 duration) (fun v -> commit (withAt selection (SetMusicLevel(song, level, float v)) cue))

        | MusicLevelState (song, _, target, duration, _) ->
            // an in-flight ramp that reached the editor shows its authored numbers (the `Wait`/`Fade` rule)
            dragNumber idBase "Level" target (fun v -> commit (withAt selection (SetMusicLevel(song, v, duration)) cue))
            dragNumber idBase "Seconds" (float32 duration) (fun v -> commit (withAt selection (SetMusicLevel(song, target, float v)) cue))

        | SetMusicMaster (level, duration) ->
            dragNumber idBase "Level" level (fun v -> commit (withAt selection (SetMusicMaster(v, duration)) cue))
            dragNumber idBase "Seconds" (float32 duration) (fun v -> commit (withAt selection (SetMusicMaster(level, float v)) cue))

        | MusicMasterState (_, target, duration, _) ->
            dragNumber idBase "Level" target (fun v -> commit (withAt selection (SetMusicMaster(v, duration)) cue))
            dragNumber idBase "Seconds" (float32 duration) (fun v -> commit (withAt selection (SetMusicMaster(target, float v)) cue))

        | CrossFadeMusic (fromSong, toSong, duration) ->
            dragNumber idBase "Seconds" (float32 duration) (fun v -> commit (withAt selection (CrossFadeMusic(fromSong, toSong, float v)) cue))

        | CrossFadeMusicState (fromSong, toSong, _, _, duration, _) ->
            dragNumber idBase "Seconds" (float32 duration) (fun v -> commit (withAt selection (CrossFadeMusic(fromSong, toSong, float v)) cue))

        | MoveActor (actor, path, speed, movingClip, idleClip) ->
            // the actor and the speed; its path and clips are the caller's fields (`CueEditor`)
            dragNumber idBase "Speed" (float32 speed) (fun v -> commit (withAt selection (MoveActor(actor, path, float v, movingClip, idleClip)) cue))

        | RotateActor (actor, waypoint, duration) ->
            dragNumber idBase "Seconds" (float32 duration) (fun v -> commit (withAt selection (RotateActor(actor, waypoint, float v)) cue))

        | EnablePlayer _ | DisablePlayer _ ->
            // the actor is chosen by the caller's combo (`CueEditor`); the op is otherwise fixed
            ()

        | EnableTrigger (_, _) | DisableTrigger (_, _) ->
            // the place is drawn above; the trigger name is the caller's field (`CueEditor`)
            ()

        | OpenPart (place, layer, part, duration) ->
            dragNumber idBase "Seconds" (float32 duration) (fun v -> commit (withAt selection (OpenPart(place, layer, part, float v)) cue))

        | ClosePart (place, layer, part, duration) ->
            dragNumber idBase "Seconds" (float32 duration) (fun v -> commit (withAt selection (ClosePart(place, layer, part, float v)) cue))

        | SetPartOpenness (place, layer, part, openness, duration) ->
            dragNumberBounded idBase "Openness" (float32 openness) 0.0f 1.0f (fun v -> commit (withAt selection (SetPartOpenness(place, layer, part, float v, duration)) cue))
            dragNumber idBase "Seconds" (float32 duration) (fun v -> commit (withAt selection (SetPartOpenness(place, layer, part, openness, float v)) cue))

        | PartMotionState _ -> ()

        | Loop (condition, _) ->
            let conditionName =
                match condition with
                | LoopCondition.Always -> "Always"
                | Times _ -> "Times"
                | Until _ -> "Until"
            // Re-choosing the current condition is not a change: the guard keeps a Times count and an Until
            // milestone when the same condition is picked again (the filtered combo's Enter-top path can do so).
            filteredCombo filter ("Condition##" + idBase) conditionName [ "Always"; "Times"; "Until" ] id conditionName (fun picked ->
                let next =
                    match picked, condition with
                    | "Times", Times count -> Times count
                    | "Times", _ -> Times 3
                    | "Until", Until advent -> Until advent
                    | "Until", _ -> Until ""
                    | _ -> LoopCondition.Always
                if next <> condition then
                    do commit (withAt selection (withLoopCondition next node) cue))
            match condition with
            | Times count ->
                dragIntValue idBase "Count" count (fun v -> commit (withAt selection (withLoopCondition (Times v) node) cue))
            | Until advent ->
                filteredNameCombo filter ("Advent##" + idBase) advent (fun () -> advents) advent (fun candidate ->
                    do commit (withAt selection (withLoopCondition (Until(candidate.Trim())) node) cue))
            | LoopCondition.Always -> ()

        | Fin | Sequence _ | Parallel _ | Fork _ | SetCamera _ | Print _ | FlyCameraState _ | BlendState _ | MoveActorState _ | RotateActorState _ | ForkScenario _
        | ExpositWith _ | ExpositWait _ | ExpositWaitState _ | CloseExposition
        | AddMusic _ | RemoveMusic _ | PlayMusic _ | StopMusic _ | PlayBed | StopBed | PlaySound _ ->
            // no numbers of their own. `SetCamera` and `Print` carry text (the caller's field edits it) and a
            // `FlyCamera` carries its path and speed above; a place-carrying op's place is chosen above; a
            // `ForkScenario`'s scenario and a music op's song are chosen by the caller's combo (`CueEditor`).
            ()

    // ── Add Child: the one container that takes one, whether or not it is running ──
    if appendable then
        if ImGui.smallButton("Add Child##" + idBase) then
            // a `Wait` rather than a `Fin`: an added op should be a real step the author then edits, and a
            // queued `Fin` is skipped by the walk and reads as nonsense in a queue
            let (node', childPath) = withAppendedChild selection (defaultOfKind defaultPlace "Wait") cue
            do commit (withAt selection node' cue)
            adopted <- Some childPath

    // ── Remove: anything but the root, and nothing that is executing ──
    if not locked && selection <> [] then
        if ImGui.smallButton("Remove##" + idBase) then
            do commit (withoutAt selection cue)
            adopted <- None

    adopted
