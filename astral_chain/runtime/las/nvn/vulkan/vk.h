// Vulkan backend for the NVN layer (Windows; macOS uses runtime/nvn/metal.m + renderer.m).
// Files: device.c (instance, window, swapchain, present, screenshots, ImGui hooks), textures.c (images, uploads,
// views), exec.c (command execution: passes, draws, clears, copies, compute), shaders.c (GLSL -> SPIR-V, programs,
// pipelines). Mirrors the Metal backend's behaviour; differences are noted where they happen.
//
// Synchronisation model: every image lives in VK_IMAGE_LAYOUT_GENERAL, and a full memory barrier separates
// render passes, copies and dispatches (Metal tracks these hazards itself). Submissions are numbered; a timeline
// semaphore signals each number, which is what NVN fences (renderer_fence_seq / renderer_wait_seq) wait for.
#pragma once
#include <stdbool.h>
#include <stdint.h>
#include <vulkan/vulkan.h>
#if __has_include(<vma/vk_mem_alloc.h>)
#include <vma/vk_mem_alloc.h>
#else
#include <vk_mem_alloc.h>  // (Debian / Ubuntu libvulkan-memory-allocator-dev)
#endif

#include "../nvn.h"
#include "../maxwell/shader.h"

void vk_device_fault_report(void);
#define VK_CHECK(x) do { VkResult r_ = (x); if (r_ != VK_SUCCESS) { if (r_ == VK_ERROR_DEVICE_LOST) vk_device_fault_report(); \
    FATAL("%s failed: %d (%s:%d)\n", #x, r_, __FILE__, __LINE__); } } while (0)

typedef struct {
    VkInstance inst;
    VkPhysicalDevice phys;
    VkDevice dev;
    VkQueue queue;
    uint32_t qfam;
    VmaAllocator vma;
    VkPhysicalDeviceProperties props;
    VkPipelineCache pcache;
    VkSemaphore timeline;      // value = last completed submission number
    VkCommandPool pool;        // render thread only
    bool custom_border, divisor, host_import;
    bool occ_precise;  // occlusionQueryPrecise: samples-passed counters count samples, not just visible / not (exec.c oq_*)
    bool depth_clamp;  // depthClamp feature: game pipelines clamp depth instead of clipping it (exec.c game_depth_clamp)
    bool gpl;  // VK_EXT_graphics_pipeline_library with fast linking (exec.c: shader libraries)
    bool subgroup32;  // compute pipelines may ask for 32-thread subgroups, and need to (exec.c build_compute)
    bool query_reset;  // hostQueryReset (exec.c: GPU progress record)
    bool hdr_metadata;  // VK_EXT_hdr_metadata (hdr.c vk_hdr_metadata)
    // window
    VkSurfaceKHR surface;
    VkSwapchainKHR swapchain;
    VkFormat sc_format;
    VkExtent2D sc_extent;
    uint32_t sc_count;
    VkImage sc_images[8];
    VkImageView sc_views[8];
} VkG;
extern VkG g_vk;

// ---- submissions (exec.c)
// Work is recorded into the current command buffer; uploads go into a separate one that runs first.
VkCommandBuffer vk_cmd(void);         // current command buffer (outside any rendering unless exec.c began one)
VkCommandBuffer vk_upload_cmd(void);  // upload command buffer of the pending submission
uint64_t vk_pending_seq(void);        // number the pending submission will get
uint64_t vk_completed_seq(void);
void vk_wait_seq(uint64_t seq);
void vk_full_barrier(VkCommandBuffer cb);
void vk_end_pass(void);
void vk_submit_extra(VkSemaphore wait, VkSemaphore signal, VkCommandBuffer extra);  // submit + one more cb (present)

// Transient GPU-visible memory that lives until the submission it was allocated for completes.
typedef struct { VkBuffer buf; uint64_t off; void *ptr; } VkSpan;
VkSpan vk_transient(uint64_t size, uint64_t align);
VkSpan vk_transient_copy(const void *data, uint64_t size, uint64_t align);
VkSpan vk_readback(uint64_t size);  // host-cached GPU -> CPU staging (read right after the copy completes)
VkDescriptorSet vk_alloc_set(VkDescriptorSetLayout layout);

// ---- textures (textures.c)
typedef struct TexBackend {
    VkImage image;
    VmaAllocation mem;
    VkFormat format;
    VkImageViewType base_type;
    uint32_t width, height, depth, layers, levels, samples;
    VkImageAspectFlags aspect;
    bool gpu_owned, uploaded, dynamic;
    bool storage;  // (Astral Chain) created with storage usage: an NVN image (SUST target), textures.c
    uint64_t data_hash, sample_hash, checked_frame, full_frame;
    uint32_t wgen;  // page write tracking generation at the last upload check (textures.c)
    bool scalable, presented;
    bool shadow;  // (Astral Chain) a shadow map drawn larger than the game's (AC_SHADOW_SCALE, textures.c)
    uint64_t touched_frame, frame_cleared;
    uint32_t level_gen;
    float sx, sy;
    void *pending_rgba;  // host-produced pixels (video) waiting to be uploaded on the render thread
    uint32_t pending_w, pending_h, pending_stride;
    uint8_t astc_bw, astc_bh;  // ASTC without GPU support: decoded to RGBA8 on upload (runtime/nvn/astc.c)
    bool astc_srgb;
    bool astc_gpu;  // ... decoded by a compute shader (astc_gpu.c) instead
    bool bc7;       // ... and stored as BC7 (bc7_gpu.c, LARECOMP_BC7=1): the image's format is BC7
    bool replaced;  // the image holds a modder's replacement (texreplace.c), in its own size / format / levels
    VkImageUsageFlags usage;  // as created
    int tp;              // runtime/nvn/texpatch.c: 0 not checked yet, -1 none, else known UI texture + 1
    uint32_t tp_gen;     // texpatch_generation() it was last uploaded with
    int reg;  // slot in textures.c's live list + 1 (a reboot destroys them all)
    // (Astral Chain) ASTC decoded ahead of use on a background thread (textures.c warm-up): every layer's levels as
    // RGBA8, in upload order, valid for guest data with hash pre_hash. pre_state: 0 none, 1 decoding, 2 ready.
    void *pre_rgba;
    uint64_t pre_hash;
    _Atomic int pre_state;
} TexBackend;

TexBackend *vk_tex(NvnTexture *t, bool for_render);  // backend image (uploads CPU contents unless for_render)
VkFormat vk_format(uint32_t nvn_format);
bool vk_format_alpha_one(uint32_t nvn_format);
// View of t (optionally through an NVN texture view) for rendering or sampling.
VkImageView vk_view(NvnTexture *t, const NvnTextureView *v, bool has_view, bool render, int want_textype);
VkImageView vk_image_view(TexBackend *b, VkImageViewType type, VkFormat fmt, uint32_t lv0, uint32_t nlv, uint32_t ly0,
                          uint32_t nly, VkComponentMapping sw, VkImageAspectFlags aspect);
VkImageView vk_dummy_view(int textype);
VkFormat vk_storage_twin(VkFormat f);                  // (Astral Chain) SUST storage views, textures.c
VkImageView vk_storage_view(NvnTexture *t, int textype);
VkImageView vk_dummy_storage_view(int textype);
VkSampler vk_sampler(NvnSamplerDesc *d);
VkSampler vk_default_sampler(bool linear);
void vk_image_init_layout(VkCommandBuffer cb, VkImage img, VkImageAspectFlags aspect);
// Destruction once every submission that may use the object has completed.
void vk_defer_image(VkImage img, VmaAllocation mem);
void vk_defer_view(VkImageView v);
void vk_views_forget(TexBackend *b);  // drop (deferred) the cached views of an image being replaced
uint64_t vk_frame_counter(void);

// ---- ambient occlusion (ao.c; AC_AO, issue #46). exec.c tells it where passes begin and what draws bind; it runs
// outside rendering, before what follows the game's opaque lighting.
void vk_ao_frame(void);  // each present (device.c)
bool vk_ao_armed(void);  // the opaque lighting drew: the occlusion runs before a dispatch, copy or submission
void vk_ao_run(void);
void vk_ao_pass(int ncolor, NvnTexture *c0, uint32_t lv0, NvnTexture *depth);
void vk_ao_draw(bool writes, NvnTexture *c0, NvnTexture *depth, const float *cam, uint64_t cam_size, const float *c5,
                uint64_t c5_size, NvnTexture *amb, NvnTexture *fogcube);

// ---- HDR output (hdr.c; AC_HDR, issue #49)
int vk_hdr_wanted(void);   // AC_HDR=1
int vk_hdr_active(void);   // the swapchain is HDR10 (or AC_HDR_FORCE)
int vk_hdr_surface_format(const VkSurfaceFormatKHR *f, uint32_t n, VkSurfaceFormatKHR *out);
void vk_hdr_swapchain(int hdr10);  // (device.c create_swapchain)
void vk_hdr_metadata(int new_swapchain);
void vk_hdr_after_present(void);
char *vk_hdr_tonemap_glsl(const char *src);  // the game's tonemap with our main, or NULL (exec.c translate_program)
void vk_hdr_tint(float tint[8]);             // the tonemap's parameters (binding 19)
int vk_hdr_tracking(void);
void vk_hdr_reads(TexBackend *win, TexBackend *src);  // a draw into the presented window texture win sampled src
void vk_hdr_texture_gone(TexBackend *b);
TexBackend *vk_hdr_encode(VkCommandBuffer cb, TexBackend *win, VkImageView raw);  // outside rendering (exec.c post_process)
int vk_hdr_ui_needed(void);
VkFormat vk_hdr_ui_format(void);  // the in-game menu's pipelines (las/menu.cpp)
int vk_hdr_ui_begin(VkCommandBuffer cb, uint32_t w, uint32_t h);
void vk_hdr_ui_compose(VkCommandBuffer cb, uint32_t w, uint32_t h);
void vk_hdr_to_srgb8(uint8_t *px, size_t n, int a2r);

// ---- shaders / pipelines (shaders.c)
VkShaderModule vk_compile_glsl(const char *src, int stage, const char *name);  // NULL on failure (logged)
bool vk_astc_gpu_ready(void);  // astc_gpu.c
uint32_t vk_astc_tables(uint8_t *out);
void vk_astc_gpu_decode(VkCommandBuffer cb, VkBuffer buf, uint64_t off, uint64_t size, uint32_t first, VkImageView view,
                        uint32_t bx, uint32_t by, uint32_t w, uint32_t h, uint32_t bw, uint32_t bh, bool srgb);
bool vk_bc7_ready(void);  // bc7_gpu.c
bool vk_bc7_fits(uint32_t w, uint32_t h);
void vk_bc7_level(VkCommandBuffer cb, VkBuffer buf, uint64_t off, uint64_t size, uint32_t first, VkImage image, uint32_t lv,
                  uint32_t layer, uint32_t bx, uint32_t by, uint32_t w, uint32_t h, uint32_t lw, uint32_t lh, uint32_t bw,
                  uint32_t bh, bool srgb);
VkShaderModule vk_builtin_shader(const char *name);  // internal shaders (clear, copy, present)

// ---- device / window (device.c)
void vk_save_png(const char *path, const uint8_t *rgba, uint32_t w, uint32_t h);
