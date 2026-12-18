using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace Pisonet.Agent
{
    // Plays the kiosk music and the timer warning clips.
    //
    // Order of attempts:
    //   1. Windows Media Player COM (WMPlayer.OCX) - decodes MP3 through
    //      Media Foundation, no window, no extra assemblies.
    //   2. winmm MCI - works on machines that still have the MCI driver table.
    //   3. Caller falls back to Console.Beep tones when both fail.
    public static class Sound
    {
        // Warning clips and the background track each have their own player
        // instance, so their levels never interfere with one another.
        public const int VolumePercent = 50;        // timer warnings
        public const int MusicVolumePercent = 70;   // login-screen music

        const int WpsPlaying = 3;

        class Clip
        {
            public object Wmp;
            public object Controls;
            public string MciAlias;
            public bool Loop;
            public int Volume;
        }

        static readonly Dictionary<string, Clip> Clips = new Dictionary<string, Clip>();

        [DllImport("winmm.dll", CharSet = CharSet.Unicode)]
        private static extern int mciSendStringW(
            string command, StringBuilder returnValue, int returnLength, IntPtr hwndCallback);

        static int Mci(string command)
        {
            try
            {
                StringBuilder sb = new StringBuilder(256);
                return mciSendStringW(command, sb, sb.Capacity, IntPtr.Zero);
            }
            catch { return -1; }
        }

        static string MciOut(string command)
        {
            try
            {
                StringBuilder sb = new StringBuilder(256);
                if (mciSendStringW(command, sb, sb.Capacity, IntPtr.Zero) != 0) return "";
                return sb.ToString().Trim();
            }
            catch { return ""; }
        }

        static object GetProp(object o, string name)
        {
            return o.GetType().InvokeMember(name, BindingFlags.GetProperty, null, o, null);
        }

        static void SetProp(object o, string name, object value)
        {
            o.GetType().InvokeMember(name, BindingFlags.SetProperty, null, o, new object[] { value });
        }

        static void Call(object o, string name)
        {
            o.GetType().InvokeMember(name, BindingFlags.InvokeMethod, null, o, null);
        }

        public static bool Open(string alias, string path)
        {
            return Open(alias, path, false, VolumePercent);
        }

        // Music: plays continuously and restarts by itself when it ends.
        public static bool OpenLoop(string alias, string path)
        {
            return Open(alias, path, true, MusicVolumePercent);
        }

        static bool Open(string alias, string path, bool loop, int volume)
        {
            if (string.IsNullOrEmpty(alias) || string.IsNullOrEmpty(path)) return false;
            if (!File.Exists(path)) return false;

            Close(alias);

            Clip c = new Clip();
            c.Loop = loop;
            c.Volume = volume;

            try
            {
                Type t = Type.GetTypeFromProgID("WMPlayer.OCX");
                if (t != null)
                {
                    c.Wmp = Activator.CreateInstance(t);
                    object settings = GetProp(c.Wmp, "settings");
                    if (settings != null)
                    {
                        SetProp(settings, "enableErrorDialogs", false);
                        SetProp(settings, "autoStart", false);      // do not blare on load
                        SetProp(settings, "volume", volume);
                        if (loop)
                        {
                            // WMP loops the item itself, so no polling needed.
                            settings.GetType().InvokeMember(
                                "setMode", BindingFlags.InvokeMethod, null,
                                settings, new object[] { "Loop", true });
                        }
                    }
                    SetProp(c.Wmp, "URL", path);
                    c.Controls = GetProp(c.Wmp, "controls");
                    if (c.Controls != null)
                    {
                        Clips[alias] = c;
                        return true;
                    }
                    Release(c);
                }
            }
            catch
            {
                Release(c);
            }

            // WMP unavailable - try the MCI driver table.
            int r = Mci("open \"" + path + "\" type mpegvideo alias " + alias);
            if (r != 0) r = Mci("open \"" + path + "\" alias " + alias);
            if (r == 0)
            {
                c.MciAlias = alias;
                Clips[alias] = c;
                Mci("setaudio " + alias + " volume to " + (volume * 10));   // MCI wants 0-1000
                return true;
            }
            return false;
        }

        public static void Play(string alias)
        {
            Clip c;
            if (alias == null || !Clips.TryGetValue(alias, out c)) return;

            try
            {
                if (c.Controls != null)
                {
                    if (c.Loop && IsPlaying(c)) return;   // keep the music rolling
                    object settings = GetProp(c.Wmp, "settings");
                    if (settings != null) SetProp(settings, "volume", c.Volume);
                    Call(c.Controls, "stop");             // stop resets to the beginning
                    Call(c.Controls, "play");
                    return;
                }
            }
            catch { }

            if (c.MciAlias != null)
            {
                Mci("setaudio " + c.MciAlias + " volume to " + (c.Volume * 10));
                Mci("play " + c.MciAlias + " from 0");
            }
        }

        static bool IsPlaying(Clip c)
        {
            try
            {
                object state = GetProp(c.Wmp, "playState");
                return state != null && Convert.ToInt32(state) == WpsPlaying;
            }
            catch { return false; }
        }

        // MCI has no loop mode for mpegvideo, so looping clips are re-started
        // here. Call once per second. No-op when WMP is doing the playback.
        public static void Tick()
        {
            if (Clips.Count == 0) return;

            List<string> again = null;
            foreach (KeyValuePair<string, Clip> kv in Clips)
            {
                Clip c = kv.Value;
                if (!c.Loop || c.MciAlias == null) continue;
                if (MciOut("status " + c.MciAlias + " mode") == "stopped")
                {
                    if (again == null) again = new List<string>();
                    again.Add(kv.Key);
                }
            }
            if (again == null) return;
            foreach (string key in again) Play(key);
        }

        public static void Stop(string alias)
        {
            Clip c;
            if (alias == null || !Clips.TryGetValue(alias, out c)) return;

            try { if (c.Controls != null) Call(c.Controls, "stop"); } catch { }
            if (c.MciAlias != null) Mci("stop " + c.MciAlias);
        }

        public static void Close(string alias)
        {
            Clip c;
            if (alias == null || !Clips.TryGetValue(alias, out c)) return;
            Clips.Remove(alias);
            Release(c);
        }

        static void Release(Clip c)
        {
            if (c == null) return;
            try { if (c.Controls != null) Call(c.Controls, "stop"); } catch { }
            try { if (c.Wmp != null) Call(c.Wmp, "close"); } catch { }
            if (c.MciAlias != null) Mci("close " + c.MciAlias);
            if (c.Wmp != null)
            {
                try { Marshal.ReleaseComObject(c.Wmp); } catch { }
            }
            c.Wmp = null;
            c.Controls = null;
            c.MciAlias = null;
        }
    }
}
