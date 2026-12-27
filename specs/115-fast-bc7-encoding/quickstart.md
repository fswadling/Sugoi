# Quickstart: validating fast first-load texture preparation

**Feature**: `115-fast-bc7-encoding` | **Date**: 2026-12-27

## Prerequisites

- Repo root, Linux x64 desktop, .NET 10 SDK, `gcc` and `g++` (already required by
  `native/build.sh`).
- Reference desktop: 12-logical-core x86-64 machine with source files warm in the OS filesystem
  cache; use the same machine for baseline and post-change measurements.

## Reference benchmark set

Use these fixed paths for all before/after timing, PSNR/alpha and mip-chain checks:

| Path | Material role / interpretation | Purpose |
|------|--------------------------------|---------|
| `assets/environments/SchoolPool/textures/034_floor01_2.png` | Display (2048×2048) | Colour/display cold BC7 timing + PSNR |
| `assets/environments/SchoolPool/textures/028_DiffuseColor_Texture_14-DiffuseColor_Texture_14.png` | Display (2048×2048, alpha) | Alpha-cutout PSNR/mask/timing |
| `assets/environments/SchoolPool/textures/070_towel01_NRM.png` | Normal (2048×2048, `normalEligible = true`) | BC5 normal timing/fidelity |
| `assets/environments/PlayerApartment/textures/073_M_window_frames_BaseMap.png` | Display (2048×2048) | Second colour/display sample |
| `assets/skies/SummerCity.png` | Display (4096×2048) | Wide panorama performance/mip-chain edge case |
| `assets/environments/SchoolPool/SchoolPool.gltf` | Environment (`SchoolPool`) | Environment cold-load texture preparation wall time |

Also measure one bypass path (e.g. a portrait `Excluded` image or any ineligible normal map) and a
cache-hit second run, using the same procedure.

## Pre-change baseline capture (required before codec replacement)

Run this **before** removing `BCnEncoder.Net` (task T004). Record the results in
`specs/115-fast-bc7-encoding/baseline.md`:

- cold timings (median of repeated cold-cache runs) for the five reference textures, the
  `SchoolPool` environment, a bypass texture and a cache-hit run;
- decoded level-0 RGB PSNR and max alpha error for each reference texture (using the quality
  script below);
- the existing BC7 cutout and BC5 normal fidelity test results.

### Timing script

```bash
export FFS_TEXTURE_CACHE=/tmp/sugoi-bench-cache
rm -rf "$FFS_TEXTURE_CACHE" && mkdir -p "$FFS_TEXTURE_CACHE"
# Script lives in the repo root so the relative bin/Debug paths resolve.
cat > bench_texture_prep.fsx <<'EOF'
#I "bin/Debug/net10.0"
#r "bin/Debug/net10.0/Sugoi.dll"
open System
open System.Diagnostics
open TextureCompression
open AssetLoad
let envOnly = Environment.GetEnvironmentVariable "BENCH_ENV_ONLY" = "1"
let cases = [|
    ("assets/environments/SchoolPool/textures/034_floor01_2.png", Display)
    ("assets/environments/SchoolPool/textures/028_DiffuseColor_Texture_14-DiffuseColor_Texture_14.png", Display)
    ("assets/environments/SchoolPool/textures/070_towel01_NRM.png", TextureInterpretation.Normal)
    ("assets/environments/PlayerApartment/textures/073_M_window_frames_BaseMap.png", Display)
    ("assets/skies/SummerCity.png", Display)
|]
if not envOnly then
    for (path, interp) in cases do
        let sw = Stopwatch.StartNew()
        let prepared = Texture.prepare path interp
        sw.Stop()
        printfn "%s %A -> %A %dx%d %d mips in %d ms" path interp prepared.Format prepared.Width prepared.Height prepared.MipLevels sw.ElapsedMilliseconds
if envOnly then
    let sw = Stopwatch.StartNew()
    match decodeEnvironment "SchoolPool" "assets/environments/SchoolPool/SchoolPool.gltf" with
    | Decoded env -> printfn "SchoolPool env: %d textures, wall %d ms (prepare %.0f ms)" env.Textures.Count sw.ElapsedMilliseconds (float env.DecodeNs / float Stopwatch.Frequency * 1000.0)
    | LoadFailed (id, msg) -> printfn "SchoolPool failed: %s %s" id msg
EOF

# Cold individual reference textures (fresh cache each run):
rm -rf "$FFS_TEXTURE_CACHE" && mkdir -p "$FFS_TEXTURE_CACHE"
LD_LIBRARY_PATH=bin/Debug/net10.0 dotnet fsi bench_texture_prep.fsx

# Cold SchoolPool environment (fresh cache run):
rm -rf "$FFS_TEXTURE_CACHE" && mkdir -p "$FFS_TEXTURE_CACHE"
BENCH_ENV_ONLY=1 LD_LIBRARY_PATH=bin/Debug/net10.0 dotnet fsi bench_texture_prep.fsx
```

Clear `FFS_TEXTURE_CACHE` between cold runs and use a separate fresh cache for the environment run
so its textures are not warmed by the individual texture loop. For the cache-hit measurement, run
the individual-texture command again without clearing the cache and confirm no re-encode time is
spent.

### Quality script

```bash
cat > check_texture_quality.fsx <<'EOF'
#I "bin/Debug/net10.0"
#r "bin/Debug/net10.0/Sugoi.dll"
open System
open TextureCompression
let quality (path: string, interp: TextureInterpretation) =
    let img = Texture.decode path
    let prepared = Texture.prepare path interp
    match prepared.Payload with
    | CompressedLevels levels ->
        let dec = decodeLevel prepared.Format levels.[0]
        let mutable se = 0.0
        let mutable maxA = 0
        let n = img.Pixels.Length / 4
        for i in 0 .. n - 1 do
            let o = i * 4
            for c in 0 .. 2 do
                let d = float (int dec.[o + c] - int img.Pixels.[o + c])
                se <- se + d * d
            maxA <- max maxA (abs (int dec.[o + 3] - int img.Pixels.[o + 3]))
        let mse = se / float (3 * n)
        let psnr = 10.0 * Math.Log10(255.0 * 255.0 / max mse 1e-12)
        printfn "%s %A -> %A PSNR %.2f dB maxAlphaErr %d" path interp prepared.Format psnr maxA
    | RawPixels _ -> printfn "%s %A -> raw/bypass" path interp
let cases = [|
    ("assets/environments/SchoolPool/textures/034_floor01_2.png", Display)
    ("assets/environments/SchoolPool/textures/028_DiffuseColor_Texture_14-DiffuseColor_Texture_14.png", Display)
    ("assets/environments/SchoolPool/textures/070_towel01_NRM.png", TextureInterpretation.Normal)
    ("assets/environments/PlayerApartment/textures/073_M_window_frames_BaseMap.png", Display)
    ("assets/skies/SummerCity.png", Display)
|]
for c in cases do quality c
EOF
LD_LIBRARY_PATH=bin/Debug/net10.0 dotnet fsi check_texture_quality.fsx
```

## Build

```bash
# Builds libcimgui.so and the new libtexcodec.so from vendored sources.
./native/build.sh
ls -l native/libtexcodec.so

# Builds the app (and copies libtexcodec.so to the output directory via the MSBuild target).
dotnet build
```

## Headless checks (required)

```bash
dotnet test test/Sugoi.Tests.fsproj \
  --filter "FullyQualifiedName~TextureCompression|FullyQualifiedName~TextureFidelity|FullyQualifiedName~TextureCacheCleanup|FullyQualifiedName~TextureResidency|FullyQualifiedName~PanoramicSkydome"
```

Expected: all tests pass, including:

- existing BC7 cutout (`≤1%` visible-pixel change) and BC5 normal (`≥95%` within five degrees)
  fidelity checks, now running through the vendored encoder and decoder;
- encode/decode/mip breadth and byte-math edge cases (1×1, 3×7, 1025×513);
- new NPOT decode test: decoded output for edge levels has exact `width*height*4` bytes and BC5
  decode fills R/G with B=0, A=255;
- new opaque/constant-alpha test: opaque texels remain opaque and decoded channel error ≤1 LSB;
- new determinism test: identical source produces byte-identical payloads when encoded with
  1 thread versus all available threads and across repeated concurrent preparations;
- new concurrency-budget test: concurrent preparations report peak active encode jobs
  (`sugoi_codec_peak_active_workers`) never above `sugoi_codec_worker_count`;
- new cache-version test: an entry written under the old `CodecVersion` is not served and is
  regenerated under the new key; corrupt/truncated/temp cleanup tests still pass;
- new native error-path test: invalid dimensions/threads return non-zero status.

For comparison, the `BCnEncoder.Net` package must no longer appear in `Sugoi.fsproj` or the build
output.

## Manual performance and quality validation (SC-001, SC-002, SC-005)

Run the timing and quality scripts above with a fresh cache after the change, then compare against
`baseline.md`:

- A previously uncached 2048×2048 display texture (SDL decode + SHA-256 source hash + mip chain +
  BC7 encode + cache write) completes in **≤2 seconds** on the reference desktop and is **≥10×**
  faster than the pre-change baseline.
- The same cold preparation target is verified for the reference texture set, including the
  4096×2048 `SummerCity.png` panorama and its full mip chain, and for the `SchoolPool` environment
  (wall time ≥90% lower).
- BC5 normal-map preparation, the bypass path and cache-hit runs do not regress beyond 5% of the
  baseline measurement (BC5 encoding itself should be far faster; the mip chain/decode may dominate).
- A second run with the same cache directory is a cache hit and does not re-encode.
- Per reference texture, decoded RGB PSNR is no more than 0.5 dB below the baseline, max alpha error
  is at most 1 LSB, and the existing cutout/normal thresholds pass.

## Cache-upgrade validation

1. Before upgrading (or from a copy of a pre-change cache directory), note an existing
   `*.texcache` file for a source texture.
2. Run the new build with `FFS_TEXTURE_CACHE` pointing at that cache directory and load/prepare the
   same source.
3. Expected: the old filename is not served; a new key filename is written; the prepared bytes are
   identical across repeated runs; the cache cleanup rules (source missing/changed, corrupt/truncated,
   temp files) behave as before.

## Visual/fidelity spot check (SC-002)

Use the normal editor/game asset views on a cutout-heavy actor, a colour prop and a normal-mapped
surface: compare far/near views against the pre-change outputs. Automated thresholds are covered by
the `TextureFidelityTests` above; manual review confirms no visible colour, silhouette or lighting
regression.
