module Mcp.Service

// The frame-thread call queue for the MCP server (spec 108). Transport handlers enqueue requests;
// `Shell` drains them once per frame before the screen update. A per-call CAS state gives true
// at-most-once semantics: 0 = pending, 1 = cancelled by timeout, 2 = claimed/applying.

open System
open System.Collections.Concurrent
open System.Threading
open System.Threading.Tasks
open Mcp.Wire
open Mcp.Tools

type RequestKind =
    | ToolRequest
    | ResourceRequest

type Request =
    { Kind : RequestKind
      Name : string
      Arguments : string }

/// A queued request and its completion state. The state is a one-element array so `Interlocked`
/// can CAS it without a lock.
[<Sealed>]
type internal PendingCall(request: Request) =
    let tcs = TaskCompletionSource<Outcome>(TaskCreationOptions.RunContinuationsAsynchronously)
    let state = [| 0 |]
    member _.Request = request
    member _.Tcs = tcs
    member _.State = state

/// A service instance owns one queue and timeout; created by `Shell.run` only when the host starts.
[<Sealed>]
type Service(timeoutMs: int) =
    let queue = ConcurrentQueue<PendingCall>()
    let timeout = max 1 timeoutMs
    member internal _.Queue = queue
    member _.TimeoutMs = timeout

let defaultTimeoutMs = 5000

let create (timeoutMs: int) : Service = Service(timeoutMs)

let createDefault () : Service = Service(defaultTimeoutMs)

/// Enqueue a request and await its outcome, bounded by the service timeout. A call whose wait expires
/// before a pump claims it is cancelled and will be skipped; a call already claimed is awaited so the
/// caller gets the real result rather than a timeout for an applied mutation.
let submit (service: Service) (request: Request) : Task<Outcome> =
    task {
        let call = PendingCall(request)
        service.Queue.Enqueue call
        let delay = Task.Delay(service.TimeoutMs)
        let! winner = Task.WhenAny(call.Tcs.Task, delay)
        if obj.ReferenceEquals(winner, call.Tcs.Task) then
            return! call.Tcs.Task
        else
            if Interlocked.CompareExchange(&call.State.[0], 1, 0) = 0 then
                return errorOutcome (sprintf "MCP call timed out after %d ms" service.TimeoutMs)
            else
                return! call.Tcs.Task
    }

/// Drain the queue on the game's frame thread. When `canServe` is false (not on the gameplay screen,
/// or not editing), every pending call is completed with a structured edit-mode error and no state
/// is touched. When the queue is empty this is a single dequeue attempt with no allocation.
let pump (canServe: bool) (service: Service) (shared: SharedState.SharedState) (state: byref<GameplayState.GameplayState>) : unit =
    let mutable call = Unchecked.defaultof<PendingCall>
    while service.Queue.TryDequeue(&call) do
        if Interlocked.CompareExchange(&call.State.[0], 2, 0) = 0 then
            let outcome =
                if not canServe then
                    errorOutcome "MCP is available only on the gameplay screen in edit mode"
                else
                    match call.Request.Kind with
                    | RequestKind.ToolRequest ->
                        invoke shared &state call.Request.Name call.Request.Arguments
                    | RequestKind.ResourceRequest ->
                        readResource shared &state call.Request.Name
            call.Tcs.TrySetResult outcome |> ignore
