// Vulkan device, window, swapchain and presentation (counterpart of the window/present half of metal.m).
// Astral Chain: presents into the runtime's Win32 window (nvn_host_window) instead of an SDL window; the
// Link's Awakening widescreen, menu, output-scale and test hooks are removed (see runtime/las/README.md).
#include <windows.h>
#define VK_USE_PLATFORM_WIN32_KHR
#include <vulkan/vulkan.h>
#include <math.h>
#include <stdatomic.h>
#include <pthread.h>
#include <stdlib.h>
#include <string.h>
#include <sys/stat.h>
#include <unistd.h>
#include <SDL3/SDL_timer.h>

#include "../../settings.h"
#include "vk.h"
#include "../renderer.h"

VkG g_vk;
Settings g_settings;  // all off: no SMAA, bilinear presentation, windowed
void *nvn_host_window(void);  // runtime nvn_hle.h: the application window (HWND)
static HWND window;
static VkDebugUtilsMessengerEXT messenger;
static void window_size(int *w, int *h) {
    RECT r;
    if (!window || !GetClientRect(window, &r) || IsIconic(window)) { *w = *h = 0; return; }
    *w = r.right - r.left;
    *h = r.bottom - r.top;
}

// ================================================================== instance / device
static VKAPI_ATTR VkBool32 VKAPI_CALL debug_cb(VkDebugUtilsMessageSeverityFlagBitsEXT sev, VkDebugUtilsMessageTypeFlagsEXT type,
                                               const VkDebugUtilsMessengerCallbackDataEXT *d, void *user) {
    (void)type, (void)user;
    static int n;
    if (sev >= VK_DEBUG_UTILS_MESSAGE_SEVERITY_WARNING_BIT_EXT && n++ < 500) LOG("[vk] %s\n", d->pMessage);
    return VK_FALSE;
}

// LARECOMP_VK_VALIDATION=1: Khronos validation layer (MSYS2 package vulkan-validation-layers)
static void create_instance(void) {
    const char *ext[16];
    uint32_t n_ext = 0;
    ext[n_ext++] = VK_KHR_SURFACE_EXTENSION_NAME;
    ext[n_ext++] = VK_KHR_WIN32_SURFACE_EXTENSION_NAME;
    if (vk_hdr_wanted()) {  // HDR10 surface formats (hdr.c)
        uint32_t ni = 0;
        vkEnumerateInstanceExtensionProperties(NULL, &ni, NULL);
        VkExtensionProperties *ip = calloc(ni ? ni : 1, sizeof *ip);
        vkEnumerateInstanceExtensionProperties(NULL, &ni, ip);
        bool cs = false;
        for (uint32_t i = 0; i < ni; i++) cs |= !strcmp(ip[i].extensionName, VK_EXT_SWAPCHAIN_COLOR_SPACE_EXTENSION_NAME);
        free(ip);
        if (cs) ext[n_ext++] = VK_EXT_SWAPCHAIN_COLOR_SPACE_EXTENSION_NAME;
        else LOG("[hdr] the Vulkan driver has no %s: no HDR output\n", VK_EXT_SWAPCHAIN_COLOR_SPACE_EXTENSION_NAME);
    }
    bool validate = getenv("LARECOMP_VK_VALIDATION") != NULL;
    if (validate) ext[n_ext++] = VK_EXT_DEBUG_UTILS_EXTENSION_NAME;
    const char *layers[] = {"VK_LAYER_KHRONOS_validation"};
    VkApplicationInfo app = {.sType = VK_STRUCTURE_TYPE_APPLICATION_INFO, .pApplicationName = "LARecomp",
                             .pEngineName = "LARecomp", .apiVersion = VK_API_VERSION_1_3};
    VkInstanceCreateInfo ci = {.sType = VK_STRUCTURE_TYPE_INSTANCE_CREATE_INFO, .pApplicationInfo = &app,
                               .enabledExtensionCount = n_ext, .ppEnabledExtensionNames = ext,
                               .enabledLayerCount = validate ? 1 : 0, .ppEnabledLayerNames = layers};
    VkResult r = vkCreateInstance(&ci, NULL, &g_vk.inst);
    if (r != VK_SUCCESS && validate) {
        LOG("[vk] validation layer unavailable (%d); continuing without\n", r);
        ci.enabledLayerCount = 0;
        ci.enabledExtensionCount--;
        validate = false;
        r = vkCreateInstance(&ci, NULL, &g_vk.inst);
    }
    if (r != VK_SUCCESS) FATAL("vkCreateInstance: %d (is a Vulkan 1.3 driver installed?)\n", r);
    if (validate) {
        PFN_vkCreateDebugUtilsMessengerEXT f =
            (PFN_vkCreateDebugUtilsMessengerEXT)vkGetInstanceProcAddr(g_vk.inst, "vkCreateDebugUtilsMessengerEXT");
        VkDebugUtilsMessengerCreateInfoEXT mi = {
            .sType = VK_STRUCTURE_TYPE_DEBUG_UTILS_MESSENGER_CREATE_INFO_EXT,
            .messageSeverity = VK_DEBUG_UTILS_MESSAGE_SEVERITY_WARNING_BIT_EXT | VK_DEBUG_UTILS_MESSAGE_SEVERITY_ERROR_BIT_EXT,
            .messageType = VK_DEBUG_UTILS_MESSAGE_TYPE_GENERAL_BIT_EXT | VK_DEBUG_UTILS_MESSAGE_TYPE_VALIDATION_BIT_EXT |
                           VK_DEBUG_UTILS_MESSAGE_TYPE_PERFORMANCE_BIT_EXT,
            .pfnUserCallback = debug_cb};
        if (f) f(g_vk.inst, &mi, NULL, &messenger);
    }
}

static bool has_ext(VkExtensionProperties *e, uint32_t n, const char *name) {
    for (uint32_t i = 0; i < n; i++) if (!strcmp(e[i].extensionName, name)) return true;
    return false;
}

// Discrete GPU first (LARECOMP_GPU=<index> picks one), needs Vulkan 1.3 and a queue that can present.
static void pick_device(void) {
    uint32_t n = 0;
    vkEnumeratePhysicalDevices(g_vk.inst, &n, NULL);
    if (!n) FATAL("no Vulkan device\n");
    VkPhysicalDevice *pd = calloc(n, sizeof *pd);
    vkEnumeratePhysicalDevices(g_vk.inst, &n, pd);
    int want = getenv("LARECOMP_GPU") ? atoi(getenv("LARECOMP_GPU")) : -1, best = -1, best_score = -1;
    for (uint32_t i = 0; i < n; i++) {
        VkPhysicalDeviceProperties p;
        vkGetPhysicalDeviceProperties(pd[i], &p);
        LOG("[vk] gpu %u: %s (api %u.%u.%u)\n", i, p.deviceName, VK_API_VERSION_MAJOR(p.apiVersion),
            VK_API_VERSION_MINOR(p.apiVersion), VK_API_VERSION_PATCH(p.apiVersion));
        if (p.apiVersion < VK_API_VERSION_1_3) continue;
        int score = p.deviceType == VK_PHYSICAL_DEVICE_TYPE_DISCRETE_GPU ? 3 : p.deviceType == VK_PHYSICAL_DEVICE_TYPE_INTEGRATED_GPU ? 2 : 1;
        if ((int)i == want) score = 100;
        if (score > best_score) { best_score = score; best = (int)i; }
    }
    if (best < 0) FATAL("no Vulkan 1.3 device\n");
    g_vk.phys = pd[best];
    free(pd);
    vkGetPhysicalDeviceProperties(g_vk.phys, &g_vk.props);
    uint32_t nq = 0;
    vkGetPhysicalDeviceQueueFamilyProperties(g_vk.phys, &nq, NULL);
    VkQueueFamilyProperties *qp = calloc(nq, sizeof *qp);
    vkGetPhysicalDeviceQueueFamilyProperties(g_vk.phys, &nq, qp);
    g_vk.qfam = UINT32_MAX;
    for (uint32_t i = 0; i < nq; i++) {
        VkBool32 present = VK_FALSE;
        vkGetPhysicalDeviceSurfaceSupportKHR(g_vk.phys, i, g_vk.surface, &present);
        if ((qp[i].queueFlags & VK_QUEUE_GRAPHICS_BIT) && (qp[i].queueFlags & VK_QUEUE_COMPUTE_BIT) && present) { g_vk.qfam = i; break; }
    }
    free(qp);
    if (g_vk.qfam == UINT32_MAX) FATAL("no graphics+present queue\n");
    LOG("[vk] using %s\n", g_vk.props.deviceName);
    {   // (for reports) the CPU: brand string and logical processors
        unsigned r[12] = {0}, a, b, c, d;
        for (unsigned i = 0; i < 3; i++) {
            __asm__ volatile("cpuid" : "=a"(a), "=b"(b), "=c"(c), "=d"(d) : "a"(0x80000002u + i), "c"(0));
            r[i * 4] = a; r[i * 4 + 1] = b; r[i * 4 + 2] = c; r[i * 4 + 3] = d;
        }
        char brand[49];
        memcpy(brand, r, 48); brand[48] = 0;
        LOG("[cpu] %s, %lu logical processors\n", brand, (unsigned long)GetActiveProcessorCount(ALL_PROCESSOR_GROUPS));
    }
}

static bool g_fault_ext;
static int g_ll_kind;  // low latency: 0 none, 1 NVIDIA Reflex, 2 AMD Anti-Lag 2 (create_device)
// After VK_ERROR_DEVICE_LOST: what the driver says faulted (VK_EXT_device_fault), into the log.
void vk_device_fault_report(void) {
    static int once;
    if (once++ || !g_fault_ext) return;
    PFN_vkGetDeviceFaultInfoEXT get = (PFN_vkGetDeviceFaultInfoEXT)vkGetDeviceProcAddr(g_vk.dev, "vkGetDeviceFaultInfoEXT");
    if (!get) return;
    VkDeviceFaultCountsEXT c = {.sType = VK_STRUCTURE_TYPE_DEVICE_FAULT_COUNTS_EXT};
    if (get(g_vk.dev, &c, NULL) != VK_SUCCESS) { LOG("[vk] device fault: no info\n"); return; }
    VkDeviceFaultAddressInfoEXT addr[16];
    VkDeviceFaultVendorInfoEXT vend[16];
    if (c.addressInfoCount > 16) c.addressInfoCount = 16;
    if (c.vendorInfoCount > 16) c.vendorInfoCount = 16;
    c.vendorBinarySize = 0;
    VkDeviceFaultInfoEXT info = {.sType = VK_STRUCTURE_TYPE_DEVICE_FAULT_INFO_EXT, .pAddressInfos = addr, .pVendorInfos = vend};
    if (get(g_vk.dev, &c, &info) != VK_SUCCESS && 0) return;
    LOG("[vk] device fault: %s\n", info.description);
    static const char *const kind[] = {"none", "read invalid", "write invalid", "execute invalid", "ip unknown", "ip invalid", "ip valid"};
    for (uint32_t i = 0; i < c.addressInfoCount; i++)
        LOG("[vk]   address %s %#llx (precision %#llx)\n", addr[i].addressType < 7 ? kind[addr[i].addressType] : "?",
            (unsigned long long)addr[i].reportedAddress, (unsigned long long)addr[i].addressPrecision);
    for (uint32_t i = 0; i < c.vendorInfoCount; i++)
        LOG("[vk]   vendor: %s (code %#llx data %#llx)\n", vend[i].description, (unsigned long long)vend[i].vendorFaultCode,
            (unsigned long long)vend[i].vendorFaultData);
}

static void create_device(void) {
    uint32_t ne = 0;
    vkEnumerateDeviceExtensionProperties(g_vk.phys, NULL, &ne, NULL);
    VkExtensionProperties *ep = calloc(ne, sizeof *ep);
    vkEnumerateDeviceExtensionProperties(g_vk.phys, NULL, &ne, ep);
    const char *ext[24];
    uint32_t n_ext = 0;
    ext[n_ext++] = VK_KHR_SWAPCHAIN_EXTENSION_NAME;
    g_vk.hdr_metadata = vk_hdr_wanted() && has_ext(ep, ne, VK_EXT_HDR_METADATA_EXTENSION_NAME);  // the display's peak (hdr.c)
    if (g_vk.hdr_metadata) ext[n_ext++] = VK_EXT_HDR_METADATA_EXTENSION_NAME;
    // Astral Chain, temporal upscaling (temporal.c; only when AC_TEMPORAL asks for it): DLSS's device extensions, and
    // for both upscalers 16-bit floats in shaders and buffer device addresses where the GPU has them.
    extern int vk_tu_mode(void);
    int upscaler = vk_tu_mode();
    bool dlss_ext = upscaler == 2 && has_ext(ep, ne, "VK_NVX_binary_import") && has_ext(ep, ne, "VK_NVX_image_view_handle") &&
                    has_ext(ep, ne, VK_KHR_PUSH_DESCRIPTOR_EXTENSION_NAME);
    if (dlss_ext) {
        ext[n_ext++] = "VK_NVX_binary_import";
        ext[n_ext++] = "VK_NVX_image_view_handle";
        ext[n_ext++] = VK_KHR_PUSH_DESCRIPTOR_EXTENSION_NAME;
    } else if (upscaler == 2) LOG("[vk] DLSS: this GPU's driver lacks the extensions it needs\n");
    g_vk.custom_border = has_ext(ep, ne, VK_EXT_CUSTOM_BORDER_COLOR_EXTENSION_NAME);
    if (g_vk.custom_border) ext[n_ext++] = VK_EXT_CUSTOM_BORDER_COLOR_EXTENSION_NAME;
    g_vk.divisor = has_ext(ep, ne, VK_EXT_VERTEX_ATTRIBUTE_DIVISOR_EXTENSION_NAME);
    if (g_vk.divisor) ext[n_ext++] = VK_EXT_VERTEX_ATTRIBUTE_DIVISOR_EXTENSION_NAME;
    g_vk.host_import = has_ext(ep, ne, VK_EXT_EXTERNAL_MEMORY_HOST_EXTENSION_NAME);  // guest heap as a GPU buffer (exec.c)
    if (g_vk.host_import) ext[n_ext++] = VK_EXT_EXTERNAL_MEMORY_HOST_EXTENSION_NAME;
    bool fault = has_ext(ep, ne, VK_EXT_DEVICE_FAULT_EXTENSION_NAME);  // device-lost diagnostics (vk_device_fault_report)
    if (fault) ext[n_ext++] = VK_EXT_DEVICE_FAULT_EXTENSION_NAME;
    g_fault_ext = fault;
    // the driver's own video memory figures (VMA's budget, the stats line): without it VMA only estimates them
    bool budget = has_ext(ep, ne, VK_EXT_MEMORY_BUDGET_EXTENSION_NAME);
    if (budget) ext[n_ext++] = VK_EXT_MEMORY_BUDGET_EXTENSION_NAME;
    // Astral Chain: GPU faults from translated shaders took the NVIDIA driver down (bugcheck 0x119, 2026-10-19).
    // robustness2 bounds-checks buffer and image accesses (out of range reads give zero, writes are dropped) and
    // allows null descriptors, so a stray access is contained instead of faulting.
    bool robust2 = has_ext(ep, ne, VK_EXT_ROBUSTNESS_2_EXTENSION_NAME);
    if (robust2) ext[n_ext++] = VK_EXT_ROBUSTNESS_2_EXTENSION_NAME;
    // Astral Chain: shader libraries (exec.c), linked into pipelines at draw time without compiling. LARECOMP_GPL=0: off.
    const char *gpl_env = getenv("LARECOMP_GPL");
    bool gpl = has_ext(ep, ne, VK_EXT_GRAPHICS_PIPELINE_LIBRARY_EXTENSION_NAME) &&
               has_ext(ep, ne, VK_KHR_PIPELINE_LIBRARY_EXTENSION_NAME) && !(gpl_env && !atoi(gpl_env));
    // Low latency (issue #58, latency section below): NVIDIA Reflex (VK_NV_low_latency2, with present ids) or AMD
    // Anti-Lag 2 (VK_AMD_anti_lag), whichever the driver offers. AC_LOW_LATENCY_EXT=0: neither is turned on.
    const char *ll_env = getenv("AC_LOW_LATENCY_EXT");
    bool ll_allowed = !(ll_env && !atoi(ll_env));
    bool ll_nv = ll_allowed && has_ext(ep, ne, VK_NV_LOW_LATENCY_2_EXTENSION_NAME) && has_ext(ep, ne, VK_KHR_PRESENT_ID_EXTENSION_NAME);
    bool ll_amd = ll_allowed && !ll_nv && has_ext(ep, ne, VK_AMD_ANTI_LAG_EXTENSION_NAME);
    free(ep);
    VkPhysicalDevicePresentIdFeaturesKHR pidhave = {.sType = VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_PRESENT_ID_FEATURES_KHR};
    VkPhysicalDeviceAntiLagFeaturesAMD alhave = {.sType = VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_ANTI_LAG_FEATURES_AMD};
    if (ll_nv || ll_amd) {
        VkPhysicalDeviceFeatures2 h2 = {.sType = VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_FEATURES_2,
                                        .pNext = ll_nv ? (void *)&pidhave : (void *)&alhave};
        vkGetPhysicalDeviceFeatures2(g_vk.phys, &h2);
        ll_nv = ll_nv && pidhave.presentId;
        ll_amd = ll_amd && alhave.antiLag;
    }
    if (ll_nv) { ext[n_ext++] = VK_KHR_PRESENT_ID_EXTENSION_NAME; ext[n_ext++] = VK_NV_LOW_LATENCY_2_EXTENSION_NAME; }
    if (ll_amd) ext[n_ext++] = VK_AMD_ANTI_LAG_EXTENSION_NAME;
    g_ll_kind = ll_nv ? 1 : ll_amd ? 2 : 0;
    LOG("[latency] %s\n", ll_nv ? "NVIDIA Reflex available (VK_NV_low_latency2)" : ll_amd ? "AMD Anti-Lag 2 available (VK_AMD_anti_lag)"
                         : ll_allowed ? "no low latency extension in this driver" : "low latency extensions off (AC_LOW_LATENCY_EXT=0)");

    // features the backend relies on (all present on current desktop drivers)
    VkPhysicalDeviceRobustness2FeaturesEXT r2have = {.sType = VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_ROBUSTNESS_2_FEATURES_EXT};
    VkPhysicalDeviceVulkan13Features f13have = {.sType = VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_VULKAN_1_3_FEATURES,
                                                .pNext = robust2 ? &r2have : NULL};
    VkPhysicalDeviceVulkan12Features f12have = {.sType = VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_VULKAN_1_2_FEATURES, .pNext = &f13have};
    VkPhysicalDeviceFeatures2 have = {.sType = VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_FEATURES_2, .pNext = &f12have};
    vkGetPhysicalDeviceFeatures2(g_vk.phys, &have);
    if (gpl) {
        VkPhysicalDeviceGraphicsPipelineLibraryFeaturesEXT gf = {.sType = VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_GRAPHICS_PIPELINE_LIBRARY_FEATURES_EXT};
        VkPhysicalDeviceFeatures2 h2 = {.sType = VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_FEATURES_2, .pNext = &gf};
        vkGetPhysicalDeviceFeatures2(g_vk.phys, &h2);
        VkPhysicalDeviceGraphicsPipelineLibraryPropertiesEXT gp = {.sType = VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_GRAPHICS_PIPELINE_LIBRARY_PROPERTIES_EXT};
        VkPhysicalDeviceProperties2 p2 = {.sType = VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_PROPERTIES_2, .pNext = &gp};
        vkGetPhysicalDeviceProperties2(g_vk.phys, &p2);
        gpl = gf.graphicsPipelineLibrary && gp.graphicsPipelineLibraryFastLinking;
    }
    if (gpl) { ext[n_ext++] = VK_KHR_PIPELINE_LIBRARY_EXTENSION_NAME; ext[n_ext++] = VK_EXT_GRAPHICS_PIPELINE_LIBRARY_EXTENSION_NAME; }
    g_vk.gpl = gpl;
    LOG("[vk] shader libraries (graphics pipeline library): %s\n", gpl ? "on" : "off");
    VkPhysicalDeviceRobustness2FeaturesEXT r2 = {.sType = VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_ROBUSTNESS_2_FEATURES_EXT,
                                                 .robustBufferAccess2 = r2have.robustBufferAccess2 && have.features.robustBufferAccess,
                                                 .robustImageAccess2 = r2have.robustImageAccess2,
                                                 .nullDescriptor = r2have.nullDescriptor};
    LOG("[vk] robustness: buffer %d buffer2 %d image %d image2 %d null descriptors %d\n", have.features.robustBufferAccess,
        r2.robustBufferAccess2, f13have.robustImageAccess, r2.robustImageAccess2, r2.nullDescriptor);
    VkPhysicalDeviceVertexAttributeDivisorFeaturesEXT div = {
        .sType = VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_VERTEX_ATTRIBUTE_DIVISOR_FEATURES_EXT,
        .vertexAttributeInstanceRateDivisor = VK_TRUE, .vertexAttributeInstanceRateZeroDivisor = VK_FALSE};
    VkPhysicalDeviceCustomBorderColorFeaturesEXT cbc = {
        .sType = VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_CUSTOM_BORDER_COLOR_FEATURES_EXT, .customBorderColors = VK_TRUE,
        .customBorderColorWithoutFormat = VK_TRUE, .pNext = g_vk.divisor ? &div : NULL};
    VkPhysicalDeviceVulkan13Features f13 = {.sType = VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_VULKAN_1_3_FEATURES,
                                            .dynamicRendering = VK_TRUE, .synchronization2 = VK_TRUE,
                                            .shaderDemoteToHelperInvocation = VK_TRUE, .shaderTerminateInvocation = VK_TRUE,
                                            .maintenance4 = VK_TRUE, .robustImageAccess = f13have.robustImageAccess,
                                            .subgroupSizeControl = f13have.subgroupSizeControl,
                                            .pNext = g_vk.custom_border ? (void *)&cbc : g_vk.divisor ? (void *)&div : NULL};
    VkPhysicalDeviceVulkan12Features f12 = {.sType = VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_VULKAN_1_2_FEATURES,
                                            .timelineSemaphore = VK_TRUE, .shaderInt8 = VK_TRUE, .samplerMirrorClampToEdge = VK_TRUE,
                                            .uniformAndStorageBuffer8BitAccess = VK_TRUE, .storageBuffer8BitAccess = VK_TRUE,
                                            .scalarBlockLayout = VK_TRUE, .hostQueryReset = f12have.hostQueryReset, .pNext = &f13};
    g_vk.query_reset = f12have.hostQueryReset;
    {   // Maxwell's warps have 32 threads, and the game's compute shaders count on it (votes, lane numbers, shuffles).
        // NVIDIA's subgroups do too; AMD's may have 64 and Intel's 8 or 16 unless a pipeline asks (build_compute).
        VkPhysicalDeviceVulkan13Properties p13 = {.sType = VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_VULKAN_1_3_PROPERTIES};
        VkPhysicalDeviceVulkan11Properties p11 = {.sType = VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_VULKAN_1_1_PROPERTIES, .pNext = &p13};
        VkPhysicalDeviceProperties2 p2 = {.sType = VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_PROPERTIES_2, .pNext = &p11};
        vkGetPhysicalDeviceProperties2(g_vk.phys, &p2);
        bool can = f13have.subgroupSizeControl && (p13.requiredSubgroupSizeStages & VK_SHADER_STAGE_COMPUTE_BIT) &&
                   p13.minSubgroupSize <= 32 && p13.maxSubgroupSize >= 32;
        g_vk.subgroup32 = can && p13.minSubgroupSize != p13.maxSubgroupSize;
        LOG("[vk] subgroups of %u threads (%u to %u)%s\n", p11.subgroupSize, p13.minSubgroupSize, p13.maxSubgroupSize,
            g_vk.subgroup32 ? ", 32 asked for where the game needs it" : p11.subgroupSize == 32 ? "" : ": the game's compute shaders expect 32");
    }
    if (upscaler) {
        f12.shaderFloat16 = f12have.shaderFloat16;
        f12.bufferDeviceAddress = f12have.bufferDeviceAddress;
        f13.subgroupSizeControl = f13have.subgroupSizeControl;
        f13.computeFullSubgroups = f13have.computeFullSubgroups;
    }
    VkPhysicalDeviceVulkan11Features f11 = {.sType = VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_VULKAN_1_1_FEATURES,
                                            .storageBuffer16BitAccess = VK_TRUE, .pNext = &f12};
    VkPhysicalDeviceFaultFeaturesEXT ff = {.sType = VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_FAULT_FEATURES_EXT, .deviceFault = VK_TRUE,
                                           .pNext = &f11};
    r2.pNext = fault ? (void *)&ff : (void *)&f11;
    VkPhysicalDeviceFeatures2 f = {.sType = VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_FEATURES_2,
                                   .pNext = robust2 ? (void *)&r2 : fault ? (void *)&ff : (void *)&f11};
    VkPhysicalDeviceGraphicsPipelineLibraryFeaturesEXT gplf = {.sType = VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_GRAPHICS_PIPELINE_LIBRARY_FEATURES_EXT,
                                                              .graphicsPipelineLibrary = VK_TRUE, .pNext = f.pNext};
    if (gpl) f.pNext = &gplf;
    VkPhysicalDevicePresentIdFeaturesKHR pidf = {.sType = VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_PRESENT_ID_FEATURES_KHR,
                                                 .presentId = VK_TRUE, .pNext = f.pNext};
    VkPhysicalDeviceAntiLagFeaturesAMD alf = {.sType = VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_ANTI_LAG_FEATURES_AMD,
                                              .antiLag = VK_TRUE, .pNext = f.pNext};
    if (ll_nv) f.pNext = &pidf;
    else if (ll_amd) f.pNext = &alf;
    VkPhysicalDeviceFeatures *b = &f.features, *h = &have.features;
    b->independentBlend = h->independentBlend;
    b->dualSrcBlend = h->dualSrcBlend;
    b->fillModeNonSolid = h->fillModeNonSolid;
    b->samplerAnisotropy = h->samplerAnisotropy;
    b->textureCompressionBC = h->textureCompressionBC;
    b->shaderInt64 = h->shaderInt64;
    b->depthBiasClamp = h->depthBiasClamp;
    b->depthClamp = h->depthClamp;
    g_vk.depth_clamp = h->depthClamp;
    b->occlusionQueryPrecise = h->occlusionQueryPrecise;
    g_vk.occ_precise = h->occlusionQueryPrecise;
    b->largePoints = h->largePoints;
    b->wideLines = h->wideLines;
    b->imageCubeArray = h->imageCubeArray;
    b->sampleRateShading = h->sampleRateShading;
    b->fragmentStoresAndAtomics = h->fragmentStoresAndAtomics;
    b->shaderStorageImageWriteWithoutFormat = h->shaderStorageImageWriteWithoutFormat;  // (Astral Chain: SUST)
    b->vertexPipelineStoresAndAtomics = h->vertexPipelineStoresAndAtomics;
    b->robustBufferAccess = h->robustBufferAccess;  // guest shaders index cbufs freely: keep OOB reads harmless
    b->shaderClipDistance = h->shaderClipDistance;
    if (!h->shaderInt64) LOG("[vk] warning: no shaderInt64 (64-bit address math in shaders)\n");
    float prio = 1.0f;
    VkDeviceQueueCreateInfo qi = {.sType = VK_STRUCTURE_TYPE_DEVICE_QUEUE_CREATE_INFO, .queueFamilyIndex = g_vk.qfam,
                                  .queueCount = 1, .pQueuePriorities = &prio};
    VkDeviceCreateInfo di = {.sType = VK_STRUCTURE_TYPE_DEVICE_CREATE_INFO, .pNext = &f, .queueCreateInfoCount = 1,
                             .pQueueCreateInfos = &qi, .enabledExtensionCount = n_ext, .ppEnabledExtensionNames = ext};
    VK_CHECK(vkCreateDevice(g_vk.phys, &di, NULL, &g_vk.dev));
    vkGetDeviceQueue(g_vk.dev, g_vk.qfam, 0, &g_vk.queue);
    void ll_init_device(void);
    ll_init_device();

    VmaAllocatorCreateInfo ai = {.physicalDevice = g_vk.phys, .device = g_vk.dev, .instance = g_vk.inst,
                                 .vulkanApiVersion = VK_API_VERSION_1_3,
                                 .flags = budget ? VMA_ALLOCATOR_CREATE_EXT_MEMORY_BUDGET_BIT : 0};
    VK_CHECK(vmaCreateAllocator(&ai, &g_vk.vma));
    LOG("[vk] memory budget extension: %s\n", budget ? "on" : "off");

    VkSemaphoreTypeCreateInfo st = {.sType = VK_STRUCTURE_TYPE_SEMAPHORE_TYPE_CREATE_INFO,
                                    .semaphoreType = VK_SEMAPHORE_TYPE_TIMELINE, .initialValue = 0};
    VkSemaphoreCreateInfo si = {.sType = VK_STRUCTURE_TYPE_SEMAPHORE_CREATE_INFO, .pNext = &st};
    VK_CHECK(vkCreateSemaphore(g_vk.dev, &si, NULL, &g_vk.timeline));
    VkCommandPoolCreateInfo pi = {.sType = VK_STRUCTURE_TYPE_COMMAND_POOL_CREATE_INFO,
                                  .flags = VK_COMMAND_POOL_CREATE_RESET_COMMAND_BUFFER_BIT, .queueFamilyIndex = g_vk.qfam};
    VK_CHECK(vkCreateCommandPool(g_vk.dev, &pi, NULL, &g_vk.pool));

    // pipeline cache: cache/vk_pipelines.bin (written by vk_pipeline_cache_save)
    size_t sz = 0;
    void *data = NULL;
    FILE *fp = fopen("cache/vk_pipelines.bin", "rb");
    if (fp) {
        fseek(fp, 0, SEEK_END);
        sz = (size_t)ftell(fp);
        fseek(fp, 0, SEEK_SET);
        data = malloc(sz);
        if (fread(data, 1, sz, fp) != sz) sz = 0;
        fclose(fp);
    }
    VkPipelineCacheCreateInfo pc = {.sType = VK_STRUCTURE_TYPE_PIPELINE_CACHE_CREATE_INFO, .initialDataSize = sz,
                                    .pInitialData = data};
    if (vkCreatePipelineCache(g_vk.dev, &pc, NULL, &g_vk.pcache) != VK_SUCCESS) {
        pc.initialDataSize = 0;
        VK_CHECK(vkCreatePipelineCache(g_vk.dev, &pc, NULL, &g_vk.pcache));
    }
    free(data);
}

void vk_pipeline_cache_save(void) {
    size_t sz = 0;
    if (vkGetPipelineCacheData(g_vk.dev, g_vk.pcache, &sz, NULL) != VK_SUCCESS || !sz) return;
    void *data = malloc(sz);
    if (vkGetPipelineCacheData(g_vk.dev, g_vk.pcache, &sz, data) == VK_SUCCESS) {
        mkdir("cache", 0755);
        FILE *f = fopen("cache/vk_pipelines.bin.tmp", "wb");
        if (f) {
            bool ok = fwrite(data, 1, sz, f) == sz;
            fclose(f);
            if (ok) { remove("cache/vk_pipelines.bin"); rename("cache/vk_pipelines.bin.tmp", "cache/vk_pipelines.bin"); }
        }
    }
    free(data);
}

// During play the save runs on its own thread: on the render thread it blocked the game, its sound thread included,
// for 100+ ms (34 MB), and cutscene sound fell behind the picture (an "AUDIO underrun" ~5 s after the last build).
static _Atomic int pcache_saving;
static void *pcache_save_thread(void *arg) {
    (void)arg;
    plat_thread_background();
    uint64_t t0 = plat_now_ns();
    vk_pipeline_cache_save();
    LOG("[vk] pipeline cache saved in %.0f ms (background)\n", (plat_now_ns() - t0) / 1e6);
    atomic_store(&pcache_saving, 0);
    return NULL;
}
static void vk_pipeline_cache_save_async(void) {
    if (atomic_exchange(&pcache_saving, 1)) return;
    pthread_t t;
    if (pthread_create(&t, NULL, pcache_save_thread, NULL) == 0) pthread_detach(t);
    else atomic_store(&pcache_saving, 0);
}

// ================================================================== low latency (issue #58)
// NVIDIA Reflex (VK_NV_low_latency2) or AMD Anti-Lag 2 (VK_AMD_anti_lag). Where the GPU is the limit, the game runs
// ahead of it (window images in flight, the game's own fences) and what was pressed waits in that queue. Both make the
// presenting game thread wait after a present until the driver judges the next frame can start just in time
// (vk_latency_sleep, from nvnQueuePresentTexture), so input is read later and shown sooner. Where the processor is the
// limit, or at 60 fps with the GPU idle part of the time, there is no queue and little changes.
// AC_LOW_LATENCY: 0 off (default), 1 on, 2 on + boost (NVIDIA: the GPU's clocks are kept up); live from the menu.
// Frames are numbered by the sleeps (ll_sim_id): a present carries the number of the frame the game made since the
// last sleep (vk_latency_present_id), submissions the number of the frame they render (ll_render_id).
extern volatile int ac_low_latency;  // (live_settings.h)
// The swapchain handle: the presenting thread replaces it, the game's thread sleeps on it (they differ with
// AC_ASYNC_SUBMIT).
static pthread_mutex_t ll_lock = PTHREAD_MUTEX_INITIALIZER;
static VkSemaphore ll_sem;
static uint64_t ll_sem_value;
static _Atomic uint64_t ll_sim_id = 1, ll_render_id;
static uint64_t ll_present_next, ll_present_cur;  // (presenting thread)
static int ll_mode_set = -1;                     // the mode the driver has (-1: none given since the swapchain was made)
static int ll_timeouts;
static volatile float ll_latency_ms;             // NVIDIA: frame start to GPU done, recent average (0: none yet)
static PFN_vkSetLatencySleepModeNV p_sleep_mode;
static PFN_vkLatencySleepNV p_sleep;
static PFN_vkSetLatencyMarkerNV p_marker;
static PFN_vkGetLatencyTimingsNV p_timings;
static PFN_vkAntiLagUpdateAMD p_antilag;

static int ll_mode(void) {
    int m = ac_low_latency;
    if (m < 0) {
        const char *e = getenv("AC_LOW_LATENCY");
        m = e && !strcmp(e, "2") ? 2 : e && !strcmp(e, "1") ? 1 : 0;
        ac_low_latency = m;
    }
    return m < 0 || m > 2 ? 0 : m;
}

void ll_init_device(void) {
    if (g_ll_kind == 1) {
        p_sleep_mode = (PFN_vkSetLatencySleepModeNV)vkGetDeviceProcAddr(g_vk.dev, "vkSetLatencySleepModeNV");
        p_sleep = (PFN_vkLatencySleepNV)vkGetDeviceProcAddr(g_vk.dev, "vkLatencySleepNV");
        p_marker = (PFN_vkSetLatencyMarkerNV)vkGetDeviceProcAddr(g_vk.dev, "vkSetLatencyMarkerNV");
        p_timings = (PFN_vkGetLatencyTimingsNV)vkGetDeviceProcAddr(g_vk.dev, "vkGetLatencyTimingsNV");
        VkSemaphoreTypeCreateInfo st = {.sType = VK_STRUCTURE_TYPE_SEMAPHORE_TYPE_CREATE_INFO,
                                        .semaphoreType = VK_SEMAPHORE_TYPE_TIMELINE, .initialValue = 0};
        VkSemaphoreCreateInfo si = {.sType = VK_STRUCTURE_TYPE_SEMAPHORE_CREATE_INFO, .pNext = &st};
        if (!p_sleep_mode || !p_sleep || !p_marker || !p_timings || vkCreateSemaphore(g_vk.dev, &si, NULL, &ll_sem) != VK_SUCCESS) {
            LOG("[latency] the driver lists VK_NV_low_latency2 but its functions are missing: off\n");
            g_ll_kind = 0;
        }
    } else if (g_ll_kind == 2) {
        p_antilag = (PFN_vkAntiLagUpdateAMD)vkGetDeviceProcAddr(g_vk.dev, "vkAntiLagUpdateAMD");
        if (!p_antilag) { LOG("[latency] the driver lists VK_AMD_anti_lag but not vkAntiLagUpdateAMD: off\n"); g_ll_kind = 0; }
    }
    if (g_ll_kind) LOG("[latency] mode at start: %s\n", (const char *[]){"off", "on", "on + boost"}[ll_mode()]);
}

static void ll_marker(uint64_t id, VkLatencyMarkerNV m) {
    if (g_ll_kind != 1 || !id || !g_vk.swapchain) return;
    VkSetLatencyMarkerInfoNV mi = {.sType = VK_STRUCTURE_TYPE_SET_LATENCY_MARKER_INFO_NV, .presentID = id, .marker = m};
    p_marker(g_vk.dev, g_vk.swapchain, &mi);
}

// The game's presenting thread, after each present and its 60 Hz pacing (nvnQueuePresentTexture): the next frame starts.
void vk_latency_sleep(void) {
    if (!g_ll_kind) return;
    int mode = ll_mode();
    uint64_t id = atomic_fetch_add(&ll_sim_id, 1) + 1;
    if (g_ll_kind == 2) {  // (the call itself waits)
        if (mode == ll_mode_set && !mode) return;
        VkAntiLagPresentationInfoAMD pi = {.sType = VK_STRUCTURE_TYPE_ANTI_LAG_PRESENTATION_INFO_AMD,
                                           .stage = VK_ANTI_LAG_STAGE_INPUT_AMD, .frameIndex = id};
        VkAntiLagDataAMD d = {.sType = VK_STRUCTURE_TYPE_ANTI_LAG_DATA_AMD, .mode = mode ? VK_ANTI_LAG_MODE_ON_AMD : VK_ANTI_LAG_MODE_OFF_AMD,
                              .pPresentationInfo = mode ? &pi : NULL};
        p_antilag(g_vk.dev, &d);
        if (mode != ll_mode_set) { ll_mode_set = mode; LOG("[latency] AMD Anti-Lag 2 %s\n", mode ? "on" : "off"); }
        return;
    }
    uint64_t wait = 0;
    pthread_mutex_lock(&ll_lock);
    if (g_vk.swapchain) {
        if (mode != ll_mode_set) {
            VkLatencySleepModeInfoNV mi = {.sType = VK_STRUCTURE_TYPE_LATENCY_SLEEP_MODE_INFO_NV, .lowLatencyMode = mode > 0,
                                           .lowLatencyBoost = mode == 2};
            VkResult r = p_sleep_mode(g_vk.dev, g_vk.swapchain, &mi);
            ll_mode_set = mode;
            LOG("[latency] NVIDIA Reflex %s%s\n", (const char *[]){"off", "on", "on + boost"}[mode], r == VK_SUCCESS ? "" : " (refused)");
        }
        if (mode && ll_timeouts < 20) {
            VkLatencySleepInfoNV si = {.sType = VK_STRUCTURE_TYPE_LATENCY_SLEEP_INFO_NV, .signalSemaphore = ll_sem, .value = ++ll_sem_value};
            if (p_sleep(g_vk.dev, g_vk.swapchain, &si) == VK_SUCCESS) wait = ll_sem_value;
        }
    }
    pthread_mutex_unlock(&ll_lock);
    if (wait) {
        VkSemaphoreWaitInfo wi = {.sType = VK_STRUCTURE_TYPE_SEMAPHORE_WAIT_INFO, .semaphoreCount = 1, .pSemaphores = &ll_sem,
                                  .pValues = &wait};
        if (vkWaitSemaphores(g_vk.dev, &wi, 100000000ull) == VK_TIMEOUT && ++ll_timeouts == 20)
            LOG("[latency] the driver's sleep ran past 100 ms 20 times: no more sleeps this session\n");
    }
    pthread_mutex_lock(&ll_lock);
    ll_marker(id, VK_LATENCY_MARKER_SIMULATION_START_NV);
    ll_marker(id, VK_LATENCY_MARKER_INPUT_SAMPLE_NV);
    pthread_mutex_unlock(&ll_lock);
}

// nvnQueuePresentTexture: the number of the frame the game made (vk_latency_frame), for the next backend_present.
uint64_t vk_latency_frame(void) { return atomic_load(&ll_sim_id); }
void vk_latency_present_id(uint64_t id) { ll_present_next = id; }
// (exec.c vk_submit_extra) the frame a submission renders; 0: none
uint64_t vk_latency_submit_id(void) { return g_ll_kind == 1 ? atomic_load(&ll_render_id) : 0; }

// NVIDIA: the driver's timings of recent frames (every 2 s, presenting thread): frame start to GPU done.
static void ll_timings(void) {
    static uint64_t last;
    uint64_t now = plat_now_ns();
    if (g_ll_kind != 1 || !g_vk.swapchain || now - last < 2000000000ull) return;
    last = now;
    static VkLatencyTimingsFrameReportNV r[64];
    for (int i = 0; i < 64; i++) r[i] = (VkLatencyTimingsFrameReportNV){.sType = VK_STRUCTURE_TYPE_LATENCY_TIMINGS_FRAME_REPORT_NV};
    VkGetLatencyMarkerInfoNV gi = {.sType = VK_STRUCTURE_TYPE_GET_LATENCY_MARKER_INFO_NV, .timingCount = 64, .pTimings = r};
    pthread_mutex_lock(&ll_lock);
    p_timings(g_vk.dev, g_vk.swapchain, &gi);
    pthread_mutex_unlock(&ll_lock);
    double sum = 0, gpu = 0, to_present = 0;
    int n = 0;
    for (uint32_t i = 0; i < gi.timingCount && i < 64; i++)
        if (r[i].simStartTimeUs && r[i].gpuRenderEndTimeUs > r[i].simStartTimeUs && r[i].gpuRenderEndTimeUs - r[i].simStartTimeUs < 1000000 &&
            r[i].presentStartTimeUs >= r[i].simStartTimeUs) {
            sum += (double)(r[i].gpuRenderEndTimeUs - r[i].simStartTimeUs);
            to_present += (double)(r[i].presentStartTimeUs - r[i].simStartTimeUs);
            if (r[i].gpuRenderEndTimeUs > r[i].gpuRenderStartTimeUs && r[i].gpuRenderStartTimeUs) gpu += (double)(r[i].gpuRenderEndTimeUs - r[i].gpuRenderStartTimeUs);
            n++;
        }
    if (!n) return;
    ll_latency_ms = (float)(sum / n / 1000.0);
    LOG("[latency] Reflex %s: frame start to GPU done %.1f ms (to its present %.1f ms; GPU busy %.1f ms; %d frames)\n",
        (const char *[]){"off", "on", "on + boost"}[ll_mode()], sum / n / 1000.0, to_present / n / 1000.0, gpu / n / 1000.0, n);
}

// (the performance overlay, las/menu.cpp)
const char *vk_latency_status(char *buf, int n) {
    int mode = ll_mode();
    static const char *const mn[] = {"off", "on", "on + boost"};
    if (!g_ll_kind) snprintf(buf, n, "not available");
    else if (g_ll_kind == 2) snprintf(buf, n, "Anti-Lag 2 %s", mode ? "on" : "off");
    else if (ll_latency_ms > 0) snprintf(buf, n, "Reflex %s, %.1f ms", mn[mode], ll_latency_ms);
    else snprintf(buf, n, "Reflex %s", mn[mode]);
    return buf;
}

// ================================================================== swapchain
static const char *g_present_mode_name = "";  // (the performance overlay, las/menu.cpp)
static VkPresentModeKHR present_mode(void) {
    // MAILBOX by default: the game paces itself (vi.c's emulated 60 Hz vsync), and with FIFO every submission
    // queued behind the one waiting for a window image, so the game's fence waits followed the presentation engine:
    // a throttled / captured / busy compositor slowed the whole game (4-21 fps with the GPU mostly idle; mailbox:
    // 60). No tearing. LARECOMP_VK_PRESENT=fifo|immediate|mailbox to choose.
    const char *e = getenv("LARECOMP_VK_PRESENT");
    VkPresentModeKHR want = !e || !strcmp(e, "mailbox") ? VK_PRESENT_MODE_MAILBOX_KHR
                          : !strcmp(e, "immediate") ? VK_PRESENT_MODE_IMMEDIATE_KHR : VK_PRESENT_MODE_FIFO_KHR;
    uint32_t n = 0;
    vkGetPhysicalDeviceSurfacePresentModesKHR(g_vk.phys, g_vk.surface, &n, NULL);
    VkPresentModeKHR m[16];
    if (n > 16) n = 16;
    vkGetPhysicalDeviceSurfacePresentModesKHR(g_vk.phys, g_vk.surface, &n, m);
    VkPresentModeKHR got = VK_PRESENT_MODE_FIFO_KHR;
    for (uint32_t i = 0; i < n; i++) if (m[i] == want) got = want;
    g_present_mode_name = got == VK_PRESENT_MODE_MAILBOX_KHR ? "Mailbox" : got == VK_PRESENT_MODE_IMMEDIATE_KHR ? "Immediate" : "FIFO (vsync)";
    static VkPresentModeKHR logged = (VkPresentModeKHR)-1;
    if (got != logged) {
        logged = got;
        LOG("[vk] present mode %s%s\n", got == VK_PRESENT_MODE_MAILBOX_KHR ? "mailbox"
            : got == VK_PRESENT_MODE_IMMEDIATE_KHR ? "immediate" : "fifo", got != want ? " (the one asked for is not supported)" : "");
    }
    return got;
}

static void create_swapchain(void) {
    VkSurfaceCapabilitiesKHR caps;
    VK_CHECK(vkGetPhysicalDeviceSurfaceCapabilitiesKHR(g_vk.phys, g_vk.surface, &caps));
    int w, h;
    window_size(&w, &h);
    VkExtent2D ext = caps.currentExtent.width != UINT32_MAX ? caps.currentExtent : (VkExtent2D){(uint32_t)w, (uint32_t)h};
    if (!ext.width || !ext.height) return;  // minimised
    uint32_t nf = 0;
    vkGetPhysicalDeviceSurfaceFormatsKHR(g_vk.phys, g_vk.surface, &nf, NULL);
    VkSurfaceFormatKHR fmts[64];
    if (nf > 64) nf = 64;
    vkGetPhysicalDeviceSurfaceFormatsKHR(g_vk.phys, g_vk.surface, &nf, fmts);
    // scanout shows the bytes the game wrote (see the raw views in the present pass): a UNORM swapchain like Metal's
    VkSurfaceFormatKHR sf = fmts[0];
    for (uint32_t i = 0; i < nf; i++)
        if (fmts[i].format == VK_FORMAT_B8G8R8A8_UNORM && fmts[i].colorSpace == VK_COLOR_SPACE_SRGB_NONLINEAR_KHR) { sf = fmts[i]; break; }
    int hdr10 = vk_hdr_surface_format(fmts, nf, &sf);  // AC_HDR=1: HDR10 where the display offers it (hdr.c)
    uint32_t count = caps.minImageCount + 1;
    if (caps.maxImageCount && count > caps.maxImageCount) count = caps.maxImageCount;
    if (count > 8) count = 8;
    VkSwapchainKHR old = g_vk.swapchain;
    VkSwapchainLatencyCreateInfoNV lci = {.sType = VK_STRUCTURE_TYPE_SWAPCHAIN_LATENCY_CREATE_INFO_NV, .latencyModeEnable = VK_TRUE};
    VkSwapchainCreateInfoKHR ci = {
        .pNext = g_ll_kind == 1 ? &lci : NULL,
        .sType = VK_STRUCTURE_TYPE_SWAPCHAIN_CREATE_INFO_KHR, .surface = g_vk.surface, .minImageCount = count,
        .imageFormat = sf.format, .imageColorSpace = sf.colorSpace, .imageExtent = ext, .imageArrayLayers = 1,
        .imageUsage = VK_IMAGE_USAGE_COLOR_ATTACHMENT_BIT | VK_IMAGE_USAGE_TRANSFER_SRC_BIT | VK_IMAGE_USAGE_TRANSFER_DST_BIT,
        .imageSharingMode = VK_SHARING_MODE_EXCLUSIVE, .preTransform = caps.currentTransform,
        .compositeAlpha = VK_COMPOSITE_ALPHA_OPAQUE_BIT_KHR, .presentMode = present_mode(), .clipped = VK_TRUE,
        .oldSwapchain = old};
    pthread_mutex_lock(&ll_lock);  // (the game's thread may be about to sleep on the old one: vk_latency_sleep)
    VkResult cr = vkCreateSwapchainKHR(g_vk.dev, &ci, NULL, &g_vk.swapchain);
    if (g_ll_kind == 1) ll_mode_set = -1;  // (a new swapchain starts with the mode off)
    pthread_mutex_unlock(&ll_lock);
    VK_CHECK(cr);
    for (uint32_t i = 0; i < g_vk.sc_count; i++) vkDestroyImageView(g_vk.dev, g_vk.sc_views[i], NULL);
    if (old) { pthread_mutex_lock(&ll_lock); vkDestroySwapchainKHR(g_vk.dev, old, NULL); pthread_mutex_unlock(&ll_lock); }
    g_vk.sc_format = sf.format;
    g_vk.sc_extent = ext;
    vk_hdr_swapchain(hdr10);
    vk_hdr_metadata(1);
    g_vk.sc_count = 8;
    vkGetSwapchainImagesKHR(g_vk.dev, g_vk.swapchain, &g_vk.sc_count, g_vk.sc_images);
    for (uint32_t i = 0; i < g_vk.sc_count; i++) {
        VkImageViewCreateInfo vi = {.sType = VK_STRUCTURE_TYPE_IMAGE_VIEW_CREATE_INFO, .image = g_vk.sc_images[i],
                                    .viewType = VK_IMAGE_VIEW_TYPE_2D, .format = sf.format,
                                    .subresourceRange = {VK_IMAGE_ASPECT_COLOR_BIT, 0, 1, 0, 1}};
        VK_CHECK(vkCreateImageView(g_vk.dev, &vi, NULL, &g_vk.sc_views[i]));
    }
}

static void recreate_swapchain(void) {
    vkDeviceWaitIdle(g_vk.dev);
    create_swapchain();
}

// ================================================================== frames (start screen and game)
// Acquire semaphores rotate per frame in flight; a slot is reused once the submission that waited on it is done.
#define FRAMES 3
static VkSemaphore acquire_sem[FRAMES], done_sem[8];
static uint64_t slot_seq[FRAMES];
static int slot;

static VkSemaphore binary_semaphore(void) {
    VkSemaphoreCreateInfo si = {.sType = VK_STRUCTURE_TYPE_SEMAPHORE_CREATE_INFO};
    VkSemaphore s;
    VK_CHECK(vkCreateSemaphore(g_vk.dev, &si, NULL, &s));
    return s;
}

static void image_barrier(VkCommandBuffer cb, VkImage img, VkImageLayout from, VkImageLayout to) {
    VkImageMemoryBarrier2 b = {.sType = VK_STRUCTURE_TYPE_IMAGE_MEMORY_BARRIER_2,
                               .srcStageMask = VK_PIPELINE_STAGE_2_ALL_COMMANDS_BIT, .srcAccessMask = VK_ACCESS_2_MEMORY_WRITE_BIT,
                               .dstStageMask = VK_PIPELINE_STAGE_2_ALL_COMMANDS_BIT,
                               .dstAccessMask = VK_ACCESS_2_MEMORY_READ_BIT | VK_ACCESS_2_MEMORY_WRITE_BIT,
                               .oldLayout = from, .newLayout = to, .image = img,
                               .subresourceRange = {VK_IMAGE_ASPECT_COLOR_BIT, 0, 1, 0, 1},
                               .srcQueueFamilyIndex = VK_QUEUE_FAMILY_IGNORED, .dstQueueFamilyIndex = VK_QUEUE_FAMILY_IGNORED};
    VkDependencyInfo di = {.sType = VK_STRUCTURE_TYPE_DEPENDENCY_INFO, .imageMemoryBarrierCount = 1, .pImageMemoryBarriers = &b};
    vkCmdPipelineBarrier2(cb, &di);
}

typedef struct { uint32_t image; VkSemaphore acquired; bool ok; } Frame;
static Frame cur_frame;

// Acquire the next window image and begin rendering into it (cleared to `clear`). Returns false when there is
// nothing to draw into (minimised window).
bool vk_frame_begin(const float clear[4]) {
    cur_frame.ok = false;
    int w, h;
    window_size(&w, &h);
    if (!w || !h) return false;  // minimised
    if (!g_vk.swapchain || (uint32_t)w != g_vk.sc_extent.width || (uint32_t)h != g_vk.sc_extent.height) recreate_swapchain();
    if (!g_vk.swapchain) return false;
    static int trace = -1;
    if (trace < 0) trace = getenv("LARECOMP_VK_TRACE") != NULL;
    if (trace) LOG("[vk] frame begin %dx%d (swapchain %ux%u)\n", w, h, g_vk.sc_extent.width, g_vk.sc_extent.height);
    slot = (slot + 1) % FRAMES;
    if (!acquire_sem[slot]) acquire_sem[slot] = binary_semaphore();
    vk_wait_seq(slot_seq[slot]);
    VkResult r = vkAcquireNextImageKHR(g_vk.dev, g_vk.swapchain, UINT64_MAX, acquire_sem[slot], VK_NULL_HANDLE, &cur_frame.image);
    if (r == VK_ERROR_OUT_OF_DATE_KHR) {
        recreate_swapchain();
        r = vkAcquireNextImageKHR(g_vk.dev, g_vk.swapchain, UINT64_MAX, acquire_sem[slot], VK_NULL_HANDLE, &cur_frame.image);
    }
    if (r != VK_SUCCESS && r != VK_SUBOPTIMAL_KHR) { LOG("[vk] acquire failed: %d\n", r); return false; }
    cur_frame.acquired = acquire_sem[slot];
    slot_seq[slot] = vk_pending_seq();
    VkCommandBuffer cb = vk_cmd();
    image_barrier(cb, g_vk.sc_images[cur_frame.image], VK_IMAGE_LAYOUT_UNDEFINED, VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL);
    VkRenderingAttachmentInfo ca = {.sType = VK_STRUCTURE_TYPE_RENDERING_ATTACHMENT_INFO, .imageView = g_vk.sc_views[cur_frame.image],
                                    .imageLayout = VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL,
                                    .loadOp = VK_ATTACHMENT_LOAD_OP_CLEAR, .storeOp = VK_ATTACHMENT_STORE_OP_STORE,
                                    .clearValue.color.float32 = {clear[0], clear[1], clear[2], clear[3]}};
    VkRenderingInfo ri = {.sType = VK_STRUCTURE_TYPE_RENDERING_INFO, .renderArea = {{0, 0}, g_vk.sc_extent}, .layerCount = 1,
                          .colorAttachmentCount = 1, .pColorAttachments = &ca};
    vkCmdBeginRendering(cb, &ri);
    VkViewport vp = {0, 0, (float)g_vk.sc_extent.width, (float)g_vk.sc_extent.height, 0, 1};
    VkRect2D sc = {{0, 0}, g_vk.sc_extent};
    vkCmdSetViewport(cb, 0, 1, &vp);
    vkCmdSetScissor(cb, 0, 1, &sc);
    cur_frame.ok = true;
    return true;
}

// Passes of their own between vk_frame_begin and vk_frame_end (exec.c post passes): end the window image's
// rendering, and begin it again keeping what was drawn.
void vk_frame_suspend(void) {
    if (cur_frame.ok) vkCmdEndRendering(vk_cmd());
}
void vk_frame_resume(void) {
    if (!cur_frame.ok) return;
    VkCommandBuffer cb = vk_cmd();
    VkRenderingAttachmentInfo ca = {.sType = VK_STRUCTURE_TYPE_RENDERING_ATTACHMENT_INFO, .imageView = g_vk.sc_views[cur_frame.image],
                                    .imageLayout = VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL,
                                    .loadOp = VK_ATTACHMENT_LOAD_OP_LOAD, .storeOp = VK_ATTACHMENT_STORE_OP_STORE};
    VkRenderingInfo ri = {.sType = VK_STRUCTURE_TYPE_RENDERING_INFO, .renderArea = {{0, 0}, g_vk.sc_extent}, .layerCount = 1,
                          .colorAttachmentCount = 1, .pColorAttachments = &ca};
    vkCmdBeginRendering(cb, &ri);
    VkViewport vp = {0, 0, (float)g_vk.sc_extent.width, (float)g_vk.sc_extent.height, 0, 1};
    VkRect2D sc = {{0, 0}, g_vk.sc_extent};
    vkCmdSetViewport(cb, 0, 1, &vp);
    vkCmdSetScissor(cb, 0, 1, &sc);
}

VkExtent2D vk_frame_extent(void) { return g_vk.sc_extent; }
void *vk_frame_cmd(void) { return (void *)vk_cmd(); }

static void save_window_image(VkCommandBuffer cb, VkSpan *out) {
    uint32_t w = g_vk.sc_extent.width, h = g_vk.sc_extent.height;
    *out = vk_readback((uint64_t)w * h * 4);
    image_barrier(cb, g_vk.sc_images[cur_frame.image], VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL, VK_IMAGE_LAYOUT_TRANSFER_SRC_OPTIMAL);
    VkBufferImageCopy rg = {.bufferOffset = out->off, .imageSubresource = {VK_IMAGE_ASPECT_COLOR_BIT, 0, 0, 1},
                            .imageExtent = {w, h, 1}};
    vkCmdCopyImageToBuffer(cb, g_vk.sc_images[cur_frame.image], VK_IMAGE_LAYOUT_TRANSFER_SRC_OPTIMAL, out->buf, 1, &rg);
    image_barrier(cb, g_vk.sc_images[cur_frame.image], VK_IMAGE_LAYOUT_TRANSFER_SRC_OPTIMAL, VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL);
}

// End rendering into the window image and present it. shot_path: also save the window image as PNG.
void vk_frame_end(const char *shot_path) {
    if (!cur_frame.ok) return;
    VkCommandBuffer cb = vk_cmd();
    vkCmdEndRendering(cb);
    VkSpan shot = {0};
    if (shot_path) save_window_image(cb, &shot);
    image_barrier(cb, g_vk.sc_images[cur_frame.image], VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL, VK_IMAGE_LAYOUT_PRESENT_SRC_KHR);
    uint32_t img = cur_frame.image;
    if (!done_sem[img]) done_sem[img] = binary_semaphore();
    uint64_t seq = vk_pending_seq();
    vk_submit_extra(cur_frame.acquired, done_sem[img], VK_NULL_HANDLE);
    // low latency: the frame's number (vk_latency_present_id), its present marked for the driver
    uint64_t lid = ll_present_cur;
    ll_present_cur = 0;
    VkPresentIdKHR pid = {.sType = VK_STRUCTURE_TYPE_PRESENT_ID_KHR, .swapchainCount = 1, .pPresentIds = &lid};
    if (lid) {
        ll_marker(lid, VK_LATENCY_MARKER_RENDERSUBMIT_END_NV);
        ll_marker(lid, VK_LATENCY_MARKER_PRESENT_START_NV);
        if (g_ll_kind == 2 && ll_mode()) {
            VkAntiLagPresentationInfoAMD api = {.sType = VK_STRUCTURE_TYPE_ANTI_LAG_PRESENTATION_INFO_AMD,
                                                .stage = VK_ANTI_LAG_STAGE_PRESENT_AMD, .frameIndex = lid};
            VkAntiLagDataAMD d = {.sType = VK_STRUCTURE_TYPE_ANTI_LAG_DATA_AMD, .mode = VK_ANTI_LAG_MODE_ON_AMD, .pPresentationInfo = &api};
            p_antilag(g_vk.dev, &d);
        }
    }
    VkPresentInfoKHR pi = {.sType = VK_STRUCTURE_TYPE_PRESENT_INFO_KHR, .waitSemaphoreCount = 1, .pWaitSemaphores = &done_sem[img],
                           .swapchainCount = 1, .pSwapchains = &g_vk.swapchain, .pImageIndices = &img,
                           .pNext = lid && g_ll_kind == 1 ? &pid : NULL};
    VkResult r = vkQueuePresentKHR(g_vk.queue, &pi);
    if (lid) {
        ll_marker(lid, VK_LATENCY_MARKER_PRESENT_END_NV);
        atomic_store(&ll_render_id, lid + 1);  // (later submissions render the next frame)
    }
    if (r == VK_ERROR_OUT_OF_DATE_KHR || r == VK_SUBOPTIMAL_KHR) recreate_swapchain();
    cur_frame.ok = false;
    if (shot_path) {
        vk_wait_seq(seq);
        uint32_t w = g_vk.sc_extent.width, h = g_vk.sc_extent.height;
        uint8_t *px = shot.ptr;
        bool bgr = g_vk.sc_format == VK_FORMAT_B8G8R8A8_UNORM || g_vk.sc_format == VK_FORMAT_B8G8R8A8_SRGB;
        if (g_vk.sc_format == VK_FORMAT_A2B10G10R10_UNORM_PACK32 || g_vk.sc_format == VK_FORMAT_A2R10G10B10_UNORM_PACK32)
            vk_hdr_to_srgb8(px, (size_t)w * h, g_vk.sc_format == VK_FORMAT_A2R10G10B10_UNORM_PACK32);  // (HDR10: PQ codes)
        for (uint64_t i = 0; bgr && i < (uint64_t)w * h; i++) { uint8_t t = px[i * 4]; px[i * 4] = px[i * 4 + 2]; px[i * 4 + 2] = t; }
        for (uint64_t i = 0; i < (uint64_t)w * h; i++) px[i * 4 + 3] = 255;
        vk_save_png(shot_path, px, w, h);
    }
}

// Astral Chain: uncompressed PNG (stored deflate blocks) instead of SDL_SavePNG.
static uint32_t png_crc(uint32_t c, const uint8_t *p, size_t n) {
    for (size_t i = 0; i < n; i++) { c ^= p[i]; for (int k = 0; k < 8; k++) c = (c >> 1) ^ (0xEDB88320u & -(c & 1)); }
    return c;
}
static void png_chunk(FILE *f, const char *type, const uint8_t *data, uint32_t n) {
    uint8_t len[4] = {n >> 24, n >> 16, n >> 8, n};
    fwrite(len, 1, 4, f);
    fwrite(type, 1, 4, f);
    if (n) fwrite(data, 1, n, f);
    uint32_t c = ~png_crc(png_crc(~0u, (const uint8_t *)type, 4), data, n);
    uint8_t crc[4] = {c >> 24, c >> 16, c >> 8, c};
    fwrite(crc, 1, 4, f);
}
void vk_save_png(const char *path, const uint8_t *rgba, uint32_t w, uint32_t h) {
    {
        // LARECOMP_DEBUG_IF_DARK=<x0>,<y0>,<x1>,<y1>,<level>[,<first frame>] (fractions of the window; with screenshots):
        // debug-dump the next frame once a screenshot's mean brightness in that box falls below level (0-255), to catch
        // a glitch whose moment varies from run to run
        static int dark_done;
        const char *e = getenv("LARECOMP_DEBUG_IF_DARK");
        float box[6] = {0, 0, 0, 0, 0, 0};
        extern uint64_t vk_frame_counter(void);
        if (e && !dark_done && sscanf(e, "%f,%f,%f,%f,%f,%f", &box[0], &box[1], &box[2], &box[3], &box[4], &box[5]) >= 5 &&
            vk_frame_counter() >= (uint64_t)box[5]) {
            uint32_t x0 = (uint32_t)(box[0] * w), y0 = (uint32_t)(box[1] * h), x1 = (uint32_t)(box[2] * w), y1 = (uint32_t)(box[3] * h);
            double sum = 0;
            uint64_t n = 0;
            for (uint32_t y = y0; y < y1 && y < h; y++)
                for (uint32_t x = x0; x < x1 && x < w; x++, n++) {
                    const uint8_t *p = rgba + ((uint64_t)y * w + x) * 4;
                    sum += 0.299 * p[0] + 0.587 * p[1] + 0.114 * p[2];
                }
            if (n && sum / n < box[4]) {
                extern volatile int g_debug_frame_request;
                g_debug_frame_request = 1;
                dark_done = 1;
                LOG("[debug] %s: box brightness %.1f below %.1f, dumping the next frame\n", path, sum / n, box[4]);
            }
        }
    }
    FILE *f = fopen(path, "wb");
    size_t row = (size_t)w * 4 + 1, raw = row * h, blocks = (raw + 65534) / 65535;
    uint8_t *z = f ? malloc(2 + raw + blocks * 5 + 4) : NULL;
    if (!z) { if (f) fclose(f); LOG("[vk] saving %s failed\n", path); return; }
    static const uint8_t sig[8] = {137, 'P', 'N', 'G', 13, 10, 26, 10};
    fwrite(sig, 1, 8, f);
    uint8_t ihdr[13] = {w >> 24, w >> 16, w >> 8, w, h >> 24, h >> 16, h >> 8, h, 8, 6, 0, 0, 0};
    png_chunk(f, "IHDR", ihdr, 13);
    size_t o = 0, done = 0;
    uint32_t a = 1, b = 0;
    z[o++] = 0x78; z[o++] = 0x01;
    while (done < raw) {
        size_t n = raw - done < 65535 ? raw - done : 65535;
        z[o++] = done + n == raw;
        z[o++] = n; z[o++] = n >> 8; z[o++] = ~n; z[o++] = ~n >> 8;
        for (size_t i = 0; i < n; i++, done++) {
            size_t y = done / row, x = done % row;
            uint8_t v = x ? rgba[y * w * 4 + x - 1] : 0;
            z[o++] = v;
            a = (a + v) % 65521;
            b = (b + a) % 65521;
        }
    }
    uint32_t ad = (b << 16) | a;
    z[o++] = ad >> 24; z[o++] = ad >> 16; z[o++] = ad >> 8; z[o++] = ad;
    png_chunk(f, "IDAT", z, (uint32_t)o);
    png_chunk(f, "IEND", NULL, 0);
    free(z);
    if (fclose(f)) LOG("[vk] saving %s failed\n", path);
    else LOG("[vk] saved %s (%ux%u)\n", path, w, h);
}

// ================================================================== game presentation (metal.m backend_present)
// Draws the game's image into the window with the widescreen crop, then the overlay menu.
extern void vk_present_draw(VkCommandBuffer cb, TexBackend *b, float vx, float vy, float vw, float vh, const float pv[8]);
void renderer_submit(void);
void renderer_set_scale(float sx, float sy);
uint64_t renderer_present_count(void);
void renderer_save_texture_tex(TexBackend *b, const char *path);

static uint64_t frames, total_frames, g_frame_counter;
uint64_t renderer_present_count(void) { return total_frames; }
uint64_t vk_frame_counter(void) { return g_frame_counter; }
static float g_shot_crop[4] = {0, 0, 1, 1};
static double last_fps_time;
static NvnTexture *g_last_presented;

const float *vk_shot_crop(void) { return g_shot_crop; }

// (the performance overlay, las/menu.cpp) the window's size, the size of the game's picture shown in it, the GPU's
// name, the presentation mode
static int g_image_size[2];
void vk_perf_sizes(int *win_w, int *win_h, int *img_w, int *img_h) {
    *win_w = (int)g_vk.sc_extent.width; *win_h = (int)g_vk.sc_extent.height;
    *img_w = g_image_size[0]; *img_h = g_image_size[1];
}
const char *vk_perf_gpu_name(void) { return g_vk.props.deviceName; }
// The GPU's Windows adapter id (LUID: the low 32 bits, then the high), to pick its counters out of Windows' (laptops
// with two GPUs: the game also has counters on the other one, for its window). 0 when the driver gives none.
int vk_perf_luid(uint32_t *hi, uint32_t *lo) {
    VkPhysicalDeviceIDProperties id = {.sType = VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_ID_PROPERTIES};
    VkPhysicalDeviceProperties2 p = {.sType = VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_PROPERTIES_2, .pNext = &id};
    vkGetPhysicalDeviceProperties2(g_vk.phys, &p);
    if (!id.deviceLUIDValid) return 0;
    memcpy(lo, id.deviceLUID, 4);
    memcpy(hi, id.deviceLUID + 4, 4);
    return 1;
}
const char *vk_perf_present_mode(void) { return g_present_mode_name; }

// nvnWindowSetCrop: the part of the window texture that is shown. Astral Chain in handheld mode (AC_HANDHELD=1)
// renders 1280x720 into the top left of its 1600x900 window textures and crops to it. An empty crop: the whole texture.
static int g_present_crop[4];
void backend_present_crop(const int crop[4]) { memcpy(g_present_crop, crop, sizeof g_present_crop); }

void vk_ss_forget_presented(void) { g_last_presented = NULL; }  // (savestate.h)
void backend_present(NvnTexture *t);
void backend_represent(void) {
    if (g_last_presented) backend_present(g_last_presented);
    else SDL_Delay(16);
}

void backend_present(NvnTexture *t) {
    g_last_presented = t;
    ll_present_cur = ll_present_next;  // (low latency: 0 for a repeat, backend_represent)
    ll_present_next = 0;
    if (ll_present_cur) {
        ll_marker(ll_present_cur, VK_LATENCY_MARKER_SIMULATION_END_NV);
        ll_marker(ll_present_cur, VK_LATENCY_MARKER_RENDERSUBMIT_START_NV);
    }
    TexBackend *b = vk_tex(t, true);
    b->presented = true;
    vk_end_pass();
    static const float black[4] = {0, 0, 0, 1};
    uint64_t t0 = SDL_GetTicksNS();
    bool have = vk_frame_begin(black);
    uint64_t nd = SDL_GetTicksNS() - t0;
    if (nd > 30000000) {
        static int warned;
        if (warned++ < 20) LOG("[vk] acquire blocked %llums\n", (unsigned long long)(nd / 1000000));
    }
    if (have) {
        // Astral Chain: the game image fills the window at its own aspect ratio (letterboxed), rendered at the
        // game's resolution (render scale 1). No widescreen crop or dynamic resolution.
        double dw = g_vk.sc_extent.width, dh = g_vk.sc_extent.height, gw = t->width ? t->width : dw, gh = t->height ? t->height : dh;
        float uv[4] = {0, 0, 1, 1};
        const int *cr = g_present_crop;
        if (t->width && t->height && cr[2] > 0 && cr[3] > 0 && cr[0] >= 0 && cr[1] >= 0 &&
            cr[0] + cr[2] <= t->width && cr[1] + cr[3] <= t->height) {
            uv[0] = (float)cr[0] / t->width; uv[1] = (float)cr[1] / t->height;
            uv[2] = (float)cr[2] / t->width; uv[3] = (float)cr[3] / t->height;
            gw = cr[2]; gh = cr[3];
        }
        memcpy(g_shot_crop, uv, sizeof uv);
        g_image_size[0] = (int)gw; g_image_size[1] = (int)gh;
        double k = dw / gw < dh / gh ? dw / gw : dh / gh, vw = gw * k, vh = gh * k, vx = (dw - vw) / 2, vy = (dh - vh) / 2;
        renderer_set_scale(1.0f, 1.0f);
        VkCommandBuffer cb = vk_cmd();
        float pv[8] = {renderer_origin_lower_left() ? 1.0f : 0.0f, 0, 0, 0, uv[0], uv[1], uv[2], uv[3]};
        vk_present_draw(cb, b, (float)vx, (float)vy, (float)vw, (float)vh, pv);
        // Astral Chain: the in-game settings menu over the picture (menu.cpp; nothing while it is closed).
        // (test) AC_MENU_AT=<frame>: open it at that frame (AC_MENU_PAGE=1: on the HUD layout).
        static long menu_at = -1;
        if (menu_at < 0) menu_at = getenv("AC_MENU_AT") ? atol(getenv("AC_MENU_AT")) : 0;
        if (menu_at && (long)total_frames + 1 == menu_at) {
            extern volatile long ac_menu_open, ac_menu_page;
            ac_menu_page = getenv("AC_MENU_PAGE") ? atol(getenv("AC_MENU_PAGE")) : 0;
            ac_menu_open = 1;
        }
        extern int menu_render(void *cmd, uint32_t w, uint32_t h);
        uint32_t ww = g_vk.sc_extent.width, wh = g_vk.sc_extent.height;
        if (vk_hdr_ui_needed()) {  // (HDR: the menu through an image of its own, then blended on at the HUD's white)
            vk_frame_suspend();
            int drew = 0;
            if (vk_hdr_ui_begin(cb, ww, wh)) {
                drew = menu_render((void *)cb, ww, wh);
                vkCmdEndRendering(cb);
                vk_full_barrier(cb);
            }
            vk_frame_resume();
            if (drew) vk_hdr_ui_compose(cb, ww, wh);
        } else menu_render((void *)cb, ww, wh);
        vk_hdr_metadata(0);
        extern void vk_perf_frame_end(void);
        vk_perf_frame_end();
        static long win_shot = -1;
        if (win_shot < 0) win_shot = getenv("LARECOMP_WINDOW_SHOT") ? atol(getenv("LARECOMP_WINDOW_SHOT")) : 0;
        bool shot = win_shot && (long)total_frames + 1 == win_shot;
        vk_frame_end(shot ? "window.png" : NULL);
        vk_hdr_after_present();
        ll_timings();
    } else {
        renderer_submit();
        ll_present_cur = 0;
    }
    extern void vk_prof_frame(uint64_t frame, uint64_t present_ns);
    vk_prof_frame(total_frames, SDL_GetTicksNS() - t0);
    frames++;
    total_frames++;
    extern void vk_tu_frame(void);  // (temporal.c: the next frame's jitter)
    vk_tu_frame();
    g_frame_counter++;
    vk_ao_frame();  // (ambient occlusion, ao.c: the frame state starts over)
    extern void vk_pace_frame(void);
    vk_pace_frame();  // (exec.c: the game's 30 fps mode when frames don't fit 60)
    static long slow_ms = -1;
    if (slow_ms < 0) slow_ms = getenv("LARECOMP_SLOW_FRAME_MS") ? atol(getenv("LARECOMP_SLOW_FRAME_MS")) : 0;
    static long slow_until = -1;  // LARECOMP_SLOW_FRAME_UNTIL=<frame>: the stall ends there (frame pacing recovery tests)
    if (slow_until < 0) slow_until = getenv("LARECOMP_SLOW_FRAME_UNTIL") ? atol(getenv("LARECOMP_SLOW_FRAME_UNTIL")) : 0;
    static long slow_from = -1;  // LARECOMP_SLOW_FRAME_FROM=<frame>: the stall starts there (default 2600)
    if (slow_from < 0) slow_from = getenv("LARECOMP_SLOW_FRAME_FROM") ? atol(getenv("LARECOMP_SLOW_FRAME_FROM")) : 2601;
    static long slow_every = -1;  // LARECOMP_SLOW_FRAME_EVERY=<n>: only every n-th frame of that range
    if (slow_every < 0) slow_every = getenv("LARECOMP_SLOW_FRAME_EVERY") ? atol(getenv("LARECOMP_SLOW_FRAME_EVERY")) : 1;
    if (slow_ms > 0 && (long)total_frames >= slow_from && (!slow_until || (long)total_frames < slow_until) &&
        (slow_every <= 1 || ((long)total_frames - slow_from) % slow_every == 0))
        SDL_Delay((Uint32)slow_ms);
    for (const char *p = getenv("LARECOMP_STALLS"); p && *p;) {  // <frame>:<ms>,...: single stalls (A/V sync tests)
        long at = strtol(p, (char **)&p, 10), ms = *p == ':' ? strtol(p + 1, (char **)&p, 10) : 0;
        if (at == (long)total_frames && ms > 0) SDL_Delay((Uint32)ms);
        if (*p == ',') p++; else break;
    }
    extern void vk_level_change_check(void);
    vk_level_change_check();
    {   // The pipeline cache was only written at a clean exit, which closing the window or the watchdog never reaches:
        // every session rebuilt every pipeline, and cutscenes stalled behind their audio on first sight. Save it
        // once new builds have settled (5 s without one).
        extern _Atomic unsigned long long vk_pipelines_built;
        static unsigned long long saved_count, seen_count;
        static uint64_t seen_ns;
        unsigned long long built = atomic_load(&vk_pipelines_built);
        uint64_t now_ns = plat_now_ns();
        if (built != seen_count) { seen_count = built; seen_ns = now_ns; }
        else if (built != saved_count && now_ns - seen_ns > 5000000000ull) { saved_count = built; vk_pipeline_cache_save_async(); }
    }
    {   // textures the game created but has not drawn yet (textures.c)
        extern void vk_texture_warmup(void);
        vk_texture_warmup();
    }
    {   // recorded pipelines of programs that became ready (exec.c)
        extern void vk_pipeline_warmup(void);
        vk_pipeline_warmup();
    }
    static long shot_every = -1;
    if (shot_every < 0) { const char *e = getenv("LARECOMP_SCREENSHOT_EVERY"); shot_every = e ? atol(e) : 0; }
    extern bool g_debug_frame;
    static long debug_at = -1;
    if (debug_at < 0) { const char *e = getenv("LARECOMP_DEBUG_FRAME"); debug_at = e ? atol(e) : 0; }
    extern volatile int g_debug_frame_request;
    if (g_debug_frame_request) { g_debug_frame_request = 0; debug_at = (long)total_frames + 1; }
    // LARECOMP_DEBUG_FRAMES=<n> (with LARECOMP_DEBUG_FRAME / F9): dump n consecutive frames (build/pass_<frame>_NNN.png)
    static long debug_n = -1;
    if (debug_n < 0) { const char *e = getenv("LARECOMP_DEBUG_FRAMES"); debug_n = e && atol(e) > 1 ? atol(e) : 1; }
    g_debug_frame = debug_at && total_frames >= (uint64_t)debug_at && total_frames < (uint64_t)debug_at + (uint64_t)debug_n;
    {   // LARECOMP_GPUPROF_AT=<frame>[,<frame>...]: GPU time per pass of those frames ("[gpuprof]" in the log)
        extern bool g_gpuprof_frame;
        extern void vk_gpuprof_report(void);
        bool was_profiled = g_gpuprof_frame;
        if (g_gpuprof_frame) { g_gpuprof_frame = false; vk_gpuprof_report(); }
        const char *e = getenv("LARECOMP_GPUPROF_AT");
        for (const char *p = e; p && *p;) {
            long at = strtol(p, (char **)&p, 10);
            if (at == (long)total_frames) { g_gpuprof_frame = true; break; }
            if (*p == ',') p++; else break;
        }
        // Astral Chain: LARECOMP_GPUPROF_EVERY=<frames> profiles a frame every that many frames (players' reports:
        // where the GPU time goes in whatever they play; each profiled frame stalls briefly).
        static long every = -1;
        if (every < 0) { const char *v = getenv("LARECOMP_GPUPROF_EVERY"); every = v ? atol(v) : 0; if (every < 0) every = 0; }
        if (every && !was_profiled && !g_gpuprof_frame && total_frames && total_frames % (uint64_t)every == 0) {
            g_gpuprof_frame = true;
            LOG("[gpuprof] frame %llu (LARECOMP_GPUPROF_EVERY)\n", (unsigned long long)total_frames);
        }
        // Astral Chain: LARECOMP_GPUPROF_AUTO=1 profiles the frame after a slow one (> 250 ms present to present), up
        // to 12 per session. Off by default: a profiled frame took ~850 ms, counted as slow and profiled the next one,
        // ~10 s of near-freeze after a single slow frame in play. A profiled frame never triggers another.
        static uint64_t prev_ns, auto_profiles;
        static int auto_on = -1;
        if (auto_on < 0) auto_on = getenv("LARECOMP_GPUPROF_AUTO") != NULL;
        uint64_t now_ns = plat_now_ns();
        if (auto_on && !was_profiled && prev_ns && now_ns - prev_ns > 250000000ull && auto_profiles < 12 && !g_gpuprof_frame) {
            auto_profiles++;
            g_gpuprof_frame = true;
            LOG("[gpuprof] frame %llu took %.0f ms: profiling the next frame\n", (unsigned long long)total_frames, (now_ns - prev_ns) / 1e6);
        }
        prev_ns = now_ns;
    }
    if (g_debug_frame) LOG("===== debug frame %llu =====\n", (unsigned long long)total_frames);
    {   // LARECOMP_SHOT_AT=<frame>,<frame>,... (ascending): the game image at those frames -> build/frames/frame_N.png
        static const char *next;
        static int init;
        if (!init) { init = 1; next = getenv("LARECOMP_SHOT_AT"); if (next) mkdir("frames", 0755); }
        while (next && *next) {
            long at = strtol(next, (char **)&next, 10);
            if ((long)total_frames < at) { while (next > getenv("LARECOMP_SHOT_AT") && next[-1] != ',') next--; break; }
            if ((long)total_frames == at) {
                char path[256];
                snprintf(path, sizeof path, "frames/frame_%05llu.png", (unsigned long long)total_frames);
                renderer_save_texture_tex(b, path);
            }
            if (*next == ',') next++;
        }
    }
    static long shot_from = -1;
    if (shot_from < 0) { const char *e = getenv("LARECOMP_SCREENSHOT_FROM"); shot_from = e ? atol(e) : 0; }
    if (shot_every && total_frames % shot_every == 0 && (long)total_frames >= shot_from) {
        char path[256];
        if (shot_from) mkdir("frames", 0755);
        snprintf(path, sizeof path, shot_from ? "frames/frame_%05llu.png" : "frame_%05llu.png",
                 (unsigned long long)total_frames);
        if (shot_from) LOG("[shot] frame %llu at %.4f s\n", (unsigned long long)total_frames, plat_now_ns() / 1e9);  // (A/V sync)
        renderer_save_texture_tex(b, path);
        // a series (SCREENSHOT_FROM) runs on until LARECOMP_WINDOW_SHOT exits
        if (getenv("LARECOMP_EXIT_AFTER_SHOT") && !shot_from) { fflush(stderr); _exit(0); }
    }
    {
        extern void renderer_capture_tex(TexBackend *b, uint64_t frame);
        renderer_capture_tex(b, total_frames);  // LARECOMP_CAPTURE (exec.c)
    }
    double now = SDL_GetTicks() / 1000.0;
    static double fps_iv = -1, prev_present, max_gap;
    if (fps_iv < 0) fps_iv = getenv("LARECOMP_FPS_INTERVAL") ? atof(getenv("LARECOMP_FPS_INTERVAL")) : 2.0;
    if (prev_present > 0 && now - prev_present > max_gap) max_gap = now - prev_present;
    prev_present = now;
    if (now - last_fps_time >= fps_iv) {
        if (last_fps_time > 0)
            LOG("[vk] t=%.1f frame %llu %.1f fps max %.0fms level %s (%s)\n", now, (unsigned long long)total_frames,
                frames / (now - last_fps_time), max_gap * 1000.0, "-", renderer_stats());
        max_gap = 0;
        frames = 0;
        last_fps_time = now;
    }
}

// ================================================================== initialisation
// Astral Chain: no UI thread. nvnDeviceInitialize -> backend_init runs on the game's host thread and opens the
// runtime's Win32 window; the runtime pumps its messages (app_window.h) between guest instructions.
void vk_exec_init(void);
void vk_shaders_init(void);

// At process exit: let the GPU finish and keep the pipeline cache.
static void exit_handler(void) {
    if (g_vk.dev) {
        vkDeviceWaitIdle(g_vk.dev);
        for (int i = 0; i < 2000 && atomic_load(&pcache_saving); i++) SDL_Delay(1);  // (a background save writes the same file)
        vk_pipeline_cache_save();
    }
    fflush(stdout);
    fflush(stderr);
}

static void window_init(void) {
    if (window) return;
    window = (HWND)nvn_host_window();
    if (!window) FATAL("no host window for Vulkan presentation\n");
    atexit(exit_handler);
    create_instance();
    VkWin32SurfaceCreateInfoKHR si = {.sType = VK_STRUCTURE_TYPE_WIN32_SURFACE_CREATE_INFO_KHR,
                                      .hinstance = GetModuleHandleW(NULL), .hwnd = window};
    VK_CHECK(vkCreateWin32SurfaceKHR(g_vk.inst, &si, NULL, &g_vk.surface));
    pick_device();
    create_device();
    create_swapchain();
    vk_exec_init();
    vk_shaders_init();
}

// Every file below folder, recursively (exec.c vk_gpu_warm: the game's shader files).
void vk_walk_files(const char *folder, void (*fn)(const char *path, void *ctx), void *ctx) {
    char pattern[MAX_PATH];
    snprintf(pattern, sizeof pattern, "%s/*", folder);
    WIN32_FIND_DATAA fd;
    HANDLE h = FindFirstFileA(pattern, &fd);
    if (h == INVALID_HANDLE_VALUE) return;
    do {
        if (fd.cFileName[0] == '.') continue;
        char path[MAX_PATH];
        snprintf(path, sizeof path, "%s/%s", folder, fd.cFileName);
        if (fd.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) vk_walk_files(path, fn, ctx);
        else fn(path, ctx);
    } while (FindNextFileA(h, &fd));
    FindClose(h);
}

// AC_GPU_WARM (exec.c vk_gpu_warm): Vulkan on the GPU the game uses, without the game's window or a swapchain (a
// hidden window gives the surface the device choice checks presentation against).
void vk_init_for_warm(void) {
    if (window) return;
    WNDCLASSW wc = {.lpfnWndProc = DefWindowProcW, .hInstance = GetModuleHandleW(NULL), .lpszClassName = L"AstralChainGpuWarm"};
    RegisterClassW(&wc);
    window = CreateWindowExW(0, wc.lpszClassName, L"", WS_POPUP, 0, 0, 16, 16, NULL, NULL, wc.hInstance, NULL);
    if (!window) FATAL("no window for the GPU warm-up\n");
    create_instance();
    VkWin32SurfaceCreateInfoKHR si = {.sType = VK_STRUCTURE_TYPE_WIN32_SURFACE_CREATE_INFO_KHR,
                                      .hinstance = GetModuleHandleW(NULL), .hwnd = window};
    VK_CHECK(vkCreateWin32SurfaceKHR(g_vk.inst, &si, NULL, &g_vk.surface));
    pick_device();
    create_device();
    vk_exec_init();
    vk_shaders_init();
}

void backend_init(void) {
    window_init();
    LOG("[vk] %s, swapchain %ux%u\n", g_vk.props.deviceName, g_vk.sc_extent.width, g_vk.sc_extent.height);
}

void backend_clear_window(void) {
    static const float black[4] = {0, 0, 0, 1};
    if (g_vk.dev && vk_frame_begin(black)) vk_frame_end(NULL);
}
