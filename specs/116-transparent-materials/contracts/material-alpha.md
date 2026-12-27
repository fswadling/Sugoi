# Contract: Material alpha classification and texture alpha cache

**Feature**: `116-transparent-materials` | **Date**: 2026-12-27 | **FRs**: FR-001, FR-004, FR-005, FR-006, FR-011
**Supersedes**: cache header/version fields in
`specs/111-texture-cache-cleanup/contracts/texture-cache.md` and
`specs/110-gpu-texture-compression/contracts/texture-cache.md`

## 1. glTF parsing (`core/Gltf.fs`)

```fsharp
type AlphaMode =
    | Opaque
    | Mask
    | Blend
```

For each object in the glTF `materials` array:

| JSON field | Rule |
|---|---|
| `alphaMode` | missing → `Opaque`; `"OPAQUE"` → `Opaque`; `"MASK"` → `Mask`; `"BLEND"` → `Blend`; any other string → raise `gltf: <path>: material <index> ('<name>') has unsupported alphaMode '<value>'` |
| `alphaCutoff` | missing → `0.5f`; present → JSON single |
| `pbrMetallicRoughness.baseColorFactor[3]` | unchanged; carried as `BaseColor.W` |

`Material` gains `AlphaMode : AlphaMode` and `AlphaCutoff : float32`. `doubleSided` is
not parsed (the static pipeline is already double-sided). Texture references, factors and
all existing fields are unchanged.

Error handling: the parser failure is caught by the existing environment decode worker
(`world/AssetLoad.fs`) and reported as `LoadFailed(assetId, reason)`; no fallback mode is
substituted.

## 2. Alpha summary (`core/TextureCompression.fs`)

```fsharp
type AlphaClass =
    | AlphaOpaque    // every texel alpha == 255
    | AlphaBinary    // every texel alpha is 0 or 255, and at least one is 0
    | AlphaPartial   // at least one texel alpha is in 1..254

val analyzeAlpha : width:int -> height:int -> pixels:byte array -> AlphaClass
```

- `pixels` is compacted RGBA8 (`width * height * 4`); a length mismatch raises
  `invalidArg` (same validation style as `preparePixels`).
- The scan only reads alpha bytes (`pixels.[4*i + 3]`), is deterministic, and allocates
  nothing.
- Precedence: any `1..254` → `AlphaPartial`; else any `0` → `AlphaBinary`; else
  `AlphaOpaque`.
- `PreparedTexture` gains `Alpha : AlphaClass`; `preparePixels` fills it from
  `analyzeAlpha` for both compressed and uncompressed payloads.

## 3. Derived texture cache header v3

Version and byte 10 change; every other field, the key material (`path`, `revision`,
`interpretation`, `CodecVersion`) and file naming stay as v2.

```text
offset   size   field
0        4      magic "SGTC" (0x53 0x47 0x54 0x43)
4        4      formatVersion = 3 (u32)              // was 2
8        1      formatCode (1 Bc7Srgb, 2 Bc7Linear, 3 Bc5Linear)
9        1      interpretationCode (0 Display, 1 Numeric, 2 Normal)
10       1      alphaCode (0 AlphaOpaque, 1 AlphaBinary, 2 AlphaPartial)   // was reserved 0
11       1      reserved = 0                          // was second reserved byte
12       4      width (u32)
16       4      height (u32)
20       4      mipLevels (u32)
24       4      levelCount (u32; must equal mipLevels)
28       8      sourceSize (u64)
36       8      sourceLastWriteUtcTicks (i64)
44       4      sourcePathLength (u32; 1..32768)
48       P      sourcePath (UTF-8)
48+P     64     sourceRevision (ASCII lowercase hex SHA-256)
112+P    4*L    levelByteLengths (u32 each, L = levelCount)
...      ...    level bytes concatenated in level order
```

Header size remains `112 + P + 4 * L`; file size must equal header size + payload size.

Validation on read (`parseCacheHeader` / `tryReadCache`) and cleanup (`pruneStaleCache`):

- `formatVersion = 3`; `alphaCode` decodes to an `AlphaClass`; byte 11 is zero;
- all existing format/interpretation/level validation applies unchanged;
- an entry with version 2 (or any other mismatch), invalid alpha code or non-zero byte 11
  is malformed: `tryReadCache` treats it as a miss and deletes it; cleanup deletes it as
  stale/malformed using existing rules.

`storeCache` writes format version 3 and the alpha code; atomic temp-file write and
failure reporting are unchanged. Uncompressed payloads remain uncached as before.

## 4. Runtime material (`render/Texture.fs`)

`Texture.Material` gains:

- `AlphaMode : Gltf.AlphaMode` — effective runtime mode (`Opaque`, `Mask`, `Blend`);
- `AlphaCutoff : float32` — cutoff passed through to the shader.

`Texture.effectiveAlphaMode (m : Gltf.Material) (albedoAlpha : AlphaClass option) :
Gltf.AlphaMode` implements the clarification rules. Let `factorAlpha = clamp 0.0f 1.0f
m.BaseColor.W`; effective alpha is `factorAlpha * albedoAlpha` (or `factorAlpha` when
no albedo texture is present):

```text
match m.AlphaMode with
| Opaque -> Opaque
| Mask   -> Mask
| Blend  ->
    if factorAlpha < 1.0f then Blend
    else match albedoAlpha with
         | None | Some AlphaOpaque -> Opaque
         | Some AlphaBinary        -> Mask
         | Some AlphaPartial       -> Blend
```

Consequences:

- Exactly opaque (`BaseColor.W = 1`, or an out-of-range value above 1 clamped to it,
  and texture all-255 or absent) blending-marked materials become `Opaque`.
- Binary-alpha blending-marked materials with full factor alpha become `Mask` (the
  FR-004 cutout exception to blending).
- A near-opaque texture (for example 250–251/255) is `AlphaPartial` and remains `Blend`.
- Opaque-declared materials never become transparent regardless of names or unused alpha.
- Any effective alpha below 1.0 blends except the binary-alpha cutout case above.
- `Mask` materials keep their parsed cutoff (default 0.5).

`Texture.makeMaterial` gains `(alphaMode : Gltf.AlphaMode) (alphaCutoff : float32)`
parameters after the existing ones; `Texture.defaultMaterial` and actor material creation
pass `Gltf.Opaque` and `0.5f`. `Assets.resolveMaterial` resolves the albedo texture's
`PreparedTexture.Alpha` (or `None` when there is no albedo texture) and uses
`effectiveAlphaMode` + `m.AlphaCutoff`.
