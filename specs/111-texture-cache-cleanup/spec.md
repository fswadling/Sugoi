# Feature Specification: Stale texture cache cleanup

**Feature Branch**: `main` (feature directory `111-texture-cache-cleanup`)

**Created**: 2026-12-26

**Status**: Draft

**Input**: User description: "Clean up stale texture caches of assets that have been deleted — no maximum cache-size cap, and no hot asset loading."

## Clarifications

### Session 2026-12-26

- Q: When an asset is removed from a project, which cached textures should automatic cleanup remove? → A: Remove entries whose source image is missing under the active project, plus entries for superseded revisions of existing sources; leave entries for present-but-unreferenced images alone.
- Q: When should stale cache cleanup run relative to project startup? → A: Run synchronously during project load, before the project is usable, so cleanup is complete before any texture work starts.
- Q: How should cleanup handle existing cache entries created before source attribution was recorded, which cannot be matched to a source image? → A: Remove all unattributable entries on the first cleanup pass; rebuild them on demand as textures are used.
- Q: How should startup cleanup verify whether an existing source image still matches the content revision recorded in its cache entry? → A: Use stored source size and modification time as a fast path; when either differs, compare content to distinguish a real edit from a touch. An edit preserving both size and modification time may leave an unused stale entry, which is never served.

## User Scenarios & Testing *(mandatory)*

### User Story 1 - Reclaim disk space from deleted assets automatically (Priority: P1)

As a developer or artist working with Sugoi projects on ordinary disks, I want derived texture cache entries for source images that have been deleted from the current project to be removed automatically, so old assets stop consuming disk space without requiring me to manually clear a shared cache directory.

**Why this priority**: The derived texture cache makes startup fast, but it is also a large duplicate of compressed texture data. Removing deleted assets' cache entries is the primary value and a standalone, testable improvement that needs no maximum-size policy.

**Independent Test**: Create a temporary project asset tree and texture cache containing entries for existing and deleted source images, load the project, and verify the deleted entries are gone while the existing entries remain usable as cache hits on the next texture preparation.

**Acceptance Scenarios**:

1. **Given** cache entries derived from source images that no longer exist in the active project, **When** the project loads, **Then** those entries are removed from the cache and their reclaimed disk space is reported.
2. **Given** cache entries derived from source images that still exist and are unchanged in the active project, **When** cleanup runs, **Then** those entries remain and a subsequent load reuses them without re-encoding.
3. **Given** a source image whose content has changed and whose size or modification time changes, **When** cleanup runs, **Then** cache entries for its previous content revision are removed, while entries for the current revision are retained.
4. **Given** a source image whose timestamp changes without changing its content, **When** cleanup runs, **Then** its current cache entry is retained.
5. **Given** cache entries whose recorded sources belong to another project, or to a location currently unavailable outside the active project, **When** cleanup runs for the active project, **Then** those entries are not removed.
6. **Given** cache entries created before source attribution was recorded, **When** cleanup runs, **Then** those unattributable entries are treated as stale and removed once.

---

### User Story 2 - Cleanup is safe, bounded work with no arbitrary cap (Priority: P2)

As a user loading a project, I want stale cleanup to be safe around active texture preparation and existing caches, and to remove entries only for the reasons defined here — so cleanup never breaks a running load or throws away useful cached work merely because the cache is large or old.

**Why this priority**: The cache is derived data, but losing the wrong entries causes long cold-start re-encoding; deleting live/temporary files during preparation can corrupt a load. The behaviour must be predictable and observable.

**Independent Test**: Run cleanup against missing/corrupt cache files, concurrent or orphaned temporary files, a cache larger than any fixed size, and a second cleanup pass with no changes; verify safety, preservation and idempotence.

**Acceptance Scenarios**:

1. **Given** a cache directory that does not exist or contains corrupt/truncated entries, **When** cleanup runs, **Then** cleanup completes without preventing project load and removes or ignores the unusable entries.
2. **Given** an in-progress texture preparation or a recently written cache entry, **When** cleanup runs, **Then** the active entry is never deleted and cleanup does not disturb the running load.
3. **Given** a cache containing many valid entries, regardless of its total size or entry ages, **When** cleanup runs, **Then** no valid entry is removed solely because of total size, entry count or age.
4. **Given** no stale entries exist, **When** cleanup runs again, **Then** it removes nothing and reports zero reclaim.
5. **Given** cleanup removes entries, **When** it finishes, **Then** its report states the number of entries removed and bytes reclaimed, and no source asset is modified.

---

### Edge Cases

- The cache directory is missing or empty: cleanup is a no-op and reports no error.
- A cache entry is truncated, corrupt, or has an unreadable version/source attribution: it is treated as stale and removed, never a load failure.
- An in-progress write exists as a temporary file: it is ignored while current and treated as abandoned if stale; it is never mistaken for a valid cache entry.
- A completed cache entry is being read by another process: cleanup never rewrites a final entry in place; deletion is atomic where supported, and a blocked deletion is reported and the entry retained.
- A source image exists but is currently unreadable: cleanup conservatively retains its entries rather than deleting based on an unreadable check.
- A project or its asset directory has moved: entries whose recorded source is outside the active project tree are left untouched.
- Multiple interpretations (for example display, numeric and normal uses) of the same current source: all current-revision entries for the source are retained together; all superseded-revision entries are removed together.
- A cache entry's recorded source path is present in the active project but the entry names a source that is not an image, or malformed attribution: treat as unattributable stale and remove.
- A source image edit that preserves both its size and modification time: cleanup's fast path may leave the old entry unused; it is never served because lookup uses the current content identity, and the entry is removed when the source metadata next changes.
- Cleanup is interrupted partway through: a later cleanup completes the remaining removals without corrupting current entries.

## Requirements *(mandatory)*

### Functional Requirements

- **FR-001**: Sugoi MUST associate every derived texture cache entry with the source image identity (canonical source location within the active project), the source content revision/identity (not merely timestamps), and the material interpretation/role class the cached texture represents, so cleanup can decide whether the entry is current.
- **FR-002**: Before asset loading or texture preparation begins during project load, Sugoi MUST automatically remove cache entries whose recorded source image no longer exists in the active project's asset tree, and MUST complete cleanup before the project becomes usable.
- **FR-003**: Sugoi MUST remove cache entries whose recorded source content revision no longer matches the current content of that source image in the active project. Cleanup MUST use stored source size and modification time as a fast path and compare source content when either differs; an edit that preserves both size and modification time may leave an unused stale entry until the metadata next changes, but stale content MUST never be served.
- **FR-004**: Sugoi MUST retain cache entries whose recorded source image still exists in the active project and whose content matches the recorded revision, for every interpretation whose source matches; touching a file without changing its contents MUST NOT invalidate its cache entry.
- **FR-005**: Cleanup MUST be scoped to cache entries whose recorded source belongs to the active project's asset tree. Entries recorded for sources outside that tree, including other projects and currently unavailable external locations, MUST be preserved. When a source's state cannot be verified because it is unreadable, cleanup MUST retain its entries rather than delete them.
- **FR-006**: Cache entries with missing or unreadable source attribution, including entries created before source attribution existed, MUST be treated as stale and removed during cleanup, rather than remaining permanently unmanaged.
- **FR-007**: Cleanup MUST NOT enforce a maximum cache size, entry count or age limit: valid current entries MUST NOT be removed solely because the cache is large or old. Only entries meeting the stale criteria in FR-002, FR-003, FR-005 and FR-006 are eligible for removal.
- **FR-008**: Cleanup MUST run before this process's texture preparation begins, MUST NOT delete cache entries currently being written or corrupt entries currently being read by another process (blocked deletions are reported and retained), MUST tolerate a missing/corrupt cache directory or files, and MUST NOT prevent project load when cleanup fails. Cleanup problems MUST be reported through the existing diagnostics/log surface.
- **FR-009**: Cleanup MUST be idempotent: running it again with no source or cache changes MUST remove nothing and MUST NOT invalidate any retained entry.
- **FR-010**: Cleanup MUST report the number of cache entries removed and the bytes reclaimed (including zero entries and zero bytes on a no-change pass) through the existing diagnostics/log surface; it MUST NOT modify source assets.
- **FR-011**: Cleanup MUST NOT load textures into GPU memory, decode source images, or re-encode textures as part of determining staleness; checking source metadata and, when it differs, comparing source content is sufficient.
- **FR-012**: Cleanup MUST NOT remove a cache entry for a source image that still exists in the active project merely because no current asset references it; reference-based orphan detection is outside this feature (see Assumptions).

### Key Entities

- **Cached texture representation**: A derived, reusable compressed texture payload stored on disk for one source image, its content revision and one material interpretation. It records enough source attribution to be validated and reclaimed when stale.
- **Active project asset tree**: The source asset tree of the currently loaded project; only caches whose recorded source falls within this tree are candidates for cleanup.
- **Stale cache entry**: An entry whose recorded source image is missing from the active project, whose recorded content revision is superseded, or whose source attribution is missing/unreadable.
- **Cleanup report**: The count of entries removed and bytes reclaimed by one cleanup pass, reported through existing diagnostics/log output.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: For a project containing both current and deleted source images, one cleanup pass removes 100% of cache entries derived from deleted sources under the active project and 0% of entries derived from current unchanged sources; retained entries continue to serve cache hits without recompression.
- **SC-002**: After editing a source image so that its size or modification time changes and running cleanup, exactly the superseded-revision cache entries for that source are removed and all current-revision entries for its interpretations are retained or rebuilt without stale entries remaining.
- **SC-003**: Across cleanup scenarios involving another project, an unavailable external location or an unreadable source image, 0 cache entries for those sources are removed.
- **SC-004**: Cleanup of a cache containing 1,000 entries performs no texture decode or encode, completes within 5 seconds on the reference desktop, and removes only eligible entries.
- **SC-005**: Cleanup completes without failing project load on missing/corrupt cache files, concurrent preparation, or an interrupted prior cleanup; a second pass with no changes reports zero entries removed and zero bytes reclaimed.
- **SC-006**: In all cleanup scenarios, the reported removed-entry count and reclaimed bytes match the entries actually removed, and no source asset file is modified.

## Assumptions

- Cleanup runs automatically and synchronously once during project load, before asset loading/texture preparation begins and before the project becomes usable; no new settings UI or explicit maintenance command is required for the baseline feature.
- The texture cache can remain a user-level shared directory (or a user-overridden location); cleanup uses recorded source attribution and the active project asset tree rather than assuming the cache belongs to one project.
- No maximum total cache size, entry count or age policy is desired; projects may grow without a fixed cache budget, and cleanup is lifecycle-based (missing/superseded/unattributable entries only).
- Hot adding, removing or reloading assets in a running session is explicitly out of scope; this feature only cleans existing derived cache entries during project loading.
- Source-based cleanup does not detect a manifest deletion that leaves all source images physically present and still readable; reference-based orphan detection is out of scope and may be considered separately.
- Existing cache entries created before source attribution existed cannot be validated; one-time removal of those entries (and the resulting re-encoding on next use) is accepted.
- Source assets, manifests, models and user-authored data are never modified by cleanup; the cache remains derived and safe to delete.
- Cleanup runs before this process's texture preparation starts; concurrent processes sharing the cache rely on unique temporary files, atomic rename and reported/retained blocked deletions rather than a cross-process lock.
