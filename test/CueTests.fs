module CueTests

// The cue engine, asserted headlessly (spec 046): the three stories, the edge cases, the two allocation
// properties (FR-012) and the two bounded-shape properties (FR-011).
//
// A cue's *walk* is asserted on the value itself (`advance`); its *effects* against a `GameplayState`
// built the way `GameplayStateTests` builds one — `Unchecked.defaultof` for the GPU pieces, a device-free
// asset manager. Nothing here opens a window, a GPU or a device.

open Xunit
open System
open System.Collections.Generic
open System.Numerics
open Prime
open Cue
open CueEngine
open Entity
open TestSupport

// The zones these tests name (spec 079: a zone is a string).
let private mainPlace : string = GameplayState.startZone
let private atriumPlace : string = "ArtRoom Evening"
let private classroomPlace : string = "Island"

// ── Headless fixtures ──

let private sharedState () : SharedState.SharedState =
    TestSupport.headlessShared ()

let private newState () : GameplayState.GameplayState =
    TestSupport.headlessState ()

let private withCue (cue: Cue) : GameplayState.GameplayState =
    let mutable state = newState ()
    state.Cue <- cue
    state



/// A waypoint named `name` at `position`, facing `rotation`, in the state's active zone.
let private placeWaypoint (state: GameplayState.GameplayState) (name: string) (position: Vector3) (rotation: Quaternion) : EntityRef =
    let zone = GameplayState.activeZone state
    let entity : Entity =
        { Name = name
          Transform = { transformIdentity with Position = position; Rotation = rotation }
          Enabled = true
          Visible = true
          Selectable = true
          Draggable = true }
    Zone.spawnWaypoint zone entity

// A shared state whose manager holds one **resident** environment asset, so a load or a request on it
// touches the LRU and never opens the async pool (no device, no threads), and whose registry can be given
// a template for a place. Enough to exercise the cue's add-and-stream and preload paths headlessly.
let private residentShared () : SharedState.SharedState =
    headlessSharedWith (managerWith [] [] [ "room", roomAsset () ])



/// The nodes actually in flight. The queue behind a sequence's current op is data, not live nodes, so a
/// long cue costs no more than a short one.
let rec private liveCount (cue: Cue) : int =
    match cue with
    | Fin -> 0
    | Sequence (current, _) -> 1 + liveCount current
    | Parallel (l, r) -> 1 + liveCount l + liveCount r
    | Fork c -> 1 + liveCount c
    | _ -> 1


// ══════ Story 1 — a cue runs as written, and shrinks to Fin ══════

[<Fact>]
let ``a sequence runs each op at the step the cue asks for`` () =
    let shared = sharedState ()
    let mutable state = withCue (seqOf [ Wait 2.0; Exposit("hello", Dialogue.Kind.Dialogue); Wait 1.0 ])

    tick shared &state 0.0
    tick shared &state 1.0
    Assert.False state.Dialogue.Shown
    Assert.Equal("Seq[Wait 2, Exposit(hello), Wait 1]", describe state.Cue)

    // t=2: the wait ends, the instant op runs in the same step, the child after it begins
    tick shared &state 2.0
    Assert.True state.Dialogue.Shown
    Assert.Equal("hello", state.Dialogue.Text)
    Assert.Equal("Seq[Wait 1]", describe state.Cue)

    // t=3: over — not later, and not early
    tick shared &state 3.0
    Assert.Equal("Fin", describe state.Cue)

[<Fact>]
let ``two branches run at once and the point is Fin only when both have`` () =
    let shared = sharedState ()
    let mutable state = withCue (Parallel(Wait 1.0, Wait 2.0))

    tick shared &state 0.0
    Assert.Equal("Par(Wait 1, Wait 2)", describe state.Cue)

    tick shared &state 1.0
    Assert.Equal("Wait 2", describe state.Cue) // the early branch is gone, the cue is not over

    tick shared &state 2.0
    Assert.Equal("Fin", describe state.Cue)

[<Fact>]
let ``a cue of no-progress ops is Fin within one step`` () =
    let shared = sharedState ()
    let mutable state = withCue (seqOf [ Exposit("a", Dialogue.Kind.Dialogue); Exposit("b", Dialogue.Kind.Dialogue) ])
    tick shared &state 0.0
    Assert.Equal("Fin", describe state.Cue)
    Assert.Equal("b", state.Dialogue.Text)

// ══════ Story 1 (spec 057) — an exposit presents a line, however it is spoken ══════

[<Fact>]
let ``an exposit writes the authored text and kind, for each presentation`` () =
    let shared = sharedState ()
    // a plain dialogue line
    let mutable plain = withCue (Exposit("hello", Dialogue.Kind.Dialogue))
    tick shared &plain 0.0
    Assert.True plain.Dialogue.Shown
    Assert.Equal(Dialogue.Kind.Dialogue, plain.Dialogue.Kind)
    Assert.Equal("hello", plain.Dialogue.Text)

    // a thought
    let mutable thought = withCue (Exposit("...", Dialogue.Kind.Thought))
    tick shared &thought 0.0
    Assert.Equal(Dialogue.Kind.Thought, thought.Dialogue.Kind)
    Assert.Equal("...", thought.Dialogue.Text)

    // a portrait line, carrying its speaker and expression
    let portrait = Dialogue.Kind.PortraitDialogue("Akane", Dialogue.Emotion.Happy)
    let mutable spoken = withCue (Exposit("You're late.", portrait))
    tick shared &spoken 0.0
    Assert.Equal(portrait, spoken.Dialogue.Kind)
    Assert.Equal("You're late.", spoken.Dialogue.Text)

[<Fact>]
let ``an exposit costs no time and a later one replaces it`` () =
    let shared = sharedState ()
    let second = Dialogue.Kind.PortraitDialogue("Yuki", Dialogue.Emotion.Sad)
    let mutable state = withCue (seqOf [ Exposit("first", Dialogue.Kind.Dialogue); Exposit("second", second) ])
    tick shared &state 0.0
    Assert.Equal("Fin", describe state.Cue) // both ran in the one step
    Assert.Equal("second", state.Dialogue.Text)
    Assert.Equal(second, state.Dialogue.Kind)

// ══════ Story 2 (spec 057) — an unresolved portrait is an expected miss ══════

[<Fact>]
let ``a portrait line whose speaker is unbound is written and does not block`` () =
    let shared = sharedState ()
    // `shared` binds no cast member and loads no asset, so the portrait cannot resolve: the view will leave
    // it undrawn and the panel will explain (`specs/038`). The op itself still writes the line and the run
    // continues — authoring a line before its art is bound must not break a cue.
    let portrait = Dialogue.Kind.PortraitDialogue("Akane", Dialogue.Emotion.Neutral)
    let mutable state = withCue (seqOf [ Exposit("...", portrait); Wait 1.0 ])
    tick shared &state 0.0
    Assert.Equal(portrait, state.Dialogue.Kind) // the op succeeded
    Assert.Equal("Seq[Wait 1]", describe state.Cue) // and the cue advanced past it

// ══════ Story 2 (spec 097) — a cue writes a line and moves on, waits for it, or closes it ══════

/// What a line the cue wrote should hold: shown at `shownAt` with the authored conditions.
let private assertLine (text: string) (endings: Set<Dialogue.Ending>) (timeout: float voption) (shownAt: float) (line: Dialogue.Dialogue) : unit =
    Assert.True line.Shown
    Assert.Equal(text, line.Text)
    Assert.Equal<Dialogue.Ending list>(Set.toList endings, Set.toList line.Endings)
    Assert.Equal<float voption>(timeout, line.Timeout)
    Assert.Equal(shownAt, line.ShownAt)

[<Fact>]
let ``an exposit writes the cue-managed line at the moment it is reached`` () =
    let shared = sharedState ()
    let mutable state = withCue (seqOf [ Wait 1.0; Exposit("hello", Dialogue.Kind.Dialogue) ])
    tick shared &state 0.0
    Assert.False state.Dialogue.Shown

    tick shared &state 1.0
    assertLine "hello" Set.empty ValueNone 1.0 state.Dialogue
    Assert.Equal("Fin", describe state.Cue)

[<Fact>]
let ``an exposit with writes any ending set and costs no time`` () =
    let shared = sharedState ()
    let nonWaiting =
        [ Set.empty, ValueNone
          Set.singleton Dialogue.ByPlayer, ValueNone
          Set.singleton Dialogue.ByTimeout, ValueSome 2.5
          Set.ofList [ Dialogue.ByPlayer; Dialogue.ByTimeout ], ValueSome 2.5 ]

    for (endings, timeout) in nonWaiting do
        let mutable state = withCue (ExpositWith("hi", Dialogue.Kind.Thought, endings, timeout))
        tick shared &state 4.0
        assertLine "hi" endings timeout 4.0 state.Dialogue
        Assert.Equal("Fin", describe state.Cue) // no progress of its own, so it is consumed by the step

[<Fact>]
let ``a waiting exposit holds the cue until the line goes`` () =
    let shared = sharedState ()
    let mutable state = withCue (ExpositWait("hi", Dialogue.Kind.Dialogue, Set.singleton Dialogue.ByPlayer, ValueNone))
    tick shared &state 0.0
    assertLine "hi" (Set.singleton Dialogue.ByPlayer) ValueNone 0.0 state.Dialogue
    Assert.Equal("ExpositWait(hi,player)", describe state.Cue)

    // the authored op became its run state, and the line stays while it is shown
    tick shared &state 5.0
    Assert.Equal("ExpositWait(hi,player)", describe state.Cue)

    do Systems.updateDialogue true false 5.0 &state.Dialogue
    tick shared &state 6.0
    Assert.Equal("Fin", describe state.Cue)

[<Fact>]
let ``a waiting sequence advances to its next line on the tick the current line ends`` () =
    let shared = sharedState ()
    // the dialogue tick runs before the cue tick in the play frame, so a close observed in this
    // frame's updateDialogue lets the waiting op complete and the next line begin in the same tick
    let cases =
        [ Set.singleton Dialogue.ByPlayer, ValueNone, 0.0, true
          Set.singleton Dialogue.ByTimeout, ValueSome 2.0, 2.0, false
          Set.ofList [ Dialogue.ByPlayer; Dialogue.ByTimeout ], ValueSome 2.0, 2.0, false ]

    for (endings, timeout, closeAt, press) in cases do
        let mutable state =
            withCue (seqOf [ ExpositWait("one", Dialogue.Kind.Dialogue, endings, timeout)
                             ExpositWait("two", Dialogue.Kind.Dialogue, Set.empty, ValueNone) ])
        tick shared &state 0.0
        assertLine "one" endings timeout 0.0 state.Dialogue

        do Systems.updateDialogue press false closeAt &state.Dialogue
        Assert.False state.Dialogue.Shown

        tick shared &state closeAt
        assertLine "two" Set.empty ValueNone closeAt state.Dialogue
        Assert.Equal("Seq[ExpositWait(two,cue)]", describe state.Cue)

[<Fact>]
let ``a waiting cue-managed line ignores the player and waits for an explicit close`` () =
    let shared = sharedState ()
    let mutable state = withCue (ExpositWait("hi", Dialogue.Kind.Dialogue, Set.empty, ValueNone))
    tick shared &state 0.0

    // the empty set has no runtime condition: the dismiss edge leaves both the line and the wait alone
    do Systems.updateDialogue true false 1.0 &state.Dialogue
    tick shared &state 1.0
    assertLine "hi" Set.empty ValueNone 0.0 state.Dialogue
    Assert.Equal("ExpositWait(hi,cue)", describe state.Cue)

    // the cue's own close is its closer, and the waiting op observes it on the next step
    state.Cue <- forkInto CloseExposition state.Cue
    tick shared &state 2.0
    Assert.False state.Dialogue.Shown
    tick shared &state 3.0
    Assert.Equal("Fin", describe state.Cue)

[<Fact>]
let ``a close exposition op clears a line whatever its runtime conditions are`` () =
    let shared = sharedState ()
    let lines =
        [ Set.empty, ValueNone
          Set.singleton Dialogue.ByPlayer, ValueNone
          Set.singleton Dialogue.ByTimeout, ValueSome 100.0 ]

    for (endings, timeout) in lines do
        let mutable state = withCue (ExpositWith("hi", Dialogue.Kind.Dialogue, endings, timeout))
        tick shared &state 0.0
        Assert.True state.Dialogue.Shown

        state.Cue <- CloseExposition
        tick shared &state 0.5
        Assert.False state.Dialogue.Shown
        Assert.Equal("Fin", describe state.Cue)

[<Fact>]
let ``a replacement line keeps the waiting op waiting`` () =
    let shared = sharedState ()
    // the wait is "the screen line is gone", not a line identity: a later write replaces `first` and the
    // waiting op is still waiting on the replacement
    let mutable state = withCue (Parallel(ExpositWait("first", Dialogue.Kind.Dialogue, Set.empty, ValueNone),
                                          ExpositWith("second", Dialogue.Kind.Dialogue, Set.empty, ValueNone)))
    tick shared &state 0.0
    assertLine "second" Set.empty ValueNone 0.0 state.Dialogue
    Assert.Equal("ExpositWait(first,cue)", describe state.Cue)

    tick shared &state 1.0
    Assert.Equal("ExpositWait(first,cue)", describe state.Cue) // the replacement did not release it

    state.Cue <- forkInto CloseExposition state.Cue
    tick shared &state 2.0
    tick shared &state 3.0
    Assert.Equal("Fin", describe state.Cue)

[<Fact>]
let ``a parallel close before the waiting branch is consumed before the line exists`` () =
    let shared = sharedState ()
    // `stepParallel` advances the left side first: a close on the left clears whatever was there, then the
    // waiting op writes its line — so the line is shown and the wait continues
    let mutable state = withCue (Parallel(CloseExposition, ExpositWait("hi", Dialogue.Kind.Dialogue, Set.empty, ValueNone)))
    tick shared &state 0.0
    Assert.True state.Dialogue.Shown
    Assert.Equal("ExpositWait(hi,cue)", describe state.Cue)

    tick shared &state 1.0
    Assert.Equal("ExpositWait(hi,cue)", describe state.Cue)

[<Fact>]
let ``a parallel close after the waiting branch clears the line in the same tick, and the wait ends next tick`` () =
    let shared = sharedState ()
    // the other order: the wait writes the line, then the close clears it in the same step. The waiting op
    // already answered for this tick, so it observes the clear on the next one.
    let mutable state = withCue (Parallel(ExpositWait("hi", Dialogue.Kind.Dialogue, Set.empty, ValueNone), CloseExposition))
    tick shared &state 0.0
    Assert.False state.Dialogue.Shown
    Assert.Equal("ExpositWait(hi,cue)", describe state.Cue)

    tick shared &state 1.0
    Assert.Equal("Fin", describe state.Cue)

[<Fact>]
let ``a timed non-waiting line still clears after the cue is Fin`` () =
    let shared = sharedState ()
    // the timer is screen state, not cue state: the cue is over, and the line still ends on its own
    let mutable state = withCue (ExpositWith("bye", Dialogue.Kind.Dialogue, Set.singleton Dialogue.ByTimeout, ValueSome 2.0))
    tick shared &state 0.0
    Assert.Equal("Fin", describe state.Cue)
    Assert.True state.Dialogue.Shown

    do Systems.updateDialogue false false 1.999 &state.Dialogue
    Assert.True state.Dialogue.Shown

    do Systems.updateDialogue false false 2.0 &state.Dialogue
    Assert.False state.Dialogue.Shown

[<Fact>]
let ``an idle waiting exposit allocates nothing per tick`` () =
    let shared = sharedState ()
    let mutable state = withCue (ExpositWait("hi", Dialogue.Kind.Dialogue, Set.singleton Dialogue.ByPlayer, ValueNone))
    tick shared &state 0.0
    for _ in 1 .. 50 do tick shared &state 0.5

    assertAllocatesNothing 50 2000 (fun () -> tick shared &state 0.5)


[<Fact>]
let ``the dialogue tick with a closed or cue-managed line allocates nothing`` () =
    let shared = sharedState ()
    let closed = { Dialogue.empty with Shown = false; Endings = Set.empty }
    let mutable line = closed
    assertAllocatesNothing 100 2000 (fun () -> Systems.updateDialogue false false 1.0 &line)

    let cueManaged = { Dialogue.empty with Shown = true; Endings = Set.empty }
    let mutable kept = cueManaged
    assertAllocatesNothing 100 2000 (fun () -> Systems.updateDialogue true false 1.0 &kept)

[<Fact>]
let ``an authored Fin in a sequence is skipped rather than stopping it`` () =
    let shared = sharedState ()
    // `Fin` means "nothing to run", so a `Fin` written into a queue is a *hole* the walk carries past in the
    // same step — it does not terminate the sequence. (The type system cannot say "terminal, and last", so
    // this is a rule about the walk rather than a rule the type enforces: FR-017.)
    let mutable state = withCue (seqOf [ Fin; Exposit("x", Dialogue.Kind.Dialogue); Fin; Wait 0.0 ])
    tick shared &state 0.0 // one tick consumes the whole run: the holes are skipped, the wait is over at once
    Assert.True state.Dialogue.Shown
    Assert.Equal("x", state.Dialogue.Text)
    Assert.Equal("Fin", describe state.Cue)

    // and a queue whose front is `Fin` pulls the op behind it in the same step
    let mutable state2 = withCue (Sequence(Wait 1.0, FDeque.ofList [ Fin; Exposit("after", Dialogue.Kind.Dialogue) ]))
    tick shared &state2 0.0
    Assert.Equal("Seq[Wait 1, Fin, Exposit(after)]", describe state2.Cue) // the wait is in flight, the hole waits behind it
    Assert.False state2.Dialogue.Shown
    tick shared &state2 1.0
    Assert.Equal("after", state2.Dialogue.Text) // the `Fin` was skipped, not blocked on
    Assert.Equal("Fin", describe state2.Cue)

[<Fact>]
let ``Fin stays Fin`` () =
    let shared = sharedState ()
    let mutable state = withCue (seqOf [ Wait 1.0 ])
    tick shared &state 0.0
    tick shared &state 1.0
    Assert.Equal("Fin", describe state.Cue)

    tick shared &state 5.0
    Assert.Equal("Fin", describe state.Cue)

[<Fact>]
let ``the same authored value can be run again from the start`` () =
    let shared = sharedState ()
    let cue = seqOf [ Wait 2.0; Exposit("again", Dialogue.Kind.Dialogue); Wait 1.0 ]

    let run () =
        let mutable state = withCue cue
        let labels = ResizeArray<string>()
        for t in 0.0 .. 3.0 do
            tick shared &state t
            labels.Add(describe state.Cue)
        labels, state.Dialogue.Text

    let (labels1, text1) = run ()
    let (labels2, text2) = run ()
    Assert.Equal<string list>(List.ofSeq labels1, List.ofSeq labels2)
    Assert.Equal("again", text1)
    Assert.Equal(text1, text2)

[<Fact>]
let ``two runs of the same cue against the same clock agree after every step`` () =
    let shared = sharedState ()
    let cue = seqOf [ Wait 2.0; Exposit("hi", Dialogue.Kind.Dialogue); Wait 1.0; SetZone mainPlace ]
    let mutable a = withCue cue
    let mutable b = withCue cue

    for t in 0.0 .. 0.5 .. 4.0 do
        tick shared &a t
        tick shared &b t
        Assert.Equal(describe a.Cue, describe b.Cue)
        Assert.Equal(a.Dialogue.Text, b.Dialogue.Text)
        Assert.Equal(a.ActiveZone, b.ActiveZone)

// ══════ Story 1 (spec 054) — the camera snaps from a named waypoint ══════

[<Fact>]
let ``a set camera op frames from its waypoint and costs no time`` () =
    let shared = sharedState ()
    let mutable state = newState ()
    // the waypoint's arrow faces +X: `-UnitZ` rotated -90° about +Y (the Viewport arrow convention)
    let rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, -MathF.PI / 2.0f)
    do ignore (placeWaypoint state "balcony" (Vector3(4.0f, 5.0f, 6.0f)) rotation)
    state.Cue <- seqOf [ SetCamera(mainPlace, "balcony"); Exposit("after", Dialogue.Kind.Dialogue) ]

    tick shared &state 0.0

    Assert.Equal(Vector3(4.0f, 5.0f, 6.0f), state.Camera.Position)
    // the camera looks the way the arrow points, not the other way (`-UnitZ`, not `UnitZ`)
    let arrow = Vector3.Transform(-Vector3.UnitZ, rotation)
    let expected = Vector3(4.0f, 5.0f, 6.0f) + arrow * 3.5f
    Assert.True((state.Camera.Target - expected).Length() < 0.001f, sprintf "look target: expected %A, got %A" expected state.Camera.Target)
    Assert.True state.Dialogue.Shown // the op costs no time: the next op ran in the same step
    Assert.Equal("Fin", describe state.Cue)

[<Fact>]
let ``a set camera op with no such waypoint performs nothing`` () =
    let shared = sharedState ()
    let mutable state = newState ()
    let before = state.Camera.Position
    let performsNothing (cue: Cue) =
        state.Cue <- cue
        do tick shared &state 0.0
        Assert.Equal(before, state.Camera.Position)
        Assert.True(state.Cue.IsFin, "the op costs no time, so the cue finishes")
    do performsNothing (SetCamera(mainPlace, "nope"))
    do performsNothing (SetCamera(mainPlace, ""))

[<Fact>]
let ``a set camera op resolves names only in the named place`` () =
    let shared = sharedState ()
    let mutable state = newState ()
    GameplayState.addZone shared &state atriumPlace // atrium is now active
    do ignore (placeWaypoint state "arch" Vector3.Zero Quaternion.Identity)
    GameplayState.switchZone shared &state mainPlace

    // naming the active place, which holds no 'arch', performs nothing
    let before = state.Camera.Position
    state.Cue <- SetCamera(mainPlace, "arch")
    do tick shared &state 0.0
    Assert.Equal(before, state.Camera.Position)

    // naming the place that holds it frames from it (spec 075)
    state.Cue <- SetCamera(atriumPlace, "arch")
    tick shared &state 0.0
    Assert.Equal(Vector3.Zero, state.Camera.Position)

// ══════ Story 2 (spec 054) — the camera flies along a named chain ══════

[<Fact>]
let ``a fly camera op travels its chain and lands on the last waypoint`` () =
    let shared = sharedState ()
    let mutable state = newState ()
    let zone = GameplayState.activeZone state
    let a = placeWaypoint state "a" (Vector3(0.0f, 0.0f, 0.0f)) Quaternion.Identity
    let b = placeWaypoint state "b" (Vector3(3.0f, 0.0f, 0.0f)) Quaternion.Identity
    let c = placeWaypoint state "c" (Vector3(6.0f, 0.0f, 0.0f)) Quaternion.Identity
    do Zone.setWaypointNext zone a (Some b)
    do Zone.setWaypointNext zone b (Some c)

    state.Cue <- FlyCamera(mainPlace, "a", 1.0) // collinear 0..6 at speed 1: duration 6

    tick shared &state 0.0
    Assert.Equal(Vector3(0.0f, 0.0f, 0.0f), state.Camera.Position) // cut to the path start

    tick shared &state 3.0
    Assert.True(abs (state.Camera.Position.X - 3.0f) < 0.1f, sprintf "expected mid-path, got %A" state.Camera.Position)

    tick shared &state 6.0
    Assert.Equal(Vector3(6.0f, 0.0f, 0.0f), state.Camera.Position)
    Assert.Equal("Fin", describe state.Cue)

[<Fact>]
let ``a flight is pinned to the path it resolved`` () =
    let shared = sharedState ()
    let mutable state = newState ()
    let zone = GameplayState.activeZone state
    let a = placeWaypoint state "a" (Vector3(0.0f, 0.0f, 0.0f)) Quaternion.Identity
    let b = placeWaypoint state "b" (Vector3(4.0f, 0.0f, 0.0f)) Quaternion.Identity
    do Zone.setWaypointNext zone a (Some b)

    state.Cue <- FlyCamera(mainPlace, "a", 1.0)
    tick shared &state 0.0
    do Zone.removeWaypoint zone b // the end waypoint goes while the camera flies
    tick shared &state 5.0
    Assert.Equal(Vector3(4.0f, 0.0f, 0.0f), state.Camera.Position)
    Assert.Equal("Fin", describe state.Cue)

[<Fact>]
let ``a fly camera op with a bad path or speed performs nothing`` () =
    let shared = sharedState ()
    let mutable state = newState ()
    do ignore (placeWaypoint state "solo" Vector3.Zero Quaternion.Identity)
    let before = state.Camera.Position
    let performsNothing (cue: Cue) =
        state.Cue <- cue
        do tick shared &state 0.0
        Assert.Equal(before, state.Camera.Position)
    do performsNothing (FlyCamera(mainPlace, "nope", 1.0))    // no such waypoint
    do performsNothing (FlyCamera(mainPlace, "solo", 1.0))    // a chain of one
    do performsNothing (FlyCamera(mainPlace, "solo", 0.0))    // speed is not positive
    do performsNothing (FlyCamera(mainPlace, "solo", -1.0))

[<Fact>]
let ``a cyclic chain terminates`` () =
    let shared = sharedState ()
    let mutable state = newState ()
    let zone = GameplayState.activeZone state
    let a = placeWaypoint state "a" (Vector3(0.0f, 0.0f, 0.0f)) Quaternion.Identity
    let b = placeWaypoint state "b" (Vector3(2.0f, 0.0f, 0.0f)) Quaternion.Identity
    do Zone.setWaypointNext zone a (Some b)
    do Zone.setWaypointNext zone b (Some a) // a -> b -> a

    state.Cue <- FlyCamera(mainPlace, "a", 1.0)
    tick shared &state 0.0
    tick shared &state 100.0
    Assert.True(state.Cue.IsFin, "a cyclic chain must terminate rather than loop")

[<Fact>]
let ``a flight in progress allocates nothing per tick`` () =
    let shared = sharedState ()
    let mutable state = newState ()
    let zone = GameplayState.activeZone state
    let a = placeWaypoint state "a" (Vector3(0.0f, 0.0f, 0.0f)) Quaternion.Identity
    let b = placeWaypoint state "b" (Vector3(1000.0f, 0.0f, 0.0f)) Quaternion.Identity
    do Zone.setWaypointNext zone a (Some b)
    state.Cue <- FlyCamera(mainPlace, "a", 1.0)

    tick shared &state 0.0
    for _ in 1 .. 50 do tick shared &state 0.5

    assertAllocatesNothing 50 2000 (fun () -> tick shared &state 0.5)

// ── the fade ops (spec 060): the level over a timeline, the part-way start, the exact endpoint ──

[<Fact>]
let ``a fade out darkens to black over its duration and a fade in clears it`` () =
    let shared = sharedState ()
    let mutable state = newState ()
    state.Fade <- 0.0f
    state.Cue <- FadeOut 2.0
    tick shared &state 0.0
    Assert.Equal(0.0f, state.Fade) // the begin step holds the captured level
    tick shared &state 1.0
    Assert.Equal(0.5f, state.Fade)
    tick shared &state 2.0
    Assert.Equal(1.0f, state.Fade) // exactly the endpoint
    Assert.Equal("Fin", describe state.Cue)

    state.Cue <- FadeIn 2.0
    tick shared &state 0.0
    Assert.Equal(1.0f, state.Fade)
    tick shared &state 1.0
    Assert.Equal(0.5f, state.Fade)
    tick shared &state 2.0
    Assert.Equal(0.0f, state.Fade)
    Assert.Equal("Fin", describe state.Cue)

[<Fact>]
let ``a fade starts from the level it finds, not an endpoint`` () =
    let shared = sharedState ()
    let mutable state = newState ()
    state.Fade <- 0.4f
    state.Cue <- FadeOut 2.0
    tick shared &state 0.0
    tick shared &state 1.0
    Assert.True(abs (state.Fade - 0.7f) < 0.0001f) // 0.4 + 0.5 * (1 - 0.4)
    tick shared &state 2.0
    Assert.Equal(1.0f, state.Fade)

    state.Fade <- 0.4f
    state.Cue <- FadeIn 2.0
    tick shared &state 0.0
    tick shared &state 1.0
    Assert.True(abs (state.Fade - 0.2f) < 0.0001f) // 0.4 + 0.5 * (0 - 0.4)
    tick shared &state 2.0
    Assert.Equal(0.0f, state.Fade)

[<Fact>]
let ``a fade of zero or less is over before it begins`` () =
    let shared = sharedState ()
    let mutable state = newState ()
    state.Fade <- 0.3f
    state.Cue <- FadeOut 0.0
    tick shared &state 5.0
    Assert.Equal(1.0f, state.Fade)
    Assert.Equal("Fin", describe state.Cue)

    state.Fade <- 0.3f
    state.Cue <- FadeIn -1.0
    tick shared &state 5.0
    Assert.Equal(0.0f, state.Fade)
    Assert.Equal("Fin", describe state.Cue)

[<Fact>]
let ``a fade in flight allocates nothing per tick`` () =
    let shared = sharedState ()
    let mutable state = newState ()
    state.Fade <- 0.0f
    state.Cue <- FadeOut 1000.0
    tick shared &state 0.0
    for _ in 1 .. 50 do tick shared &state 0.5

    assertAllocatesNothing 50 2000 (fun () -> tick shared &state 0.5)

// ══════ The advent ops (spec 056; a string set, spec 082) — milestones drive a cue ══════

[<Fact>]
let ``an add advent op sets the flag and costs no time`` () =
    let shared = sharedState ()
    shared.Advents <- OSet.ofSeq1 []
    let mutable state = newState ()
    state.Cue <- seqOf [ AddAdvent "MetAiko"; Exposit("after", Dialogue.Kind.Dialogue) ]
    tick shared &state 0.0
    Assert.True(OSet.contains "MetAiko" shared.Advents)
    Assert.True state.Dialogue.Shown // the next op ran in the same step
    Assert.Equal("Fin", describe state.Cue)

[<Fact>]
let ``a remove advent op clears the flag, and both writes are idempotent`` () =
    let shared = sharedState ()
    shared.Advents <- OSet.ofSeq1 [ "MetAiko" ]
    let mutable state = newState ()
    state.Cue <- seqOf [ RemoveAdvent "MetAiko"; AddAdvent "MetAkane" ]
    tick shared &state 0.0
    Assert.False(OSet.contains "MetAiko" shared.Advents)
    Assert.True(OSet.contains "MetAkane" shared.Advents)

    // adding a set flag and removing a clear one are no-ops, not errors
    state.Cue <- seqOf [ AddAdvent "MetAkane"; RemoveAdvent "MetAiko" ]
    tick shared &state 1.0
    Assert.True(OSet.contains "MetAkane" shared.Advents)
    Assert.Equal("Fin", describe state.Cue)

[<Fact>]
let ``an await op waits until its flag is set, then continues`` () =
    let shared = sharedState ()
    shared.Advents <- OSet.ofSeq1 []
    let mutable state = newState ()
    state.Cue <- seqOf [ Await "MetAkane"; Exposit("after", Dialogue.Kind.Dialogue) ]
    tick shared &state 0.0
    Assert.Equal("Seq[Await(MetAkane), Exposit(after)]", describe state.Cue)
    Assert.False state.Dialogue.Shown

    shared.Advents <- OSet.add "MetAkane" shared.Advents
    tick shared &state 1.0
    Assert.True state.Dialogue.Shown
    Assert.Equal("after", state.Dialogue.Text)
    Assert.Equal("Fin", describe state.Cue)

[<Fact>]
let ``an await of an already-set flag costs no time`` () =
    let shared = sharedState ()
    shared.Advents <- OSet.ofSeq1 [ "MetAiko" ]
    let mutable state = newState ()
    state.Cue <- seqOf [ Await "MetAiko"; Exposit("after", Dialogue.Kind.Dialogue) ]
    tick shared &state 0.0
    Assert.True state.Dialogue.Shown
    Assert.Equal("Fin", describe state.Cue)

[<Fact>]
let ``an add earlier in the same cue satisfies a later await in the same step`` () =
    let shared = sharedState ()
    shared.Advents <- OSet.ofSeq1 []
    let mutable state = newState ()
    state.Cue <- seqOf [ AddAdvent "MetAiko"; Await "MetAiko"; Exposit("after", Dialogue.Kind.Dialogue) ]
    tick shared &state 0.0
    Assert.True state.Dialogue.Shown
    Assert.Equal("Fin", describe state.Cue)

[<Fact>]
let ``clearing the flag while waiting leaves the await waiting`` () =
    let shared = sharedState ()
    shared.Advents <- OSet.ofSeq1 []
    let mutable state = newState ()
    state.Cue <- Await "MetAiko"
    tick shared &state 0.0
    Assert.Equal("Await(MetAiko)", describe state.Cue)

    // set then clear between steps: membership is re-read, clearing is not remembered
    shared.Advents <- OSet.add "MetAiko" shared.Advents
    shared.Advents <- OSet.remove "MetAiko" shared.Advents
    tick shared &state 1.0
    Assert.Equal("Await(MetAiko)", describe state.Cue)

[<Fact>]
let ``a waiting await allocates nothing per step`` () =
    let shared = sharedState ()
    shared.Advents <- OSet.ofSeq1 []
    let mutable state = newState ()
    state.Cue <- Await "MetAiko"
    tick shared &state 0.0
    for _ in 1 .. 50 do tick shared &state 1.0

    assertAllocatesNothing 50 2000 (fun () -> tick shared &state 1.0)

[<Fact>]
let ``an if runs the branch its flag selects`` () =
    let shared = sharedState ()
    shared.Advents <- OSet.ofSeq1 []
    let mutable state = newState ()
    state.Cue <- If("MetAiko", Exposit("then", Dialogue.Kind.Dialogue), Exposit("else", Dialogue.Kind.Dialogue))
    tick shared &state 0.0
    Assert.Equal("else", state.Dialogue.Text) // flag clear: the else branch
    Assert.Equal("Fin", describe state.Cue)

    shared.Advents <- OSet.add "MetAiko" shared.Advents
    state.Cue <- If("MetAiko", Exposit("then", Dialogue.Kind.Dialogue), Exposit("else", Dialogue.Kind.Dialogue))
    tick shared &state 1.0
    Assert.Equal("then", state.Dialogue.Text)

[<Fact>]
let ``an if's Fin branch costs no time and a timed branch begins in its place`` () =
    let shared = sharedState ()
    shared.Advents <- OSet.ofSeq1 [ "MetAiko" ]
    let mutable state = newState ()
    state.Cue <- seqOf [ If("MetAiko", Fin, Exposit("nefarious", Dialogue.Kind.Dialogue)); Wait 1.0 ]
    tick shared &state 0.0
    Assert.Equal("Seq[Wait 1]", describe state.Cue) // the `Fin` branch was over at once; the wait is the run
    Assert.False state.Dialogue.Shown // the untaken branch never ran

    let mutable state2 = newState ()
    state2.Cue <- If("MetAiko", Wait 2.0, Fin)
    tick shared &state2 0.0
    Assert.Equal("Wait 2", describe state2.Cue)
    tick shared &state2 2.0
    Assert.Equal("Fin", describe state2.Cue)

[<Fact>]
let ``an if nests inside a sequence and the untaken branch never runs`` () =
    let shared = sharedState ()
    shared.Advents <- OSet.ofSeq1 [ "MetAiko" ]
    let mutable state = newState ()
    state.Cue <- seqOf [ If("MetAiko", Exposit("then", Dialogue.Kind.Dialogue), Exposit("nefarious", Dialogue.Kind.Dialogue)); Exposit("after", Dialogue.Kind.Dialogue) ]
    tick shared &state 0.0
    Assert.Equal("after", state.Dialogue.Text)
    Assert.Equal("Fin", describe state.Cue)

// ══════ Story 2 — a cue can be forked ══════

[<Fact>]
let ``a fork detaches beside the sequence and both run`` () =
    let shared = sharedState ()
    let mutable state = withCue (seqOf [ Wait 1.0; Fork(Wait 2.0); Wait 3.0 ])

    tick shared &state 0.0
    tick shared &state 1.0
    Assert.Equal("Par(Seq[Wait 3], Wait 2)", describe state.Cue) // remainder left, branch right

    tick shared &state 3.0
    Assert.Equal("Seq[Wait 3]", describe state.Cue) // the branch is done, the remainder still runs

    tick shared &state 6.0
    Assert.Equal("Fin", describe state.Cue)

[<Fact>]
let ``a blocked fork keeps its rewritten parallel shape across idle ticks`` () =
    // F-28: once a fork is rewritten as `Parallel(remainder, branch)`, an idle tick hands that shape
    // back rather than rebuilding it from the `Fork` again.
    let shared = sharedState ()
    let mutable state = withCue (seqOf [ Wait 1.0; Fork(Wait 2.0); Wait 3.0 ])
    tick shared &state 0.0
    tick shared &state 1.0
    let shape = describe state.Cue
    Assert.Equal("Par(Seq[Wait 3], Wait 2)", shape)

    for _ in 1 .. 100 do tick shared &state 1.0
    Assert.Equal(shape, describe state.Cue)
    Assert.Equal(4, liveCount state.Cue) // the parallel and its two live waits, and the queued wait

[<Fact>]
let ``an idle blocked fork allocates nothing per tick`` () =
    let shared = sharedState ()
    let mutable state = withCue (seqOf [ Wait 1.0; Fork(Wait 2.0); Wait 3.0 ])
    tick shared &state 0.0
    tick shared &state 1.0
    assertAllocatesNothing 50 2000 (fun () -> tick shared &state 1.0)

[<Fact>]
let ``a cue forked in runs beside the running one without disturbing it`` () =
    let shared = sharedState ()
    let mutable state = withCue (seqOf [ Wait 5.0; Exposit("queued", Dialogue.Kind.Dialogue) ])
    tick shared &state 0.0

    state.Cue <- forkInto (Wait 1.0) state.Cue
    Assert.Equal("Par(Seq[Wait 5, Exposit(queued)], Wait 1)", describe state.Cue)

    tick shared &state 1.0
    Assert.Equal("Par(Seq[Wait 5, Exposit(queued)], Wait 1)", describe state.Cue) // the fork has begun

    tick shared &state 2.0
    Assert.Equal("Seq[Wait 5, Exposit(queued)]", describe state.Cue) // the fork is done

    // and the cue that was running kept its deadline: still waiting at t=4, done at t=5
    tick shared &state 4.0
    Assert.Equal("Seq[Wait 5, Exposit(queued)]", describe state.Cue)
    tick shared &state 5.0
    Assert.Equal("Fin", describe state.Cue)

[<Fact>]
let ``forking into Fin makes the arriving cue the cue`` () =
    let shared = sharedState ()
    Assert.Equal("Exposit(arrived)", describe (forkInto (Exposit("arrived", Dialogue.Kind.Dialogue)) Fin))

[<Fact>]
let ``a forked cue carries no knowledge of its host`` () =
    let shared = sharedState ()
    let joined = Exposit("j", Dialogue.Kind.Dialogue)
    Assert.Equal("Par(Wait 5, Exposit(j))", describe (forkInto joined (Wait 5.0)))
    Assert.Equal("Par(Wait 6, Exposit(j))", describe (forkInto joined (Wait 6.0)))

[<Fact>]
let ``past forks do not accumulate in the cue`` () =
    let shared = sharedState ()
    let mutable state = withCue (seqOf [ Wait 100.0; Exposit("done", Dialogue.Kind.Dialogue) ])
    tick shared &state 0.0
    let running = describe state.Cue

    for _ in 1 .. 1000 do
        state.Cue <- forkInto (Exposit("x", Dialogue.Kind.Dialogue)) state.Cue
        tick shared &state 0.5

    // every fork did its work and dropped out; the cue is exactly what it was, and nothing piled up
    Assert.Equal(running, describe state.Cue)
    Assert.Equal(2, liveCount state.Cue)

[<Fact>]
let ``a Fork outside a sequence runs its inner cue`` () =
    let shared = sharedState ()
    let mutable state = withCue (Fork(Wait 1.0))
    do tick shared &state 0.0
    Assert.False(state.Cue.IsFin, "the fork's inner cue began")
    do tick shared &state 1.0
    Assert.True(state.Cue.IsFin, "and completed")

// ══════ Story 3 — the cue is the screen's, frozen while editing ══════

[<Fact>]
let ``a switch happens at its place and everything after it still runs`` () =
    let shared = sharedState ()
    let mutable state = withCue (seqOf [ Wait 1.0; SetZone classroomPlace; Wait 1.0 ])
    GameplayState.addZone shared &state classroomPlace
    GameplayState.switchZone shared &state mainPlace
    let mutable state = state

    tick shared &state 0.0
    Assert.Equal(mainPlace, state.ActiveZone)

    tick shared &state 1.0
    Assert.Equal(classroomPlace, state.ActiveZone)
    Assert.Equal("Seq[Wait 1]", describe state.Cue) // nothing dropped

    tick shared &state 2.0
    Assert.Equal("Fin", describe state.Cue)

[<Fact>]
let ``a detached branch's switch while the sequence waits leaves both running`` () =
    let shared = sharedState ()
    let mutable state = withCue (seqOf [ Fork(SetZone classroomPlace); Wait 5.0 ])
    GameplayState.addZone shared &state classroomPlace
    GameplayState.switchZone shared &state mainPlace
    let mutable state = state

    tick shared &state 0.0
    Assert.Equal(classroomPlace, state.ActiveZone) // the branch switched
    Assert.Equal("Seq[Wait 5]", describe state.Cue) // the sequence keeps waiting

[<Fact>]
let ``a switch to an absent place performs nothing`` () =
    let shared = sharedState ()
    // spec 062 FR-008: the cue no-op rule 061 deferred — a cue op on a place that is not present does not throw.
    let mutable state = withCue (seqOf [ SetZone atriumPlace ])
    tick shared &state 0.0
    Assert.Equal("Fin", describe state.Cue)
    Assert.Equal(mainPlace, state.ActiveZone)
    Assert.False(state.Zones.ContainsKey atriumPlace)

// ══════ Zone cue ops (spec 062) ══════

[<Fact>]
let ``a remove op makes a present inactive zone absent, and is a no-op for the active or an absent zone`` () =
    let shared = sharedState ()
    let mutable state = withCue (seqOf [ RemoveZone atriumPlace ])
    GameplayState.addZone shared &state atriumPlace
    GameplayState.switchZone shared &state mainPlace
    Assert.True(state.Zones.ContainsKey atriumPlace)

    tick shared &state 0.0
    Assert.False(state.Zones.ContainsKey atriumPlace)
    Assert.Equal(mainPlace, state.ActiveZone)

    // the active zone cannot be removed by a cue, and an absent zone is nothing to remove
    let mutable active = withCue (seqOf [ RemoveZone mainPlace ])
    tick shared &active 0.0
    Assert.True(active.Zones.ContainsKey mainPlace)

    let mutable absent = withCue (seqOf [ RemoveZone atriumPlace ])
    tick shared &absent 0.0
    Assert.False(absent.Zones.ContainsKey atriumPlace)

[<Fact>]
let ``every zone op on a zone it cannot act on performs nothing and the cue still finishes`` () =
    let shared = sharedState ()
    let mutable state = withCue (seqOf
        [ RemoveZone atriumPlace     // absent
          RemoveZone mainPlace       // the active zone
          SetZone atriumPlace ])     // absent
    tick shared &state 0.0
    Assert.Equal("Fin", describe state.Cue)
    Assert.True(state.Zones.ContainsKey mainPlace)
    Assert.False(state.Zones.ContainsKey atriumPlace)
    Assert.Equal(mainPlace, state.ActiveZone)

[<Fact>]
let ``the cue resumes rather than restarts across an edit`` () =
    let shared = sharedState ()
    let mutable state = withCue (seqOf [ Wait 10.0 ])
    tick shared &state 0.0

    // "editing" does not advance anything: `PlayTime` is what the play chain advances, and it is frozen.
    // On Play it resumes with the deadline it had.
    tick shared &state 4.0
    Assert.Equal("Wait 10", describe state.Cue)
    tick shared &state 10.0
    Assert.Equal("Fin", describe state.Cue)

// ══════ Actor cue ops (spec 072) — the lifecycle pair, addressed by name ══════

// A shared state whose manager holds one fabricated actor asset (its GPU handles defaulted, so the real
// spawn/remove paths run with no device — the `test/ActorNameTests.fs` shape) and a cast binding for
// `(Aiko, SchoolUniform)`. Akane is deliberately unbound, and the other look too.
let private actorShared () : SharedState.SharedState =
    let anim (name: string) : Iqm.Anim =
        { Name = name; FirstFrame = 0; NumFrames = 2; FrameRate = 24.0f; Loop = true }
    let model = { emptyModel () with Anims = [| anim "Idle"; anim "Jog" |] }
    let morphs : ActorAsset.ActorMorphs =
        { Names = [| "Smile" |]; Count = 1; Playback = None; EntryBase = 0u; Buffer = Unchecked.defaultof<Gpu.Buffer> }
    let asset =
        { actorAsset "aiko" with
            Bounds = { Min = Vector3.Zero; Max = Vector3.One }
            Model = Actor.createModel model
            Morphs = Some morphs }
    headlessSharedWith (managerWith [ "aiko", asset ] [] [])

/// A waypoint named `name` at `position`, facing `rotation`, in `zone`.
let private waypointIn (zone: Zone.Zone) (name: string) (position: Vector3) (rotation: Quaternion) : EntityRef =
    Zone.spawnWaypoint zone { entity name with Transform = { transformIdentity with Position = position; Rotation = rotation } }

/// The `(zone, ref)` an actor resolves to by name, scanning the present zones — the test's own convenience
/// (the engine resolves per zone now, spec 075), or `None`.
let private resolve (state: GameplayState.GameplayState) (name: string) : (string * EntityRef) option =
    let mutable found = None
    for KeyValue (place, zone) in state.Zones do
        if found.IsNone then
            match Zone.tryActorByName zone name with
            | Some ref -> found <- Some (place, ref)
            | None -> ()
    found

let private castRef (state: GameplayState.GameplayState) (name: string) : EntityRef =
    match resolve state name with
    | Some (_, ref) -> ref
    | None -> failwith "expected the actor to resolve"

/// Aiko placed at a waypoint in the active zone, so the blend/motion/locomotion tests start from a real actor.
let private placeAiko (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) : EntityRef =
    let zone = GameplayState.activeZone state
    do ignore (waypointIn zone "spawn" Vector3.Zero Quaternion.Identity)
    state.Cue <- AddActor(mainPlace, "Aiko", "aiko", "spawn")
    tick shared &state 0.0
    let ref = castRef state "Aiko"
    // The cue creates the kinematic default; these movement tests exercise the dynamic step.
    do Zone.setActorPhysics zone state.Physics shared.Assets ref dynamicPhysics
    ref

/// The named clip's current weight on the actor, or `None` when the asset lacks it (the reader a blend uses).
let private clipWeight (zone: Zone.Zone) (ref: EntityRef) (name: string) : float32 option =
    let actor = &zone.Actors.Get(handleOf ref)
    ActorRender.tryClipWeight &actor.Renderer name

/// The named morph's current weight on the actor, or `None` when the asset lacks it.
let private morphWeight (zone: Zone.Zone) (ref: EntityRef) (name: string) : float32 option =
    let actor = &zone.Actors.Get(handleOf ref)
    ActorRender.tryMorphWeight &actor.Renderer name



let private bodyOf (zone: Zone.Zone) (ref: EntityRef) : Physics.BodyId =
    (zone.Actors.Get(handleOf ref)).Physics.Value.Body

[<Fact>]
let ``an add op builds an actor from the named asset, with the typed name, in the named place at its waypoint`` () =
    let shared = actorShared ()
    let mutable state = newState ()
    let zone = GameplayState.activeZone state
    do ignore (waypointIn zone "door" (Vector3(1.0f, 0.0f, 2.0f)) Quaternion.Identity)
    state.Cue <- AddActor(mainPlace, "Aiko", "aiko", "door")

    tick shared &state 0.0

    Assert.Equal("Fin", describe state.Cue)
    let ref = castRef state "Aiko"
    Assert.Equal(Some (mainPlace, ref), resolve state "Aiko")
    let actor = zone.Actors.Get(handleOf ref)
    Assert.Equal("Aiko", actor.State.Base.Name)
    Assert.Equal("aiko", actor.State.AssetId)
    Assert.Equal(Vector3(1.0f, 0.0f, 2.0f), actor.State.Base.Transform.Position)

[<Fact>]
let ``an add op performs nothing when the place is at capacity`` () =
    // spec 080, US5/FR-008: a cue `AddActor` into a full place must refuse and report, not raise on `SlotMap.Add`.
    let shared = actorShared ()
    let mutable state = newState ()
    let zone = GameplayState.activeZone state
    do ignore (waypointIn zone "door" Vector3.Zero Quaternion.Identity)
    while zone.Actors.Count < zone.Actors.Capacity do
        do ignore (Zone.spawnActor zone state.Physics shared.Assets { Base = Entity.baseEntity "filler" transformIdentity; AssetId = "aiko"; ShowCollider = false; Physics = Entity.dynamicPhysics; Shader = None })

    state.Cue <- AddActor(mainPlace, "Late", "aiko", "door")
    tick shared &state 0.0

    Assert.Equal("Fin", describe state.Cue)              // the op performed nothing and the cue finished
    Assert.Equal(zone.Actors.Capacity, zone.Actors.Count)  // nothing was added
    Assert.Equal(None, resolve state "Late")

[<Fact>]
let ``an add op always creates a new actor, so a re-run places a second of the same name`` () =
    let shared = actorShared ()
    let mutable state = newState ()
    let main = GameplayState.activeZone state
    do ignore (waypointIn main "a" Vector3.Zero Quaternion.Identity)
    do ignore (waypointIn main "b" (Vector3(5.0f, 0.0f, 0.0f)) Quaternion.Identity)
    state.Cue <- AddActor(mainPlace, "Aiko", "aiko", "a")
    tick shared &state 0.0
    let first = castRef state "Aiko"
    Assert.Equal(1u, main.Actors.Count)

    // not an upsert: a second actor of the same name appears, and the earlier one is left untouched
    state.Cue <- AddActor(mainPlace, "Aiko", "aiko", "b")
    tick shared &state 0.0

    Assert.Equal(2u, main.Actors.Count)
    Assert.Equal(Some (mainPlace, first), resolve state "Aiko") // the first match is still the first actor
    Assert.Equal(Vector3.Zero, (main.Actors.Get(handleOf first)).State.Base.Transform.Position)

[<Fact>]
let ``an actor op is a runtime effect, not a step on the undo history`` () =
    let shared = actorShared ()
    let mutable state = newState ()
    let zone = GameplayState.activeZone state
    do ignore (waypointIn zone "door" Vector3.Zero Quaternion.Identity)
    let undoBefore = List.length state.Editor.Undo.Applied

    state.Cue <- seqOf [ AddActor(mainPlace, "Aiko", "aiko", "door"); RemoveActor(mainPlace, "Aiko") ]
    tick shared &state 0.0

    Assert.Equal("Fin", describe state.Cue)
    Assert.Equal(undoBefore, List.length state.Editor.Undo.Applied) // no step recorded
    Assert.Equal(None, resolve state "Aiko") // and the scene reflects it

[<Fact>]
let ``a remove takes the member out of the scene by name`` () =
    let shared = actorShared ()
    let mutable state = newState ()
    let zone = GameplayState.activeZone state
    do ignore (waypointIn zone "door" Vector3.Zero Quaternion.Identity)
    state.Cue <- AddActor(mainPlace, "Aiko", "aiko", "door")
    tick shared &state 0.0
    Assert.Equal(1u, zone.Actors.Count)

    state.Cue <- RemoveActor(mainPlace, "Aiko")
    tick shared &state 0.0

    Assert.Equal("Fin", describe state.Cue)
    Assert.Equal(None, resolve state "Aiko")
    Assert.Equal(0u, zone.Actors.Count)

    // a second remove, and a remove of a name never in the scene, perform nothing
    state.Cue <- seqOf [ RemoveActor(mainPlace, "Aiko"); RemoveActor(mainPlace, "Akane") ]
    tick shared &state 0.0
    Assert.Equal("Fin", describe state.Cue)

[<Fact>]
let ``an actor op acts in its named place, not by a scan of the present places`` () =
    let shared = actorShared ()
    let mutable state = newState ()
    // one Aiko in the active zone, one in the atrium
    GameplayState.addZone shared &state atriumPlace
    do ignore (waypointIn (state.Zones.[atriumPlace]) "far" Vector3.Zero Quaternion.Identity)
    GameplayState.switchZone shared &state mainPlace
    let mainZone = state.Zones.[mainPlace]
    do ignore (waypointIn mainZone "near" Vector3.Zero Quaternion.Identity)
    state.Cue <- seqOf
        [ AddActor(mainPlace, "Aiko", "aiko", "near")
          AddActor(atriumPlace, "Aiko", "aiko", "far") ]
    tick shared &state 0.0
    let mainAiko = Zone.tryActorByName mainZone "Aiko"
    Assert.True(mainAiko.IsSome)
    Assert.True((Zone.tryActorByName state.Zones.[atriumPlace] "Aiko").IsSome)

    // a remove naming the atrium takes the atrium's Aiko, leaving the active zone's (spec 075 SC-001)
    state.Cue <- RemoveActor(atriumPlace, "Aiko")
    tick shared &state 0.0
    Assert.Equal(None, Zone.tryActorByName state.Zones.[atriumPlace] "Aiko")
    Assert.Equal(mainAiko, Zone.tryActorByName mainZone "Aiko")

    // naming a place that holds no Aiko performs nothing
    state.Cue <- RemoveActor(atriumPlace, "Aiko")
    tick shared &state 0.0
    Assert.Equal(mainAiko, Zone.tryActorByName mainZone "Aiko")

[<Fact>]
let ``a remove of the zone's player leaves a designation that no longer resolves`` () =
    let shared = actorShared ()
    let mutable state = newState ()
    let zone = GameplayState.activeZone state
    do ignore (waypointIn zone "door" Vector3.Zero Quaternion.Identity)
    state.Cue <- AddActor(mainPlace, "Aiko", "aiko", "door")
    tick shared &state 0.0
    let ref = castRef state "Aiko"
    zone.Player <- ValueSome (Systems.playerHandleOf ref)
    Assert.True(Systems.isPlayerLive zone)

    state.Cue <- RemoveActor(mainPlace, "Aiko")
    tick shared &state 0.0

    // no clear step is added: the stale handle simply reads as "no player", as an editor delete leaves it
    Assert.False(Systems.isPlayerLive zone)

[<Fact>]
let ``an add of a member already present leaves the earlier actor and its designation untouched`` () =
    let shared = actorShared ()
    let mutable state = newState ()
    let zone = GameplayState.activeZone state
    do ignore (waypointIn zone "a" Vector3.Zero Quaternion.Identity)
    do ignore (waypointIn zone "b" (Vector3(3.0f, 0.0f, 0.0f)) Quaternion.Identity)
    state.Cue <- AddActor(mainPlace, "Aiko", "aiko", "a")
    tick shared &state 0.0
    let ref = castRef state "Aiko"
    zone.Player <- ValueSome (Systems.playerHandleOf ref)

    state.Cue <- AddActor(mainPlace, "Aiko", "aiko", "b")
    tick shared &state 0.0

    // a second actor of the same name appears; the first, and the zone's player, are untouched
    Assert.Equal(2u, zone.Actors.Count)
    Assert.Equal(ValueSome (Systems.playerHandleOf ref), zone.Player)
    Assert.True(Systems.isPlayerLive zone)

[<Fact>]
let ``every actor op on state it cannot act on performs nothing and the cue still finishes`` () =
    let shared = actorShared ()
    let mutable state = newState ()
    let zone = GameplayState.activeZone state
    do ignore (waypointIn zone "door" Vector3.Zero Quaternion.Identity)
    GameplayState.addZone shared &state atriumPlace
    GameplayState.switchZone shared &state mainPlace

    state.Cue <- seqOf
        [ AddActor(classroomPlace, "Akane", "aiko", "door")  // place not present
          AddActor(mainPlace, "Akane", "akane", "door")     // undiscovered asset
          AddActor(mainPlace, "Akane", "aiko", "ghost")     // unknown waypoint
          RemoveActor(mainPlace, "Akane") ]               // not in the scene
    tick shared &state 0.0

    Assert.Equal("Fin", describe state.Cue) // the cue ran to the end; nothing raised
    Assert.Equal(None, resolve state "Akane")
    Assert.Equal(0u, (state.Zones.[atriumPlace]).Actors.Count)

[<Fact>]
let ``an add into an inactive place then a switch composes, and add then remove empties the scene`` () =
    let shared = actorShared ()
    let mutable state = newState ()
    GameplayState.addZone shared &state atriumPlace
    do ignore (waypointIn (state.Zones.[atriumPlace]) "far" (Vector3(0.0f, 0.0f, 9.0f)) Quaternion.Identity)
    GameplayState.switchZone shared &state mainPlace

    state.Cue <- seqOf [ AddActor(atriumPlace, "Aiko", "aiko", "far"); SetZone atriumPlace ]
    tick shared &state 0.0

    Assert.Equal("Fin", describe state.Cue)
    Assert.Equal(atriumPlace, state.ActiveZone)
    match resolve state "Aiko" with
    | Some (place, _) -> Assert.Equal(atriumPlace, place)
    | None -> Assert.Fail "expected Aiko in the atrium"

    state.Cue <- RemoveActor(atriumPlace, "Aiko")
    tick shared &state 0.0
    Assert.Equal(None, resolve state "Aiko")

// ══════ FR-011 — bounded footprint ══════

[<Fact>]
let ``peak live nodes do not grow with the cue's length`` () =
    let shared = sharedState ()
    // A cue of `count` waits, driven a step at a time to completion: the peak number of live nodes.
    let peakOver (count: int) : int =
        let mutable state = withCue (seqOf (List.replicate count (Wait 5.0)))
        let mutable peak = 0
        for i in 1 .. count + 2 do
            tick shared &state (float i * 5.0)
            peak <- max peak (liveCount state.Cue)
        peak

    let short = peakOver 4
    Assert.Equal(short, peakOver 40) // a long cue costs no more than a short one
    Assert.Equal(short, peakOver 10000) // ... and ten thousand steps no more than the longest op needs

[<Fact>]
let ``200,000 no-progress ops in a row do not grow the stack`` () =
    let shared = sharedState ()
    let mutable state = withCue (seqOf (List.replicate 200000 (Exposit("x", Dialogue.Kind.Dialogue))))
    tick shared &state 0.0 // one tick must consume the whole run
    Assert.Equal("Fin", describe state.Cue)

// ══════ FR-012 — allocation ══════

[<Fact>]
let ``an idle tick allocates nothing, flat and several sequences deep, and Fin costs nothing`` () =
    let shared = sharedState ()
    let mutable flat = withCue (seqOf [ Wait 100.0; Exposit("later", Dialogue.Kind.Dialogue) ])
    let mutable deep = withCue (seqOf [ seqOf [ seqOf [ Wait 100.0 ] ]; Exposit("later", Dialogue.Kind.Dialogue) ])
    let mutable fin = withCue Fin

    for _ in 1 .. 50 do
        tick shared &flat 1.0
        tick shared &deep 1.0
        tick shared &fin 1.0

    assertAllocatesNothing 50 2000 (fun () -> tick shared &flat 1.0)
    assertAllocatesNothing 50 2000 (fun () -> tick shared &deep 1.0)
    assertAllocatesNothing 50 2000 (fun () -> tick shared &fin 1.0)

[<Fact>]
let ``a tick that completes an op allocates a bounded amount that does not grow with the cue`` () =
    let shared = sharedState ()
    let perOp (count: int) : int64 =
        let mutable state = withCue (seqOf (List.replicate count (Wait 0.0)))
        let before = GC.GetAllocatedBytesForCurrentThread()
        for _ in 1 .. count do tick shared &state 0.0
        let bytes = GC.GetAllocatedBytesForCurrentThread() - before
        Assert.Equal("Fin", describe state.Cue)
        bytes / int64 count

    let short = perOp 40
    let long = perOp 4000

    Assert.True(short > 0L, sprintf "expected a per-op allocation, measured %d" short)
    Assert.True(long < 1024L, sprintf "per-op allocation should be bounded, measured %d" long)
    Assert.True(long <= short * 2L, sprintf "per-op allocation should not grow with length: %d vs %d" short long)

// ══════ The reporting contract — what `advance`'s answer means ══════

[<Fact>]
let ``Fin reports itself, not nothing to change`` () =
    let shared = sharedState ()
    // `ValueSome Fin` and deliberately *not* `ValueNone`: the fixed point is a value the walk can hand on,
    // so a `Fin` hole at the front of a sequence is skipped rather than read as "still working, unmoved".
    let mutable state = newState ()
    match advance shared &state 0.0 Fin with
    | ValueSome c -> Assert.Equal("Fin", describe c)
    | ValueNone -> Assert.Fail "expected Fin to report itself, not nothing to change"

[<Fact>]
let ``an op still in flight reports nothing to change`` () =
    let shared = sharedState ()
    let mutable state = newState ()
    match advance shared &state 0.0 (WaitState(5.0, 10.0)) with // not due at t=0
    | ValueSome c -> Assert.Fail(sprintf "expected the wait to stay put, got %s" (describe c))
    | ValueNone -> ()

[<Fact>]
let ``a wait coming due reports Fin`` () =
    let shared = sharedState ()
    let mutable state = newState ()
    match advance shared &state 10.0 (WaitState(5.0, 10.0)) with
    | ValueSome c -> Assert.Equal("Fin", describe c)
    | ValueNone -> Assert.Fail "expected the due wait to report Fin"

[<Fact>]
let ``a sequence reports the moved-up queue even when its new front is in flight`` () =
    let shared = sharedState ()
    // The queue's front is data, so stepping *onto* a new front changes the sequence even though that op
    // itself reports nothing: the answer is the sequence with the new front, not `ValueNone`.
    let mutable state = newState ()
    let cue = Sequence(Exposit("x", Dialogue.Kind.Dialogue), FDeque.ofList [ WaitState(5.0, 10.0) ])
    match advance shared &state 0.0 cue with
    | ValueSome moved ->
        Assert.Equal("Seq[Wait 5]", describe moved) // the `Exposit` ran, the moved-up wait is the front
        Assert.True state.Dialogue.Shown
        Assert.Equal("x", state.Dialogue.Text)
    | ValueNone -> Assert.Fail "expected the moved-up sequence, not nothing to change"

[<Fact>]
let ``a placed actor's facing reaches its physics body, so it survives the play sync`` () =
    // The body is the source of truth while playing (`Systems.syncActors` copies body -> entity), so an
    // authored facing that never reached the body would be lost the moment Play begins.
    let shared = actorShared ()
    let mutable state = newState ()
    let zone = GameplayState.activeZone state
    // a waypoint turned so its arrow points +X
    let arrow = Quaternion.CreateFromAxisAngle(Vector3.UnitY, -MathF.PI / 2.0f)
    do ignore (waypointIn zone "door" Vector3.Zero arrow)
    state.Cue <- AddActor(mainPlace, "Aiko", "aiko", "door")
    tick shared &state 0.0

    let ref = castRef state "Aiko"
    let body = bodyOf zone ref
    let entityFacing = Vector3.Transform(Vector3.UnitZ, (zone.Actors.Get(handleOf ref)).State.Base.Transform.Rotation)
    let struct (_, bodyRotation) = Physics.getBodyTransform state.Physics body
    let bodyFacing = Vector3.Transform(Vector3.UnitZ, bodyRotation)
    Assert.True(Vector3.Dot(entityFacing, Vector3.UnitX) > 0.999f, sprintf "expected the entity to face the waypoint's arrow, got %A" entityFacing)
    Assert.True(Vector3.Dot(bodyFacing, Vector3.UnitX) > 0.999f, sprintf "expected the body to face it too, got %A" bodyFacing)

// ══════ Actor blend ops (spec 066) ══════

[<Fact>]
let ``an animate op moves a clip's weight to the target over its duration and lands exactly`` () =
    let shared = actorShared ()
    let mutable state = newState ()
    let ref = placeAiko shared &state
    let zone = GameplayState.activeZone state
    Assert.Equal(Some 0.0f, clipWeight zone ref "Jog") // the asset defines Jog, but she holds it at 0

    state.Cue <- Animate(mainPlace, "Aiko", "Jog", 1.0f, 2.0)
    tick shared &state 0.0
    Assert.Equal(Some 0.0f, clipWeight zone ref "Jog") // begun; the first tick writes nothing yet

    tick shared &state 1.0
    Assert.Equal(Some 0.5f, clipWeight zone ref "Jog")

    tick shared &state 2.0
    Assert.Equal(Some 1.0f, clipWeight zone ref "Jog")
    Assert.Equal("Fin", describe state.Cue)

[<Fact>]
let ``a cross fade takes one clip out as another comes in, reaching the target at the deadline`` () =
    let shared = actorShared ()
    let mutable state = newState ()
    let ref = placeAiko shared &state
    let zone = GameplayState.activeZone state
    Assert.Equal(Some 1.0f, clipWeight zone ref "Idle") // created holding Idle at full weight

    state.Cue <- CrossFadeAnimation(mainPlace, "Aiko", "Idle", "Jog", 1.0f, 2.0)
    tick shared &state 0.0

    tick shared &state 1.0
    Assert.Equal(Some 0.5f, clipWeight zone ref "Idle")
    Assert.Equal(Some 0.5f, clipWeight zone ref "Jog")

    tick shared &state 2.0
    Assert.Equal(Some 0.0f, clipWeight zone ref "Idle")
    Assert.Equal(Some 1.0f, clipWeight zone ref "Jog")
    Assert.Equal("Fin", describe state.Cue)

[<Fact>]
let ``a morph op blends a morph slot the same way`` () =
    let shared = actorShared ()
    let mutable state = newState ()
    let ref = placeAiko shared &state
    let zone = GameplayState.activeZone state
    Assert.Equal(Some 0.0f, morphWeight zone ref "Smile")

    state.Cue <- Morph(mainPlace, "Aiko", "Smile", 1.0f, 2.0)
    tick shared &state 0.0
    tick shared &state 1.0
    Assert.Equal(Some 0.5f, morphWeight zone ref "Smile")

    tick shared &state 2.0
    Assert.Equal(Some 1.0f, morphWeight zone ref "Smile")
    Assert.Equal("Fin", describe state.Cue)

[<Fact>]
let ``an in-flight blend keeps the place it began in across a zone switch`` () =
    let shared = actorShared ()
    let mutable state = newState ()
    let ref = placeAiko shared &state
    GameplayState.addZone shared &state atriumPlace
    GameplayState.switchZone shared &state mainPlace
    let mainZone = state.Zones.[mainPlace]

    state.Cue <- Animate(mainPlace, "Aiko", "Jog", 1.0f, 2.0)
    tick shared &state 0.0
    match state.Cue with
    | BlendState (_, place, _, _, _, _, _, _, _, _, _) -> Assert.Equal(mainPlace, place)
    | _ -> Assert.Fail "expected the blend to begin"

    // her place is no longer active; the blend still runs on the place it began in (spec 075 FR-008)
    GameplayState.switchZone shared &state atriumPlace
    Assert.Equal(atriumPlace, state.ActiveZone)
    tick shared &state 1.0
    Assert.Equal(Some 0.5f, clipWeight mainZone ref "Jog")
    tick shared &state 2.0
    Assert.Equal(Some 1.0f, clipWeight mainZone ref "Jog")
    Assert.Equal("Fin", describe state.Cue)

[<Fact>]
let ``a blend of an unknown clip or morph name, and of a missing actor, performs nothing`` () =
    let shared = actorShared ()
    let mutable state = newState ()
    let ref = placeAiko shared &state
    let zone = GameplayState.activeZone state

    state.Cue <- seqOf [ Animate(mainPlace, "Aiko", "Nope", 1.0f, 1.0); Morph(mainPlace, "Aiko", "Nope", 1.0f, 1.0); CrossFadeAnimation(mainPlace, "Aiko", "Idle", "Nope", 1.0f, 1.0); Animate(mainPlace, "Akane", "Idle", 1.0f, 1.0) ]
    tick shared &state 0.0

    Assert.Equal("Fin", describe state.Cue)
    Assert.Equal(Some 1.0f, clipWeight zone ref "Idle") // untouched
    Assert.Equal(Some 0.0f, clipWeight zone ref "Jog")

[<Fact>]
let ``a blend is a runtime effect, not a step on the undo history`` () =
    let shared = actorShared ()
    let mutable state = newState ()
    do ignore (placeAiko shared &state)
    let undoBefore = List.length state.Editor.Undo.Applied

    state.Cue <- Animate(mainPlace, "Aiko", "Jog", 1.0f, 1.0)
    tick shared &state 0.0
    tick shared &state 1.0

    Assert.Equal(undoBefore, List.length state.Editor.Undo.Applied)

// ══════ Actor motion ops (spec 066) — physics-driven, active-zone only ══════

[<Fact>]
let ``a move op drives the actor along the chain and arrives at the last waypoint when unobstructed`` () =
    let shared = actorShared ()
    let mutable state = newState ()
    let ref = placeAiko shared &state
    let zone = GameplayState.activeZone state
    let start = waypointIn zone "start" Vector3.Zero Quaternion.Identity
    let mid = waypointIn zone "mid" (Vector3(2.0f, 0.0f, 0.0f)) Quaternion.Identity
    let finish = waypointIn zone "finish" (Vector3(4.0f, 0.0f, 0.0f)) Quaternion.Identity
    do Zone.setWaypointNext zone start (Some mid)
    do Zone.setWaypointNext zone mid (Some finish)
    let body = bodyOf zone ref

    state.Cue <- MoveActor("Aiko", "start", 2.0, "Jog", "Idle")
    tick shared &state 0.0

    // the moving clip is preset, the idle clip off, and the op is in flight
    Assert.Equal(Some 1.0f, clipWeight zone ref "Jog")
    Assert.Equal(Some 0.0f, clipWeight zone ref "Idle")

    let dt = 0.02f
    let mutable now = 0.0
    while not state.Cue.IsFin && now < 5.0 do
        do Physics.step state.Physics dt
        now <- now + float dt
        tick shared &state now

    Assert.Equal("Fin", describe state.Cue)
    let struct (position, _) = Physics.getBodyTransform state.Physics body
    Assert.True(abs (position.X - 4.0f) < 0.5f, sprintf "expected the last waypoint, got %A" position)
    Assert.Equal(Some 1.0f, clipWeight zone ref "Idle") // arrived idle
    Assert.Equal(Some 0.0f, clipWeight zone ref "Jog")

[<Fact>]
let ``a move op walks to a single waypoint and turns to face its arrow`` () =
    let shared = actorShared ()
    let mutable state = newState ()
    let ref = placeAiko shared &state
    let zone = GameplayState.activeZone state
    let target = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2.0f)
    do ignore (waypointIn zone "there" (Vector3(4.0f, 0.0f, 0.0f)) target)
    let body = bodyOf zone ref

    // a single waypoint is a straight walk from where she stands, not a no-op
    state.Cue <- MoveActor("Aiko", "there", 2.0, "Jog", "Idle")
    tick shared &state 0.0
    Assert.True((match state.Cue with MoveActorState _ -> true | _ -> false), "expected the move to begin")

    let dt = 0.02f
    let mutable now = 0.0
    while not state.Cue.IsFin && now < 5.0 do
        do Physics.step state.Physics dt
        now <- now + float dt
        tick shared &state now

    Assert.Equal("Fin", describe state.Cue)
    let struct (position, _) = Physics.getBodyTransform state.Physics body
    Assert.True(abs (position.X - 4.0f) < 0.5f, sprintf "expected the waypoint, got %A" position)

[<Fact>]
let ``a move op keeps a correctly-turned actor facing the path, not a waypoint's arrow`` () =
    let shared = actorShared ()
    let mutable state = newState ()
    let ref = placeAiko shared &state
    let zone = GameplayState.activeZone state
    // the waypoint is turned to face along the path too, as the author had it
    do ignore (waypointIn zone "ahead" (Vector3(4.0f, 0.0f, 0.0f)) (Quaternion.CreateFromAxisAngle(Vector3.UnitY, -MathF.PI / 2.0f)))
    let facingX = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2.0f)
    let actorAtStart = &zone.Actors.Get(handleOf ref)
    let turned = { actorAtStart.State.Base.Transform with Rotation = facingX }
    do Zone.setTransform zone state.Physics ref turned
    let body = bodyOf zone ref

    state.Cue <- MoveActor("Aiko", "ahead", 2.0, "Jog", "Idle")
    tick shared &state 0.0

    let dt = 0.02f
    let mutable now = 0.0
    while not state.Cue.IsFin && now < 5.0 do
        do Physics.step state.Physics dt
        now <- now + float dt
        tick shared &state now
        // she faces the path throughout — never the waypoint's default arrow
        let struct (_, rotation) = Physics.getBodyTransform state.Physics body
        let facing = Vector3.Transform(Vector3.UnitZ, rotation)
        Assert.True(Vector3.Dot(facing, Vector3.UnitX) > 0.999f, sprintf "expected to face along the path, got %A" facing)

    Assert.Equal("Fin", describe state.Cue)

[<Fact>]
let ``a rotate op turns the actor to face a waypoint over its duration`` () =
    let shared = actorShared ()
    let mutable state = newState ()
    let ref = placeAiko shared &state
    let zone = GameplayState.activeZone state
    let target = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2.0f)
    do ignore (waypointIn zone "face" Vector3.Zero target)
    let body = bodyOf zone ref

    state.Cue <- RotateActor("Aiko", "face", 1.0)
    tick shared &state 0.0

    let dt = 0.02f
    let mutable now = 0.0
    while now < 1.0 do
        do Physics.step state.Physics dt
        now <- now + float dt
        tick shared &state now

    Assert.Equal("Fin", describe state.Cue)
    let struct (_, rotation) = Physics.getBodyTransform state.Physics body
    // the actor's forward (local +Z) must look where the waypoint's arrow (local -Z) points
    let facing = Vector3.Transform(Vector3.UnitZ, rotation)
    let arrow = Vector3.Transform(-Vector3.UnitZ, target)
    Assert.True(Vector3.Dot(facing, arrow) > 0.999f, sprintf "expected to face the waypoint's arrow %A, got %A" arrow facing)

[<Fact>]
let ``a motion op on state it cannot act on performs nothing`` () =
    let shared = actorShared ()
    let mutable state = newState ()
    let ref = placeAiko shared &state
    let zone = GameplayState.activeZone state
    do ignore (waypointIn zone "lonely" Vector3.Zero Quaternion.Identity) // a chain of one
    let before = (zone.Actors.Get(handleOf ref)).State.Base.Transform.Position

    state.Cue <- seqOf [
        MoveActor("Aiko", "missing", 1.0, "Jog", "Idle")   // unresolved path
        MoveActor("Aiko", "lonely", 1.0, "Jog", "Idle")    // a path with no length (she is already there)
        MoveActor("Aiko", "lonely", 0.0, "Jog", "Idle")    // non-positive speed
        RotateActor("Aiko", "missing", 1.0)                 // unresolved waypoint
        MoveActor("Akane", "lonely", 1.0, "Jog", "Idle") ] // missing actor
    tick shared &state 0.0

    Assert.Equal("Fin", describe state.Cue)
    Assert.Equal(before, (zone.Actors.Get(handleOf ref)).State.Base.Transform.Position)

[<Fact>]
let ``a motion op performs nothing when the actor's zone is not the active one`` () =
    let shared = actorShared ()
    let mutable state = newState ()

    // make a second place present (not active) with a chain, and place her in it
    GameplayState.addZone shared &state atriumPlace
    GameplayState.switchZone shared &state mainPlace // `addZone` entered it; go back so the atrium is inactive
    let atrium = state.Zones.[atriumPlace]
    let a = waypointIn atrium "a" Vector3.Zero Quaternion.Identity
    let b = waypointIn atrium "b" (Vector3(4.0f, 0.0f, 0.0f)) Quaternion.Identity
    do Zone.setWaypointNext atrium a (Some b)
    state.Cue <- AddActor(atriumPlace, "Aiko", "aiko", "a")
    tick shared &state 0.0
    let ref = castRef state "Aiko"
    Assert.Equal(Some (atriumPlace, ref), resolve state "Aiko")

    state.Cue <- seqOf [ MoveActor("Aiko", "a", 1.0, "Jog", "Idle"); RotateActor("Aiko", "b", 1.0) ]
    tick shared &state 0.0

    Assert.Equal("Fin", describe state.Cue)
    Assert.Equal(Vector3.Zero, (atrium.Actors.Get(handleOf ref)).State.Base.Transform.Position)

// ══════ Actor state ops resolve once (spec 074) ══════

[<Fact>]
let ``an in-flight move ends when its actor leaves, and does not follow a same-named newcomer`` () =
    let shared = actorShared ()
    let mutable state = newState ()
    let ref = placeAiko shared &state
    let zone = GameplayState.activeZone state
    do ignore (waypointIn zone "there" (Vector3(4.0f, 0.0f, 0.0f)) Quaternion.Identity)
    state.Cue <- MoveActor("Aiko", "there", 2.0, "Jog", "Idle")
    tick shared &state 0.0
    Assert.True((match state.Cue with MoveActorState _ -> true | _ -> false), "expected the move to begin")

    // She leaves the scene (an editor delete, or another cue), and a same-named actor takes her slot. The op
    // holds her slot, not her name, so it ends rather than switching to the newcomer (spec 074 FR-017).
    do Zone.removeActor zone state.Physics ref
    let entity : Entity =
        { Name = "Aiko"; Transform = transformIdentity; Enabled = true; Visible = true; Selectable = true; Draggable = true }
    let newcomer = Zone.spawnActor zone state.Physics shared.Assets { Base = entity; AssetId = "aiko"; ShowCollider = false; Physics = Entity.dynamicPhysics; Shader = None }
    let before = (zone.Actors.Get(handleOf newcomer)).State.Base.Transform.Position

    tick shared &state 0.5

    Assert.Equal("Fin", describe state.Cue) // the op ended; it did not switch to the newcomer
    Assert.Equal(before, (zone.Actors.Get(handleOf newcomer)).State.Base.Transform.Position)

[<Fact>]
let ``stepping an in-flight move allocates nothing per tick`` () =
    let shared = actorShared ()
    let mutable state = newState ()
    do ignore (placeAiko shared &state)
    let zone = GameplayState.activeZone state
    do ignore (waypointIn zone "far" (Vector3(4.0f, 0.0f, 0.0f)) Quaternion.Identity)
    state.Cue <- MoveActor("Aiko", "far", 2.0, "Jog", "Idle")
    tick shared &state 0.0
    Assert.True((match state.Cue with MoveActorState _ -> true | _ -> false), "expected the move to begin")

    // Warm up the JIT, then measure the current thread's allocated bytes across pure steps, all within the
    // 2-second move (spec 074 FR-016): the step reuses the carried slot, so it allocates nothing.
    let mutable now = 0.0
    assertAllocatesNothing 100 1000 (fun () ->
        now <- now + 0.001
        tick shared &state now)

[<Fact>]
let ``stepping an in-flight rotate allocates nothing per tick`` () =
    let shared = actorShared ()
    let mutable state = newState ()
    do ignore (placeAiko shared &state)
    let zone = GameplayState.activeZone state
    do ignore (waypointIn zone "face" Vector3.Zero (Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2.0f)))
    state.Cue <- RotateActor("Aiko", "face", 1.0)
    tick shared &state 0.0
    Assert.True((match state.Cue with RotateActorState _ -> true | _ -> false), "expected the rotate to begin")

    let mutable now = 0.0
    assertAllocatesNothing 100 1000 (fun () ->
        now <- now + 0.0005
        tick shared &state now)

[<Fact>]
let ``stepping an in-flight morph blend allocates nothing per tick`` () =
    let shared = actorShared ()
    let mutable state = newState ()
    do ignore (placeAiko shared &state)
    state.Cue <- Morph(mainPlace, "Aiko", "Smile", 1.0f, 2.0)
    tick shared &state 0.0
    Assert.True((match state.Cue with BlendState _ -> true | _ -> false), "expected the morph to begin")

    // The morph path of `writeBlend`/`setMorphWeight`, the one the move guard does not reach (spec 074 SC-008).
    let mutable now = 0.0
    assertAllocatesNothing 100 1000 (fun () ->
        now <- now + 0.001
        tick shared &state now)

// ══════ The player toggle ops (spec 066) ══════

[<Fact>]
let ``enable player binds the actor as the zone's player and disable clears it`` () =
    let shared = actorShared ()
    let mutable state = newState ()
    let ref = placeAiko shared &state
    let zone = GameplayState.activeZone state
    Assert.False(Systems.isPlayerLive zone)

    state.Cue <- EnablePlayer(mainPlace, "Aiko")
    tick shared &state 0.0
    Assert.True(Systems.isPlayerLive zone)
    Assert.Equal(ValueSome (Systems.playerHandleOf ref), zone.Player)

    state.Cue <- DisablePlayer(mainPlace, "Aiko")
    tick shared &state 0.0
    Assert.False(Systems.isPlayerLive zone)

    // a disable when she is not the player, and an op on an actor not in the scene, perform nothing
    let undoBefore = List.length state.Editor.Undo.Applied
    state.Cue <- seqOf [ DisablePlayer(mainPlace, "Aiko"); EnablePlayer(mainPlace, "Akane") ]
    tick shared &state 0.0
    Assert.Equal("Fin", describe state.Cue)
    Assert.False(Systems.isPlayerLive zone)
    Assert.Equal(undoBefore, List.length state.Editor.Undo.Applied)

// ── spec 067: the trigger toggles and print ──

let private spawnTrigger (state: GameplayState.GameplayState) (name: string) : EntityRef =
    let entity : Entity =
        { Name = name
          Transform = transformIdentity
          Enabled = true
          Visible = true
          Selectable = true
          Draggable = true }
    Zone.spawnTrigger (GameplayState.activeZone state) entity

let private triggerEnabled (state: GameplayState.GameplayState) (ref: EntityRef) : bool =
    (Zone.tryTriggerAt (GameplayState.activeZone state) ref).Value.State.Base.Enabled

[<Fact>]
let ``a disable trigger op flips the flag and an enable trigger op restores it`` () =
    let shared = sharedState ()
    let mutable state = newState ()
    let ref = spawnTrigger state "area"
    Assert.True(triggerEnabled state ref)

    state.Cue <- DisableTrigger(mainPlace, "area")
    tick shared &state 0.0
    Assert.Equal("Fin", describe state.Cue)
    Assert.False(triggerEnabled state ref)

    state.Cue <- EnableTrigger(mainPlace, "area")
    tick shared &state 0.0
    Assert.True(triggerEnabled state ref)

[<Fact>]
let ``a redundant toggle, a missing name and an absent place perform nothing`` () =
    let shared = sharedState ()
    let mutable state = newState ()
    let ref = spawnTrigger state "area"
    state.Cue <- DisableTrigger(mainPlace, "area")
    tick shared &state 0.0
    Assert.False(triggerEnabled state ref)

    // redundant: already disabled
    state.Cue <- DisableTrigger(mainPlace, "area")
    tick shared &state 0.0
    Assert.Equal("Fin", describe state.Cue)
    Assert.False(triggerEnabled state ref)

    // a name the place does not hold
    state.Cue <- EnableTrigger(mainPlace, "ghost")
    tick shared &state 0.0
    Assert.Equal("Fin", describe state.Cue)
    Assert.False(triggerEnabled state ref)

    // a place that is not present
    state.Cue <- EnableTrigger(atriumPlace, "area")
    tick shared &state 0.0
    Assert.Equal("Fin", describe state.Cue)
    Assert.False(state.Zones.ContainsKey atriumPlace)
    Assert.False(triggerEnabled state ref)

[<Fact>]
let ``a trigger op is a runtime effect, not a step on the undo history`` () =
    let shared = sharedState ()
    let mutable state = newState ()
    do ignore (spawnTrigger state "area")
    let undoBefore = List.length state.Editor.Undo.Applied
    state.Cue <- DisableTrigger(mainPlace, "area")
    tick shared &state 0.0
    Assert.Equal("Fin", describe state.Cue)
    Assert.Equal(undoBefore, List.length state.Editor.Undo.Applied)

[<Fact>]
let ``a print op is a no-progress leaf that ends the tick it is reached`` () =
    let shared = sharedState ()
    let mutable state = withCue (seqOf [ Print "hello"; Wait 1.0 ])
    tick shared &state 0.0
    Assert.Equal("Seq[Wait 1]", describe state.Cue)

[<Fact>]
let ``a print op is not a step on the undo history`` () =
    let shared = sharedState ()
    let mutable state = newState ()
    let undoBefore = List.length state.Editor.Undo.Applied
    state.Cue <- Print "hello"
    tick shared &state 0.0
    Assert.Equal("Fin", describe state.Cue)
    Assert.Equal(undoBefore, List.length state.Editor.Undo.Applied)

// A composite of the op kinds, deliberately naming targets that are absent: each must perform nothing or
// complete, and the whole cue must still reach `Fin` without throwing (spec 080, US2; SC-003).
[<Fact>]
let ``a cue of many op kinds reaches Fin without throwing`` () =
    let shared = sharedState ()
    let mutable state = newState ()
    state.Cue <-
        seqOf
            [ SetZone "no-such-place"
              RemoveZone "no-such-place"
              SetCamera(mainPlace, "no-such-waypoint")
              FlyCamera(mainPlace, "no-such-waypoint", 1.0)
              FlyCamera(mainPlace, "no-such-waypoint", 0.0)
              AddActor(mainPlace, "nobody", "no-asset", "no-waypoint")
              RemoveActor(mainPlace, "nobody")
              EnableTrigger(mainPlace, "no-trigger")
              Print "hi"
              Exposit("x", Dialogue.Kind.Dialogue)
              AddAdvent "MetAiko"
              Await "MetAiko"
              RemoveAdvent "MetAiko" ]
    tick shared &state 0.0
    Assert.True(state.Cue.IsFin, "every op no-oped or completed and the cue finished")

// ══════ The sound cue (spec 090) — play a sound from the story ══════

/// A sound asset in a given class and residency: the pool plays a resident `Sound` and no-ops on any other
/// (a music-class asset is not a sound; a failed sound holds no buffer).
let private audioAsset (id: string) (classOf: AudioAsset.Class) (residency: AudioAsset.Residency) : AudioAsset.AudioAsset =
    { Id = id; Name = id; Path = ""; Class = classOf; Residency = residency }

/// Insert a resident sound asset under `id` (the pool records an id on play, a data move needing no device).
let private addResidentSound (sh: SharedState.SharedState) (id: string) : unit =
    sh.Assets.AudioAssets.[id] <- audioAsset id AudioAsset.Sound (AudioAsset.Resident 42n)

[<Fact>]
let ``a play-sound op plays the named sound on the voice pool and reaches Fin`` () =
    let shared = sharedState ()
    let sh = sharedState ()
    do addResidentSound sh "beep"
    let mutable state = newState ()
    state.Cue <- seqOf [ PlaySound "beep" ]
    tick sh &state 0.0
    Assert.Equal("beep", sh.Voices.Playing.[0]) // played from the resident handle (FR-002)
    Assert.Equal("Fin", describe state.Cue)      // a no-progress leaf (FR-003)
    Assert.Empty state.Editor.Undo.Applied        // 0 steps on the one history (FR-004)

[<Fact>]
let ``a second play-sound op overlaps the first on the next voice`` () =
    let shared = sharedState ()
    let sh = sharedState ()
    do addResidentSound sh "beep"
    let mutable state = newState ()
    state.Cue <- seqOf [ PlaySound "beep"; PlaySound "beep" ]
    tick sh &state 0.0
    Assert.Equal("beep", sh.Voices.Playing.[0])
    Assert.Equal("beep", sh.Voices.Playing.[1]) // a fresh, overlapping one-shot (FR-007)
    Assert.Equal("Fin", describe state.Cue)

[<Fact>]
let ``a play-sound op naming an unresolvable sound is a quiet no-op`` () =
    let shared = sharedState ()
    // the mixer is unavailable and no sound is resident, so the op names nothing playable (US3/AC1-2)
    let sh = sharedState ()
    let mutable state = newState ()
    state.Cue <- seqOf [ PlaySound "ghost" ]
    tick sh &state 0.0
    Assert.True(Array.forall ((=) "") sh.Voices.Playing)
    Assert.Equal("Fin", describe state.Cue)

[<Fact>]
let ``a play-sound op naming a music-class or failed asset is a quiet no-op`` () =
    let shared = sharedState ()
    let sh = sharedState ()
    sh.Assets.AudioAssets.["theme"] <- audioAsset "theme" AudioAsset.Music AudioAsset.Reference
    sh.Assets.AudioAssets.["bad"] <- audioAsset "bad" AudioAsset.Sound (AudioAsset.Failed "corrupt")
    let mutable state = newState ()
    state.Cue <- seqOf [ PlaySound "theme"; PlaySound "bad" ]
    tick sh &state 0.0
    Assert.True(Array.forall ((=) "") sh.Voices.Playing)
    Assert.Equal("Fin", describe state.Cue)

[<Fact>]
let ``the sound op renders, defaults, and carries no place`` () =
    let shared = sharedState ()
    let labelOf (cue: Cue) : string = (List.head (CueTree.rows cue)).Label
    Assert.Equal("Play sound: beep", labelOf (PlaySound "beep"))
    Assert.Equal("Play sound", labelOf (PlaySound "")) // unnamed: no dangling colon
    Assert.Equal(PlaySound "", CueTree.defaultOfKind "Island" "Play sound")
    Assert.Equal(PlaySound "x", CueTree.withSong "x" (PlaySound "beep")) // the chooser's write
    Assert.True((CueTree.placeOf (PlaySound "beep")).IsNone)               // a sound is global

[<Fact>]
let ``a play-sound op plays the resident handle and never re-decodes`` () =
    let shared = sharedState ()
    // The sound has no file path at all, yet it plays: the op reads the decoded handle (spec 086/089), never
    // the file. Were it to load from disk, the empty path — and `Audio.unavailable.LoadSound`, which raises —
    // would fail the tick, so a clean `Fin` here is the no-re-decode guarantee (FR-002/T007).
    let sh = sharedState ()
    sh.Assets.AudioAssets.["beep"] <- audioAsset "beep" AudioAsset.Sound (AudioAsset.Resident 42n)
    let mutable state = newState ()
    state.Cue <- seqOf [ PlaySound "beep" ]
    tick sh &state 0.0
    Assert.Equal("", sh.Assets.AudioAssets.["beep"].Path) // nothing on disk to read
    Assert.Equal("beep", sh.Voices.Playing.[0])            // played from the resident buffer
    Assert.Equal("Fin", describe state.Cue)

[<Fact>]
let ``the cue chooser's source lists the sound-class assets and no music`` () =
    let shared = sharedState ()
    // `Assets.soundAssets` is the source the cue editor's sound chooser offers (T008/SC-004): a music-class
    // asset is not a sound and is excluded.
    let sh = sharedState ()
    sh.Assets.AudioAssets.["beep"] <- audioAsset "beep" AudioAsset.Sound (AudioAsset.Resident 42n)
    sh.Assets.AudioAssets.["theme"] <- audioAsset "theme" AudioAsset.Music AudioAsset.Reference
    Assert.Equal<string list>([ "beep" ], Assets.soundAssets sh.Assets |> List.map (fun a -> a.Id))

// ══════ Loop cue ops (spec 103) ══════

[<Fact>]
let ``a times loop runs its body exactly n times`` () =
    let shared = sharedState ()
    let mutable state = withCue (Loop(Times 3, Wait 1.0))
    tick shared &state 0.0
    Assert.Equal("Seq[Wait 1, Loop(Times 2, Wait 1)]", describe state.Cue)
    tick shared &state 1.0
    Assert.Equal("Seq[Wait 1, Loop(Times 1, Wait 1)]", describe state.Cue)
    tick shared &state 2.0
    Assert.Equal("Seq[Wait 1, Loop(Times 0, Wait 1)]", describe state.Cue)
    tick shared &state 3.0
    Assert.Equal("Fin", describe state.Cue)

[<Fact>]
let ``a times loop of zero or less finishes immediately`` () =
    let shared = sharedState ()
    let mutable zero = withCue (Loop(Times 0, Exposit("x", Dialogue.Kind.Dialogue)))
    tick shared &zero 0.0
    Assert.Equal("Fin", describe zero.Cue)
    Assert.False zero.Dialogue.Shown

    let mutable negative = withCue (Loop(Times -1, Exposit("x", Dialogue.Kind.Dialogue)))
    tick shared &negative 0.0
    Assert.Equal("Fin", describe negative.Cue)
    Assert.False negative.Dialogue.Shown

[<Fact>]
let ``a times loop with an instant body completes in one advance`` () =
    let shared = sharedState ()
    let mutable state = withCue (Loop(Times 3, Exposit("x", Dialogue.Kind.Dialogue)))
    tick shared &state 0.0
    Assert.Equal("Fin", describe state.Cue)
    Assert.True state.Dialogue.Shown
    Assert.Empty state.Editor.Undo.Applied

[<Fact>]
let ``a 200000-iteration instant loop does not grow the stack`` () =
    let shared = sharedState ()
    let mutable state = withCue (Loop(Times 200000, Exposit("x", Dialogue.Kind.Dialogue)))
    tick shared &state 0.0
    Assert.Equal("Fin", describe state.Cue)

[<Fact>]
let ``an until loop runs until its milestone is set, and an already-set milestone runs it zero times`` () =
    let shared = sharedState ()
    shared.Advents <- OSet.ofSeq1 []
    let mutable state = withCue (Loop(Until "stop", Wait 1.0))
    tick shared &state 0.0
    Assert.Equal("Seq[Wait 1, Loop(Until stop, Wait 1)]", describe state.Cue)
    tick shared &state 1.0
    Assert.Equal("Seq[Wait 1, Loop(Until stop, Wait 1)]", describe state.Cue)

    shared.Advents <- OSet.add "stop" shared.Advents
    tick shared &state 2.0
    Assert.Equal("Fin", describe state.Cue)

    let mutable already = withCue (Loop(Until "stop", Exposit("x", Dialogue.Kind.Dialogue)))
    tick shared &already 0.0
    Assert.Equal("Fin", describe already.Cue)
    Assert.False already.Dialogue.Shown

[<Fact>]
let ``an until loop re-reads its milestone at each iteration boundary`` () =
    let shared = sharedState ()
    shared.Advents <- OSet.ofSeq1 []
    let mutable state = withCue (Loop(Until "stop", Wait 1.0))
    tick shared &state 0.0
    shared.Advents <- OSet.add "stop" shared.Advents
    shared.Advents <- OSet.remove "stop" shared.Advents
    tick shared &state 1.0
    Assert.NotEqual<string>("Fin", describe state.Cue)

[<Fact>]
let ``an always loop keeps starting iterations`` () =
    let shared = sharedState ()
    let mutable state = withCue (Loop(LoopCondition.Always, Wait 1.0))
    tick shared &state 0.0
    Assert.Equal("Seq[Wait 1, Loop(Always, Wait 1)]", describe state.Cue)
    tick shared &state 1.0
    Assert.Equal("Seq[Wait 1, Loop(Always, Wait 1)]", describe state.Cue)
    tick shared &state 2.0
    Assert.NotEqual<string>("Fin", describe state.Cue)

    let mutable nested = withCue (Loop(Times 2, Loop(LoopCondition.Always, Wait 1.0)))
    tick shared &nested 0.0
    tick shared &nested 1.0
    Assert.NotEqual<string>("Fin", describe nested.Cue)

[<Fact>]
let ``a loop in a sequence continues when the loop finishes`` () =
    let shared = sharedState ()
    let mutable state = withCue (seqOf [ Loop(Times 2, Wait 1.0); Exposit("after", Dialogue.Kind.Dialogue) ])
    tick shared &state 0.0
    tick shared &state 1.0
    tick shared &state 2.0
    Assert.True state.Dialogue.Shown
    Assert.Equal("after", state.Dialogue.Text)
    Assert.Equal("Fin", describe state.Cue)

[<Fact>]
let ``a loop composes with the other cue forms`` () =
    let shared = sharedState ()
    shared.Advents <- OSet.ofSeq1 [ "go" ]

    let mutable conditional = withCue (Loop(Times 2, If("go", Exposit("then", Dialogue.Kind.Dialogue), Exposit("else", Dialogue.Kind.Dialogue))))
    tick shared &conditional 0.0
    Assert.Equal("then", conditional.Dialogue.Text)
    Assert.Equal("Fin", describe conditional.Cue)

    let mutable mixed = withCue (Loop(Times 2, Sequence(Await "go", FDeque.ofList [ Exposit("x", Dialogue.Kind.Dialogue); ForkScenario "missing" ])))
    tick shared &mixed 0.0
    Assert.Equal("x", mixed.Dialogue.Text)
    Assert.Equal("Fin", describe mixed.Cue)

    let mutable nested = withCue (Loop(Times 2, Loop(Times 1, Wait 1.0)))
    tick shared &nested 0.0
    tick shared &nested 1.0
    tick shared &nested 2.0
    Assert.Equal("Fin", describe nested.Cue)

    let mutable forked = withCue (Fork(Loop(Times 1, Exposit("f", Dialogue.Kind.Dialogue))))
    tick shared &forked 0.0
    Assert.Equal("f", forked.Dialogue.Text)
    Assert.Equal("Fin", describe forked.Cue)

    let mutable parallelState = withCue (Parallel(Loop(Times 1, Exposit("p", Dialogue.Kind.Dialogue)), Wait 1.0))
    tick shared &parallelState 0.0
    Assert.Equal("p", parallelState.Dialogue.Text)
    Assert.Equal("Wait 1", describe parallelState.Cue)
    tick shared &parallelState 1.0
    Assert.Equal("Fin", describe parallelState.Cue)

[<Fact>]
let ``a waiting loop body allocates nothing per idle tick`` () =
    let shared = sharedState ()
    let mutable state = withCue (Loop(Until "stop", Wait 100.0))
    tick shared &state 0.0
    assertAllocatesNothing 50 2000 (fun () -> tick shared &state 1.0)

[<Fact>]
let ``automatic endpoints make the entire morph cue a no-op`` () =
    let shared = headlessSharedWith (managerWith ["aiko",mixedAsset ()] [] [])
    let mutable state = newState ()
    let ref = placeAiko shared &state
    let zone = GameplayState.activeZone state
    state.Cue <- Morph(mainPlace,"Aiko","Smile",0.6f,0.0)
    tick shared &state 0.0
    for duration in [0.0; 2.0] do
        for cue in [Morph(mainPlace,"Aiko","Fit",1f,duration)
                    CrossFadeMorph(mainPlace,"Aiko","Smile","Fit",1f,duration)
                    CrossFadeMorph(mainPlace,"Aiko","Fit","Smile",1f,duration)] do
            state.Cue <- cue
            tick shared &state 1.0
            Assert.Equal("Fin",describe state.Cue)
            Assert.Equal(None,morphWeight zone ref "Fit")
            Assert.Equal(Some 0.6f,morphWeight zone ref "Smile")

[<Fact>]
let ``high-index manual morph cues address the last control`` () =
    let baseAsset = mixedAsset ()
    let names = Array.init 128 (sprintf "M%d")
    let morphs = { Option.get baseAsset.Morphs with Names = names; Count = 128; Playback = None }
    let asset = { baseAsset with Morphs = Some morphs }
    let shared = headlessSharedWith (managerWith ["aiko", asset] [] [])
    let mutable state = newState ()
    let ref = placeAiko shared &state
    let zone = GameplayState.activeZone state
    state.Cue <- Morph(mainPlace,"Aiko","M127",1f,0.0)
    tick shared &state 0.0
    Assert.Equal(Some 1f, morphWeight zone ref "M127")
    state.Cue <- Morph(mainPlace,"Aiko","M127",0f,0.0)
    tick shared &state 1.0
    Assert.Equal(Some 0f, morphWeight zone ref "M127")
    state.Cue <- CrossFadeMorph(mainPlace,"Aiko","M127","M0",1f,2.0)
    tick shared &state 2.0
    Assert.Equal(Some 0f, morphWeight zone ref "M127")
    Assert.Equal(Some 0f, morphWeight zone ref "M0")
    tick shared &state 4.0
    Assert.Equal(Some 1f, morphWeight zone ref "M0")

[<Fact>]
let ``manual crossfade stays independent across sitting pause and interruption`` () =
    let baseAsset = mixedAsset ()
    let clips = [| for i,name in Array.indexed [|"SitDown";"SitIdle";"StandUp"|] ->
                        {correctiveClips.[1] with Name = name; FirstFrame = i*2} |]
    let tracks : Actor.MorphPlayback = { AutomaticCount = 1; Samples = [| 0f; 1f; 1f; 1f; 1f; 0f |]; ClipOffsets = [| 0; 2; 4 |] }
    let morphs = {Option.get baseAsset.Morphs with Names = [|"Fit";"Smile";"Blink"|]; Count = 3; Playback = Some tracks}
    let asset = {baseAsset with Morphs = Some morphs; Model = Actor.createModel {emptyModel () with Anims = clips}}
    let shared = headlessSharedWith (managerWith ["aiko",asset] [] [])
    let mutable state = newState ()
    let ref = placeAiko shared &state
    let zone = GameplayState.activeZone state
    let check now clip frame smile blink fit =
        tick shared &state now
        let live = &zone.Actors.Get(handleOf ref)
        let slots = live.Renderer.AnimationSlots.Slots
        slots.[0].Value <- {Actor.createSlot asset.Model.Model clip false with Frame = frame}
        ActorRender.simulate &live.Renderer 0f false Matrix4x4.Identity Quaternion.Identity
        let near a b = Assert.InRange(abs(a-b),0f,0.0001f)
        near smile (Option.get (morphWeight zone ref "Smile"))
        near blink (Option.get (morphWeight zone ref "Blink"))
        near fit live.Renderer.AutomaticWeights.[0]
    state.Cue <- Morph(mainPlace,"Aiko","Smile",0.5f,0.0)
    check 0.0 0 0f 0.5f 0f 0f
    state.Cue <- CrossFadeMorph(mainPlace,"Aiko","Smile","Blink",1f,4.0)
    check 0.0 0 0f 0.5f 0f 0f
    check 1.0 0 0.5f 0.375f 0.25f 0.5f
    check 1.0 0 0.5f 0.375f 0.25f 0.5f
    check 2.0 1 1f 0.25f 0.5f 1f
    state.Cue <- CrossFadeMorph(mainPlace,"Aiko","Blink","Smile",0.75f,2.0)
    check 2.0 1 1f 0.25f 0.5f 1f
    check 3.0 2 0.5f 0.5f 0.25f 0.5f
    check 4.0 2 1f 0.75f 0f 0f
    Assert.Equal("Fin",describe state.Cue)

[<Fact>]
let ``mixed Akane export keeps corrections through paused and interrupted cues when requested`` () =
    match Environment.GetEnvironmentVariable "SUGOI_MIXED_AKANE" with
    | null | "" -> ()
    | root ->
    let path name = IO.Path.Combine(root,name)
    let iqm = IO.File.ReadAllBytes(path "Akane.iqm")
    let model = Iqm.decode iqm
    let embedded = Option.get (ActorAsset.parseEmbeddedMorphs iqm model)
    let tracks = Option.get embedded.Playback
    let names = embedded.Names
    let morphs : ActorAsset.ActorMorphs =
        { Names = names; Count = names.Length; Playback = Some tracks; EntryBase = embedded.EntryBase; Buffer = Unchecked.defaultof<_> }
    let asset = {mixedAsset () with Model = Actor.createModel model; Morphs = Some morphs}
    let shared = headlessSharedWith (managerWith ["aiko",asset] [] [])
    let mutable state = newState ()
    let ref = placeAiko shared &state
    let zone = GameplayState.activeZone state
    let joy, eye = "Fcl_ALL_Joy", "Fcl_EYE_Close"
    let select clip =
        let live = &zone.Actors.Get(handleOf ref)
        let index = model.Anims |> Array.findIndex (fun a -> a.Name = "Akane | " + clip)
        live.Renderer.AnimationSlots.Slots.[0].Value <- Actor.createSlot model index false
    let check now playing frames smile blink fit =
        tick shared &state now
        let live = &zone.Actors.Get(handleOf ref)
        ActorRender.simulate &live.Renderer (frames/24f) playing Matrix4x4.Identity Quaternion.Identity
        let near a b = Assert.InRange(abs(a-b),0f,0.0001f)
        near smile (Option.get (morphWeight zone ref joy))
        near blink (Option.get (morphWeight zone ref eye))
        near fit live.Renderer.AutomaticWeights.[0]
    select "SitDown"
    state.Cue <- Morph(mainPlace,"Aiko",joy,0.5f,0.0)
    check 0.0 true 26f 0.5f 0f 0.513381f
    check 0.0 false 24f 0.5f 0f 0.513381f
    select "SitIdle"
    state.Cue <- CrossFadeMorph(mainPlace,"Aiko",joy,eye,1f,4.0)
    check 0.0 true 0f 0.5f 0f 1f
    check 2.0 true 48f 0.25f 0.5f 1f
    check 2.0 false 24f 0.25f 0.5f 1f
    state.Cue <- CrossFadeMorph(mainPlace,"Aiko",eye,joy,0.75f,2.0)
    check 2.0 true 0f 0.25f 0.5f 1f
    check 3.0 true 24f 0.5f 0.25f 1f
    check 4.0 true 24f 0.75f 0f 1f
    state.Cue <- CrossFadeMorph(mainPlace,"Aiko",joy,names.[0],1f,0.0)
    check 4.0 false 0f 0.75f 0f 1f
    select "StandUp"
    check 7.0 true 71f 0.75f 0f 0f

// ── Part-authored motion runtime (spec 122) ──

let private motionShared () : SharedState.SharedState =
    headlessSharedWith (managerWith [] [] [ "room", motionRoomAsset () ])

let private motionDefs () : Map<string, PartMotionDefinition> =
    Map.ofList [
        "left", Entity.Slide(Vector3(2.0f, 0.0f, 0.0f))
        "right", Entity.Swing(Vector3.UnitY, 90.0f) ]

let private partOf (zone: Zone.Zone) (ref: EntityRef) : Prop =
    let layer = (Zone.tryLayerForPart zone ref).Value
    layer.Parts.Get { Index = ref.Index; Generation = ref.Generation }

let private effectivePose (zone: Zone.Zone) (ref: EntityRef) : Transform =
    Entity.effectiveTransform (partOf zone ref)

let private partBody (zone: Zone.Zone) (ref: EntityRef) : Physics.BodyId =
    (partOf zone ref).Physics.Value.Body

let private motionState () =
    let shared = motionShared ()
    let mutable state = newState ()
    let zone = GameplayState.activeZone state
    ignore (installMotionLayer shared &state "room" "room" (motionDefs ()))
    shared, state, zone

[<Fact>]
let ``OpenPart and ClosePart move the leaf, restore solid collision and never change the authored pose`` () =
    let shared, state, zone = motionState ()
    let mutable state = state
    let left = motionRef zone "room" "left"
    let authored = (Zone.tryEntityAt zone left).Value.Transform

    state.Cue <- OpenPart(mainPlace, "room", "left", 1.0)
    tick shared &state 0.0
    Assert.Equal(1, zone.ActiveMotionCount)
    Assert.True(Physics.isBodySensor state.Physics (partBody zone left))
    Assert.True(PartMotion.sameTransform authored (Zone.tryEntityAt zone left).Value.Transform)

    tick shared &state 0.5
    Assert.True(Vector3.Distance(effectivePose zone left |> fun t -> t.Position, Vector3(1.0f, 0.0f, 0.0f)) < 1e-4f)
    Assert.Equal(1, zone.ActiveMotionCount)

    tick shared &state 1.0
    Assert.Equal(0, zone.ActiveMotionCount)
    Assert.True(Vector3.Distance((effectivePose zone left).Position, Vector3(2.0f, 0.0f, 0.0f)) < 1e-4f)
    Assert.False(Physics.isBodySensor state.Physics (partBody zone left))
    Assert.True(PartMotion.sameTransform authored (Zone.tryEntityAt zone left).Value.Transform)
    Assert.True(state.Cue.IsFin)

    // Closing returns exactly to the authored closed pose, solid throughout the stationary end.
    state.Cue <- ClosePart(mainPlace, "room", "left", 0.5)
    tick shared &state 1.0
    Assert.Equal(1, zone.ActiveMotionCount)
    tick shared &state 1.5
    Assert.Equal(0, zone.ActiveMotionCount)
    Assert.True(PartMotion.sameTransform authored (effectivePose zone left))
    Assert.False(Physics.isBodySensor state.Physics (partBody zone left))

[<Fact>]
let ``stationary targets and duration zero complete immediately and never become sensors`` () =
    let shared, state, zone = motionState ()
    let mutable state = state
    let left = motionRef zone "room" "left"

    state.Cue <- ClosePart(mainPlace, "room", "left", 1.0)
    tick shared &state 0.0
    Assert.Equal(0, zone.ActiveMotionCount)
    Assert.True(state.Cue.IsFin)
    Assert.False(Physics.isBodySensor state.Physics (partBody zone left))
    Assert.True(PartMotion.sameTransform (Zone.tryEntityAt zone left).Value.Transform (effectivePose zone left))

    state.Cue <- SetPartOpenness(mainPlace, "room", "left", 0.5, 0.0)
    tick shared &state 0.0
    Assert.True(state.Cue.IsFin)
    Assert.Equal(0, zone.ActiveMotionCount)
    Assert.True(Vector3.Distance((effectivePose zone left).Position, Vector3(1.0f, 0.0f, 0.0f)) < 1e-4f)
    Assert.False(Physics.isBodySensor state.Physics (partBody zone left))

    // Repeating the same target is immediately complete and stays solid.
    state.Cue <- SetPartOpenness(mainPlace, "room", "left", 0.5, 1.0)
    tick shared &state 0.0
    Assert.True(state.Cue.IsFin)
    Assert.Equal(0, zone.ActiveMotionCount)
    Assert.False(Physics.isBodySensor state.Physics (partBody zone left))

[<Fact>]
let ``non-finite duration and openness are diagnostic no-ops and openness is confined`` () =
    let shared, state, zone = motionState ()
    let mutable state = state
    let left = motionRef zone "room" "left"

    Diagnostics.clear ()
    state.Cue <- OpenPart(mainPlace, "room", "left", Double.NaN)
    tick shared &state 0.0
    Assert.True(state.Cue.IsFin)
    Assert.Equal(0, zone.ActiveMotionCount)
    Assert.Contains("duration must be finite", Diagnostics.lastMessage ())

    Diagnostics.clear ()
    state.Cue <- SetPartOpenness(mainPlace, "room", "left", Double.PositiveInfinity, 1.0)
    tick shared &state 0.0
    Assert.True(state.Cue.IsFin)
    Assert.Equal(0, zone.ActiveMotionCount)
    Assert.Contains("openness must be finite", Diagnostics.lastMessage ())

    // Out-of-range openness is confined to 1.
    state.Cue <- SetPartOpenness(mainPlace, "room", "left", 5.0, 0.0)
    tick shared &state 0.0
    Assert.True(state.Cue.IsFin)
    Assert.True(Vector3.Distance((effectivePose zone left).Position, Vector3(2.0f, 0.0f, 0.0f)) < 1e-4f)

[<Fact>]
let ``a sequence waits for the motion and continues in the same tick it completes`` () =
    let shared, state, zone = motionState ()
    let mutable state = state
    let left = motionRef zone "room" "left"
    state.Cue <- seqOf [ OpenPart(mainPlace, "room", "left", 1.0); SetPartOpenness(mainPlace, "room", "left", 0.25, 0.0) ]

    tick shared &state 0.0
    Assert.Equal(1, zone.ActiveMotionCount)
    Assert.False state.Cue.IsFin
    tick shared &state 0.5
    Assert.Equal(1, zone.ActiveMotionCount)
    Assert.False state.Cue.IsFin
    tick shared &state 1.0
    Assert.Equal(0, zone.ActiveMotionCount)
    Assert.True state.Cue.IsFin
    Assert.True(Vector3.Distance((effectivePose zone left).Position, Vector3(0.5f, 0.0f, 0.0f)) < 1e-4f)

[<Fact>]
let ``Parallel leaves move and reverse independently`` () =
    let shared, state, zone = motionState ()
    let mutable state = state
    let left = motionRef zone "room" "left"
    let right = motionRef zone "room" "right"
    state.Cue <- Parallel(OpenPart(mainPlace, "room", "left", 1.0), OpenPart(mainPlace, "room", "right", 1.0))
    tick shared &state 0.0
    Assert.Equal(2, zone.ActiveMotionCount)
    tick shared &state 0.5
    let leftMid = effectivePose zone left
    let rightMid = effectivePose zone right

    // Replace with a closing Parallel: both start from their current effective poses.
    state.Cue <- Parallel(ClosePart(mainPlace, "room", "left", 1.0), ClosePart(mainPlace, "room", "right", 1.0))
    tick shared &state 0.5
    Assert.Equal(2, zone.ActiveMotionCount)
    Assert.True(PartMotion.sameTransform leftMid (effectivePose zone left))
    Assert.True(PartMotion.sameTransform rightMid (effectivePose zone right))
    tick shared &state 1.5
    Assert.Equal(0, zone.ActiveMotionCount)
    Assert.True(PartMotion.sameTransform (Zone.tryEntityAt zone left).Value.Transform (effectivePose zone left))
    Assert.True(PartMotion.sameTransform (Zone.tryEntityAt zone right).Value.Transform (effectivePose zone right))

[<Fact>]
let ``missing ambiguous non-resident and static targets are diagnostic no-ops`` () =
    let shared, state, zone = motionState ()
    let mutable state = state
    let cases =
        [ "missing zone", OpenPart("ghost", "room", "left", 1.0)
          "missing layer", OpenPart(mainPlace, "ghost", "left", 1.0)
          "missing part", OpenPart(mainPlace, "room", "ghost", 1.0) ]
    for (label, cue) in cases do
        Diagnostics.clear ()
        state.Cue <- cue
        tick shared &state 0.0
        Assert.True(state.Cue.IsFin, label)
        Assert.Equal(0, zone.ActiveMotionCount)
        Assert.NotEqual("", Diagnostics.lastMessage ())

    // Ambiguous live name: duplicate 'left'.
    let layer = (Zone.tryLayerForPart zone (motionRef zone "room" "left")).Value
    let binding = { AssetId = None; SubmeshIndex = 0; SubmeshCount = 1 }
    ignore (Zone.spawnPartBinding zone state.Physics shared.Assets layer.PartEpoch (entity "left") binding)
    Diagnostics.clear ()
    state.Cue <- OpenPart(mainPlace, "room", "left", 1.0)
    tick shared &state 0.0
    Assert.True(state.Cue.IsFin)
    Assert.Equal(0, zone.ActiveMotionCount)
    Assert.Contains("ambiguous", Diagnostics.lastMessage ())

    // Non-resident layer is a no-op too.
    let unloaded = Zone.createLayer zone "room" "parked"
    let unloaded = { unloaded with Settings = { TestSupport.testLayerSettings with Streaming = Manual false } }
    do Zone.installLayer zone state.Physics shared.Assets unloaded
    state.Cue <- OpenPart(mainPlace, "parked", "wall", 1.0)
    tick shared &state 0.0
    Assert.True(state.Cue.IsFin)
    Assert.Equal(0, zone.ActiveMotionCount)

[<Fact>]
let ``trigger enter and exit cues start and reverse part motion`` () =
    let shared, state, zone = motionState ()
    let mutable state = state
    let left = motionRef zone "room" "left"
    let actor = zone.Actors.Add(actor "hero")
    zone.Player <- ValueSome actor
    let trigger = Zone.spawnTrigger zone (entity "door")
    let payload = Zone.captureTrigger zone trigger
    do Zone.setTrigger zone trigger
        { payload with
            Cues = { Enter = OpenPart(mainPlace, "room", "left", 1.0)
                     Exit = ClosePart(mainPlace, "room", "left", 1.0)
                     Interact = Fin } }
    let mutable closest = ValueNone
    do Systems.updateTriggers zone &closest &state.Cue
    tick shared &state 0.0
    Assert.Equal(1, zone.ActiveMotionCount)
    tick shared &state 0.5
    let mid = effectivePose zone left
    Assert.True(mid.Position.X > 0.0f && mid.Position.X < 2.0f)

    // Move the player out: exit forks a close from the current effective pose in the same tick.
    let actorRefValue = actorRef actor.Index actor.Generation
    do Zone.setTransform zone state.Physics actorRefValue { transformIdentity with Position = Vector3(100.0f, 0.0f, 0.0f) }
    do Systems.updateTriggers zone &closest &state.Cue
    tick shared &state 0.5
    Assert.True(PartMotion.sameTransform mid (effectivePose zone left))
    tick shared &state 1.5
    Assert.Equal(0, zone.ActiveMotionCount)
    Assert.True(PartMotion.sameTransform (Zone.tryEntityAt zone left).Value.Transform (effectivePose zone left))

[<Fact>]
let ``interruption starts from the current pose and a recreated zone never matches an old token`` () =
    let shared, state, zone = motionState ()
    let mutable state = state
    let left = motionRef zone "room" "left"
    state.Cue <- OpenPart(mainPlace, "room", "left", 2.0)
    tick shared &state 0.0
    tick shared &state 0.5
    let mid = effectivePose zone left
    let oldToken = state.NextPartMotionToken
    // Cross-type: change the definition to a swing while the slide is in flight, then close.
    let layer = (Zone.tryLayerForPart zone left).Value
    Zone.setPartMotion zone layer.Id "left" (Some (Entity.Swing(Vector3.UnitY, 45.0f)))
    state.Cue <- ClosePart(mainPlace, "room", "left", 1.0)
    tick shared &state 0.5
    Assert.True(PartMotion.sameTransform mid (effectivePose zone left))
    tick shared &state 1.5
    Assert.True(PartMotion.sameTransform (Zone.tryEntityAt zone left).Value.Transform (effectivePose zone left))

    // A recreated zone cannot match an old waiting token.
    let mutable waiting = PartMotionState("OpenPart", mainPlace, oldToken)
    let oldZone = state.Zones.[mainPlace]
    let replacement = TestSupport.newZone ()
    state.Zones.[mainPlace] <- replacement
    let layer2 = installMotionLayer shared &state "room" "room" (motionDefs ())
    let left2 = motionRef replacement "room" "left"
    let newCue = Parallel(waiting, OpenPart(mainPlace, "room", "left", 1.0))
    state.Cue <- newCue
    tick shared &state 2.0
    // The old token is not in the new zone, so its wait finishes while the new motion is active.
    Assert.Equal(1, replacement.ActiveMotionCount)
    let tokens = [ for i in 0 .. replacement.ActiveMotionCount - 1 -> replacement.ActiveMotions.[i].Token ]
    Assert.DoesNotContain(oldToken, tokens)
    Assert.NotEqual(oldToken, replacement.ActiveMotions.[0].Token)
    ignore oldZone

[<Fact>]
let ``an idle part-motion zone and an in-flight motion tick allocate nothing`` () =
    let shared, state, zone = motionState ()
    let mutable state = state
    ignore zone

    // Idle: a zone with a motion-bearing layer but no active motion does no per-frame work.
    state.Cue <- Fin
    for _ in 1 .. 50 do tick shared &state 0.5
    assertAllocatesNothing 50 2000 (fun () -> tick shared &state 0.5)

    // In flight: advancing the active motion interpolates, updates the body and marks dirty without allocating.
    state.Cue <- OpenPart(mainPlace, "room", "left", 1000.0)
    tick shared &state 0.0
    Assert.Equal(1, (GameplayState.activeZone state).ActiveMotionCount)
    for _ in 1 .. 50 do tick shared &state 0.5
    let mutable now = 1.0
    assertAllocatesNothing 50 1000 (fun () ->
        now <- now + 0.001
        tick shared &state now)
