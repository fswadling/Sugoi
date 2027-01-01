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
type LayerSnapshot =
    { PartEpoch : uint32
      mutable Flags : bool array }   // one per part slot of the layer, from the last visibility pass

[<Struct>]
type TransparentInstance =
    { Slot : int
      World : Matrix4x4
      Normal : Matrix4x4
      Center : Vector3        // world-space centre of the submesh bounds
      Data : Surface.SurfaceInstanceData }   // resolved per-instance surface vectors

[<Struct>]
type DrawGroup =
    { Submesh : LoadedSubmesh
      Technique : Surface.Technique
      Mirrored : bool
      Resource : string
      LayeredKey : string
      PaintKey : string }

type EnvironmentBatch =
    { mutable Instances : InstanceBuffer.InstanceBuffer
      Registry : ResizeArray<DrawGroup>        // dense; index = group slot
      Lookup : Dictionary<struct (nativeint * Surface.Technique * bool * string * string * string * nativeint), int>  // (uploaded vertex buffer, technique, mirrored, resource, layered, paint, paint array handle) -> slot
      mutable Counts : int array
      mutable Starts : int array
      mutable Cursor : int array
      ViewProjBytes : byte array           // viewProj (64) + cameraPos (16)
      LayeredScratch : SDL.GPUTextureSamplerBinding array  // reusable 11-slot layered sampler staging
      mutable DrawCalls : int
      mutable InstanceCount : int
      mutable Dirty : bool                   // the static scene changed since the last gather

      // ── blended static instances (spec 116) ──
      mutable TransparentBuffer : InstanceBuffer.InstanceBuffer
      mutable TransparentItems : TransparentInstance array
      mutable TransparentCount : int
      mutable TransparentDrawCalls : int
      mutable LastCameraPos : Vector3
      mutable OpaqueUploadDirty : bool
      mutable TransparentUploadDirty : bool

      // ── spec 113 culling state / spec 114 per-layer snapshots ──
      mutable PropRetainedFlags : bool array  // one per prop slot, from the last visibility pass
      LayerSnapshots : ResizeArray<LayerSnapshot>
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
      ViewProjBytes = Array.zeroCreate<byte> 80
      LayeredScratch = Array.zeroCreate<SDL.GPUTextureSamplerBinding> 11
      DrawCalls = 0
      InstanceCount = 0
      Dirty = true
      TransparentBuffer = InstanceBuffer.create ()
      TransparentItems = Array.empty
      TransparentCount = 0
      TransparentDrawCalls = 0
      LastCameraPos = Vector3.Zero
      OpaqueUploadDirty = false
      TransparentUploadDirty = false
      PropRetainedFlags = Array.empty
      LayerSnapshots = ResizeArray()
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
    batch.TransparentCount <- 0
    batch.TransparentDrawCalls <- 0
    batch.LastCameraPos <- Vector3.Zero
    batch.OpaqueUploadDirty <- false
    batch.TransparentUploadDirty <- false
    batch.Dirty <- true
    // Keep the snapshot capacity but clear every recorded decision so the next gather sees
    // fresh membership (and no stale flags from an outgoing layer/environment).
    for i in 0 .. batch.PropRetainedFlags.Length - 1 do batch.PropRetainedFlags.[i] <- false
    batch.LayerSnapshots.Clear()
    batch.PropEligible <- 0
    batch.PropRetained <- 0
    batch.PropCulled <- 0
    batch.PartEligible <- 0
    batch.PartRetained <- 0
    batch.PartCulled <- 0
    batch.Uncertain <- 0
    batch.SubmittedTriangles <- 0

// ── pure planning (headless-testable) ──

// The dense slot for a submesh identity, technique and facing class, adding it on first sight.
// The key is the submesh's uploaded vertex buffer plus the resolved technique plus whether the
// placement mirrors it, so two assets' index-0 submeshes and different techniques stay distinct.
// The paint array handle carries the layered binding's slice layout: membership changes create a
// new array, splitting the group and rebuilding the batch.
let register (lookup: Dictionary<struct (nativeint * Surface.Technique * bool * string * string * string * nativeint), int>) (next: int) (vertexBuffer: nativeint) (technique: Surface.Technique) (mirrored: bool) (resource: string) (layeredKey: string) (paintKey: string) (paintArray: nativeint) : int =
    let key = struct (vertexBuffer, technique, mirrored, resource, layeredKey, paintKey, paintArray)
    match lookup.TryGetValue(key) with
    | true, slot -> slot
    | false, _ ->
    lookup.[key] <- next
    next

/// Paint array handle of the layered binding for a resolved entry; zero for non-layered groups and
/// missing bindings. The array is the binding's last sampler and its handle changes whenever the
/// consumed map layout does.
let private paintArrayHandle (layered: PaintStore.LayeredBindingView) (technique: Surface.Technique) (layeredKey: string) (paintKey: string) : nativeint =
    if technique <> Surface.StaticLayeredPbr then 0n else
    match Map.tryFind (layeredKey, paintKey) layered with
    | None -> 0n
    | Some binding ->
    let samplers = binding.Samplers
    if samplers.Length = 0 then 0n else samplers.[samplers.Length - 1].Texture

/// True when a placed world matrix reverses orientation (the authored front is mirrored).
let reversesOrientation (world: Matrix4x4) : bool =
    world.GetDeterminant() < 0.0f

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

let private slotFor (batch: EnvironmentBatch) (layered: PaintStore.LayeredBindingView) (sub: LoadedSubmesh) (technique: Surface.Technique) (mirrored: bool) (resource: string) (layeredKey: string) (paintKey: string) : int =
    let paintArray = paintArrayHandle layered technique layeredKey paintKey
    let next = batch.Registry.Count
    let slot = register batch.Lookup next sub.Mesh.VertexBuffer technique mirrored resource layeredKey paintKey paintArray
    if slot = next then
        do batch.Registry.Add({ Submesh = sub; Technique = technique; Mirrored = mirrored; Resource = resource; LayeredKey = layeredKey; PaintKey = paintKey })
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
/// its opaque and blended instance counts are added to the scene totals. Runs only when content is
/// dirty (or snapshots grew), so camera-only membership changes never register or grow.
let private registerMap (batch: EnvironmentBatch) (layered: PaintStore.LayeredBindingView) (map: SlotMap<Prop>) : struct (int * int) =
    let mutable opaque = 0
    let mutable transparent = 0
    let slots = map.Slots
    for i in 0 .. slots.Length - 1 do
        let slot = &slots.[i]
        if slot.Alive then
            let r = slot.Value.Renderer
            let subs = submeshes r.Asset
            let last = r.SubmeshIndex + r.SubmeshCount - 1
            for si in r.SubmeshIndex .. last do
                let sub = subs.[si]
                let entry = SurfaceResolver.entryAt r si
                let technique = entry.Technique
                do ignore (slotFor batch layered sub technique false entry.Resource entry.LayeredKey entry.PaintKey)
                if not sub.Material.DoubleSided then do ignore (slotFor batch layered sub technique true entry.Resource entry.LayeredKey entry.PaintKey)
                if sub.Material.AlphaMode = Gltf.Blend then transparent <- transparent + 1 else opaque <- opaque + 1
    struct (opaque, transparent)

let private ensureTransparentItems (batch: EnvironmentBatch) (needed: int) : unit =
    if needed > batch.TransparentItems.Length then
        let capacity = max needed (max 4 (batch.TransparentItems.Length * 2))
        let next = Array.zeroCreate<TransparentInstance> capacity
        if batch.TransparentItems.Length > 0 then Array.blit batch.TransparentItems 0 next 0 batch.TransparentItems.Length
        batch.TransparentItems <- next

/// Stable insertion sort back-to-front by squared distance to the camera. Returns true iff any two
/// items swapped (the order changed).
let sortTransparent (items: TransparentInstance array) (count: int) (cameraPos: Vector3) : bool =
    let mutable moved = false
    for i in 1 .. count - 1 do
        let item = items.[i]
        let depth = Vector3.DistanceSquared(cameraPos, item.Center)
        let mutable j = i - 1
        while j >= 0 && Vector3.DistanceSquared(cameraPos, items.[j].Center) < depth do
            items.[j + 1] <- items.[j]
            j <- j - 1
            moved <- true
        items.[j + 1] <- item
    moved

let private countTransparentRuns (items: TransparentInstance array) (count: int) : int =
    let mutable runs = 0
    let mutable i = 0
    while i < count do
        runs <- runs + 1
        let slot = items.[i].Slot
        i <- i + 1
        while i < count && items.[i].Slot = slot do
            i <- i + 1
    runs

let private snapshotIndex (batch: EnvironmentBatch) (partEpoch: uint32) : int =
    let mutable found = -1
    let mutable i = 0
    while found < 0 && i < batch.LayerSnapshots.Count do
        if batch.LayerSnapshots.[i].PartEpoch = partEpoch then found <- i
        i <- i + 1
    if found < 0 then
        batch.LayerSnapshots.Add({ PartEpoch = partEpoch; Flags = Array.empty })
        found <- batch.LayerSnapshots.Count - 1
    found

let private ensureSnapshotCapacity (batch: EnvironmentBatch) (snapIndex: int) (needed: int) : bool =
    let snap = batch.LayerSnapshots.[snapIndex]
    if snap.Flags.Length < needed then
        let capacity = max needed (max 4 (snap.Flags.Length * 2))
        let next = Array.zeroCreate capacity
        if snap.Flags.Length > 0 then Array.blit snap.Flags 0 next 0 snap.Flags.Length
        snap.Flags <- next
        true
    else false

let private countRetained (batch: EnvironmentBatch) (layered: PaintStore.LayeredBindingView) (flags: bool array) (map: SlotMap<Prop>) (layerPlacement: Matrix4x4) (triangles: byref<int>) (transparent: byref<int>) : unit =
    let slots = map.Slots
    for i in 0 .. slots.Length - 1 do
        let slot = &slots.[i]
        if slot.Alive && flags.[i] then
            let r = slot.Value.Renderer
            let world = EnvironmentRender.worldMatrix (Entity.modelMatrix (Entity.effectiveTransform slot.Value)) r layerPlacement
            let mirroredWorld = world.GetDeterminant() < 0.0f
            let subs = submeshes r.Asset
            let last = r.SubmeshIndex + r.SubmeshCount - 1
            for si in r.SubmeshIndex .. last do
                let sub = subs.[si]
                if sub.Material.AlphaMode = Gltf.Blend then transparent <- transparent + 1
                else
                    let entry = SurfaceResolver.entryAt r si
                    let technique = entry.Technique
                    let mirrored = not sub.Material.DoubleSided && mirroredWorld
                    let paintArray = paintArrayHandle layered technique entry.LayeredKey entry.PaintKey
                    let s = batch.Lookup.[struct (sub.Mesh.VertexBuffer, technique, mirrored, entry.Resource, entry.LayeredKey, entry.PaintKey, paintArray)]
                    batch.Counts.[s] <- batch.Counts.[s] + 1
                triangles <- triangles + sub.Indices.Length / 3

// One instance = model rows (64), normal rows (48), then the three generic vectors (48).
let private writeInstance (offset: int) (model: Matrix4x4) (normal: Matrix4x4) (data: Surface.SurfaceInstanceData) (staging: byte array) : unit =
    do writeMatrix staging offset model
    let rows = MemoryMarshal.Cast<byte, float32>(staging.AsSpan(offset + 64, 48))
    rows.[0] <- normal.M11; rows.[1] <- normal.M12; rows.[2] <- normal.M13; rows.[3] <- normal.M14
    rows.[4] <- normal.M21; rows.[5] <- normal.M22; rows.[6] <- normal.M23; rows.[7] <- normal.M24
    rows.[8] <- normal.M31; rows.[9] <- normal.M32; rows.[10] <- normal.M33; rows.[11] <- normal.M34
    do writeVector4 staging (offset + Gpu.InstanceVectorOffset) data.Data0
    do writeVector4 staging (offset + Gpu.InstanceVectorOffset + Gpu.InstanceVectorStride) data.Data1
    do writeVector4 staging (offset + Gpu.InstanceVectorOffset + Gpu.InstanceVectorStride * 2) data.Data2

let private writeTransparentStaging (batch: EnvironmentBatch) : unit =
    for i in 0 .. batch.TransparentCount - 1 do
        let item = batch.TransparentItems.[i]
        writeInstance (i * InstanceBuffer.stride) item.World item.Normal item.Data batch.TransparentBuffer.Staging

let private fillEntity (batch: EnvironmentBatch) (layered: PaintStore.LayeredBindingView) (model: Matrix4x4) (layerPlacement: Matrix4x4) (r: EnvironmentRender.EnvironmentRender) (transparentIndex: byref<int>) : unit =
    let subs = submeshes r.Asset
    let world = EnvironmentRender.worldMatrix model r layerPlacement
    let normal = normalMatrix world
    let mirroredWorld = world.GetDeterminant() < 0.0f
    let last = r.SubmeshIndex + r.SubmeshCount - 1
    for i in r.SubmeshIndex .. last do
        let sub = subs.[i]
        let entry = SurfaceResolver.entryAt r i
        // Every group was registered by the dirty full-scene pass, so the slot is a plain lookup here.
        let mirrored = not sub.Material.DoubleSided && mirroredWorld
        let paintArray = paintArrayHandle layered entry.Technique entry.LayeredKey entry.PaintKey
        let slot = batch.Lookup.[struct (sub.Mesh.VertexBuffer, entry.Technique, mirrored, entry.Resource, entry.LayeredKey, entry.PaintKey, paintArray)]
        if sub.Material.AlphaMode = Gltf.Blend then
            let center = Vector3.Transform((sub.Bounds.Min + sub.Bounds.Max) * 0.5f, world)
            batch.TransparentItems.[transparentIndex] <- { Slot = slot; World = world; Normal = normal; Center = center; Data = entry.InstanceData }
            transparentIndex <- transparentIndex + 1
        else
            let index = batch.Cursor.[slot]
            batch.Cursor.[slot] <- index + 1
            writeInstance (index * InstanceBuffer.stride) world normal entry.InstanceData batch.Instances.Staging

let private fillRetained (batch: EnvironmentBatch) (layered: PaintStore.LayeredBindingView) (flags: bool array) (map: SlotMap<Prop>) (layerPlacement: Matrix4x4) (transparentIndex: byref<int>) : unit =
    let slots = map.Slots
    for i in 0 .. slots.Length - 1 do
        let slot = &slots.[i]
        if slot.Alive && flags.[i] then
            do fillEntity batch layered (Entity.modelMatrix (Entity.effectiveTransform slot.Value)) layerPlacement slot.Value.Renderer &transparentIndex

let private staticDecision (frustum: Camera.Frustum voption) (model: Matrix4x4) (layerPlacement: Matrix4x4) (r: EnvironmentRender.EnvironmentRender) : Culling.Decision =
    match frustum with
    | ValueNone -> Culling.Retain
    | ValueSome _ ->
        let world = Gltf.transformBounds (EnvironmentRender.worldMatrix model r layerPlacement) r.Bounds
        Culling.decideBox frustum world

// Walk the prop/part maps: decide visibility (writing per-slot snapshots and counting), then
// rebuild/upload only when the content is dirty or retained membership changed. A camera-only move
// with blended instances re-sorts transparent items and rewrites only their staging. The device is
// needed only to size instance buffers. Parts arrive as a `voption` so an absent environment
// allocates nothing on the hot path. Returns false when clean and nothing needed uploading.
let gather (device: Gpu.Device) (batch: EnvironmentBatch) (props: SlotMap<Prop>) (layers: EnvironmentLayer array) (layerCount: int) (frustum: Camera.Frustum voption) (cameraPos: Vector3) (layered: PaintStore.LayeredBindingView) : bool =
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
                let decision = staticDecision frustum (Entity.modelMatrix (Entity.effectiveTransform slot.Value)) Matrix4x4.Identity r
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

    // ── environment layers visibility pass ──
    let mutable partEligible = 0
    let mutable partRetained = 0
    let mutable partCulled = 0
    for li in 0 .. layerCount - 1 do
        let layer = layers.[li]
        let si = snapshotIndex batch layer.PartEpoch
        let pslots = layer.Parts.Slots
        if ensureSnapshotCapacity batch si pslots.Length then snapshotsGrew <- true
        let flags = batch.LayerSnapshots.[si].Flags
        let visibleActive = layer.State = Active && layer.Settings.Visible
        if visibleActive then
            let placement = EnvironmentLayer.placementMatrix layer
            for i in 0 .. pslots.Length - 1 do
                let slot = &pslots.[i]
                let keep =
                    if slot.Alive then
                        partEligible <- partEligible + 1
                        let r = slot.Value.Renderer
                        let decision = staticDecision frustum (Entity.modelMatrix (Entity.effectiveTransform slot.Value)) placement r
                        match decision with
                        | Culling.Retain -> true
                        | Culling.RetainUncertain ->
                            uncertain <- uncertain + 1
                            true
                        | Culling.Cull -> false
                    else false
                if flags.[i] <> keep then changed <- true
                flags.[i] <- keep
                if slot.Alive then
                    if keep then partRetained <- partRetained + 1 else partCulled <- partCulled + 1
        else
            for i in 0 .. flags.Length - 1 do
                if flags.[i] then changed <- true
                flags.[i] <- false

    batch.PropEligible <- propEligible
    batch.PropRetained <- propRetained
    batch.PropCulled <- propCulled
    batch.PartEligible <- partEligible
    batch.PartRetained <- partRetained
    batch.PartCulled <- partCulled
    batch.Uncertain <- uncertain

    let contentChanged = batch.Dirty || changed || snapshotsGrew
    let cameraMoved = batch.LastCameraPos <> cameraPos
    if not contentChanged && (not cameraMoved || batch.TransparentCount = 0) then
        batch.LastCameraPos <- cameraPos
        false
    elif not contentChanged then
        let reordered = sortTransparent batch.TransparentItems batch.TransparentCount cameraPos
        batch.LastCameraPos <- cameraPos
        if reordered then
            do writeTransparentStaging batch
            batch.TransparentUploadDirty <- true
            batch.TransparentDrawCalls <- countTransparentRuns batch.TransparentItems batch.TransparentCount
            true
        else false
    else

    // ── dirty content pass: establish registry + full-scene instance capacity ──
    if batch.Dirty || snapshotsGrew then
        let mutable opaqueTotal = 0
        let mutable transparentTotal = 0
        let struct (op, tr) = registerMap batch layered props
        opaqueTotal <- opaqueTotal + op
        transparentTotal <- transparentTotal + tr
        for li in 0 .. layerCount - 1 do
            let layer = layers.[li]
            if layer.State = Active && layer.Settings.Visible then
                let struct (layerOpaque, layerTransparent) = registerMap batch layered layer.Parts
                opaqueTotal <- opaqueTotal + layerOpaque
                transparentTotal <- transparentTotal + layerTransparent
        do InstanceBuffer.ensure device &batch.Instances opaqueTotal
        do InstanceBuffer.reclaim device &batch.Instances
        do InstanceBuffer.ensure device &batch.TransparentBuffer transparentTotal
        do InstanceBuffer.reclaim device &batch.TransparentBuffer
        ensureTransparentItems batch transparentTotal

    // ── retained-only count → offsets → fill ──
    for slot in 0 .. batch.Registry.Count - 1 do
        batch.Counts.[slot] <- 0

    let mutable triangles = 0
    let mutable transparentCount = 0
    do countRetained batch layered batch.PropRetainedFlags props Matrix4x4.Identity &triangles &transparentCount
    for li in 0 .. layerCount - 1 do
        let layer = layers.[li]
        if layer.State = Active && layer.Settings.Visible then
            let si = snapshotIndex batch layer.PartEpoch
            let flags = batch.LayerSnapshots.[si].Flags
            do countRetained batch layered flags layer.Parts (EnvironmentLayer.placementMatrix layer) &triangles &transparentCount

    let struct (total, groups) = planOffsets batch.Counts batch.Starts batch.Registry.Count
    do Array.blit batch.Starts 0 batch.Cursor 0 batch.Registry.Count
    batch.InstanceCount <- total
    batch.TransparentCount <- transparentCount
    batch.SubmittedTriangles <- triangles

    do InstanceBuffer.ensure device &batch.Instances total
    do InstanceBuffer.ensure device &batch.TransparentBuffer transparentCount
    ensureTransparentItems batch transparentCount
    let mutable transparentIndex = 0
    do fillRetained batch layered batch.PropRetainedFlags props Matrix4x4.Identity &transparentIndex
    for li in 0 .. layerCount - 1 do
        let layer = layers.[li]
        if layer.State = Active && layer.Settings.Visible then
            let si = snapshotIndex batch layer.PartEpoch
            let flags = batch.LayerSnapshots.[si].Flags
            do fillRetained batch layered flags layer.Parts (EnvironmentLayer.placementMatrix layer) &transparentIndex
    if transparentIndex <> transparentCount then
        invalidOp (sprintf "environment batch: filled %d transparent instances, expected %d" transparentIndex transparentCount)

    if transparentCount > 0 then
        ignore (sortTransparent batch.TransparentItems transparentCount cameraPos)
        do writeTransparentStaging batch
        batch.TransparentUploadDirty <- true
        batch.TransparentDrawCalls <- countTransparentRuns batch.TransparentItems transparentCount
    else
        batch.TransparentUploadDirty <- false
        batch.TransparentDrawCalls <- 0

    batch.OpaqueUploadDirty <- true
    batch.DrawCalls <- groups + batch.TransparentDrawCalls
    batch.LastCameraPos <- cameraPos
    batch.Dirty <- false
    true

// ── upload ──

let upload (device: Gpu.Device) (batch: EnvironmentBatch) (cmd: Gpu.CommandBuffer) : unit =
    if batch.OpaqueUploadDirty then
        InstanceBuffer.upload device batch.Instances cmd (batch.InstanceCount * InstanceBuffer.stride)
        batch.OpaqueUploadDirty <- false
    if batch.TransparentUploadDirty then
        InstanceBuffer.upload device batch.TransparentBuffer cmd (batch.TransparentCount * InstanceBuffer.stride)
        batch.TransparentUploadDirty <- false

// Free this batch's instance-buffer GPU memory. Called when the owning zone is
// released (or at shutdown), before the device is destroyed.
let release (device: Gpu.Device) (batch: EnvironmentBatch) : unit =
    InstanceBuffer.release device &batch.Instances
    InstanceBuffer.release device &batch.TransparentBuffer

// ── draw ──

// Push the shared viewProj once, then draw one instanced call per non-empty group, selecting
// the cull state from the group's material sidedness and facing class.
let render (batch: EnvironmentBatch) (renderPass: Gpu.RenderPass) (cmd: Gpu.CommandBuffer) (bindings: ProjectTextures.BindingView) (layered: PaintStore.LayeredBindingView) (pipelines: Gpu.StaticPipelineSet) (viewProjection: Matrix4x4) (light: Light) (cameraPos: Vector3) : unit =
    if batch.InstanceCount = 0 then () else

    do writeMatrix batch.ViewProjBytes 0 viewProjection
    do writeVector4 batch.ViewProjBytes 64 (Vector4(cameraPos, 0.0f))
    do SDL.PushGPUVertexUniformData(cmd, 0u, batch.ViewProjBytes, 80u)
    let mutable bound = IntPtr.Zero
    for slot in 0 .. batch.Registry.Count - 1 do
        let count = batch.Counts.[slot]
        if count > 0 then
            let group = batch.Registry.[slot]
            let sub = group.Submesh
            let textureBinding =
                match group.Technique, group.Resource with
                | Surface.StaticTexturePbr, resource -> Map.tryFind resource bindings
                | _ -> None
            let layeredBinding =
                match group.Technique with
                | Surface.StaticLayeredPbr -> Map.tryFind (group.LayeredKey, group.PaintKey) layered
                | _ -> None
            let effectiveTechnique =
                match group.Technique, textureBinding, layeredBinding with
                | Surface.StaticTexturePbr, None, _ -> Surface.StaticDiagnostic
                | Surface.StaticLayeredPbr, _, None -> Surface.StaticDiagnostic
                | _ -> group.Technique
            let pipeline = SurfaceBinding.staticPipeline pipelines effectiveTechnique sub.Material group.Mirrored
            if pipeline <> bound then
                do SDL.BindGPUGraphicsPipeline(renderPass, pipeline)
                bound <- pipeline
            match effectiveTechnique, textureBinding, layeredBinding with
            | Surface.StaticTexturePbr, Some texture, _ ->
                do SurfaceBinding.pushTexture cmd texture.NormalMode texture.HasEmissive texture.HasRoughness texture.HasMetallic light cameraPos
                do SurfaceBinding.bindTexture renderPass effectiveTechnique texture.Bindings
            | Surface.StaticLayeredPbr, _, Some binding ->
                if binding.ImportedBase then
                    let material = sub.Material
                    batch.LayeredScratch.[0] <- material.Bindings.[0]
                    batch.LayeredScratch.[1] <- material.Bindings.[1]
                    batch.LayeredScratch.[2] <- material.Bindings.[3]
                    batch.LayeredScratch.[3] <- material.Bindings.[2]
                    batch.LayeredScratch.[4] <- material.Bindings.[2]
                    for i in 0 .. binding.Samplers.Length - 1 do
                        batch.LayeredScratch.[5 + i] <- binding.Samplers.[i]
                    let normalMode =
                        if not material.HasNormal then 0.0f
                        elif material.NormalTwoComponent then 2.0f
                        else 1.0f
                    let hasEmissive = if material.HasEmissive then 1.0f else 0.0f
                    let hasRoughness = if material.HasMetallicRoughness then 1.0f else 0.0f
                    let baseMode = Vector4(normalMode, hasEmissive, hasRoughness, 0.0f)
                    let factors = Vector4(material.Metallic, material.Roughness, material.AlphaCutoff, 0.0f)
                    do SurfaceBinding.pushLayered cmd material.BaseColor factors (Vector4(material.Emissive, 0.0f)) baseMode Vector4.Zero binding.LayerMode binding.LayerTile light cameraPos binding.ChannelRole binding.RoughBinding binding.MetalBinding
                    do SurfaceBinding.bindTexture renderPass effectiveTechnique batch.LayeredScratch
                else
                    do SurfaceBinding.pushLayered cmd binding.BaseColor binding.Factors binding.Emissive binding.BaseMode binding.BaseInfo binding.LayerMode binding.LayerTile light cameraPos binding.ChannelRole binding.RoughBinding binding.MetalBinding
                    do SurfaceBinding.bindTexture renderPass effectiveTechnique binding.Samplers
            | _ ->
                do SurfaceBinding.push cmd effectiveTechnique sub.Material light cameraPos
                do SurfaceBinding.bind renderPass effectiveTechnique sub.Material
            let binding = InstanceBuffer.binding batch.Instances batch.Starts.[slot]
            do StaticMesh.drawInstanced sub.Mesh renderPass cmd binding (uint32 count)

// Push viewProj, then draw sorted runs of consecutive same-slot transparent instances. Each run
// selects its group's blend/cull pipeline; a facing-class change splits a run without reordering.
let renderTransparent (batch: EnvironmentBatch) (renderPass: Gpu.RenderPass) (cmd: Gpu.CommandBuffer) (pipelines: Gpu.StaticPipelineSet) (viewProjection: Matrix4x4) (light: Light) (cameraPos: Vector3) : unit =
    if batch.TransparentCount = 0 then () else

    do writeMatrix batch.ViewProjBytes 0 viewProjection
    do writeVector4 batch.ViewProjBytes 64 (Vector4(cameraPos, 0.0f))
    do SDL.PushGPUVertexUniformData(cmd, 0u, batch.ViewProjBytes, 80u)
    let mutable bound = IntPtr.Zero
    let items = batch.TransparentItems
    let count = batch.TransparentCount
    let mutable i = 0
    while i < count do
        let slot = items.[i].Slot
        let mutable j = i + 1
        while j < count && items.[j].Slot = slot do j <- j + 1
        let group = batch.Registry.[slot]
        let sub = group.Submesh
        let effectiveTechnique =
            match group.Technique with
            | Surface.StaticTexturePbr -> Surface.StaticDiagnostic
            | _ -> group.Technique
        let pipeline = SurfaceBinding.staticPipeline pipelines effectiveTechnique sub.Material group.Mirrored
        if pipeline <> bound then
            do SDL.BindGPUGraphicsPipeline(renderPass, pipeline)
            bound <- pipeline
        do SurfaceBinding.push cmd effectiveTechnique sub.Material light cameraPos
        do SurfaceBinding.bind renderPass effectiveTechnique sub.Material
        let binding = InstanceBuffer.binding batch.TransparentBuffer i
        do StaticMesh.drawInstanced sub.Mesh renderPass cmd binding (uint32 (j - i))
        i <- j
