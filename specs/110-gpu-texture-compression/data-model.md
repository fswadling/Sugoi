# Data Model: BC7 and BC5 GPU texture compression

**Feature**: `110-gpu-texture-compression` | **Date**: 2026-12-26

All types below are internal to the single executable. New enums/records live in
`core/TextureCompression.fs` unless marked otherwise. Structs are used for values copied on hot
paths; cold-path metadata uses ordinary records.

## Enumerations

### `MaterialRole`

The material slot a source image is used in (for selection and reporting).

```fsharp
type MaterialRole =
    | Albedo
    | Emissive
    | MetallicRoughness
    | Normal
    | Portrait
```

### `TextureInterpretation`

The sharing/compatibility class derived from the role. Two uses are compatible iff they have the
same **source path**, **content revision** and **interpretation** (which determines colour space
and format family).

```fsharp
type TextureInterpretation =
    | Display   // sRGB display colour: Albedo, Emissive
    | Numeric   // linear material values: MetallicRoughness
    | Normal    // linear two-component tangent-space normal
    | Excluded  // out of scope (Portrait): always uncompressed linear RGBA8
```

Mapping: `Albedo -> Display`, `Emissive -> Display`, `MetallicRoughness -> Numeric`,
`Normal -> Normal`, `Portrait -> Excluded`.

Role vocabulary mapping to the specification terms: `Albedo` covers both spec "colour"
and "colour-with-alpha" (alpha presence is not a separate role; BC7 preserves the alpha
channel and the opacity threshold); `Emissive` is "emissive"; `MetallicRoughness` is the
"packed metallic/roughness" numeric role; `Normal` is the tangent-space normal role; and
`Portrait` is the out-of-scope UI/dialogue portrait role.

### `TextureFormat`

Selected resident representation. Owned by `core/TextureCompression.fs`; `render/Texture.fs` maps
it to `SDL.GPUTextureFormat` (see `contracts/material-uniform.md`).

```fsharp
type TextureFormat =
    | Bc7Srgb      // SDL BC7RGBAUnormSRGB  (Display, compressed)
    | Bc7Linear    // SDL BC7RGBAUnorm      (Numeric, compressed)
    | Bc5Linear    // SDL BC5RGUnorm        (Normal, compressed)
    | Rgba8Srgb    // SDL R8G8B8A8UnormSRGB (Display exception, uncompressed)
    | Rgba8Linear  // SDL R8G8B8A8Unorm     (Numeric/Normal/Excluded, uncompressed)
```

`displayName`: `BC7_SRGB`, `BC7_LINEAR`, `BC5_LINEAR`, `RGBA8_SRGB`, `RGBA8_LINEAR`.

### `BypassReason`

Why a texture is not compressed. `None` means compressed. Codes in the report: `extra-channels`,
`no-saving`, `out-of-scope`.

```fsharp
type BypassReason =
    | ExtraChannels   // Normal could not be recovered from 2 components / signed depth / extra alpha
    | NoMemorySaving  // compressed chain bytes >= uncompressed chain bytes
    | OutOfScope      // Portrait / excluded use
```

## Prepared texture (CPU, produced off the render thread)

### Preparation split

`core/TextureCompression.fs` owns only pixel-level, device-free primitives: byte math, mip
downsample, clamp-to-edge padding, selection/eligibility, BCnEncoder encode/decode, source
revision hashing and the content-addressed cache. Its preparation entry point accepts already
decoded level-0 RGBA pixels.

`render/Texture.fs` owns the path-level `prepare` / `prepareWith` orchestration because SDL_image
decoding lives there: stream/hash the source file → cache lookup → on a miss call
`Texture.decode` → call the core pixel-level primitive → store the compressed cache entry. This
keeps `core/` free of SDL decode and avoids a duplicate preparation implementation.

```fsharp
[<Struct>]
type ResidentKey =
    { Path : string                 // source path as resolved by the loader
      Revision : string             // lowercase hex SHA-256 of the source file stream
      Interpretation : TextureInterpretation }

type EncodedLevel =
    { Width : int                   // logical level width in texels
      Height : int                  // logical level height in texels
      Data : byte array }           // block bytes: ceil(W/4)*ceil(H/4)*16 for compressed

type TexturePayload =
    | CompressedLevels of EncodedLevel array   // all mip levels, level 0..n-1
    | RawPixels of byte array                  // level 0 compacted RGBA8; GPU generates mips

type PreparedTexture =
    { Key : ResidentKey
      Width : int
      Height : int
      MipLevels : int
      Format : TextureFormat
      Payload : TexturePayload
      Bytes : int64                 // exact GPU byte cost of the whole chosen representation
      Bypass : BypassReason option }
```

Invariants:
- `Bytes` = sum over levels of the exact chosen format size:
  - compressed: `ceil(lw/4) * ceil(lh/4) * 16`;
  - uncompressed: `lw * lh * 4`.
- `MipLevels = floor(log2(max(Width, Height))) + 1`; level dims `max(1, Width >> l)` and
  `max(1, Height >> l)`.
- `Payload` is `CompressedLevels` with exactly `MipLevels` levels iff `Format` is a `Bc*`; else
  `RawPixels` of `Width*Height*4` bytes.
- `Bypass.IsSome` iff `Format` is `Rgba8*`.

`TextureUse` (worker payload dictionary key) = `{ Path : string; Interpretation : TextureInterpretation }`
(path + interpretation; the revision is carried by the prepared value).

## Normal eligibility

For interpretation `Normal`, before selecting `Bc5Linear`, scan level-0 RGBA pixels:

1. Alpha all `255` (else `ExtraChannels`).
2. All `Z = 2*(B/255) - 1 >= 0` (no signed depth; else `ExtraChannels`).
3. `X = 2*(R/255) - 1`, `Y = 2*(G/255) - 1`,
   `Zrec = sqrt(max(0, 1 - X*X - Y*Y))`; count texels where angle between `normalize(X,Y,Z)` and
   `normalize(X,Y,Zrec)` exceeds 5°. If more than 2% of texels exceed it, `ExtraChannels`.
   (Zero-length original vectors count as agreement only if both vectors are zero; otherwise
   mismatch.)

## Format selection rules

Function `selectFormat (interpretation: TextureInterpretation) (width: int) (height: int)
(pixelsOf: unit -> byte array) : TextureFormat * BypassReason option`:

| Interpretation | Candidate compressed | Uncompressed format | Compiled? |
|---|---|---|---|
| Display | `Bc7Srgb` | `Rgba8Srgb` | if chain savings > 0 |
| Numeric | `Bc7Linear` | `Rgba8Linear` | if chain savings > 0 |
| Normal | `Bc5Linear` if eligible else uncompressed | `Rgba8Linear` | only if eligible and savings > 0 |
| Excluded | never | `Rgba8Linear` | never (`OutOfScope`) |

- `extra-channels` takes precedence over `no-saving` for ineligible normals.
- Savings: `compressedChainBytes < uncompressedChainBytes`; equality is `no-saving`.
- The pixels are scanned lazily: `Excluded` never decodes for selection; savings-only checks can
  be decided from dimensions before decode when compression is clearly smaller, but the normal
  eligibility check requires pixels.

## Resident texture cache entry (`world/Assets.fs`)

```fsharp
type TextureMeta =
    { Width : int
      Height : int
      MipLevels : int
      Format : TextureFormat
      Revision : string
      Bytes : int64
      Bypass : BypassReason option
      mutable Roles : MaterialRole list }   // canonical sorted, accumulated compatible uses

type TextureEntry =
    { Texture : Texture.Texture
      Meta : TextureMeta
      mutable Refs : int }

type Loader =
    { Device : Gpu.Device
      White : Texture.Texture
      DefaultMaterial : Texture.Material
      Textures : Dictionary<ResidentKey, TextureEntry> }
```

- `Refs` counts material-slot acquisitions (each successful `acquireTexture` +1; each corresponding
  release −1). A free entry is removed and its `Texture` released at `Refs = 0`; the returned
  freed bytes equal `Meta.Bytes`.
- Compatible acquisitions with the same `ResidentKey` (e.g. Albedo and Emissive on one path) share
  one entry and merge the `Roles` set.
- `ResidentKey` includes the revision, so a modified source yields a different entry; old entries
  remain valid for other users until released.
- `Texture.Texture` (existing struct in `render/Texture.fs`) gains `Format : TextureFormat`; its
  `Bytes` equals `Meta.Bytes`.

## `Texture.Material` and shader contract

`Texture.Material` gains:

```fsharp
NormalTwoComponent : bool   // true iff the normal map's resident Format = Bc5Linear
```

`StaticMesh.drawInstanced` writes `uFlags.y` as `0.0` (no normal), `1.0` (full RGB normal) or
`2.0` (BC5 two-component; reconstruct Z). `static.frag` interprets `uFlags.y > 1.5` as
reconstruct-Z and `> 0.5` as has-normal. See `contracts/material-uniform.md`.

## Asset loader payload (`world/AssetLoad.fs`)

`DecodedEnvironment` replaces `Images : Dictionary<TextureKey, Texture.DecodedImage>` with:

```fsharp
Textures : Dictionary<TextureUse, PreparedTexture>
```

`decodeEnvironment` collects every `(path, interpretation)` referenced by the parsed glTF
materials (Albedo/Emissive → Display, MetallicRoughness → Numeric, Normal → Normal), prepares
each once via `Texture.prepare`, and returns them. `AssetLoad.decodeEnvironment` timing fields
(`ParseNs`, `DecodeNs`, `QueueNs`) remain; encode and cache time is included in the prepare step
and may be reported by existing opt-in timing without changing field names.

`EnvironmentLoaded.TextureKeys` in `world/EnvironmentAsset.fs` changes from `string array` to
`ResidentKey array`, holding one key per acquisition (duplicates allowed, matching refcounts).

## Report (`core/TextureReport.fs`, `world/Assets.fs`)

```fsharp
type Row =
    { Path : string
      Roles : MaterialRole list      // canonical order: Albedo, Emissive, MetallicRoughness, Normal, Portrait
      Width : int
      Height : int
      MipLevels : int
      Format : TextureFormat
      Revision : string
      Bytes : int64
      Bypass : BypassReason option }
```

Derivation:
- One row per `Loader.Textures` entry (distinct resident representation), sorted by
  `(Path, Roles, Format)` ordinal for determinism.
- Roles are the accumulated roles of all acquisitions sharing the entry.
- Rows sum to the texture portion of `ResidentBytes`.
- Manager caches `ReportRows : Row list option`, `ReportLines : string array option` and
  `ReportDirty : bool`; acquire/release/scan set `ReportDirty = true`; a read rebuilds once when
  dirty. The TSV file (when `FFS_TEXTURE_REPORT` is set) is flushed at the end of `Assets.scan`
  and again from `Assets.pump` whenever `ReportDirty` is set, so eager actor/prop textures are
  available before gameplay and later environment loads update the file once per change.

## Capability probe (`render/Gpu.fs`)

```fsharp
[<Struct>]
type TextureCapability =
    { DeviceName : string
      SupportsBc7 : bool
      SupportsBc5 : bool }
```

- `SupportsBc7` = `SDL.GPUTextureSupportsFormat(device, BC7RGBAUnorm, TextureType2D, Sampler)`
  and the same for `BC7RGBAUnormSRGB`.
- `SupportsBc5` = `SDL.GPUTextureSupportsFormat(device, BC5RGUnorm, TextureType2D, Sampler)`.
- `DeviceName` = `SDL.GetStringProperty(SDL.GetGPUDeviceProperties device, "SDL.gpu.device.name",
  "unknown device")`.
- Pure `capabilityFailure : TextureCapability -> string option` returns `None` iff both flags are
  true; otherwise a message naming the device, both requirements (BC7 and BC5) and every missing
  format (see `contracts/capability-check.md`).
- `FFS_SIMULATE_GPU_CAPS` (validation only) overrides the two booleans: `both`, `bc7`, `bc5`,
  `none`.

## Lifecycle and state transitions

1. **Scan (eager actors/props)**: parse → `Texture.prepare` per use (hash → cache hit or
   decode/select/encode/store) → `acquireTexture` (create GPU texture + upload) → entry refs.
   Portraits: `Excluded` → uncompressed raw, still acquired/reported.
2. **Environment request**: worker parses model, collects uses, prepares each `(path,
   interpretation)` (cache hit or encode), posts `DecodedEnvironment`.
3. **Render cursor**: `acquireTexture` per material slot; create/wire textures on first key; refs
   allow sharing across assets; cursor records keys for rollback.
4. **Settle**: existing `ResidentBytes += submesh bytes + newly resident texture bytes`; existing
   LRU eviction (protected pins) calls `releaseEnvironment`, releasing mesh + keys; shared
   textures survive until final release.
5. **Release / cancel / failure**: decrement refs; at zero free GPU texture and subtract its exact
   bytes; rollback paths release every acquired key so no partial charge remains. Prepared
   payloads for dropped decodes are simply dropped (no GPU charge).
6. **Edit/reload**: new source revision → new key; cache miss/encode; old resident entry remains
   until its asset releases.
