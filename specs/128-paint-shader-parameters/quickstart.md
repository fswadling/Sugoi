# Validation guide — Generalised painted shader parameters

[Plan](plan.md) · [Spec](spec.md) · [Authoring](contracts/authoring.md) ·
[Rendering](contracts/rendering.md) · [Editing](contracts/editing.md)

## Build and run

```bash
set -e
export DOTNET_ROLL_FORWARD=Major
tmpdir=$(mktemp -d)
trap 'rm -rf "$tmpdir"' EXIT
for shader in layered.vert layered-pbr.frag layered-cel.frag; do
  glslc -Ishaders "shaders/$shader" -o "$tmpdir/$shader.spv"
  cmp "$tmpdir/$shader.spv" "shaders/$shader.spv"
done
dotnet build Sugoi.fsproj -nologo
dotnet build test/Sugoi.Tests.fsproj -nologo
dotnet test test/Sugoi.Tests.fsproj --nologo --no-build
dotnet run --project Sugoi.fsproj --no-build
```

Expect all three layered shader binaries to match, `project.manifest` format 11 to open with
existing definitions/scenarios intact, and existing non-layered/PBR/cel/window/actor rendering and
streaming behaviour to remain unchanged.

## Fixtures and automated coverage

Disposable fixtures are generated per test under temporary directories. Cover:

- declarations: effective implicit texture Blend names, explicit labels, trimming/case-insensitive
  uniqueness, texture must be Blend, empty declaration/texture rejection, role/name round-trip,
  texture-free layered creation from an imported base with an empty texture library;
- scalar bindings: constant, painted explicit zero, painted Original material, decreasing/equal
  ranges, range and finite checks, missing channel/setting rejection, multiple settings/one channel;
- target resolution: cross-slot role agreement, conflicting slot diagnostics, labels/ranges differ,
  declared-but-unused channel not offered, consumers (textures/settings/endpoints), dormant roles;
- painting math: mixed Blend/Independent sample arithmetic, target coverage at 20%/80% → 30%/60% at
  half strength, retrace non-compounding, new full stroke to target, erase independence, Blend sum
  budget/quantisation, no-op target/strength, first-stroke map creation/undo/redo, dirty patches;
- role lifecycle: declaration removal retains samples/role; dormant Blend participates in
  proportional replacement; dormant Independent protected; restore exposes values;
  Independent→Blend over-budget rejects whole edit with live and registered conflicting placement
  identities; valid conversion preserves every byte; undo/redo restores roles and behaviour; shared
  saves/registration capture dormant roles and preserve registered samples;
- persistence/damage: format 11 DTO round-trip, raw duplicate/unknown/fifth/fields validation,
  reference roles capture, invalid blend-budget payload retained as damaged, no silent rescale,
  unsupported format 10 rejection, existing texture-only definitions retain appearance/behaviour;
- rendering: 320-byte uniform layout (offsets 0–271 unchanged), sampler counts 11/7, raw coverage
  read, texture Blend-only base share, independent channels excluded from base share, scalar
  binding evaluation after texture blending before lighting for both imported/project bases and
  no-texture-layer definitions (including a project-texture base with no added texture layer),
  Original material changing with underlying texture, cel ignores roughness/metallic,
  zero-coverage base composition equivalence, layered arrays with no present slices, **editor preview
  vs normal scene playback equivalence under identical lighting**, **no-map layered PBR binding
  evaluation** (constant/explicit zero apply immediately on
  assignment/first stroke/undo/Reset; base shortcut only when no active binding), requirements cache
  invalidation when bindings are added/removed on a never-painted environment layer (pair emitted
  for empty paint key and cache refreshed), proposed-state preflight requirements for shared edits,
  assignments, undo/redo and external reload (newly introduced zero-coverage bindings can fail
  preflight and refuse the edit atomically), **reassignment after GPU paint eviction** (paint a target,
  assign a non-layered shader so unused GPU paint textures are released, reassign a layered shader
  consuming the retained map: preflight stages the paint texture from the stored map, verifies the
  binding and succeeds; a staging failure rolls back and refuses the edit), **cancellation immediately
  followed by reassignment** (begin painting an already painted surface, let the draft appear, change
  the shader assignment so the stroke cancels and the authored paint is restored while the resident GPU
  texture still holds the draft: preflight detects the stale texture, stages a replacement from the
  restored authored map and renders authored paint rather than the draft), no per-frame
  binding/uniform allocation regressions;
- integration: assignment/eligibility conflict rejection, shared edit preflight across live and
  registered targets outside active zone, unloaded environment layers, inactive zones and damaged
  payloads (role changes refused when safety cannot be proven; label/non-role edits still allowed),
  effective material membership: resident targets ignore overrides covering every actual material
  slot, unloaded targets with disagreeing candidate slot/whole definitions reject role changes with
  membership-unavailable reason, whole-environment-layer shader assignment affecting inheriting parts
  vs explicit overrides, atomic rejection when any inheriting part becomes invalid, proposed-state
  preflight requiring newly introduced zero-coverage bindings and refusing edits when candidate
  bindings fail, external reload rejection preserving state, MCP/editor validation
  agreement, registration undo separation, assignment vs shared retained-role ownership and command
  restore, duplicate/paint independence, layer reload/zone round-trip, Reset Paint/Retry Load for
  damaged paint, streaming/actor/glass/window preservation and existing Spec 127
  brush/occlusion/active-stroke tests.

## Editor acceptance (SC-001 – SC-005)

1. **SC-001a — No-texture layered PBR, explicit endpoints and constant**
   **Starting conditions**: one imported opaque stone prop whose original roughness is 0.4; an empty
   texture library; a layered PBR shader with **Imported base and no texture layers**; one declared
   Independent channel `Polish`; roughness `Painted Polish` (`OriginalMaterial` not used here) with
   zero `0.8`, full `0.2`; metallic `Painted Polish` with zero `0`, full `1`; the shader assigned to
   two identical stone props (A and B).
   **Steps/expected**: On assignment, before any stroke, both props must show roughness 0.8 and
   metallic 0 rather than the original 0.4/0 — the bindings apply at zero coverage without a map. In
   Paint mode the Inspector lists Polish (Independent), roughness/metallic consumers and endpoints;
   paint on prop A at 0%, 50% and 100% coverage (unpainted, 50%-strength stroke, full-strength stroke)
   and confirm displayed roughness 0.8, 0.5, 0.2 and metallic 0, 0.5, 1 within 0.01 at those points,
   base colour intact, and prop B unchanged except its zero-coverage 0.8/0. Change the shared binding
   to `Constant 0.7`: both A and B show 0.7 everywhere; restore the painted binding and A's stripe
   returns while B shows 0.8. **First-stroke undo / redo / Reset Paint**: complete the first stroke,
   (1) undo it and verify zero-coverage evaluation with no map (roughness 0.8, metallic 0, not the
   original 0.4); (2) redo it and verify the painted appearance returns; (3) use Reset Paint and verify
   zero-coverage evaluation again (0.8 and 0, with no map).

2. **SC-001b — OriginalMaterial endpoint with a roughness-bearing texture**
   **Starting conditions**: a separate layered PBR target using a **project-texture base with no added
   texture layers**, whose selected base texture has a roughness map value 0.8 at the test patch; an
   Independent channel `Polish`; roughness `Painted Polish` with zero `OriginalMaterial` and full
   `0.2`.
   **Steps/expected**: Paint a 50%-coverage stripe on the patch; displayed roughness is then
   approximately 0.5 (`0.8 + 0.5 × (0.2 − 0.8)`). In the shared definition switch the base/layer
   texture resource so its roughness map at that patch becomes 0.4 (without repainting): displayed
   roughness changes to approximately 0.3 within 0.01. Erase Polish completely: the current local
   roughness 0.4 returns; under the underlying material composition (zero parameter override) the
   surface matches the corresponding unlayered texture surface.

3. **SC-002 — Four-channel Blend/Independent composition and target coverage**
   **Starting conditions**: a layered PBR project-texture base target with four channels: Red `Dirt`
   (Blend, texture dirt), Green `Moss` (Blend, texture moss), Blue `Polish` (Independent, roughness
   binding), Alpha `Metallic` (Independent, metallic binding). Use separate patches/targets for the
   independent target-coverage test so the starting values are explicit.
   **Steps/expected**: (a) On the test patch paint Blue and Alpha each to 100% using full strength
   with target 100%; confirm both read 100% independently, unaffected by texture channels. (b) Paint
   Red Dirt at full strength (100%); then paint Green Moss at 50% strength on the same patch; confirm
   dirt/moss shares are within one percentage point of 50/50 (painting Green fully would replace Red;
   both Blend channels share one 100% budget) while Blue and Alpha remain 100%. (c) Paint/erase Blue
   or Alpha and confirm no other channel and no sample outside the brush changes. (d) On a separate
   clean patch with Blue Independent, create two full-strength patches at 20% and 80% by setting the
   brush target to 20% and 80% (unpainted seed 0). Select target 40% and paint at 50% strength over
   both: centres reach 30% and 60% within one percentage point; retracing in that stroke does not
   change them further; a new full-strength stroke with target 40% brings both centres to 40%.
   Painting a full-strength stroke at the existing target creates no history entry.
   (e) **Dormant channels**: start with Red `Dirt` (Blend, texture dirt), Green `Moss` (Blend, texture
   moss) and Blue `Polish` (Independent, roughness binding). Paint Red to full strength and Blue to
   100%, confirming both values. Remove Blue's roughness binding and then Blue's declaration; remove
   the Red texture and then Red's declaration. Keep Green moss enabled. Paint Green at full strength.
   Confirm Green reaches 100%, the dormant Red value was proportionally replaced (now 0) and the
   dormant Blue value survived unchanged at 100% (Blue is Independent). Restore Red's texture plus
   Blend declaration and Blue's declaration plus roughness binding, and confirm Red is offered and
   paintable with its retained value while Blue still reads 100% and its roughness binding resumes.
   Separately, remove only a channel's consumers (leave its declaration in place) and confirm the
   declared-but-unused control is not offered, retains its values, and dormant Blend values
   participate while dormant Independent values are unchanged. The Inspector lists all consumers,
   settings, endpoints and Blend-decrease warnings before painting.

4. **SC-003 — Conflict and invalid-edit rejection**
   **Starting conditions**: a two-slot target with two different layered definitions; a shared
   definition with a label/role/binding under test; a live placement and a registered scenario
   placement sharing that definition, with Red Blend at 100% and Blue Independent at 80% at the same
   sample (prepared before conversion).
   **Steps/expected**: Assign one slot Red as a texture Blend and the other Red as Independent:
   rejected naming both slots, no change. Publish invalid duplicate channel labels, an invalid
   endpoint and a binding to an undeclared channel: each refused with definition/channel/setting,
   accepted work/history intact. Convert Blue to Blend on the shared definition: confirm rejection
   identifies the channel and both the live and registered conflicting placements when the sum would
   exceed 100%, and changes zero samples/assignments/history. Where combined Blend coverage is
   exactly 100% or less at every sample and slots agree, conversion succeeds without changing any
   sample bytes; undo restores the previous role and painting behaviour. With a resident two-slot
   target whose explicit slot overrides cover every actual material slot, assigning a conflicting
   whole-object role must not affect role validation (the whole assignment is inert); for the same
   stored assignments on an unloaded layer/zone, a role-changing edit must be rejected with a
   material-membership-unavailable reason while a label or endpoint edit remains accepted. Change the
   shader assigned to an entire environment layer with one inheriting part and one explicit part
   override: the inheriting part's live roles update and the override is unchanged; if any inheriting
   part would become invalid the whole layer assignment is rejected atomically with state/history
   unchanged.

5. **SC-004 — Live updates, history and stroke cancellation**
   **Starting conditions**: two painted placements (one prop and one environment part) sharing a
   layered definition with a live roughness/metallic range; a clean target for the ten-stroke
   sequence.
   **Steps/expected**: Edit a shared range and confirm both placements and brush feedback update by
   the next displayed frame without repainting. Compare the editor's live preview and normal scene
   playback of the same painted surface under identical lighting and confirm they agree. Paint a
   stroke (both Independent and Blend cases) and
   confirm brush feedback appears by the next frame. On an entirely unpainted environment layer, add a
   constant roughness binding to its shared definition and confirm the layer renders the bound value
   without another invalidation; remove the binding and confirm it returns to the original material.
   Perform ten strokes, ten undos and ten redos on the history target and confirm all four final values
   match the completed result exactly. Cancel a stroke after several visible draft frames and
   confirm stored samples and GPU texture match the pre-stroke state with no history/write.
   Immediately change a shader binding/assignment after that cancellation and confirm the rendered
   surface uses the restored authored paint, not the cancelled draft. Hold and
   retrace Independent and Blend strokes and confirm no compounding; confirm mid-stroke setting changes
   apply only to preview/next stroke.

6. **SC-005 — Registration, reuse, roles and legacy behaviour**
   **Starting conditions**: a format 11 project containing an existing Spec 127 texture-only scene
   (two placements with texture Blend channels), plus a painted prop and environment part using the
   new layered PBR definitions; no registered mark for the new local edits yet.
   **Steps/expected**: Paint the prop and environment part, register a scenario, edit a shared range
   and paint one new unregistered mark, duplicate a target and confirm the duplicate is independently
   editable before reopening, switch zones and reload a layer before reopening the project. Reopen
   the project and confirm registered samples, bindings and retained roles match the saved state;
   the unregistered mark and the unregistered duplicate are absent after reopen; the Spec 127
   texture-only scene has unchanged appearance and proportional replacement under both PBR and cel
   lighting. Remove a channel declaration, paint another Blend channel, restore it and confirm dormant
   Blend values participate while Independent values are untouched; save/reopen and confirm format 11
   round-trips dormant roles. Change only a prop/part assignment and confirm its live role metadata
   updates while registered metadata stays unchanged until re-registration; change a whole
   environment-layer shader assignment and confirm every inheriting part's live roles update (explicit
   overrides unchanged) in one undo step while registered metadata stays untouched; edit a shared
   definition and confirm affected live and registered roles update; undo restores both.
