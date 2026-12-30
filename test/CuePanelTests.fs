module CuePanelTests

// T016 (panel list) is an integration-only exclusion: `Editor.panelNames` is private and cycling the
// docked panels needs a live ImGui frame, so "Songs present / retired Zone Registry panel absent" is
// asserted by the editor walkthrough rather than here. The list itself is a single private literal.
//
// The cue panel's readable half, asserted headlessly (spec 047): the rows it derives, the rule that decides
// what is read-only, the paths that address a node. Nothing here opens a window, a GPU or a device — the
// panel's drawing is the walkthrough's business, and `FR-007`'s pure function is the whole reason what it
// *shows* can be asserted at all.
//
// The panel's write path and the cue's edits on the one undo history (spec 049) are asserted here too: an
// accepted edit is one `SetCue` step on `state.Editor.Undo`, and `Undo`'s steppers take it back and re-apply
// it beside a scene step.
//
// Nothing compares two `Cue` values: a cue holds an `FDeque` and the engine deliberately answers "same value"
// by reference identity, so the suite reads cues through `describe` instead — the same view of a cue a person
// has.

open Xunit
open System
open System.Collections.Generic
open System.Numerics
open Prime
open Command
open Cue
open CueTree
open CueView
open EditorState
open CueEditor
open Entity
open Physics
open TestSupport

// ── fixtures ──

let private raises (f: unit -> unit) : bool =
    try
        f ()
        false
    with _ ->
        true

let private lockedPaths (cue: Cue) : int list list =
    rows cue |> List.filter (fun (r: Row) -> r.Locked) |> List.map (fun r -> r.Path)

/// A headless gameplay state, the way `test/CueTests.fs` builds one: `Unchecked.defaultof` for the GPU pieces,
/// so the panel's write path is assertable with no device.
let private newState () : GameplayState.GameplayState =
    TestSupport.headlessState ()

/// A headless `SharedState` for the history cases: a real physics world and a device-free, empty asset manager.
/// Nothing here spawns an entity — the transform below acts on an actor placed directly in the zone, and a cue
/// step touches no resource — so only the physics world is ever read.
let private sharedState () : SharedState.SharedState =
    TestSupport.headlessShared ()

/// An actor placed directly in a zone, its renderer left default: enough for a `Transform` step, which rebuilds
/// only the physics body and the authored state.
let private placedActor (name: string) : Actor =
    let baseEntity : Entity =
        { Name = name
          Transform = transformIdentity
          Enabled = true
          Visible = true
          Selectable = true
          Draggable = true }

    { State = { Base = baseEntity; AssetId = ""; ShowCollider = false; Physics = dynamicPhysics; Shader = None }
      Physics = None
      Renderer = Unchecked.defaultof<ActorRender.ActorRender> }

// ══════ the rows (FR-002, FR-004, SC-001) ══════

[<Fact>]
let ``a bare leaf is one row at depth 0`` () =
    let rs = rows (Wait 2.0)
    Assert.Equal(1, List.length rs)
    Assert.Equal<int list>([], (List.head rs).Path)
    Assert.Equal(0, (List.head rs).Depth)
    Assert.Equal("Wait 2", (List.head rs).Label)

[<Fact>]
let ``a sequence is a row with its children indented one deeper, front first`` () =
    let rs = rows (seqOf [ Wait 1.0; Exposit("hello", Dialogue.Kind.Dialogue); Wait 2.0 ])
    Assert.Equal<string list>([ "Sequence"; "Wait 1"; "Exposit: hello [cue]"; "Wait 2" ], List.map (fun r -> r.Label) rs)
    Assert.Equal<int list>([ 0; 1; 1; 1 ], List.map (fun r -> r.Depth) rs)
    Assert.Equal<int list list>([ []; [ 0 ]; [ 1 ]; [ 2 ] ], List.map (fun r -> r.Path) rs)

[<Fact>]
let ``a leaf in flight is labelled as the op it came from`` () =
    // the cue the engine makes of `Wait 2` part-way through: the view is what is left to run, never an
    // internal state's name. The in-flight form and the authored form read the same, which is the point.
    let running = seqOf [ WaitState(2.0, 10.0); Exposit("later", Dialogue.Kind.Dialogue) ]
    Assert.Equal<string list>([ "Sequence"; "Wait 2"; "Exposit: later [cue]" ], List.map (fun r -> r.Label) (rows running))

[<Fact>]
let ``Fin is a row with no children`` () =
    let rs = rows Fin
    Assert.Equal(1, List.length rs)
    Assert.Equal("Fin", (List.head rs).Label)
    Assert.Equal<int list list>([ [] ], List.map (fun r -> r.Path) rs)

[<Fact>]
let ``the rows are a function of the cue alone`` () =
    // a caller cannot change what a cue says: the derivation takes a cue and nothing else (SC-003)
    let cue = seqOf [ WaitState(2.0, 10.0); Exposit("x", Dialogue.Kind.Dialogue) ]
    let project (rs: Row list) = List.map (fun r -> r.Path, r.Depth, r.Label, r.Locked) rs
    Assert.Equal<(int list * int * string * bool) list>(project (rows cue), project (rows cue))

[<Fact>]
let ``a row's id follows the caller's prefix and the node's path`` () =
    // two cues drawn in one window cannot collide, and a node keeps its id from frame to frame (FR-006)
    Assert.NotEqual<string>(rowId "cue" [ 0 ], rowId "trigger" [ 0 ])
    Assert.NotEqual<string>(rowId "cue" [ 0 ], rowId "cue" [ 1 ])
    Assert.Equal(rowId "cue" [ 0; 1 ], rowId "cue" [ 0; 1 ])
    Assert.NotEqual<string>(rowId "cue" [], rowId "cue" [ 0 ])

[<Fact>]
let ``every kind's row says what it is, and a leaf in flight as the op it came from`` () =
    // the whole vocabulary, one kind at a time: FR-004's "never an internal state's name" is the point of
    // the last two assertions
    let labelOf (cue: Cue) : string = (List.head (rows cue)).Label
    Assert.Equal("Fin", labelOf Fin)
    Assert.Equal("Sequence", labelOf (seqOf [ Wait 1.0; Exposit("a", Dialogue.Kind.Dialogue) ]))
    Assert.Equal("Parallel", labelOf (Parallel(Wait 1.0, Wait 2.0)))
    Assert.Equal("Fork", labelOf (Fork(Wait 1.0)))
    Assert.Equal("Loop", labelOf (Loop(LoopCondition.Always, Fin)))
    Assert.Equal("Loop x3", labelOf (Loop(Times 3, Fin)))
    Assert.Equal("Loop until: MetAiko", labelOf (Loop(Until "MetAiko", Fin)))
    Assert.Equal("Loop until", labelOf (Loop(Until "", Fin)))
    Assert.Equal("Wait 1", labelOf (Wait 1.0))
    Assert.Equal("Exposit: hello [cue]", labelOf (Exposit("hello", Dialogue.Kind.Dialogue)))
    Assert.Equal("Zone: Island", labelOf (SetZone "Island"))
    Assert.Equal("Remove zone: Island", labelOf (RemoveZone "Island"))
    Assert.Equal("Camera: balcony in Island", labelOf (SetCamera("Island", "balcony")))
    Assert.Equal("Fly: route in Island", labelOf (FlyCamera("Island", "route", 1.0)))
    Assert.Equal("Fade out 2", labelOf (FadeOut 2.0))
    Assert.Equal("Fade in 2", labelOf (FadeIn 2.0))
    // ... and the in-flight forms read as the ops they came from
    Assert.Equal("Wait 2", labelOf (WaitState(2.0, 10.0)))
    Assert.Equal("Fly: route", labelOf (FlyCameraState("route", [| Vector3.Zero; Vector3.One |], [| Quaternion.Identity; Quaternion.Identity |], 1.0, 5.0)))
    Assert.Equal("Fade out 2", labelOf (FadeOutState(0.0f, 2.0, 10.0)))
    Assert.Equal("Fade in 2", labelOf (FadeInState(1.0f, 2.0, 10.0)))
    Assert.Equal("Add: MetAiko", labelOf (AddAdvent "MetAiko"))
    Assert.Equal("Remove: MetAiko", labelOf (RemoveAdvent "MetAiko"))
    Assert.Equal("Await: MetAiko", labelOf (Await "MetAiko"))
    Assert.Equal("Await: MetAiko", labelOf (AwaitState "MetAiko"))
    Assert.Equal("If: MetAiko", labelOf (If("MetAiko", Fin, Fin)))
    Assert.Equal("Fork scenario: Intro", labelOf (ForkScenario "Intro"))
    // an unnamed op drops the colon: its label is the op alone (a name need not be chosen yet)
    Assert.Equal("Add", labelOf (AddAdvent ""))
    Assert.Equal("Await", labelOf (Await ""))
    Assert.Equal("If", labelOf (If("", Fin, Fin)))

[<Fact>]
let ``a chosen advent kind defaults to an empty milestone`` () =
    // with no vocabulary there is no milestone to default to, so a new op starts unnamed (spec 082 FR-006)
    for kind in [ "Add advent"; "Remove advent"; "Await" ] do
        match defaultOfKind GameplayState.startZone kind with
        | AddAdvent m | RemoveAdvent m | Await m -> Assert.Equal("", m)
        | other -> Assert.Fail(sprintf "kind '%s' should default an advent op, got %A" kind other)
    match defaultOfKind GameplayState.startZone "If" with
    | If (m, thenCue, elseCue) ->
        Assert.Equal("", m)
        Assert.Equal(Fin, thenCue)
        Assert.Equal(Fin, elseCue)
    | other -> Assert.Fail(sprintf "'If' should default a conditional, got %A" other)

[<Fact>]
let ``the scenario op carries no children or place, and its authoring round-trips`` () =
    Assert.Equal<Cue list>([], children (ForkScenario "Intro"))
    Assert.True((placeOf (ForkScenario "Intro")).IsNone)

    // a chosen scenario defaults to an empty name (there is no vocabulary to default from)
    match defaultOfKind GameplayState.startZone "Fork scenario" with
    | ForkScenario s -> Assert.Equal("", s)
    | other -> Assert.Fail(sprintf "expected a ForkScenario, got %A" other)

    // the chooser's write replaces the scenario, and refuses any other node
    match withScenario "Intro" (ForkScenario "Intro") with
    | ForkScenario s -> Assert.Equal("Intro", s)
    | _ -> Assert.Fail "withScenario should rebuild a ForkScenario"
    Assert.True(raises (fun () -> withScenario "Intro" (Wait 1.0) |> ignore))

[<Fact>]
let ``a sequence inside a sequence is indented one deeper again, and a container's sides are siblings`` () =
    let nested = rows (seqOf [ Wait 1.0; seqOf [ Exposit("a", Dialogue.Kind.Dialogue); Wait 2.0 ] ])
    Assert.Equal<string list>([ "Sequence"; "Wait 1"; "Sequence"; "Exposit: a [cue]"; "Wait 2" ], List.map (fun r -> r.Label) nested)
    Assert.Equal<int list>([ 0; 1; 1; 2; 2 ], List.map (fun r -> r.Depth) nested)
    Assert.Equal<int list list>([ []; [ 0 ]; [ 1 ]; [ 1; 0 ]; [ 1; 1 ] ], List.map (fun r -> r.Path) nested)

    // a `Parallel`'s two sides are siblings at one depth, and a `Fork`'s branch sits under it
    let both = rows (Parallel(Wait 1.0, Wait 2.0))
    Assert.Equal<string list>([ "Parallel"; "Wait 1"; "Wait 2" ], List.map (fun r -> r.Label) both)
    Assert.Equal<int list>([ 0; 1; 1 ], List.map (fun r -> r.Depth) both)
    Assert.Equal<int list list>([ []; [ 0 ]; [ 1 ] ], List.map (fun r -> r.Path) both)

    let fork = rows (Fork(Wait 1.0))
    Assert.Equal<string list>([ "Fork"; "Wait 1" ], List.map (fun r -> r.Label) fork)
    Assert.Equal<int list>([ 0; 1 ], List.map (fun r -> r.Depth) fork)
    Assert.Equal<int list list>([ []; [ 0 ] ], List.map (fun r -> r.Path) fork)

[<Fact>]
let ``a loop carries its condition and one body and keeps the loop when the body is removed`` () =
    let loop = Loop(Times 3, Wait 1.0)
    Assert.Equal("Loop(Times 3, Wait 1)", describe loop)
    Assert.Equal<string list>([ "Loop x3"; "Wait 1" ], rows loop |> List.map (fun r -> r.Label))
    Assert.Equal<int list>([ 0; 1 ], rows loop |> List.map (fun r -> r.Depth))
    Assert.Equal<int list list>([ []; [ 0 ] ], rows loop |> List.map (fun r -> r.Path))
    Assert.Equal<Cue list>([ Wait 1.0 ], children loop)
    Assert.Equal("Loop(Times 3, Wait 2)", describe (withAt [ 0 ] (Wait 2.0) loop))
    Assert.Equal("Loop(Times 3, Fin)", describe (withoutAt [ 0 ] loop))
    Assert.False(canAppend [] loop)
    Assert.False(canAppend [ 0 ] loop)
    Assert.False(executing loop)
    Assert.True((placeOf loop).IsNone)
    Assert.True((textOf loop).IsNone)

[<Fact>]
let ``a new loop defaults to Always with an empty sequence body and takes children there`` () =
    let fresh = defaultOfKind "Island" "Loop"
    match fresh with
    | Loop (LoopCondition.Always, Sequence (Fin, rest)) -> Assert.True(rest.IsEmpty)
    | other -> Assert.Fail(sprintf "expected an Always loop with an empty sequence body, got %A" other)

    Assert.False(canAppend [] fresh)
    Assert.True(canAppend [ 0 ] fresh)
    let appended, childPath = withAppendedChild [ 0 ] (Wait 1.0) fresh
    Assert.Equal<int list>([ 0; 1 ], childPath)
    Assert.Equal("Seq[Fin, Wait 1]", describe appended)

// ══════ the read-only rule (FR-011, SC-006) ══════

[<Fact>]
let ``a fresh authored cue locks nothing`` () =
    // nothing has begun, so everything is editable — which is what makes the panel an authoring surface for
    // a cue that has not run yet
    Assert.Equal<int list list>([], lockedPaths (seqOf [ Wait 1.0; Exposit("x", Dialogue.Kind.Dialogue); Wait 2.0 ]))

[<Fact>]
let ``a cue part-way through a wait locks the running path and not the queue`` () =
    let running = seqOf [ WaitState(2.0, 10.0); Exposit("later", Dialogue.Kind.Dialogue); Wait 3.0 ]
    // the sequence and the op in flight: the containers above it, from the root down
    Assert.Equal<int list list>([ []; [ 0 ] ], lockedPaths running)
    // and every op queued behind it is editable
    let editable = rows running |> List.filter (fun (r: Row) -> not r.Locked) |> List.map (fun r -> r.Path)
    Assert.Equal<int list list>([ [ 1 ]; [ 2 ] ], editable)

[<Fact>]
let ``a running parallel locks both branches`` () =
    // a parallel runs its sides at once, so neither is behind the other and neither is editable
    let running = Parallel(WaitState(1.0, 5.0), Sequence(WaitState(2.0, 9.0), FDeque.ofList [ Exposit("x", Dialogue.Kind.Dialogue) ]))
    Assert.Equal<int list list>([ []; [ 0 ]; [ 1 ]; [ 1; 0 ] ], lockedPaths running)

[<Fact>]
let ``a fork's inner branch is locked while the remainder behind it is not`` () =
    // a `Fork` is only meaningful as a sequence's front op: the branch runs beside the remainder, so it is
    // executing, while what is queued behind the fork is not
    let running = Sequence(Fork(WaitState(2.0, 10.0)), FDeque.ofList [ Exposit("after", Dialogue.Kind.Dialogue) ])
    Assert.Equal<int list list>([ []; [ 0 ]; [ 0; 0 ] ], lockedPaths running)
    Assert.False((rows running |> List.last).Locked)

[<Fact>]
let ``a running flight is locked and reads as the op it came from`` () =
    let flying = FlyCameraState("route", [| Vector3.Zero; Vector3.One |], [| Quaternion.Identity; Quaternion.Identity |], 2.0, 2.0)
    Assert.Equal<string list>([ "Fly: route" ], List.map (fun (r: Row) -> r.Label) (rows flying))
    Assert.True((List.head (rows flying)).Locked)

[<Fact>]
let ``a running fade is locked and reads as the op it came from`` () =
    for fading in [ FadeOutState(0.0f, 2.0, 10.0); FadeInState(1.0f, 2.0, 10.0) ] do
        let rs = rows fading
        Assert.True((List.head rs).Locked)
    Assert.Equal<string list>([ "Fade out 2" ], List.map (fun (r: Row) -> r.Label) (rows (FadeOutState(0.0f, 2.0, 10.0))))
    Assert.Equal<string list>([ "Fade in 2" ], List.map (fun (r: Row) -> r.Label) (rows (FadeInState(1.0f, 2.0, 10.0))))
    // the authored forms are editable
    Assert.False((List.head (rows (FadeOut 2.0))).Locked)

[<Fact>]
let ``an if shows its two branches under then and else labels, and a running await is locked`` () =
    let rs = rows (If("MetAiko", Exposit("t", Dialogue.Kind.Dialogue), Exposit("e", Dialogue.Kind.Dialogue)))
    // the two branches are told apart by a label row above each, one indentation deeper than the `If`
    Assert.Equal<string list>([ "If: MetAiko"; "then"; "Exposit: t [cue]"; "else"; "Exposit: e [cue]" ], List.map (fun (r: Row) -> r.Label) rs)
    Assert.Equal<string list>([ ""; "then"; ""; "else"; "" ], List.map (fun (r: Row) -> r.Branch) rs)
    Assert.Equal<int list>([ 0; 1; 2; 1; 2 ], List.map (fun (r: Row) -> r.Depth) rs)
    Assert.Equal<int list list>([ []; [ 0 ]; [ 0 ]; [ 1 ]; [ 1 ] ], List.map (fun (r: Row) -> r.Path) rs)

    // a running await is read-only; an authored one is not
    let waiting = rows (AwaitState "MetAiko")
    Assert.Equal("Await: MetAiko", (List.head waiting).Label)
    Assert.True((List.head waiting).Locked)
    Assert.False((List.head (rows (Await "MetAiko"))).Locked)

[<Fact>]
let ``an addition is offered to a sequence whether or not it is running`` () =
    let running = seqOf [ WaitState(2.0, 10.0); Exposit("later", Dialogue.Kind.Dialogue) ]
    // a sequence that is executing still takes a child: its queue is ahead of the op in flight, so an
    // addition to it disturbs nothing (FR-011)
    Assert.True(canAppend [] running)
    // the op in flight takes nothing, and neither does the queued op (it is not a container)
    Assert.False(canAppend [ 0 ] running)
    Assert.False(canAppend [ 1 ] running)
    // a sequence that has not started is the plain authoring case, and takes one too (`seqOf` collapses a
    // single op, so the nested sequence needs two)
    let authored = seqOf [ Wait 1.0; seqOf [ Exposit("a", Dialogue.Kind.Dialogue); Wait 2.0 ] ]
    Assert.True(canAppend [] authored)
    Assert.True(canAppend [ 1 ] authored)
    // a leaf takes none, a parallel's sides are the type's rather than the author's, and a path that names
    // nothing is a question this answers rather than raises
    Assert.False(canAppend [] (Wait 1.0))
    Assert.False(canAppend [] (Parallel(Fin, Fin)))
    Assert.False(canAppend [ 7 ] running)

// ══════ the paths (FR-005, SC-007) ══════

[<Fact>]
let ``tryAt finds the node a path names and reports one that names nothing`` () =
    let cue = seqOf [ Wait 1.0; seqOf [ Exposit("a", Dialogue.Kind.Dialogue); Wait 2.0 ] ]
    Assert.Equal("Wait 1", describe (Option.defaultValue Fin (tryAt [ 0 ] cue)))
    Assert.Equal("Exposit(a)", describe (Option.defaultValue Fin (tryAt [ 1; 0 ] cue)))
    Assert.Equal("Seq[Wait 1, Seq[Exposit(a), Wait 2]]", describe (Option.defaultValue Fin (tryAt [] cue)))
    Assert.Equal(None, tryAt [ 1; 0; 0 ] cue)
    Assert.Equal(None, tryAt [ 9 ] cue)

[<Fact>]
let ``withAt replaces exactly the node a path names and leaves the rest alone`` () =
    let cue = seqOf [ Wait 1.0; Exposit("a", Dialogue.Kind.Dialogue); Wait 2.0 ]
    Assert.Equal("Seq[Wait 1, Exposit(b), Wait 2]", describe (withAt [ 1 ] (Exposit("b", Dialogue.Kind.Dialogue)) cue))
    // ... including a node inside a nested sequence
    let nested = seqOf [ Wait 1.0; seqOf [ Exposit("a", Dialogue.Kind.Dialogue); Wait 2.0 ] ]
    Assert.Equal("Seq[Wait 1, Seq[Exposit(b), Wait 2]]", describe (withAt [ 1; 0 ] (Exposit("b", Dialogue.Kind.Dialogue)) nested))

[<Fact>]
let ``withoutAt removes exactly the node a path names`` () =
    let cue = seqOf [ Wait 1.0; Exposit("a", Dialogue.Kind.Dialogue); Wait 2.0 ]
    Assert.Equal("Seq[Wait 1, Wait 2]", describe (withoutAt [ 1 ] cue))
    // removing a branch leaves the other, the engine's own rule for a side that is finished
    Assert.Equal("Wait 1", describe (withoutAt [ 1 ] (Parallel(Wait 1.0, Wait 2.0))))
    // removing the queue's last entry leaves the front op alone: the same shape the engine makes when a
    // queue empties (`Sequence(current, empty)` is a value it produces, not a degenerate one)
    Assert.Equal("Seq[Wait 1]", describe (withoutAt [ 1 ] (Sequence(Wait 1.0, FDeque.ofList [ Exposit("a", Dialogue.Kind.Dialogue) ]))))

// ── a conditional's branches are editable (spec 080, US3) ──

[<Fact>]
let ``withAt edits either branch of a conditional`` () =
    let cue = If("MetAiko", Wait 1.0, Wait 2.0)
    let thenEdited = withAt [ 0 ] (Exposit("t", Dialogue.Kind.Dialogue)) cue
    Assert.Equal("Exposit(t)", describe (Option.defaultValue Fin (tryAt [ 0 ] thenEdited)))
    Assert.Equal("Wait 2", describe (Option.defaultValue Fin (tryAt [ 1 ] thenEdited)))
    let elseEdited = withAt [ 1 ] (Exposit("e", Dialogue.Kind.Dialogue)) cue
    Assert.Equal("Wait 1", describe (Option.defaultValue Fin (tryAt [ 0 ] elseEdited)))
    Assert.Equal("Exposit(e)", describe (Option.defaultValue Fin (tryAt [ 1 ] elseEdited)))

[<Fact>]
let ``withoutAt removes a branch of a conditional`` () =
    // removing the `else` leaves the `then` as the surviving branch (spec 080, US3)
    let removed = withoutAt [ 1 ] (If("MetAiko", Wait 1.0, Wait 2.0))
    Assert.Equal("Wait 1", describe (Option.defaultValue Fin (tryAt [ 0 ] removed)))
    Assert.Equal("Fin", describe (Option.defaultValue Fin (tryAt [ 1 ] removed)))

[<Fact>]
let ``withAppendedChild adds under a conditional's branch`` () =
    let cue = If("MetAiko", seqOf [ Wait 1.0; Wait 3.0 ], Wait 2.0)
    let node, childPath = withAppendedChild [ 0 ] (Exposit("x", Dialogue.Kind.Dialogue)) cue
    Assert.Equal<int list>([ 0; 2 ], childPath)
    Assert.Equal("Exposit(x)", describe (Option.defaultValue Fin (tryAt [ 2 ] node)))

[<Fact>]
let ``a path that names nothing raises from every write`` () =
    let cue = seqOf [ Wait 1.0 ]
    Assert.True(raises (fun () -> withAt [ 7 ] Fin cue |> ignore))
    Assert.True(raises (fun () -> withoutAt [ 7 ] cue |> ignore))
    Assert.True(raises (fun () -> withAppendedChild [ 7 ] (Wait 1.0) cue |> ignore))
    // a leaf takes no children, so appending under it is a bug rather than a no-op
    Assert.True(raises (fun () -> withAppendedChild [ 0 ] (Wait 1.0) cue |> ignore))
    // and the harmless question answers
    Assert.Equal(None, tryAt [ 7 ] cue)

[<Fact>]
let ``the root cannot be removed`` () =
    Assert.True(raises (fun () -> withoutAt [] (seqOf [ Wait 1.0 ]) |> ignore))

[<Fact>]
let ``appending to a sequence gives the node and the new child's path`` () =
    let cue = seqOf [ Wait 1.0; Exposit("a", Dialogue.Kind.Dialogue) ]
    let node, childPath = withAppendedChild [] (Exposit("b", Dialogue.Kind.Dialogue)) cue
    Assert.Equal<int list>([ 2 ], childPath)
    Assert.Equal("Seq[Wait 1, Exposit(a), Exposit(b)]", describe node)
    // the two agree: writing it back is what the panel commits, and the path is the child just added
    Assert.Equal("Seq[Wait 1, Exposit(a), Exposit(b)]", describe (withAt [] node cue))

[<Fact>]
let ``only the text-bearing kinds carry text, and writing it replaces exactly that`` () =
    Assert.Equal(ValueSome "hello", textOf (Exposit("hello", Dialogue.Kind.Dialogue)))
    Assert.Equal(ValueNone, textOf (SetZone "Island"))
    Assert.Equal(ValueNone, textOf (RemoveZone "Island"))
    Assert.Equal(ValueSome "balcony", textOf (SetCamera("Island", "balcony")))
    Assert.Equal(ValueSome "route", textOf (FlyCamera("Island", "route", 1.0)))
    Assert.Equal(ValueNone, textOf (Wait 1.0))
    Assert.Equal(ValueNone, textOf (AddAdvent "MetAiko"))
    Assert.Equal(ValueNone, textOf (Await "MetAiko"))
    Assert.Equal(ValueNone, textOf (If("MetAiko", Fin, Fin)))
    Assert.Equal(ValueNone, textOf Fin)
    Assert.Equal("Exposit(hi)", describe (withText (Exposit("hello", Dialogue.Kind.Dialogue)) "hi"))
    Assert.Equal("Zone(Island)", describe (withPlace "Island" (SetZone GameplayState.startZone)))
    Assert.Equal("RemoveZone(Island)", describe (withPlace "Island" (RemoveZone GameplayState.startZone)))
    Assert.Equal("SetCamera(Island,atrium)", describe (withText (SetCamera("Island", "balcony")) "atrium"))
    Assert.Equal("FlyCamera(Island,route)", describe (withText (FlyCamera("Island", "lo", 2.0)) "route"))
    Assert.True(raises (fun () -> withText (Wait 1.0) "x" |> ignore))

[<Fact>]
let ``the actor ops render, and their chooser writes replace the place, the name, the asset and the waypoint`` () =
    let labelOf (cue: Cue) : string = (List.head (rows cue)).Label
    let set = AddActor("Island", "Aiko", "aiko", "door")
    Assert.Equal("Add actor: Aiko/aiko in Island @ door", labelOf set)
    Assert.Equal("Remove actor: Akane in Island", labelOf (RemoveActor("Island", "Akane")))

    // the place, the name, the asset and the waypoint are separate writes; each preserves the rest
    Assert.Equal("AddActor(Island,Akane,casual,door)", describe (withAsset "casual" (withActor "Akane" (withPlace "Island" set))))
    Assert.Equal("AddActor(Island,Aiko,aiko,atrium)", describe (withText2 set "atrium"))
    // the add op's first text field names the actor; its second is the waypoint
    Assert.Equal(ValueSome "Aiko", textOf set)
    Assert.Equal(ValueSome "door", textOf2 set)

    // the remove op now names its place too (spec 075): the place write replaces it, and an asset write is a bug
    Assert.Equal("RemoveActor(Island,Akane)", describe (withActor "Akane" (RemoveActor("Island", "Aiko"))))
    Assert.Equal("RemoveActor(start,Akane)", describe (withPlace GameplayState.startZone (RemoveActor("Island", "Akane"))))
    Assert.True(raises (fun () -> withAsset "casual" (RemoveActor("Island", "Aiko")) |> ignore))

[<Fact>]
let ``an exposit's text and presentation are written independently`` () =
    // the panel edits the line's text and its presentation as two separate writes, so each preserves the
    // other; the presentation is the closed `Dialogue.Kind`, so a portrait line always keeps its pair
    let portrait = Dialogue.Kind.PortraitDialogue("Akane", Dialogue.Emotion.Angry)
    let kindOf (cue: Cue) : Dialogue.Kind =
        match cue with
        | Exposit (_, k) -> k
        | _ -> failwith "not an exposit"

    // `textOf` reads the text whatever the presentation is
    Assert.Equal(ValueSome "x", textOf (Exposit("x", portrait)))
    // `withText` replaces the text and preserves the presentation
    let retitled = withText (Exposit("x", portrait)) "y"
    Assert.Equal("Exposit(y)", describe retitled)
    Assert.Equal(portrait, kindOf retitled)
    // `withExpositKind` replaces the presentation and preserves the text
    let rekinded = withExpositKind Dialogue.Kind.Thought (Exposit("x", portrait))
    Assert.Equal("Exposit(x)", describe rekinded)
    Assert.Equal(Dialogue.Kind.Thought, kindOf rekinded)
    // and it refuses a node that carries no presentation, as `withText` refuses one with no text
    Assert.True(raises (fun () -> withExpositKind Dialogue.Kind.Dialogue (Wait 1.0) |> ignore))

// ── spec 097: a line's ending conditions in the panel ──

[<Fact>]
let ``only a waiting exposit in flight is executing`` () =
    Assert.True(executing (ExpositWaitState("hi", Dialogue.Kind.Dialogue, Set.singleton Dialogue.ByPlayer, ValueNone)))
    Assert.False(executing (Exposit("hi", Dialogue.Kind.Dialogue)))
    Assert.False(executing (ExpositWith("hi", Dialogue.Kind.Dialogue, Set.singleton Dialogue.ByPlayer, ValueNone)))
    Assert.False(executing (ExpositWait("hi", Dialogue.Kind.Dialogue, Set.singleton Dialogue.ByPlayer, ValueNone)))
    Assert.False(executing CloseExposition)

[<Fact>]
let ``an exposit row labels its ending set and timeout`` () =
    let labelOf (cue: Cue) : string = (List.head (CueTree.rows cue)).Label
    Assert.Equal("Exposit: hi [cue]", labelOf (ExpositWith("hi", Dialogue.Kind.Dialogue, Set.empty, ValueNone)))
    Assert.Equal("Exposit: hi [cue]", labelOf (Exposit("hi", Dialogue.Kind.Dialogue)))
    Assert.Equal("Exposit: hi [player]", labelOf (ExpositWith("hi", Dialogue.Kind.Dialogue, Set.singleton Dialogue.ByPlayer, ValueNone)))
    Assert.Equal("Exposit: hi [3.5s]", labelOf (ExpositWith("hi", Dialogue.Kind.Dialogue, Set.singleton Dialogue.ByTimeout, ValueSome 3.5)))
    Assert.Equal("Exposit: hi [player or 3.5s]", labelOf (ExpositWith("hi", Dialogue.Kind.Dialogue, Set.ofList [ Dialogue.ByPlayer; Dialogue.ByTimeout ], ValueSome 3.5)))

    // a waiting op reads the same ending label, prefixed by its waiting shape
    Assert.Equal("Exposit (wait): hi [player]", labelOf (ExpositWait("hi", Dialogue.Kind.Dialogue, Set.singleton Dialogue.ByPlayer, ValueNone)))
    Assert.Equal("Exposit (wait): hi [player or 3.5s]", labelOf (ExpositWaitState("hi", Dialogue.Kind.Dialogue, Set.ofList [ Dialogue.ByPlayer; Dialogue.ByTimeout ], ValueSome 3.5)))
    Assert.Equal("Close exposition", labelOf CloseExposition)

[<Fact>]
let ``the dialogue kinds default to their authored forms and carry no children`` () =
    Assert.Equal(Exposit("", Dialogue.Kind.Dialogue), defaultOfKind "Island" "Exposit")

    match defaultOfKind "Island" "Exposit (wait)" with
    | ExpositWait ("", _, endings, timeout) ->
        Assert.Equal<Dialogue.Ending list>([ Dialogue.ByPlayer ], Set.toList endings)
        Assert.Equal<float voption>(ValueNone, timeout)
    | other -> Assert.Fail(sprintf "'Exposit (wait)' should default a waiting line, got %A" other)

    Assert.Equal(CloseExposition, defaultOfKind "Island" "Close exposition")

    for cue in
        [ Exposit("hi", Dialogue.Kind.Dialogue)
          ExpositWith("hi", Dialogue.Kind.Dialogue, Set.empty, ValueNone)
          ExpositWait("hi", Dialogue.Kind.Dialogue, Set.singleton Dialogue.ByPlayer, ValueNone)
          ExpositWaitState("hi", Dialogue.Kind.Dialogue, Set.singleton Dialogue.ByPlayer, ValueNone)
          CloseExposition ] do
        Assert.Equal<Cue list>([], children cue)

[<Fact>]
let ``withEndings writes the conditions and normalises the cue-managed default`` () =
    // the empty set with no timeout is the persisted two-argument form
    Assert.Equal("Exposit(hi)", describe (withEndings Set.empty ValueNone (ExpositWith("hi", Dialogue.Kind.Dialogue, Set.singleton Dialogue.ByPlayer, ValueNone))))
    Assert.Equal("Exposit(hi)", describe (withEndings Set.empty ValueNone (Exposit("hi", Dialogue.Kind.Dialogue))))

    // anything else is the general form, with the timeout kept beside the set
    Assert.Equal("ExpositWith(hi,player)", describe (withEndings (Set.singleton Dialogue.ByPlayer) ValueNone (Exposit("hi", Dialogue.Kind.Dialogue))))
    Assert.Equal("ExpositWith(hi,player or 3.5s@3.5)", describe (withEndings (Set.ofList [ Dialogue.ByPlayer; Dialogue.ByTimeout ]) (ValueSome 3.5) (Exposit("hi", Dialogue.Kind.Dialogue))))

    // a waiting op keeps its waiting shape
    Assert.Equal("ExpositWait(hi,player)", describe (withEndings (Set.singleton Dialogue.ByPlayer) ValueNone (ExpositWait("hi", Dialogue.Kind.Dialogue, Set.empty, ValueNone))))

    // and it refuses a leaf that carries no line
    Assert.True(raises (fun () -> withEndings Set.empty ValueNone CloseExposition |> ignore))

[<Fact>]
let ``the text and presentation writes cover the general and waiting forms`` () =
    let endings = Set.singleton Dialogue.ByPlayer
    Assert.Equal("ExpositWith(bye,player)", describe (withText (ExpositWith("hi", Dialogue.Kind.Dialogue, endings, ValueNone)) "bye"))
    Assert.Equal("ExpositWait(bye,player)", describe (withText (ExpositWait("hi", Dialogue.Kind.Dialogue, Set.singleton Dialogue.ByPlayer, ValueNone)) "bye"))
    Assert.Equal("ExpositWait(hi,player)", describe (withExpositKind Dialogue.Kind.Thought (ExpositWait("hi", Dialogue.Kind.Dialogue, Set.singleton Dialogue.ByPlayer, ValueNone))))

[<Fact>]
let ``an ending edit is one SetCue step, and re-reading it writes nothing new`` () =
    let mutable state = newState ()
    state.Cue <- seqOf [ Wait 1.0; Exposit("hi", Dialogue.Kind.Dialogue) ]
    let before = describe state.Cue

    let selected = Option.get (tryAt [ 1 ] state.Cue)
    let edited = withAt [ 1 ] (withEndings (Set.singleton Dialogue.ByPlayer) ValueNone selected) state.Cue
    do CueEditor.commit &state edited
    Assert.Equal("Seq[Wait 1, ExpositWith(hi,player)]", describe state.Cue)
    Assert.Equal(1, List.length state.Editor.Undo.Applied) // one edit, exactly one step
    match state.Editor.Undo.Applied with
    | [ SetCue (previous, _) ] -> Assert.Equal(before, describe previous)
    | other -> Assert.Fail(sprintf "expected one SetCue step, got %A" other)

    // the draw loop commits only when the write differs: re-reading the node's own conditions is a no-op
    let node = Option.get (tryAt [ 1 ] state.Cue)
    let (endings, timeout) =
        match node with
        | ExpositWith (_, _, e, t) -> e, t
        | other -> failwith (sprintf "expected an ExpositWith, got %s" (describe other))
    Assert.Equal(describe node, describe (withEndings endings timeout node))

// ══════ the cue's edits on the one history (spec 049: FR-001, FR-004, SC-001, SC-004) ══════

[<Fact>]
let ``one accepted edit is one step, and the steppers walk it`` () =
    let shared = sharedState ()
    let mutable state = newState ()
    state.Cue <- seqOf [ WaitState(2.0, 10.0); Exposit("a", Dialogue.Kind.Dialogue); Wait 3.0 ]
    let before = describe state.Cue
    let edited = withAt [ 1 ] (Exposit("b", Dialogue.Kind.Dialogue)) state.Cue

    do CueEditor.commit &state edited
    Assert.Equal("Seq[Wait 2, Exposit(b), Wait 3]", describe state.Cue)
    Assert.Equal(1, List.length state.Editor.Undo.Applied) // one edit, exactly one step
    match state.Editor.Undo.Applied with
    | [ SetCue (previous, next) ] ->
        Assert.Equal(before, describe previous)
        Assert.Equal("Seq[Wait 2, Exposit(b), Wait 3]", describe next)
    | other -> Assert.Fail(sprintf "expected one SetCue step, got %A" other)

    do Undo.undoHistory shared &state
    Assert.Equal(before, describe state.Cue)
    Assert.Equal(0, List.length state.Editor.Undo.Applied)
    Assert.Equal(1, List.length state.Editor.Undo.Redo)

    do Undo.redoHistory shared &state
    Assert.Equal("Seq[Wait 2, Exposit(b), Wait 3]", describe state.Cue)
    Assert.Equal(1, List.length state.Editor.Undo.Applied)
    Assert.Equal(0, List.length state.Editor.Undo.Redo)

[<Fact>]
let ``retuning a fade's duration is one step the steppers walk`` () =
    let shared = sharedState ()
    let mutable state = newState ()
    state.Cue <- FadeOut 1.0
    let before = describe state.Cue
    // the panel's write: the fade with its duration replaced (`drawEditor` commits through `withAt`)
    do CueEditor.commit &state (withAt [] (FadeOut 3.0) state.Cue)
    Assert.Equal("FadeOut 3", describe state.Cue)
    Assert.Equal(1, List.length state.Editor.Undo.Applied)
    do Undo.undoHistory shared &state
    Assert.Equal(before, describe state.Cue)
    do Undo.redoHistory shared &state
    Assert.Equal("FadeOut 3", describe state.Cue)

[<Fact>]
let ``every kind of loop edit is one SetCue step`` () =
    let assertOne (cue: Cue) (edit: Cue -> Cue) =
        let mutable state = newState ()
        state.Cue <- cue
        let before = describe state.Cue
        do CueEditor.commit &state (edit state.Cue)
        Assert.Equal(1, List.length state.Editor.Undo.Applied)
        match state.Editor.Undo.Applied with
        | [ SetCue (previous, _) ] -> Assert.Equal(before, describe previous)
        | other -> Assert.Fail(sprintf "expected one SetCue step, got %A" other)

    // condition/count, body addition, body removal, body replacement
    assertOne (Loop(LoopCondition.Always, Wait 1.0)) (fun _ -> Loop(Times 3, Wait 1.0))
    assertOne (defaultOfKind "Island" "Loop") (fun cue -> fst (withAppendedChild [ 0 ] (Wait 1.0) cue))
    assertOne (Loop(LoopCondition.Always, Wait 1.0)) (fun cue -> withoutAt [ 0 ] cue)
    assertOne (Loop(LoopCondition.Always, Wait 1.0)) (fun cue -> withAt [ 0 ] (Wait 2.0) cue)

[<Fact>]
let ``a cue edit and a scene edit are undone in the reverse of the order they were made`` () =
    // SC-001: one undo covers the cue and the scene.
    let shared = sharedState ()
    let mutable state = newState ()
    state.Cue <- seqOf [ Exposit("a", Dialogue.Kind.Dialogue); Wait 1.0 ]
    let cueBefore = describe state.Cue

    // Step 1: the cue edit.
    do CueEditor.commit &state (withAt [ 0 ] (Exposit("b", Dialogue.Kind.Dialogue)) state.Cue)

    // Step 2: an actor transform. The actor is placed directly in the zone, its renderer left default.
    let zone = GameplayState.activeZone state
    let handle = zone.Actors.Add(placedActor "player")
    let ref' = actorRef handle.Index handle.Generation
    let before = transformIdentity
    let after = { transformIdentity with Position = Vector3.One }
    do Undo.commit shared &state (Command.Transform (state.ActiveZone, ref', before, after))
    Assert.Equal(after, (zone.Actors.Get handle).State.Base.Transform)

    // Undo twice: the transform first, the cue second.
    do Undo.undoHistory shared &state
    Assert.Equal(before, (zone.Actors.Get handle).State.Base.Transform)
    Assert.Equal("Seq[Exposit(b), Wait 1]", describe state.Cue) // the transform's undo leaves the cue alone
    do Undo.undoHistory shared &state
    Assert.Equal(cueBefore, describe state.Cue)

    // Redo twice: both re-applied in the order they were made.
    do Undo.redoHistory shared &state
    Assert.Equal("Seq[Exposit(b), Wait 1]", describe state.Cue)
    do Undo.redoHistory shared &state
    Assert.Equal(after, (zone.Actors.Get handle).State.Base.Transform)

[<Fact>]
let ``a cue step changes the cue and nothing else`` () =
    // FR-006: no active zone, no camera, no selection.
    let shared = sharedState ()
    let mutable state = newState ()
    state.Cue <- seqOf [ Exposit("a", Dialogue.Kind.Dialogue); Wait 1.0 ]
    do CueEditor.commit &state (withAt [ 0 ] (Exposit("b", Dialogue.Kind.Dialogue)) state.Cue)

    let zoneBefore = state.ActiveZone
    let cameraBefore = state.Camera
    state.Editor <- { state.Editor with CueSelection = Some [ 0 ] }

    do Undo.undoHistory shared &state
    Assert.Equal(zoneBefore, state.ActiveZone)
    Assert.Equal(cameraBefore, state.Camera)
    Assert.Equal<int list option>(Some [ 0 ], state.Editor.CueSelection)

[<Fact>]
let ``undo through the whole history returns the cue to where it started`` () =
    // SC-004, and a new edit after an undo clears the redo side.
    let shared = sharedState ()
    let mutable state = newState ()
    let cueAtStart = describe state.Cue
    let zoneAtStart = state.ActiveZone

    do CueEditor.commit &state (seqOf [ Wait 1.0 ])
    do CueEditor.commit &state (seqOf [ Wait 1.0; Exposit("a", Dialogue.Kind.Dialogue) ])
    let zone = GameplayState.activeZone state
    let handle = zone.Actors.Add(placedActor "player")
    do Undo.commit shared &state (Command.Transform (state.ActiveZone, actorRef handle.Index handle.Generation, transformIdentity, { transformIdentity with Position = Vector3.One }))

    while not (List.isEmpty state.Editor.Undo.Applied) do
        do Undo.undoHistory shared &state

    Assert.Equal(cueAtStart, describe state.Cue)
    Assert.Equal(zoneAtStart, state.ActiveZone)

    // A new edit after an undo is a new branch: what was taken back is no longer reachable.
    Assert.False(List.isEmpty state.Editor.Undo.Redo)
    do CueEditor.commit &state (seqOf [ Wait 2.0 ])
    Assert.True(List.isEmpty state.Editor.Undo.Redo)

[<Fact>]
let ``an undo with nothing applied is a no-op`` () =
    let shared = sharedState ()
    let mutable state = newState ()
    state.Cue <- seqOf [ Wait 1.0 ]
    let before = describe state.Cue

    do Undo.undoHistory shared &state
    Assert.Equal(before, describe state.Cue)
    do Undo.redoHistory shared &state
    Assert.Equal(before, describe state.Cue)

[<Fact>]
let ``a cue edit made before a zone move is still reachable after it`` () =
    // US1/AC4. A cue spans zones, so a cue edit survives a move exactly as a zone edit does: two cue edits
    // with a move between them come back in reverse, and the earlier one is reached only once the move is
    // stepped back — the same shape `specs/048`'s cross-zone case has, with the cue in it.
    let shared = sharedState ()
    let mutable state = newState ()
    state.Cue <- seqOf [ Exposit("a", Dialogue.Kind.Dialogue); Wait 1.0 ]
    let cueBefore = describe state.Cue

    do CueEditor.commit &state (withAt [ 0 ] (Exposit("b", Dialogue.Kind.Dialogue)) state.Cue) // cue edit A, in main
    let afterA = describe state.Cue
    do Undo.commit shared &state (ZoneAdd (GameplayState.startZone, "Island", Zone.newInstance ())) // a real move: the art room → the island
    Assert.Equal("Island", state.ActiveZone)
    do CueEditor.commit &state (withAt [ 0 ] (Exposit("c", Dialogue.Kind.Dialogue)) state.Cue) // cue edit B, in classroom
    let afterB = describe state.Cue
    Assert.NotEqual<string>(afterA, afterB)

    // B first, with classroom still on screen.
    do Undo.undoHistory shared &state
    Assert.Equal("Island", state.ActiveZone)
    Assert.Equal(afterA, describe state.Cue)

    // Then the move steps back, carrying the view to main — where A is now reachable.
    do Undo.undoHistory shared &state
    Assert.Equal(GameplayState.startZone, state.ActiveZone)
    Assert.Equal(afterA, describe state.Cue)

    // Then A itself.
    do Undo.undoHistory shared &state
    Assert.Equal(cueBefore, describe state.Cue)

// ══════ the panel has no undo of its own (spec 049: FR-003, SC-002) ══════

[<Fact>]
let ``a cue edit routes through the one history, which is its only stepper`` () =
    // The panel has no history of its own: `commit` pushes one `SetCue` step, and the one history's
    // steppers take it back and re-apply it. This is the behavioural form of "no undo control here".
    let mutable state = newState ()
    let shared = sharedState ()
    state.Cue <- seqOf [ Wait 1.0 ]
    do CueEditor.commit &state (seqOf [ Wait 2.0 ])
    match state.Editor.Undo.Applied with
    | [ SetCue _ ] -> ()
    | other -> Assert.Fail(sprintf "expected one SetCue step, got %A" other)

    do Undo.undoHistory shared &state
    Assert.Equal("Wait 1", describe state.Cue)
    do Undo.redoHistory shared &state
    Assert.Equal("Wait 2", describe state.Cue)

[<Fact>]
let ``a cue edit leaves the one history something to take back`` () =
    // US2/AC3: the Edit menu's and the shortcut's enabled state reads the one history, so a cue edit is visible
    // there — no second control is needed for it.
    let mutable state = newState ()
    Assert.True(List.isEmpty state.Editor.Undo.Applied)
    do CueEditor.commit &state (seqOf [ Wait 1.0 ])
    Assert.False(List.isEmpty state.Editor.Undo.Applied)
    Assert.True(List.isEmpty state.Editor.Undo.Redo)

// ══════ the Inspector's inline trigger-cue editor (spec 058) ══════

let private baseEntity (name: string) : Entity =
    { Name = name
      Transform = transformIdentity
      Enabled = true
      Visible = true
      Selectable = true
      Draggable = true }

[<Fact>]
let ``a trigger cue edit is one TriggerSet step and undo restores the before-cue`` () =
    // FR-008: the cue rides the trigger's own command, so it is one step recovered like any other trigger edit.
    let shared = sharedState ()
    let mutable state = newState ()
    let zone = GameplayState.activeZone state
    let ref = Zone.spawnTrigger zone (baseEntity "area")
    Assert.Equal(Cue.Fin, (Zone.tryTriggerAt zone ref).Value.State.Cues.Enter)

    let edited = seqOf [ Wait 1.0; Exposit("a", Dialogue.Kind.Dialogue) ]
    do Selection.updateTriggerRef shared &state ref (fun t -> { t with Cues = withEventCue Entity.Enter edited t.Cues })

    Assert.Equal(1, List.length state.Editor.Undo.Applied)
    match state.Editor.Undo.Applied with
    | [ TriggerSet (_, r, before, after) ] ->
        Assert.Equal<EntityRef>(ref, r)
        Assert.Equal(Cue.Fin, before.Cues.Enter)
        Assert.Equal("Seq[Wait 1, Exposit(a)]", describe after.Cues.Enter)
    | other -> Assert.Fail(sprintf "expected one TriggerSet step, got %A" other)

    do Undo.undoHistory shared &state
    Assert.Equal(Cue.Fin, (Zone.tryTriggerAt zone ref).Value.State.Cues.Enter)

[<Fact>]
let ``a trigger loop count edit is one TriggerSet step`` () =
    let shared = sharedState ()
    let mutable state = newState ()
    let zone = GameplayState.activeZone state
    let ref = Zone.spawnTrigger zone (baseEntity "area")
    let first = Loop(Times 3, Wait 1.0)
    let second = Loop(Times 5, Wait 1.0)

    do Selection.updateTriggerRef shared &state ref (fun t -> { t with Cues = withEventCue Entity.Enter first t.Cues })
    do Selection.updateTriggerRef shared &state ref (fun t -> { t with Cues = withEventCue Entity.Enter second t.Cues })

    match state.Editor.Undo.Applied with
    | TriggerSet (_, r, before, after) :: _ ->
        Assert.Equal<EntityRef>(ref, r)
        Assert.Equal(describe first, describe before.Cues.Enter)
        Assert.Equal(describe second, describe after.Cues.Enter)
    | other -> Assert.Fail(sprintf "expected a TriggerSet step, got %A" other)

    do Undo.undoHistory shared &state
    Assert.Equal(describe first, describe (Zone.tryTriggerAt zone ref).Value.State.Cues.Enter)

[<Fact>]
let ``the inline trigger editor resets when the selected trigger changes`` () =
    // FR-010: a node selection or text typed for one trigger is never applied to another.
    let shared = sharedState ()
    let mutable state = newState ()
    let zone = GameplayState.activeZone state
    let first = Zone.spawnTrigger zone (baseEntity "first")
    let second = Zone.spawnTrigger zone (baseEntity "second")

    state.Editor.TriggerCueEdits.[0] <-
        { state.Editor.TriggerCueEdits.[0] with Selection = Some [ 0 ]; TextPath = Some [ 0 ]; Editing = true }
    state.Editor.TriggerCueEdits.[1] <-
        { state.Editor.TriggerCueEdits.[1] with Selection = Some [ 1 ]; TextPath = Some [ 1 ]; Editing = true }
    state.Editor <- { state.Editor with TriggerCueRef = Some first }

    // The same trigger: nothing resets, and each event keeps its own state.
    do CueEditor.resetTriggerEditor &state first
    Assert.Equal<int list option>(Some [ 0 ], state.Editor.TriggerCueEdits.[0].Selection)
    Assert.Equal<int list option>(Some [ 1 ], state.Editor.TriggerCueEdits.[1].Selection)
    Assert.True state.Editor.TriggerCueEdits.[0].Editing
    Assert.True state.Editor.TriggerCueEdits.[1].Editing

    // A different trigger: all three event fields reset and re-point.
    do CueEditor.resetTriggerEditor &state second
    Assert.Equal<EntityRef option>(Some second, state.Editor.TriggerCueRef)
    for edit in state.Editor.TriggerCueEdits do
        Assert.Equal<int list option>(None, edit.Selection)
        Assert.Equal<int list option>(None, edit.TextPath)
        Assert.False edit.Editing
        Assert.Equal<int list option>(None, edit.TextPath2)
        Assert.False edit.TextEditing2
        Assert.Equal(EditorState.cueTextBufferSize, edit.TextBuffer.Length)

[<Fact>]
let ``the trigger inline editor keeps a selection and text buffer per event and apart from the Cue panel`` () =
    // FR-007, FR-008: the panel and all three event editors cannot share a selection or a buffer.
    let mutable state = newState ()
    // Distinct storage: writing one buffer leaves the others untouched.
    state.Editor.CueTextBuffer.[0] <- 1uy
    state.Editor.TriggerCueEdits.[0].TextBuffer.[0] <- 2uy
    state.Editor.TriggerCueEdits.[1].TextBuffer.[0] <- 3uy
    Assert.Equal(1uy, state.Editor.CueTextBuffer.[0])
    Assert.Equal(2uy, state.Editor.TriggerCueEdits.[0].TextBuffer.[0])
    Assert.Equal(3uy, state.Editor.TriggerCueEdits.[1].TextBuffer.[0])

    state.Editor <- { state.Editor with CueSelection = Some [ 0 ] }
    state.Editor.TriggerCueEdits.[0] <- { state.Editor.TriggerCueEdits.[0] with Selection = Some [ 1 ] }
    state.Editor.TriggerCueEdits.[1] <- { state.Editor.TriggerCueEdits.[1] with Selection = Some [ 2 ] }
    Assert.Equal<int list option>(Some [ 0 ], state.Editor.CueSelection)
    Assert.Equal<int list option>(Some [ 1 ], state.Editor.TriggerCueEdits.[0].Selection)
    Assert.Equal<int list option>(Some [ 2 ], state.Editor.TriggerCueEdits.[1].Selection)

[<Fact>]
let ``editing each trigger event cue is one TriggerSet step and leaves the other cues unchanged`` () =
    let shared = sharedState ()
    let mutable state = newState ()
    let zone = GameplayState.activeZone state
    let ref = Zone.spawnTrigger zone (baseEntity "area")
    let payload = Zone.captureTrigger zone ref
    do Zone.setTrigger
        zone
        ref
        { payload with Cues = { Enter = Wait 1.0; Exit = Print "exit"; Interact = Print "look" } }

    let editEvent (event: TriggerEvent) (cue: Cue) : unit =
        do Selection.updateTriggerRef shared &state ref (fun t -> { t with Cues = withEventCue event cue t.Cues })

    // Enter edit: only Enter changes, as one step.
    editEvent Entity.Enter (Wait 2.0)
    Assert.Equal(1, List.length state.Editor.Undo.Applied)
    match state.Editor.Undo.Applied with
    | [ TriggerSet (_, r, before, after) ] ->
        Assert.Equal<EntityRef>(ref, r)
        Assert.Equal("Wait 1", describe before.Cues.Enter)
        Assert.Equal("Wait 2", describe after.Cues.Enter)
        Assert.Equal("Print(exit)", describe after.Cues.Exit)
        Assert.Equal("Print(look)", describe after.Cues.Interact)
    | other -> Assert.Fail(sprintf "expected one TriggerSet step, got %A" other)

    // Exit edit: only Exit changes, as one step.
    editEvent Entity.Exit (Print "bye")
    Assert.Equal(2, List.length state.Editor.Undo.Applied)
    match state.Editor.Undo.Applied with
    | TriggerSet (_, _, _, after) :: _ ->
        Assert.Equal("Wait 2", describe after.Cues.Enter)
        Assert.Equal("Print(bye)", describe after.Cues.Exit)
        Assert.Equal("Print(look)", describe after.Cues.Interact)
    | other -> Assert.Fail(sprintf "expected a TriggerSet step, got %A" other)

    // Interact edit: only Interact changes, as one step; undo/redo walks that one event.
    editEvent Entity.Interact (Wait 3.0)
    Assert.Equal(3, List.length state.Editor.Undo.Applied)
    match state.Editor.Undo.Applied with
    | TriggerSet (_, _, _, after) :: _ ->
        Assert.Equal("Wait 2", describe after.Cues.Enter)
        Assert.Equal("Print(bye)", describe after.Cues.Exit)
        Assert.Equal("Wait 3", describe after.Cues.Interact)
    | other -> Assert.Fail(sprintf "expected a TriggerSet step, got %A" other)

    do Undo.undoHistory shared &state
    let undone = (Zone.tryTriggerAt zone ref).Value.State.Cues
    Assert.Equal("Wait 2", describe undone.Enter)
    Assert.Equal("Print(bye)", describe undone.Exit)
    Assert.Equal("Print(look)", describe undone.Interact)

    do Undo.redoHistory shared &state
    let redone = (Zone.tryTriggerAt zone ref).Value.State.Cues
    Assert.Equal("Wait 3", describe redone.Interact)

    // Clearing to Fin affects only the selected event.
    editEvent Entity.Enter Fin
    let cleared = (Zone.tryTriggerAt zone ref).Value.State.Cues
    Assert.Equal("Fin", describe cleared.Enter)
    Assert.Equal("Print(bye)", describe cleared.Exit)
    Assert.Equal("Wait 3", describe cleared.Interact)

[<Fact>]
let ``the blend, motion and player ops render, and their writes replace their fields`` () =
    let labelOf (cue: Cue) : string = (List.head (rows cue)).Label
    Assert.Equal("Animate: Jog in Island", labelOf (Animate("Island", "Aiko", "Jog", 1.0f, 1.0)))
    Assert.Equal("Cross fade animation: Idle -> Jog in Island", labelOf (CrossFadeAnimation("Island", "Aiko", "Idle", "Jog", 1.0f, 1.0)))
    Assert.Equal("Morph: Smile in Island", labelOf (Morph("Island", "Aiko", "Smile", 1.0f, 1.0)))
    Assert.Equal("Cross fade morph: A -> B in Island", labelOf (CrossFadeMorph("Island", "Aiko", "A", "B", 1.0f, 1.0)))
    Assert.Equal("Move actor: Aiko", labelOf (MoveActor("Aiko", "route", 3.5, "Jog", "Idle")))
    Assert.Equal("Rotate actor: Aiko", labelOf (RotateActor("Aiko", "door", 1.0)))
    Assert.Equal("Enable player: Aiko in Island", labelOf (EnablePlayer("Island", "Aiko")))
    Assert.Equal("Disable player: Aiko in Island", labelOf (DisablePlayer("Island", "Aiko")))

    // the actor chooser writes the name, keeping every other field (the place is preserved)
    Assert.Equal("Animate(Island,Akane,Jog,1)", describe (withActor "Akane" (Animate("Island", "Aiko", "Jog", 1.0f, 1.0))))
    Assert.Equal("DisablePlayer(Island,Akane)", describe (withActor "Akane" (DisablePlayer("Island", "Aiko"))))
    // the zone selector writes the place, keeping the actor and the rest (spec 075)
    Assert.Equal("Animate(start,Aiko,Jog,1)", describe (withPlace GameplayState.startZone (Animate("Island", "Aiko", "Jog", 1.0f, 1.0))))
    // two-field ops: the first text field and the second write independently
    Assert.Equal("CrossFadeAnimation(Island,Aiko,Walk,Jog,1)", describe (withText (CrossFadeAnimation("Island", "Aiko", "Idle", "Jog", 1.0f, 1.0)) "Walk"))
    Assert.Equal("CrossFadeAnimation(Island,Aiko,Idle,Walk,1)", describe (withText2 (CrossFadeAnimation("Island", "Aiko", "Idle", "Jog", 1.0f, 1.0)) "Walk"))
    Assert.Equal(ValueSome "Idle", textOf (CrossFadeAnimation("Island", "Aiko", "Idle", "Jog", 1.0f, 1.0)))
    Assert.Equal(ValueSome "Jog", textOf2 (CrossFadeAnimation("Island", "Aiko", "Idle", "Jog", 1.0f, 1.0)))
    // the move's path is the waypoint writer's, and its two clips are the two text fields
    Assert.Equal("MoveActor(Aiko,atrium)", describe (withWaypoint "atrium" (MoveActor("Aiko", "route", 3.5, "Jog", "Idle"))))
    Assert.Equal(ValueSome "Jog", textOf (MoveActor("Aiko", "route", 3.5, "Jog", "Idle")))
    Assert.Equal(ValueSome "Idle", textOf2 (MoveActor("Aiko", "route", 3.5, "Jog", "Idle")))
    Assert.Equal(ValueSome "Walk", textOf (withText (MoveActor("Aiko", "route", 3.5, "Jog", "Idle")) "Walk"))
    // the rotate op names a waypoint, not a text field
    Assert.Equal(ValueNone, textOf (RotateActor("Aiko", "door", 1.0)))
    Assert.Equal(ValueNone, textOf2 (RotateActor("Aiko", "door", 1.0)))
    Assert.Equal("RotateActor(Aiko,atrium,1)", describe (withWaypoint "atrium" (RotateActor("Aiko", "door", 1.0))))

[<Fact>]
let ``the trigger toggles and print render, and their writes replace their fields`` () =
    let labelOf (cue: Cue) : string = (List.head (rows cue)).Label
    let enable = EnableTrigger("Island", "door")
    Assert.Equal("Enable trigger: door in Island", labelOf enable)
    Assert.Equal("Disable trigger: gate in Island", labelOf (DisableTrigger("Island", "gate")))
    Assert.Equal("Print: chapter 1", labelOf (Print "chapter 1"))

    // the place chooser and the trigger-name chooser are separate writes; each keeps the rest
    Assert.Equal(sprintf "EnableTrigger(%s,door)" (GameplayState.startZone), describe (withPlace GameplayState.startZone enable))
    Assert.Equal("EnableTrigger(Island,atrium)", describe (withTrigger "atrium" enable))
    Assert.Equal(sprintf "DisableTrigger(%s,gate)" (GameplayState.startZone), describe (withPlace GameplayState.startZone (DisableTrigger("Island", "gate"))))
    Assert.Equal("DisableTrigger(Island,hall)", describe (withTrigger "hall" (DisableTrigger("Island", "gate"))))
    // the toggle carries no text field: its name is the trigger chooser's
    Assert.Equal(ValueNone, textOf enable)
    Assert.True(raises (fun () -> withTrigger "x" (Wait 1.0) |> ignore))
    Assert.True(raises (fun () -> withPlace GameplayState.startZone (Print "x") |> ignore))

    // print is a plain text field, and its kind round-trips
    Assert.Equal(ValueSome "chapter 1", textOf (Print "chapter 1"))
    Assert.Equal("Print(intro)", describe (withText (Print "chapter 1") "intro"))

[<Fact>]
let ``the combo filter matches case-insensitive substrings, and an empty filter offers all`` () =
    Assert.True(matches "" "Jog")      // no filter: every option
    Assert.True(matches "jo" "Jog")     // substring
    Assert.True(matches "OG" "Jog")     // case-insensitive
    Assert.True(matches "Jog" "Jog")    // the whole name
    Assert.False(matches "xyz" "Jog")   // no match


[<Fact>]
let ``a chosen kind defaults its place to the given default place`` () =
    // every place-carrying kind takes the place the panel passes (the active zone, spec 075 FR-007)
    for kind in [ "Set zone"; "Remove zone"; "Add actor"; "Remove actor"
                  "Enable player"; "Disable player"; "Enable trigger"; "Disable trigger"
                  "Animate"; "Cross fade animation"; "Morph"; "Cross fade morph"; "Set camera"; "Fly camera" ] do
        match placeOf (defaultOfKind "Island" kind) with
        | ValueSome place -> Assert.Equal("Island", place)
        | ValueNone -> Assert.Fail (sprintf "kind '%s' should carry the default place" kind)
    // a place-less op does not
    Assert.Equal(ValueNone, placeOf (defaultOfKind "Island" "Wait"))
    Assert.Equal(ValueNone, placeOf (defaultOfKind "Island" "Move actor"))
    Assert.Equal(ValueNone, placeOf (defaultOfKind "Island" "Rotate actor"))

[<Fact>]
let ``morph choosers include all high-index manual names and exclude automatic controls`` () =
    let asset = TestSupport.mixedAsset ()
    let m = Option.get asset.Morphs
    let prefix = { m with Names = Array.append [| "Fit" |] (Array.init 127 (sprintf "M%d")); Count = 128 }
    let assets = TestSupport.managerWith ["aiko", { asset with Morphs = Some prefix }] [] []
    let _, names = CueEditor.assetNamesOfAsset assets "aiko"
    Assert.Equal(127, names.Length)
    Assert.Equal("M126", List.last names)
    Assert.DoesNotContain("Fit", names)
    let manualOnly = { m with Names = Array.init 128 (sprintf "M%d"); Count = 128; Playback = None }
    let assets2 = TestSupport.managerWith ["aiko", { asset with Morphs = Some manualOnly }] [] []
    let _, names2 = CueEditor.assetNamesOfAsset assets2 "aiko"
    Assert.Equal(128, names2.Length)
    Assert.Equal("M127", List.last names2)

[<Fact>]
let ``both morph choosers offer only manual controls and preserve clips`` () =
    let asset = TestSupport.mixedAsset ()
    let m = Option.get asset.Morphs
    for morphs, expected in [m,["Smile"]; {m with Names = [|"Fit"|]; Count = 1},[]; {m with Playback = None},["Fit";"Smile"]] do
        let assets = TestSupport.managerWith ["aiko",{asset with Morphs = Some morphs}] [] []
        let clips, names = CueEditor.assetNamesOfAsset assets "aiko"
        Assert.Equal<string list>(["Idle";"Sit"],clips)
        Assert.Equal<string list>(expected,names)

// ══════ part-motion cue kinds (spec 122 US4) ══════

[<Fact>]
let ``part motion kinds default, label and write their layer part openness and duration`` () =
    // defaults: the place is the panel's default zone, layer and part start blank, duration 1s, openness 0.5
    Assert.Equal(OpenPart("Island", "", "", 1.0), defaultOfKind "Island" "Open part")
    Assert.Equal(ClosePart("Island", "", "", 1.0), defaultOfKind "Island" "Close part")
    Assert.Equal(SetPartOpenness("Island", "", "", 0.5, 1.0), defaultOfKind "Island" "Set part openness")
    for kind in [ "Open part"; "Close part"; "Set part openness" ] do
        let cue = defaultOfKind "Island" kind
        Assert.Equal(ValueSome "Island", placeOf cue)
        Assert.Equal<Cue list>([], children cue)
        Assert.False(executing cue)
        Assert.Equal(ValueNone, textOf cue)
        Assert.Equal(ValueNone, textOf2 cue)
        Assert.Equal(kind, kindName cue)

    // rows label the layer, part and numbers; authored ops are editable
    let labelOf (cue: Cue) : string = (List.head (rows cue)).Label
    Assert.Equal("Open part hall/door 1.5", labelOf (OpenPart("Island", "hall", "door", 1.5)))
    Assert.Equal("Close part hall/door 1", labelOf (ClosePart("Island", "hall", "door", 1.0)))
    Assert.Equal("Set part openness hall/door 0.5 2", labelOf (SetPartOpenness("Island", "hall", "door", 0.5, 2.0)))
    Assert.Equal<int list list>([], lockedPaths (OpenPart("Island", "hall", "door", 1.0)))

    // the layer and part choosers replace exactly their field and keep the rest
    let opening = OpenPart("Island", "hall", "door", 1.5)
    Assert.Equal("OpenPart(start,hall,door,1.5)", describe (withPlace "start" opening))
    Assert.Equal("OpenPart(Island,room,door,1.5)", describe (withLayer "room" opening))
    Assert.Equal("OpenPart(Island,hall,gate,1.5)", describe (withPart "gate" opening))
    let setting = SetPartOpenness("Island", "hall", "door", 0.5, 2.0)
    Assert.Equal("SetPartOpenness(Island,room,door,0.5,2)", describe (withLayer "room" setting))
    Assert.Equal("SetPartOpenness(Island,hall,gate,0.5,2)", describe (withPart "gate" setting))
    Assert.True(raises (fun () -> withLayer "room" (Wait 1.0) |> ignore))
    Assert.True(raises (fun () -> withPart "door" (Wait 1.0) |> ignore))

    // the numeric editor's commits write the duration and the bounded openness
    Assert.Equal("OpenPart(Island,hall,door,2.5)", describe (withAt [] (OpenPart("Island", "hall", "door", 2.5)) opening))
    Assert.Equal("ClosePart(Island,hall,door,3)", describe (withAt [] (ClosePart("Island", "hall", "door", 3.0)) (ClosePart("Island", "hall", "door", 1.0))))
    Assert.Equal("SetPartOpenness(Island,hall,door,0.75,2)", describe (withAt [] (SetPartOpenness("Island", "hall", "door", 0.75, 2.0)) setting))
    Assert.Equal("SetPartOpenness(Island,hall,door,0.5,3)", describe (withAt [] (SetPartOpenness("Island", "hall", "door", 0.5, 3.0)) setting))

[<Fact>]
let ``a running part motion is a locked leaf that reads as the op it came from`` () =
    let running = PartMotionState("Open part", "Island", 42UL)
    let rs = rows running
    Assert.Equal(1, List.length rs)
    Assert.Equal("Open part", (List.head rs).Label)
    Assert.True((List.head rs).Locked)
    Assert.Equal<int list list>([ [] ], lockedPaths running)
    Assert.Equal("Open part", kindName running)
    Assert.True(executing running)
    Assert.Equal<Cue list>([], children running)
    Assert.Equal(ValueSome "Island", placeOf running)
    Assert.Equal(ValueNone, textOf running)
    Assert.Equal("Close part", kindName (PartMotionState("Close part", "Island", 7UL)))
    Assert.Equal("Set part openness", kindName (PartMotionState("Set part openness", "Island", 9UL)))
    Assert.Equal("PartMotionState(Open part,start,42)", describe (withPlace "start" running))
    Assert.True(raises (fun () -> withLayer "room" running |> ignore))
    Assert.True(raises (fun () -> withPart "door" running |> ignore))
