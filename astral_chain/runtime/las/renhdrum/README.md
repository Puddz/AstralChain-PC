# RenHDrum recomp bridge (HD Rumble, issue #61)

The C bridge of [RenHDrum](https://github.com/trzz1214/RenHDrum) by Three-Dola, which plays the Switch's HD Rumble
values on a Switch Pro Controller, DualSense or Steam Controller. HD Rumble by RenHDrum (Three-Dola),
https://github.com/trzz1214/RenHDrum.

- `renhdrum_recomp_bridge.c`, `renhdrum_recomp_bridge.h`: `integrations/recomp-c/bridge/` at tag `v0.7.2`, with the
  changes below.
- `renhdrum.h`: `include/renhdrum.h` at `v0.7.2`, unchanged (SHA-256 `2a517ecd45aa7b239bae03f882714e79a9ce6ee9fccf0834f5130325bd4e5f1b`,
  as in the release's `SHA256SUMS`).
- `LICENSE-MIT`, `NOTICE`: from the same tag. The bridge is MIT OR Apache-2.0.
- `host.c`: this port's `hos_log`, `hos_now_ns` and `hos_sdl_init`, which the bridge needs from its host.

`renhdrum.dll` itself is not here: setup downloads the `v0.7.2` release file into `tools\renhdrum` and checks its
SHA-256 (`astral_chain/setup_game.py`, `DOWNLOADS`).

## Changes to the bridge

1. `rh_load`: `renhdrum.dll` and `renhdrum.ini` are looked for in the folder `AC_RENHDRUM_DIR` names
   (`tools\renhdrum`, set by `run_guarded.ps1`) instead of the executable's folder, which every rebuild replaces.
   Without the variable the bridge behaves as upstream.
2. Its four `CreateThread` calls ask for 1 MB stacks (`STACK_SIZE_PARAM_IS_A_RESERVATION`). The game's executable
   reserves 64 MB per thread by default, and host allocations near the guest's memory once stopped a boot (see
   `hid_service.h`'s input threads, which do the same).

## Where it is hooked (`astral_chain/runtime/hid_service.h`)

- The SDL controller thread loads the bridge (`rh_set_switch_gen(1)`, `rh_load`) when *HD Rumble* is first on, attaches
  the pad it opens (`rh_attach`) and detaches it before closing it (`rh_detach`); a pad the bridge has claimed
  (`rh_is_active`) gets no SDL motor rumble. The menu's switch goes to `rh_set_enabled`.
- The game's vibration request (`hid_accept_vibration`) sends each side's values to `rh_vibration`, amplitudes clamped
  to 0..1 and odd frequencies replaced by the rest values (160 and 320 Hz); zeros while the window has no input focus
  or *Rumble strength* is 0.
- `rumble_stop` (window closed, exit watchdog) calls `rh_shutdown`.
- Xbox pads go through XInput in this port, so the bridge never sees them: they keep their normal rumble.
