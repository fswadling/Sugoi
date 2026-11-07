module ClockTests

// The narrative clock (spec 104): the start, period advance and rollover, the derived weekday,
// `reached`, the availability predicate, the invalid-day guard, and the clock being runtime state
// that a zone switch or world clear does not touch.

open Xunit
open Clock
open TestSupport

[<Fact>]
let ``start is day one, morning, Monday`` () =
    Assert.Equal(1, start.Day)
    Assert.Equal(Morning, start.Period)
    Assert.Equal(Monday, weekday start)

[<Fact>]
let ``advance moves through the periods and rolls to the next day`` () =
    let lunch = advance start
    Assert.Equal((1, Lunch), (lunch.Day, lunch.Period))
    let afternoon = advance lunch
    Assert.Equal((1, Afternoon), (afternoon.Day, afternoon.Period))
    let evening = advance afternoon
    Assert.Equal((1, Evening), (evening.Day, evening.Period))
    let next = advance evening
    Assert.Equal((2, Morning), (next.Day, next.Period))

[<Fact>]
let ``the weekday is derived: day 1 Monday, day 7 Sunday, day 8 Monday`` () =
    Assert.Equal(Monday, weekday { Day = 1; Period = Morning })
    Assert.Equal(Sunday, weekday { Day = 7; Period = Evening })
    Assert.Equal(Monday, weekday { Day = 8; Period = Morning })

[<Fact>]
let ``reached matches the exact period on the named day or later`` () =
    let clock = { Day = 3; Period = Afternoon }
    Assert.True(reached 3 Afternoon clock)
    Assert.True(reached 2 Afternoon clock)
    Assert.False(reached 4 Afternoon clock)
    Assert.False(reached 3 Morning clock)
    Assert.False(reached 3 Evening clock)

[<Fact>]
let ``allows matches Always, a matching Only, an empty Only and a full Only`` () =
    let clock = { Day = 2; Period = Lunch } // Tuesday, lunch
    Assert.True(allows clock Always)
    Assert.True(allows clock (Only(Set.singleton Tuesday, Set.singleton Lunch)))
    Assert.False(allows clock (Only(Set.singleton Monday, Set.singleton Lunch)))
    Assert.False(allows clock (Only(Set.singleton Tuesday, Set.singleton Morning)))
    Assert.False(allows clock (Only(Set.empty, Set.singleton Lunch)))
    Assert.False(allows clock (Only(Set.singleton Tuesday, Set.empty)))
    Assert.True(allows clock (Only(Set.ofList weekdays, Set.ofList periods)))

[<Fact>]
let ``allows allocates nothing`` () =
    // The predicate runs per trigger and per actor placement every play frame, so it must stay a set lookup.
    let availability = Only(Set.ofList [ Monday; Wednesday ], Set.ofList [ Morning; Evening ])
    assertAllocatesNothing 100 10000 (fun () -> allows Clock.start availability |> ignore)

[<Fact>]
let ``isValidDay rejects a day below one`` () =
    Assert.True(isValidDay 1)
    Assert.False(isValidDay 0)
    Assert.False(isValidDay -1)

[<Fact>]
let ``create starts the clock at day one, morning`` () =
    let state = headlessState ()
    Assert.Equal(start, state.Clock)

[<Fact>]
let ``a zone switch leaves the clock alone`` () =
    let shared = headlessShared ()
    let mutable state = headlessState ()
    state.Clock <- { Day = 4; Period = Afternoon }
    GameplayState.addZone shared &state "Island"
    Assert.Equal((4, Afternoon), (state.Clock.Day, state.Clock.Period))

[<Fact>]
let ``clearing the world leaves the clock alone`` () =
    let shared = headlessShared ()
    let mutable state = headlessState ()
    state.Clock <- { Day = 5; Period = Evening }
    Undo.clearZones shared &state
    Assert.Equal((5, Evening), (state.Clock.Day, state.Clock.Period))
