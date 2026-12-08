// Astral Chain PC launcher: install, compile shaders, play (with or without diagnostics) and settings, in one window.
// It drives the same Python steps and guard script as setup.cmd and "Play Astral Chain.cmd", without console windows.
// Build: python launcher/build.py (Windows' own C# 5 compiler; the exe needs only the .NET Framework 4 of Windows 10/11).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

// (the exe's version information, shown in its Properties: an exe with none looks unusual to some virus scanners)
[assembly: System.Reflection.AssemblyTitle("Astral Chain PC Launcher")]
[assembly: System.Reflection.AssemblyDescription("Astral Chain PC Launcher: installs and starts the Astral Chain PC port from your own game dump")]
[assembly: System.Reflection.AssemblyProduct("Astral Chain PC")]
[assembly: System.Reflection.AssemblyCompany("Puddz (github.com/Puddz/AstralChain-PC)")]
[assembly: System.Reflection.AssemblyCopyright("Open source: github.com/Puddz/AstralChain-PC")]
[assembly: System.Reflection.AssemblyVersion("1.0.0.0")]
[assembly: System.Reflection.AssemblyFileVersion("1.0.0.0")]

namespace AstralChainLauncher
{
    static class Program
    {
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool SetProcessDPIAware();

        [STAThread]
        static void Main()
        {
            try { SetProcessDPIAware(); } catch { }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            string project = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
            if (!File.Exists(Path.Combine(project, @"astral_chain\setup_game.py")))
            {
                MessageBox.Show("Put this launcher in the Astral Chain PC folder (the one with setup.cmd and the " +
                    "astral_chain folder), then start it from there.", "Astral Chain PC", MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
                return;
            }
            if (project.IndexOfAny(new[] { '[', ']' }) >= 0)
            {
                MessageBox.Show("This folder's path has [ or ] in it:\n\n" + project + "\n\nSetup and the game's start " +
                    "cannot work with that. Rename the folder (or move it), then start the launcher again. Moving " +
                    "the whole folder keeps your saves and settings (they are in its userdata folder).",
                    "Astral Chain PC", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            Application.Run(new MainForm(project));
        }
    }

    // ------------------------------------------------------------------------------------------------ settings
    enum OptKind { Check, Choice, Number, Text, Folder }
    enum OptTarget { Game, Setup, Launcher }

    class Opt
    {
        public string Key, Group, Label, Help, Default;
        public OptKind Kind;
        public OptTarget Target;
        public string[] Choices;      // Choice: "value|label"
        public Func<string, string> Env; // value -> "NAME=value;..." ("" for none)
        public int Min, Max, Step;  // (Step: the arrows' step; 0: 1 for a range of 100 or less, else 100)
    }

    static class Options
    {
        public static readonly List<Opt> All = new List<Opt>();

        static Opt Add(string key, string group, string label, string help, OptKind kind, string def, OptTarget target,
            Func<string, string> env)
        {
            var o = new Opt { Key = key, Group = group, Label = label, Help = help, Kind = kind, Default = def,
                Target = target, Env = env };
            All.Add(o);
            return o;
        }

        static Func<string, string> When(string value, string env) { return v => v == value ? env : ""; }

        static Options()
        {
            Add("uncapped", "Game", "Uncapped frame rate (experimental)",
                "Gameplay is not held to 60 fps; cutscenes stay at 60. With Vsync (Presentation mode), the display's " +
                "refresh rate is the limit. Gains are small where the CPU is the limit. Also in the game's menu (F1).",
                OptKind.Check, "0", OptTarget.Game, When("1", "AC_UNCAPPED=1"));
            Add("cutscene_fps_30", "Game", "Cutscenes at 30 fps, as on the Switch",
                "Off: in-game cutscenes run at 60 fps like the rest of the game.", OptKind.Check, "0",
                OptTarget.Game, When("1", "AC_CUTSCENE_FPS=30"));
            Add("ignore_focus", "Game", "Keep running while the game window is minimized",
                "Off: the game pauses while minimized, as on the Switch's home menu. Switching to another window " +
                "never pauses it; it only stops keyboard input.", OptKind.Check, "0",
                OptTarget.Game, When("1", "AC_IGNORE_FOCUS=1"));
            Add("save_snapshots", "Game", "Back up each save",
                "Every time the game saves, a copy goes next to the save in userdata\\saves (the newest 30 are kept).", OptKind.Check, "1",
                OptTarget.Game, When("0", "AC_SAVE_SNAPSHOTS=0"));
            Add("audio_resync", "Sound", "Skip sound gaps after a stall to stay in sync",
                "After a hitch, up to 0.3 s of sound is skipped so it does not fall behind the picture.",
                OptKind.Check, "1", OptTarget.Game, When("0", "AC_AUDIO_RESYNC=0"));
            Add("cut_carry", "Sound", "Keep cutscene cuts on time at 60 fps",
                "Off: cuts end as in the original code, each up to a frame early at 60 fps (sound drifts ahead).",
                OptKind.Check, "1", OptTarget.Game, When("0", "AC_CUT_CARRY=0"));
            Add("surround", "Sound", "5.1 surround sound (experimental)",
                "The game mixes its sound for six speakers instead of two, as it can on the Switch: effects and " +
                "voices around you come from behind too; music and cutscenes stay in front. For Windows set to 5.1 " +
                "or 7.1 speakers (a receiver or speaker set). Headphones and stereo speakers get the mix folded back " +
                "to stereo, which sounds like the stereo mix. From captainj-sparrow's Astral Chain port. The in-game " +
                "menu (F1) says what goes out. Applies the next time you press Play.",
                OptKind.Check, "0", OptTarget.Game, When("1", "AC_SURROUND=1"));
            foreach (var sp in new[] { new[] { "fl", "Front left (dB)", "FL" }, new[] { "fr", "Front right (dB)", "FR" },
                new[] { "c", "Centre (dB)", "C" }, new[] { "lfe", "Subwoofer (dB)", "LFE" }, new[] { "sl", "Surround left (dB)", "SL" },
                new[] { "sr", "Surround right (dB)", "SR" } })
            {
                string name = "AC_GAIN_" + sp[2];
                var gain = Add("gain_" + sp[0], "Sound", sp[1],
                    "With 5.1 surround sound: the volume of this speaker, in dB, from -30 to +10 (0: as the game mixes " +
                    "it). The game sends little to the centre, and nothing of its own to the subwoofer (LFE): turn on " +
                    "the bass to the subwoofer for it. Also in the in-game " +
                    "menu (F1), where it applies at once.",
                    OptKind.Number, "0", OptTarget.Game, v => v == "0" ? "" : name + "=" + v);
                gain.Min = -30; gain.Max = 10;
            }
            Add("sub_bass", "Sound", "Bass to the subwoofer",
                "With 5.1 surround sound: the bass (below 120 Hz) of the other five speakers also goes to the " +
                "subwoofer, at its volume above (10 dB down, as receivers expect). The other speakers keep their bass. " +
                "Leave it off when your receiver already sends the bass to the subwoofer. From captainj-sparrow's " +
                "Astral Chain port. Also in the in-game menu (F1), where it applies at once.",
                OptKind.Check, "0", OptTarget.Game, When("1", "AC_SUB_BASS=1"));
            Add("fullscreen", "Display", "Start in fullscreen",
                "The game window covers the whole screen, without borders (the display mode is not changed). " +
                "F11 or Alt+Enter switches between fullscreen and a window at any time.",
                OptKind.Check, "0", OptTarget.Game, When("1", "AC_FULLSCREEN=1"));
            var fps = Add("fps_counter", "Display", "Show the frame rate",
                "In a corner of the game window. Frame rate: frames per second and the average frame time. " +
                "Detailed: also a frame time graph, the slowest frames (1% and 0.1% lows), GPU and CPU load, video " +
                "and system memory, the GPU's temperature, power and clock where its driver gives them (NVIDIA, AMD), " +
                "and the window, picture and 3D render sizes. Also in the in-game menu (F1).",
                OptKind.Choice, "0", OptTarget.Game, v => v == "1" || v == "2" ? "AC_FPS_COUNTER=" + v : "");
            fps.Choices = new[] { "0|Off (default)", "1|Frame rate", "2|Detailed" };
            var fpsCorner = Add("fps_corner", "Display", "Frame rate: position",
                "Where in the game window the frame rate is shown: a corner, or half way down the left or right side, " +
                "which the game's own HUD leaves free. Also in the in-game menu (F1).",
                OptKind.Choice, "tl", OptTarget.Game, v => v == "tr" || v == "bl" || v == "br" || v == "ml" || v == "mr" ? "AC_FPS_CORNER=" + v : "");
            fpsCorner.Choices = new[] { "tl|Top left (default)", "tr|Top right", "ml|Middle left", "mr|Middle right", "bl|Bottom left", "br|Bottom right" };
            Add("port_credit", "Display", "Show \"Port by Puddz\" on the title screen",
                "A small credit above the version number while the title screen shows (on by default). Also in the " +
                "in-game menu (F1).",
                OptKind.Check, "1", OptTarget.Game, When("0", "AC_TITLE_CREDIT=0"));
            Add("title_own_twin", "Display", "Title screen shows the twin you play as",
                "The title screen shows a twin standing on a roof. The game picks the twin you did not choose (from " +
                "your newest save); with this on it shows the one you play as. Also in the in-game menu (F1).",
                OptKind.Check, "0", OptTarget.Game, When("1", "AC_TITLE_OWN_TWIN=1"));
            var present = Add("present", "Display", "Presentation mode",
                "Mailbox: no tearing, the game paces itself (default). Vsync (FIFO): waits for the display, can slow " +
                "the game when the desktop is busy. Immediate: tearing, lowest latency.", OptKind.Choice, "mailbox",
                OptTarget.Game, v => v == "mailbox" ? "" : "LARECOMP_VK_PRESENT=" + v);
            present.Choices = new[] { "mailbox|Mailbox (default)", "fifo|Vsync (FIFO)", "immediate|Immediate" };
            var lowLatency = Add("low_latency", "Display", "Low latency mode (experimental)",
                "NVIDIA Reflex or AMD Anti-Lag 2, whichever your GPU's driver offers: the game no longer runs ahead " +
                "of the GPU, so what you press shows sooner. Helps where the GPU is the limit; at a steady 60 fps " +
                "with GPU time to spare it changes little. On + boost (NVIDIA): the GPU's clocks are kept up. The " +
                "detailed frame rate display shows whether it is on. Also in the in-game menu (F1). Tested on an RTX 4090: no " +
                "noticeable difference there (that GPU was never the limit, even at 4K); not yet tried on a slower GPU.",
                OptKind.Choice, "0", OptTarget.Game, v => v == "1" || v == "2" ? "AC_LOW_LATENCY=" + v : "");
            lowLatency.Choices = new[] { "0|Off (default)", "1|On", "2|On + boost" };
            var resolution = Add("resolution", "Display", "Render resolution (experimental)",
                "The size the game draws its picture at. 1600x900 is the Switch's docked resolution (default, with " +
                "the game's own dynamic resolution). Smaller sizes (down to 854x480) are for slow GPUs: the game " +
                "draws its 3D view at that size and scales it up (a softer picture; the HUD stays sharp), so the " +
                "graphics card has less to do " +
                "(a slow processor is not helped). Larger sizes are sharper and need a faster GPU; 3840x2160 is " +
                "the largest. The 21:9 and 32:9 sizes are for ultrawide screens, 48:9 for three screens side by side: the 3D view gets wider and the HUD " +
                "stays 16:9 in the middle (or at the screen's edges: the option below). Handheld mode keeps 1280x720 and ignores the sizes below it. " +
                "Applies the next time you press Play.", OptKind.Choice,
                "1600x900", OptTarget.Game, v => v == "1600x900" ? "" : "AC_RESOLUTION=" + v);
            resolution.Choices = new[] { "854x480|854x480 (480p)", "960x540|960x540 (540p)", "1280x720|1280x720 (720p)",
                "1600x900|1600x900 (default)", "1920x1080|1920x1080", "2560x1440|2560x1440",
                "3840x2160|3840x2160", "2560x1080|2560x1080 (21:9)", "3440x1440|3440x1440 (21:9)",
                "3840x1080|3840x1080 (32:9)", "5120x1440|5120x1440 (32:9)",
                "5760x1080|5760x1080 (48:9)", "7680x1440|7680x1440 (48:9, drawn at 6788x1272)" };
            var upscaler = Add("upscaler", "Display", "Window scaling",
                "How the finished picture is enlarged when the window or screen is larger than the render resolution. " +
                "Smooth: plain scaling (default). " +
                "AMD FSR 1: edge-aware upscaling and sharpening, crisper on 1440p and 4K screens; works on any GPU. " +
                "It has no effect when the window is not larger than the picture.", OptKind.Choice, "off",
                OptTarget.Game, v => v == "fsr1" ? "AC_UPSCALER=fsr1" : "");
            upscaler.Choices = new[] { "off|Smooth (default)", "fsr1|AMD FSR 1" };
            var sharpen = Add("fsr_sharpness", "Display", "Window scaling: FSR 1 sharpening",
                "How much FSR 1 sharpens after upscaling. Only used with AMD FSR 1 as the window scaling.", OptKind.Choice, "0.2",
                OptTarget.Game, v => v == "0.2" ? "" : "AC_FSR_SHARPNESS=" + v);
            sharpen.Choices = new[] { "0|Strong", "0.2|Normal (default)", "0.5|Light", "1|Very light" };
            var aniso = Add("aniso", "Display", "Anisotropic filtering",
                "Keeps textures seen at a slant sharp, such as the ground in the distance. The game's own: what the " +
                "game asks for, as on the Switch (default). 4x, 8x, 16x: at least that much on the textures the " +
                "game repeats across surfaces; higher is sharper and costs a little GPU time. Applies the next time you press Play.",
                OptKind.Choice, "0", OptTarget.Game, v => v == "4" || v == "8" || v == "16" ? "AC_ANISO=" + v : "");
            aniso.Choices = new[] { "0|The game's own (default)", "4|4x", "8|8x", "16|16x" };
            var ao = Add("ao", "Display", "Ambient occlusion",
                "Darkens creases, corners and the ground under characters and objects, where little of the surrounding " +
                "light reaches. The game has none of its own. Low and high darken alike; high searches more directions " +
                "for a little more GPU time. From captainj-sparrow's Astral Chain port. Also in the in-game menu (F1).",
                OptKind.Choice, "off", OptTarget.Game, v => v == "low" || v == "high" ? "AC_AO=" + v : "");
            ao.Choices = new[] { "off|Off (default)", "low|Low", "high|High" };
            Add("hdr", "Display", "HDR output (experimental)",
                "On an HDR display: highlights brighter than the game's white, such as lights, neon signs, fire and " +
                "the sky; the rest of the picture looks as in SDR. Needs \"Use HDR\" on in Windows' display " +
                "settings for that screen (without it the picture stays SDR). The HUD and menus keep their own " +
                "brightness. From captainj-sparrow's Astral Chain port. The in-game menu (F1) says whether it is on. " +
                "Applies the next time you press Play.",
                OptKind.Check, "0", OptTarget.Game, When("1", "AC_HDR=1"));
            foreach (var hn in new[] {
                new[] { "hdr_peak", "Peak brightness (nits)", "AC_HDR_PEAK_NITS", "1000", "400", "10000",
                    "With HDR output: your display's brightest, in nits (its HDR peak; 1000 by default). The highlights go up to it." },
                new[] { "hdr_game", "Game brightness (nits)", "AC_HDR_GAME_NITS", "203", "80", "500",
                    "With HDR output: the picture's white (\"paper white\"), in nits. 203 by default, the HDR standard's; higher is brighter." },
                new[] { "hdr_ui", "HUD and menu brightness (nits)", "AC_HDR_UI_NITS", "203", "80", "500",
                    "With HDR output: the white of the HUD, the game's menus and this port's menu, in nits (203 by default)." },
                new[] { "hdr_hue", "Highlight hue correction (%)", "AC_HDR_HUE", "80", "0", "100",
                    "With HDR output: 100 keeps bright colours (fire, sparks) turning towards white as in the game's own " +
                    "picture; 0 keeps them saturated. 80 by default." } })
            {
                string name = hn[2], def = hn[3];
                var o = Add(hn[0], "Display", hn[1], hn[6] + " Also in the in-game menu (F1), where it applies at once.",
                    OptKind.Number, def, OptTarget.Game, v => v == def ? "" : name + "=" + v);
                o.Min = int.Parse(hn[4]); o.Max = int.Parse(hn[5]); o.Step = hn[0] == "hdr_peak" ? 50 : hn[0] == "hdr_hue" ? 5 : 1;
            }
            var shadows = Add("shadow_res", "Display", "Shadow resolution",
                "How finely the shadows of characters and objects are drawn. The game's own: as on the Switch, where " +
                "their edges show as blocks from close up or at a high resolution (default). 2x, 4x, 8x: the shadow " +
                "map that many times finer each way, so the blocks get that much smaller. It takes video memory: " +
                "about 250 MB at 4x, 1 GB at 8x. Applies the next time you press Play.",
                OptKind.Choice, "1", OptTarget.Game, v => v == "2" || v == "4" || v == "8" ? "AC_SHADOW_SCALE=" + v : "");
            shadows.Choices = new[] { "1|The game's own (default)", "2|2x", "4|4x", "8|8x (1 GB of video memory)" };
            Add("hud_edges", "Display", "Ultrawide: HUD at the screen's edges",
                "With a render resolution wider than 16:9 (21:9, 32:9, 48:9), the HUD's side panels (health, Legion, " +
                "minimap, objectives, tutorials) move to the left and right edges of the screen instead of staying in " +
                "the middle 16:9 area. Markers over characters and targets, subtitles and menus stay where they are. " +
                "Also in the game's menu (F1), where it changes at once. In the game, F2 opens the HUD layout: how far " +
                "each corner's panels move toward the edge, and up or down. F3 in the game hides the whole HUD (for " +
                "screenshots) and shows it again.",
                OptKind.Check, "0", OptTarget.Game, When("1", "AC_HUD_EDGES=1"));
            Add("handheld", "Display", "Handheld mode: render at 1280x720",
                "The game runs as on a Switch out of its dock: it renders at 1280x720 instead of 1600x900, for GPUs " +
                "that cannot hold 60 fps. The picture is scaled to the window as before. Applies the next time you press Play.",
                OptKind.Check, "0", OptTarget.Game, When("1", "AC_HANDHELD=1"));
            Add("mouse_look", "Mouse and keyboard", "Mouse moves the camera",
                "Click in the game window to give it the mouse: the cursor hides and the mouse turns the camera (and " +
                "steers the Legion while ZL is held). Hold Alt, or switch to another window, to get the cursor back. " +
                "Off: the mouse buttons still work, the camera stays on the keys.",
                OptKind.Check, "1", OptTarget.Game, When("0", "AC_MOUSE_LOOK=0"));
            var sens = Add("mouse_sens", "Mouse and keyboard", "Mouse camera sensitivity (%)",
                "How fast the camera turns for a given mouse movement. 100 is the default; higher turns faster.",
                OptKind.Number, "100", OptTarget.Game, v => v == "100" ? "" : "AC_MOUSE_SENS=" + v);
            sens.Min = 10; sens.Max = 500;
            Add("mouse_invert", "Mouse and keyboard", "Invert mouse up and down",
                "Moving the mouse forward looks down.", OptKind.Check, "0", OptTarget.Game, When("1", "AC_MOUSE_INVERT=1"));
            var prompts = Add("prompts", "Mouse and keyboard", "Button icons in the game",
                "Automatic: the icons follow what you last used (keyboard and mouse, an Xbox, PlayStation or Switch " +
                "controller). Keyboard and mouse: the keys and mouse buttons set in Controls. The controller choices " +
                "show that controller's buttons. Also in the game's menu (F1, or Minus and Plus on a controller).",
                OptKind.Choice, "auto", OptTarget.Game, v => v == "auto" ? "" : "AC_PROMPTS=" + v);
            prompts.Choices = new[] { "auto|Automatic (default)", "keyboard|Keyboard and mouse", "xbox|Xbox controller",
                "playstation|PlayStation controller", "switch|Switch controller" };
            Add("swap_ab", "Controller", "Swap A and B",
                "On: the bottom face button (Xbox A, PlayStation cross) confirms, talks and picks menu items, and the " +
                "right one goes back, as on most PC games. Off: by position, as on the Switch. The button icons follow. " +
                "Also in the game's menu (F1, or Minus and Plus on a controller).",
                OptKind.Check, "0", OptTarget.Game, When("1", "AC_SWAP_AB=1"));
            var rumble = Add("rumble", "Controller", "Rumble strength (%)",
                "How strongly the controller rumbles when the game asks for it (Xbox pads, and the controllers that " +
                "go through SDL3). 100 is the default, 0 turns rumble off, 200 is the strongest.",
                OptKind.Number, "100", OptTarget.Game, v => v == "100" ? "" : "AC_RUMBLE=" + v);
            rumble.Min = 0; rumble.Max = 200;
            Add("hd_rumble", "Controller", "HD Rumble (experimental)",
                "The game's own vibration (the Switch's HD Rumble) played on a Switch Pro Controller, DualSense or " +
                "Steam Controller through RenHDrum by Three-Dola (github.com/trzz1214/RenHDrum), instead of plain " +
                "motor rumble. Xbox pads keep their normal rumble. RenHDrum sets its own strength; Rumble strength 0 " +
                "still turns it off. Not yet tried on a real controller. Also in the in-game menu (F1).",
                OptKind.Check, "0", OptTarget.Game, When("1", "AC_HD_RUMBLE=1"));
            Add("gpu_warm", "Shaders and performance", "Compile shaders for your GPU before playing",
                "Takes about 10 s the first time and after driver updates; removes most shader pauses in play.",
                OptKind.Check, "1", OptTarget.Setup, When("0", "AC_GPU_WARM=0"));
            Add("async_submit", "Shaders and performance", "Prepare graphics on a separate thread (experimental)",
                "The game's frames are turned into Vulkan work on a thread of their own while the game goes on with the " +
                "next frame, instead of on the game's render thread. Helps where many things are drawn (the street " +
                "after the opening helicopter). Turn it off if you see graphics problems.", OptKind.Check, "0",
                OptTarget.Game, When("1", "AC_ASYNC_SUBMIT=1"));
            var bc7 = Add("bc7", "Shaders and performance", "Texture compression (BC7)",
                "Saves about 2.5 GB of video memory (7.2 GB -> 4.7 GB on the highway chase), for GPUs with 8 GB or " +
                "less.\n" +
                "On the GPU: nothing to prepare and no disk space, but about 5 extra short pauses (60-100 ms) while " +
                "an area loads, and slightly less detail on some surfaces (bumps and reflections).\n" +
                "Prepared at setup: the best detail and about as smooth as off, but it takes about 12 minutes once " +
                "(at the next Play) and 16 GB of disk space.",
                OptKind.Choice, "off", OptTarget.Game, v => v == "gpu" || v == "setup" ? "LARECOMP_BC7=1" : "");
            bc7.Choices = new[] { "off|Off (default)", "gpu|On: converted on the GPU", "setup|On: prepared at setup (best)" };
            Add("heap_in_ram", "Shaders and performance", "Keep the game's memory copy in system RAM (4 GB GPUs, experimental)",
                "For GPUs with 4 GB of video memory. The game keeps a 2.8 GB copy of the Switch's memory on the GPU; " +
                "this keeps it in system RAM instead, leaving the video memory to textures. Some GPU work gets slower " +
                "(it reads across PCIe), and it needs about 3 GB of free RAM. Not tested on a 4 GB GPU yet.",
                OptKind.Check, "0", OptTarget.Game, When("1", "AC_HEAP_IN_RAM=1"));
            Add("gpu_astc", "Troubleshooting", "Decode ASTC textures on the GPU",
                "Off: textures are decoded on the CPU (slower loading). Try it if textures look wrong.",
                OptKind.Check, "1", OptTarget.Game, When("0", "LARECOMP_GPU_ASTC=0"));
            Add("gpl", "Troubleshooting", "Shader libraries (fast pipeline linking)",
                "Off: each pipeline is compiled whole when first drawn (longer pauses). Try it if graphics break.",
                OptKind.Check, "1", OptTarget.Game, When("0", "LARECOMP_GPL=0"));
            Add("pipe_warm", "Troubleshooting", "Build recorded pipelines ahead of their first draw",
                "Off: pipelines are only built when first drawn.", OptKind.Check, "1", OptTarget.Game,
                When("0", "LARECOMP_NO_PIPE_WARM=1"));
            var hang = Add("gpu_hang_ms", "Troubleshooting", "GPU hang stop (milliseconds)",
                "The game stops itself if the GPU stays busy this long, before Windows would reset the driver.",
                OptKind.Number, "1200", OptTarget.Game, v => v == "1200" ? "" : "AC_GPU_HANG_MS=" + v);
            hang.Min = 1000; hang.Max = 1800;
            Add("record_input", "Troubleshooting", "Record controller input",
                "Records your buttons and sticks from launch, with a copy of your save as it was, so a problem can be " +
                "played again on another PC. Each session goes to a new folder next to your save in userdata\\saves " +
                "(the one ending in -recordings); zip that session's folder to send it.", OptKind.Check, "0",
                OptTarget.Game, When("1", "AC_INPUT_RECORD=1"));
            Add("save_states", "Troubleshooting", "Save states (experimental)",
                "F6 writes the whole running game to a file, F7 goes back to it, also after the game was started " +
                "again or on another PC: a problem can be shown from the moment before it happens. The file is " +
                "userdata\\saves\\01007300020fa000\\savestates\\state.acss (1 to 1.5 GB; each F6 replaces it). " +
                "It holds the game's memory: send it privately, not on a public page. A state only loads in the " +
                "same version of this port, at the same render resolution. After loading a state the game saves " +
                "over your save as usual, with that state's progress. Applies the next time you press Play.",
                OptKind.Check, "0", OptTarget.Game, When("1", "AC_SAVE_STATES=1"));
            Add("show_consoles", "Troubleshooting", "Show console windows",
                "Shows the game's console and the watchdog's window, as the .cmd launchers do.", OptKind.Check, "0",
                OptTarget.Launcher, null);
            Add("extra_env", "Troubleshooting", "Extra environment variables",
                "NAME=value;NAME=value, passed to the game (see docs\\development.md).", OptKind.Text, "",
                OptTarget.Game, v => v);
            Add("texture_dump", "Mods", "Dump textures (experimental)",
                "Writes every texture the game loads as a DDS file, once, named by a hash of its data, with " +
                "textures.csv listing them, for making texture mods. Play through the areas you want: each new " +
                "texture is written the first time it appears (several GB for the first chapters). Expect short " +
                "stutters while it writes. Applies the next time you press Play.", OptKind.Check, "0",
                OptTarget.Game, v => v == "1" ? "AC_TEXTURE_DUMP=1" : "");
            Add("texture_dump_dir", "Mods", "Texture dump folder",
                "Where the dumped textures go. Empty: userdata\\textures\\dump in this folder.", OptKind.Folder, "",
                OptTarget.Game, v => v == "" ? "" : "AC_TEXTURE_DUMP_DIR=" + v);
            Add("texture_replace", "Mods", "Use replacement textures (experimental)",
                "Loads your edited textures in place of the game's: DDS files whose names start with the hash of the " +
                "texture they replace, as dumping names them. They can be larger than the original (HD textures), " +
                "in BC1-BC7 or RGBA8, and in subfolders. Applies the next time you press Play.", OptKind.Check, "0",
                OptTarget.Game, v => v == "1" ? "AC_TEXTURE_REPLACE=1" : "");
            Add("texture_replace_dir", "Mods", "Replacement textures folder",
                "Where your replacement textures are. Empty: userdata\\textures\\replace in this folder.", OptKind.Folder, "",
                OptTarget.Game, v => v == "" ? "" : "AC_TEXTURE_REPLACE_DIR=" + v);
        }
    }

    class Settings
    {
        readonly string path;
        readonly Dictionary<string, string> values = new Dictionary<string, string>();

        public Settings(string path)
        {
            this.path = path;
            Reload();
        }

        // (also after playing: the in-game menu writes this file too)
        public void Reload()
        {
            values.Clear();
            changed.Clear();
            if (!File.Exists(path)) return;
            foreach (var line in File.ReadAllLines(path, Encoding.UTF8))
            {
                int eq = line.IndexOf('=');
                if (eq > 0 && !line.StartsWith("#")) values[line.Substring(0, eq).Trim()] = line.Substring(eq + 1);
            }
            string old;
            if (values.TryGetValue("bc7", out old) && old == "1") { values["bc7"] = "gpu"; changed.Add("bc7"); }  // (was a checkbox)
        }

        public string Get(string key)
        {
            string v;
            if (values.TryGetValue(key, out v)) return v;
            var o = Options.All.FirstOrDefault(x => x.Key == key);
            return o != null ? o.Default : "";
        }

        public string Raw(string key) { string v; return values.TryGetValue(key, out v) ? v : null; }
        public void Set(string key, string value)
        {
            string old;
            if (values.TryGetValue(key, out old) && old == value) return;
            values[key] = value;
            changed.Add(key);
        }
        public bool On(string key) { return Get(key) == "1"; }

        // Only what was set here since the file was read replaces the file's values: the in-game menu writes this file
        // too, while the launcher is open. Written under another name, then put in place, so a write cut short
        // (a crash, the power) leaves the old file. A file that is there and cannot be read stops the save (throws).
        readonly HashSet<string> changed = new HashSet<string>();

        public void Save()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            if (File.Exists(path))
                foreach (var line in File.ReadAllLines(path, Encoding.UTF8))
                {
                    int eq = line.IndexOf('=');
                    if (eq <= 0 || line.StartsWith("#")) continue;
                    string key = line.Substring(0, eq).Trim();
                    if (!changed.Contains(key)) values[key] = line.Substring(eq + 1);
                }
            var lines = new List<string> { "# Astral Chain PC launcher settings" };
            lines.AddRange(values.OrderBy(kv => kv.Key).Select(kv => kv.Key + "=" + kv.Value));
            string part = path + ".new";
            File.WriteAllLines(part, lines, new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(part, path, null); else File.Move(part, path);
            changed.Clear();
        }

        // "NAME=value;..." for one target
        public string Env(OptTarget target)
        {
            var parts = new List<string>();
            foreach (var o in Options.All)
            {
                if (o.Target != target || o.Env == null) continue;
                string value = Get(o.Key);
                if (o.Kind == OptKind.Number)
                {
                    int n;  // (a value edited out of range, or not a number, would reach the game as is)
                    if (!int.TryParse(value, out n)) n = int.Parse(o.Default);
                    value = Math.Max(o.Min, Math.Min(o.Max, n)).ToString();
                }
                string e = o.Env(value);
                if (!string.IsNullOrEmpty(e)) parts.Add(e.Trim().Trim(';'));
            }
            return string.Join(";", parts.Where(p => p.Length > 0));
        }
    }

    // ------------------------------------------------------------------------------------------------ main window
    class MainForm : Form
    {
        readonly string project, venvPython, logPath;
        readonly Settings settings;
        readonly NeonButton install, shaders, play, playDiag, settingsButton, controlsButton, cancel;
        readonly Label stateLabel, statusLabel;
        readonly NeonProgress progress;
        readonly TextBox log;
        readonly LinkLabel savesLink, logsLink, report, details;
        Image art;
        readonly string[] arts = Theme.ArtNames();
        int artIndex;
        Label artLabel;
        StreamWriter logFile;
        Thread worker;
        readonly object procLock = new object();
        Process current;
        bool cancelled, gameRunning;
        string shaderState = "", buildState = "";
        bool installed;

        protected override CreateParams CreateParams
        {
            get { var cp = base.CreateParams; cp.ClassStyle |= 0x20000; return cp; }  // (CS_DROPSHADOW)
        }

        public MainForm(string project)
        {
            this.project = project;
            venvPython = Path.Combine(project, @".venv\Scripts\python.exe");
            settings = new Settings(Path.Combine(project, @"userdata\launcher.ini"));
            logPath = Path.Combine(project, @"userdata\launcher.log");
            artIndex = Math.Max(0, Array.IndexOf(arts, settings.Raw("background")));
            art = arts.Length > 0 ? Theme.LoadArt(arts[artIndex]) : null;

            Text = "Astral Chain PC";
            Font = new Font("Segoe UI", 9.5F);
            ForeColor = Theme.Text;
            BackColor = Theme.Night;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(1120, 630);
            DoubleBuffered = true;
            var icon = Theme.LoadIcon();  // (from launcher\icon.ico: not in the exe, see Theme.ArtNames)
            if (icon != null) Icon = icon;

            stateLabel = new Label { Text = "Checking...", AutoSize = false, Location = new Point(52, 150),
                Size = new Size(560, 22), ForeColor = Theme.Dim, BackColor = Color.Transparent };
            Controls.Add(stateLabel);

            int y = 190;
            play = MakeButton("PLAY", "60 fps, no console windows", y, 66, (s, e) => OnPlay(false));
            play.Primary = true; y += 80;
            playDiag = MakeButton("Play with diagnostics", "Logs slow frames and crashes for a bug report", y, 50,
                (s, e) => OnPlay(true)); y += 58;
            shaders = MakeButton("Compile shaders", "", y, 50, OnShaders); y += 58;
            install = MakeButton("Install game", "Your keys, base game and v1.0.1 update", y, 50, OnInstall); y += 58;
            settingsButton = MakeButton("Settings", "Game, sound and display", y, 50, OnSettings);
            settingsButton.Width = 186;
            controlsButton = MakeButton("Controls", "Keyboard keys", y, 50, OnControls);
            controlsButton.Bounds = new Rectangle(246, y, 186, 50);

            var close = new GlyphButton { Glyph = "\u2715", AccessibleName = "Close", Location = new Point(1076, 8), Size = new Size(36, 30) };
            close.Click += (s, e) => Close();
            var minimize = new GlyphButton { Glyph = "\u2014", AccessibleName = "Minimize", Location = new Point(1036, 8), Size = new Size(36, 30) };
            minimize.Click += (s, e) => WindowState = FormWindowState.Minimized;
            Controls.Add(close);
            Controls.Add(minimize);

            // Background picker (top right, under the window buttons); the choice is kept in launcher.ini
            if (arts.Length > 1)
            {
                var prev = new GlyphButton { Glyph = "\u2039", AccessibleName = "Previous background",
                    Location = new Point(980, 46), Size = new Size(34, 30), GlyphSize = 15f };
                var next = new GlyphButton { Glyph = "\u203A", AccessibleName = "Next background",
                    Location = new Point(1078, 46), Size = new Size(34, 30), GlyphSize = 15f };
                artLabel = new Label { AutoSize = false, Location = new Point(1014, 46), Size = new Size(64, 30),
                    TextAlign = ContentAlignment.MiddleCenter, ForeColor = Theme.Text, BackColor = Color.FromArgb(150, 6, 8, 18),
                    Font = new Font("Segoe UI Semibold", 9.5F) };
                var artTitle = new Label { Text = "BACKGROUND", AutoSize = false, Location = new Point(886, 46),
                    Size = new Size(94, 30), TextAlign = ContentAlignment.MiddleRight, ForeColor = Theme.Accent,
                    BackColor = Color.Transparent, Font = new Font("Segoe UI Semibold", 8.5F) };
                Controls.Add(artTitle);
                prev.Click += (s, e) => ShowArt(artIndex - 1);
                next.Click += (s, e) => ShowArt(artIndex + 1);
                Controls.Add(prev);
                Controls.Add(next);
                Controls.Add(artLabel);
                artLabel.Text = (artIndex + 1) + " / " + arts.Length;
            }

            statusLabel = new Label { AutoSize = false, Location = new Point(52, 560), Size = new Size(760, 22),
                ForeColor = Theme.Text, BackColor = Color.Transparent };
            progress = new NeonProgress { Location = new Point(52, 586), Size = new Size(904, 6) };
            cancel = new NeonButton { Text = "Cancel", Location = new Point(966, 566), Size = new Size(104, 34),
                Enabled = false, Visible = false };
            cancel.Click += OnCancel;
            Controls.Add(statusLabel);
            Controls.Add(progress);
            Controls.Add(cancel);

            savesLink = MakeLink("Saves folder", 636, (s, e) => OpenFolder(Path.Combine(project, @"userdata\saves")));
            logsLink = MakeLink("Logs folder", 738, (s, e) => OpenFolder(Path.Combine(project, @"build\game\round-00")));
            report = MakeLink("Create report", 832, (s, e) => CreateReport());
            details = MakeLink("Show log", 940, (s, e) => ShowLog(!log.Visible));

            log = new TextBox { Location = new Point(560, 300), Size = new Size(510, 240), Multiline = true,
                ReadOnly = true, ScrollBars = ScrollBars.Vertical, Font = new Font("Consolas", 8.5F),
                BackColor = Color.FromArgb(12, 14, 22), ForeColor = Color.FromArgb(190, 200, 220),
                BorderStyle = BorderStyle.FixedSingle, WordWrap = true, Visible = false };
            Controls.Add(log);

            MouseDown += DragWindow;
            stateLabel.MouseDown += DragWindow;
            statusLabel.MouseDown += DragWindow;

            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(logPath));
                logFile = new StreamWriter(logPath, false, new UTF8Encoding(false)) { AutoFlush = true };
            }
            catch { logFile = null; }
            Shown += (s, e) => RefreshState();
            FormClosing += OnClosing;
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            using (var g = CreateGraphics()) backdropScale = g.DpiX / 96f;
            MakeBackdrop();
        }

        // The backdrop is made for the window's size. If the window changes size after it opens (Windows can enlarge
        // it, e.g. on a handheld), it is made again: a smaller one would be tiled. The title keeps the DPI's scale,
        // so it stays in line with the controls.
        float backdropScale = 1;

        void MakeBackdrop()
        {
            if (ClientSize.Width <= 0 || ClientSize.Height <= 0) return;
            var old = BackgroundImage;
            BackgroundImage = Theme.Backdrop(art, ClientSize, backdropScale);
            if (old != null) old.Dispose();
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            if (BackgroundImage != null && BackgroundImage.Size != ClientSize && WindowState != FormWindowState.Minimized)
                MakeBackdrop();
        }

        void ShowArt(int index)
        {
            artIndex = (index + arts.Length) % arts.Length;
            var old = art;
            art = Theme.LoadArt(arts[artIndex]);
            MakeBackdrop();
            if (old != null) old.Dispose();
            artLabel.Text = (artIndex + 1) + " / " + arts.Length;
            settings.Set("background", arts[artIndex]);
            try { settings.Save(); } catch { }
        }

        NeonButton MakeButton(string text, string sub, int y, int height, EventHandler click)
        {
            var b = new NeonButton { Text = text, Subtext = sub, Location = new Point(52, y), Size = new Size(380, height) };
            b.Click += click;
            Controls.Add(b);
            return b;
        }

        LinkLabel MakeLink(string text, int x, EventHandler click)
        {
            var l = new LinkLabel { Text = text, AutoSize = true, Location = new Point(x, 18), BackColor = Color.Transparent,
                LinkColor = Theme.Accent, ActiveLinkColor = Color.White, DisabledLinkColor = Theme.Dim,
                LinkBehavior = LinkBehavior.HoverUnderline };
            l.Click += click;
            Controls.Add(l);
            return l;
        }

        void ShowLog(bool show)
        {
            log.Visible = show;
            details.Text = show ? "Hide log" : "Show log";
        }

        void DragWindow(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) Theme.Drag(this);
        }

        // ---------------------------------------------------------------------------------------------- state
        void RefreshState()
        {
            stateLabel.Text = "Checking...";
            string message = statusLabel.Text;
            SetBusy(true, message, false);
            RunWorker(() =>
            {
                bool hasVenv = File.Exists(venvPython);
                string json = hasVenv ? CaptureOutput(venvPython, "-m astral_chain.setup_game --status", SetupEnv()) : "";
                Ui(() =>
                {
                    installed = hasVenv && Regex.IsMatch(json, "\"installed\":\\s*true");
                    var b = Regex.Match(json, "\"build\":\\s*\"(\\w+)\"");
                    var s = Regex.Match(json, "\"shaders\":\\s*\"(\\w+)\"");
                    buildState = b.Success ? b.Groups[1].Value : "missing";
                    shaderState = s.Success ? s.Groups[1].Value : "never";
                    ApplyState();
                    SetBusy(false, message, false);
                });
            });
        }

        void ApplyState()
        {
            install.Subtext = installed ? "(Installed)" : "Your keys, base game and v1.0.1 update";
            stateLabel.Text = installed
                ? "Installed in " + project + (buildState == "stale" ? "  (updated: rebuilds before the next start)" : "")
                : "Not installed yet. Start with Install game.";
            shaders.Subtext = !installed ? "Prepares every shader for your GPU" : shaderState == "compiled" ? "(Already compiled)"
                : shaderState == "needed" || buildState != "current" ? "(Needs recompiling)" : "(Not compiled yet)";
            UpdateButtons(false);
        }

        void UpdateButtons(bool busy)
        {
            install.Enabled = !busy && !installed;
            shaders.Enabled = !busy && installed;
            play.Enabled = !busy && installed;
            playDiag.Enabled = !busy && installed;
            settingsButton.Enabled = !busy;
            controlsButton.Enabled = !busy;
            report.Enabled = !busy && File.Exists(Path.Combine(project, @"build\game\run.txt"));
        }

        void SetBusy(bool busy, string status, bool cancellable)
        {
            UpdateButtons(busy);
            cancel.Enabled = busy && cancellable;
            cancel.Visible = cancel.Enabled;
            statusLabel.Text = status;
            progress.Style = busy ? ProgressBarStyle.Marquee : ProgressBarStyle.Blocks;
            if (!busy) progress.Value = 0;
        }

        // ---------------------------------------------------------------------------------------------- actions
        void OnInstall(object sender, EventArgs e)
        {
            string keys = PickFile("Select your prod.keys", "Keys (*.keys)|*.keys|All files|*.*", "last_keys");
            if (keys == null) return;
            string game = PickFile("Select the Astral Chain base game (XCI or NSP)",
                "Switch games (*.xci;*.nsp)|*.xci;*.nsp|All files|*.*", "last_base");
            if (game == null) return;
            string update = PickFile("Select the Astral Chain v1.0.1 update (NSP)",
                "Switch updates (*.nsp)|*.nsp|All files|*.*", "last_update");
            if (update == null) return;
            settings.Save();
            log.Clear();
            SetBusy(true, "Installing...", true);
            RunWorker(() =>
            {
                bool ok = EnsurePython() &&
                    Step("Installing the Python packages", venvPython,
                        "-m pip install --disable-pip-version-check -q -r requirements.txt", null) &&
                    Step("Installing the game", venvPython, "-u -m astral_chain.setup_game --keys " + Quote(keys) +
                        " --base " + Quote(game) + " --update " + Quote(update), SetupEnv());
                Finish(ok ? "Installed. Press Play to start the game." : null, "Install");
            });
        }

        void OnShaders(object sender, EventArgs e)
        {
            bool force = false;
            if (shaderState == "compiled" && buildState == "current")
            {
                if (MessageBox.Show(this, "The shaders are already compiled for this game build and your GPU.\n\n" +
                    "Check every shader and compile for your GPU again anyway?", "Compile shaders",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                force = true;
            }
            log.Clear();
            SetBusy(true, "Compiling shaders...", true);
            RunWorker(() =>
            {
                bool ok = Step("Compiling shaders", venvPython, "-u -m astral_chain.setup_game --rebuild-if-stale" +
                    (force ? " --force-shaders" : ""), SetupEnv());
                Finish(ok ? "Shaders compiled." : null, "Compiling shaders");
            });
        }

        void OnPlay(bool diagnostics)
        {
            log.Clear();
            SetBusy(true, "Getting ready...", true);
            RunWorker(() =>
            {
                if (!Step("Getting ready", venvPython, "-u -m astral_chain.setup_game --rebuild-if-stale", SetupEnv()))
                {
                    Finish(null, "Getting the game ready");
                    return;
                }
                Ui(() => { statusLabel.Text = diagnostics ? "Playing (diagnostics)..." : "Playing...";
                    progress.Style = ProgressBarStyle.Marquee; cancel.Enabled = false; cancel.Visible = false; });
                string run = Path.Combine(project, @"build\game");
                string dump = Path.Combine(run, "crash.dmp");
                if (diagnostics) try { File.Delete(dump); } catch { }
                string env = "AC_PARALLEL=1;AC_IGNORE_FOCUS=;" + ControlsForm.Env(settings) + ";" + settings.Env(OptTarget.Game) +
                    (diagnostics ? ";LARECOMP_VK_PROF=1;AC_CRASH_DUMP=1" : "");
                bool consoles = settings.On("show_consoles");
                string args = "-NoProfile -ExecutionPolicy Bypass -File " +
                    Quote(Path.Combine(project, @"astral_chain\run_guarded.ps1")) + " -Run " + Quote(run) +
                    " -Seconds 604800 -Env " + Quote(env.Replace("\"", "")) + (consoles ? "" : " -NoConsole");
                gameRunning = true;
                // The game's window takes the foreground (keyboard and controllers) when it opens. Windows lets it
                // only while the launcher, the window the player clicked, is still in front: the launcher allows it
                // and minimizes once the game's window is there (or after 2 minutes).
                Ui(() => AllowSetForegroundWindow(-1));
                new Thread(() =>
                {
                    for (int i = 0; i < 1200 && gameRunning; i++)
                    {
                        if (FindWindow("AstralChainNativeStartup", null) != IntPtr.Zero) break;
                        Thread.Sleep(100);
                    }
                    Thread.Sleep(500);
                    if (gameRunning) Ui(() => WindowState = FormWindowState.Minimized);
                }) { IsBackground = true }.Start();
                int code = RunProcess("powershell.exe", args, null, !consoles);
                gameRunning = false;
                settings.Reload();  // (changes made in the game's menu)
                Ui(() => { if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
                    Activate(); });
                string why = ExitReason(code);
                Ui(() =>
                {
                    SetBusy(false, why ?? "The game was closed.", false);
                    RefreshState();
                    if (why != null || diagnostics)
                    {
                        string q = (why ?? "The game was closed.") + "\n\nCreate a report (logs" +
                            (File.Exists(dump) ? ", crash dump" : "") + " and system info, no game files) to attach " +
                            "to a bug report?";
                        if (MessageBox.Show(this, q, "Astral Chain PC", MessageBoxButtons.YesNo,
                            why != null ? MessageBoxIcon.Warning : MessageBoxIcon.Information) == DialogResult.Yes)
                            CreateReport();
                    }
                });
            });
        }

        static string ExitReason(int code)
        {
            switch (code)
            {
                case 0: return null;
                case 90: return "The game was closed by the driver watchdog: Windows logged a GPU driver error.";
                case 91: return "The game reached the time limit.";
                case 20: return "The game stopped at something not supported yet (STOP line at the end of trace.log).";
                case 32: return "The game crashed (FAULT line in stderr.log).";
                case -1: return "The game could not be started.";
                default: return "The game closed unexpectedly (exit code " + code + ").";
            }
        }

        void OnSettings(object sender, EventArgs e)
        {
            string oldBc7 = settings.Get("bc7");
            using (var f = new SettingsForm(settings))
            {
                if (f.ShowDialog(this) == DialogResult.OK)
                {
                    settings.Save();
                    BC7Changed(oldBc7, settings.Get("bc7"));
                    RefreshState();
                }
            }
        }

        // Texture compression switched to or away from "prepared at setup": say what happens next / offer the disk space back
        void BC7Changed(string before, string after)
        {
            string prepared = Path.Combine(project, @"build\game\cache\bc7");
            if (after == "setup" && before != "setup" && !File.Exists(Path.Combine(prepared, "complete.txt")))
                MessageBox.Show(this, "The textures are prepared the next time you press Play (or Compile shaders): " +
                    "about 12 minutes, once, and 16 GB of disk space.\n\nUntil then they are converted on the GPU.",
                    "Texture compression", MessageBoxButtons.OK, MessageBoxIcon.Information);
            if (before == "setup" && after != "setup" && Directory.Exists(prepared) &&
                MessageBox.Show(this, "Delete the prepared textures to free about 16 GB of disk space?\n\nChoosing " +
                    "\"prepared at setup\" again prepares them again (about 12 minutes).", "Texture compression",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
            {
                try { Directory.Delete(prepared, true); }
                catch (Exception ex) { Log("Could not delete " + prepared + ": " + ex.Message); }
            }
        }

        void OnControls(object sender, EventArgs e)
        {
            using (var f = new ControlsForm(settings))
            {
                if (f.ShowDialog(this) == DialogResult.OK)
                {
                    try { settings.Save(); } catch { }
                }
            }
        }

        void OnCancel(object sender, EventArgs e)
        {
            if (MessageBox.Show(this, "Stop the current step? It can be started again later; finished parts are kept.",
                "Cancel", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            cancelled = true;
            KillCurrent();
        }

        void OnClosing(object sender, FormClosingEventArgs e)
        {
            if (worker == null || !worker.IsAlive) return;
            if (gameRunning)
            {
                if (MessageBox.Show(this, "The game is running. Close the launcher? The game keeps running.",
                    "Astral Chain PC", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                    e.Cancel = true;
                return;
            }
            if (MessageBox.Show(this, "A step is still running. Stop it and close?", "Astral Chain PC",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) { e.Cancel = true; return; }
            cancelled = true;
            KillCurrent();
        }

        void Finish(string success, string what)
        {
            Ui(() =>
            {
                string msg = success ?? (cancelled ? what + " was cancelled." : what + " failed: see the messages below.");
                SetBusy(false, msg, false);
                cancelled = false;
                RefreshState();
                if (success == null && !msg.EndsWith("cancelled.")) ShowLog(true);
                if (success == null && !msg.EndsWith("cancelled."))
                    MessageBox.Show(this, msg, "Astral Chain PC", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            });
        }

        string PickFile(string title, string filter, string key)
        {
            using (var d = new OpenFileDialog { Title = title, Filter = filter, CheckFileExists = true })
            {
                string last = settings.Raw(key);
                if (!string.IsNullOrEmpty(last))
                {
                    try { d.InitialDirectory = Path.GetDirectoryName(last); d.FileName = Path.GetFileName(last); }
                    catch { }
                }
                if (d.ShowDialog(this) != DialogResult.OK) return null;
                settings.Set(key, d.FileName);
                return d.FileName;
            }
        }

        // ---------------------------------------------------------------------------------------------- python
        // Setup's own Python (tools\python, downloaded once) and .venv: astral_chain\get_python.ps1, as setup.cmd
        bool EnsurePython()
        {
            return Step("Getting Python", "powershell.exe",
                "-NoProfile -ExecutionPolicy Bypass -File " + Quote(Path.Combine(project, @"astral_chain\get_python.ps1")),
                null);
        }

        Dictionary<string, string> SetupEnv()
        {
            var env = new Dictionary<string, string>();
            foreach (var pair in settings.Env(OptTarget.Setup).Split(';'))
            {
                int eq = pair.IndexOf('=');
                if (eq > 0) env[pair.Substring(0, eq)] = pair.Substring(eq + 1);
            }
            // The game's settings change what the GPU warm-up compiles (shader libraries on or off)
            if (settings.Get("gpl") == "0") env["LARECOMP_GPL"] = "0";
            // BC7 prepared at setup: the next setup run (Play, Compile shaders) encodes the textures once
            if (settings.Get("bc7") == "setup") env["AC_BC7_PRECOMPUTE"] = "1";
            return env;
        }

        bool Step(string title, string exe, string args, Dictionary<string, string> env)
        {
            if (cancelled) return false;
            Ui(() => statusLabel.Text = title + "...");
            int code = RunProcess(exe, args, env, true);
            if (code != 0 && !cancelled) Log("(" + title + " stopped with exit code " + code + ")");
            return code == 0 && !cancelled;
        }

        // ---------------------------------------------------------------------------------------------- processes
        static ProcessStartInfo StartInfo(string exe, string args, Dictionary<string, string> env, bool hidden,
            string cwd)
        {
            var si = new ProcessStartInfo(exe, args)
            {
                UseShellExecute = false, CreateNoWindow = hidden, WorkingDirectory = cwd,
                RedirectStandardOutput = hidden, RedirectStandardError = hidden
            };
            if (hidden)
            {
                si.StandardOutputEncoding = Encoding.UTF8;
                si.StandardErrorEncoding = Encoding.UTF8;
            }
            si.EnvironmentVariables["PYTHONIOENCODING"] = "utf-8";
            si.EnvironmentVariables["PYTHONUNBUFFERED"] = "1";
            if (env != null) foreach (var kv in env) si.EnvironmentVariables[kv.Key] = kv.Value;
            return si;
        }

        string CaptureOutput(string exe, string args, Dictionary<string, string> env)
        {
            try
            {
                using (var p = Process.Start(StartInfo(exe, args, env, true, project)))
                {
                    var t = new Thread(() => p.StandardError.ReadToEnd());
                    t.Start();
                    string output = p.StandardOutput.ReadToEnd();
                    p.WaitForExit();
                    t.Join();
                    return output;
                }
            }
            catch { return ""; }
        }

        // Runs a process; with hidden, its output goes to the log (lines ending in \r are progress: status line only)
        int RunProcess(string exe, string args, Dictionary<string, string> env, bool hidden)
        {
            Process p;
            try
            {
                p = Process.Start(StartInfo(exe, args, env, hidden, project));
            }
            catch (Exception ex)
            {
                Log("Could not start " + exe + ": " + ex.Message);
                return -1;
            }
            lock (procLock) current = p;
            Thread errReader = null;
            if (hidden)
            {
                errReader = new Thread(() => Pump(p.StandardError));
                errReader.IsBackground = true;
                errReader.Start();
                Pump(p.StandardOutput);
                errReader.Join();
            }
            p.WaitForExit();
            lock (procLock) current = null;
            int code = p.ExitCode;
            p.Dispose();
            return code;
        }

        void Pump(StreamReader reader)
        {
            var line = new StringBuilder();
            int c;
            bool cr = false;
            while ((c = reader.Read()) >= 0)
            {
                if (cr)
                {
                    cr = false;
                    Emit(line, c != '\n');  // (a \r not followed by \n rewrites the line: progress)
                    if (c == '\n') continue;
                }
                if (c == '\r') cr = true;
                else if (c == '\n') Emit(line, false);
                else line.Append((char)c);
            }
            Emit(line, false);
        }

        void Emit(StringBuilder line, bool progress)
        {
            if (line.Length > 0)
            {
                if (progress) Progress(line.ToString()); else Log(line.ToString());
            }
            line.Clear();
        }

        void Progress(string text)
        {
            var m = Regex.Match(text, @"(\d+)/(\d+)\s*$");
            Ui(() =>
            {
                statusLabel.Text = text.Trim();
                if (m.Success)
                {
                    int done = int.Parse(m.Groups[1].Value), total = Math.Max(1, int.Parse(m.Groups[2].Value));
                    progress.Style = ProgressBarStyle.Blocks;
                    progress.Maximum = total;
                    progress.Value = Math.Min(done, total);
                }
            });
        }

        void KillCurrent()
        {
            Process p;
            lock (procLock) p = current;
            if (p == null) return;
            try
            {
                using (var k = Process.Start(new ProcessStartInfo("taskkill", "/T /F /PID " + p.Id)
                    { UseShellExecute = false, CreateNoWindow = true })) k.WaitForExit(10000);
            }
            catch { }
        }

        void RunWorker(Action action)
        {
            worker = new Thread(() =>
            {
                try { action(); }
                catch (Exception ex) { Log("Launcher error: " + ex); Finish(null, "The step"); }
            });
            worker.IsBackground = true;
            worker.Start();
        }

        [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int processId);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string className, string title);

        void Ui(Action action)
        {
            if (IsDisposed) return;
            try { if (InvokeRequired) BeginInvoke(action); else action(); } catch (ObjectDisposedException) { }
            catch (InvalidOperationException) { }
        }

        void Log(string text)
        {
            text = text.TrimEnd();
            if (text.StartsWith("== ")) Ui(() => statusLabel.Text = text.Substring(3));
            lock (procLock) { try { if (logFile != null) logFile.WriteLine(text); } catch { } }
            Ui(() => log.AppendText(text + Environment.NewLine));
        }

        static string Quote(string s) { return "\"" + s + "\""; }

        void OpenFolder(string folder)
        {
            if (!Directory.Exists(folder)) folder = project;
            Process.Start("explorer.exe", Quote(folder));
        }

        // ---------------------------------------------------------------------------------------------- report
        void CreateReport()
        {
            string run = Path.Combine(project, @"build\game");
            string folder = Path.Combine(project, "reports");
            string zip = Path.Combine(folder, "AstralChain-report-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".zip");
            try
            {
                Directory.CreateDirectory(folder);
                using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
                {
                    AddText(archive, "system.txt", SystemInfo());
                    foreach (var f in new[] { @"run.txt", @"round-00\stderr.log", @"round-00\trace.log" })
                    {
                        string p = Path.Combine(run, f);
                        if (File.Exists(p)) AddText(archive, Path.GetFileName(f), Tail(p, 8 << 20));
                    }
                    if (File.Exists(logPath)) AddText(archive, "launcher.log", Tail(logPath, 4 << 20));
                    string dump = Path.Combine(run, "crash.dmp");
                    if (File.Exists(dump) && new FileInfo(dump).Length < (256 << 20))
                        archive.CreateEntryFromFile(dump, "crash.dmp");
                }
                Process.Start("explorer.exe", "/select," + Quote(zip));
                statusLabel.Text = "Report saved: reports\\" + Path.GetFileName(zip);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "Could not create the report: " + ex.Message, "Astral Chain PC");
            }
        }

        // The user's name is replaced in paths (C:\Users\<name>\...)
        static string Redact(string text)
        {
            string user = Environment.UserName;
            if (user.Length > 1)
                text = Regex.Replace(text, @"(?i)(\\Users\\|/Users/)" + Regex.Escape(user) + @"(?=[\\/])", "$1<user>");
            return text;
        }

        static void AddText(ZipArchive archive, string name, string text)
        {
            var entry = archive.CreateEntry(name);
            using (var w = new StreamWriter(entry.Open(), new UTF8Encoding(false))) w.Write(Redact(text));
        }

        static string Tail(string path, int max)
        {
            using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                long start = Math.Max(0, f.Length - max);
                f.Seek(start, SeekOrigin.Begin);
                var text = new StreamReader(f, Encoding.UTF8).ReadToEnd();
                return (start > 0 ? "(first " + start + " bytes left out)\n" : "") + text;
            }
        }

        string SystemInfo()
        {
            var sb = new StringBuilder();
            sb.AppendLine("Report " + DateTime.Now.ToString("s"));
            sb.AppendLine("Project version: " + GitVersion());
            try
            {
                using (var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                    sb.AppendLine("Windows: " + k.GetValue("ProductName") + " " + k.GetValue("DisplayVersion") +
                        " build " + k.GetValue("CurrentBuild") + "." + k.GetValue("UBR"));
            }
            catch { sb.AppendLine("Windows: " + Environment.OSVersion); }
            Wmi(sb, "Win32_Processor", "CPU", "Name", "NumberOfLogicalProcessors");
            Wmi(sb, "Win32_ComputerSystem", "Memory", "TotalPhysicalMemory");
            Wmi(sb, "Win32_VideoController", "GPU", "Name", "DriverVersion", "DriverDate");
            sb.AppendLine();
            sb.AppendLine("Launcher settings:");
            foreach (var o in Options.All) sb.AppendLine("  " + o.Key + "=" + settings.Get(o.Key));
            return sb.ToString();
        }

        static void Wmi(StringBuilder sb, string cls, string label, params string[] props)
        {
            try
            {
                using (var s = new ManagementObjectSearcher("SELECT " + string.Join(",", props) + " FROM " + cls))
                    foreach (ManagementObject o in s.Get())
                        sb.AppendLine(label + ": " + string.Join(", ", props.Select(p => o[p] is ulong
                            ? ((ulong)o[p] / 1073741824.0).ToString("0.0") + " GB" : Convert.ToString(o[p]).Trim())));
            }
            catch { }
        }

        // The commit: from the checkout (a worktree's .git is a file naming its folder), or, in a downloaded zip, from
        // the VERSION file that git fills in when it makes the zip.
        string GitVersion()
        {
            try
            {
                string git = Path.Combine(project, ".git");
                string common = git;
                if (File.Exists(git))
                {
                    string dir = File.ReadAllText(git).Trim();
                    if (dir.StartsWith("gitdir:")) dir = dir.Substring(7).Trim();
                    git = Path.GetFullPath(Path.Combine(project, dir));
                    string c = Path.Combine(git, "commondir");
                    common = File.Exists(c) ? Path.GetFullPath(Path.Combine(git, File.ReadAllText(c).Trim())) : git;
                }
                else if (!Directory.Exists(git))
                {
                    string v = File.ReadAllText(Path.Combine(project, "VERSION")).Trim();
                    return v.StartsWith("$") ? "unknown (not a git checkout)" : "zip " + v;
                }
                string head = File.ReadAllText(Path.Combine(git, "HEAD")).Trim();
                if (!head.StartsWith("ref: ")) return head;
                string reference = head.Substring(5);
                string file = Path.Combine(common, reference.Replace('/', '\\'));
                if (File.Exists(file)) return reference + " " + File.ReadAllText(file).Trim();
                string packed = Path.Combine(common, "packed-refs");
                if (File.Exists(packed))
                    foreach (var line in File.ReadAllLines(packed))
                        if (line.EndsWith(" " + reference)) return reference + " " + line.Split(' ')[0];
                return reference;
            }
            catch { return "unknown (not a git checkout)"; }
        }
    }

    // ------------------------------------------------------------------------------------------------ look
    static class Theme
    {
        public static readonly Color Accent = Color.FromArgb(64, 214, 255);
        public static readonly Color AccentDeep = Color.FromArgb(24, 110, 255);
        public static readonly Color Text = Color.FromArgb(236, 242, 255);
        public static readonly Color Dim = Color.FromArgb(150, 162, 190);
        public static readonly Color Night = Color.FromArgb(8, 10, 20);

        // The backgrounds (launcherrt\*.jpg next to the exe), in file name order, as "art/<file name>". They are
        // not embedded: an exe this small with megabytes of pictures (or an icon) in it is taken for a dropper by
        // some machine-learning virus scanners (7 of 69 on VirusTotal; 1 without them).
        public static string Folder { get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "launcher"); } }

        public static string[] ArtNames()
        {
            try
            {
                return Directory.GetFiles(Path.Combine(Folder, "art"), "*.jpg").Select(f => "art/" + Path.GetFileName(f))
                    .OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToArray();
            }
            catch { return new string[0]; }
        }

        public static Image LoadArt(string name)
        {
            try { return Image.FromStream(new MemoryStream(File.ReadAllBytes(Path.Combine(Folder, name.Replace('/', '\\'))))); }
            catch { return null; }
        }

        public static Icon LoadIcon()
        {
            try { return new Icon(Path.Combine(Folder, "icon.ico")); }
            catch { return null; }
        }

        // The art scaled to cover the window, darkened on the left and at the bottom for the controls, and the title
        public static Bitmap Backdrop(Image art, Size size, float scale)
        {
            var bmp = new Bitmap(size.Width, size.Height);
            using (var g = Graphics.FromImage(bmp))
            {
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.Clear(Night);
                if (art != null)
                {
                    float k = Math.Max(size.Width / (float)art.Width, size.Height / (float)art.Height);
                    float w = art.Width * k, h = art.Height * k;
                    g.DrawImage(art, (size.Width - w) / 2, (size.Height - h) / 2, w, h);
                }
                var r = new Rectangle(0, 0, size.Width, size.Height);
                using (var left = new System.Drawing.Drawing2D.LinearGradientBrush(r, Color.Black, Color.Black, 0f))
                {
                    var blend = new System.Drawing.Drawing2D.ColorBlend
                    {
                        Colors = new[] { Color.FromArgb(235, 6, 8, 18), Color.FromArgb(200, 6, 8, 18),
                            Color.FromArgb(40, 6, 8, 18), Color.FromArgb(0, 6, 8, 18) },
                        Positions = new[] { 0f, 0.3f, 0.55f, 1f }
                    };
                    left.InterpolationColors = blend;
                    g.FillRectangle(left, r);
                }
                using (var bottom = new System.Drawing.Drawing2D.LinearGradientBrush(r, Color.Black, Color.Black, 90f))
                {
                    bottom.InterpolationColors = new System.Drawing.Drawing2D.ColorBlend
                    {
                        Colors = new[] { Color.FromArgb(200, 6, 8, 18), Color.FromArgb(0, 6, 8, 18),
                            Color.FromArgb(0, 6, 8, 18), Color.FromArgb(225, 6, 8, 18) },
                        Positions = new[] { 0f, 0.14f, 0.78f, 1f }
                    };
                    g.FillRectangle(bottom, r);
                }
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                using (var family = new FontFamily("Segoe UI Black"))
                using (var title = new System.Drawing.Drawing2D.GraphicsPath())
                using (var white = new SolidBrush(Text))
                {
                    title.AddString("ASTRAL CHAIN", family, (int)FontStyle.Regular, 54f * scale,
                        new PointF(44 * scale, 44 * scale), StringFormat.GenericTypographic);
                    for (int i = 6; i >= 1; i--)  // (soft glow: wide faint strokes under narrower ones)
                        using (var pen = new Pen(Color.FromArgb(10 + 4 * (6 - i), Accent), i * 2.2f * scale)
                            { LineJoin = System.Drawing.Drawing2D.LineJoin.Round })
                            g.DrawPath(pen, title);
                    g.FillPath(white, title);
                }
                using (var sub = new Font("Segoe UI Semibold", 11f * scale / ScaleOf(g), FontStyle.Regular, GraphicsUnit.Point))
                using (var accent = new SolidBrush(Accent))
                    g.DrawString("N A T I V E   P C   P O R T", sub, accent, 54 * scale, 122 * scale);
                using (var line = new Pen(Color.FromArgb(160, Accent), 2 * scale))
                    g.DrawLine(line, 54 * scale, 117 * scale, 104 * scale, 117 * scale);
                using (var frame = new Pen(Color.FromArgb(90, Accent), 1))
                    g.DrawRectangle(frame, 0, 0, size.Width - 1, size.Height - 1);
            }
            return bmp;
        }

        static float ScaleOf(Graphics g) { return g.DpiY / 96f; }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool ReleaseCapture();
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        // Moves a borderless window as if its title bar were dragged
        public static void Drag(Form form)
        {
            ReleaseCapture();
            SendMessage(form.Handle, 0xA1, (IntPtr)2, IntPtr.Zero);  // (WM_NCLBUTTONDOWN on the caption)
        }

        // Corners cut at the top left and bottom right, like the game's menus
        public static System.Drawing.Drawing2D.GraphicsPath Cut(RectangleF r, float c)
        {
            var p = new System.Drawing.Drawing2D.GraphicsPath();
            p.AddPolygon(new[] { new PointF(r.Left + c, r.Top), new PointF(r.Right, r.Top), new PointF(r.Right, r.Bottom - c),
                new PointF(r.Right - c, r.Bottom), new PointF(r.Left, r.Bottom), new PointF(r.Left, r.Top + c) });
            return p;
        }
    }

    class NeonButton : Control
    {
        public bool Primary;
        string subtext = "";
        bool hover, down;

        public string Subtext { get { return subtext; } set { subtext = value ?? ""; Invalidate(); } }

        public NeonButton()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint |
                ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            ForeColor = Theme.Text;
            Cursor = Cursors.Hand;
            AccessibleRole = AccessibleRole.PushButton;
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { down = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { down = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnEnabledChanged(EventArgs e) { Cursor = Enabled ? Cursors.Hand : Cursors.Default; Invalidate(); base.OnEnabledChanged(e); }
        protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0xF5 && Enabled) { OnClick(EventArgs.Empty); return; }  // (BM_CLICK: automation and accessibility tools)
            base.WndProc(ref m);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            float s = DeviceScale(g);
            var r = new RectangleF(1, 1, Width - 3, Height - 3);
            bool on = Enabled && (hover || down);
            using (var path = Theme.Cut(r, 12 * s))
            {
                if (!Enabled)
                    using (var b = new SolidBrush(Color.FromArgb(120, 20, 24, 36))) g.FillPath(b, path);
                else if (Primary)
                    using (var b = new System.Drawing.Drawing2D.LinearGradientBrush(r,
                        down ? Theme.AccentDeep : on ? Color.FromArgb(120, 232, 255) : Theme.Accent, Theme.AccentDeep, 0f))
                        g.FillPath(b, path);
                else
                    using (var b = new SolidBrush(on ? Color.FromArgb(200, 18, 46, 78) : Color.FromArgb(165, 10, 14, 28)))
                        g.FillPath(b, path);
                Color edge = !Enabled ? Color.FromArgb(70, Theme.Dim) : on || Primary ? Theme.Accent : Color.FromArgb(120, Theme.Accent);
                using (var pen = new Pen(edge, on ? 2f : 1.2f)) g.DrawPath(pen, path);
            }
            if (!Primary && Enabled)
                using (var bar = new SolidBrush(on ? Color.White : Theme.Accent)) g.FillRectangle(bar, 1, 14 * s, 3 * s, Height - 28 * s);

            Color fore = !Enabled ? Color.FromArgb(120, Theme.Dim) : Primary ? Color.FromArgb(4, 14, 30) : Theme.Text;
            float x = 20 * s;
            bool large = Primary && Height >= 56 * s;
            using (var big = new Font("Segoe UI Semibold", large ? 17f : 11.5f, large ? FontStyle.Bold : FontStyle.Regular))
            using (var small = new Font("Segoe UI", 8.5f))
            using (var fb = new SolidBrush(fore))
            using (var sb = new SolidBrush(!Enabled ? Color.FromArgb(110, Theme.Dim) : Primary ? Color.FromArgb(200, 4, 30, 60) : Theme.Dim))
            {
                var bigSize = g.MeasureString(Text, big);
                if (subtext.Length == 0)
                    g.DrawString(Text, big, fb, x, (Height - bigSize.Height) / 2);
                else
                {
                    var smallSize = g.MeasureString(subtext, small);
                    float top = (Height - bigSize.Height - smallSize.Height + 4 * s) / 2;
                    g.DrawString(Text, big, fb, x, top);
                    g.DrawString(subtext, small, sb, x + 2 * s, top + bigSize.Height - 4 * s);
                }
            }
        }

        static float DeviceScale(Graphics g) { return g.DpiX / 96f; }
    }

    class GlyphButton : Control
    {
        public string Glyph = "";
        public float GlyphSize = 11f;
        bool hover;

        public GlyphButton()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint |
                ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            Cursor = Cursors.Hand;
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0xF5 && Enabled) { OnClick(EventArgs.Empty); return; }  // (BM_CLICK: automation and accessibility tools)
            base.WndProc(ref m);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            using (var b = new SolidBrush(hover ? Color.FromArgb(150, Theme.AccentDeep) : Color.FromArgb(130, 6, 8, 18)))
                g.FillRectangle(b, ClientRectangle);
            using (var f = new Font("Segoe UI", GlyphSize))
            using (var b = new SolidBrush(hover ? Color.White : Theme.Text))
            {
                var sz = g.MeasureString(Glyph, f);
                g.DrawString(Glyph, f, b, (Width - sz.Width) / 2, (Height - sz.Height) / 2);
            }
        }
    }

    class NeonProgress : Control
    {
        ProgressBarStyle style = ProgressBarStyle.Blocks;
        int max = 100, value;
        float phase;
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 16 };

        public NeonProgress()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint |
                ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            timer.Tick += (s, e) => { phase = (phase + 0.008f) % 1.4f; Invalidate(); };
        }

        public ProgressBarStyle Style
        {
            get { return style; }
            set { style = value; timer.Enabled = value == ProgressBarStyle.Marquee; Invalidate(); }
        }
        public int Maximum { get { return max; } set { max = Math.Max(1, value); Invalidate(); } }
        public int Value { get { return value; } set { this.value = Math.Max(0, Math.Min(max, value)); Invalidate(); } }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            using (var track = new SolidBrush(Color.FromArgb(110, 30, 40, 64))) g.FillRectangle(track, ClientRectangle);
            RectangleF fill;
            if (style == ProgressBarStyle.Marquee) fill = new RectangleF((phase - 0.4f) * Width, 0, 0.4f * Width, Height);
            else fill = new RectangleF(0, 0, Width * (float)value / max, Height);
            if (fill.Width <= 0) return;
            using (var b = new System.Drawing.Drawing2D.LinearGradientBrush(new RectangleF(fill.X - 1, 0, fill.Width + 2, Height),
                Theme.AccentDeep, Theme.Accent, 0f))
                g.FillRectangle(b, fill);
        }

        protected override void Dispose(bool disposing) { if (disposing) timer.Dispose(); base.Dispose(disposing); }
    }

    // ------------------------------------------------------------------------------------------------ settings window
    class SettingsForm : Form
    {
        readonly Settings settings;
        readonly Dictionary<string, Control> inputs = new Dictionary<string, Control>();
        static readonly Color Field = Color.FromArgb(24, 30, 46);

        // The boxes, in order: a title, then its options ("key", "key=another label here"; ">key": set in under the
        // one above it, which it depends on). An option not listed goes at the end of the box named as its group
        // (a new box if there is none).
        static readonly string[][] BoxLayout =
        {
            new[] { "Game", "uncapped", "cutscene_fps_30", "ignore_focus", "save_snapshots" },
            new[] { "Sound", "audio_resync", "cut_carry", "surround", ">gain_fl", ">gain_fr", ">gain_c", ">gain_lfe", ">gain_sl", ">gain_sr", ">sub_bass" },
            new[] { "Picture", "fullscreen", "resolution", "handheld", "upscaler", ">fsr_sharpness=FSR 1 sharpening", "aniso",
                "ao", "shadow_res", "present", "low_latency" },
            new[] { "HDR (experimental)", "hdr=HDR output", ">hdr_peak", ">hdr_game", ">hdr_ui", ">hdr_hue" },
            new[] { "Anti-aliasing and upscaling (experimental)", "temporal=Method", ">temporal_quality=Quality",
                ">temporal_sharpness" },
            new[] { "Frame rate display", "fps_counter=Show", ">fps_corner=Position" },
            new[] { "Ultrawide and HUD", "hud_edges=HUD at the screen's edges" },
            new[] { "Title screen", "port_credit", "title_own_twin" },
            new[] { "Mouse and keyboard", "mouse_look", ">mouse_sens=Camera sensitivity (%)", ">mouse_invert=Invert up and down",
                "prompts" },
            new[] { "Controller", "swap_ab", "rumble", "hd_rumble" },
            new[] { "Shaders and performance", "gpu_warm", "async_submit", "bc7", "heap_in_ram" },
            new[] { "Troubleshooting", "gpu_astc", "gpl", "pipe_warm", "gpu_hang_ms", "record_input", "save_states",
                "show_consoles", "extra_env" },
        };

        // (a box's tab: answers BM_CLICK as the launcher's buttons do, for UI tests and screen readers' default action)
        class BoxHead : Label
        {
            protected override void WndProc(ref Message m)
            {
                if (m.Msg == 0xF5) { OnClick(EventArgs.Empty); return; }
                base.WndProc(ref m);
            }
        }

        class Row { public Opt O; public string Label; public bool Child; }
        class Box { public string Title; public Panel Body; public Label Head; public Control End; public List<Row> Rows = new List<Row>(); }

        readonly List<Box> boxes = new List<Box>();
        string current;  // the open tab: its box's title (settings_tab)
        Panel list;
        FlowLayoutPanel strip;
        Control listTop, listEnd, foot;
        ToolTip tips;
        static readonly Color HeadBack = Color.FromArgb(23, 39, 74), HeadOn = Color.FromArgb(44, 76, 140), HeadLit = Color.FromArgb(33, 56, 107);

        List<Box> Arrange()
        {
            var result = new List<Box>();
            var used = new HashSet<string>();
            foreach (var g in BoxLayout)
            {
                var box = new Box { Title = g[0] };
                foreach (var item in g.Skip(1))
                {
                    bool child = item.StartsWith(">");
                    string key = child ? item.Substring(1) : item, label = null;
                    int eq = key.IndexOf('=');
                    if (eq > 0) { label = key.Substring(eq + 1); key = key.Substring(0, eq); }
                    var o = Options.All.FirstOrDefault(x => x.Key == key);
                    if (o == null) continue;  // (not in this branch)
                    used.Add(key);
                    box.Rows.Add(new Row { O = o, Label = label ?? o.Label, Child = child });
                }
                if (box.Rows.Count > 0) result.Add(box);
            }
            foreach (var o in Options.All)
            {
                if (used.Contains(o.Key)) continue;
                var box = result.FirstOrDefault(b => b.Title == o.Group);
                if (box == null) { box = new Box { Title = o.Group }; result.Add(box); }
                box.Rows.Add(new Row { O = o, Label = o.Label, Child = false });
            }
            return result;
        }

        // The first sentence of an explanation shows under the name; the rest is a tooltip
        static void SplitHelp(string help, out string first, out string rest)
        {
            first = help ?? "";
            rest = "";
            int dot = first.IndexOf(". "), line = first.IndexOf('\n');
            if (line >= 0 && (dot < 0 || line < dot)) { rest = first.Substring(line + 1).Replace('\n', ' '); first = first.Substring(0, line); }
            else if (dot >= 0 && dot + 2 < first.Length) { rest = first.Substring(dot + 2).Replace('\n', ' '); first = first.Substring(0, dot + 1); }
        }

        static string Wrap(string text, int width)
        {
            var sb = new StringBuilder();
            int line = 0;
            foreach (var word in text.Split(' '))
            {
                if (line > 0 && line + word.Length + 1 > width) { sb.Append('\n'); line = 0; }
                else if (line > 0) { sb.Append(' '); line++; }
                sb.Append(word);
                line += word.Length;
            }
            return sb.ToString();
        }

        // The tabs (issue #43): one box at a time, under the tab strip. Sizes come from the controls themselves, which
        // Windows has scaled.
        void Relayout()
        {
            if (boxes.Count == 0 || foot == null) return;
            Box cur = boxes.FirstOrDefault(x => x.Title == current) ?? boxes[0];
            current = cur.Title;
            int gap = Math.Max(4, cur.Head.Height / 4), bottom = 0;
            listTop.Height = TextRenderer.MeasureText(listTop.Text, listTop.Font, new Size(listTop.Width, 1000), TextFormatFlags.WordBreak).Height + 2;
            strip.Top = listTop.Bottom + gap;
            foreach (Control c in strip.Controls) bottom = Math.Max(bottom, c.Bottom);
            strip.Height = bottom;
            list.SuspendLayout();
            list.AutoScrollPosition = new Point(0, 0);
            foreach (var b in boxes)
            {
                b.Head.BackColor = b == cur ? HeadOn : HeadBack;
                b.Head.Invalidate();
                b.Body.Visible = b == cur;
            }
            list.Top = strip.Bottom + gap;
            list.Height = foot.Top - gap - list.Top;
            cur.Body.Top = 0;
            cur.Body.Height = cur.End.Bottom;
            listEnd.Top = cur.Body.Bottom + gap;
            list.ResumeLayout();
        }

        void Pick(Box b)
        {
            if (b.Title == current) return;
            current = b.Title;
            Relayout();
            try { settings.Set("settings_tab", current); settings.Save(); } catch { }
        }

        // Ctrl+Tab and Ctrl+Shift+Tab (or Ctrl+Page Down / Up) step through the tabs
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            int step = keyData == (Keys.Control | Keys.Tab) || keyData == (Keys.Control | Keys.PageDown) ? 1
                     : keyData == (Keys.Control | Keys.Shift | Keys.Tab) || keyData == (Keys.Control | Keys.PageUp) ? -1 : 0;
            if (step != 0 && boxes.Count > 0)
            {
                int i = boxes.FindIndex(x => x.Title == current);
                Pick(boxes[((i < 0 ? 0 : i) + step + boxes.Count) % boxes.Count]);
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnShown(EventArgs e) { base.OnShown(e); Relayout(); }

        public SettingsForm(Settings settings)
        {
            this.settings = settings;
            Text = "Astral Chain PC settings";
            Font = new Font("Segoe UI", 9F);
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(560, 640);
            BackColor = Color.FromArgb(14, 17, 28);
            ForeColor = Theme.Text;

            // Header: title, close button; the window is dragged by it
            var header = new Label { Text = "SETTINGS", Font = new Font("Segoe UI Semibold", 12F), ForeColor = Theme.Text,
                Location = new Point(1, 1), Size = new Size(558, 42), Padding = new Padding(14, 0, 0, 0),
                TextAlign = ContentAlignment.MiddleLeft, BackColor = Color.FromArgb(9, 11, 20) };
            header.MouseDown += (s, e) =>
            {
                if (e.Button != MouseButtons.Left) return;
                Theme.Drag(this);
            };
            var close = new GlyphButton { Glyph = "\u2715", AccessibleName = "Close", Location = new Point(518, 7), Size = new Size(34, 30) };
            close.Click += (s, e) => DialogResult = DialogResult.Cancel;
            Controls.Add(close);
            Controls.Add(header);
            Paint += (s, e) =>
            {
                using (var pen = new Pen(Color.FromArgb(150, Theme.Accent))) e.Graphics.DrawRectangle(pen, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
                using (var line = new Pen(Theme.Accent, 2)) e.Graphics.DrawLine(line, 1, 43, 120, 43);
            };

            tips = new ToolTip { AutoPopDelay = 30000, InitialDelay = 300, ReshowDelay = 100 };
            current = settings.Raw("settings_tab");
            listTop = new Label { ForeColor = Theme.Dim, Location = new Point(12, 50), Size = new Size(536, 50),
                Text = "Keys in the game: F1 settings, F2 HUD layout and size, F3 hide the HUD, F6 / F7 save and load a state " +
                       "(Save states, in the Troubleshooting tab), F11 fullscreen.\n(?) after a name: point at it for more. " +
                       "Ctrl+Tab: the next tab." };
            Controls.Add(listTop);
            // (the tabs, in rows: all of them in view)
            strip = new FlowLayoutPanel { Location = new Point(11, 102), Size = new Size(538, 120), WrapContents = true,
                FlowDirection = FlowDirection.LeftToRight, BackColor = BackColor, Margin = Padding.Empty, Padding = Padding.Empty };
            Controls.Add(strip);
            var panel = new Panel { Location = new Point(1, 230), Size = new Size(558, 358), AutoScroll = true };
            Controls.Add(panel);
            list = panel;
            Color boxBack = Color.FromArgb(17, 22, 38), edge = Color.FromArgb(43, 58, 92);
            foreach (var box in Arrange())
            {
                var b = box;
                b.Body = new Panel { Location = new Point(10, 0), Size = new Size(520, 40), BackColor = boxBack };
                b.Body.Paint += (s, e) =>
                {
                    var c = (Control)s;
                    using (var pen = new Pen(edge)) e.Graphics.DrawRectangle(pen, 0, 0, c.Width - 1, c.Height - 1);
                };
                string tab = b.Title.Replace(" (experimental)", "");  // (the tab is short; the box's settings say it)
                b.Head = new BoxHead { Text = tab, Font = new Font("Segoe UI Semibold", 9F), ForeColor = Theme.Text,
                    BackColor = HeadBack, AutoSize = true, Padding = new Padding(8, 5, 8, 5), Margin = new Padding(0, 0, 4, 4),
                    Cursor = Cursors.Hand, AccessibleName = b.Title };
                b.Head.Click += (s, e) => Pick(b);
                b.Head.MouseEnter += (s, e) => { if (b.Title != current) b.Head.BackColor = HeadLit; };
                b.Head.MouseLeave += (s, e) => b.Head.BackColor = b.Title == current ? HeadOn : HeadBack;
                b.Head.Paint += (s, e) =>
                {   // (a bright bar under the open tab)
                    var c = (Control)s;
                    if (b.Title == current) using (var bar = new SolidBrush(Theme.Accent)) e.Graphics.FillRectangle(bar, 0, c.Height - 3, c.Width, 3);
                };
                strip.Controls.Add(b.Head);
                if (b.Title != tab)
                {
                    var note = new Label { Text = b.Title, Font = new Font("Segoe UI Semibold", 9.5F), ForeColor = Theme.Text,
                        Location = new Point(12, 8), AutoSize = true };
                    b.Body.Controls.Add(note);
                }
                int y = b.Title != tab ? 34 : 10;
                bool firstRow = true;
                foreach (var row in b.Rows)
                {
                    Opt o = row.O;
                    if (!firstRow)
                    {   // (issue #43: thicker and brighter than the first 1-pixel line)
                        b.Body.Controls.Add(new Panel { Location = new Point(12, y), Size = new Size(496, 2), BackColor = Color.FromArgb(62, 82, 128) });
                        y += 7;
                    }
                    firstRow = false;
                    int x = 12 + (row.Child ? 18 : 0);
                    string first, rest;
                    SplitHelp(o.Help, out first, out rest);
                    string tip = rest.Length > 0 ? Wrap(rest, 64) : null;
                    string name = row.Label + (tip != null ? "  (?)" : "");
                    string value = settings.Get(o.Key);
                    Control input;
                    if (o.Kind == OptKind.Check)
                    {
                        input = new CheckBox { Text = name, Checked = value == "1", Location = new Point(x, y), Size = new Size(508 - x, 22) };
                        b.Body.Controls.Add(input);
                        y += 24;
                    }
                    else if (o.Kind == OptKind.Folder)
                    {
                        var folderLabel = new Label { Text = name, Location = new Point(x, y + 3), AutoSize = true };
                        b.Body.Controls.Add(folderLabel);
                        if (tip != null) tips.SetToolTip(folderLabel, tip);
                        var folder = new TextBox { Text = value, Location = new Point(250, y), Size = new Size(178, 24),
                            BackColor = Field, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle };
                        var browse = new NeonButton { Text = "Browse", Location = new Point(434, y - 2), Size = new Size(74, 28) };
                        browse.Click += (s, e) =>
                        {
                            using (var d = new FolderBrowserDialog { Description = o.Label, ShowNewFolderButton = true })
                            {
                                if (folder.Text.Trim() != "" && Directory.Exists(folder.Text.Trim())) d.SelectedPath = folder.Text.Trim();
                                if (d.ShowDialog(this) == DialogResult.OK) folder.Text = d.SelectedPath;
                            }
                        };
                        b.Body.Controls.Add(browse);
                        b.Body.Controls.Add(folder);
                        input = folder;
                        y += 30;
                    }
                    else
                    {
                        var label = new Label { Text = name, Location = new Point(x, y + 3), AutoSize = true };
                        b.Body.Controls.Add(label);
                        if (tip != null) tips.SetToolTip(label, tip);
                        if (o.Kind == OptKind.Choice)
                        {
                            var combo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat,
                                BackColor = Field, ForeColor = Theme.Text, Location = new Point(250, y), Size = new Size(258, 24) };
                            foreach (var c in o.Choices) combo.Items.Add(c.Split('|')[1]);
                            int index = Array.FindIndex(o.Choices, c => c.Split('|')[0] == value);
                            combo.SelectedIndex = index < 0 ? 0 : index;
                            input = combo;
                        }
                        else if (o.Kind == OptKind.Number)
                        {
                            int n;
                            if (!int.TryParse(value, out n)) n = int.Parse(o.Default);
                            input = new NumericUpDown { Minimum = o.Min, Maximum = o.Max, Increment = o.Step > 0 ? o.Step : o.Max - o.Min <= 100 ? 1 : 100,
                                Value = Math.Max(o.Min, Math.Min(o.Max, n)), Location = new Point(250, y),
                                Size = new Size(100, 24), BackColor = Field, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle };
                        }
                        else
                            input = new TextBox { Text = value, Location = new Point(250, y), Size = new Size(258, 24),
                                BackColor = Field, ForeColor = Theme.Text, BorderStyle = BorderStyle.FixedSingle };
                        b.Body.Controls.Add(input);
                        y += 28;
                    }
                    if (tip != null) tips.SetToolTip(input, tip);
                    inputs[o.Key] = input;
                    if (first.Length > 0)
                    {
                        int hx = x + 18, hw = 508 - hx;
                        var help = new Label { Text = first, ForeColor = Theme.Dim, Location = new Point(hx, y), Font = Font, Size = new Size(hw, 32) };
                        help.Height = TextRenderer.MeasureText(first, help.Font, new Size(hw, 1000), TextFormatFlags.WordBreak).Height + 2;
                        if (tip != null) tips.SetToolTip(help, tip);
                        b.Body.Controls.Add(help);
                        y += help.Height + 4;
                    }
                }
                b.End = new Label { Location = new Point(0, y + 3), Size = new Size(1, 1) };
                b.Body.Controls.Add(b.End);
                panel.Controls.Add(b.Body);
                boxes.Add(b);
            }
            listEnd = new Label { Location = new Point(0, 0), Size = new Size(1, 1) };
            panel.Controls.Add(listEnd);
            // (an option that does nothing with what another is set to is greyed out; issue #34)
            Depend("fsr_sharpness", "upscaler", v => v == "fsr1");
            Depend("temporal_quality", "temporal", v => v != "off");
            Depend("temporal_sharpness", "temporal", v => v == "fsr");
            Depend("fps_corner", "fps_counter", v => v != "0");

            var defaults = new NeonButton { Text = "Defaults", Location = new Point(14, 596), Size = new Size(100, 34) };
            defaults.Click += (s, e) => LoadDefaults();
            var ok = new NeonButton { Text = "Save", Primary = true, Location = new Point(338, 596), Size = new Size(100, 34) };
            ok.Click += (s, e) => { Store(); DialogResult = DialogResult.OK; };
            var cancelButton = new NeonButton { Text = "Cancel", Location = new Point(446, 596), Size = new Size(100, 34) };
            cancelButton.Click += (s, e) => DialogResult = DialogResult.Cancel;
            Controls.Add(defaults);
            Controls.Add(ok);
            Controls.Add(cancelButton);
            foot = defaults;
            KeyPreview = true;
            KeyDown += (s, e) => { if (e.KeyCode == Keys.Escape) DialogResult = DialogResult.Cancel; };
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
        }

        void Depend(string key, string on, Func<string, bool> used)
        {
            Control c, p;
            if (!inputs.TryGetValue(key, out c) || !inputs.TryGetValue(on, out p) || !(p is ComboBox)) return;
            var combo = (ComboBox)p;
            Opt o = Options.All.First(x => x.Key == on);
            EventHandler update = (s, e) => c.Enabled = used(o.Choices[Math.Max(0, combo.SelectedIndex)].Split('|')[0]);
            combo.SelectedIndexChanged += update;
            update(null, EventArgs.Empty);
        }

        void LoadDefaults()
        {
            foreach (var o in Options.All) ShowValue(o, o.Default);
        }

        void ShowValue(Opt o, string value)
        {
            var c = inputs[o.Key];
            if (c is CheckBox) ((CheckBox)c).Checked = value == "1";
            else if (c is ComboBox)
            {
                int index = Array.FindIndex(o.Choices, x => x.Split('|')[0] == value);
                ((ComboBox)c).SelectedIndex = index < 0 ? 0 : index;
            }
            else if (c is NumericUpDown) ((NumericUpDown)c).Value = int.Parse(value);
            else c.Text = value;
        }

        void Store()
        {
            foreach (var o in Options.All)
            {
                var c = inputs[o.Key];
                string v;
                if (c is CheckBox) v = ((CheckBox)c).Checked ? "1" : "0";
                else if (c is ComboBox) v = o.Choices[Math.Max(0, ((ComboBox)c).SelectedIndex)].Split('|')[0];
                else if (c is NumericUpDown) v = ((int)((NumericUpDown)c).Value).ToString();
                else v = c.Text.Trim();
                settings.Set(o.Key, v);
            }
        }
    }

    // ------------------------------------------------------------------------------------------------ controls window
    // Keyboard keys and mouse buttons for the Switch controller's buttons and sticks, two per action (main and
    // alternative). Kept in launcher.ini as keys=A:74,... and keys2=... (Windows virtual-key codes; mouse buttons 1 2 4 5
    // 6, wheel 14 / 15) and passed to the game as AC_KEYS / AC_KEYS2 (runtime/las/input_bindings.h, which holds the same
    // defaults); unchanged ones pass nothing. The game's button icons show the main binding (button_prompts.c).
    class ControlsForm : Form
    {
        // name (as AC_KEYS), label, default main, default alternative
        static readonly string[][] Actions = {
            new[] { "A", "A (interact)", "74", "0" }, new[] { "B", "B (dodge)", "75", "32" },
            new[] { "X", "X (item)", "73", "0" }, new[] { "Y", "Y (switch Legion)", "85", "0" },
            new[] { "L", "L (Legion action)", "81", "5" }, new[] { "R", "R (dismiss Legion)", "69", "6" },
            new[] { "ZL", "ZL (Legion)", "2", "90" }, new[] { "ZR", "ZR (attack)", "1", "67" },
            new[] { "PLUS", "+ (IRIS)", "13", "9" }, new[] { "MINUS", "- (pause menu)", "8", "27" },
            new[] { "LSTICK", "Left stick press", "16", "49" }, new[] { "RSTICK", "Right stick press", "4", "50" },
            new[] { "LUP", "Move up", "87", "0" }, new[] { "LDOWN", "Move down", "83", "0" },
            new[] { "LLEFT", "Move left", "65", "0" }, new[] { "LRIGHT", "Move right", "68", "0" },
            new[] { "RUP", "Camera up", "84", "0" }, new[] { "RDOWN", "Camera down", "71", "0" },
            new[] { "RLEFT", "Camera left", "70", "0" }, new[] { "RRIGHT", "Camera right", "72", "0" },
            new[] { "DUP", "D-pad up", "38", "14" }, new[] { "DDOWN", "D-pad down", "40", "15" },
            new[] { "DLEFT", "D-pad left", "37", "0" }, new[] { "DRIGHT", "D-pad right", "39", "0" },
        };
        static readonly string[] SettingKeys = { "keys", "keys2" }, EnvNames = { "AC_KEYS", "AC_KEYS2" };

        readonly Settings settings;
        readonly Dictionary<string, int>[] keys;
        readonly Dictionary<string, NeonButton> buttons = new Dictionary<string, NeonButton>();  // "name/slot"
        readonly Label hint;
        string capturing;  // "name/slot"

        [DllImport("user32.dll")] static extern uint MapVirtualKey(uint code, uint mapType);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetKeyNameText(int lParam, StringBuilder text, int size);

        static Dictionary<string, int> Defaults(int slot)
        {
            return Actions.ToDictionary(a => a[0], a => int.Parse(a[2 + slot]));
        }

        // The one-binding defaults of launchers before the alternative bindings (keys= without keys2=)
        static readonly Dictionary<string, int> OldDefaults = new Dictionary<string, int> {
            { "A", 74 }, { "B", 75 }, { "X", 73 }, { "Y", 85 }, { "L", 81 }, { "R", 69 }, { "ZL", 90 }, { "ZR", 67 },
            { "PLUS", 13 }, { "MINUS", 8 }, { "LSTICK", 49 }, { "RSTICK", 50 }, { "LUP", 87 }, { "LDOWN", 83 },
            { "LLEFT", 65 }, { "LRIGHT", 68 }, { "RUP", 84 }, { "RDOWN", 71 }, { "RLEFT", 70 }, { "RRIGHT", 72 },
            { "DUP", 38 }, { "DDOWN", 40 }, { "DLEFT", 37 }, { "DRIGHT", 39 },
        };

        static Dictionary<string, int> Parse(string line, Dictionary<string, int> keys)
        {
            foreach (var part in (line ?? "").Split(','))
            {
                var kv = part.Split(':');
                int vk;
                if (kv.Length == 2 && keys.ContainsKey(kv[0]) && int.TryParse(kv[1], out vk) && vk >= 0 && vk < 256) keys[kv[0]] = vk;
            }
            return keys;
        }

        static Dictionary<string, int> LoadKeys(Settings settings, int slot)
        {
            if (settings.Raw("keys") != null && settings.Raw("keys2") == null) return Migrate(settings.Raw("keys"))[slot];
            return Parse(settings.Raw(SettingKeys[slot]), Defaults(slot));
        }

        // A keys= line saved before the alternative bindings lists every key, changed or not. Read as it is, it replaced
        // the new main bindings (no mouse) while the new alternatives came on top (Space dodging as well as doing what
        // it was set to). Instead: the new defaults, with the keys the player had changed from the old defaults put on
        // their actions; a key then used twice is kept only where the player put it, else in the main binding.
        static Dictionary<string, int>[] Migrate(string line)
        {
            var saved = Parse(line, new Dictionary<string, int>(OldDefaults));
            var keys = new[] { Defaults(0), Defaults(1) };
            var changed = Actions.Select(a => a[0]).Where(n => saved[n] != OldDefaults[n]).ToList();
            foreach (var n in changed) keys[0][n] = saved[n];
            var used = new HashSet<int>(changed.Select(n => saved[n]).Where(vk => vk != 0));
            foreach (var slot in new[] { 0, 1 })
                foreach (var a in Actions)
                {
                    int vk = keys[slot][a[0]];
                    if (vk == 0 || (slot == 0 && changed.Contains(a[0]))) continue;
                    if (used.Contains(vk)) keys[slot][a[0]] = 0; else used.Add(vk);
                }
            return keys;
        }

        static string Join(Dictionary<string, int> keys)
        {
            return string.Join(",", Actions.Select(a => a[0] + ":" + keys[a[0]]));
        }

        // "AC_KEYS=...;AC_KEYS2=..." for the game, only for a slot that differs from the defaults
        public static string Env(Settings settings)
        {
            var parts = new List<string>();
            for (int slot = 0; slot < 2; slot++)
            {
                var keys = LoadKeys(settings, slot);
                if (Join(keys) != Join(Defaults(slot))) parts.Add(EnvNames[slot] + "=" + Join(keys));
            }
            return string.Join(";", parts);
        }

        // The key's name on this keyboard layout ("J", "Enter", "Left Shift" ...), or the mouse button's
        public static string KeyName(int vk)
        {
            switch (vk)
            {
                case 0: return "(none)";
                case 1: return "Left click";
                case 2: return "Right click";
                case 4: return "Middle click";
                case 5: return "Mouse back";
                case 6: return "Mouse forward";
                case 14: return "Wheel up";
                case 15: return "Wheel down";
            }
            uint scan = MapVirtualKey((uint)vk, 0);
            bool extended = (vk >= 33 && vk <= 40) || vk == 45 || vk == 46 || vk == 111 || vk == 144;
            var text = new StringBuilder(64);
            if (scan != 0) GetKeyNameText((int)(scan << 16) | (extended ? 1 << 24 : 0), text, text.Capacity);
            string name = text.ToString();
            if (name.Length > 1 && name == name.ToUpperInvariant())  // ("ENTER" -> "Enter")
                name = System.Globalization.CultureInfo.CurrentCulture.TextInfo.ToTitleCase(name.ToLowerInvariant());
            return name.Length > 0 ? name : "Key " + vk;
        }

        public ControlsForm(Settings settings)
        {
            this.settings = settings;
            keys = new[] { LoadKeys(settings, 0), LoadKeys(settings, 1) };
            Text = "Astral Chain PC controls";
            Font = new Font("Segoe UI", 9F);
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(900, 580);
            BackColor = Color.FromArgb(14, 17, 28);
            ForeColor = Theme.Text;

            var header = new Label { Text = "CONTROLS", Font = new Font("Segoe UI Semibold", 12F), ForeColor = Theme.Text,
                Location = new Point(1, 1), Size = new Size(898, 42), Padding = new Padding(14, 0, 0, 0),
                TextAlign = ContentAlignment.MiddleLeft, BackColor = Color.FromArgb(9, 11, 20) };
            header.MouseDown += (s, e) => { if (e.Button == MouseButtons.Left) Theme.Drag(this); };
            var close = new GlyphButton { Glyph = "✕", AccessibleName = "Close", Location = new Point(858, 7), Size = new Size(34, 30) };
            close.Click += (s, e) => DialogResult = DialogResult.Cancel;
            Controls.Add(close);
            Controls.Add(header);
            Paint += (s, e) =>
            {
                using (var pen = new Pen(Color.FromArgb(150, Theme.Accent))) e.Graphics.DrawRectangle(pen, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
                using (var line = new Pen(Theme.Accent, 2)) e.Graphics.DrawLine(line, 1, 43, 120, 43);
            };

            string[] titles = { "BUTTONS", "STICKS AND D-PAD" };
            for (int col = 0; col < 2; col++)
            {
                int x = 20 + col * 440, y = 56;
                Controls.Add(new Label { Text = titles[col], Font = new Font("Segoe UI", 10F, FontStyle.Bold), Location = new Point(x, y),
                    AutoSize = true, ForeColor = Theme.Accent });
                Controls.Add(new Label { Text = "MAIN", Location = new Point(x + 150, y + 3), AutoSize = true, ForeColor = Theme.Dim });
                Controls.Add(new Label { Text = "ALTERNATIVE", Location = new Point(x + 284, y + 3), AutoSize = true, ForeColor = Theme.Dim });
                y += 30;
                for (int i = col * 12; i < col * 12 + 12; i++)
                {
                    var a = Actions[i];
                    Controls.Add(new Label { Text = a[1], Location = new Point(x, y + 6), AutoSize = true });
                    for (int slot = 0; slot < 2; slot++)
                    {
                        var b = new NeonButton { Location = new Point(x + 146 + slot * 134, y), Size = new Size(128, 30),
                            AccessibleName = (slot == 0 ? "Main" : "Alternative") + " key for " + a[1] };
                        string id = a[0] + "/" + slot;
                        b.MouseDown += (s, e) => OnButtonMouse(id, e.Button);
                        b.MouseWheel += (s, e) => OnWheel(e.Delta);
                        b.Click += (s, e) => { if (!(e is MouseEventArgs)) StartCapture(id); };  // (keyboard / accessibility)
                        buttons[id] = b;
                        Controls.Add(b);
                    }
                    y += 33;
                }
            }
            MouseDown += (s, e) => { if (capturing != null) { if (e.Button == MouseButtons.Left) { capturing = null; ShowKeys(); } else OnButtonMouse(null, e.Button); } };
            MouseWheel += (s, e) => OnWheel(e.Delta);
            hint = new Label { Location = new Point(20, 490), Size = new Size(860, 38), ForeColor = Theme.Dim,
                Text = "Click a box, then press a key, a mouse button or turn the wheel (clicking the box again: left click; " +
                       "Esc: keep the old one; Delete: none). One already in use swaps places.\n" +
                       "In the game, a click takes the mouse: it then moves the camera. Hold Alt or switch windows to get it back." };
            Controls.Add(hint);
            ShowKeys();

            var defaults = new NeonButton { Text = "Defaults", Location = new Point(14, 536), Size = new Size(100, 34) };
            defaults.Click += (s, e) =>
            {
                capturing = null;
                for (int slot = 0; slot < 2; slot++) foreach (var kv in Defaults(slot)) keys[slot][kv.Key] = kv.Value;
                ShowKeys();
            };
            var ok = new NeonButton { Text = "Save", Primary = true, Location = new Point(678, 536), Size = new Size(100, 34) };
            ok.Click += (s, e) =>
            {
                for (int slot = 0; slot < 2; slot++) settings.Set(SettingKeys[slot], Join(keys[slot]));
                DialogResult = DialogResult.OK;
            };
            var cancelButton = new NeonButton { Text = "Cancel", Location = new Point(786, 536), Size = new Size(100, 34) };
            cancelButton.Click += (s, e) => DialogResult = DialogResult.Cancel;
            Controls.Add(defaults);
            Controls.Add(ok);
            Controls.Add(cancelButton);
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
        }

        void ShowKeys()
        {
            foreach (var a in Actions)
                for (int slot = 0; slot < 2; slot++)
                {
                    string id = a[0] + "/" + slot;
                    var b = buttons[id];
                    b.Text = capturing == id ? "Press..." : KeyName(keys[slot][a[0]]);
                    b.Primary = capturing == id;
                    b.Invalidate();
                }
        }

        void StartCapture(string id)
        {
            capturing = id;
            buttons[id].Focus();
            ShowKeys();
        }

        // Binds vk to the action being captured; a binding already used by another one swaps places with it.
        void Assign(int vk)
        {
            if (capturing == null) return;
            string name = capturing.Split('/')[0];
            int slot = capturing.EndsWith("/1") ? 1 : 0;
            if (vk != 0)
                for (int s = 0; s < 2; s++)
                    foreach (var other in keys[s].Where(kv => kv.Value == vk && !(s == slot && kv.Key == name)).Select(kv => kv.Key).ToList())
                        keys[s][other] = keys[slot][name];
            keys[slot][name] = vk;
            capturing = null;
            ShowKeys();
        }

        void OnButtonMouse(string id, MouseButtons button)
        {
            int vk = button == MouseButtons.Left ? 1 : button == MouseButtons.Right ? 2 : button == MouseButtons.Middle ? 4 :
                     button == MouseButtons.XButton1 ? 5 : button == MouseButtons.XButton2 ? 6 : 0;
            if (vk == 0) return;
            if (capturing != null && (vk != 1 || id == capturing)) { Assign(vk); return; }
            if (vk == 1 && id != null) StartCapture(id);  // (a left click on a box starts or moves the capture)
        }

        void OnWheel(int delta)
        {
            if (capturing != null && delta != 0) Assign(delta > 0 ? 14 : 15);
        }

        // Every key press reaches here first (arrows, Tab, Enter and Alt included): the raw virtual-key code, as the
        // game window receives it.
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            const int WM_KEYDOWN = 0x100, WM_SYSKEYDOWN = 0x104;
            if (msg.Msg != WM_KEYDOWN && msg.Msg != WM_SYSKEYDOWN) return base.ProcessCmdKey(ref msg, keyData);
            int vk = (int)msg.WParam & 0xFF;
            if (capturing == null)
            {
                if (vk == 27) { DialogResult = DialogResult.Cancel; return true; }
                return base.ProcessCmdKey(ref msg, keyData);
            }
            if (vk == 27) { capturing = null; ShowKeys(); return true; }
            if (vk == 46) { Assign(0); return true; }  // (Delete: none)
            if (vk == 91 || vk == 92 || vk < 8) return true;  // (Windows keys; mouse buttons come as clicks)
            Assign(vk);
            return true;
        }
    }
}
