module AvailabilityTests

// Time gating (spec 104): a trigger prompts and fires only inside its weekday/period window. Because
// the update clears a trigger's inside state while the volume is unavailable, the window opening
// with the player already inside is a fresh rising edge. Availability gates new firings only: a cue
// already forked into the run is not cancelled when its trigger's window closes.

open Xunit
open System.Numerics
open Prime
open Entity
open Systems
open Cue
open TestSupport

// A zone whose only actor is the designated player, standing at `position`.
let private zoneWithPlayer (position: Vector3) : Zone.Zone =
    let zone = Zone.create ()
    let hero : Actor =
        { State =
            { Base = { entity "hero" with Transform = { transformIdentity with Position = position } }
              AssetId = "character"
              ShowCollider = false
              Physics = dynamicPhysics
              Availability = Clock.Always }
          Physics = None
          Renderer = Unchecked.defaultof<ActorRender.ActorRender> }
    zone.Player <- ValueSome (zone.Actors.Add hero)
    zone

// A two-metre-radius, three-metre-high trigger at `position` with the given window and cue.
let private add (zone: Zone.Zone) (position: Vector3) (interactable: bool) (cue: Cue) (availability: Clock.Availability) : EntityRef =
    let ref = Zone.spawnTrigger zone { entity "area" with Transform = { transformIdentity with Position = position } }
    do Zone.setTrigger
        zone
        ref
        { (Zone.captureTrigger zone ref) with
            Radius = 2.0f
            Height = 3.0f
            Interactable = interactable
            Prompt = (if interactable then "Talk" else "")
            Cue = cue
            Availability = availability }
    ref

// One trigger update at `clock`, returning the cue as it now stands and the tracked trigger.
let private step (clock: Clock.Clock) (zone: Zone.Zone) (cue: Cue) : Cue * EntityRef voption =
    let mutable c = cue
    let mutable closest = ValueNone
    do updateTriggers clock zone &closest &c
    c, closest

let private monday (period: Clock.Period) : Clock.Clock = { Day = 1; Period = period }

let private mondayMorning =
    Clock.Only(Set.singleton Clock.Monday, Set.singleton Clock.Morning)

// A manager whose one actor asset carries the clips a move op needs, so the real spawn and animation paths
// run with no device (the `CueTests` fixture, kept local to the actor cases here).
let private moveShared () : SharedState.SharedState =
    let anim (name: string) : Iqm.Anim =
        { Name = name; FirstFrame = 0; NumFrames = 2; FrameRate = 24.0f; Loop = true }
    let model = { emptyModel () with Anims = [| anim "Idle"; anim "Jog" |] }
    let asset = { actorAsset "aiko" with Bounds = { Min = Vector3.Zero; Max = Vector3.One }; Model = Actor.createModel model }
    headlessSharedWith (managerWith [ "aiko", asset ] [] [])

// A headless state whose active zone holds one actor placement with the given window.
let private placeAiko (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) (availability: Clock.Availability) : EntityRef =
    let zone = GameplayState.activeZone state
    Zone.spawnActor
        zone
        state.Physics
        shared.Assets
        { Base = entity "Aiko"
          AssetId = "aiko"
          ShowCollider = false
          Physics = dynamicPhysics
          Availability = availability }

// ── Trigger windows ──

[<Fact>]
let ``a new trigger is always available`` () =
    let zone = Zone.create ()
    let ref = Zone.spawnTrigger zone (entity "area")
    Assert.Equal(Clock.Always, (Zone.tryTriggerAt zone ref).Value.State.Availability)

[<Fact>]
let ``an interactable trigger outside its window is not tracked`` () =
    let zone = zoneWithPlayer (Vector3(0.0f, 1.0f, 0.0f))
    let ref = add zone Vector3.Zero true Fin mondayMorning

    let (_, trackedAtLunch) = step (monday Clock.Lunch) zone Fin
    Assert.True(ValueOption.isNone trackedAtLunch)

    let (_, trackedInWindow) = step (monday Clock.Morning) zone Fin
    Assert.Equal(ValueSome ref, trackedInWindow)

[<Fact>]
let ``a non-interactable trigger fires on the rising edge of its window`` () =
    let zone = zoneWithPlayer (Vector3(0.0f, 1.0f, 0.0f))
    let ref = add zone Vector3.Zero false (Wait 1.0) mondayMorning

    // Before the window: nothing fires and the trigger is not inside.
    let (beforeCue, _) = step (monday Clock.Lunch) zone Fin
    Assert.Equal(Fin, beforeCue)
    Assert.False((Zone.tryTriggerAt zone ref).Value.Triggered)

    // The window opens with the player already inside: one fire.
    let (firedCue, _) = step (monday Clock.Morning) zone Fin
    Assert.NotEqual(Fin, firedCue)

    // Still inside, still in the window: not a second entry.
    let (again, _) = step (monday Clock.Morning) zone Fin
    Assert.Equal(Fin, again)

    // The window closes: the inside state resets, so the next opening is a fresh edge.
    let (closed, _) = step (monday Clock.Lunch) zone Fin
    Assert.Equal(Fin, closed)
    Assert.False((Zone.tryTriggerAt zone ref).Value.Triggered)

    let (reopened, _) = step ({ Day = 8; Period = Clock.Morning }) zone Fin
    Assert.NotEqual(Fin, reopened)

[<Fact>]
let ``a trigger cue already fired continues after its window closes`` () =
    let zone = zoneWithPlayer (Vector3(0.0f, 1.0f, 0.0f))
    let ref = add zone Vector3.Zero false (Wait 1.0) mondayMorning

    let (fired, _) = step (monday Clock.Morning) zone Fin
    Assert.NotEqual(Fin, fired)

    let (still, _) = step (monday Clock.Lunch) zone fired
    Assert.Equal(fired, still)
    Assert.False((Zone.tryTriggerAt zone ref).Value.Triggered)

[<Fact>]
let ``the nearest in-window interactable trigger wins`` () =
    let zone = zoneWithPlayer (Vector3(0.0f, 1.0f, 0.0f))
    // At the player's feet: nearer than `near`, but only available on Monday morning.
    let scheduled = add zone Vector3.Zero true Fin mondayMorning
    let near = add zone (Vector3(0.5f, 0.0f, 0.0f)) true Fin Clock.Always

    // At lunch the nearer trigger is scheduled out, so the further available one is tracked.
    let (_, trackedAtLunch) = step (monday Clock.Lunch) zone Fin
    Assert.Equal(ValueSome near, trackedAtLunch)

    // In the window the scheduled trigger is in play and, being nearer, wins.
    let (_, trackedInWindow) = step (monday Clock.Morning) zone Fin
    Assert.Equal(ValueSome scheduled, trackedInWindow)

// ── Actor placements ──

[<Fact>]
let ``a new actor is always available`` () =
    Assert.Equal(Clock.Always, (actor "aiko").State.Availability)

[<Fact>]
let ``presence follows the window, attaching and detaching the body`` () =
    let shared = moveShared ()
    let mutable state = headlessState ()
    let zone = GameplayState.activeZone state
    let ref = placeAiko shared &state mondayMorning
    let body = (zone.Actors.Get { Index = ref.Index; Generation = ref.Generation }).Physics.Value.Body

    // Outside the window: absent, so no body takes part in the step.
    do reconcileActorPresence (monday Clock.Lunch) state.Physics zone
    Assert.False(Physics.isAdded state.Physics body)

    // The window opens: the body comes back, at the placement's transform.
    do reconcileActorPresence (monday Clock.Morning) state.Physics zone
    Assert.True(Physics.isAdded state.Physics body)
    let attachment = (zone.Actors.Get { Index = ref.Index; Generation = ref.Generation }).Physics.Value
    let struct (position, _) = Physics.getBodyTransform state.Physics body
    Assert.Equal(Zone.capsuleCenter (Zone.captureActor zone ref).Base.Transform attachment.Collider, position)

    // Present already: a second reconcile changes nothing.
    do reconcileActorPresence (monday Clock.Morning) state.Physics zone
    Assert.True(Physics.isAdded state.Physics body)

[<Fact>]
let ``an out-of-window actor is not resolved by a cue op`` () =
    let shared = moveShared ()
    let mutable state = headlessState ()
    let zone = GameplayState.activeZone state
    do ignore (placeAiko shared &state mondayMorning)

    // Scheduled out: the remove performs nothing and the cue finishes.
    state.Clock <- monday Clock.Lunch
    state.Cue <- RemoveActor(GameplayState.startZone, "Aiko")
    CueEngine.tick shared &state 0.0
    Assert.Equal("Fin", describe state.Cue)
    Assert.Equal(1u, zone.Actors.Count)

    // In the window she resolves, so the same op removes her.
    state.Clock <- monday Clock.Morning
    state.Cue <- RemoveActor(GameplayState.startZone, "Aiko")
    CueEngine.tick shared &state 0.0
    Assert.Equal(0u, zone.Actors.Count)

[<Fact>]
let ``an in-flight move stops when the actor's window closes`` () =
    let shared = moveShared ()
    let mutable state = headlessState ()
    state.Clock <- monday Clock.Morning
    let zone = GameplayState.activeZone state
    do ignore (placeAiko shared &state mondayMorning)
    do ignore (Zone.spawnWaypoint zone { entity "there" with Transform = { transformIdentity with Position = Vector3(4.0f, 0.0f, 0.0f) } })

    state.Cue <- MoveActor("Aiko", "there", 2.0, "Jog", "Idle")
    CueEngine.tick shared &state 0.0
    Assert.True((match state.Cue with MoveActorState _ -> true | _ -> false), "expected the move to begin")

    // Her window closes while she is still walking, so the handle-based resolver no longer finds a live
    // placement and the op ends (spec 104: an absent actor is not addressable, in flight or not).
    state.Clock <- monday Clock.Lunch
    CueEngine.tick shared &state 0.1
    Assert.Equal("Fin", describe state.Cue)

// ── Disabled placements ──

[<Fact>]
let ``a disabled placement is absent even inside her window`` () =
    let shared = moveShared ()
    let mutable state = headlessState ()
    let zone = GameplayState.activeZone state
    let disabled =
        { Base = { entity "Aiko" with Enabled = false }
          AssetId = "aiko"
          ShowCollider = false
          Physics = dynamicPhysics
          Availability = Clock.Always }
    let ref = Zone.spawnActor zone state.Physics shared.Assets disabled
    let body = (zone.Actors.Get { Index = ref.Index; Generation = ref.Generation }).Physics.Value.Body

    // `Enabled` is folded into the one presence predicate, so a disabled placement has no body either.
    do reconcileActorPresence Clock.start state.Physics zone
    Assert.False(Physics.isAdded state.Physics body)

    let captured = Zone.captureActor zone ref
    Assert.False(actorPresent Clock.start captured)
    Assert.True(actorPresent Clock.start { captured with Base = { captured.Base with Enabled = true } })

    // And a cue op addressed to her does not resolve while she is disabled.
    state.Cue <- RemoveActor(GameplayState.startZone, "Aiko")
    CueEngine.tick shared &state 0.0
    Assert.Equal(1u, zone.Actors.Count)

// ── Undo ──

[<Fact>]
let ``an actor availability edit is one undoable step`` () =
    let shared = moveShared ()
    let mutable state = headlessState ()
    let zone = GameplayState.activeZone state
    let ref = placeAiko shared &state Clock.Always

    Selection.updateActorAvailabilityRef shared &state ref mondayMorning
    Assert.Single(state.Editor.Undo.Applied) |> ignore
    Assert.Equal(mondayMorning, (Zone.captureActor zone ref).Availability)

    Undo.undoHistory shared &state
    Assert.Equal(Clock.Always, (Zone.captureActor zone ref).Availability)

    Undo.redoHistory shared &state
    Assert.Equal(mondayMorning, (Zone.captureActor zone ref).Availability)

    // An unchanged value records nothing, so merely drawing the control is not an edit.
    Selection.updateActorAvailabilityRef shared &state ref mondayMorning
    Assert.Single(state.Editor.Undo.Applied) |> ignore

[<Fact>]
let ``a trigger availability edit is one undoable step`` () =
    let shared = headlessShared ()
    let mutable state = headlessState ()
    let zone = GameplayState.activeZone state
    let ref = Zone.spawnTrigger zone (entity "area")

    Selection.updateTriggerRef shared &state ref (fun t -> { t with Availability = mondayMorning })
    Assert.Single(state.Editor.Undo.Applied) |> ignore
    Assert.Equal(mondayMorning, (Zone.captureTrigger zone ref).Availability)

    Undo.undoHistory shared &state
    Assert.Equal(Clock.Always, (Zone.captureTrigger zone ref).Availability)
