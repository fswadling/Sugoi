module Mcp.Wire

// Wire codecs for the MCP editor server (spec 108): JSON tree helpers, entity-ref strings, transforms
// (quaternion + Euler readout), availability, physics and authored entity states. No game state and no
// MCP transport types live here; `mcp/Tools.fs` owns dispatch and the result/error envelope.

open System
open System.Numerics
open System.Text.Json
open System.Text.Json.Nodes
open Entity
open Clock
open Cue

/// One completed tool/resource call: JSON text (a complete result/error envelope) and its error flag.
[<Struct>]
type Outcome =
    { Json : string
      IsError : bool }

// ── JSON tree helpers ──

let jnull : JsonNode = JsonNode.Parse "null"
let jstr (s: string) : JsonNode = JsonValue.Create s
let jbool (b: bool) : JsonNode = JsonValue.Create b
let jint (i: int) : JsonNode = JsonValue.Create i
let jnum (f: float) : JsonNode = JsonValue.Create f
let jfloat (f: float32) : JsonNode = jnum (float f)
let jarr (nodes: JsonNode seq) : JsonNode = JsonArray(nodes |> Seq.toArray)
let jobj (pairs: (string * JsonNode) list) : JsonNode =
    let o = JsonObject()
    for (k, v) in pairs do o.[k] <- v
    o

/// A property that is present and not JSON null/undefined.
let prop (name: string) (el: JsonElement) : JsonElement option =
    if el.ValueKind <> JsonValueKind.Object then None else
    match el.TryGetProperty name with
    | true, v when v.ValueKind <> JsonValueKind.Null && v.ValueKind <> JsonValueKind.Undefined -> Some v
    | _ -> None

/// The raw property, including an explicit JSON null (for nullable arguments).
let rawProp (name: string) (el: JsonElement) : JsonElement option =
    if el.ValueKind <> JsonValueKind.Object then None else
    match el.TryGetProperty name with
    | true, v -> Some v
    | _ -> None

let getString (el: JsonElement) (name: string) : Result<string, string> =
    match prop name el with
    | Some v when v.ValueKind = JsonValueKind.String -> Ok (v.GetString())
    | Some _ -> Error (sprintf "'%s' must be a string" name)
    | None -> Error (sprintf "'%s' is required" name)

let tryString (el: JsonElement) (name: string) : Result<string option, string> =
    match prop name el with
    | Some v when v.ValueKind = JsonValueKind.String -> Ok (Some (v.GetString()))
    | Some _ -> Error (sprintf "'%s' must be a string" name)
    | None -> Ok None

let tryBool (el: JsonElement) (name: string) : Result<bool option, string> =
    match prop name el with
    | Some v when v.ValueKind = JsonValueKind.True || v.ValueKind = JsonValueKind.False -> Ok (Some (v.GetBoolean()))
    | Some _ -> Error (sprintf "'%s' must be a boolean" name)
    | None -> Ok None

let tryFloat (el: JsonElement) (name: string) : Result<float32 option, string> =
    match prop name el with
    | Some v when v.ValueKind = JsonValueKind.Number ->
        match v.TryGetSingle() with
        | true, f -> Ok (Some f)
        | _ -> Error (sprintf "'%s' is out of range" name)
    | Some _ -> Error (sprintf "'%s' must be a number" name)
    | None -> Ok None

let tryInt (el: JsonElement) (name: string) : Result<int option, string> =
    match prop name el with
    | Some v when v.ValueKind = JsonValueKind.Number ->
        match v.TryGetInt32() with
        | true, i -> Ok (Some i)
        | _ -> Error (sprintf "'%s' must be an integer" name)
    | Some _ -> Error (sprintf "'%s' must be an integer" name)
    | None -> Ok None

let tryArray (el: JsonElement) (name: string) : Result<JsonElement array option, string> =
    match prop name el with
    | Some v when v.ValueKind = JsonValueKind.Array -> Ok (Some (v.EnumerateArray() |> Seq.toArray))
    | Some _ -> Error (sprintf "'%s' must be an array" name)
    | None -> Ok None

let tryObj (el: JsonElement) : Result<JsonElement, string> =
    if el.ValueKind = JsonValueKind.Object then Ok el else Error "expected a JSON object"

// ── vectors and transforms ──

let vec3Json (v: Vector3) : JsonNode =
    jobj [ "x", jfloat v.X; "y", jfloat v.Y; "z", jfloat v.Z ]

let tryVec3 (name: string) (el: JsonElement) : Result<Vector3, string> =
    if el.ValueKind <> JsonValueKind.Object then Error (sprintf "'%s' must be an object with x, y, z" name) else
    let read comp =
        match prop comp el with
        | Some v when v.ValueKind = JsonValueKind.Number ->
            match v.TryGetSingle() with
            | true, f -> Ok f
            | _ -> Error (sprintf "'%s.%s' is out of range" name comp)
        | Some _ -> Error (sprintf "'%s.%s' must be a number" name comp)
        | None -> Error (sprintf "'%s.%s' is required" name comp)
    match read "x", read "y", read "z" with
    | Ok x, Ok y, Ok z -> Ok (Vector3(x, y, z))
    | Error e, _, _ | _, Error e, _ | _, _, Error e -> Error e

/// The engine's Euler convention (degrees), matching `Entity.eulerDegrees`; pitch/yaw/roll are labelled
/// explicitly so the JSON is unambiguous.
let quatOfEulerDegrees (pitch: float32) (yaw: float32) (roll: float32) : Quaternion =
    let rad (degrees: float32) = degrees * MathF.PI / 180.0f
    let aboutZ = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, rad yaw)
    let aboutY = Quaternion.CreateFromAxisAngle(Vector3.UnitY, rad pitch)
    let aboutX = Quaternion.CreateFromAxisAngle(Vector3.UnitX, rad roll)
    aboutZ * aboutY * aboutX

let rotationJson (q: Quaternion) : JsonNode =
    let e = Entity.eulerDegrees q
    jobj [
        "quaternion", jobj [ "x", jfloat q.X; "y", jfloat q.Y; "z", jfloat q.Z; "w", jfloat q.W ]
        "eulerDegrees", jobj [ "pitch", jfloat e.Y; "yaw", jfloat e.Z; "roll", jfloat e.X ]
    ]

let transformJson (t: Transform) : JsonNode =
    jobj [ "position", vec3Json t.Position; "rotation", rotationJson t.Rotation; "scale", vec3Json t.Scale ]

let tryQuaternion (el: JsonElement) (name: string) : Result<Quaternion, string> =
    let read comp =
        match prop comp el with
        | Some v when v.ValueKind = JsonValueKind.Number ->
            match v.TryGetSingle() with
            | true, f -> Ok f
            | _ -> Error (sprintf "'%s.%s' is out of range" name comp)
        | Some _ -> Error (sprintf "'%s.%s' must be a number" name comp)
        | None -> Error (sprintf "'%s.%s' is required" name comp)
    match read "x", read "y", read "z", read "w" with
    | Ok x, Ok y, Ok z, Ok w -> Ok (Quaternion(x, y, z, w))
    | Error e, _, _, _ | _, Error e, _, _ | _, _, Error e, _ | _, _, _, Error e -> Error e

let tryEuler (el: JsonElement) (name: string) : Result<Quaternion, string> =
    let read comp =
        match prop comp el with
        | Some v when v.ValueKind = JsonValueKind.Number ->
            match v.TryGetSingle() with
            | true, f -> Ok f
            | _ -> Error (sprintf "'%s.%s' is out of range" name comp)
        | Some _ -> Error (sprintf "'%s.%s' must be a number" name comp)
        | None -> Error (sprintf "'%s.%s' is required" name comp)
    match read "pitch", read "yaw", read "roll" with
    | Ok pitch, Ok yaw, Ok roll -> Ok (quatOfEulerDegrees pitch yaw roll)
    | Error e, _, _ | _, Error e, _ | _, _, Error e -> Error e

let private quatsAgree (a: Quaternion) (b: Quaternion) : bool =
    abs (a.X - b.X) <= 1e-4f && abs (a.Y - b.Y) <= 1e-4f && abs (a.Z - b.Z) <= 1e-4f && abs (a.W - b.W) <= 1e-4f

/// Parse an explicit `rotation` object carrying `quaternion` and/or `eulerDegrees` (they must agree).
let tryRotation (el: JsonElement) : Result<Quaternion, string> =
    match prop "quaternion" el, prop "eulerDegrees" el with
    | Some qEl, None -> tryQuaternion qEl "rotation.quaternion"
    | None, Some eEl -> tryEuler eEl "rotation.eulerDegrees"
    | Some qEl, Some eEl ->
        match tryQuaternion qEl "rotation.quaternion", tryEuler eEl "rotation.eulerDegrees" with
        | Ok qv, Ok ev when quatsAgree qv ev -> Ok qv
        | Ok _, Ok _ -> Error "rotation.quaternion and rotation.eulerDegrees disagree"
        | Error msg, _ | _, Error msg -> Error msg
    | None, None -> Error "rotation must supply quaternion or eulerDegrees"

/// Apply an optional partial transform JSON over `baseTransform`; omitted fields are unchanged.
let tryTransformInput (baseTransform: Transform) (el: JsonElement) : Result<Transform, string> =
    let withVec field read next =
        match rawProp field el with
        | None ->
            let v = read baseTransform
            next v
        | Some v when v.ValueKind = JsonValueKind.Null ->
            let v = read baseTransform
            next v
        | Some v ->
            match tryVec3 field v with
            | Ok parsed -> next parsed
            | Error msg -> Error msg
    let withPos = withVec "position" (fun t -> t.Position) (fun pos -> withVec "scale" (fun t -> t.Scale) (fun scale ->
        match rawProp "rotation" el with
        | None -> Ok { baseTransform with Position = pos; Scale = scale }
        | Some r when r.ValueKind = JsonValueKind.Null -> Ok { baseTransform with Position = pos; Scale = scale }
        | Some r ->
            match tryRotation r with
            | Ok rot -> Ok { baseTransform with Position = pos; Scale = scale; Rotation = rot }
            | Error msg -> Error msg))
    withPos

// ── availability and physics ──

let availabilityJson (a: Availability) : JsonNode =
    match a with
    | Clock.Always -> jstr "Always"
    | Clock.Only (days, periods) ->
        jobj [
            "days", jarr (Clock.weekdays |> List.filter days.Contains |> List.map (Clock.weekdayName >> jstr))
            "periods", jarr (Clock.periods |> List.filter periods.Contains |> List.map (Clock.periodName >> jstr))
        ]

let tryAvailability (el: JsonElement) : Result<Availability, string> =
    match el.ValueKind with
    | JsonValueKind.String when el.GetString() = "Always" -> Ok Clock.Always
    | JsonValueKind.Object ->
        let readSet (name: string) (names: (string * 'T) list) =
            match tryArray el name with
            | Error msg -> Error msg
            | Ok None -> Error (sprintf "'%s' is required" name)
            | Ok (Some items) ->
                let parseOne (item: JsonElement) =
                    if item.ValueKind <> JsonValueKind.String then Error (sprintf "'%s' entries must be strings" name) else
                    match names |> List.tryFind (fun (n, _) -> n = item.GetString()) with
                    | Some (_, value) -> Ok value
                    | None -> Error (sprintf "unknown %s '%s'" name (item.GetString()))
                let rec loop i acc =
                    if i >= items.Length then Ok (Set.ofList acc) else
                    match parseOne items.[i] with
                    | Ok v -> loop (i + 1) (v :: acc)
                    | Error msg -> Error msg
                loop 0 []
        match readSet "days" (Clock.weekdays |> List.map (fun d -> Clock.weekdayName d, d)),
              readSet "periods" (Clock.periods |> List.map (fun p -> Clock.periodName p, p)) with
        | Ok days, Ok periods -> Ok (Clock.Only (days, periods))
        | Error msg, _ | _, Error msg -> Error msg
    | _ -> Error "availability must be \"Always\" or { days, periods }"

let actorPhysicsJson (p: ActorPhysics) : JsonNode =
    jobj [
        "mobility", jstr (match p.Mobility with Dynamic -> "Dynamic" | Kinematic -> "Kinematic" | NoPhysics -> "NoPhysics")
        "mass", jfloat p.Mass
        "friction", jfloat p.Friction
        "restitution", jfloat p.Restitution
        "gravityFactor", jfloat p.GravityFactor
    ]

let tryActorPhysics (basePhysics: ActorPhysics) (el: JsonElement) : Result<ActorPhysics, string> =
    let checkRange name value lo hi =
        if value < lo || value > hi then Error (sprintf "'%s' %g is outside [%g, %g]" name value lo hi) else Ok value
    let mobility =
        match tryString el "mobility" with
        | Ok None -> Ok basePhysics.Mobility
        | Ok (Some "Dynamic") -> Ok Dynamic
        | Ok (Some "Kinematic") -> Ok Kinematic
        | Ok (Some "NoPhysics") -> Ok NoPhysics
        | Ok (Some value) -> Error (sprintf "unknown mobility '%s'" value)
        | Error msg -> Error msg
    let number name current lo hi =
        match tryFloat el name with
        | Ok None -> Ok current
        | Ok (Some v) -> checkRange name v lo hi
        | Error msg -> Error msg
    match mobility,
          number "mass" basePhysics.Mass minMass maxMass,
          number "friction" basePhysics.Friction minFriction maxFriction,
          number "restitution" basePhysics.Restitution minRestitution maxRestitution,
          number "gravityFactor" basePhysics.GravityFactor minGravityFactor maxGravityFactor with
    | Ok m, Ok mass, Ok friction, Ok restitution, Ok gravity ->
        Ok { Mobility = m; Mass = mass; Friction = friction; Restitution = restitution; GravityFactor = gravity }
    | Error msg, _, _, _, _ | _, Error msg, _, _, _ | _, _, Error msg, _, _
    | _, _, _, Error msg, _ | _, _, _, _, Error msg -> Error msg

// ── entity references ──

let kindName (kind: EntityKind) : string =
    match kind with
    | EntityKind.Actor -> "actor"
    | EntityKind.Prop -> "prop"
    | EntityKind.Part -> "part"
    | EntityKind.Waypoint -> "waypoint"
    | EntityKind.Trigger -> "trigger"
    | EntityKind.Environment -> "environment"

let refString (ref: EntityRef) : string =
    sprintf "%s:%d:%d:%d" (kindName ref.Kind) ref.Index ref.Generation ref.Epoch

let tryParseKind (name: string) : Result<EntityKind, string> =
    match name with
    | "actor" -> Ok EntityKind.Actor
    | "prop" -> Ok EntityKind.Prop
    | "part" -> Ok EntityKind.Part
    | "waypoint" -> Ok EntityKind.Waypoint
    | "trigger" -> Ok EntityKind.Trigger
    | _ -> Error (sprintf "unknown entity kind '%s'" name)

let tryParseRef (text: string) : Result<EntityRef, string> =
    match text.Split(':') with
    | [| kind; index; generation; epoch |] ->
        match tryParseKind kind,
              UInt32.TryParse index,
              UInt32.TryParse generation,
              UInt32.TryParse epoch with
        | Ok k, (true, i), (true, g), (true, e) ->
            Ok { Kind = k; Index = i; Generation = g; Epoch = e }
        | _ -> Error (sprintf "invalid entity ref '%s'" text)
    | _ -> Error (sprintf "invalid entity ref '%s'" text)

// ── authored entity state ──

let flagsJson (e: Entity) : JsonNode =
    jobj [ "enabled", jbool e.Enabled; "visible", jbool e.Visible; "selectable", jbool e.Selectable; "draggable", jbool e.Draggable ]

let baseJson (e: Entity) : (string * JsonNode) list =
    [ "name", jstr e.Name; "transform", transformJson e.Transform; "flags", flagsJson e ]

let actorJson (ref: EntityRef) (a: ActorState) : JsonNode =
    jobj ([ "ref", jstr (refString ref); "kind", jstr "actor" ]
          @ baseJson a.Base
          @ [ "assetId", jstr a.AssetId
              "showCollider", jbool a.ShowCollider
              "physics", actorPhysicsJson a.Physics
              "availability", availabilityJson a.Availability ])

let propJson (ref: EntityRef) (kind: string) (p: PropState) : JsonNode =
    jobj ([ "ref", jstr (refString ref); "kind", jstr kind ]
          @ baseJson p.Base
          @ [ "submeshIndex", jint p.SubmeshIndex
              "submeshCount", jint p.SubmeshCount ]
          @ (match p.AssetId with Some id -> [ "assetId", jstr id ] | None -> []))

let waypointJson (ref: EntityRef) (next: EntityRef option) (w: Waypoint) : JsonNode =
    jobj ([ "ref", jstr (refString ref); "kind", jstr "waypoint" ]
          @ baseJson w.Base
          @ [ "next", match next with Some r -> jstr (refString r) | None -> jnull ])

let triggerJson (ref: EntityRef) (t: TriggerState) : JsonNode =
    jobj ([ "ref", jstr (refString ref); "kind", jstr "trigger" ]
          @ baseJson t.Base
          @ [ "radius", jfloat t.Radius
              "height", jfloat t.Height
              "interactable", jbool t.Interactable
              "prompt", jstr t.Prompt
              "cue", jstr (Project.encodeCue t.Cue)
              "availability", availabilityJson t.Availability ])

/// Parse the common `transform` argument over the identity transform (for spawns).
let trySpawnTransform (args: JsonElement) : Result<Transform, string> =
    match rawProp "transform" args with
    | None -> Ok transformIdentity
    | Some v when v.ValueKind = JsonValueKind.Null -> Ok transformIdentity
    | Some v -> tryTransformInput transformIdentity v
