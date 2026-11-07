module Clock

// The narrative clock (spec 104): a day number and one of four periods, plus the derived day of
// week and the availability predicate shared by actors and triggers.
//
// The weekday is never stored. `Day` is the source of truth and `weekday` is a pure read of it, so
// there is no second field that can disagree with the day number and nothing to persist for it.
// The clock itself is runtime gameplay state: it is not authored, not in a scenario, not in the
// project file and not on the undo history.
//
// Listed after `world/Dialogue.fs` and before `world/Actor.fs` in `Sugoi.fsproj`, because
// `ActorState`/`TriggerState` (`world/Entity.fs`) and `Cue` both carry its vocabulary. It names no
// actor, cue, zone, asset or device.

type Period =
    | Morning
    | Lunch
    | Afternoon
    | Evening

type Weekday =
    | Monday
    | Tuesday
    | Wednesday
    | Thursday
    | Friday
    | Saturday
    | Sunday

/// The narrative time. A day number and a period; the weekday is derived from the day number.
[<Struct>]
type Clock =
    { Day : int
      Period : Period }

/// What an authored thing is available for. `Always` is the default; `Only` requires both the
/// weekday and the period to match. An empty set in `Only` matches nothing.
type Availability =
    | Always
    | Only of days: Set<Weekday> * periods: Set<Period>

let start : Clock = { Day = 1; Period = Morning }

/// Advance one period; evening rolls into the next day's morning.
let advance (clock: Clock) : Clock =
    match clock.Period with
    | Morning -> { clock with Period = Lunch }
    | Lunch -> { clock with Period = Afternoon }
    | Afternoon -> { clock with Period = Evening }
    | Evening -> { Day = clock.Day + 1; Period = Morning }

/// The day of week implied by the day number: day 1 is Monday, day 7 is Sunday, day 8 is Monday.
let weekday (clock: Clock) : Weekday =
    match (clock.Day - 1) % 7 with
    | 0 -> Monday
    | 1 -> Tuesday
    | 2 -> Wednesday
    | 3 -> Thursday
    | 4 -> Friday
    | 5 -> Saturday
    | _ -> Sunday

/// Whether the clock has reached the exact period on `day` or a later day.
let reached (day: int) (period: Period) (clock: Clock) : bool =
    clock.Day >= day && clock.Period = period

/// A day target below 1 is outside the clock's domain; the cue engine reports it as a no-op.
let isValidDay (day: int) : bool = day >= 1

let periods : Period list = [ Morning; Lunch; Afternoon; Evening ]

let weekdays : Weekday list =
    [ Monday; Tuesday; Wednesday; Thursday; Friday; Saturday; Sunday ]

let periodName (period: Period) : string =
    match period with
    | Morning -> "Morning"
    | Lunch -> "Lunch"
    | Afternoon -> "Afternoon"
    | Evening -> "Evening"

let weekdayName (day: Weekday) : string =
    match day with
    | Monday -> "Monday"
    | Tuesday -> "Tuesday"
    | Wednesday -> "Wednesday"
    | Thursday -> "Thursday"
    | Friday -> "Friday"
    | Saturday -> "Saturday"
    | Sunday -> "Sunday"

/// The one availability predicate. `Always` matches; `Only` requires both sets to contain the
/// current weekday and period. A full `Only` behaves exactly like `Always`.
let allows (clock: Clock) (availability: Availability) : bool =
    match availability with
    | Always -> true
    | Only (days, periods) ->
        days.Contains (weekday clock) && periods.Contains clock.Period
