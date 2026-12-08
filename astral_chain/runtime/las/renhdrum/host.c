// HD Rumble through RenHDrum (issue #61): what the bridge (renhdrum_recomp_bridge.c, vendored, see README.md) needs
// from its host. The bridge itself is driven from hid_service.h: the SDL controller thread loads it and attaches the
// pad it opens; the game's vibration values go to it as they arrive.
#include <windows.h>
#include <stdarg.h>
#include <stdint.h>
#include <stdio.h>

void hos_log(const char *fmt, ...) {
    va_list a;
    va_start(a, fmt);
    printf("[hd rumble] ");
    vprintf(fmt, a);
    printf("\n");
    va_end(a);
    fflush(stdout);
}

int64_t hos_now_ns(void) {
    static LARGE_INTEGER freq;
    LARGE_INTEGER c;
    if (!freq.QuadPart) QueryPerformanceFrequency(&freq);
    QueryPerformanceCounter(&c);
    return (int64_t)((double)c.QuadPart * 1e9 / (double)freq.QuadPart);
}

// The game's SDL3.dll (tools\sdl3, loaded by hid_service.h): the DualSense's audio-driven haptics need SDL's audio.
int hos_sdl_init(uint32_t subsystems) {
    HMODULE m = GetModuleHandleA("SDL3.dll");
    if (!m) return 0;
    unsigned char (*init)(uint32_t) = (unsigned char (*)(uint32_t))(void *)GetProcAddress(m, "SDL_InitSubSystem");
    return init && init(subsystems);
}
