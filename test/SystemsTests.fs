module SystemsTests

// Trigger detection: the containment rule (a cylinder around the player) and the nearest
// interactable tracking. The update reads the player's *entity* position, which the
// play-mode body sync has already written, so it needs no physics world and no graphics
// device — a zone, an actor, and the player designation are enough.

open Xunit
open System.Numerics
open Entity
open Systems
open Cue
open TestSupport

// A zone whose only actor is the designated player, standing at `position`.
let private zoneWithPlayer (position: Vector3) : Zone.Zone =
    let zone = TestSupport.newZone ()
    let hero : Actor =
        { State =
            { Base = { entity "hero" with Transform = { transformIdentity with Position = position } }
              AssetId = "character"
              ShowCollider = false
              Physics = dynamicPhysics
              Shader = None }
          Physics = None
          Renderer = Unchecked.defaultof<ActorRender.ActorRender> }
    zone.Player <- ValueSome (zone.Actors.Add hero)
    zone

// A trigger at `position`, with the given shape and settings.
let private add (zone: Zone.Zone) (position: Vector3) (radius: float32) (height: float32) (interactable: bool) (enabled: bool) (prompt: string) : EntityRef =
    let ref = Zone.spawnTrigger zone { entity "area" with Transform = { transformIdentity with Position = position } }
    let payload = Zone.captureTrigger zone ref
    do Zone.setTrigger
        zone
        ref
        { payload with
            Radius = radius
            Height = height
            Cues = (if interactable then { noTriggerCues with Interact = Wait 1.0 } else noTriggerCues)
            Prompt = prompt
            Base = { payload.Base with Enabled = enabled } }
    ref

// The nearest interactable trigger the player is inside, after an update — the out-parameter
// `updateTriggers` writes into.
let private tracked (zone: Zone.Zone) : EntityRef voption =
    let mutable closest = ValueNone
    let mutable cue = Fin
    do updateTriggers zone &closest &cue
    closest

// Whether the trigger reports the player inside, after an update.
let private inside (zone: Zone.Zone) (ref: EntityRef) : bool =
    let mutable closest = ValueNone
    let mutable cue = Fin
    do updateTriggers zone &closest &cue
    (Zone.tryTriggerAt zone ref).Value.Triggered

// Move the designated player to `position`, writing through the slot as the play-mode body sync does.
let private movePlayer (zone: Zone.Zone) (position: Vector3) : unit =
    let handle = zone.Player.Value
    let actor = &zone.Actors.Get handle
    let baseEntity = { actor.State.Base with Transform = { actor.State.Base.Transform with Position = position } }
    actor <- { actor with State = { actor.State with Base = baseEntity } }

// Give a trigger an authored enter cue.
let private setCue (zone: Zone.Zone) (ref: EntityRef) (cue: Cue) : unit =
    let payload = (Zone.tryTriggerAt zone ref).Value
    do Zone.setTrigger zone ref { payload.State with Cues = { payload.State.Cues with Enter = cue } }

// Give a trigger an authored cue for one event.
let private setEventCue (zone: Zone.Zone) (ref: EntityRef) (event: TriggerEvent) (cue: Cue) : unit =
    let payload = (Zone.tryTriggerAt zone ref).Value
    do Zone.setTrigger zone ref { payload.State with Cues = withEventCue event cue payload.State.Cues }

let private setEnabled (zone: Zone.Zone) (ref: EntityRef) (enabled: bool) : unit =
    let payload = (Zone.tryTriggerAt zone ref).Value
    do Zone.setTrigger zone ref { payload.State with Base = { payload.State.Base with Enabled = enabled } }

let private addActor (zone: Zone.Zone) (name: string) (position: Vector3) =
    let actor : Actor =
        { State =
            { Base = { entity name with Transform = { transformIdentity with Position = position } }
              AssetId = "character"
              ShowCollider = false
              Physics = dynamicPhysics
              Shader = None }
          Physics = None
          Renderer = Unchecked.defaultof<ActorRender.ActorRender> }
    zone.Actors.Add actor

// Step the trigger update into an existing running cue.
let private stepCue (zone: Zone.Zone) (cue: byref<Cue>) : EntityRef voption =
    let mutable closest = ValueNone
    do updateTriggers zone &closest &cue
    closest

// ── Containment ──

[<Fact>]
let ``containment includes the radius and the base and top boundaries`` () =
    let cases =
        [ "inside the volume", Vector3(0.0f, 1.0f, 0.0f), true
          "on the radius", Vector3(2.0f, 1.0f, 0.0f), true
          "on the base", Vector3(0.0f, 0.0f, 0.0f), true
          "on the top", Vector3(0.0f, 3.0f, 0.0f), true
          "just beyond the radius", Vector3(2.001f, 1.0f, 0.0f), false
          "just above the top", Vector3(0.0f, 3.001f, 0.0f), false
          "just below the base", Vector3(0.0f, -0.001f, 0.0f), false
          "far away horizontally", Vector3(10.0f, 1.0f, 0.0f), false ]

    for (label, playerPosition, expected) in cases do
        let zone = zoneWithPlayer playerPosition
        let ref = add zone Vector3.Zero 2.0f 3.0f false true ""
        Assert.True((expected = inside zone ref), sprintf "expected %b for a player %s" expected label)

[<Fact>]
let ``the volume is not affected by the trigger's rotation or scale`` () =
    let zone = zoneWithPlayer (Vector3(0.0f, 1.0f, 0.0f))
    let ref = add zone Vector3.Zero 2.0f 3.0f false true ""
    let payload = (Zone.tryTriggerAt zone ref).Value

    do Zone.setTransform
        zone
        (Physics.create ())
        ref
        { transformIdentity with
            Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 1.2f)
            Scale = Vector3(8.0f, 8.0f, 8.0f) }

    Assert.True(inside zone ref)
    Assert.Equal(2.0f, (Zone.tryTriggerAt zone ref).Value.State.Radius)
    Assert.Equal(payload.State.Height, (Zone.tryTriggerAt zone ref).Value.State.Height)

[<Fact>]
let ``standing inside stays inside across updates`` () =
    let zone = zoneWithPlayer (Vector3(0.5f, 1.0f, 0.5f))
    let ref = add zone Vector3.Zero 2.0f 3.0f false true ""

    // Remaining inside is a state, not an event: repeated updates keep reporting it.
    for _ in 1 .. 5 do
        Assert.True(inside zone ref)

// ── Disabled, and no player ──

[<Fact>]
let ``a disabled trigger never reports the player inside`` () =
    let zone = zoneWithPlayer (Vector3(0.0f, 1.0f, 0.0f))
    let ref = add zone Vector3.Zero 2.0f 3.0f false false ""
    Assert.False(inside zone ref)

    // It is also never the tracked interactable, and re-enabling detects again.
    let interactable = add zone Vector3.Zero 2.0f 3.0f true false "Look"
    Assert.True(ValueOption.isNone (tracked zone))
    Assert.False(inside zone interactable)

[<Fact>]
let ``with no live player nothing is inside`` () =
    let noneDesignated = TestSupport.newZone ()
    let ref = add noneDesignated Vector3.Zero 2.0f 3.0f false true ""
    Assert.False(inside noneDesignated ref)

    // A designation whose actor no longer resolves is the same as no designation.
    let zone = zoneWithPlayer (Vector3(0.0f, 1.0f, 0.0f))
    let area = add zone Vector3.Zero 2.0f 3.0f false true ""
    let handle = zone.Player.Value
    zone.Player <- ValueSome { handle with Generation = handle.Generation + 1u }

    Assert.False(inside zone area)
    Assert.True(ValueOption.isNone (tracked zone))

// ── Overlap and interactable tracking ──

[<Fact>]
let ``overlapping triggers each report the player inside`` () =
    let zone = zoneWithPlayer (Vector3(0.0f, 1.0f, 0.0f))
    let first = add zone Vector3.Zero 2.0f 3.0f false true ""
    let second = add zone (Vector3(1.0f, 0.0f, 0.0f)) 2.0f 3.0f false true ""

    do tracked zone |> ignore

    Assert.True((Zone.tryTriggerAt zone first).Value.Triggered)
    Assert.True((Zone.tryTriggerAt zone second).Value.Triggered)

[<Fact>]
let ``the nearest interactable trigger the player is inside is the tracked one`` () =
    let zone = zoneWithPlayer (Vector3(0.0f, 1.0f, 0.0f))
    let far = add zone (Vector3(6.0f, 0.0f, 0.0f)) 8.0f 3.0f true true "Far"
    let near = add zone (Vector3(2.0f, 0.0f, 0.0f)) 8.0f 3.0f true true "Near"

    // Both contain the player; the nearer one is answered.
    match tracked zone with
    | ValueSome tracked -> Assert.Equal<EntityRef>(near, tracked)
    | ValueNone -> Assert.Fail "expected the nearer interactable trigger"

    // The prompt is what an overlay shows, and it comes from the tracked trigger.
    Assert.Equal("Near", (Zone.tryTriggerAt zone near).Value.State.Prompt)
    Assert.True((Zone.tryTriggerAt zone far).Value.Triggered)

[<Fact>]
let ``a non-interactable trigger is never the tracked one`` () =
    let zone = zoneWithPlayer (Vector3(0.0f, 1.0f, 0.0f))
    let plain = add zone Vector3.Zero 4.0f 3.0f false true ""
    Assert.True(ValueOption.isNone (tracked zone))
    Assert.True((Zone.tryTriggerAt zone plain).Value.Triggered)

[<Fact>]
let ``leaving clears the inside state and the tracked trigger`` () =
    let zone = zoneWithPlayer (Vector3(0.0f, 1.0f, 0.0f))
    let ref = add zone Vector3.Zero 2.0f 3.0f true true "Look"
    Assert.Equal(ValueSome ref, (tracked zone))

    // Move the player well outside the volume.
    let handle = zone.Player.Value
    let actor = &zone.Actors.Get handle
    actor <- { actor with State.Base.Transform = { actor.State.Base.Transform with Position = Vector3(20.0f, 1.0f, 0.0f) } }

    Assert.True(ValueOption.isNone (tracked zone))
    Assert.False((Zone.tryTriggerAt zone ref).Value.Triggered)

// ── Firing the authored cue (spec 058) ──

// Run one trigger update against `cue` and return the cue as it now stands and the tracked trigger.
let private step (zone: Zone.Zone) (cue: Cue) : Cue * EntityRef voption =
    let mutable c = cue
    let mutable closest = ValueNone
    do updateTriggers zone &closest &c
    c, closest

[<Fact>]
let ``entering a trigger forks its authored cue beside the running cue`` () =
    let zone = zoneWithPlayer (Vector3(20.0f, 1.0f, 0.0f)) // outside to begin
    let ref = add zone Vector3.Zero 2.0f 3.0f false true ""
    do setCue zone ref (Wait 1.0)

    // Outside: nothing fires.
    let (unfired, _) = step zone Fin
    match unfired with
    | Fin -> ()
    | _ -> Assert.Fail "nothing should fire while the player is outside"

    // Step inside: the trigger's cue is forked in beside the running one, undisturbed.
    do movePlayer zone (Vector3(0.0f, 1.0f, 0.0f))
    let (fired, _) = step zone (Wait 5.0)
    match fired with
    | Parallel (Wait running, Wait arrived) ->
        Assert.Equal(5.0, running)
        Assert.Equal(1.0, arrived)
    | other -> Assert.Fail(sprintf "expected the forked cue beside the running one, got %A" other)
    Assert.True((Zone.tryTriggerAt zone ref).Value.Triggered)

[<Fact>]
let ``remaining inside does not fire the trigger again`` () =
    let zone = zoneWithPlayer (Vector3(0.0f, 1.0f, 0.0f))
    let ref = add zone Vector3.Zero 2.0f 3.0f false true ""
    do setCue zone ref (Wait 1.0)

    // The first update is the entry: it fires.
    let (entered, _) = step zone Fin
    match entered with
    | Wait seconds -> Assert.Equal(1.0, seconds)
    | other -> Assert.Fail(sprintf "expected the trigger's cue to be forked, got %A" other)

    // The second, still inside, is not an entry: nothing fires.
    let (again, _) = step zone Fin
    match again with
    | Fin -> ()
    | _ -> Assert.Fail "the trigger must not fire again while the player remains inside"

[<Fact>]
let ``leaving and re-entering fires the trigger again`` () =
    let zone = zoneWithPlayer (Vector3(0.0f, 1.0f, 0.0f))
    let ref = add zone Vector3.Zero 2.0f 3.0f false true ""
    do setCue zone ref (Wait 1.0)
    let (_, _) = step zone Fin // enter: fires

    do movePlayer zone (Vector3(20.0f, 1.0f, 0.0f))
    let (left, _) = step zone Fin
    match left with
    | Fin -> ()
    | _ -> Assert.Fail "leaving must not fire"

    do movePlayer zone (Vector3(0.0f, 1.0f, 0.0f))
    let (refired, _) = step zone Fin
    match refired with
    | Wait seconds -> Assert.Equal(1.0, seconds)
    | other -> Assert.Fail(sprintf "expected a re-fire on re-entry, got %A" other)

[<Fact>]
let ``an empty cue, a disabled trigger and no live player fire nothing`` () =
    let zone = zoneWithPlayer (Vector3(0.0f, 1.0f, 0.0f))
    let empty = add zone Vector3.Zero 2.0f 3.0f false true ""

    let (withEmpty, _) = step zone Fin
    match withEmpty with
    | Fin -> ()
    | _ -> Assert.Fail "an empty cue must fire nothing"
    Assert.True((Zone.tryTriggerAt zone empty).Value.Triggered)

    let disabled = add zone (Vector3(4.0f, 0.0f, 0.0f)) 8.0f 3.0f false false ""
    do setCue zone disabled (Wait 1.0)
    let (withDisabled, _) = step zone Fin
    match withDisabled with
    | Fin -> ()
    | _ -> Assert.Fail "a disabled trigger must fire nothing"

    let bare = TestSupport.newZone ()
    let plain = add bare Vector3.Zero 2.0f 3.0f false true ""
    do setCue bare plain (Wait 1.0)
    let (withNoPlayer, _) = step bare Fin
    match withNoPlayer with
    | Fin -> ()
    | _ -> Assert.Fail "with no live player nothing fires"

[<Fact>]
let ``an interactable trigger fires enter on entry and not interact`` () =
    let zone = zoneWithPlayer (Vector3(0.0f, 1.0f, 0.0f))
    let ref = add zone Vector3.Zero 2.0f 3.0f true true "Look"
    do setCue zone ref (Wait 1.0)

    let (cue, closest) = step zone Fin
    match cue with
    | Wait seconds -> Assert.Equal(1.0, seconds)
    | other -> Assert.Fail(sprintf "expected the enter cue to fire on entry, got %A" other)
    Assert.Equal(ValueSome ref, closest)

[<Fact>]
let ``forkTriggerInteractCue forks the tracked trigger's interact cue and nothing else`` () =
    // FR-004, FR-005: the one rule entry and the interact key share for their own events.
    let zone = zoneWithPlayer (Vector3(0.0f, 1.0f, 0.0f))
    let ref = add zone Vector3.Zero 2.0f 3.0f true true "Look"

    let mutable cue = Fin
    do forkTriggerInteractCue zone (ValueSome ref) &cue
    match cue with
    | Wait seconds -> Assert.Equal(1.0, seconds)
    | other -> Assert.Fail(sprintf "expected the trigger's interact cue to be forked, got %A" other)

    // No tracked trigger fires nothing.
    let mutable none = Fin
    do forkTriggerInteractCue zone ValueNone &none
    match none with
    | Fin -> ()
    | _ -> Assert.Fail "no tracked trigger must fire nothing"

    // A trigger whose interact cue is empty fires nothing.
    let empty = add zone (Vector3(6.0f, 0.0f, 0.0f)) 2.0f 3.0f false true ""
    let mutable untouched = Fin
    do forkTriggerInteractCue zone (ValueSome empty) &untouched
    match untouched with
    | Fin -> ()
    | _ -> Assert.Fail "an empty interact cue must fire nothing"

    // A stale ref (wrong generation) fires nothing.
    let stale = { ref with Generation = ref.Generation + 1u }
    let mutable withStale = Fin
    do forkTriggerInteractCue zone (ValueSome stale) &withStale
    match withStale with
    | Fin -> ()
    | _ -> Assert.Fail "a stale ref must fire nothing"

// ── Trigger event cues (spec 121, US1) ──

[<Fact>]
let ``enter and exit fire their own cues on their edges`` () =
    let zone = zoneWithPlayer (Vector3(20.0f, 1.0f, 0.0f))
    let ref = add zone Vector3.Zero 2.0f 3.0f false true ""
    do setCue zone ref (Wait 1.0)
    do setEventCue zone ref Entity.Exit (Print "bye")

    let (outside, _) = step zone Fin
    Assert.Equal("Fin", describe outside)

    do movePlayer zone (Vector3(0.0f, 1.0f, 0.0f))
    let (entered, _) = step zone Fin
    Assert.Equal("Wait 1", describe entered)
    Assert.True((Zone.tryTriggerAt zone ref).Value.Triggered)

    // Remaining inside fires neither event again.
    let (stayed, _) = step zone Fin
    Assert.Equal("Fin", describe stayed)

    do movePlayer zone (Vector3(20.0f, 1.0f, 0.0f))
    let (left, _) = step zone Fin
    Assert.Equal("Print(bye)", describe left)
    Assert.False((Zone.tryTriggerAt zone ref).Value.Triggered)

    // Re-entry and departure each fire once for the new cycle.
    do movePlayer zone (Vector3(0.0f, 1.0f, 0.0f))
    let (again, _) = step zone Fin
    Assert.Equal("Wait 1", describe again)
    do movePlayer zone (Vector3(20.0f, 1.0f, 0.0f))
    let (leftAgain, _) = step zone Fin
    Assert.Equal("Print(bye)", describe leftAgain)

[<Fact>]
let ``event cues fork beside a running cue without disturbing it`` () =
    let zone = zoneWithPlayer (Vector3(20.0f, 1.0f, 0.0f))
    let ref = add zone Vector3.Zero 2.0f 3.0f false true ""
    do setCue zone ref (Wait 1.0)
    do setEventCue zone ref Entity.Exit (Print "bye")

    do movePlayer zone (Vector3(0.0f, 1.0f, 0.0f))
    let (entered, _) = step zone (Wait 5.0)
    Assert.Equal("Par(Wait 5, Wait 1)", describe entered)

    do movePlayer zone (Vector3(20.0f, 1.0f, 0.0f))
    let (left, _) = step zone (Wait 5.0)
    Assert.Equal("Par(Wait 5, Print(bye))", describe left)

[<Fact>]
let ``empty enter and exit cues are silent`` () =
    let zone = zoneWithPlayer (Vector3(0.0f, 1.0f, 0.0f))
    let ref = add zone Vector3.Zero 2.0f 3.0f false true ""

    let (entered, _) = step zone Fin
    Assert.Equal("Fin", describe entered)
    Assert.True((Zone.tryTriggerAt zone ref).Value.Triggered)

    // Author only the enter cue: leaving still has an empty exit cue and fires nothing.
    do setCue zone ref (Wait 1.0)
    let (stayed, _) = step zone Fin
    Assert.Equal("Fin", describe stayed)
    do movePlayer zone (Vector3(20.0f, 1.0f, 0.0f))
    let (left, _) = step zone Fin
    Assert.Equal("Fin", describe left)
    do movePlayer zone (Vector3(0.0f, 1.0f, 0.0f))
    let (reentered, _) = step zone Fin
    Assert.Equal("Wait 1", describe reentered)
    do movePlayer zone (Vector3(20.0f, 1.0f, 0.0f))
    let (leftAgain, _) = step zone Fin
    Assert.Equal("Fin", describe leftAgain)

[<Fact>]
let ``disabling inside clears occupancy without firing exit and re-enabling fires enter`` () =
    let zone = zoneWithPlayer (Vector3(0.0f, 1.0f, 0.0f))
    let ref = add zone Vector3.Zero 2.0f 3.0f false true ""
    do setCue zone ref (Wait 1.0)
    do setEventCue zone ref Entity.Exit (Print "bye")
    let (entered, _) = step zone Fin
    Assert.Equal("Wait 1", describe entered)

    // Disabling while inside clears occupancy silently.
    do setEnabled zone ref false
    let (disabled, _) = step zone Fin
    Assert.Equal("Fin", describe disabled)
    Assert.False((Zone.tryTriggerAt zone ref).Value.Triggered)

    // Re-enabling with the player still inside is a fresh entry.
    do setEnabled zone ref true
    let (reenabled, _) = step zone Fin
    Assert.Equal("Wait 1", describe reenabled)
    Assert.True((Zone.tryTriggerAt zone ref).Value.Triggered)

    // Disable, leave while disabled, then re-enable outside: no event fires.
    do setEnabled zone ref false
    do movePlayer zone (Vector3(20.0f, 1.0f, 0.0f))
    let (cleared, _) = step zone Fin
    Assert.Equal("Fin", describe cleared)
    do setEnabled zone ref true
    let (outside, _) = step zone Fin
    Assert.Equal("Fin", describe outside)

[<Fact>]
let ``no live player clears occupancy silently and a later player is a fresh entry`` () =
    let zone = zoneWithPlayer (Vector3(0.0f, 1.0f, 0.0f))
    let ref = add zone Vector3.Zero 2.0f 3.0f false true ""
    do setCue zone ref (Wait 1.0)
    do setEventCue zone ref Entity.Exit (Print "bye")
    let handle = zone.Player.Value
    let (entered, _) = step zone Fin
    Assert.Equal("Wait 1", describe entered)

    zone.Player <- ValueNone
    let (lost, _) = step zone Fin
    Assert.Equal("Fin", describe lost)
    Assert.False((Zone.tryTriggerAt zone ref).Value.Triggered)

    // The same player returns inside: a fresh entry, not an exit.
    zone.Player <- ValueSome handle
    let (returned, _) = step zone Fin
    Assert.Equal("Wait 1", describe returned)

    // A stale designation clears silently too.
    zone.Player <- ValueSome { handle with Generation = handle.Generation + 1u }
    let (stale, _) = step zone Fin
    Assert.Equal("Fin", describe stale)
    Assert.False((Zone.tryTriggerAt zone ref).Value.Triggered)

[<Fact>]
let ``player designation change clears silently and a new inside player fires enter`` () =
    let zone = zoneWithPlayer (Vector3(0.0f, 1.0f, 0.0f))
    let ref = add zone Vector3.Zero 2.0f 3.0f false true ""
    do setCue zone ref (Wait 1.0)
    do setEventCue zone ref Entity.Exit (Print "bye")
    let (entered, _) = step zone Fin
    Assert.Equal("Wait 1", describe entered)

    // Changing to another live player already inside is a fresh entry, with no exit for the old one.
    let second = addActor zone "second" (Vector3(0.0f, 1.0f, 0.0f))
    zone.Player <- ValueSome second
    let (changed, _) = step zone Fin
    Assert.Equal("Wait 1", describe changed)
    Assert.True((Zone.tryTriggerAt zone ref).Value.Triggered)

    // Changing to a live player outside clears occupancy silently.
    let third = addActor zone "third" (Vector3(20.0f, 1.0f, 0.0f))
    zone.Player <- ValueSome third
    let (movedOut, _) = step zone Fin
    Assert.Equal("Fin", describe movedOut)
    Assert.False((Zone.tryTriggerAt zone ref).Value.Triggered)

[<Fact>]
let ``resetTriggers clears occupancy silently and the next update is a fresh entry`` () =
    let zone = zoneWithPlayer (Vector3(0.0f, 1.0f, 0.0f))
    let ref = add zone Vector3.Zero 2.0f 3.0f false true ""
    do setCue zone ref (Wait 1.0)
    do setEventCue zone ref Entity.Exit (Print "bye")
    let (entered, _) = step zone Fin
    Assert.Equal("Wait 1", describe entered)

    do resetTriggers zone
    Assert.False((Zone.tryTriggerAt zone ref).Value.Triggered)
    Assert.Equal(zone.Player, zone.TriggerPlayer)

    let (resumed, _) = step zone (Wait 5.0)
    Assert.Equal("Par(Wait 5, Wait 1)", describe resumed)

    // Moving out without an update, then resetting: no exit fires on the following outside update.
    do resetTriggers zone
    do movePlayer zone (Vector3(20.0f, 1.0f, 0.0f))
    do resetTriggers zone
    let (quiet, _) = step zone Fin
    Assert.Equal("Fin", describe quiet)

[<Fact>]
let ``rapid re-entry forks the new event beside the still-running one`` () =
    let zone = zoneWithPlayer (Vector3(20.0f, 1.0f, 0.0f))
    let ref = add zone Vector3.Zero 2.0f 3.0f false true ""
    do setCue zone ref (Wait 10.0)
    do setEventCue zone ref Entity.Exit (Print "exit")

    let mutable running = Fin
    do movePlayer zone (Vector3(0.0f, 1.0f, 0.0f))
    let _ = stepCue zone &running
    Assert.Equal("Wait 10", describe running)
    do movePlayer zone (Vector3(20.0f, 1.0f, 0.0f))
    let _ = stepCue zone &running
    Assert.Equal("Par(Wait 10, Print(exit))", describe running)
    do movePlayer zone (Vector3(0.0f, 1.0f, 0.0f))
    let _ = stepCue zone &running
    Assert.Equal("Par(Par(Wait 10, Print(exit)), Wait 10)", describe running)

[<Fact>]
let ``overlapping triggers both entering in the same update fork independently`` () =
    let zone = zoneWithPlayer (Vector3(0.0f, 1.0f, 10.0f))
    let first = add zone (Vector3(-1.0f, 0.0f, 0.0f)) 1.0f 3.0f false true ""
    let second = add zone (Vector3(1.0f, 0.0f, 0.0f)) 1.0f 3.0f false true ""
    do setCue zone first (Wait 1.0)
    do setCue zone second (Print "b")

    // On the shared radius boundary the player is inside both triggers.
    do movePlayer zone (Vector3(0.0f, 1.0f, 0.0f))
    let (both, _) = step zone Fin
    Assert.Equal("Par(Wait 1, Print(b))", describe both)
    Assert.True((Zone.tryTriggerAt zone first).Value.Triggered)
    Assert.True((Zone.tryTriggerAt zone second).Value.Triggered)

[<Fact>]
let ``overlapping triggers changing state in the same update both fork independently`` () =
    let zone = zoneWithPlayer (Vector3(-1.0f, 1.0f, 0.0f))
    let a = add zone (Vector3(-1.0f, 0.0f, 0.0f)) 1.0f 3.0f false true ""
    let b = add zone (Vector3(1.0f, 0.0f, 0.0f)) 1.0f 3.0f false true ""
    do setEventCue zone a Entity.Exit (Print "a exit")
    do setEventCue zone b Entity.Enter (Print "b enter")

    let (first, _) = step zone Fin
    Assert.Equal("Fin", describe first)
    Assert.True((Zone.tryTriggerAt zone a).Value.Triggered)
    Assert.False((Zone.tryTriggerAt zone b).Value.Triggered)

    // Jump directly from inside A to inside B in one sampled update: A exits and B enters.
    do movePlayer zone (Vector3(1.0f, 1.0f, 0.0f))
    let (both, _) = step zone Fin
    Assert.Equal("Par(Print(a exit), Print(b enter))", describe both)
    Assert.False((Zone.tryTriggerAt zone a).Value.Triggered)
    Assert.True((Zone.tryTriggerAt zone b).Value.Triggered)

[<Fact>]
let ``editing trigger cues changes nothing until a play update and occupancy is never authored`` () =
    let zone = zoneWithPlayer (Vector3(0.0f, 1.0f, 0.0f))
    let ref = add zone Vector3.Zero 2.0f 3.0f false true ""
    let mutable running = Wait 5.0

    // Editing only changes the authored payload: nothing fires and occupancy stays clear.
    do setCue zone ref (Wait 1.0)
    do setEventCue zone ref Entity.Exit (Print "bye")
    do setEventCue zone ref Entity.Interact (Print "look")
    Assert.Equal("Wait 5", describe running)
    Assert.False((Zone.tryTriggerAt zone ref).Value.Triggered)
    let captured = Zone.captureTrigger zone ref

    // Restoring a captured trigger starts unoccupied, and the first play update is a fresh entry.
    let target = TestSupport.newZone ()
    let targetRef = triggerRef 0u 0u
    do Zone.occupyTrigger target targetRef captured
    Assert.False((Zone.tryTriggerAt target targetRef).Value.Triggered)

    let _ = stepCue zone &running
    Assert.Equal("Par(Wait 5, Wait 1)", describe running)
    Assert.True((Zone.tryTriggerAt zone ref).Value.Triggered)

[<Fact>]
let ``updateTriggers allocates nothing on a stationary player`` () =
    let zone = zoneWithPlayer (Vector3(0.0f, 1.0f, 0.0f))
    do ignore (add zone Vector3.Zero 2.0f 3.0f true true "Look")
    let warm () =
        let mutable closest = ValueNone
        let mutable cue = Fin
        do updateTriggers zone &closest &cue
    do warm ()
    assertAllocatesNothing 50 1000 warm

// ── Derived interactability and interaction (spec 121, US3) ──

[<Fact>]
let ``a trigger is interactable exactly when its interact cue is non-empty`` () =
    let zone = zoneWithPlayer (Vector3(0.0f, 1.0f, 0.0f))
    let ref = add zone Vector3.Zero 2.0f 3.0f false true "Look"
    do setCue zone ref (Wait 1.0)
    do setEventCue zone ref Entity.Exit (Print "exit")

    // Enter and exit cues do not make a trigger interactable.
    Assert.True(ValueOption.isNone (tracked zone))

    // Any non-Fin interact cue makes it interactable.
    do setEventCue zone ref Entity.Interact (Wait 2.0)
    Assert.Equal(ValueSome ref, tracked zone)

    // Clearing the interact cue to Fin removes interactability without affecting enter or exit.
    do setEventCue zone ref Entity.Interact Fin
    Assert.True(ValueOption.isNone (tracked zone))
    let live = (Zone.tryTriggerAt zone ref).Value.State.Cues
    Assert.Equal("Wait 1", describe live.Enter)
    Assert.Equal("Print(exit)", describe live.Exit)

[<Fact>]
let ``an empty interact cue never prompts or interacts while enter and exit still fire`` () =
    let zone = zoneWithPlayer (Vector3(20.0f, 1.0f, 0.0f))
    let ref = add zone Vector3.Zero 2.0f 3.0f false true "Look"
    do setCue zone ref (Wait 1.0)
    do setEventCue zone ref Entity.Exit (Print "exit")

    do movePlayer zone (Vector3(0.0f, 1.0f, 0.0f))
    let (entered, closest) = step zone Fin
    Assert.Equal("Wait 1", describe entered)
    Assert.Equal(ValueNone, closest) // no prompt tracking

    // The interact key fires nothing for the untracked trigger.
    let mutable interact = Fin
    do forkTriggerInteractCue zone closest &interact
    Assert.Equal("Fin", describe interact)

    do movePlayer zone (Vector3(20.0f, 1.0f, 0.0f))
    let (left, closestAfter) = step zone Fin
    Assert.Equal("Print(exit)", describe left)
    Assert.Equal(ValueNone, closestAfter)

[<Fact>]
let ``a tracked interact cue fires once per press and not on entry or while held`` () =
    let zone = zoneWithPlayer (Vector3(20.0f, 1.0f, 0.0f))
    let ref = add zone Vector3.Zero 2.0f 3.0f false true "Look"
    do setCue zone ref (Wait 1.0)
    do setEventCue zone ref Entity.Interact (Wait 2.0)

    do movePlayer zone (Vector3(0.0f, 1.0f, 0.0f))
    let (entered, closest) = step zone Fin
    Assert.Equal("Wait 1", describe entered) // enter fired, interact did not
    Assert.Equal(ValueSome ref, closest)

    let pressed : Input.Input =
        { MouseX = 0.0f; MouseY = 0.0f; MouseDX = 0.0f; MouseDY = 0.0f
          LeftDown = false; LeftPressed = false; LeftReleased = false; RightDown = false
          Held = Input.Key.mask Input.Key.E; Pressed = Input.Key.mask Input.Key.E }
    let held = { pressed with Pressed = Input.KeyMask.zero }
    Assert.True(Input.isPressed Input.Key.E pressed)
    Assert.False(Input.isPressed Input.Key.E held)

    let mutable cue = Fin
    if Input.isPressed Input.Key.E pressed then
        do forkTriggerInteractCue zone closest &cue
    Assert.Equal("Wait 2", describe cue)

    // The held frame does not re-fire; staying inside does not fire interact either.
    if Input.isPressed Input.Key.E held then
        do forkTriggerInteractCue zone closest &cue
    Assert.Equal("Wait 2", describe cue)
    let (stayed, stillClosest) = step zone cue
    Assert.Equal("Wait 2", describe stayed)
    Assert.Equal(ValueSome ref, stillClosest)

[<Fact>]
let ``overlapping interactables track the nearest and stay independent when one is left`` () =
    let zone = zoneWithPlayer (Vector3(0.0f, 1.0f, 0.0f))
    let near = add zone (Vector3(0.0f, 0.0f, 0.0f)) 4.0f 3.0f false true "Near"
    let far = add zone (Vector3(2.0f, 0.0f, 0.0f)) 4.0f 3.0f false true "Far"
    do setEventCue zone near Entity.Interact (Wait 2.0)
    do setEventCue zone far Entity.Interact (Print "far")
    do setEventCue zone near Entity.Exit (Print "near exit")
    do setEventCue zone far Entity.Exit (Print "far exit")

    // Both contain the player; the nearer one is tracked and its interact cue is the one fired.
    let (_, closest) = step zone Fin
    Assert.Equal(ValueSome near, closest)
    let mutable interact = Fin
    do forkTriggerInteractCue zone closest &interact
    Assert.Equal("Wait 2", describe interact)

    // Move to a point still inside the far trigger but outside the near one.
    do movePlayer zone (Vector3(5.0f, 1.0f, 0.0f))
    let (leftNear, closestAfter) = step zone Fin
    Assert.Equal("Print(near exit)", describe leftNear) // the far trigger's exit does not fire
    Assert.Equal(ValueSome far, closestAfter)
    Assert.Equal("Far", (Zone.tryTriggerAt zone far).Value.State.Prompt)
    Assert.True((Zone.tryTriggerAt zone far).Value.Triggered)
    Assert.False((Zone.tryTriggerAt zone near).Value.Triggered)

    // Leaving both fires only the far trigger's exit.
    do movePlayer zone (Vector3(20.0f, 1.0f, 0.0f))
    let (leftBoth, closestOutside) = step zone Fin
    Assert.Equal("Print(far exit)", describe leftBoth)
    Assert.Equal(ValueNone, closestOutside)
