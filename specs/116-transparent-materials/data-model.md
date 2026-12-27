# Data Model: Alpha transparency for static materials

**Feature**: `116-transparent-materials` | **Date**: 2026-12-27

All runtime additions are value types or flat arrays owned by existing modules and
per-zone batches. No authored project/scenario fields are added; the only persisted-format
change is the derived texture-cache header version bumped for the alpha summary.

## glTF material (`core/Gltf.fs`)

```fsharp
type AlphaMode =
    | Opaque
    | Mask
    | Blend

type Material =
    { BaseColor : Vector4              // rgb + alpha (alpha now interpreted)
      Metallic : float32
      Roughness : float32
      Emissive : Vector3
      AlbedoTexture : TextureRef option
      MetallicRoughnessTexture : TextureRef option
      NormalTexture : TextureRef option
      EmissiveTexture : TextureRef option
      AlphaMode : AlphaMode            // parsed; default Opaque
      AlphaCutoff : float32 }          // parsed; default 0.5
```

Validation rules for `Gltf.load`:

- `alphaMode` absent → `Opaque`; `"OPAQUE"` → `Opaque`; `"MASK"` → `Mask`;
  `"BLEND"` → `Blend`; any other string raises an error naming the source path,
  material index/name and value (FR-011).
- `alphaCutoff` absent → `0.5f`; any JSON number is accepted as authored (boundary values
  0 and 1 behave naturally in the shader comparison).
- `baseColorFactor` still supplies `BaseColor` including .W; no clamp or inference.

## Texture alpha summary (`core/TextureCompression.fs`)

```fsharp
type AlphaClass =
    | AlphaOpaque    // every texel alpha == 255
    | AlphaBinary    // every texel alpha is 0 or 255, and at least one is 0
    | AlphaPartial   // at least one texel alpha is in 1..254

val analyzeAlpha : width:int -> height:int -> pixels:byte array -> AlphaClass

type PreparedTexture =
    { Key : ResidentKey
      Width : int
      Height : int
      MipLevels : int
      Format : TextureFormat
      Payload : TexturePayload
      Bytes : int64
      Bypass : BypassReason option
      Alpha : AlphaClass }            // new
```

Rules:

- `analyzeAlpha` validates `pixels.Length = width * height * 4` (same argument contract
  as `preparePixels`) and scans alpha bytes only; it never allocates.
- `preparePixels` fills `Alpha` from `analyzeAlpha` for both compressed and raw payloads.
- Cache header v3: `cacheFormatVersion = 3u`; byte 10 = alpha code
  (`0 = AlphaOpaque`, `1 = AlphaBinary`, `2 = AlphaPartial`); byte 11 remains reserved
  zero. `tryReadCache` validates the code/version and restores `Alpha`; v2 headers fail
  validation (miss; cleanup treats them as stale/malformed). Key material and
  `CodecVersion` are unchanged. See [contracts/material-alpha.md](./contracts/material-alpha.md).

## Runtime material (`render/Texture.fs`)

```fsharp
type Material =
    { BaseColor : Vector4
      Metallic : float32
      Roughness : float32
      Emissive : Vector3
      HasAlbedo : bool
      HasNormal : bool
      HasMetallicRoughness : bool
      HasEmissive : bool
      NormalTwoComponent : bool
      Bindings : SDL.GPUTextureSamplerBinding array
      AlphaMode : Gltf.AlphaMode      // effective runtime mode (new)
      AlphaCutoff : float32 }         // cutoff passed to shader (new)

/// Effective opacity of a glTF material given the albedo texture's alpha summary.
val effectiveAlphaMode : Gltf.Material -> AlphaClass option -> Gltf.AlphaMode
```

Classification table (`effectiveAlphaMode`), with `factorAlpha = clamp 0.0f 1.0f BaseColor.W`:

| Declared mode | Effective base alpha | Albedo `AlphaClass` | Runtime mode |
|---|---|---|---|
| `Opaque` | any | any | `Opaque` |
| `Mask` | any | any | `Mask` |
| `Blend` | `< 1.0` | any | `Blend` |
| `Blend` | `= 1.0` (authored `>= 1.0`) | `None` or `AlphaOpaque` | `Opaque` |
| `Blend` | `= 1.0` (authored `>= 1.0`) | `AlphaBinary` | `Mask` (FR-004 cutout exception) |
| `Blend` | `= 1.0` (authored `>= 1.0`) | `AlphaPartial` | `Blend` |

`Texture.makeMaterial` gains `(alphaMode : Gltf.AlphaMode) (alphaCutoff : float32)`
parameters; `defaultMaterial` and actor materials pass `Gltf.Opaque` / `0.5f`.
`Assets.resolveMaterial` reads the albedo `PreparedTexture.Alpha` and applies the table;
the parsed material's `AlphaCutoff` is copied into `Texture.Material`.

## Loaded environment submesh (`world/EnvironmentAsset.fs`)

```fsharp
[<Struct>]
type LoadedSubmesh =
    { Positions : float32 array
      Normals : float32 array
      Uvs : float32 array
      Indices : int array
      MaterialIndex : int
      Mesh : StaticMesh
      Material : Texture.Material
      Bounds : Gltf.Bounds }        // new: local-space AABB of this submesh
```

`Assets.advanceCursor` computes `Bounds` from the submesh positions at load.
`EnvironmentRender.Bounds` (the part/range box for frustum culling) is unchanged.
Classification for batching is `Material.AlphaMode = Gltf.Blend`; everything else
(`Opaque`, `Mask`) stays on the opaque path.

## Transparent instance and batch (`world/EnvironmentBatch.fs`)

```fsharp
[<Struct>]
type TransparentInstance =
    { Slot : int          // registry slot of the blended submesh identity
      World : Matrix4x4   // model * orientation * layer placement
      Normal : Matrix4x4  // inverse-transpose upper 3x3
      Center : Vector3 }  // world-space centre of the submesh bounds
```

New `EnvironmentBatch` fields:

```fsharp
mutable TransparentBuffer : InstanceBuffer.InstanceBuffer  // grow-only, separate from opaque
mutable TransparentItems : TransparentInstance array        // reusable CPU array
mutable TransparentCount : int                              // retained blended primitives
mutable TransparentDrawCalls : int                          // runs of equal consecutive slots
mutable LastCameraPos : Vector3                             // camera position of last sort/rebuild
mutable OpaqueUploadDirty : bool
mutable TransparentUploadDirty : bool
```

Existing fields retain their meaning; `InstanceCount`, `Counts`, `Starts`, `Cursor` and
opaque draw calls cover only opaque + mask submeshes.

### Invariants

- `Registry`/`Lookup` contain both opaque and blended submesh identities; for every
  blended slot `Counts.[slot] = 0` and it is skipped by the opaque render loop.
- `TransparentCount` = number of retained blended primitive instances in the current
  membership; `TransparentItems.Length >= full-scene transparent primitive count` after
  the content-dirty registration pass (`TransparentBuffer.Capacity` likewise).
  Capacity grows geometrically only on content-dirty/pass discovery; camera-only and
  membership-only changes never grow storage.
- `TransparentCount <= full-scene transparent primitive count`; `TransparentDrawCalls <=
  TransparentCount` and equals the number of runs of equal `Slot` in the sorted items.
- `TransparentItems[0 .. TransparentCount-1]` is ordered by descending
  `Vector3.DistanceSquared(cameraPos, Center)` after every successful gather that marks
  transparent work; ties keep stable relative order.
- `TransparentBuffer.Staging` contains `TransparentCount` 112-byte records in item order
  after a transparent rebuild/reorder; `TransparentUploadDirty` is true iff that staging
  needs upload (and `TransparentCount > 0`).
- `OpaqueUploadDirty` is true iff opaque staging was rewritten.
- `Props`/`parts` culling decisions are per placed entity (unchanged); transparent
  primitives are included/culled with their entity.
- `SubmittedTriangles` includes every retained submesh's triangle count (opaque, mask and
  blended); `DrawCalls` = opaque groups + transparent runs.

### State transitions

| Event | Opaque work | Transparent work | Returned / flags |
|---|---|---|---|
| First gather / `markDirty` | full rebuild | full rebuild + sort + staging | `true`; both upload flags when non-empty |
| Membership change (frustum/culling/layer) | full rebuild | full rebuild + sort + staging | `true`; upload flags as above |
| Clean frame, same camera | none | none | `false`; no alloc/upload |
| Clean frame, camera moved, `TransparentCount = 0` | none | none | `false`; no alloc/upload |
| Clean frame, camera moved, `TransparentCount > 0`, order unchanged | none | sort only | `false`; no upload |
| Clean frame, camera moved, `TransparentCount > 0`, order changed | none | sort + rewrite transparent staging | `true`; `TransparentUploadDirty` |
| `reset` | clear registry/counts/counters | clear count/draws/flags, keep arrays/buffers | next gather rebuilds |
| `release` | free opaque buffer | free transparent buffer | buffers released |
| Zone switch / env swap | existing reset+rebuild | cleared by reset; no stale slots | next gather rebuilds |

### Pure and rendering functions

```fsharp
/// Insertion-sort transparent items back-to-front by squared distance to cameraPos.
/// Returns true iff any two items swapped (the order changed). Stable on equal keys.
val sortTransparent : TransparentInstance array -> int -> Vector3 -> bool

/// Existing signature extended with the camera position.
val gather :
    Gpu.Device -> EnvironmentBatch -> SlotMap<Prop> -> EnvironmentLayer array
    -> int -> Camera.Frustum voption -> Vector3 -> bool

/// Upload whichever instance buffers are flagged dirty (and clear the flags).
val upload : Gpu.Device -> EnvironmentBatch -> Gpu.CommandBuffer -> unit

/// Bind the blend pipeline, push viewProj, draw consecutive same-slot runs.
/// No-op when TransparentCount = 0.
val renderTransparent :
    EnvironmentBatch -> Gpu.RenderPass -> Gpu.CommandBuffer -> Gpu.Pipeline
    -> Matrix4x4 -> Light -> Vector3 -> unit
```

`Zone.gatherStatic` becomes
`Gpu.Device -> Zone -> Camera.Frustum voption -> Vector3 -> bool`.

## GPU context and draw order (`render/Gpu.fs`, `screen/GameplayScreen.fs`)

`Gpu.Gpu` gains `StaticBlendPipeline : Pipeline` (created with the other static
pipeline; released in `Gpu.destroy`). Per-frame scene pass order becomes:

1. sky (existing)
2. debug/grid (existing)
3. opaque static environment/props via `EnvironmentBatch.render` (unchanged, opaque and
   mask materials only)
4. actors (existing cel + outline)
5. blended static environment/props via `EnvironmentBatch.renderTransparent`
6. editor markers/gizmo (existing depth-tested lines)
7. 2D UI layer (existing)

`StaticMesh.drawInstanced` keeps the 128-byte uniform; `uFactors = (metallic, roughness,
alphaCutoff, alphaModeCode)` where `alphaModeCode` is 0/1/2 for Opaque/Mask/Blend.
`shaders/static.frag` consumes it as specified in
[contracts/static-rendering.md](./contracts/static-rendering.md).
