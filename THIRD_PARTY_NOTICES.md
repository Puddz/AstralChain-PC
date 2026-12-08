# Third-party notices

## Vendored in this repository

| Component | Where | Version | License |
| --- | --- | --- | --- |
| [LASRecomp](https://github.com/peiikai/LASRecomp) | `third_party/LASRecomp/` (`runtime/`, `tools/lifter.py`, `tools/simd_c.py`) | commit `a0b48fd4138b180726dc732fe6bff78ca796be81` | MIT, `third_party/LASRecomp/LICENSE` |
| LASRecomp NVN layer, modified | `astral_chain/runtime/las/` | same commit, changes listed in its `README.md` | MIT, `astral_chain/runtime/las/LICENSE-LASRecomp` |
| [Vulkan-Headers](https://github.com/KhronosGroup/Vulkan-Headers) | `third_party/Vulkan-Headers/` (C headers only) | `vulkan-sdk-1.4.363.0` (`6802bb4733b63ed5efd3adb308a6c885ef180ea1`) | Apache-2.0 or MIT, `third_party/Vulkan-Headers/LICENSE.md` |
| [VulkanMemoryAllocator](https://github.com/GPUOpen-LibrariesAndSDKs/VulkanMemoryAllocator) | `third_party/VulkanMemoryAllocator/` | 3.1.0 | MIT, `third_party/VulkanMemoryAllocator/LICENSE.txt` |
| [Dear ImGui](https://github.com/ocornut/imgui) | `third_party/imgui/` (core and `backends/imgui_impl_vulkan`; the in-game settings menu) | v1.91.9b (`f5befd2d29e66809cd1110a152e375a7f1981f06`) | MIT, `third_party/imgui/LICENSE.txt` |
| [AMD FSR API headers](https://github.com/GPUOpen-LibrariesAndSDKs/FidelityFX-SDK) | `third_party/FidelityFX/` (four C headers of the FSR API; the optional DLSS / FSR upscaling) | FSR SDK 2.4.0 | MIT (the headers), `third_party/FidelityFX/LICENSE.md` |
| [bc7enc](https://github.com/richgel999/bc7enc) | `third_party/bc7enc/` (`bc7enc.c`, `bc7enc.h`; the optional BC7 texture preparation) | commit `f66c2e489b07138f2673a2fb3d27c1aa1d565c48` | MIT or public domain, `third_party/bc7enc/LICENSE` |
| [RenHDrum](https://github.com/trzz1214/RenHDrum) recomp bridge, modified (HD Rumble) | `astral_chain/runtime/las/renhdrum/` (`renhdrum_recomp_bridge.c`, `.h`, `renhdrum.h`; changes listed in its `README.md`) | v0.7.2 | MIT or Apache-2.0, `astral_chain/runtime/las/renhdrum/LICENSE-MIT`, `NOTICE` |
| [AstralChain-Dynamic-FPS](https://github.com/yogesh1239/AstralChain-Dynamic-FPS) | `third_party/AstralChain-Dynamic-FPS/1.0.1.pchtxt` (`mods/Dynamic-60fps/exefs/1.0.1.pchtxt`) | v1.1.1, commit `79965b4df077f64b27b74456d0db88c6afac5bbe` | MIT, `third_party/AstralChain-Dynamic-FPS/LICENSE` |

### AMD FidelityFX Super Resolution 1

The EASU and RCAS shaders in `astral_chain/runtime/las/nvn/vulkan/shaders.c` (from LASRecomp) are adapted from
[AMD FidelityFX Super Resolution 1](https://github.com/GPUOpen-Effects/FidelityFX-FSR):

> Copyright (c) 2021 Advanced Micro Devices, Inc. All rights reserved.
>
> Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated
> documentation files (the "Software"), to deal in the Software without restriction, including without limitation
> the rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and to
> permit persons to whom the Software is furnished to do so, subject to the following conditions:
>
> The above copyright notice and this permission notice shall be included in all copies or substantial portions of
> the Software.
>
> THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO
> THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
> AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT,
> TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
> SOFTWARE.

The detailed frame rate panel's GPU readings (`astral_chain/runtime/las/menu.cpp`: NVML and ADL declarations and calls) follow
[TotK Recomp](https://github.com/valentderah/totk-pc-recomp)'s `runtime/perfmon.c`.

The Maxwell shader translator is LASRecomp's `runtime/nvn/maxwell/translate.c` with reviewed changes applied at
build time by `astral_chain/shader_build.py`. The vendored file itself is unchanged.

## Downloaded by setup (not redistributed)

| Tool | Version | License |
| --- | --- | --- |
| [Python](https://www.python.org/) (CPython, the python.org build as published on [NuGet](https://www.nuget.org/packages/python)) | 3.14.9 | PSF License (see `tools\python\LICENSE.txt`) |
| [Zig](https://ziglang.org/) (C compiler) | 0.17.0 | MIT |
| [glslang](https://github.com/KhronosGroup/glslang) | 16.6.0 | BSD-3-Clause and others (see its archive) |
| [NSTool](https://github.com/jakcron/nstool) | 1.9.2 | MIT |
| [RenHDrum](https://github.com/trzz1214/RenHDrum) (`renhdrum.dll`, HD Rumble) | 0.7.2 | MIT or Apache-2.0 |

## Python packages (installed by setup)

[Capstone](https://www.capstone-engine.org/) (BSD-3-Clause), [python-lz4](https://github.com/python-lz4/python-lz4)
(BSD-3-Clause).
