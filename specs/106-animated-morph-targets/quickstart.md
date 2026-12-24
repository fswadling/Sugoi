# Quickstart — validating feature 106

Run from the Sugoi repository root. The final section records the implementation checks and remaining visual acceptance work.

## Prerequisites and baseline

Use the .NET 10 SDK, existing native and shader prerequisites in README.md, Python 3 and Blender with the updated single-file exporter installed. The background helper must register the repository copy itself. Use a clean test project for viewing. Preserve existing Akane and Shinji assets.

```sh
dotnet build Sugoi.fsproj
dotnet test test/Sugoi.Tests.fsproj
python3 -m unittest discover -s tools/tests -p 'test_*.py'
blender --background --factory-startup --disable-autoexec --python-exit-code 1 --python tools/tests/blender_morphs.py
```

For Flatpak substitute `flatpak run org.blender.Blender` for `blender` and use accessible absolute paths. The synthetic suite must work without private cast files. Check linked versus unrelated keys, a divergent frame, a cropped action, constant tracks, an invalid driver, correspondence failure and restoration of the original scene after success and failure.

## First playable export (US1, corrections only)

1. In a disposable prepared Akane file select the rig and all character meshes, including the body, face and accessories. Use the ordinary actions with exact names, excluding Desk variants. Enable meshes, skeleton, modifiers and morph sidecars. Export to a fresh directory as Akane.iqm using the Animations field below.
2. Keep the JSON and binary next to that IQM. Set the shell variable to the actual output directory.

```text
Akane | Idle,Akane | SitDown,Akane | SitIdle,Akane | StandUp
```

```sh
out="$HOME/Sugoi-validation/Akane"
python3 tools/morphs_to_sugoi.py "$out/morphs.json" "$out/Akane.iqm" --automatic-only -o "$out/akane.morphs"
python3 tools/tests/check_cast.py "$HOME/Sugoi-validation" specs/106-animated-morph-targets/seated-reference.csv --character Akane
```

Expect one automatic control and four members over 338 frames. Keep all five files for the comparison below. Use the actor as a non-player with exact prefixed names. The player movement system requests literal `Idle` and `Jog`, which this demonstration does not supply. Use the visual matrix for Akane only at this checkpoint. No manual morph selection is needed. Use the validation build below for the fixed-frame checks.

## Mixed export (after T026)

Use the same source files with a distinct output stem. Use this mixed manifest for the US4 cue checks.

```sh
out="$HOME/Sugoi-validation/Akane"
python3 tools/morphs_to_sugoi.py "$out/morphs.json" "$out/Akane.iqm" --list-morphs
python3 tools/morphs_to_sugoi.py "$out/morphs.json" "$out/Akane.iqm" --morphs Fcl_ALL_Joy,Fcl_EYE_Close -o "$out/akane-mixed.morphs"
```

Expect one automatic group with four members and two manual controls. Verify listed manual names before use. Pairing the JSON with the old game IQM must fail. Check eight total controls succeed and nine fail without removing corrections.

## Reference comparison

Supply artist-prepared copies in character subdirectories named Akane/Akane.blend, Rei/Rei.blend, Mari/Mari.blend and Natsuki/Natsuki.blend. Preserve action names and original ranges. Use separate fresh output directories. The checker must compare actual converted samples, never substitute CSV values for exported data.

```sh
root="$HOME/Sugoi-validation"
blender --background --factory-startup --disable-autoexec --python-exit-code 1 --python tools/tests/blender_morphs.py -- --cast "$root/prepared" "$root/export"
python3 tools/tests/check_cast.py "$root/export" specs/106-animated-morph-targets/seated-reference.csv
SUGOI_MORPH_FIXTURES="$root/export" dotnet test test/Sugoi.Tests.fsproj --filter FullyQualifiedName~ActorTests
```

In cast mode the helper exports and converts each matched set with --automatic-only. Under the export root use one directory per character, with the exact character name for the IQM stem and its lowercase form for the final manifest stem.

For both checks, read the exact IQM, morphs.json, morphs.bin, final .morphs and .morphs.bin. Verify file pairing, exact clip identity and frame offsets. For each row, resolve the exact character-prefixed ordinary action and local frame. Check the expected members below by object and key, then compare each intermediate member with the CSV and the runtime representative with the CSV within 0.0001. Check the final representative against its first intermediate member exactly at stored precision. Report maximum error and the first mismatch with actor, clip, frame and member. Reject missing, duplicate or extra seating members, missing evidence and incorrect output mappings. The CSV contains a shared expected weight and count, not independent per-member recordings.

| Actor | Expected object → key |
|---|---|
| Akane | Body → Akane seated skirt. Akane’s Waistcoat, Gold edging and Waistcoat buttons → Seated waistcoat on each |
| Rei | Body → Seated drape and Seated skirt clearance |
| Mari | Body → Seated drape |
| Natsuki | Body and Natsuki’s Waist jacket → Seated drape on each |

For named accessory objects above use the full exported prefix, for example `Akane | Gold edging` and `Natsuki | Waist jacket`. Resolve each key through its actual group. The opt-in test must require all files if the variable is set. Expect 1,352 unique matching samples within 0.0001, including 338 per character. Akane and Rei at source frame 27 of SitDown must read 0.513381 and 0.899808. Compare all linked members. A missing cast is an outstanding acceptance check.

For each automatic group, independently compare the expected object and mesh coverage, intermediate targets and converted ranges using the [geometry contract](contracts/morph-sidecar.md#geometry-coverage-before-publication). Match position and normal bytes after resolving offsets. In a disposable fixture remove only the Akane | Waistcoat buttons target, retaining all four member tracks and the expected coverage. Repack the remaining data and refresh offsets and digests so a generic file-integrity error cannot satisfy the test. Exercise both intermediate omission and staged-output omission. Expect a diagnostic identifying the group and buttons, no publication and no damage to previous valid files. Also check that the independent checker rejects the damaged final pair.

## Validation build

Use a disposable project and spawn the non-player test actor described below. For the visual matrix, run these commands from the repository root after T018.

```sh
dotnet build Sugoi.fsproj -c Debug -p:SugoiMorphValidation=true
dotnet run --project Sugoi.fsproj -c Debug --no-build
```

In editor mode select the actor and open **Animations**. Add the exact clip if necessary, give it full weight and zero the other clips. Set **Local IQM frame** on that row. The next pose update must show the requested frame and its sampled correction together. Check that a second actor stays unchanged. The selector must clamp input to 0 through frame count minus one and be disabled for empty clips. Opening the panel must preserve fractional positions. Confirm that a normal Debug rebuild without the property and a Release build even with the property omit the selector.

## Visual comparison matrix

Use ordinary full-range actions. Numbers are one-based source frames. Subtract one for local IQM indices. Intermediate frames minimize distance from weight 0.5 in the reference file.

| Actor | Idle | SitDown | SitIdle | StandUp | Inspect closely |
|---|---:|---:|---:|---:|---|
| Akane | 1 | 27 | 49 | 46 | Hem, trim, brass buttons and skirt |
| Rei | 1 | 25 | 49 | 48 | Sleeves, cuffs and skirt |
| Mari | 1 | 20 | 49 | 53 | Skirt, legs and hoodie |
| Natsuki | 1 | 22 | 49 | 51 | Skirt, legs and tied jacket |

For each sample, set a single clip at full influence. For visual checks, leave Sugoi in editor mode to freeze playback and sway. Use the [validation build](#validation-build) selector. For example, Akane’s full-range SitDown at Blender source frame 27 uses local IQM frame 26 and should read 0.513381 within 0.0001. For a cropped clip, subtract its actual first source frame instead. Match the source and game views in actor coordinates. Aim at the posed hips, with zero elevation and roll, at front, actor’s right and rear (0°, 90°, 180°). Use a square 1024-pixel view, 60° vertical field of view (Sugoi’s default) and 2 m distance in both. Disable secondary motion for the comparison. Capture the same views after starting export at Idle 1 and SitIdle 49. Record actor, starting pose, action, frame and view for each pair. Fail SC-002 on any new visible defect listed there. Keep test images outside production assets.

## Editor and gameplay

In a disposable project add a uniquely named test actor with matching Model, Morphs and Textures paths following README.md. Include the exported albedo textures. Run `dotnet run --project Sugoi.fsproj` and spawn two non-player instances. Use the mixed manifest for expression tests after US4. Use the exact exported clip names and existing weight controls. For exact timing, exercise the device-free pose tests. Ordinary builds have no new restart or seek control. Use the validation build for the matrix.

- Inspect the outline and surface using the matrix above.
- A 3-to-1 Idle to SitIdle blend gives 0.25. Equal contributions give 0.5 even when paused. A held zero-weight clip continues moving. For Akane’s full-range SitDown, restore its influence at Blender source frame 27 (local IQM frame 26) and verify the same 0.513381 sample. Removing all contributions clears the correction. The other instance stays independent.
- Set Joy to 0.5, crossfade to eye closure and check the seated weight stays unchanged. Automatic controls are read-only and absent from cue choices. Load a stale crossfade with one automatic endpoint. Expect a diagnostic and no partial write.
- Confirm existing v1 Akane, Shinji and a no-sidecar fixture remain usable alongside a broken test asset. Check the warmed allocation assertion over 1,000 updates. Record command results, maximum weight error, visual differences and any unrun checks.

## Implementation checks

Baseline build succeeded with the local .NET 10 SDK and cached NuGet packages. All 769 existing tests passed. The system SDK lacked the .NET 10 targeting packs and VSTest needed local socket access.

### Automated results

- The initial implementation passed 782 .NET tests with the cast enabled. The standing-start run also passed all 53 ActorTests. Both checked-in manual assets loaded through the device-free compatibility tests. The mixed pose and 48-byte packing test passed 1,000 warmed updates without managed allocations.
- Debug validation and Release builds succeeded. The selector appeared in the opt-in Debug assembly only. Direct frame-edit checks preserved a fractional frame without edits and clamped edits to 0 and 71 for a 72-frame clip.
- Blender 5.1 background fixtures passed, including split materials, thickness, subdivision, mask, direct and linked tracks, cropped and Desk actions, invalid bindings, permutation, rollback and reconstruction within 0.1 mm. The legacy action accessor was exercised with a test double. An older Blender application was not available.
- The initial 11 Python tests passed with SUGOI_MORPH_FIXTURES set. The Akane test removes just the buttons, repacks offsets and refreshes hashes. Both source validation and staged readback detect the omission and keep the prior outputs. Mixed Akane conversion preserved one automatic group before Fcl_ALL_Joy and Fcl_EYE_Close.

| Actor | Rows per starting pose | Linked members | Maximum absolute error |
|---|---:|---:|---:|
| Akane | 338 | 4 | 0.0000004374 |
| Rei | 338 | 2 | 0.0000003888 |
| Mari | 338 | 1 | 0.0000004948 |
| Natsuki | 338 | 2 | 0.0000004814 |

The cast helper defaults to Idle 1. Append `--seated` after the two directory arguments to start from SitIdle 49 in a separate output directory. Each run matched all 1,352 reference rows. Both produced identical packed correction binaries. Akane, Mari and Natsuki produced identical IQMs. Rei's lapel mesh split one vertex differently between adjacent materials. Per-material triangle positions and skeletal animation matched. Keep each manifest with its own IQM.

### Outstanding acceptance

The cast runs used the available source projects in background Blender without saving or baking them. These are numeric fixtures. Rei, Mari and Natsuki still need artist-prepared copies with permanent adjustments baked for a valid fitted-surface comparison. The Akane non-player demo, manual editor and gameplay walkthrough, and matched front, side and rear surface and outline inspections were not run. Visual acceptance remains open for all actors. Do not treat the numeric results as evidence of clipping-free rendering.

### Phase 8 verification

Fresh Idle-start exports with per-target evidence passed all 1,352 comparisons with the same maximum errors shown above. The cast-enabled run passed 783 .NET tests and 14 Python tests. Blender 5.1 verified both normals on a folded sharp seam and restored rig and key slots on success and failure, including originally unassigned slots. Re-export older v2 intermediates before converting. Existing runtime pairs and v1 assets need no migration.

The timed Smile/Blink test verified both manual weights and the automatic fit within 0.0001 at each sampled update, including a paused tick and reversal during SitIdle. T045 remains open for its live walkthrough. T044 and the corresponding original visual checks remain outstanding. The prior two-start comparison predates Phase 8.

### Phase 9 verification

T046–T048 passed the converter and background Blender 5.1 regression suites. With the fresh standing-start cast and mixed Akane export enabled, 15 Python tests and 784 .NET tests passed. To exercise the real mixed asset in the gameplay cue test, set `SUGOI_MIXED_AKANE` to the directory containing Akane.iqm, akane-mixed.morphs and its binary, and set `SUGOI_MORPH_FIXTURES` to the parent cast directory before running the suite.

The device-free gameplay test checked these values to 0.0001 using the real IQM and sidecar. The test uses the existing Aiko actor fixture as the host for Akane's model.

| Update | Joy | Eye closure | Automatic fit |
|---|---:|---:|---:|
| SitDown local 26, playing and paused | 0.5 | 0 | 0.513381 |
| SitIdle local 48, halfway and paused | 0.25 | 0.5 | 1 |
| Reverse fade at interruption | 0.25 | 0.5 | 1 |
| Resumed, one second later | 0.5 | 0.25 | 1 |
| Completed reversal and rejected stale cue | 0.75 | 0 | 1 |
| StandUp endpoint | 0.75 | 0 | 0 |

T049 and T050 remain open. Artist-prepared copies for the fitted comparison were unavailable. These headless checks do not verify rendered surfaces, outlines or the interactive editor walkthrough.

### Phase 10 verification

All 790 .NET tests passed with the standing-start cast and mixed Akane fixtures enabled. The six new regression cases failed before the fix. The asset scan reported the stale pair and downgraded manifest independently. The checked-in v1 Akane and Shinji fixtures still resolved. Repeating the version-only change in memory on the exported Akane manifest rejected IqmSha256 under v1 and retained automatic waistcoat playback under v2.

### Phase 11 verification

The 13 new runtime cases failed before the fix. All 803 .NET tests passed separately with the standing-start and seated-start cast fixtures, using the standing-start mixed Akane asset for the cue test. Coverage includes absent zero-valued fields, duplicate keys in either order, conditional normal offsets, isolated diagnostics and genuine v1 compatibility.

All 17 Python tests passed with the standing-start fixtures. Raw JSON with duplicate version, position offset or track offset keys failed during listing and conversion with the file and key identified. Neither existing output changed. Repeating a key in separate records remained valid.

These checks used existing export files. The fitted visual matrix and live editor walkthrough remain open.

## Acceptance update 2026-12-24

At checkout 2aad083 with local editor changes, the Debug test binaries passed 861 tests with both fixture variables set to the standing cast and its mixed Akane directory. Python passed 30 tests. Blender 5.1 passed the fixture suite after correcting the overflow diagnostic to identify each owner and key. Both archived phase 9 exports passed check_cast.py again (1,352 samples each, worst absolute error 4.94761e-7 on Mari).

The offscreen Debug ActorRender run on Iris Xe used the four ordinary clips, frames in the visual matrix, a hip-centred 60° camera at 2 m, 1024² RGBA and frozen simulation. All 48 front, side and rear pairs were byte-identical between starts with cel and outline enabled together, including Rei despite the known vertex split. Local evidence under ~/Documents/Codex/morph-acceptance includes visual.fsx, overview.jpg and {standing,seated}/Actor-Clip-view.rgba.

T019/T027/T039 remain open. Direct image extraction loses material colours on the waistcoat, hoodie and other garments. These images establish start-pose repeatability only. The artist-reference comparison and the validation editor and gameplay walkthrough with correct albedos remain outstanding. T045 also needs live mixed Akane values. The automated mixed fixture passed, but the MCP exposes no frame stepping or playback capture. No production actors were replaced.

### Fitted visual comparison, 2026-12-24

This supersedes the missing-colour trial above. Blender 5.1 rendered the original files with neutral lighting and a second base-colour pass to expose shadowed details. Staged exports used individual material textures including solid colours. For Mari only, the in-memory copy baked Open Collar, Slim sleeves, Hood neckline and Inside hoodie into the base before export. For Rei, the current source also has 18 animated facial controls, so a disposable copy excluded face keys for the correction-only test. No source files or production assets were saved.

The offscreen Debug renderer drew the cel and outline passes together using the frames and camera in the visual matrix. Both starting poses passed check_cast.py for all 1,352 rows each (maximum absolute error 4.95e-7). All 48 corresponding pairs of Sugoi RGBA images were byte-identical. I reviewed all 48 distinct views against Blender. No new garment gaps, leg intersections through skirt surfaces, displaced buttons or detached trim were apparent at these frames.

| Actor | Findings across the four poses and three views |
|---|---|
| Akane | Buttons, gold edging and skirt band track the garment. The small white sliver under the seated waistcoat is also in Blender. |
| Rei | Cuffs, blazer hem and skirt retain their source silhouettes. |
| Mari | The prepared hoodie and headphones match the source fit. The seated shirt opening is present in Blender. The hoodie is darker in Sugoi. |
| Natsuki | The tied jacket follows the skirt through the transitions. Skin appears brighter in Sugoi. |

Local evidence under ~/Documents/Codex/morph-acceptance includes Comparison.html, Seated.png, verified.log and validated1/validated2. The viewer shows one representative of each identical pair. Base-colour inspection ignores alpha, so use the Cycles option for transparency. The comparison addresses geometry at the sampled frames. It does not certify colour parity, intervening frames or the live validation selector. The live validation below completes the editor and cue checks.

### Live validation 2026-12-24

T019, T027, T039 and T045 passed in a disposable copy of the 2aad083 working tree including local editor changes. Two SDL/ImGui Debug sessions used SugoiMorphValidation=true and the two prepared export sets. Each ran 218 frames with six non-player instances, including a second independent Akane and a mixed Akane with Joy and Eye Close. The automation selected actors and supplied frame edits immediately after the Inspector drag widget in a temporary build. The production validation function, gameplay loop, cue engine and renderer processed the edits. This checks the selector path without testing physical mouse input. No instrumentation was applied to the user's editor. Assembly inspection found the selector in validation Debug only. Ordinary Debug and Release with the flag omitted it. Both sets passed 233 opt-in ActorTests/CueTests each.

The 16 preview selections per start returned Idle 0, SitIdle 1 and the following intermediate corrections on the next pose update. Each listed pair gives local SitDown and StandUp frames.

| Actor | Local frames | Correction on both |
|---|---|---:|
| Akane | 26, 45 | 0.513381 |
| Rei | 24, 47 | 0.509054 |
| Mari | 19, 52 | 0.514877 |
| Natsuki | 21, 50 | 0.500000 |

The control instance stayed at zero. The mixed instance used 24 Hz simulation ticks. Each run passed 559 comparisons against the source CSV and expected fades, with maximum absolute discrepancy 3.34e-7 or less at six logged decimal places.

| Update | State | Joy | Eye Close | Fit |
|---:|---|---:|---:|---:|
| 38–39 | SitDown 26, then pause | 0.50 | 0 | 0.513381 |
| 40 | SitIdle, start four-second fade | 0.50 | 0 | 1 |
| 88–90 | Halfway, pause and reverse from current weights | 0.25 | 0.50 | 1 |
| 114 | One second after resuming | 0.50 | 0.25 | 1 |
| 138 | Reverse fade finished | 0.75 | 0 | 1 |
| 184 | StandUp 45 | 0.75 | 0 | 0.513381 |
| 210–211 | StandUp 71, then invalid automatic endpoint | 0.75 | 0 | 0 |

The stale cue reported no manual morph named Seated waistcoat and left both values intact. Idle to SitIdle ratios of 3:1 and 1:1 returned 0.25 and 0.5. The zero-weight clip advanced from frame 0 to 1. Reactivation at 26 produced 0.513381 immediately and removal cleared the correction. Both sessions shut down cleanly. Evidence lives under ~/Documents/Codex/morph-acceptance/audit in live1.log, live2.log, check_live.py, regression.log and test{1,2}.log.
