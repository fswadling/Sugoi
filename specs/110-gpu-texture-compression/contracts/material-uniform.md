# Contract: Material sampler formats and shader uniforms

**Feature**: `110-gpu-texture-compression` | **Date**: 2026-12-26 | **FRs**: FR-002, FR-003, FR-006

## Sampler slot formats (static PBR shader `static.frag`)

| Slot | Material role | Resident format | Shader interpretation |
|---|---|---|---|
| 0 `uAlbedoMap` | Albedo | `BC7RGBAUnormSRGB` / `R8G8B8A8UnormSRGB` | sample returns linear colour (no manual `pow(2.2)`); alpha is linear cutout opacity |
| 1 `uNormalMap` | Normal | `BC5RGUnorm` (eligible) / `R8G8B8A8Unorm` (exception) | linear; see normal mode below |
| 2 `uMetallicRoughnessMap` | MetallicRoughness | `BC7RGBAUnorm` / `R8G8B8A8Unorm` | linear; G = roughness, B = metallic (R/A preserved in BC7) |
| 3 `uEmissiveMap` | Emissive | `BC7RGBAUnormSRGB` / `R8G8B8A8UnormSRGB` | sample returns linear colour (no manual `pow(2.2)`) |

Absent maps keep the shared white placeholder and are skipped by the existing `uFlags` bits.
Actor cel shader (`cel.frag`) samples `uAlbedoMap` with the same sRGB contract (no manual input
gamma; final gamma encode retained). Actor outline shader reads only alpha (unchanged).

## `uFlags.y` normal mode

`StaticMesh.drawInstanced` encodes `material.HasNormal` / `material.NormalTwoComponent` into the
second component of the existing `uFlags` vec4 (no uniform size/layout change):

| `uFlags.y` | Meaning | Shader behaviour |
|---|---|---|
| `0.0` | no normal map | use interpolated `vWorldNormal` |
| `1.0` | full RGB normal map (uncompressed or non-BC5) | `tn = texture(uNormalMap, vUV).rgb * 2.0 - 1.0` |
| `2.0` | BC5 two-component normal map | `xy = texture(uNormalMap, vUV).rg * 2.0 - 1.0; z = sqrt(max(0.0, 1.0 - dot(xy, xy))); tn = vec3(xy, z)` |

`Texture.Material.NormalTwoComponent` is true iff the normal slot's resident texture has
`Format = Bc5Linear`. Tangent frame construction (`T`/`B` from screen derivatives) and
`normalize(T*tn.x + B*tn.y + N*tn.z)` are unchanged.

## Sampler formats (UI/dialogue layer)

Portraits and the UI font atlas keep `R8G8B8A8Unorm` and the existing UI shader; they are out of
scope and are not converted to sRGB or compressed.

## SPIR-V rebuild

`shaders/static.frag.spv` and `shaders/cel.frag.spv` are rebuilt from the edited sources with
`glslc` (same filenames; the `.fsproj` `CopyShaders` target is unchanged). The uniform block layout
(8 × vec4 for `static.frag`, 5 × vec4 for `cel.frag`) is unchanged.
