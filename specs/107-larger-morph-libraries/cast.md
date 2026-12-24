# T027 cast trials, 2026-12-24

The local trial root is ~/Documents/Codex/morph-acceptance. Sources under ~/Models/Actor/ are Actor.blend except Rei/Rei-Emotes.blend. Blender 5.1 ran in background without saving sources. trial.py exported Akane, Mari, Ren and Shiraishi through iqm_export_with_morphs.py with Idle, SitDown, SitIdle and StandUp including Desk variants where present. morphs_to_sugoi.py used all eligible controls. Rei and Natsuki reuse the matching earlier full exports from rei-expression-work/sugoi-export/ready and natsuki-sugoi-trial relative to ~/Documents/Codex. Their final packages were read from assets/actors. All other packages remained in staging.

Every actor had 57 face candidates. Each omitted only Fcl_EYE_Natural for exact-empty geometry. No cap omissions. The inventory check reconciled intermediate to final names and checked source key multiplicity on the four new exports. Each IQM decoded, each companion loaded, each v2 playback resolved and each graphics instance was created through Assets.scan and ActorRender.create on Intel Iris Xe. Texture extraction for the new trials does not reproduce every Blender material tint.

| Actor | Clips | Automatic | Manual | Packed bytes | Grouping |
|---|---:|---:|---:|---:|---|
| Akane | 7 | 1 | 56 | 1762320 | Seated waistcoat links edging, waistcoat, buttons and skirt |
| Mari | 7 | 1 | 60 | 4055136 | Seated drape on Body. Four additional manual adjustments are Open Collar, Inside hoodie, Hood neckline and Slim sleeves |
| Ren | 7 | 0 | 56 | 1699792 | v1 |
| Shiraishi | 7 | 0 | 56 | 1733600 | v1 |
| Rei | 34 | 19 | 38 | 1933120 | Two skirt keys linked as Seated drape, 18 independent animated face keys |
| Natsuki | 51 | 1 | 56 | 4014352 | Seated drape links Body and waist jacket |

The prior Rei comparison recorded zero error across 79,218 facial values and worst seated error 4.17233e-7. The running MCP returned zero diagnostics during this pass. Mari's four fit adjustments remain available for artist review before production export.

## SHA-256 and required non-face members

Paths for the two earlier intermediates are relative to the trial root. Final filenames use the actor subdirectory. Local logs include readback.log, cast2.log and blender2.log.

```text
Akane 57 ['Seated waistcoat', 'Seated waistcoat', 'Seated waistcoat', 'Akane seated skirt']
f7c8541888d422e64c79f3496425ccc3291ca28fce9701798adad9c2c39d7411 Akane/morphs.json
eaefd603e03742685b33226b5a0adce742cd3a9e53a815cc71149ed484c5903a Akane/morphs.bin
2b7fb7d23cd24e1d771d66956a203de28f78f43d647fab6f77dc8aaf2ce54fa2 Akane/Akane.iqm
246a9e315105a1dd70b42532b07c5529aa80782719acbfde359deef9b4ba8ccb Akane/akane.morphs
750d5f5ed98abfc15f03893edd30af70e1242c6edeedbb570ac32480f479f6db Akane/akane.morphs.bin
Mari 61 ['Seated drape']
9e6f9ce413ed48e69b1d408cbe95b1e860183e996f3868a9e6e94a6d0e631e19 Mari/morphs.json
055021dce143bb2efed36939cf7bc591154b31be2731b47fa8d3d4ac26c535e9 Mari/morphs.bin
c7f01a581e0d7ff4d2f20cf9128b97fad21015db52701a0af7f5c03e73908b48 Mari/Mari.iqm
fb5db6d76e89f196fce1b562c25561610467acf4de516248341ddfa2bb1c099d Mari/mari.morphs
055021dce143bb2efed36939cf7bc591154b31be2731b47fa8d3d4ac26c535e9 Mari/mari.morphs.bin
Ren 56 []
9cb0e79279dbf9c3a0b1c7ddc601986aed8068378da5f53515b805a9dd98ddbf Ren/morphs.json
c180988187ac8530cd39fd66ea36906a696113b8b3ce520f8f98a830bf34870d Ren/morphs.bin
73b055e22984fc2eb17edab0f9e5086c229bbfcee5eccd0cd829e6ba920ea1d1 Ren/Ren.iqm
266896b3ee17d27402a5a8486692d1b648469acc9758655f356cc43161204454 Ren/ren.morphs
c180988187ac8530cd39fd66ea36906a696113b8b3ce520f8f98a830bf34870d Ren/ren.morphs.bin
Shiraishi 56 []
ebf3ee04c7d421b8edaae2f74c1b47decebc7ca86f77b0a4f025797ca4c6dbc9 Shiraishi/morphs.json
32bbb909675608e18eb7a2e19d1af28690d19cd905b21fcd28a14abb220c2b50 Shiraishi/morphs.bin
e18ec31f67187eaa5fafa18932376cdf6e3bd454408d8b9e42a9ea3e03741042 Shiraishi/Shiraishi.iqm
2dba442aa79f83b36affdd4c455bea0c92e5c6805abace3869f261da2616a8ad Shiraishi/shiraishi.morphs
32bbb909675608e18eb7a2e19d1af28690d19cd905b21fcd28a14abb220c2b50 Shiraishi/shiraishi.morphs.bin
Rei 57 ['Seated drape', 'Seated skirt clearance']
1863c03ffb3a8397888178d22d4e933d3f71e48c98e33794d72b9fa89c6a2ab8 ../rei-expression-work/sugoi-export/ready/morphs.json
68d147519171850e13fb149e8b88806ac9fb9df5e6fd8b0b9f68372f2fb73fc1 ../rei-expression-work/sugoi-export/ready/morphs.bin
6691a60f4f05e3ebd9f83da954fcbf6cb4bb1040b959ce3c738733a9f1196301 Rei/Rei.iqm
d1fdbb56a2278cf241c5f3afdd288e50635e6534a33564d5d7944060be27cd89 Rei/rei.morphs
567e0bfb2d2c1eb9b4db43db7b2990871a187f1e5efd55e63502c58a8a5ebf17 Rei/rei.morphs.bin
Natsuki 57 ['Seated drape', 'Seated drape']
afbdd71fbeba87f8b63c0d1565b539127b1ded3f84e0ddd3365da5b1bec88a1e ../natsuki-sugoi-trial/morphs.json
d9061e8e9aad9dfb66de5daa51a99a87a1928cdd0c2b15d7d9c4ea5663809a45 ../natsuki-sugoi-trial/morphs.bin
04767df2201ebcbebad402bdee7b7cdb8d8279a58a1a0378abe1978ff0deba33 Natsuki/Natsuki.iqm
aa6a659c39d14cbef67337cfc3680ab3fd2d65f5e4ebbb21474725250de51e7c Natsuki/natsuki.morphs
c8ca9ebaa9b3f387f0e65cb88b5a9e44532f11540fb26406f5dbc455c6d06f2f Natsuki/natsuki.morphs.bin
```
