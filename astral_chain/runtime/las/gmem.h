#pragma once

// Shared by the Vulkan heap mirror and the GLSL emitter. Both parts of HEAP_MAX
// fit within the 2 GiB per-buffer and per-allocation limits on Radeon.
#define GMEM_SPLIT 0x80000000u
#define GMEM_HIGH_BINDING 22
