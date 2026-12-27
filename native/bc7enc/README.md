# Vendored BC7/BC5 codec sources

These files are vendored from [richgel999/bc7enc](https://github.com/richgel999/bc7enc)
at commit `f66c2e489b07138f2673a2fb3d27c1aa1d565c48`.

Used files:

- `bc7enc.c`, `bc7enc.h` — BC7 block encoder (modes 1/5/6/7)
- `bc7decomp.cpp`, `bc7decomp.h` — BC7 block decoder (tests/validation only)
- `rgbcx.h`, `rgbcx_table4.h` — BC5 encode/decode (`encode_bc5`, `unpack_bc5`)
- `LICENSE` — upstream MIT / public-domain dual license notice

These files are compiled into `native/libtexcodec.so` by `native/build.sh` and consumed by
`native/texture_codec.cpp`. They are not used by `libcimgui.so`.
