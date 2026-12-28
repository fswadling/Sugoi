# Data Model: Per-material backface culling

**Feature**: [spec.md](./spec.md) | **Plan**: [plan.md](./plan.md) | **Research**: [research.md](./research.md)

No new persistent data format is introduced. The model extends existing in-memory records with a
sidedness bit and a draw-group key; the school audit artifacts are review records, not runtime
data.

## 1. Source material — `core/Gltf.fs`

### `Gltf.Material`

| Field | Type | Notes |
|---|---|---|
| existing fields | — | Unchanged: PBR factors, texture refs, `AlphaMode`, `AlphaCutoff` |
| **`DoubleSided`** | `bool` | Parsed from optional `materials[i].doubleSided`; default `false`; non-boolean fails the load |

**Validation rule (FR-001, FR-002):**
- absent → `false`
- JSON `true` / `false` → a value
- any other JSON kind → `failwithf` with the glTF path, material index, material name and raw
  value; the asset loader reports it as that asset's `LoadFailed`.

## 2. Runtime material — `render/Texture.fs`

### `Texture.Material`

| Field | Type | Notes |
|---|---|---|
| existing fields | — | PBR factors, texture bindings, alpha mode/cutoff |
| **`DoubleSided`** | `bool` | Copied from `Gltf.Material` |

**Construction rules:**
- `Texture.makeMaterial` accepts the sidedness value and stores it.
- `world/Assets.fs` passes `m.DoubleSided` when resolving a glTF material.
- `Texture.defaultMaterial` returns `DoubleSided = false`, covering unassigned primitives and
  loader fallbacks (FR-001).
- Actor material construction passes `false`; actor pipelines do not consume the field.
- `EnvironmentAsset.LoadedSubmesh.Material` carries it without changing `LoadedSubmesh`'s shape.

## 3. Draw grouping — `world/EnvironmentBatch.fs`

### `DrawGroup` (`[<Struct>]`)

| Field | Type | Notes |
|---|---|---|
| `Submesh` | `LoadedSubmesh` | Geometry, GPU mesh, material and bounds |
| `Mirrored` | `bool` | True only for a single-sided material placed with negative determinant |

### `EnvironmentBatch`

| Field | Change |
|---|---|
| `Registry` | `ResizeArray<LoadedSubmesh>` → `ResizeArray<DrawGroup>` |
| `Lookup` | `Dictionary<nativeint, int>` → `Dictionary<struct (nativeint * bool), int>` keyed by `(VertexBuffer, mirrored)` |
| `Counts`, `Starts`, `Cursor` | Unchanged shape; one entry per group, grown with the registry |
| `TransparentItems` | Unchanged item layout; `TransparentInstance.Slot` now names the facing group |

**Invariants:**
- A group key is unique per `(vertex buffer identity, mirrored)`; two assets' index-0 submeshes
  never merge.
- `registerMap` registers the non-mirrored group for every live submesh and additionally the
  mirrored group for single-sided materials. Empty groups are inert because only groups with
  `Counts.[slot] > 0` emit draws.
- `countRetained` and `fillEntity` compute the same world matrix and facing classification;
  `countRetained` computes the group slot for opaque instances, while transparent instances keep
  only their count until `fillEntity` assigns the group slot.
- `planOffsets` and `render` use group counts without structural changes.
- Transparent ordering is still by squared camera distance to the submesh world-space bounds
  centre; splitting a facing group never reorders items.
- No steady-state frame allocation is introduced; the extra determinant evaluation occurs only on
  the content-dirty gather path.

### Facing classification helper

Input: final world matrix `model * OrientationMatrix * layerPlacement` and material.

Output: `mirrored : bool = not material.DoubleSided && world.GetDeterminant() < 0.0f`.

- `det > 0`: normal.
- `det < 0`: mirrored; a mirrored parent and mirrored child cancel because the product has a
  positive determinant.
- `det = 0`: collapsed, classified non-mirrored; degenerate triangles produce no fragments and
  do not change any other instance's classification.

## 4. Pipeline set — `render/Gpu.fs`

### `CullPipelines` (`[<Struct>]`)

| Field | Type | Meaning |
|---|---|---|
| `DoubleSided` | `Pipeline` | `CullMode.None` |
| `SingleSided` | `Pipeline` | `CullMode.Back` (normal placement) |
| `Mirrored` | `Pipeline` | `CullMode.Front` (mirrored single-sided placement) |

### `StaticPipelineSet` (`[<Struct>]`)

| Field | Type | Meaning |
|---|---|---|
| `Opaque` | `CullPipelines` | Depth test + depth write, no blending |
| `Blend` | `CullPipelines` | Depth test, no depth write, source-over blending |

The `Gpu` context carries `StaticPipelines : StaticPipelineSet` in place of the two current static
pipeline fields; all six pipelines are created from the same compiled static shaders and all six
are released on `Gpu.destroy`.

### Selection rule

```text
group = (submesh, mirrored)
isBlend = submesh.Material.AlphaMode = Gltf.Blend
set = if isBlend then pipelines.Blend else pipelines.Opaque
pipeline =
    if submesh.Material.DoubleSided then set.DoubleSided
    elif group.Mirrored then set.Mirrored
    else set.SingleSided
```

## 5. Validation and rollout records (feature artifacts)

### Audit disposition record (`contracts/school-rollout.md`)

One row per audited entry (all 409 rows: the 122 candidates plus the 57 mixed-use and 230 other
review entries).

| Field | Type | Constraints |
|---|---|---|
| `Asset` | string | One of the eight school export names |
| `Material` | string | glTF material name; identity key with `Asset` |
| `AuditedIndex` | int | Audit baseline index; not an identity key after re-export |
| `Disposition` | enum | `approve` \| `keep-double-sided` \| `defer` |
| `AffectedObjects` | string list | Objects checked for this material |
| `Reason` | string | Required for `keep-double-sided` and `defer` |
| `Source` | string | Maintained `.blend` path |
| `Export` | string | Exported `.gltf` path |
| `VerifiedAfterExport` | bool | Decision confirmed after a fresh export and reload |

### Timing record (validation evidence)

Per configuration (base school, library, gym, courtyard) and per build (original double-sided vs
updated export): camera/settings identity, loaded rooms, three warmed runs, median and p95 frame
time, draw/instance counts, and any observed regression or neutral result. The schema is recorded
in [quickstart.md](./quickstart.md); the values live with the validation output.
