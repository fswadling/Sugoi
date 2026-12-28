# Authoring notes — Midori School window fade (spec 120)

This file records the authored `LayerSettings.Panes` list in `project.manifest` and the
review of excluded surfaces, per `research.md` D10 and `contracts/editor-authoring.md`.

## Selection criteria

- Select only placed parts whose submesh range contains a runtime-effective `Gltf.Blend` glass
  submesh (classified by the spec 116 `effectiveAlphaMode` rule) and whose glass bounds a room or the
  pool clubhouse (room-facing window or glazed door pane).

- Inside directions are pane-local unit vectors, oriented toward the owning room interior
  (the same geometry rule `EnvironmentLayer.proposeInsideDirection` uses, evaluated against the room
  the pane bounds rather than the whole-school bounds for the shared shell).

- Excluded: effective-opaque `corridor_wall02_1*`/`wall02_1` and other opaque/mask surfaces,
  `Smoke glass`/`Tinted windows`, pool water (`pool01_water.001`), pool fence/gate pieces
  (`fence01_*`, `fence01_lock_1.001`), cabinets/wagons/weighing machines/clocks/plants/basketball
  hoops/equipment, and non-room-facing shell doors/windows (corridor end windows and doors into
  unmodelled/upper-floor spaces).

- Classroom `clock01_1` (decorative clock glass), Art Room cabinet doors
  (`cabinet01_1_door*`), and School Library plants (`plant01_*`) are excluded.

- Non-room shell panes left unselected: `door03_1_door.002`,
  `window01_2_win1.002`, `window01_2_win2.002`, `window01_2_win1.003`, `window01_2_win2.003`,
  `door01_door1.002`, `door01_door2.002`, `door01_door1.003`, `door01_door2.003`,
  `door01_door1.004`, `door01_door2.004`.

- Gymnasium, Infirmary, School Restrooms and Midori Pool layer assets have no own
  room-facing blended panes (only equipment/cabinet/water surfaces); their room panes live in the
  `midorischool` shell list below. Midori Pool only adds the pool clubhouse panes.


## Midori School (`midorischool`) — 161 selected panes

| Part | Submesh range | Inside (local) |
|------|---------------|----------------|
| `door02_win4_1.001` | 204..205 | (0, -1, 0) |
| `door02_win4.001` | 206..207 | (0, -1, 0) |
| `door02_win3_1.001` | 208..209 | (0, -1, 0) |
| `door02_win3.001` | 210..211 | (0, -1, 0) |
| `door02_win2_3.001` | 212..213 | (0, -1, 0) |
| `door02_win2_2.001` | 214..215 | (0, -1, 0) |
| `door02_win2_1.001` | 216..217 | (0, -1, 0) |
| `door02_win2.001` | 216..217 | (0, -1, 0) |
| `door02_win1_3.001` | 218..219 | (0, -1, 0) |
| `door02_win1_2.001` | 220..221 | (0, -1, 0) |
| `door02_win1_1.001` | 222..223 | (0, -1, 0) |
| `door02_win1.001` | 222..223 | (0, -1, 0) |
| `door02_door2_2.001` | 227..228 | (0, -1, 0) |
| `door02_door2_1.001` | 229..230 | (0, -1, 0) |
| `door02_door2.001` | 229..230 | (0, -1, 0) |
| `door02_door1_2.001` | 231..232 | (0, -1, 0) |
| `door02_door1_1.001` | 233..234 | (0, -1, 0) |
| `door02_door1.001` | 233..234 | (0, -1, 0) |
| `door01_win6_1.001` | 237..238 | (0, -1, 0) |
| `door01_win6.001` | 239..240 | (0, -1, 0) |
| `door01_win5_1.001` | 241..242 | (0, -1, 0) |
| `door01_win5.001` | 243..244 | (0, -1, 0) |
| `door01_win4_1.001` | 245..246 | (0, -1, 0) |
| `door01_win4.001` | 247..248 | (0, -1, 0) |
| `door01_win3_1.001` | 249..250 | (0, -1, 0) |
| `door01_win3.001` | 251..252 | (0, -1, 0) |
| `door01_win2_1.001` | 253..254 | (0, -1, 0) |
| `door01_win2.001` | 255..256 | (0, -1, 0) |
| `door01_win1_1.001` | 257..258 | (0, -1, 0) |
| `door01_win1.001` | 259..260 | (0, -1, 0) |
| `door01_2_1.001` | 263..264 | (0, -1, 0) |
| `door01_2.001` | 265..266 | (0, -1, 0) |
| `door01_1_1.001` | 267..268 | (0, -1, 0) |
| `door01_1.001` | 269..270 | (0, -1, 0) |
| `door01_win4_1.003` | 273..274 | (0, -1, 0) |
| `door01_win4.003` | 275..276 | (0, -1, 0) |
| `door01_win3_1.003` | 277..278 | (0, -1, 0) |
| `door01_win3.003` | 279..280 | (0, -1, 0) |
| `door01_win2_1.003` | 281..282 | (0, -1, 0) |
| `door01_win2.003` | 283..284 | (0, -1, 0) |
| `door01_win1_1.003` | 285..286 | (0, -1, 0) |
| `door01_win1.003` | 287..288 | (0, -1, 0) |
| `door01_door2.001` | 291..292 | (0, -1, 0) |
| `door01_door1.001` | 293..294 | (0, -1, 0) |
| `door01_door.001` | 295..296 | (0, 1, 0) |
| `door01_2_door.001` | 300..301 | (0, -1, 0) |
| `door01_1_door.001` | 303..304 | (0, -1, 0) |
| `door2.005` | 306..307 | (0, -1, 0) |
| `door1.005` | 308..309 | (0, 1, 0) |
| `window01_8_3.001` | 310..311 | (0, 1, 0) |
| `window01_8_2.001` | 310..311 | (0, 1, 0) |
| `window01_8_1.001` | 310..311 | (0, 1, 0) |
| `window01_8.001` | 310..311 | (0, 1, 0) |
| `window01_7_3.001` | 312..313 | (0, 1, 0) |
| `window01_7_2.001` | 312..313 | (0, 1, 0) |
| `window01_7_1.001` | 312..313 | (0, 1, 0) |
| `window01_7.001` | 312..313 | (0, 1, 0) |
| `window01_6_3.001` | 314..315 | (0, 1, 0) |
| `window01_6_2.001` | 314..315 | (0, 1, 0) |
| `window01_6_1.001` | 314..315 | (0, 1, 0) |
| `window01_6.001` | 314..315 | (0, 1, 0) |
| `window01_5_3.001` | 316..317 | (0, 1, 0) |
| `window01_5_2.001` | 316..317 | (0, 1, 0) |
| `window01_5_1.001` | 316..317 | (0, 1, 0) |
| `window01_5.001` | 316..317 | (0, 1, 0) |
| `window01_4_3.001` | 318..319 | (0, 1, 0) |
| `window01_4_2.001` | 318..319 | (0, 1, 0) |
| `window01_4_1.001` | 318..319 | (0, 1, 0) |
| `window01_4.003` | 318..319 | (0, 1, 0) |
| `window01_3_3.001` | 321..322 | (0, 1, 0) |
| `window01_3_2.001` | 321..322 | (0, 1, 0) |
| `window01_3_1.001` | 321..322 | (0, 1, 0) |
| `window01_3.003` | 321..322 | (0, 1, 0) |
| `window01_2_3.001` | 323..324 | (0, 1, 0) |
| `window01_2_2.001` | 323..324 | (0, 1, 0) |
| `window01_2_1.001` | 323..324 | (0, 1, 0) |
| `window01_2.003` | 323..324 | (0, 1, 0) |
| `window01_1_3.001` | 325..326 | (0, 1, 0) |
| `window01_1_2.001` | 325..326 | (0, 1, 0) |
| `window01_1_1.001` | 325..326 | (0, 1, 0) |
| `window01_1.002` | 325..326 | (0, 1, 0) |
| `window01_8_1.003` | 327..328 | (0, 1, 0) |
| `window01_8.003` | 327..328 | (0, 1, 0) |
| `window01_7_1.003` | 329..330 | (0, 1, 0) |
| `window01_7.003` | 329..330 | (0, 1, 0) |
| `window01_6_1.003` | 331..332 | (0, 1, 0) |
| `window01_6.003` | 331..332 | (0, 1, 0) |
| `window01_5_1.003` | 333..334 | (0, 1, 0) |
| `window01_5.003` | 333..334 | (0, 1, 0) |
| `window01_4_1.003` | 335..336 | (0, 1, 0) |
| `window01_4.005` | 335..336 | (0, 1, 0) |
| `window01_3_1.003` | 337..338 | (0, 1, 0) |
| `window01_3.005` | 337..338 | (0, 1, 0) |
| `window01_2_1.003` | 339..340 | (0, 1, 0) |
| `window01_2.006` | 339..340 | (0, 1, 0) |
| `window01_1_7.001` | 342..343 | (0, 1, 0) |
| `window01_1_6.001` | 342..343 | (0, 1, 0) |
| `window01_1_win8_1.001` | 344..345 | (0, 1, 0) |
| `window01_1_win8.001` | 344..345 | (0, 1, 0) |
| `window01_1_win7_1.001` | 346..347 | (0, 1, 0) |
| `window01_1_win7.001` | 346..347 | (0, 1, 0) |
| `window01_1_win6_1.001` | 348..349 | (0, 1, 0) |
| `window01_1_win6.001` | 348..349 | (0, 1, 0) |
| `window01_1_win5_1.001` | 350..351 | (0, 1, 0) |
| `window01_1_win5.001` | 350..351 | (0, 1, 0) |
| `window01_1_win4_1.002` | 352..353 | (0, 1, 0) |
| `window01_1_win4.002` | 352..353 | (0, 1, 0) |
| `window01_1_win3_1.002` | 354..355 | (0, 1, 0) |
| `window01_1_win3.002` | 354..355 | (0, 1, 0) |
| `window01_1_win2_1.002` | 356..357 | (0, 1, 0) |
| `window01_1_win2.002` | 356..357 | (0, 1, 0) |
| `window01_1_win1_1.002` | 358..359 | (0, 1, 0) |
| `window01_1_win1.002` | 358..359 | (0, 1, 0) |
| `window01_win4_1.001` | 361..362 | (0, 1, 0) |
| `window01_win4.001` | 361..362 | (0, 1, 0) |
| `window01_win3_1.001` | 363..364 | (0, 1, 0) |
| `window01_win3.001` | 363..364 | (0, 1, 0) |
| `window01_win2_1.001` | 365..366 | (0, 1, 0) |
| `window01_win2.001` | 365..366 | (0, 1, 0) |
| `window01_win1_1.001` | 367..368 | (0, 1, 0) |
| `window01_win1.001` | 367..368 | (0, 1, 0) |
| `window01_2.009` | 370..371 | (0, 1, 0) |
| `window01_1.009` | 370..371 | (0, 1, 0) |
| `win2_7.001` | 372..373 | (0, 1, 0) |
| `win2_6.001` | 372..373 | (0, 1, 0) |
| `win2_1.001` | 372..373 | (0, 1, 0) |
| `win2.001` | 372..373 | (0, 1, 0) |
| `win1_7.001` | 374..375 | (0, 1, 0) |
| `win1_6.001` | 374..375 | (0, 1, 0) |
| `win1_1.001` | 374..375 | (0, 1, 0) |
| `win1.001` | 374..375 | (0, 1, 0) |
| `frame_9.001` | 377..378 | (0, 1, 0) |
| `frame_4.001` | 377..378 | (0, 1, 0) |
| `frame_3.001` | 377..378 | (0, 1, 0) |
| `frame_10.001` | 377..378 | (0, 1, 0) |
| `window01_2_win4_2.001` | 588..589 | (0, 1, 0) |
| `window01_2_win3_2.001` | 590..591 | (0, 1, 0) |
| `window01_2_win2_2.001` | 592..593 | (0, 1, 0) |
| `window01_2_win1_2.001` | 594..595 | (0, 1, 0) |
| `window01_1_win2_5.002` | 596..597 | (0, 1, 0) |
| `window01_1_win2_2.002` | 596..597 | (0, 1, 0) |
| `window01_1_win1_5.002` | 598..599 | (0, 1, 0) |
| `window01_1_win1_2.002` | 598..599 | (0, 1, 0) |
| `door01_door_4.001` | 600..601 | (0, 1, 0) |
| `window01_C_win2.001` | 481..482 | (0, 1, 0) |
| `window01_C_win1.001` | 483..484 | (0, 1, 0) |
| `window01_C_close.003` | 486..487 | (0, 1, 0) |
| `window01_C_close.006` | 486..487 | (0, 1, 0) |
| `window01_C_close.007` | 486..487 | (0, 1, 0) |
| `window01_C_close.008` | 486..487 | (0, 1, 0) |
| `window01_B_close.002` | 488..489 | (0, 1, 0) |
| `window01_B_close.005` | 488..489 | (0, 1, 0) |
| `window01_B_close.007` | 488..489 | (0, 1, 0) |
| `window01_B_close.010` | 488..489 | (0, 1, 0) |
| `window01_B_close.011` | 488..489 | (0, 1, 0) |
| `window01_B_close.013` | 488..489 | (0, 1, 0) |
| `window01_B_close.014` | 488..489 | (0, 1, 0) |
| `window01_B_close.015` | 488..489 | (0, 1, 0) |
| `door04_frame.001` | 533..534 | (0, -1, 0) |
| `door04_door2.001` | 535..536 | (0, 1, 0) |
| `door04_door1.001` | 537..538 | (0, 1, 0) |

## Art Room (`artroom`) — 1 selected panes

| Part | Submesh range | Inside (local) |
|------|---------------|----------------|
| `door03_1_door` | 8..9 | (0, 1, 0) |

## Classroom (`classroom`) — 32 selected panes

| Part | Submesh range | Inside (local) |
|------|---------------|----------------|
| `window01_1_6` | 5..6 | (0, 1, 0) |
| `window01_2.001` | 7..8 | (0, 1, 0) |
| `window01_3` | 9..10 | (0, 1, 0) |
| `window01_4` | 11..12 | (0, 1, 0) |
| `window01_5` | 13..14 | (0, 1, 0) |
| `window01_6` | 15..16 | (0, 1, 0) |
| `window01_7` | 17..18 | (0, 1, 0) |
| `window01_8` | 19..20 | (0, 1, 0) |
| `window01_1_7` | 5..6 | (0, 1, 0) |
| `window01_2_1` | 7..8 | (0, 1, 0) |
| `window01_3_1` | 9..10 | (0, 1, 0) |
| `window01_4_1` | 11..12 | (0, 1, 0) |
| `window01_5_1` | 13..14 | (0, 1, 0) |
| `window01_6_1` | 15..16 | (0, 1, 0) |
| `window01_7_1` | 17..18 | (0, 1, 0) |
| `window01_8_1` | 19..20 | (0, 1, 0) |
| `door01_1` | 21..22 | (0, -1, 0) |
| `door01_2` | 23..24 | (0, -1, 0) |
| `door01_win1` | 26..27 | (0, -1, 0) |
| `door01_win2` | 28..29 | (0, -1, 0) |
| `door01_win3` | 30..31 | (0, -1, 0) |
| `door01_win4` | 32..33 | (0, -1, 0) |
| `door01_win5` | 34..35 | (0, -1, 0) |
| `door01_win6` | 36..37 | (0, -1, 0) |
| `door01_1_1` | 38..39 | (0, -1, 0) |
| `door01_2_1` | 40..41 | (0, -1, 0) |
| `door01_win1_1` | 43..44 | (0, -1, 0) |
| `door01_win2_1` | 45..46 | (0, -1, 0) |
| `door01_win3_1` | 47..48 | (0, -1, 0) |
| `door01_win4_1` | 49..50 | (0, -1, 0) |
| `door01_win5_1` | 51..52 | (0, -1, 0) |
| `door01_win6_1` | 53..54 | (0, -1, 0) |

## School Library (`schoollibrary`) — 2 selected panes

| Part | Submesh range | Inside (local) |
|------|---------------|----------------|
| `door` | 113..114 | (0, 1, 0) |
| `door_1` | 113..114 | (0, -1, 0) |
