module EnvironmentBatch

// Gathers a zone's static scene (placed props + the environment's imported parts)
// into a per-frame instance buffer and draws one instanced call per distinct
// submesh. A zone owns its batch, so the gather takes the zone's prop/part maps
// rather than a `Zone` (which would make the compile order cyclic). The grouping
// key is the shared submesh's identity (its uploaded StaticMesh), not a bare submesh
// index: two assets can use index 0 for different geometry, so they must never be
// merged. Owns grow-only GPU/CPU buffers, allocated lazily on first gather;
// steady-state frames allocate nothing, and a dirty gather reuses its buffers
// and grows only when the instance count exceeds capacity.
//
// Spec 113 adds camera frustum filtering: an optional frustum rejects objects whose
// conservative world box lies wholly outside a viewing plane. Retained membership is
// tracked in per-slot flag snapshots; a camera-only membership change reuses the
// established registry and full-scene capacity, while a content-dirty gather registers
// every live submesh identity and pre-sizes the instance buffer for the whole static
// scene so camera motion never allocates or grows.

open System
open System.Collections.Generic
open System.Numerics
open System.Runtime.InteropServices
open SDL3
open Gpu
open Texture
open StaticMesh
open EnvironmentAsset
open Entity
open SlotMap

// ── batch state ──
type EnvironmentBatch =
    { mutable Instances : InstanceBuffer.InstanceBuffer
      Registry : ResizeArray<LoadedSubmesh>   // dense; index = identity slot
      Lookup : Dictionary<nativeint, int>      // uploaded vertex buffer -> slot
      mutable Counts : int array
      mutable Starts : int array
      mutable Cursor : int array
      ViewProjBytes : byte array
      mutable DrawCalls : int
      mutable InstanceCount : int
      mutable Dirty : bool                   // the static scene changed since the last gather

      // ── spec 113 culling state ──
      mutable PropRetainedFlags : bool array  // one per prop slot, from the last visibility pass
      mutable PartRetainedFlags : bool array  // one per environment-part slot
      mutable PropEligible : int
      mutable PropRetained : int
      mutable PropCulled : int
      mutable PartEligible : int
      mutable PartRetained : int
      mutable PartCulled : int
      mutable Uncertain : int                 // retained static objects whose box was invalid
      mutable SubmittedTriangles : int }

// No device and no GPU allocation; buffers are created on the first gather. Dirty, so the first gather
// builds the scene.
let create () : EnvironmentBatch =
    { Instances = InstanceBuffer.create ()
      Registry = ResizeArray()
      Lookup = Dictionary()
      Counts = Array.empty
      Starts = Array.empty
      Cursor = Array.empty
      ViewProjBytes = Array.zeroCreate<byte> 64
      DrawCalls = 0
      InstanceCount = 0
      Dirty = true
      PropRetainedFlags = Array.empty
      PartRetainedFlags = Array.empty
      PropEligible = 0
      PropRetained = 0
      PropCulled = 0
      PartEligible = 0
      PartRetained = 0
      PartCulled = 0
      Uncertain = 0
      SubmittedTriangles = 0 }

/// Mark the static scene stale: the next gather rebuilds the counts and instances.
let markDirty (batch: EnvironmentBatch) : unit =
    batch.Dirty <- true

/// Drop every registration and count, and force a fresh gather. Does not free the instance buffer;
/// `release` does that. Required before an environment switch, so no `LoadedSubmesh` from the outgoing
/// environment remains reachable through the registry (F-05).
let reset (batch: EnvironmentBatch) : unit =
    do batch.Registry.Clear()
    do batch.Lookup.Clear()
    batch.Counts <- Array.empty
    batch.Starts <- Array.empty
    batch.Cursor <- Array.empty
    batch.DrawCalls <- 0
    batch.InstanceCount <- 0
    batch.Dirty <- true
    // Keep the snapshot capacity but clear every recorded decision so the next gather sees
    // fresh membership (and no stale flags from an outgoing environment).
    for i in 0 .. batch.PropRetainedFlags.Length - 1 do batch.PropRetainedFlags.[i] <- false
    for i in 0 .. batch.PartRetainedFlags.Length - 1 do batch.PartRetainedFlags.[i] <- false
    batch.PropEligible <- 0
    batch.PropRetained <- 0
    batch.PropCulled <- 0
    batch.PartEligible <- 0
    batch.PartRetained <- 0
    batch.PartCulled <- 0
    batch.Uncertain <- 0
    batch.SubmittedTriangles <- 0

// ── pure planning (headless-testable) ──

// The dense slot for a submesh identity, adding it on first sight. The key is the
// submesh's uploaded vertex buffer, so two assets' index-0 submeshes are distinct.
let register (lookup: Dictionary<nativeint, int>) (next: int) (key: nativeint) : int =
    match lookup.TryGetValue(key) with
    | true, slot -> slot
    | false, _ ->
    lookup.[key] <- next
    next

// Write each group's start offset into `starts`; return the total instance count
// and the number of non-empty groups (the frame's draw calls). A struct tuple keeps
// the membership-changing rebuild path allocation-free.
let planOffsets (counts: int array) (starts: int array) (count: int) : struct (int * int) =
    let mutable total = 0
    let mutable groups = 0
    for slot in 0 .. count - 1 do
        starts.[slot] <- total
        if counts.[slot] > 0 then groups <- groups + 1
        total <- total + counts.[slot]
    struct (total, groups)

// ── gather ──

let private slotFor (batch: EnvironmentBatch) (sub: LoadedSubmesh) : int =
    let next = batch.Registry.Count
    let slot = register batch.Lookup next sub.Mesh.VertexBuffer
    if slot = next then
        do batch.Registry.Add(sub)
        if next >= batch.Counts.Length then
            let capacity = max 4 (batch.Counts.Length * 2)
            let counts = Array.zeroCreate capacity
            do Array.blit batch.Counts 0 counts 0 batch.Counts.Length
            batch.Counts <- counts
            batch.Starts <- Array.zeroCreate capacity
            batch.Cursor <- Array.zeroCreate capacity
        batch.Counts.[next] <- 0
    slot

/// Full-scene registration over a map: every live object's submesh identities are registered and
/// its instance count is added to the scene total. Runs only when content is dirty (or snapshots
/// grew), so camera-only membership changes never register or grow.
let private registerMap (batch: EnvironmentBatch) (map: SlotMap<Prop>) : int =
    let mutable total = 0
    let slots = map.Slots
    for i in 0 .. slots.Length - 1 do
        let slot = &slots.[i]
        if slot.Alive then
            let r = slot.Value.Renderer
            let subs = submeshes r.Asset
            let last = r.SubmeshIndex + r.SubmeshCount - 1
            for si in r.SubmeshIndex .. last do
                do ignore (slotFor batch subs.[si])
            total <- total + r.SubmeshCount
    total

let private countRetained (batch: EnvironmentBatch) (flags: bool array) (map: SlotMap<Prop>) (triangles: byref<int>) : unit =
    let slots = map.Slots
    for i in 0 .. slots.Length - 1 do
        let slot = &slots.[i]
        if slot.Alive && flags.[i] then
            let r = slot.Value.Renderer
            let subs = submeshes r.Asset
            let last = r.SubmeshIndex + r.SubmeshCount - 1
            for si in r.SubmeshIndex .. last do
                let sub = subs.[si]
                let s = batch.Lookup.[sub.Mesh.VertexBuffer]
                batch.Counts.[s] <- batch.Counts.[s] + 1
                triangles <- triangles + sub.Indices.Length / 3

// One instance = the model matrix's four rows then the normal matrix's three rows.
let private writeInstance (offset: int) (model: Matrix4x4) (normal: Matrix4x4) (staging: byte array) : unit =
    do writeMatrix staging offset model
    let rows = MemoryMarshal.Cast<byte, float32>(staging.AsSpan(offset + 64, 48))
    rows.[0] <- normal.M11; rows.[1] <- normal.M12; rows.[2] <- normal.M13; rows.[3] <- normal.M14
    rows.[4] <- normal.M21; rows.[5] <- normal.M22; rows.[6] <- normal.M23; rows.[7] <- normal.M24
    rows.[8] <- normal.M31; rows.[9] <- normal.M32; rows.[10] <- normal.M33; rows.[11] <- normal.M34

let private fillInstance (batch: EnvironmentBatch) (model: Matrix4x4) (r: EnvironmentRender.EnvironmentRender) : unit =
    let subs = submeshes r.Asset
    let world = model * r.OrientationMatrix
    let normal = normalMatrix world
    let last = r.SubmeshIndex + r.SubmeshCount - 1
    for i in r.SubmeshIndex .. last do
        // Every identity was registered by the dirty full-scene pass, so the slot is a plain lookup here.
        let slot = batch.Lookup.[subs.[i].Mesh.VertexBuffer]
        let index = batch.Cursor.[slot]
        batch.Cursor.[slot] <- index + 1
        do writeInstance (index * InstanceBuffer.stride) world normal batch.Instances.Staging

let private fillRetained (batch: EnvironmentBatch) (flags: bool array) (map: SlotMap<Prop>) : unit =
    let slots = map.Slots
    for i in 0 .. slots.Length - 1 do
        let slot = &slots.[i]
        if slot.Alive && flags.[i] then
            do fillInstance batch (Entity.modelMatrix slot.Value.State.Base.Transform) slot.Value.Renderer

let private staticDecision (frustum: Camera.Frustum voption) (model: Matrix4x4) (r: EnvironmentRender.EnvironmentRender) : Culling.Decision =
    match frustum with
    | ValueNone -> Culling.Retain
    | ValueSome _ ->
        let world = Gltf.transformBounds (model * r.OrientationMatrix) r.Bounds
        Culling.decideBox frustum world

// Walk the prop/part maps: decide visibility (writing per-slot snapshots and counting), then
// rebuild/upload only when the content is dirty or retained membership changed. The device is
// needed only to size the instance buffer. Parts arrive as a `voption` so an absent environment
// allocates nothing on the hot path. Returns false when clean and membership unchanged (F-11).
let gather (device: Gpu.Device) (batch: EnvironmentBatch) (props: SlotMap<Prop>) (parts: SlotMap<Prop> voption) (frustum: Camera.Frustum voption) : bool =
    let mutable changed = false
    let mutable uncertain = 0

    // ── ensure per-slot snapshot capacity (grows only on content/capacity discovery) ──
    let mutable snapshotsGrew = false
    let propSlots = props.Slots
    if batch.PropRetainedFlags.Length < propSlots.Length then
        let capacity = max propSlots.Length (max 4 (batch.PropRetainedFlags.Length * 2))
        let next = Array.zeroCreate capacity
        do Array.blit batch.PropRetainedFlags 0 next 0 batch.PropRetainedFlags.Length
        batch.PropRetainedFlags <- next
        snapshotsGrew <- true

    let mutable partSlotsLength = 0
    match parts with
    | ValueSome ps ->
        partSlotsLength <- ps.Slots.Length
        if batch.PartRetainedFlags.Length < partSlotsLength then
            let capacity = max partSlotsLength (max 4 (batch.PartRetainedFlags.Length * 2))
            let next = Array.zeroCreate capacity
            do Array.blit batch.PartRetainedFlags 0 next 0 batch.PartRetainedFlags.Length
            batch.PartRetainedFlags <- next
            snapshotsGrew <- true
    | ValueNone -> ()

    // ── props visibility pass ──
    let mutable propEligible = 0
    let mutable propRetained = 0
    let mutable propCulled = 0
    for i in 0 .. propSlots.Length - 1 do
        let slot = &propSlots.[i]
        let keep =
            if slot.Alive then
                propEligible <- propEligible + 1
                let r = slot.Value.Renderer
                let decision = staticDecision frustum (Entity.modelMatrix slot.Value.State.Base.Transform) r
                match decision with
                | Culling.Retain -> true
                | Culling.RetainUncertain ->
                    uncertain <- uncertain + 1
                    true
                | Culling.Cull -> false
            else false
        if batch.PropRetainedFlags.[i] <> keep then changed <- true
        batch.PropRetainedFlags.[i] <- keep
        if slot.Alive then
            if keep then propRetained <- propRetained + 1 else propCulled <- propCulled + 1
    // Tail slots in an over-allocated snapshot array stay false (cleared in reset).

    // ── environment parts visibility pass ──
    let mutable partEligible = 0
    let mutable partRetained = 0
    let mutable partCulled = 0
    match parts with
    | ValueSome ps ->
        let pslots = ps.Slots
        for i in 0 .. pslots.Length - 1 do
            let slot = &pslots.[i]
            let keep =
                if slot.Alive then
                    partEligible <- partEligible + 1
                    let r = slot.Value.Renderer
                    let decision = staticDecision frustum (Entity.modelMatrix slot.Value.State.Base.Transform) r
                    match decision with
                    | Culling.Retain -> true
                    | Culling.RetainUncertain ->
                        uncertain <- uncertain + 1
                        true
                    | Culling.Cull -> false
                else false
            if batch.PartRetainedFlags.[i] <> keep then changed <- true
            batch.PartRetainedFlags.[i] <- keep
            if slot.Alive then
                if keep then partRetained <- partRetained + 1 else partCulled <- partCulled + 1
    | ValueNone ->
        // No active environment: clear any previous part decisions so removing/switching an
        // environment counts as a membership change.
        for i in 0 .. batch.PartRetainedFlags.Length - 1 do
            if batch.PartRetainedFlags.[i] then changed <- true
            batch.PartRetainedFlags.[i] <- false

    batch.PropEligible <- propEligible
    batch.PropRetained <- propRetained
    batch.PropCulled <- propCulled
    batch.PartEligible <- partEligible
    batch.PartRetained <- partRetained
    batch.PartCulled <- partCulled
    batch.Uncertain <- uncertain

    if not batch.Dirty && not changed && not snapshotsGrew then false else

    // ── dirty content pass: establish registry + full-scene instance capacity ──
    if batch.Dirty || snapshotsGrew then
        let mutable sceneTotal = registerMap batch props
        match parts with
        | ValueSome ps -> sceneTotal <- sceneTotal + registerMap batch ps
        | ValueNone -> ()
        do InstanceBuffer.ensure device &batch.Instances sceneTotal
        do InstanceBuffer.reclaim device &batch.Instances

    // ── retained-only count → offsets → fill ──
    for slot in 0 .. batch.Registry.Count - 1 do
        batch.Counts.[slot] <- 0

    let mutable triangles = 0
    do countRetained batch batch.PropRetainedFlags props &triangles
    match parts with
    | ValueSome ps -> do countRetained batch batch.PartRetainedFlags ps &triangles
    | ValueNone -> ()

    let struct (total, groups) = planOffsets batch.Counts batch.Starts batch.Registry.Count
    do Array.blit batch.Starts 0 batch.Cursor 0 batch.Registry.Count
    batch.InstanceCount <- total
    batch.DrawCalls <- groups
    batch.SubmittedTriangles <- triangles

    do InstanceBuffer.ensure device &batch.Instances total
    do fillRetained batch batch.PropRetainedFlags props
    match parts with
    | ValueSome ps -> do fillRetained batch batch.PartRetainedFlags ps
    | ValueNone -> ()

    batch.Dirty <- false
    true

// ── upload ──

let upload (device: Gpu.Device) (batch: EnvironmentBatch) (cmd: Gpu.CommandBuffer) : unit =
    InstanceBuffer.upload device batch.Instances cmd (batch.InstanceCount * InstanceBuffer.stride)

// Free this batch's instance-buffer GPU memory. Called when the owning zone is
// released (or at shutdown), before the device is destroyed.
let release (device: Gpu.Device) (batch: EnvironmentBatch) : unit =
    InstanceBuffer.release device &batch.Instances

// ── draw ──

// Bind the static pipeline, push the shared viewProj once, then one instanced draw
// per non-empty group.
let render (batch: EnvironmentBatch) (renderPass: Gpu.RenderPass) (cmd: Gpu.CommandBuffer) (pipeline: Gpu.Pipeline) (viewProjection: Matrix4x4) (light: Light) (cameraPos: Vector3) : unit =
    if batch.InstanceCount = 0 then () else

    do writeMatrix batch.ViewProjBytes 0 viewProjection
    do SDL.PushGPUVertexUniformData(cmd, 0u, batch.ViewProjBytes, 64u)
    do SDL.BindGPUGraphicsPipeline(renderPass, pipeline)

    for slot in 0 .. batch.Registry.Count - 1 do
        let count = batch.Counts.[slot]
        if count > 0 then
            let sub = batch.Registry.[slot]
            let binding = InstanceBuffer.binding batch.Instances batch.Starts.[slot]
            do StaticMesh.drawInstanced sub.Mesh renderPass cmd binding (uint32 count) light cameraPos sub.Material
