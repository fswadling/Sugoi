# Editing and painting contract — Spec 128

## Creating a layered surface

Converting an imported or texture surface to `Use layered` must not require any project texture
resource to exist. An imported-base layered surface starts with no texture layers and one default
declared channel (the author edits its label/role and bindings); a texture-base conversion may retain
its base resource while layers remain optional. The SurfaceEditor first action succeeds with an
empty texture library, and its initial committed definition passes validation.

## Target channel resolution

For the selected unique visible opaque prop or environment part, resolve the effective shader
definition of every layered slot after inheritance and overrides. A target channel is reported with:

- the fixed channel identity (`Red`, `Green`, `Blue`, `Alpha`) and colour identity
- its role (`Blend` or `Independent`) — all declarations for the same channel across the target's
  slots must agree; conflicting declarations are a target error naming the conflicting slots and
  definitions
- each slot's declaration label (labels may differ between slots; names must be nonblank and unique
  within a definition, trimmed/case-insensitive)
- consumers: each slot's texture on the channel and each scalar setting binding that reads the
  channel, with setting range and zero/full endpoint choices (`OriginalMaterial` displayed when
  selected)
- whether the channel is used. Only channels with at least one consumer are offered as brush
  choices; declared-but-unused channels retain their samples and role but cannot be painted until a
  consumer returns.

The Inspect Paint section lists the target, each slot's label/definition, channels, roles, textures,
settings and endpoints. For a Blend channel it names the other Blend weights (including dormant
Blend channels) that can decrease during a stroke. For an Independent channel it shows the target
coverage control. The selected target's role vector includes retained roles for dormant channels.

## Brush state and controls

- `PaintBrush` retains radius (world metres), strength, hardness, channel, erase and adds
  `TargetCoverage` (`0..1`, default `1.0`).
- Settings are captured at stroke start and remain fixed for the stroke; mid-stroke edits update
  preview and apply from the next stroke.
- `TargetCoverage` is displayed and enabled only for an Independent selected channel; it is ignored
  by erase (erase always targets zero and does not change the selected target value). Blend channels
  show no target control.
- Brush settings persist between strokes in editor state and never create project writes or history
  entries.
- Existing radius shortcut (`[`/`]`), preview rings, active-stroke protection, Escape/selection/mode
  cancellation, Reset Paint, Retry Load and target occlusion rules remain unchanged.

## Sample arithmetic

For effective brush influence `s` in `[0,1]` at a sample, with stroke-start packed word `p` and the
target's captured role vector:

- **Blend paint**: `n_j = p_j * (1 − s)` for every channel with role Blend; `n_selected += s` if the
  selected channel is Blend. Independent bytes are unchanged. Quantise bytes; if independent
  rounding would make the sum of Blend bytes exceed 255, reduce only Blend bytes deterministically.
- **Blend erase**: `n_selected = p_selected * (1 − s)`; all other bytes unchanged.
- **Independent paint**: `n_selected = p_selected + s * (t − p_selected)` where `t = TargetCoverage`
  is the stroke-captured fraction; all other bytes (Blend and Independent) are unchanged.
- **Independent erase**: `n_selected = p_selected * (1 − s)`; all other bytes unchanged.
- All arithmetic is in float from stroke-start bytes before one quantisation; `s` uses the maximum
  influence reached at that sample this stroke (strength × falloff), so holding/retracing does not
  compound. Separate strokes start from the completed result.
- If the resulting packed word equals the previous word, no sample changed. A stroke with no changed
  sample creates no map/history entry and no write (including painting at the existing target value
  or zero strength).

## Roles, locks and cancellation

- A new map starts with the target's effective active roles for all channels (undeclared channels
  Blend); retained roles are updated when a role becomes active/dormant as specified in the
  authoring contract.
- Role changes are shared-definition/assignment edits, not brush strokes. An active stroke is
  cancelled before any library/assignment/scenario/target mutation (existing Spec 127 guard policy),
  so a draft never enters another command or a role validation.
- Validation of a proposed shared definition edit checks all affected live and registered targets
  before applying, using stored declarations, assignments, paint metadata and maps rather than
  requiring resident assets or loaded geometry (unloaded environment layers, inactive zones and
  registered scenarios included). Assignment edits check the affected live target and leave
  registered scenarios isolated. Checks cover:
  - declaration label/role validity, texture must be Blend, binding channel/range validity
  - target role agreement across slots
  - effective material membership: resident targets resolve material indices from the loaded
    submesh slice (inert overrides/unused whole assignments excluded), while unloaded/damaged/
    inactive targets conservatively treat every stored slot override and any non-overridden whole
    assignment as candidate effective uses; role-changing edits are rejected when candidates
    disagree and membership cannot be established, naming the target/channel and
    material-membership-unavailable reason
  - whole-environment-layer shader reassignment checks every inheriting part (explicit overrides
    unchanged; partial slot overrides resolved through effective slots) and rejects the entire
    assignment atomically if any affected part would become invalid
  - every affected stored sample's Blend budget under the proposed roles
  - registered targets outside the active zone are included for shared definition edits
  A role-changing edit (including Independent↔Blend or an assignment changing effective roles) must
  prove every affected sample remains valid; if a map is damaged/unreadable or metadata is missing,
  reject the role-changing edit with the target/channel and unavailable/damaged reason. Edits that do
  not change effective roles (label renames, binding endpoint/source edits) remain allowed when
  otherwise valid. Any failure leaves definitions, assignments, maps, history and persisted files
  unchanged and reports definition/channel/setting and placement identities.
- Shared definition edits update retained roles of affected live and registered uses as one
  undoable library edit; prop/part assignment changes update only that live target and capture/
  restore its role metadata with the assignment command; registered role metadata is preserved until
  registration, which captures the live state. Changing the shader assigned to an entire environment
  layer updates every affected inheriting part's live role metadata (explicit overrides unchanged;
  partial slot overrides resolved through effective slots), rejects the whole assignment if any
  inheriting part becomes invalid, captures/restores all changed live roles in one undo step and
  leaves registered metadata untouched.
- Removing the last declaration of a channel leaves bytes and role dormant. Dormant Blend channels
  participate in proportional replacement; dormant Independent channels are untouched by other
  strokes. Restoring the same role exposes remaining values. Accepted role changes preserve bytes;
  undo/redo restores the previous definition/roles with sample values untouched.
- Conversion Independent→Blend that would make any sample's combined Blend coverage exceed 100% is
  rejected across all uses and reports the channel and every conflicting placement (live and
  registered). A conversion at or below 100% succeeds without changing samples.
- Format 11 save/load preserves roles; damaged/unreadable paint remains recoverable via Retry Load
  or Reset Paint without silently rescaling/reinterpreting samples. Existing texture-only
  definitions remain all-Blend and behave as Spec 127.
- Assigning a PBR layered definition with active roughness/metallic bindings evaluates those
  bindings immediately, including when no paint map exists (zero coverage): constants and explicit
  zero endpoints apply at assignment, first stroke, undo of the first stroke and Reset Paint. The
  ordinary base technique shortcut is used only when the layered definition has no active parameter
  bindings (or is cel), where zero coverage is demonstrably equivalent. Preflight for shared edits,
  assignments (including whole-layer reassignment), undo/redo and external reload computes the
  proposed state's layered binding requirements, including newly introduced zero-coverage bindings
  and retained paint maps whose GPU paint texture was evicted or holds an outdated/draft map,
  stages missing or stale required paint textures from the proposed stored maps, verifies every
  required binding exists and represents the proposed map, rolls back staged resources on failure,
  and refuses the edit before commit if those bindings/resources cannot be prepared.
