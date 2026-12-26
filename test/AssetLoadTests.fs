module AssetLoadTests

// The pure half of async environment loading (spec 053): the pending set's bound, de-duplication,
// recency, pinning and drop rules, the claim-hold invariant, and the pool's concurrent-decode bound.
// Device-free — no asset is decoded here (`LoadPool` takes an injected decode).

open System
open System.Threading
open Xunit
open AssetLoad

// ── the pending set (FR-005, FR-006, SC-004) ──

[<Fact>]
let ``a repeat request keeps one entry and moves it to the most recent`` () =
    let q = createQueue 2
    do request q "a" "pa" |> ignore
    do request q "b" "pb" |> ignore
    // Requesting "a" again keeps one entry and makes it most recent, so the next overflow drops "b".
    do request q "a" "pa" |> ignore
    let dropped = request q "c" "pc"
    Assert.Equal<string list>([ "b" ], dropped)
    Assert.True(isPending q "a")
    Assert.False(isPending q "b")

[<Fact>]
let ``a burst beyond the capacity drops the least recently requested and keeps the newest`` () =
    let q = createQueue 3
    for i in 1 .. 3 do
        do request q (sprintf "z%d" i) (sprintf "p%d" i) |> ignore
    let dropped = request q "z4" "p4"
    Assert.Equal<string list>([ "z1" ], dropped)
    Assert.True(isPending q "z4")
    Assert.False(isPending q "z1")

[<Fact>]
let ``a pinned id is never dropped`` () =
    let q = createQueue 2
    do setPinned q [ "active" ]
    do request q "active" "pa" |> ignore
    do request q "b" "pb" |> ignore
    let dropped = request q "c" "pc"
    Assert.DoesNotContain("active", dropped)
    Assert.True(isPending q "active")
    Assert.False(isPending q "b")

[<Fact>]
let ``a multi-source pin set protects every active source and narrowing it releases only unpinned tails`` () =
    let q = createQueue 2
    do request q "a" "pa" |> ignore
    do request q "b" "pb" |> ignore
    // Every source in the active multi-source set (including the incoming one) is protected, so an
    // over-capacity request drops nothing even though the queue exceeds its capacity.
    do setPinned q [ "a"; "b"; "c" ]
    let dropped = request q "c" "pc"
    Assert.Empty(dropped)
    Assert.True(isPending q "a")
    Assert.True(isPending q "b")
    Assert.True(isPending q "c")

    // Narrowing protection to only `b` makes the oldest unpinned entries droppable in LRU order.
    do setPinned q [ "b" ]
    let dropped2 = request q "d" "pd"
    Assert.Equal<string list>([ "a"; "c" ], dropped2)
    Assert.True(isPending q "b")
    Assert.True(isPending q "d")
    Assert.False(isPending q "a")
    Assert.False(isPending q "c")

[<Fact>]
let ``the uploading id is never dropped`` () =
    let q = createQueue 2
    do request q "up" "pu" |> ignore
    do claimNext q |> ignore
    do beginUpload q "up"
    do request q "b" "pb" |> ignore
    let dropped = request q "c" "pc"
    Assert.DoesNotContain("up", dropped)
    Assert.True(isPending q "up")
    Assert.False(isPending q "b")

[<Fact>]
let ``a dropped claimed id stays claimed but is no longer pending`` () =
    let q = createQueue 1
    do request q "a" "pa" |> ignore
    (match claimNext q with
     | Some (id, _) -> Assert.Equal("a", id)
     | None -> failwith "expected a claim")
    Assert.True(isClaimed q "a")
    // A newer request over capacity drops the older, claimed entry: its decode is not cancelled, but
    // its payload will be discarded (FR-005).
    let dropped = request q "b" "pb"
    Assert.Contains("a", dropped)
    Assert.False(isPending q "a")
    Assert.True(isClaimed q "a")

// ── the claim is held until resident (review: no re-decode while uploading) ──

[<Fact>]
let ``a claimed id is not claimed again until it is resident`` () =
    let q = createQueue 4
    do request q "a" "pa" |> ignore
    (match claimNext q with
     | Some (id, _) -> Assert.Equal("a", id)
     | None -> failwith "expected a claim")
    // Decoding, then uploading: the claim is held throughout, so no worker can claim it again.
    Assert.True(isClaimed q "a")
    do beginUpload q "a"
    Assert.Equal<(AssetId * ModelPath) option>(None, claimNext q)
    // Only making it resident releases the claim (and leaves the wanted set).
    do makeResident q "a"
    Assert.False(isClaimed q "a")
    Assert.False(isPending q "a")

// ── the concurrent-decode bound (FR-009) ──

[<Fact>]
let ``the pool never decodes more than its worker count at once`` () =
    use gate = new ManualResetEventSlim(false)
    use full = new ManualResetEventSlim(false)
    let workers = 2
    let sync = obj ()
    let mutable active = 0
    let mutable peak = 0
    // A stub decode that blocks until released, recording how many run at once and signalling once
    // every worker is inside it — a deterministic wait, never a sleep-poll.
    let decode (id: AssetId) (_: ModelPath) : LoadOutcome =
        lock sync (fun () ->
            active <- active + 1
            if active > peak then peak <- active
            if active = workers then full.Set())
        gate.Wait()
        lock sync (fun () -> active <- active - 1)
        LoadFailed(id, "stub")
    let pool = createPool workers 8 decode
    try
        for i in 1 .. workers + 3 do
            do request pool.Queue (sprintf "z%d" i) (sprintf "p%d" i) |> ignore
        Assert.True(full.Wait(TimeSpan.FromSeconds 3.0), "the workers did not all start decoding")
        Assert.Equal(workers, peak)
        Assert.True(inFlight pool <= workers)
    finally
        gate.Set()
        stopPool pool
