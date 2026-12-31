# Rendering contract — Spec 128

## Techniques and samplers

The existing layered techniques remain `StaticLayeredPbr` and `StaticLayeredCel`; no new technique
or sampler binding is added. Sampler counts stay at **11** for layered PBR and **7** for layered cel.
The splat map remains a linear, no-mip RGBA8 coverage texture; each byte is a channel value, not
always a texture blend weight.

## Layered uniform block

`LayeredMaterialUniform` grows from 17 to 20 `vec4` values (272 → **320 bytes**). Existing offsets
0–271 stay unchanged. Append after `uCameraPos`:

| Offset | Field | Layout |
| --- | --- | --- |
| 208 | `uLightDir` | xyz direction, w unused |
| 224 | `uLightColor` | rgb, w unused |
| 240 | `uAmbient` | rgb, w unused |
| 256 | `uCameraPos` | xyz, w unused |
| 272 | `uChannelRole` | x/y/z/w = Red/Green/Blue/Alpha, 0 = Blend, 1 = Independent |
| 288 | `uRoughBinding` | x = mode, y = channel index, z = explicit zero, w = constant/full |
| 304 | `uMetalBinding` | x = mode, y = channel index, z = explicit zero, w = constant/full |

Binding mode encoding:

- `0`: no override — use the underlying blended material value.
- `1`: constant — use `w` everywhere.
- `2`: painted with explicit zero — `mix(z, w, coverage[channel])`.
- `3`: painted with Original material zero — `mix(underlying, w, coverage[channel])`.

`SurfaceBinding.pushLayered` writes 320 bytes (reusing a 320-byte staging buffer). Both layered
fragment shaders declare the same block layout; cel ignores the two binding vectors. The existing
four-slice layer arrays and 1×1 neutral slice behavior for definitions with no texture layers are
preserved.

## No-map targets and technique selection

Parameter bindings must be evaluated even when the target has **no allocated paint map**. A target
with a layered PBR definition that carries any active roughness/metallic binding resolves to
`StaticLayeredPbr` immediately on assignment (with no paint image on disk), not to the ordinary
imported/texture base technique. The layered binding supplies a shared zero-coverage splat sampler
when `PaintKey` is empty, and neutral layer arrays for missing texture layers. Coverage is therefore
zero everywhere while constants, explicit zero endpoints and Original-material evaluation still work.

The existing base-technique shortcut remains valid only when the layered definition has no active
parameter bindings (texture-only Spec 127 definitions), or for layered cel surfaces (which ignore
roughness/metallic). In those cases zero coverage is demonstrably equivalent to the base technique.
First effective stroke creation, undo of the first stroke and Reset Paint all follow the same rule:
if a parameter binding is active the surface stays on the layered path with zero or previous
coverage; if no binding is active it returns to the existing base technique exactly as Spec 127.

## Render-requirement cache invalidation

`PaintRequirements.collect` must emit required `(definition, paintKey)` binding pairs for every
layered PBR slice entry with an active parameter binding, even when the target has no paint map or
no `Paint`/`PartPaint` entry. Map-less parameterized entries use the empty paint key with the shared
zero-coverage sampler. `PaintRequirements.fingerprint` must include the resolved renderer slice,
asset identity and residency of every alive prop and every active environment-layer part regardless
of whether that layer has any `PartPaints` entries. Adding or removing a parameter binding on a
shared definition (including on a never-painted environment layer) refreshes resolved slices and
must therefore invalidate the cached requirements immediately; layers becoming active/unloaded also
invalidate through their state.

## Preflight requirements for proposed edits

Preflight must calculate the layered binding requirements of the **proposed** state, not only the
current live state. The candidate requirements include newly introduced zero-coverage bindings:

- Shared definition edits (create/edit/duplicate/rename/delete, actor settings) collect requirements
  against the candidate shader/texture library, with rename projection using the proposed name.
- Prop, part and whole-environment-layer shader assignment changes collect requirements for the
  affected live targets under the proposed assignments/layer settings, including targets that had no
  parameter bindings or no paint map before the edit.
- Undo and redo preflight the proposed post-command state (restoring prior or next definitions,
  textures and assignments), not the pre-command live state.
- External reload preflights the incoming library/texture candidate state.

Before committing, the candidate pairs are used to refresh/validate the layered bindings/resources. If
the proposed requirements cannot be satisfied, the entire edit is refused and current bindings, state,
history and files remain unchanged; correctness must not depend on the subsequent render refresh
succeeding. Requirement collection for proposed state must not mutate live zones or caches.

Preflight also covers **existing retained paint that is not GPU-resident**. A target may keep its
stored paint map while its GPU paint texture was evicted (for example after assigning a non-layered
shader or after unused GPU paint textures are released). The proposed state can therefore require a
real, non-empty paint-key binding whose texture is absent from `PaintStore`. Preflight must:

- derive the proposed required paint targets/keys from stored maps and proposed assignments, in
  addition to the definition/paint-key pairs;
- stage/create GPU paint textures for every required non-empty paint key whose texture is not already
  resident, using the retained stored map (the same creation path as normal paint sync), without
  mutating live paint entries;
- verify that each resident GPU paint texture actually represents the **proposed** stored map (map
  identity/contents, not merely that a texture exists under the key). If the resident texture holds
  an outdated map — for example after a cancelled stroke was restored by `cancelPaintStroke` and the
  GPU texture still contains the draft, or after an in-place draft revision — stage a replacement
  texture uploaded from the proposed map instead of trusting the existing texture. Dimension
  mismatches likewise require a staged replacement;
- verify that every required `(definition, paintKey)` binding exists in the candidate layered view;
  a missing binding for a non-empty required paint key is a preflight failure (do not silently skip
  it); the empty-key zero-coverage binding uses the shared zero sampler;
- promote staged textures/bindings on commit (releasing replaced/resident textures only after swap),
  and on any failure release staged GPU resources and restore the previous bindings/cache so the
  old state remains live;
- avoid evicting paint textures required by the proposed state; eviction applies only to keys the
  accepted state no longer requires.

The same transactional preparation and rollback applies to shared edits, assignment changes
(including whole-layer reassignment), undo/redo and external reload.

## Raw coverage and texture blending

1. Sample the splat map at the clamped local-XZ UV and return raw channel coverage `vec4`; outside
the paint footprint/extent it is zero. When no map exists the shared zero sampler returns zero.
Do not zero channels just because a slot has no texture on that channel; scalar bindings need the
raw value.
2. For texture blending in a slot, a channel participates only when the slot has an enabled texture
   layer on that channel and its role is Blend (validation guarantees textured channels are Blend).
   Let `textureWeight[c]` be that channel's raw coverage or zero.
3. `baseWeight = max(0, 1 − sum(textureWeight))`. `Independent` channel bytes never affect
   `baseWeight` or the texture share. Base albedo/normal/emissive/roughness/metallic and enabled
   layer textures blend using `baseWeight` and `textureWeight`, preserving the existing layer-array
   roles, normal decoders, imported tangent-frame/UV/factor conventions, emitted/omitted-map
   defaults and opaque output.
4. A scalar binding reads the raw coverage of its referenced channel even if the slot has no
   texture on that channel and regardless of whether the channel is Blend or Independent.

## PBR roughness and metallic overrides

Compute the blended `roughness` (base and layers) and `metallic` first, exactly as before but using
the texture-blend weights above and normalising by the texture share (which sums to one). These
values are the *underlying material* values for zero coverage.

Then apply each optional binding for the current slot definition. Bindings are evaluated
unconditionally (including with no paint map and at zero coverage); the underlying material value is
the base/layer blend before overrides:

```glsl
float evalBinding(vec4 binding, float underlying, vec4 coverage) {
    int mode = int(binding.x + 0.5);
    if (mode == 0) return underlying;
    if (mode == 1) return binding.w;
    int channel = int(binding.y + 0.5);
    float w = clamp(channel == 0 ? coverage.r :
                    channel == 1 ? coverage.g :
                    channel == 2 ? coverage.b : coverage.a, 0.0, 1.0);
    float zero = mode == 3 ? underlying : binding.z;
    return mix(zero, binding.w, w);
}
```

- `roughness = evalBinding(uRoughBinding, roughness, coverage)` clamped to `0.05..1`.
- `metallic = evalBinding(uMetalBinding, metallic, coverage)` clamped to `0..1`.
- At zero coverage a painted binding returns the explicit zero or the current underlying material
  value. At full coverage it returns the numeric full endpoint. Both decreasing and increasing ranges
  work; equal endpoints are uniform.
- A constant binding returns its constant at every coverage, including without a map or at zero
  coverage; an explicit-zero painted binding returns its explicit zero at zero coverage. These must
  not be bypassed by the base-technique shortcut.
- Evaluate overrides after texture blending and before `pbrLighting`.
- A binding reading a Blend channel uses that channel's coverage; a binding reading an Independent
  channel uses its independent value. Multiple bindings reading one channel evaluate independently.
- A missing binding (mode 0) follows the existing base/layer material response.

## Cel and existing surfaces

- Cel layered shaders keep texture blending and opaque output, but do not expose or apply roughness
  and metallic bindings; `uRoughBinding`/`uMetalBinding` are ignored.
- With no active parameter bindings, zero-coverage layered PBR/cel base material appearance remains
  identical to the corresponding unlayered surface under the same lighting (imported bases retain
  material factors/maps/tangent frame; project bases retain metric tiles; omitted maps keep
  defaults). With an active PBR binding, the binding is applied at zero coverage as specified above;
  base material composition before that override still matches the unlayered surface.
- Non-layered imported, texture, window and actor surfaces are unchanged.
- Shader binaries for `layered.vert`, `layered-pbr.frag` and `layered-cel.frag` must be compiled with
  `glslc -Ishaders` and match the checked-in `shaders/*.spv` files.
