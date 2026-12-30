# Contract · Manifest and Inspector

## Format 6

Keep the project root and inline S-syntax. Replace LayerSettingsDto.Panes with PartSurfaces. Each entry contains the part key and Assignments. Standalone PropDto carries Surfaces of the same assignment shape. Encode empty assignments as Whole None and Slots [], and empty PartSurfaces as []. Part snapshots carry empty Surfaces. Reject conflicting ownership. Remove legacy pane omission handling while preserving the unrelated PartMotions omission rule.

Example assignment value for a cel door with a PBR fading glass override on source material 3:

```text
[[Whole [Some [[Lighting Cel] [Surface Imported]]]]
 [Slots
  [[[MaterialIndex 3]
    [Value
     [[Lighting Pbr]
      [Surface [WindowFade Imported [[X 0] [Y -1] [Z 0]]]]]]]]]]
```

The local inside vector is finite with squared length greater than 1e-12, as in spec 120. Keep the existing suggestion and flip behaviour. Distances stay fixed. Finish remains optional imported material data. An explicit Imported leaf never requests a fade.

- Serialize slots in ascending index order. Validate duplicate indices and part keys before building any lookup. Index −1 denotes an actual unmaterialed primitive. Reject values below −1. Resolve every slot key — including −1 — against the submeshes in the target slice whose source material index equals the key; never match a key outside the target slice.
- Decode and validate in context. For an unknown union case that fails before typed conversion, retain source position and identify the owning assignment by walking its enclosing symbols on the error path. Include scenario, zone, owner, slot or Whole, expression path and reason where applicable. Reject unsupported versions explicitly.
- Missing part or slot after import remains authored, unbound and diagnosed. Recheck on source change. Never silently redirect by display name or similar range. Reject a known incompatible new edit. If a source becomes incompatible, preserve the assignment, report the conflict and suppress the unsupported operation on that target until repaired.
- Update bundled data directly. For each old pane key place WindowFade over Imported with Pbr on the whole part using its exact inside direction. Preserve unrelated scenarios, transforms, motions and cues. No runtime legacy reader or named library.

## Inspector and history

Offer one tree for standalone props and linked or editable layer parts. A linked source remains read-only while placement settings are editable. Show Whole and distinct source slots used by this target, current effective lighting, and the origin of inherited values. Expose unresolved entries for diagnosis and removal even when a slot disappears.

1. Creating an override copies the effective value, retaining only operations applicable to that slot. Clearing an override reveals the next scope. Clearing Whole leaves explicit slots intact.
2. Render the expression by visiting each node and its input recursively. A leaf shows Imported. Wrap the selected input with an allowed modifier, expand its child, edit direction or flip it. Removing the wrapper promotes the child. Lighting is independent. Explain disabled or invalid operations, including a second fade.
3. Scope control identifiers and drafts to placement, generation, scope, index and node path. Cancel stale drafts on selection change, history traversal or layer replacement. Revalidate on commit. Never hold a live slot reference across frames.
4. Discrete actions commit immediately. Continuous interaction commits once on deactivation. Invalid or unchanged values create no command. Successful commit, undo and redo refresh the view and use normal project dirty tracking.
5. Use LayerSettingsSet for part changes, with fresh arrays. Add PropSurfacesSet with zone, stable entity reference and before/after values to command routing, apply and revert. Route all three directions through the same zone setters. Preserve unrelated settings and active motion.

**Acceptance** — Stories 2 and 3, FR-002–004, FR-008, FR-011–012, SC-002–003 and SC-006.
