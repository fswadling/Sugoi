module ActorAsset

// Shared per-actor asset: manifest metadata plus its loaded runtime data (parsed
// IQM model + uploaded GPU mesh + its embedded morphs + its portraits). Mirrors
// odin-game's `Actor_Asset`. Split out of `Assets` (the manager) so `ActorRender`
// can depend on this type without a cycle back into the manager.

open System
open System.Buffers.Binary
open System.Numerics
open Prime

// One actor's morphs, loaded: the names (a morph's index is its array index) and the
// per-vertex offset buffer, uploaded once and shared by every instance of the asset.
type ActorMorphs =
    { Names : string array
      Count : int
      Playback : Actor.MorphPlayback option
      EntryBase : uint32            // B in 32-bit words: the sparse entry table base (spec 107)
      Buffer : Gpu.Buffer }
    member this.AutomaticCount =
        match this.Playback with Some p -> p.AutomaticCount | None -> 0

// One actor's embedded morph library parsed from its IQM extension, before GPU upload.
type EmbeddedMorphs =
    { Names : string array
      Count : int
      AutomaticCount : int
      Playback : Actor.MorphPlayback option
      EntryBase : uint32
      GeometryOffset : int
      GeometryLength : int
      VertexMargins : Vector3 array }   // per-vertex sum of |dp| over its sparse records (spec 113)

let private SugmExtensionName = 0x4D475553u // FourCC bytes "SUGM"
let private SugmMagic = 0x4D475553u
let private SugmVersion = 1u
let private strictUtf8 = System.Text.UTF8Encoding(false, true)

// Read and validate the embedded SUGM payload (spec 109). No sidecar paths are consulted.
let parseEmbeddedMorphs (iqmBytes: byte array) (model: Iqm.Model) : EmbeddedMorphs option =
    let extensions = Iqm.extensions iqmBytes
    let blocks = extensions |> Array.filter (fun e -> e.Name = SugmExtensionName)
    if blocks.Length = 0 then None else
    if blocks.Length > 1 then failwith "morph extension: more than one SUGM block" else

    let ext = blocks.[0]
    let payloadStart = ext.Offset
    let payloadLength = ext.Length
    if payloadStart % 16 <> 0 then failwith "morph extension: payload misaligned"
    if payloadStart < 0 || payloadLength < 64 || int64 payloadStart + int64 payloadLength > int64 iqmBytes.Length then
        failwith "morph extension: truncated payload"

    let u32At (relative: int) =
        if relative < 0 || relative > payloadLength - 4 then failwith "morph extension: field outside payload"
        BinaryPrimitives.ReadUInt32LittleEndian(ReadOnlySpan<byte>(iqmBytes, payloadStart + relative, 4))
    let intAt (relative: int) =
        let value = u32At relative
        if value > uint32 Int32.MaxValue then failwith "morph extension: value out of range"
        int value
    let require (ok: bool) (message: string) = if not ok then failwithf "morph extension: %s" message

    require (u32At 0 = SugmMagic) "bad magic"
    let version = u32At 4
    if version <> SugmVersion then failwithf "morph extension: unsupported version %d" version
    let byteLength = intAt 8
    require (byteLength = payloadLength) "payload length mismatch"
    let vertexCount = intAt 12
    let morphCount = intAt 16
    let automaticCount = intAt 20
    let nameOffsetsOffset = intAt 24
    let namesOffset = intAt 28
    let namesLength = intAt 32
    let clipCount = intAt 36
    let clipsOffset = intAt 40
    let geometryOffset = intAt 44
    let geometryLength = intAt 48
    let entryBase = intAt 52
    let samplesOffset = intAt 56
    let samplesCount = intAt 60

    require (vertexCount = model.Positions.Length / 3) "vertex count mismatch"
    require (morphCount >= 0 && morphCount <= Gpu.MorphsMax) "morph count out of range"
    require (automaticCount >= 0 && automaticCount <= morphCount) "automatic count out of range"
    require (clipCount = model.Anims.Length) "clip count mismatch"

    let checkSection label offset length alignment =
        require (length >= 0 && int64 offset + int64 length <= int64 payloadLength) (sprintf "%s outside payload" label)
        require (offset >= 64) (sprintf "%s overlaps header" label)
        require (offset % alignment = 0) (sprintf "%s misaligned" label)
    let sections =
        [ "name offsets", nameOffsetsOffset, morphCount * 4, 4
          "names", namesOffset, namesLength, 4
          "clips", clipsOffset, clipCount * 8, 4
          "geometry", geometryOffset, geometryLength, 16
          "samples", samplesOffset, samplesCount * 4, 16 ]
    for (label, offset, length, alignment) in sections do
        checkSection label offset length alignment
    let occupied =
        [ for (label, offset, length, _) in sections do
            if length > 0 then yield (label, offset, offset + length) ]
        |> List.sortBy (fun (_, start, _) -> start)
    let mutable previousLabel = ""
    let mutable previousEnd = 0
    for (label, start, finish) in occupied do
        if previousLabel <> "" then
            require (start >= previousEnd) (sprintf "%s overlaps %s" label previousLabel)
        previousLabel <- label
        previousEnd <- finish

    let names =
        Array.init morphCount (fun i ->
            let local = int (u32At (nameOffsetsOffset + i * 4))
            require (local >= namesOffset && local < namesOffset + namesLength) (sprintf "name %d outside blob" i)
            let mutable endOffset = local
            while endOffset < namesOffset + namesLength && iqmBytes.[payloadStart + endOffset] <> 0uy do
                endOffset <- endOffset + 1
            require (endOffset < namesOffset + namesLength) (sprintf "name %d is not terminated" i)
            try strictUtf8.GetString(iqmBytes, payloadStart + local, endOffset - local)
            with _ -> failwithf "morph extension: name %d is not valid UTF-8" i)
    let seenNames = System.Collections.Generic.HashSet<string>(StringComparer.Ordinal)
    for i in 0 .. names.Length - 1 do
        require (not (String.IsNullOrWhiteSpace names.[i])) (sprintf "name %d is blank" i)
        require (seenNames.Add names.[i]) (sprintf "duplicate control name '%s'" names.[i])

    let clipOffsets = Array.zeroCreate<int> clipCount
    let mutable running = samplesOffset
    for i in 0 .. clipCount - 1 do
        let sampleOffset = int (u32At (clipsOffset + i * 8))
        let sampleCount = int (u32At (clipsOffset + i * 8 + 4))
        require (sampleOffset % 4 = 0) (sprintf "clip %d sample offset misaligned" i)
        require (sampleCount = automaticCount * model.Anims.[i].NumFrames) (sprintf "clip %d sample count mismatch" i)
        if automaticCount = 0 then
            require (samplesCount = 0 && sampleOffset = samplesOffset) (sprintf "clip %d zero-sample offset mismatch" i)
            clipOffsets.[i] <- 0
        else
            require (sampleOffset = running) (sprintf "clip %d sample offset mismatch" i)
            clipOffsets.[i] <- (sampleOffset - samplesOffset) / 4
            running <- running + sampleCount * 4
    if automaticCount = 0 then
        require (samplesCount = 0) "zero automatic count with samples"
    else
        require (running = samplesOffset + samplesCount * 4) "sample block coverage mismatch"

    let expectedBase = 4 * ((vertexCount + 4) / 4)
    require (entryBase = expectedBase) "entry base mismatch"
    require (geometryLength >= entryBase * 4) "geometry shorter than offset table"
    require ((geometryLength - entryBase * 4) % 32 = 0) "geometry record table misaligned"
    require (vertexCount + 1 <= entryBase) "offset table too short"
    for i in vertexCount + 1 .. entryBase - 1 do
        require (u32At (geometryOffset + i * 4) = 0u) (sprintf "offset table padding word %d is non-zero" i)
    let pairCount = int (u32At (geometryOffset + vertexCount * 4))
    require (pairCount >= 0 && entryBase * 4 + pairCount * 32 = geometryLength) "geometry length mismatch"
    let vertexOffsets = Array.zeroCreate<int> (vertexCount + 1)
    let mutable previous = 0
    for v in 0 .. vertexCount do
        let offset = int (u32At (geometryOffset + v * 4))
        if v = 0 then require (offset = 0) "first vertex offset must be zero"
        require (offset >= previous) (sprintf "offset table not monotonic at vertex %d" v)
        if v = vertexCount then require (offset = pairCount) "terminal offset mismatch"
        vertexOffsets.[v] <- offset
        previous <- offset
    let vertexMargins = Array.zeroCreate<Vector3> vertexCount
    for v in 0 .. vertexCount - 1 do
        let mutable lastControl = -1
        let mutable mx = 0.0f
        let mutable my = 0.0f
        let mutable mz = 0.0f
        for i in vertexOffsets.[v] .. vertexOffsets.[v + 1] - 1 do
            let record = geometryOffset + entryBase * 4 + i * 32
            let control = int (u32At record)
            require (control >= 0 && control < morphCount) (sprintf "record %d control out of range" i)
            require (control > lastControl) (sprintf "vertex %d records not ascending by control" v)
            lastControl <- control
            let mutable dp = Vector3.Zero
            for k in 0 .. 5 do
                let value = BitConverter.Int32BitsToSingle(int (u32At (record + 4 + k * 4)))
                require (Single.IsFinite value) (sprintf "record %d has non-finite data" i)
                if k = 0 then dp.X <- abs value
                elif k = 1 then dp.Y <- abs value
                elif k = 2 then dp.Z <- abs value
            mx <- mx + dp.X
            my <- my + dp.Y
            mz <- mz + dp.Z
            require (u32At (record + 28) = 0u) (sprintf "record %d reserved word is non-zero" i)
        vertexMargins.[v] <- Vector3(mx, my, mz)

    let samples = Array.zeroCreate<float32> samplesCount
    for i in 0 .. samplesCount - 1 do
        let value = BitConverter.Int32BitsToSingle(int (u32At (samplesOffset + i * 4)))
        require (Single.IsFinite value && value >= 0f && value <= 1f) (sprintf "sample %d out of range" i)
        samples.[i] <- value

    if morphCount = 0 then None else
    let playback : Actor.MorphPlayback option =
        if automaticCount = 0 then None
        else Some { AutomaticCount = automaticCount; Samples = samples; ClipOffsets = clipOffsets }
    Some
        { Names = names
          Count = morphCount
          AutomaticCount = automaticCount
          Playback = playback
          EntryBase = uint32 entryBase
          GeometryOffset = payloadStart + geometryOffset
          GeometryLength = geometryLength
          VertexMargins = vertexMargins }

// ── portraits (spec 038) ──

/// The portrait paths an actor manifest declares, one per expression. Five **named** fields
/// rather than an emotion-keyed map, because this module is compiled before the dialogue one
/// (which owns `Emotion`) and because it is the reference's own shape. An absent field parses
/// to `null`.
[<SymbolicExpansion>]
type PortraitPaths =
    { Neutral : string
      Happy : string
      Sad : string
      Angry : string
      Surprised : string }

/// The portraits an actor declares, loaded once and shared by every instance of the asset.
type ActorPortraits =
    { Neutral : Texture.Texture
      Happy : Texture.Texture
      Sad : Texture.Texture
      Angry : Texture.Texture
      Surprised : Texture.Texture }

type ActorAsset =
    { Id : string
      Name : string
      ModelPath : string
      Bounds : Gltf.Bounds
      MotionBounds : ActorBounds.Precomputed   // per-asset bind boxes for frustum culling (spec 113)
      Mesh : Mesh.Mesh
      Model : Actor.ActorModel
      Morphs : ActorMorphs option
      /// The actor's portraits, one per expression, loaded once (spec 038). `None` when the
      /// manifest declares no `[Portraits …]` block, which is legal: such a character simply
      /// cannot speak a portrait line.
      Portraits : ActorPortraits option
      /// The actor's sway chains (spec 091), resolved against its skeleton once and shared by every
      /// instance. A chain that could not resolve was reported and dropped at load, so this holds only
      /// usable chains — `[||]` when the manifest declares none, which is the common case.
      SwayChains : Sway.SwayChainDef array
      /// Fixed diagnostic material, shared by unresolved actor draws (spec 125).
      DiagnosticMaterial : Texture.Material }

/// The directory an actor's textures resolve from: the manifest's declared root-relative directory
/// when present, otherwise the model's own directory.
let textureDirectory (modelDirectory: string) (declared: string) : string =
    if System.String.IsNullOrEmpty declared then modelDirectory else declared

/// The five portrait fields, paired with their names, so a gap can be named in the failure.
let portraitValues (p: PortraitPaths) : (string * string) list =
    [ "Neutral", p.Neutral
      "Happy", p.Happy
      "Sad", p.Sad
      "Angry", p.Angry
      "Surprised", p.Surprised ]

/// A portrait set is all-or-nothing: a `[Portraits …]` block with some expressions declared and
/// others not is a broken asset, reported at load naming what is missing (FR-006, SC-008). A set
/// with no paths at all is not a failure — the caller treats it as "declares no portraits" — and
/// is not this function's concern.
let requireComplete (p: PortraitPaths) : unit =
    let values = portraitValues p
    let empty = values |> List.filter (fun (_, v) -> System.String.IsNullOrEmpty v)
    if empty.Length > 0 && empty.Length < values.Length then
        let missing = empty |> List.map fst |> String.concat ", "
        failwithf "actor portraits: the declared set is missing %s" missing
