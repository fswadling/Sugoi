module TextureCompression

// Device-free texture compression primitives (spec 110; fast codec spec 115): role/interpretation
// selection, exact mip/block byte math, clamp-to-edge block padding, CPU mip generation, normal
// eligibility, BC7/BC5 encoding via the vendored native codec (`libtexcodec.so`), content revisions
// and the derived-data disk cache. SDL image decoding and path-level orchestration live in
// `render/Texture.fs`; this module only consumes already-decoded level-0 RGBA pixels.

open System
open System.Buffers.Binary
open System.IO
open System.Runtime.InteropServices
open System.Security.Cryptography
open System.Text

// ── types ──

type MaterialRole =
    | Albedo
    | Emissive
    | Roughness
    | Metallic
    | MetallicRoughness
    | Normal
    | Portrait
    | Sky

type TextureInterpretation =
    | Display
    | Numeric
    | Normal
    | Excluded

type TextureFormat =
    | Bc7Srgb
    | Bc7Linear
    | Bc5Linear
    | Rgba8Srgb
    | Rgba8Linear

type BypassReason =
    | ExtraChannels
    | NoMemorySaving
    | OutOfScope

type AlphaClass =
    | AlphaOpaque
    | AlphaBinary
    | AlphaPartial

[<Struct>]
type ResidentKey =
    { Path : string
      Revision : string
      Interpretation : TextureInterpretation }

type EncodedLevel =
    { Width : int
      Height : int
      Data : byte array }

type TexturePayload =
    | CompressedLevels of EncodedLevel array
    | RawPixels of byte array

type PreparedTexture =
    { Key : ResidentKey
      Width : int
      Height : int
      MipLevels : int
      Format : TextureFormat
      Payload : TexturePayload
      Bytes : int64
      Bypass : BypassReason option
      Alpha : AlphaClass }

[<Struct>]
type CacheEntryAttribution =
    { SourcePath : string
      SourceRevision : string
      Interpretation : TextureInterpretation
      SourceSize : int64
      SourceLastWriteUtcTicks : int64 }

[<Struct>]
type CleanupReport =
    { RemovedEntries : int
      RemovedBytes : int64 }

// ── role mapping ──

let interpretationOf (role: MaterialRole) : TextureInterpretation =
    match role with
    | MaterialRole.Albedo | MaterialRole.Emissive | MaterialRole.Sky -> TextureInterpretation.Display
    | MaterialRole.Roughness | MaterialRole.Metallic | MaterialRole.MetallicRoughness -> TextureInterpretation.Numeric
    | MaterialRole.Normal -> TextureInterpretation.Normal
    | MaterialRole.Portrait -> TextureInterpretation.Excluded

let interpretationTag (interpretation: TextureInterpretation) : string =
    match interpretation with
    | Display -> "display"
    | Numeric -> "numeric"
    | Normal -> "normal"
    | Excluded -> "excluded"

// ── exact byte math ──

let mipLevelsOf (width: int) (height: int) : int =
    if width <= 0 || height <= 0 then invalidArg "width" "texture dimensions must be positive"
    let m = max width height
    32 - System.Numerics.BitOperations.LeadingZeroCount(uint32 m)

let levelDimension (dimension: int) (level: int) : int =
    max 1 (dimension >>> level)

let compressedLevelBytes (width: int) (height: int) : int64 =
    int64 ((width + 3) / 4) * int64 ((height + 3) / 4) * 16L

let uncompressedLevelBytes (width: int) (height: int) : int64 =
    int64 width * int64 height * 4L

let compressedChainBytes (width: int) (height: int) : int64 =
    let levels = mipLevelsOf width height
    let mutable total = 0L
    for level in 0 .. levels - 1 do
        total <- total + compressedLevelBytes (levelDimension width level) (levelDimension height level)
    total

let uncompressedChainBytes (width: int) (height: int) : int64 =
    let levels = mipLevelsOf width height
    let mutable total = 0L
    for level in 0 .. levels - 1 do
        total <- total + uncompressedLevelBytes (levelDimension width level) (levelDimension height level)
    total

// ── clamp-to-edge block padding ──

let padToBlocks (width: int) (height: int) (pixels: byte array) : int * int * byte array =
    if width <= 0 || height <= 0 then invalidArg "width" "texture dimensions must be positive"
    if pixels.Length <> width * height * 4 then
        invalidArg "pixels" (sprintf "expected %d RGBA bytes, got %d" (width * height * 4) pixels.Length)
    let paddedWidth = ((width + 3) / 4) * 4
    let paddedHeight = ((height + 3) / 4) * 4
    let padded = Array.zeroCreate<byte> (paddedWidth * paddedHeight * 4)
    let rowBytes = width * 4
    for y in 0 .. paddedHeight - 1 do
        let sourceY = min y (height - 1)
        let sourceRow = sourceY * rowBytes
        let destRow = y * paddedWidth * 4
        System.Buffer.BlockCopy(pixels, sourceRow, padded, destRow, rowBytes)
        if paddedWidth > width then
            let last = sourceRow + (width - 1) * 4
            for x in width .. paddedWidth - 1 do
                let o = destRow + x * 4
                padded.[o] <- pixels.[last]
                padded.[o + 1] <- pixels.[last + 1]
                padded.[o + 2] <- pixels.[last + 2]
                padded.[o + 3] <- pixels.[last + 3]
    paddedWidth, paddedHeight, padded

// ── CPU mip chain (2×2 coverage box average, clamped edges) ──

let private downsampleHalf (width: int) (height: int) (pixels: byte array) : int * int * byte array =
    let newWidth = max 1 (width >>> 1)
    let newHeight = max 1 (height >>> 1)
    let output = Array.zeroCreate<byte> (newWidth * newHeight * 4)
    for y in 0 .. newHeight - 1 do
        let sy0 = (y * height) / newHeight
        let sy1 = min height (max (sy0 + 1) (((y + 1) * height) / newHeight))
        for x in 0 .. newWidth - 1 do
            let sx0 = (x * width) / newWidth
            let sx1 = min width (max (sx0 + 1) (((x + 1) * width) / newWidth))
            let mutable r = 0
            let mutable g = 0
            let mutable b = 0
            let mutable a = 0
            let mutable count = 0
            for sy in sy0 .. sy1 - 1 do
                for sx in sx0 .. sx1 - 1 do
                    let o = (sy * width + sx) * 4
                    r <- r + int pixels.[o]
                    g <- g + int pixels.[o + 1]
                    b <- b + int pixels.[o + 2]
                    a <- a + int pixels.[o + 3]
                    count <- count + 1
            let divisor = max 1 count
            let d = (y * newWidth + x) * 4
            output.[d] <- byte ((r + divisor / 2) / divisor)
            output.[d + 1] <- byte ((g + divisor / 2) / divisor)
            output.[d + 2] <- byte ((b + divisor / 2) / divisor)
            output.[d + 3] <- byte ((a + divisor / 2) / divisor)
    newWidth, newHeight, output

let mipChain (width: int) (height: int) (pixels: byte array) : (int * int * byte array) list =
    if width <= 0 || height <= 0 then invalidArg "width" "texture dimensions must be positive"
    if pixels.Length <> width * height * 4 then
        invalidArg "pixels" (sprintf "expected %d RGBA bytes, got %d" (width * height * 4) pixels.Length)
    let expected = mipLevelsOf width height
    let rec loop w h px acc =
        let acc = (w, h, px) :: acc
        if w = 1 && h = 1 then List.rev acc
        else
            let nextWidth, nextHeight, nextPixels = downsampleHalf w h px
            loop nextWidth nextHeight nextPixels acc
    let levels = loop width height pixels []
    if levels.Length <> expected then
        failwithf "texture compression: generated %d mip levels, expected %d" levels.Length expected
    levels

// ── normal eligibility ──

let normalEligible (width: int) (height: int) (pixels: byte array) : bool =
    if width <= 0 || height <= 0 then invalidArg "width" "texture dimensions must be positive"
    if pixels.Length <> width * height * 4 then
        invalidArg "pixels" (sprintf "expected %d RGBA bytes, got %d" (width * height * 4) pixels.Length)
    let count = width * height
    let maxMismatches = (count * 2) / 100
    let cosFive = MathF.Cos(5.0f * MathF.PI / 180.0f)
    let mutable mismatches = 0
    let mutable index = 0
    let mutable ok = true
    while ok && index < count do
        let o = index * 4
        let alpha = pixels.[o + 3]
        if alpha <> 255uy then ok <- false else
        let r = float32 pixels.[o] / 255.0f
        let g = float32 pixels.[o + 1] / 255.0f
        let b = float32 pixels.[o + 2] / 255.0f
        let x = r * 2.0f - 1.0f
        let y = g * 2.0f - 1.0f
        let z = b * 2.0f - 1.0f
        if z < 0.0f then ok <- false else
        let zRec = sqrt (max 0.0f (1.0f - x * x - y * y))
        let len1 = sqrt (x * x + y * y + z * z)
        let len2 = sqrt (x * x + y * y + zRec * zRec)
        let mismatch =
            if len1 <= 1e-6f || len2 <= 1e-6f then
                not (len1 <= 1e-6f && len2 <= 1e-6f)
            else
                let cos = (x * x + y * y + z * zRec) / (len1 * len2)
                cos < cosFive
        if mismatch then
            mismatches <- mismatches + 1
            if mismatches > maxMismatches then ok <- false
        index <- index + 1
    ok

// ── format selection ──

let selectFormat (interpretation: TextureInterpretation) (width: int) (height: int) (pixelsOf: unit -> byte array) : TextureFormat * BypassReason option =
    let saves = compressedChainBytes width height < uncompressedChainBytes width height
    match interpretation with
    | TextureInterpretation.Excluded -> Rgba8Linear, Some OutOfScope
    | TextureInterpretation.Display ->
        if saves then Bc7Srgb, None else Rgba8Srgb, Some NoMemorySaving
    | TextureInterpretation.Numeric ->
        if saves then Bc7Linear, None else Rgba8Linear, Some NoMemorySaving
    | TextureInterpretation.Normal ->
        if not (normalEligible width height (pixelsOf ())) then Rgba8Linear, Some ExtraChannels
        elif saves then Bc5Linear, None
        else Rgba8Linear, Some NoMemorySaving

// ── encoding / decoding (vendored native codec) ──

module private Native =
    [<DllImport("texcodec", EntryPoint = "sugoi_bc7_encode", CallingConvention = CallingConvention.Cdecl)>]
    extern int sugoiBc7Encode(byte[] rgba, int width, int height, byte[] outBlocks, int threads)
    [<DllImport("texcodec", EntryPoint = "sugoi_bc5_encode", CallingConvention = CallingConvention.Cdecl)>]
    extern int sugoiBc5Encode(byte[] rgba, int width, int height, byte[] outBlocks, int threads)
    [<DllImport("texcodec", EntryPoint = "sugoi_bc7_decode", CallingConvention = CallingConvention.Cdecl)>]
    extern int sugoiBc7Decode(byte[] blocks, int width, int height, byte[] outRgba)
    [<DllImport("texcodec", EntryPoint = "sugoi_bc5_decode", CallingConvention = CallingConvention.Cdecl)>]
    extern int sugoiBc5Decode(byte[] blocks, int width, int height, byte[] outRgba)
    [<DllImport("texcodec", EntryPoint = "sugoi_codec_worker_count", CallingConvention = CallingConvention.Cdecl)>]
    extern int sugoiCodecWorkerCount()
    [<DllImport("texcodec", EntryPoint = "sugoi_codec_peak_active_workers", CallingConvention = CallingConvention.Cdecl)>]
    extern int sugoiCodecPeakActiveWorkers()

let codecWorkerCount () : int = Native.sugoiCodecWorkerCount()
let codecPeakActiveWorkers () : int = Native.sugoiCodecPeakActiveWorkers()

let encodeCompressed (format: TextureFormat) (width: int) (height: int) (pixels: byte array) : EncodedLevel array =
    let levels = mipChain width height pixels
    levels
    |> List.map (fun (levelWidth, levelHeight, levelPixels) ->
        let paddedWidth, paddedHeight, padded = padToBlocks levelWidth levelHeight levelPixels
        let expected = compressedLevelBytes levelWidth levelHeight
        let data = Array.zeroCreate<byte> (int expected)
        let status =
            match format with
            | Bc7Srgb | Bc7Linear -> Native.sugoiBc7Encode(padded, paddedWidth, paddedHeight, data, 0)
            | Bc5Linear -> Native.sugoiBc5Encode(padded, paddedWidth, paddedHeight, data, 0)
            | Rgba8Srgb | Rgba8Linear -> invalidArg "format" "uncompressed format cannot be block-encoded"
        if status <> 0 then
            failwithf "texture compression: native encode failed (status %d) for %A %dx%d level" status format levelWidth levelHeight
        { Width = levelWidth; Height = levelHeight; Data = data })
    |> List.toArray

let decodeLevel (format: TextureFormat) (level: EncodedLevel) : byte array =
    if level.Width <= 0 || level.Height <= 0 then
        invalidArg "level" (sprintf "texture compression: invalid level dimensions %dx%d" level.Width level.Height)
    let expectedBlocks = compressedLevelBytes level.Width level.Height
    if int64 level.Data.Length <> expectedBlocks then
        failwithf "texture compression: %d block bytes for %dx%d level, expected %d" level.Data.Length level.Width level.Height expectedBlocks
    let output = Array.zeroCreate<byte> (level.Width * level.Height * 4)
    let status =
        match format with
        | Bc7Srgb | Bc7Linear -> Native.sugoiBc7Decode(level.Data, level.Width, level.Height, output)
        | Bc5Linear -> Native.sugoiBc5Decode(level.Data, level.Width, level.Height, output)
        | Rgba8Srgb | Rgba8Linear -> invalidArg "format" "uncompressed format cannot be block-decoded"
    if status <> 0 then
        failwithf "texture compression: native decode failed (status %d) for %A %dx%d level" status format level.Width level.Height
    output

// ── pixel-level preparation ──

let analyzeAlpha (width: int) (height: int) (pixels: byte array) : AlphaClass =
    if width <= 0 || height <= 0 then invalidArg "width" "texture dimensions must be positive"
    if pixels.Length <> width * height * 4 then
        invalidArg "pixels" (sprintf "expected %d RGBA bytes, got %d" (width * height * 4) pixels.Length)
    let count = width * height
    let mutable hasZero = false
    let mutable hasPartial = false
    let mutable index = 3
    while index < count * 4 && not hasPartial do
        let alpha = pixels.[index]
        if alpha <> 255uy then
            if alpha = 0uy then hasZero <- true
            else hasPartial <- true
        index <- index + 4
    if hasPartial then AlphaPartial
    elif hasZero then AlphaBinary
    else AlphaOpaque

let preparePixels (key: ResidentKey) (width: int) (height: int) (pixels: byte array) : PreparedTexture =
    let alpha = analyzeAlpha width height pixels
    let format, bypass = selectFormat key.Interpretation width height (fun () -> pixels)
    match format with
    | Bc7Srgb | Bc7Linear | Bc5Linear ->
        let levels = encodeCompressed format width height pixels
        { Key = key
          Width = width
          Height = height
          MipLevels = levels.Length
          Format = format
          Payload = CompressedLevels levels
          Bytes = compressedChainBytes width height
          Bypass = None
          Alpha = alpha }
    | Rgba8Srgb | Rgba8Linear ->
        { Key = key
          Width = width
          Height = height
          MipLevels = mipLevelsOf width height
          Format = format
          Payload = RawPixels pixels
          Bytes = uncompressedChainBytes width height
          Bypass = bypass
          Alpha = alpha }

// ── source revisions ──

let revisionOfBytes (data: byte array) : string =
    SHA256.HashData(ReadOnlySpan<byte>(data)) |> Convert.ToHexString |> fun s -> s.ToLowerInvariant()

let revisionOfFile (path: string) : string =
    use stream = File.OpenRead path
    SHA256.HashData(stream) |> Convert.ToHexString |> fun s -> s.ToLowerInvariant()

// ── derived-data cache ──

[<Literal>]
let CodecVersion = "bc7enc-f66c2e4/uber0-p64/rgbcx-bc5/v3"

let private cacheFormatVersion = 3u
let private cacheRevisionLength = 64
let private cacheMaxSourcePathLength = 32768
let private cacheFixedHeaderLength = 48
let private cacheLevelTableOffset = cacheFixedHeaderLength + cacheRevisionLength
let private cacheTempMaxAge = TimeSpan.FromHours 1.0
let private strictUtf8 = UTF8Encoding(false, true)

let private formatCode (format: TextureFormat) : byte =
    match format with
    | Bc7Srgb -> 1uy
    | Bc7Linear -> 2uy
    | Bc5Linear -> 3uy
    | Rgba8Srgb | Rgba8Linear -> 0uy

let private formatOfCode (code: byte) : TextureFormat option =
    match code with
    | 1uy -> Some Bc7Srgb
    | 2uy -> Some Bc7Linear
    | 3uy -> Some Bc5Linear
    | _ -> None

let private interpretationCode (interpretation: TextureInterpretation) : byte option =
    match interpretation with
    | Display -> Some 0uy
    | Numeric -> Some 1uy
    | Normal -> Some 2uy
    | Excluded -> None

let private interpretationOfCode (code: byte) : TextureInterpretation option =
    match code with
    | 0uy -> Some Display
    | 1uy -> Some Numeric
    | 2uy -> Some Normal
    | _ -> None

let private alphaCode (alpha: AlphaClass) : byte =
    match alpha with
    | AlphaOpaque -> 0uy
    | AlphaBinary -> 1uy
    | AlphaPartial -> 2uy

let private alphaOfCode (code: byte) : AlphaClass option =
    match code with
    | 0uy -> Some AlphaOpaque
    | 1uy -> Some AlphaBinary
    | 2uy -> Some AlphaPartial
    | _ -> None

let private formatMatchesInterpretation (format: TextureFormat) (interpretation: TextureInterpretation) : bool =
    match format, interpretation with
    | Bc7Srgb, Display -> true
    | Bc7Linear, Numeric -> true
    | Bc5Linear, Normal -> true
    | _ -> false

let private isLowerHex64 (value: string) : bool =
    if value.Length <> cacheRevisionLength then false else
    let mutable ok = true
    let mutable index = 0
    while ok && index < cacheRevisionLength do
        let c = value.[index]
        if not ((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')) then ok <- false
        index <- index + 1
    ok

let private readExact (stream: Stream) (buffer: byte array) : bool =
    let mutable offset = 0
    let mutable ok = true
    while ok && offset < buffer.Length do
        let read = stream.Read(buffer, offset, buffer.Length - offset)
        if read <= 0 then ok <- false else offset <- offset + read
    ok

let defaultCacheDir () : string =
    match Environment.GetEnvironmentVariable "FFS_TEXTURE_CACHE" with
    | null | "" ->
        let baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
        let root = if String.IsNullOrWhiteSpace baseDir then Path.GetTempPath() else baseDir
        Path.Combine(root, "Sugoi", "texture-cache")
    | overridden -> overridden

let cacheKeyFileName (key: ResidentKey) : string =
    let canonical = try Path.GetFullPath key.Path with _ -> key.Path
    let material =
        String.concat "\0" [ canonical; key.Revision; interpretationTag key.Interpretation; CodecVersion ]
    let hash = SHA256.HashData(Encoding.UTF8.GetBytes(material))
    Convert.ToHexString(hash).ToLowerInvariant() + ".texcache"

let mutable private cacheIoReported = false

let private reportCacheIo (error: exn) : unit =
    if not cacheIoReported then
        cacheIoReported <- true
        Diagnostics.reportf "texture cache: %s" error.Message

let private headerLengthOf (sourcePathLength: int) (levelCount: int) : int =
    cacheLevelTableOffset + sourcePathLength + levelCount * 4

type private ParsedCacheHeader =
    { Attribution : CacheEntryAttribution
      Format : TextureFormat
      Width : int
      Height : int
      MipLevels : int
      LevelLengths : int array
      HeaderLength : int
      FileLength : int64
      Alpha : AlphaClass }

let private parseCacheHeader (stream: Stream) : ParsedCacheHeader option =
    let fileLength = stream.Length
    if fileLength < int64 cacheFixedHeaderLength then None else
    let fixedBytes = Array.zeroCreate<byte> cacheFixedHeaderLength
    if not (readExact stream fixedBytes) then None else
    let readU32 (bytes: byte array) (offset: int) =
        BinaryPrimitives.ReadUInt32LittleEndian(ReadOnlySpan<byte>(bytes, offset, 4))
    let magicOk = fixedBytes.[0] = 0x53uy && fixedBytes.[1] = 0x47uy && fixedBytes.[2] = 0x54uy && fixedBytes.[3] = 0x43uy
    let version = readU32 fixedBytes 4
    let format = formatOfCode fixedBytes.[8]
    let interpretation = interpretationOfCode fixedBytes.[9]
    let alpha = alphaOfCode fixedBytes.[10]
    let reservedOk = fixedBytes.[11] = 0uy
    let width = int (readU32 fixedBytes 12)
    let height = int (readU32 fixedBytes 16)
    let mipLevels = int (readU32 fixedBytes 20)
    let levelCount = int (readU32 fixedBytes 24)
    let sourceSize = BinaryPrimitives.ReadInt64LittleEndian(ReadOnlySpan<byte>(fixedBytes, 28, 8))
    let sourceTicks = BinaryPrimitives.ReadInt64LittleEndian(ReadOnlySpan<byte>(fixedBytes, 36, 8))
    let sourcePathLength = int (readU32 fixedBytes 44)
    if not magicOk || version <> cacheFormatVersion || not reservedOk then None
    elif format.IsNone || interpretation.IsNone || alpha.IsNone then None
    elif not (formatMatchesInterpretation format.Value interpretation.Value) then None
    elif width <= 0 || height <= 0 || mipLevels <= 0 || levelCount <> mipLevels then None
    elif mipLevels <> mipLevelsOf width height then None
    elif sourceSize < 0L || sourceTicks < 0L then None
    elif sourcePathLength < 1 || sourcePathLength > cacheMaxSourcePathLength then None
    else
    let revisionOffset = cacheFixedHeaderLength + sourcePathLength
    let tableOffset = revisionOffset + cacheRevisionLength
    let headerLength = tableOffset + levelCount * 4
    if fileLength < int64 headerLength then None else
    let variableLength = sourcePathLength + cacheRevisionLength + levelCount * 4
    let variableBytes = Array.zeroCreate<byte> variableLength
    if not (readExact stream variableBytes) then None else
    let sourcePath =
        try strictUtf8.GetString(variableBytes, 0, sourcePathLength)
        with _ -> ""
    let sourceRevision = Encoding.ASCII.GetString(variableBytes, sourcePathLength, cacheRevisionLength)
    if String.IsNullOrEmpty sourcePath || not (Path.IsPathFullyQualified sourcePath) || not (isLowerHex64 sourceRevision) then None else
    let levelLengths = Array.zeroCreate<int> levelCount
    let lengthTableOffset = sourcePathLength + cacheRevisionLength
    let mutable valid = true
    let mutable payloadBytes = 0L
    for index in 0 .. levelCount - 1 do
        let length = int (readU32 variableBytes (lengthTableOffset + index * 4))
        let expected = compressedLevelBytes (levelDimension width index) (levelDimension height index)
        if int64 length <> expected then valid <- false else
        levelLengths.[index] <- length
        payloadBytes <- payloadBytes + int64 length
    if not valid || int64 headerLength + payloadBytes <> fileLength then None else
    Some
        { Attribution =
            { SourcePath = sourcePath
              SourceRevision = sourceRevision
              Interpretation = interpretation.Value
              SourceSize = sourceSize
              SourceLastWriteUtcTicks = sourceTicks }
          Format = format.Value
          Width = width
          Height = height
          MipLevels = mipLevels
          LevelLengths = levelLengths
          HeaderLength = headerLength
          FileLength = fileLength
          Alpha = alpha.Value }

let tryReadCache (cacheDir: string) (key: ResidentKey) : PreparedTexture option =
    let cachePath = Path.Combine(cacheDir, cacheKeyFileName key)
    let readResult : Result<PreparedTexture option, exn> =
        try
            if not (File.Exists cachePath) then Ok None else
            use stream = new FileStream(cachePath, FileMode.Open, FileAccess.Read, FileShare.Read)
            match parseCacheHeader stream with
            | None -> Ok None
            | Some header ->
            let levels = Array.zeroCreate<EncodedLevel> header.LevelLengths.Length
            let mutable valid = true
            let mutable index = 0
            while valid && index < levels.Length do
                let length = header.LevelLengths.[index]
                let data = Array.zeroCreate<byte> length
                if not (readExact stream data) then valid <- false else
                levels.[index] <- { Width = levelDimension header.Width index; Height = levelDimension header.Height index; Data = data }
                index <- index + 1
            if not valid then Ok None else
            Ok (Some
                    { Key = key
                      Width = header.Width
                      Height = header.Height
                      MipLevels = header.MipLevels
                      Format = header.Format
                      Payload = CompressedLevels levels
                      Bytes = compressedChainBytes header.Width header.Height
                      Bypass = None
                      Alpha = header.Alpha })
        with error -> Error error
    match readResult with
    | Ok (Some prepared) -> Some prepared
    | Ok None ->
        if File.Exists cachePath then (try File.Delete cachePath with _ -> ())
        None
    | Error error ->
        reportCacheIo error
        None

let storeCache (cacheDir: string) (prepared: PreparedTexture) : unit =
    match prepared.Payload with
    | RawPixels _ -> ()
    | CompressedLevels levels ->
    try
        match interpretationCode prepared.Key.Interpretation with
        | None -> ()
        | Some interpretation ->
        let sourcePath = try Path.GetFullPath prepared.Key.Path with _ -> prepared.Key.Path
        let sourcePathBytes = Encoding.UTF8.GetBytes sourcePath
        let revisionBytes = Encoding.ASCII.GetBytes prepared.Key.Revision
        if sourcePathBytes.Length < 1 || sourcePathBytes.Length > cacheMaxSourcePathLength then
            invalidOp "texture cache: source path length is invalid"
        elif revisionBytes.Length <> cacheRevisionLength || not (isLowerHex64 prepared.Key.Revision) then
            invalidOp "texture cache: source revision must be 64 lowercase hex characters"
        else
        let sourceSize, sourceTicks =
            try
                let info = FileInfo sourcePath
                if info.Exists then info.Length, info.LastWriteTimeUtc.Ticks else 0L, 0L
            with _ -> 0L, 0L
        do Directory.CreateDirectory cacheDir |> ignore
        let finalPath = Path.Combine(cacheDir, cacheKeyFileName prepared.Key)
        let tempPath = finalPath + ".tmp-" + Guid.NewGuid().ToString("N")
        let headerLength = headerLengthOf sourcePathBytes.Length levels.Length
        let payloadLength = levels |> Array.sumBy (fun level -> level.Data.Length)
        let bytes = Array.zeroCreate<byte> (headerLength + payloadLength)
        let writeU32 (offset: int) (value: int) =
            BinaryPrimitives.WriteUInt32LittleEndian(Span<byte>(bytes, offset, 4), uint32 value)
        let writeI64 (offset: int) (value: int64) =
            BinaryPrimitives.WriteInt64LittleEndian(Span<byte>(bytes, offset, 8), value)
        do bytes.[0] <- 0x53uy
        do bytes.[1] <- 0x47uy
        do bytes.[2] <- 0x54uy
        do bytes.[3] <- 0x43uy
        do writeU32 4 (int cacheFormatVersion)
        do bytes.[8] <- formatCode prepared.Format
        do bytes.[9] <- interpretation
        do bytes.[10] <- alphaCode prepared.Alpha
        do writeU32 12 prepared.Width
        do writeU32 16 prepared.Height
        do writeU32 20 prepared.MipLevels
        do writeU32 24 levels.Length
        do writeI64 28 sourceSize
        do writeI64 36 sourceTicks
        do writeU32 44 sourcePathBytes.Length
        do System.Buffer.BlockCopy(sourcePathBytes, 0, bytes, cacheFixedHeaderLength, sourcePathBytes.Length)
        let revisionOffset = cacheFixedHeaderLength + sourcePathBytes.Length
        do System.Buffer.BlockCopy(revisionBytes, 0, bytes, revisionOffset, revisionBytes.Length)
        let tableOffset = revisionOffset + cacheRevisionLength
        for index in 0 .. levels.Length - 1 do
            do writeU32 (tableOffset + index * 4) levels.[index].Data.Length
        let mutable offset = headerLength
        for level in levels do
            do System.Buffer.BlockCopy(level.Data, 0, bytes, offset, level.Data.Length)
            offset <- offset + level.Data.Length
        try
            do File.WriteAllBytes(tempPath, bytes)
            do File.Move(tempPath, finalPath, true)
        with error ->
            (try File.Delete tempPath with _ -> ())
            reportCacheIo error
    with error ->
        reportCacheIo error

type private CacheProbe =
    | CacheValid of ParsedCacheHeader
    | CacheMalformed
    | CacheUnreadable of string
    | CacheMissing

type private SourceProbe =
    | SourceMissing
    | SourceUnreadable of string
    | SourcePresent of int64 * int64

let private probeCacheFile (path: string) : CacheProbe =
    try
        use stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)
        match parseCacheHeader stream with
        | Some header -> CacheValid header
        | None -> CacheMalformed
    with
    | :? FileNotFoundException -> CacheMissing
    | :? DirectoryNotFoundException -> CacheMissing
    | error -> CacheUnreadable error.Message

let private probeSourceFile (path: string) : SourceProbe =
    try
        let attributes = File.GetAttributes path
        if attributes.HasFlag FileAttributes.Directory then SourceUnreadable "source path is a directory" else
        let info = FileInfo path
        SourcePresent(info.Length, info.LastWriteTimeUtc.Ticks)
    with
    | :? FileNotFoundException -> SourceMissing
    | :? DirectoryNotFoundException -> SourceMissing
    | error -> SourceUnreadable error.Message

let pruneStaleCache (projectRoot: string) (cacheDir: string) : CleanupReport =
    let root =
        try Path.GetFullPath projectRoot
        with _ -> projectRoot
    let rootPrefix =
        if root.EndsWith(string Path.DirectorySeparatorChar, StringComparison.Ordinal) then root
        else root + string Path.DirectorySeparatorChar
    let comparison = if OperatingSystem.IsWindows() then StringComparison.OrdinalIgnoreCase else StringComparison.Ordinal
    let isUnderRoot (path: string) : bool = path.StartsWith(rootPrefix, comparison)
    let mutable removedEntries = 0
    let mutable removedBytes = 0L
    let report (message: string) : unit = Diagnostics.reportf "texture cache cleanup: %s" message
    let deleteFile (path: string) : unit =
        try
            let length = FileInfo(path).Length
            do File.Delete path
            removedEntries <- removedEntries + 1
            removedBytes <- removedBytes + length
        with error ->
            report (sprintf "failed to delete '%s': %s" path error.Message)
    if Directory.Exists cacheDir then
        let files =
            try Directory.GetFiles cacheDir
            with error ->
                report (sprintf "cannot scan '%s': %s" cacheDir error.Message)
                [||]
        let isTempFile (name: string) : bool = name.Contains(".texcache.tmp-", StringComparison.Ordinal)
        for file in files do
            let name = Path.GetFileName file
            if isTempFile name then
                try
                    let lastWrite = File.GetLastWriteTimeUtc file
                    if DateTime.UtcNow - lastWrite >= cacheTempMaxAge then deleteFile file
                with error ->
                    report (sprintf "cannot inspect temporary file '%s': %s" file error.Message)
            elif name.EndsWith(".texcache", StringComparison.Ordinal) then
                match probeCacheFile file with
                | CacheMissing -> ()
                | CacheMalformed -> deleteFile file
                | CacheUnreadable message -> report (sprintf "cannot read '%s': %s" file message)
                | CacheValid header ->
                    if isUnderRoot header.Attribution.SourcePath then
                        match probeSourceFile header.Attribution.SourcePath with
                        | SourceMissing -> deleteFile file
                        | SourceUnreadable message ->
                            report (sprintf "cannot verify source '%s': %s" header.Attribution.SourcePath message)
                        | SourcePresent (sourceSize, sourceTicks) ->
                            if sourceSize <> header.Attribution.SourceSize || sourceTicks <> header.Attribution.SourceLastWriteUtcTicks then
                                try
                                    let revision = revisionOfFile header.Attribution.SourcePath
                                    if not (String.Equals(revision, header.Attribution.SourceRevision, StringComparison.Ordinal)) then
                                        deleteFile file
                                with error ->
                                    report (sprintf "cannot verify source '%s': %s" header.Attribution.SourcePath error.Message)
    { RemovedEntries = removedEntries; RemovedBytes = removedBytes }
