module TextureCacheCleanupTests

open System
open System.Diagnostics
open System.IO
open Xunit
open TextureCompression
open TestSupport

// ── helpers ──

let private pixels () : byte array =
    Array.init (4 * 4 * 4) (fun i ->
        match i % 4 with
        | 0 -> 128uy
        | 1 -> 128uy
        | 2 -> 255uy
        | _ -> 255uy)

let private writeSource (path: string) (data: byte array) : unit =
    Directory.CreateDirectory(Path.GetDirectoryName path) |> ignore
    File.WriteAllBytes(path, data)

let private preparedFor (path: string) (interpretation: TextureInterpretation) : PreparedTexture =
    let revision = revisionOfFile path
    let key : ResidentKey = { Path = path; Revision = revision; Interpretation = interpretation }
    preparePixels key 4 4 (pixels ())

let private cacheFileOf (cacheDir: string) (prepared: PreparedTexture) : string =
    Path.Combine(cacheDir, cacheKeyFileName prepared.Key)

let private store (cacheDir: string) (prepared: PreparedTexture) : string =
    do storeCache cacheDir prepared
    let cacheFile = cacheFileOf cacheDir prepared
    Assert.True(File.Exists cacheFile)
    cacheFile

let private modeFor (path: string) (mode: UnixFileMode) : unit =
    if not (OperatingSystem.IsWindows()) then File.SetUnixFileMode(path, mode)

// ── cache v2 attribution and US1 stale decisions ──

[<Fact>]
let ``v2 cache round-trips attribution and rejects malformed entries`` () =
    withTempDir (fun dir ->
        let root = Path.Combine(dir, "assets")
        let cacheDir = Path.Combine(dir, "cache")
        let source = Path.Combine(root, "textures", "a.png")
        writeSource source [| 1uy; 2uy; 3uy; 4uy |]
        let prepared = preparedFor source Display
        let cacheFile = store cacheDir prepared
        match tryReadCache cacheDir prepared.Key with
        | Some loaded ->
            Assert.Equal(prepared.Format, loaded.Format)
            Assert.Equal(prepared.Bytes, loaded.Bytes)
            Assert.Equal(prepared.MipLevels, loaded.MipLevels)
        | None -> failwith "v2 cache entry should read back"
        let report = pruneStaleCache root cacheDir
        Assert.Equal(0, report.RemovedEntries)
        Assert.True(File.Exists cacheFile)
        do File.Delete source
        let stale = pruneStaleCache root cacheDir
        Assert.Equal(1, stale.RemovedEntries)
        Assert.False(File.Exists cacheFile))

[<Fact>]
let ``cleanup removes missing source entries and reports their bytes`` () =
    withTempDir (fun dir ->
        let root = Path.Combine(dir, "assets")
        let cacheDir = Path.Combine(dir, "cache")
        let source = Path.Combine(root, "textures", "missing.png")
        writeSource source [| 1uy; 2uy; 3uy; 4uy |]
        let prepared = preparedFor source Display
        let cacheFile = store cacheDir prepared
        let expectedBytes = FileInfo(cacheFile).Length
        do File.Delete source
        let report = pruneStaleCache root cacheDir
        Assert.Equal(1, report.RemovedEntries)
        Assert.Equal(expectedBytes, report.RemovedBytes)
        Assert.False(File.Exists cacheFile))

[<Fact>]
let ``cleanup retains current and timestamp-touched entries`` () =
    withTempDir (fun dir ->
        let root = Path.Combine(dir, "assets")
        let cacheDir = Path.Combine(dir, "cache")
        let current = Path.Combine(root, "textures", "current.png")
        let touched = Path.Combine(root, "textures", "touched.png")
        writeSource current [| 1uy; 2uy; 3uy; 4uy |]
        writeSource touched [| 5uy; 6uy; 7uy; 8uy |]
        let currentPrepared = preparedFor current Display
        let touchedPrepared = preparedFor touched Display
        let currentFile = store cacheDir currentPrepared
        let touchedFile = store cacheDir touchedPrepared
        do File.SetLastWriteTimeUtc(touched, DateTime.UtcNow.AddMinutes(5.0))
        let report = pruneStaleCache root cacheDir
        Assert.Equal(0, report.RemovedEntries)
        Assert.Equal(0L, report.RemovedBytes)
        Assert.True(File.Exists currentFile)
        Assert.True(File.Exists touchedFile)
        Assert.True((tryReadCache cacheDir currentPrepared.Key).IsSome)
        Assert.True((tryReadCache cacheDir touchedPrepared.Key).IsSome))

[<Fact>]
let ``cleanup removes superseded revisions for every interpretation and keeps current ones`` () =
    withTempDir (fun dir ->
        let root = Path.Combine(dir, "assets")
        let cacheDir = Path.Combine(dir, "cache")
        let source = Path.Combine(root, "textures", "shared.png")
        writeSource source [| 1uy; 2uy; 3uy; 4uy |]
        let display = preparedFor source Display
        let normal = preparedFor source Normal
        let displayFile = store cacheDir display
        let normalFile = store cacheDir normal
        let current = pruneStaleCache root cacheDir
        Assert.Equal(0, current.RemovedEntries)
        Assert.True(File.Exists displayFile)
        Assert.True(File.Exists normalFile)
        writeSource source [| 9uy; 8uy; 7uy; 6uy |]
        do File.SetLastWriteTimeUtc(source, DateTime.UtcNow.AddMinutes(5.0))
        let stale = pruneStaleCache root cacheDir
        Assert.Equal(2, stale.RemovedEntries)
        Assert.False(File.Exists displayFile)
        Assert.False(File.Exists normalFile))

[<Fact>]
let ``cleanup preserves outside-root entries and unreadable sources`` () =
    withTempDir (fun dir ->
        let root = Path.Combine(dir, "assets")
        let cacheDir = Path.Combine(dir, "cache")
        let outside = Path.Combine(dir, "outside.png")
        writeSource outside [| 1uy; 2uy; 3uy; 4uy |]
        let outsidePrepared = preparedFor outside Display
        let outsideFile = store cacheDir outsidePrepared
        do File.Delete outside
        let outsideReport = pruneStaleCache root cacheDir
        Assert.Equal(0, outsideReport.RemovedEntries)
        Assert.True(File.Exists outsideFile)
        let blocked = Path.Combine(root, "textures", "blocked.png")
        writeSource blocked [| 5uy; 6uy; 7uy; 8uy |]
        let blockedPrepared = preparedFor blocked Display
        let blockedFile = store cacheDir blockedPrepared
        do File.SetLastWriteTimeUtc(blocked, DateTime.UtcNow.AddMinutes(5.0))
        try
            modeFor blocked UnixFileMode.None
            let report = pruneStaleCache root cacheDir
            Assert.Equal(0, report.RemovedEntries)
            Assert.True(File.Exists blockedFile)
        finally
            try
                modeFor blocked (UnixFileMode.UserRead ||| UnixFileMode.UserWrite)
            with _ -> ())

[<Fact>]
let ``cleanup removes v1 malformed and truncated entries`` () =
    withTempDir (fun dir ->
        let root = Path.Combine(dir, "assets")
        let cacheDir = Path.Combine(dir, "cache")
        Directory.CreateDirectory(root) |> ignore
        Directory.CreateDirectory(cacheDir) |> ignore
        let legacy = Array.zeroCreate<byte> 28
        legacy.[0] <- 0x53uy
        legacy.[1] <- 0x47uy
        legacy.[2] <- 0x54uy
        legacy.[3] <- 0x43uy
        legacy.[4] <- 1uy
        let legacyPath = Path.Combine(cacheDir, "legacy.texcache")
        let corruptPath = Path.Combine(cacheDir, "corrupt.texcache")
        do File.WriteAllBytes(legacyPath, legacy)
        do File.WriteAllBytes(corruptPath, [| 1uy; 2uy; 3uy; 4uy |])
        let source = Path.Combine(root, "textures", "truncated.png")
        writeSource source [| 1uy; 2uy; 3uy; 4uy |]
        let prepared = preparedFor source Display
        let truncatedPath = store cacheDir prepared
        let valid = File.ReadAllBytes truncatedPath
        do File.WriteAllBytes(truncatedPath, valid.[0 .. valid.Length / 2])
        let expectedBytes = FileInfo(legacyPath).Length + FileInfo(corruptPath).Length + FileInfo(truncatedPath).Length
        let report = pruneStaleCache root cacheDir
        Assert.Equal(3, report.RemovedEntries)
        Assert.Equal(expectedBytes, report.RemovedBytes)
        Assert.False(File.Exists legacyPath)
        Assert.False(File.Exists corruptPath)
        Assert.False(File.Exists truncatedPath))

// ── US2 safety, temp files, no-cap and performance ──

[<Fact>]
let ``cleanup handles missing cache directory and is idempotent`` () =
    withTempDir (fun dir ->
        let root = Path.Combine(dir, "assets")
        Directory.CreateDirectory(root) |> ignore
        let missing = pruneStaleCache root (Path.Combine(dir, "missing-cache"))
        Assert.Equal(0, missing.RemovedEntries)
        Assert.Equal(0L, missing.RemovedBytes)
        let cacheDir = Path.Combine(dir, "cache")
        Directory.CreateDirectory(cacheDir) |> ignore
        let source = Path.Combine(root, "textures", "stable.png")
        writeSource source [| 1uy; 2uy; 3uy; 4uy |]
        let prepared = preparedFor source Display
        let cacheFile = store cacheDir prepared
        let before = File.ReadAllBytes source
        let first = pruneStaleCache root cacheDir
        let second = pruneStaleCache root cacheDir
        Assert.Equal(0, first.RemovedEntries)
        Assert.Equal(0, second.RemovedEntries)
        Assert.Equal(0L, first.RemovedBytes)
        Assert.Equal(0L, second.RemovedBytes)
        Assert.True(File.Exists cacheFile)
        Assert.Equal<byte[]>(before, File.ReadAllBytes source))

[<Fact>]
let ``cleanup preserves young temp files and removes abandoned ones`` () =
    withTempDir (fun dir ->
        let root = Path.Combine(dir, "assets")
        let cacheDir = Path.Combine(dir, "cache")
        Directory.CreateDirectory(root) |> ignore
        Directory.CreateDirectory(cacheDir) |> ignore
        let young = Path.Combine(cacheDir, "young.texcache.tmp-active")
        let old = Path.Combine(cacheDir, "old.texcache.tmp-abandoned")
        do File.WriteAllBytes(young, [| 1uy; 2uy |])
        do File.WriteAllBytes(old, [| 3uy; 4uy; 5uy |])
        do File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddHours(-2.0))
        let report = pruneStaleCache root cacheDir
        Assert.Equal(1, report.RemovedEntries)
        Assert.Equal(3L, report.RemovedBytes)
        Assert.True(File.Exists young)
        Assert.False(File.Exists old))

[<Fact>]
let ``cleanup retains a large valid cache and meets the metadata performance bound`` () =
    withTempDir (fun dir ->
        let root = Path.Combine(dir, "assets")
        let cacheDir = Path.Combine(dir, "cache")
        let source = Path.Combine(root, "textures", "many.png")
        writeSource source [| 1uy; 2uy; 3uy; 4uy |]
        let prepared = preparedFor source Display
        let template = store cacheDir prepared
        let templateBytes = File.ReadAllBytes template
        do File.Delete template
        for index in 0 .. 999 do
            File.WriteAllBytes(Path.Combine(cacheDir, sprintf "entry-%04d.texcache" index), templateBytes)
        let watch = Stopwatch.StartNew()
        let report = pruneStaleCache root cacheDir
        watch.Stop()
        Assert.Equal(0, report.RemovedEntries)
        Assert.Equal(0L, report.RemovedBytes)
        Assert.True(watch.Elapsed.TotalSeconds < 5.0, sprintf "cleanup took %.3fs" watch.Elapsed.TotalSeconds)
        Assert.True(File.Exists(Path.Combine(cacheDir, "entry-0000.texcache")))
        Assert.True(File.Exists(Path.Combine(cacheDir, "entry-0999.texcache"))))

[<Fact>]
let ``SharedState loadAssets runs cache cleanup before Assets.scan`` () =
    withTempDir (fun dir ->
        let root = Path.Combine(dir, "assets")
        let cacheDir = Path.Combine(dir, "cache")
        let source = Path.Combine(root, "textures", "startup-missing.png")
        writeSource source [| 1uy; 2uy; 3uy; 4uy |]
        let prepared = preparedFor source Display
        let cacheFile = store cacheDir prepared
        do File.Delete source
        let manager = SharedState.loadAssets 0n Audio.unavailable root cacheDir
        Assert.Equal(0, manager.Actors.Count)
        Assert.False(File.Exists cacheFile))

[<Fact>]
let ``cleanup removes v2 headers and invalid alpha codes but keeps v3 entries`` () =
    withTempDir (fun dir ->
        let root = Path.Combine(dir, "assets")
        let cacheDir = Path.Combine(dir, "cache")
        let source = Path.Combine(root, "textures", "alpha.png")
        writeSource source [| 1uy; 2uy; 3uy; 4uy |]
        let prepared = preparedFor source Display
        let cacheFile = store cacheDir prepared
        let valid = File.ReadAllBytes cacheFile
        // Version 2 (previous header) is malformed stale under v3.
        let v2 = Array.copy valid
        v2.[4] <- 2uy
        v2.[5] <- 0uy; v2.[6] <- 0uy; v2.[7] <- 0uy
        do File.WriteAllBytes(cacheFile, v2)
        Assert.True((tryReadCache cacheDir prepared.Key).IsNone)
        do File.WriteAllBytes(cacheFile, v2)
        let v2Report = pruneStaleCache root cacheDir
        Assert.Equal(1, v2Report.RemovedEntries)
        Assert.False(File.Exists cacheFile)
        // Invalid alpha code in version 3 is malformed stale.
        let badAlpha = Array.copy valid
        badAlpha.[10] <- 9uy
        do File.WriteAllBytes(cacheFile, badAlpha)
        let badAlphaReport = pruneStaleCache root cacheDir
        Assert.Equal(1, badAlphaReport.RemovedEntries)
        Assert.False(File.Exists cacheFile)
        // A valid v3 entry survives cleanup.
        do storeCache cacheDir prepared
        let validReport = pruneStaleCache root cacheDir
        Assert.Equal(0, validReport.RemovedEntries)
        Assert.True(File.Exists cacheFile))
