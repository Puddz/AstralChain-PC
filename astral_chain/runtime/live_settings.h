/* In-game settings menu: the runtime's half. The menu itself (las/menu.cpp, Dear ImGui) runs on the render thread,
 * drawn over the game picture; F1 or Minus+Plus on a controller opens and closes it (app_window.h, hid_service.h).
 * While it is open the game gets no input.
 *
 * The runtime never calls into the menu (the diagnostic null backend has none): it publishes window input through a
 * ring and the controller through a few words, and the menu reads them; the menu applies a change through
 * ac_setting_apply. Settings the runtime reads once at startup are made live here; the others apply at the next start
 * (the menu says so). */
volatile LONG ac_menu_open;                    /* 1 while the menu is up */
volatile LONG ac_menu_close_request;           /* the menu asks to close (its button, B): app_pump closes it */
volatile LONG ac_menu_quit_request;            /* Quit game, confirmed: app_pump closes the window, as Alt+F4 does */
volatile LONG ac_menu_modal;                   /* 1 while the menu asks whether to quit: Esc answers it, not the menu */
volatile LONG ac_menu_page;                    /* what the menu shows: 0 the settings (F1), 1 the HUD layout (F2) */
typedef struct { int kind,a,b; } AcMenuEvent;  /* kind 1 mouse move (x, y), 2 button (0 left 1 right 2 middle, down),
                                                * 3 wheel (notches * 120, horizontal), 4 key (virtual key, down),
                                                * 5 character (UTF-16 unit) */
AcMenuEvent ac_menu_events[256];
volatile LONG ac_menu_head,ac_menu_tail;       /* (written by the window thread, read by the render thread) */
volatile LONG ac_menu_pad_buttons,ac_menu_pad_lx,ac_menu_pad_ly;  /* the controllers while the menu is up */
volatile int ac_prompt_style=-1;  /* AC_PROMPTS: 0 auto (default), 1 keyboard and mouse, 2 Switch, 3 Xbox, 4 PlayStation */
volatile int ac_prompt_device;    /* last used (auto icons): 0 keyboard/mouse, 1 Xbox pad, 2 Switch pad, 3 PlayStation pad */
volatile int ac_mouse_look=-1;    /* AC_MOUSE_LOOK (button prompts show a mouse for the camera) */
volatile int ac_cutscene_30=-1;   /* AC_CUTSCENE_FPS=30, from the next cutscene on */
volatile int ac_ignore_focus=-1;  /* AC_IGNORE_FOCUS=1 */
volatile int ac_upscaler=-1;      /* AC_UPSCALER=fsr1 (las/nvn/vulkan/exec.c post_process) */
volatile float ac_fsr_sharpness=-1;  /* AC_FSR_SHARPNESS */
volatile float ac_temporal_sharpness=-1;  /* AC_TEMPORAL_SHARPNESS: 0 to 1, FSR 3.1 / 4's own sharpening (las/nvn/vulkan/temporal.c) */
volatile int ac_ao=-1;            /* AC_AO=low|high: ambient occlusion (las/nvn/vulkan/ao.c; 0 off, 1 low, 2 high) */
/* 5.1 sound (AC_SURROUND=1, wave_output.h): what goes out (0 stereo, 1 the 5.1 mix to the device, 2 the 5.1 mix
 * folded down to stereo here; -1 no sound output yet) and the device's channel count, for the menu; and a gain per
 * speaker in dB (front left, right, centre, LFE, side left, right; AC_GAIN_FL, _FR, _C, _LFE, _SL, _SR; -30 to +10);
 * ac_sub_bass: AC_SUB_BASS=1, the other speakers' bass to the subwoofer (wave_output.h) */
volatile int ac_audio_mode=-1,ac_audio_device_channels;
volatile int ac_speaker_gain[6],ac_sub_bass;
static const char *const ac_gain_keys[6]={"gain_fl","gain_fr","gain_c","gain_lfe","gain_sl","gain_sr"};
void ac_speaker_gain_init(void) {
 static int done;if(done) return;done=1;  /* (once: later changes come from the menu) */
 static const char *const names[6]={"AC_GAIN_FL","AC_GAIN_FR","AC_GAIN_C","AC_GAIN_LFE","AC_GAIN_SL","AC_GAIN_SR"};
 {char v[4];DWORD n=GetEnvironmentVariableA("AC_SUB_BASS",v,sizeof(v));ac_sub_bass=n==1 && v[0]=='1';}
 for(int i=0;i<6;i++) if(names[i]) {
  char v[8];DWORD n=GetEnvironmentVariableA(names[i],v,sizeof(v));
  int g=n && n<sizeof(v) ? atoi(v) : 0;ac_speaker_gain[i]=g<-30 ? -30 : g>10 ? 10 : g;
 }
}
/* HDR output (AC_HDR=1, las/nvn/vulkan/hdr.c): what the window shows (0 SDR, 1 HDR10, 2 HDR asked for but the display
 * offers no HDR10 format, 3 the AC_HDR_FORCE test), and the brightnesses in nits (AC_HDR_PEAK_NITS 400-10000,
 * AC_HDR_GAME_NITS and AC_HDR_UI_NITS 80-500) and the highlights' hue correction (AC_HDR_HUE 0-100); -1 not read yet */
volatile int ac_hdr_state,ac_hdr_peak=-1,ac_hdr_game=-1,ac_hdr_ui=-1,ac_hdr_hue=-1;
volatile int ac_hd_rumble=-1;   /* AC_HD_RUMBLE=1: the game's vibration through RenHDrum (hid_service.h, issue #61) */
volatile int ac_low_latency=-1; /* AC_LOW_LATENCY=1 on, 2 on + boost: NVIDIA Reflex / AMD Anti-Lag 2 (las/nvn/vulkan/device.c, issue #58) */
volatile int ac_uncapped=-1;     /* AC_UNCAPPED=1: no 60 FPS pacing in gameplay (nvn_hle.h nvn_present_pace) */
volatile int ac_in_cutscene;      /* (svc #0xB1: the game reports its cutscene mode each frame) */
volatile LONG ac_game_steps;      /* (svc #0xB1 calls: game frames, for input recordings, input_record.h) */
volatile int ac_fps_counter=-1;  /* AC_FPS_COUNTER=1: frames per second in the corner, 2: the detailed panel (las/menu.cpp) */
volatile int ac_fps_corner=-1;   /* AC_FPS_CORNER=tl, tr, bl, br: the corner it is drawn in (0-3; issue #30); ml, mr: half way down a side (4, 5; issue #43) */
volatile int ac_title_credit=-1;  /* "Port by Puddz" on the title screen (las/menu.cpp); AC_TITLE_CREDIT=0: off */
volatile int ac_title_own_twin=-1;  /* AC_TITLE_OWN_TWIN=1: the title shows the player's twin (svc #0xB4) */
volatile int ac_hud_edges=-1;    /* AC_HUD_EDGES=1: wider than 16:9, the HUD's side panels at the screen's edges (exec.c) */
int ac_hud_edges_on(void) {
 if(ac_hud_edges<0) {char v[4];DWORD n=GetEnvironmentVariableA("AC_HUD_EDGES",v,sizeof(v));ac_hud_edges=n==1 && v[0]=='1';}
 return ac_hud_edges;
}
/* The HUD layout (F2, las/menu.cpp; userdata\launcher.ini hud_layout, or AC_HUD_LAYOUT; the menu reads it before
 * the first frame): with AC_HUD_EDGES, for each corner's panels (top left, bottom left, top right, bottom right) how far
 * they move toward the screen's edge (0-100% of the band beside the 16:9 area) and down (in 1/720ths of the height;
 * negative: up). (las/nvn/vulkan/exec.c) */
volatile int ac_hud_layout[4][2]={{100,0},{100,0},{100,0},{100,0}};
/* The size of the HUD's corner panels, percent (F2; launcher.ini hud_scale, or AC_HUD_SCALE: 50-150), at any aspect:
 * each panel is made larger or smaller about its own corner (exec.c) */
volatile int ac_hud_scale=100;
volatile long ac_hud_seen;       /* the gameplay HUD was drawn wider than 16:9 (exec.c): the menu says once that F2 places it */
volatile LONG ac_hud_hidden;     /* F3 (app_window.h; AC_HUD_HIDDEN=1 from the start): the game's HUD and menus are not drawn (exec.c; issue #35) */
/* Save states (savestate.h): what F6 or F7 did last (1 saved, 2 loaded, 3 not saved, 4 no state to load, 5 not
 * loaded) and when (GetTickCount64): the menu says so for a moment */
volatile long ac_ss_note;
volatile unsigned long long ac_ss_note_tick;
volatile unsigned long long ac_hud_hidden_tick;  /* when F3 last changed it (GetTickCount64): the menu says so for a moment */
volatile int ac_swap_ab=-1;      /* AC_SWAP_AB=1: the controllers' A and B swapped (hid_service.h, las/button_prompts.c) */

/* Swap A and B: the bottom face button (Xbox A, PlayStation cross) is the Switch's A, which confirms and talks, and the
 * right one its B. By default the buttons go by position, as on the Switch, where A is on the right. */
int ac_swap_ab_on(void) {
 if(ac_swap_ab<0) {char v[4];DWORD n=GetEnvironmentVariableA("AC_SWAP_AB",v,sizeof(v));ac_swap_ab=n==1 && v[0]=='1';}
 return ac_swap_ab;
}

int ac_prompt_parse(const char *v) {
 if(!v || !*v || !strcmp(v,"auto")) return 0;
 if(!strcmp(v,"keyboard")) return 1;
 if(!strcmp(v,"switch") || !strcmp(v,"0")) return 2;
 if(!strcmp(v,"xbox")) return 3;
 if(!strcmp(v,"playstation")) return 4;
 return 0;
}
static void menu_set_open(int open);  /* (app_window.h) */
static void menu_push(int kind,int a,int b) {
 LONG head=ac_menu_head;
 if(head-ac_menu_tail>=256) return;  /* (full: the menu is not drawing) */
 ac_menu_events[head&255]=(AcMenuEvent){kind,a,b};
 MemoryBarrier();
 InterlockedExchange(&ac_menu_head,head+1);
}
