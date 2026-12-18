using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Pisonet.Agent
{
    // Silences every OTHER application while the kiosk is on its login /
    // register / account screens, so a leftover game or YouTube tab cannot make
    // noise before anyone has paid. Starting a session makes everything audible
    // again. The agent's own process is never touched, so the login music and
    // the 1:00 / 0:10 warnings always play.
    //
    // Two deliberate design points, both learned the hard way:
    //
    //   1. ALL active render endpoints are covered, not just the default one.
    //      A game pointed at a secondary device (USB headset, HDMI audio) would
    //      otherwise slip through.
    //
    //   2. The policy is STATE, not a list of sessions we remember muting.
    //      Remembering was the original design and it broke badly: if a previous
    //      agent instance (restart, crash, Ctrl+Shift+Q) left an app muted, the
    //      new instance saw muted=True, assumed the user had done it, skipped
    //      recording it - and so never unmuted it. The app stayed silent through
    //      paid time. Setting the state unconditionally on both edges cannot get
    //      stuck, at the cost of also clearing a manual mute at playtime.
    //
    // GUIDs and vtable order come from the platform interface definitions
    // (mmdeviceapi / audioclient / audiopolicy). Slots must be declared in exact
    // order including inherited ones; a wrong slot is an access violation, not
    // an error code.
    static class AudioMute
    {
        const int ERender = 0;
        const int RoleConsole = 1;
        const int DeviceStateActive = 0x00000001;
        const int ClsCtxInprocServer = 1;

        static readonly Guid IID_IAudioSessionManager2 = new Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F");
        static readonly Guid IID_ISimpleAudioVolume = new Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8");

        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        class MMDeviceEnumeratorCo { }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"),
         InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDeviceEnumerator
        {
            [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);
            [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
            [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IntPtr device);
            [PreserveSig] int RegisterEndpointNotificationCallback(IntPtr client);
            [PreserveSig] int UnregisterEndpointNotificationCallback(IntPtr client);
        }

        [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"),
         InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDeviceCollection
        {
            [PreserveSig] int GetCount(out uint count);
            [PreserveSig] int Item(uint index, out IMMDevice device);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"),
         InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDevice
        {
            [PreserveSig]
            int Activate([In, MarshalAs(UnmanagedType.LPStruct)] Guid iid, int clsCtx, IntPtr props,
                         [MarshalAs(UnmanagedType.IUnknown)] out object iface);
            [PreserveSig] int OpenPropertyStore(int stgmAccess, out IntPtr props);
            [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
            [PreserveSig] int GetState(out int state);
        }

        [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"),
         InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioSessionManager2
        {
            // inherited IAudioSessionManager
            [PreserveSig] int GetAudioSessionControl(IntPtr eventCtx, int flags, out IntPtr session);
            [PreserveSig] int GetSimpleAudioVolume(IntPtr eventCtx, int flags, out IntPtr volume);
            // IAudioSessionManager2
            [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator enumerator);
            [PreserveSig] int RegisterSessionNotification(IntPtr cb);
            [PreserveSig] int UnregisterSessionNotification(IntPtr cb);
            [PreserveSig] int RegisterDuckNotification(IntPtr sessionId, IntPtr count);
            [PreserveSig] int UnregisterDuckNotification(IntPtr sessionId);
        }

        [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"),
         InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioSessionEnumerator
        {
            [PreserveSig] int GetCount(out int count);
            [PreserveSig] int GetSession(int index, out IAudioSessionControl2 session);
        }

        // 9 IAudioSessionControl slots, then the 5 IAudioSessionControl2 slots.
        [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"),
         InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioSessionControl2
        {
            [PreserveSig] int GetState(out int state);
            [PreserveSig] int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string name);
            [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string name, IntPtr ctx);
            [PreserveSig] int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string path);
            [PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string path, IntPtr ctx);
            [PreserveSig] int GetGroupingParam(out Guid param);
            [PreserveSig] int SetGroupingParam(ref Guid param, IntPtr ctx);
            [PreserveSig] int RegisterAudioSessionNotification(IntPtr cb);
            [PreserveSig] int UnregisterAudioSessionNotification(IntPtr cb);
            [PreserveSig] int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id);
            [PreserveSig] int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id);
            [PreserveSig] int GetProcessId(out int pid);
            [PreserveSig] int IsSystemSoundsSession();
            [PreserveSig] int SetDuckingPreferences(bool preferDuck, IntPtr ctx);
        }

        [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"),
         InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface ISimpleAudioVolume
        {
            [PreserveSig] int SetMasterVolume(float level, ref Guid ctx);
            [PreserveSig] int GetMasterVolume(out float level);
            [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid ctx);
            [PreserveSig] int GetMute(out bool mute);
        }

        static volatile bool _engaged;
        static string _error = "";
        static int _foreign = -1;
        static int _foreignMuted = -1;
        static int _endpoints = -1;

        public static bool Engaged { get { return _engaged; } }
        public static string LastError { get { return _error; } }
        public static int ForeignSessions { get { return _foreign; } }
        public static int ForeignMuted { get { return _foreignMuted; } }
        public static int EndpointCount { get { return _endpoints; } }

        static IMMDeviceEnumerator Enumerator()
        {
            object co;
            try { co = new MMDeviceEnumeratorCo(); }
            catch (Exception ex) { _error = "enumerator: " + ex.Message; return null; }

            IMMDeviceEnumerator en = co as IMMDeviceEnumerator;
            if (en == null) _error = "IMMDeviceEnumerator not supported";
            return en;
        }

        // Active render endpoints. Falls back to the default endpoint if the
        // collection call is unavailable for some reason.
        static List<IMMDevice> RenderDevices(IMMDeviceEnumerator en)
        {
            List<IMMDevice> list = new List<IMMDevice>();

            IMMDeviceCollection col;
            if (en.EnumAudioEndpoints(ERender, DeviceStateActive, out col) == 0 && col != null)
            {
                uint n = 0;
                col.GetCount(out n);
                for (uint i = 0; i < n; i++)
                {
                    IMMDevice d;
                    if (col.Item(i, out d) == 0 && d != null) list.Add(d);
                }
                Marshal.ReleaseComObject(col);
            }

            if (list.Count == 0)
            {
                IMMDevice dflt;
                if (en.GetDefaultAudioEndpoint(ERender, RoleConsole, out dflt) == 0 && dflt != null)
                    list.Add(dflt);
            }
            return list;
        }

        static IAudioSessionManager2 Manager(IMMDevice dev)
        {
            object o;
            int hr = dev.Activate(IID_IAudioSessionManager2, ClsCtxInprocServer, IntPtr.Zero, out o);
            if (hr != 0 || o == null) { _error = "Activate session manager 0x" + hr.ToString("X8"); return null; }
            return o as IAudioSessionManager2;
        }

        // Walk every session on every active render device and force its mute
        // state, except our own process. Counts are refreshed for diagnostics.
        static void Apply(bool mute)
        {
            int mine = Process.GetCurrentProcess().Id;
            int foreign = 0, muted = 0, ends = 0;
            Guid ctx = Guid.Empty;

            IMMDeviceEnumerator en = Enumerator();
            if (en == null) return;

            List<IMMDevice> devs = RenderDevices(en);
            foreach (IMMDevice dev in devs)
            {
                ends++;
                IAudioSessionManager2 mgr = Manager(dev);
                if (mgr == null) { Marshal.ReleaseComObject(dev); continue; }

                IAudioSessionEnumerator se;
                if (mgr.GetSessionEnumerator(out se) != 0 || se == null)
                {
                    Marshal.ReleaseComObject(mgr);
                    Marshal.ReleaseComObject(dev);
                    continue;
                }

                int count;
                se.GetCount(out count);

                for (int i = 0; i < count; i++)
                {
                    IAudioSessionControl2 s;
                    if (se.GetSession(i, out s) != 0 || s == null) continue;

                    try
                    {
                        int pid = 0;
                        try { s.GetProcessId(out pid); } catch { }

                        // Our own audio must stay audible: login music and the
                        // time warnings come from this process.
                        if (pid == mine) continue;

                        foreign++;

                        object box = s;
                        IntPtr pUnk = IntPtr.Zero, pVol = IntPtr.Zero;
                        try
                        {
                            pUnk = Marshal.GetIUnknownForObject(box);
                            Guid iidVol = IID_ISimpleAudioVolume;
                            int q = Marshal.QueryInterface(pUnk, ref iidVol, out pVol);
                            if (q != 0 || pVol == IntPtr.Zero) continue;

                            ISimpleAudioVolume vol = (ISimpleAudioVolume)Marshal.GetObjectForIUnknown(pVol);
                            try
                            {
                                vol.SetMute(mute, ref ctx);

                                bool now = false;
                                vol.GetMute(out now);
                                if (now) muted++;
                            }
                            finally { Marshal.ReleaseComObject(vol); }
                        }
                        catch { }
                        finally
                        {
                            if (pVol != IntPtr.Zero) Marshal.Release(pVol);
                            if (pUnk != IntPtr.Zero) Marshal.Release(pUnk);
                        }
                    }
                    finally { Marshal.ReleaseComObject(s); }
                }

                Marshal.ReleaseComObject(se);
                Marshal.ReleaseComObject(mgr);
            }

            foreach (IMMDevice dev in devs) { try { Marshal.ReleaseComObject(dev); } catch { } }

            _endpoints = ends;
            _foreign = foreign;
            _foreignMuted = muted;
        }

        // Called when the kiosk goes back to a no-payment screen.
        public static void Engage()
        {
            _engaged = true;
            Apply(true);
        }

        // Re-applies while engaged, so an app that starts playing later is
        // caught within the sweep interval.
        public static void Sweep()
        {
            if (_engaged) Apply(true);
        }

        // Called when paid time begins: everything audible again, unconditionally.
        public static void Disengage()
        {
            _engaged = false;
            Apply(false);
        }

        // Diagnostic dump used by the standalone probe.
        public static string Describe()
        {
            StringBuilder sb = new StringBuilder();
            int mine = Process.GetCurrentProcess().Id;

            IMMDeviceEnumerator en = Enumerator();
            if (en == null) return "enumerator unavailable: " + _error;

            List<IMMDevice> devs = RenderDevices(en);
            sb.Append("active render endpoints=").Append(devs.Count).Append("\r\n");

            foreach (IMMDevice dev in devs)
            {
                string did = "";
                try { dev.GetId(out did); } catch { }
                sb.Append("\r\nENDPOINT ").Append(did).Append("\r\n");

                IAudioSessionManager2 mgr = Manager(dev);
                if (mgr == null) { sb.Append("  no session manager: ").Append(_error).Append("\r\n"); continue; }

                IAudioSessionEnumerator se;
                if (mgr.GetSessionEnumerator(out se) != 0) { sb.Append("  no session enumerator\r\n"); continue; }

                int count;
                se.GetCount(out count);
                sb.Append("  sessions=").Append(count).Append("\r\n");

                for (int i = 0; i < count; i++)
                {
                    IAudioSessionControl2 s;
                    if (se.GetSession(i, out s) != 0) continue;
                    try
                    {
                        int pid = 0;
                        try { s.GetProcessId(out pid); } catch { }

                        string pn = "?";
                        try { pn = Process.GetProcessById(pid).ProcessName; } catch { }

                        string extra = "";
                        object box = s;
                        IntPtr pUnk = IntPtr.Zero, pVol = IntPtr.Zero;
                        try
                        {
                            pUnk = Marshal.GetIUnknownForObject(box);
                            Guid iidVol = IID_ISimpleAudioVolume;
                            int q = Marshal.QueryInterface(pUnk, ref iidVol, out pVol);
                            if (q == 0 && pVol != IntPtr.Zero)
                            {
                                ISimpleAudioVolume vol = (ISimpleAudioVolume)Marshal.GetObjectForIUnknown(pVol);
                                bool m = false; vol.GetMute(out m);
                                float v = 0; vol.GetMasterVolume(out v);
                                extra = " muted=" + m + " vol=" + v.ToString("0.00");
                                Marshal.ReleaseComObject(vol);
                            }
                            else extra = " [volume QI 0x" + q.ToString("X8") + "]";
                        }
                        catch (Exception ex) { extra = " [err " + ex.Message + "]"; }
                        finally
                        {
                            if (pVol != IntPtr.Zero) Marshal.Release(pVol);
                            if (pUnk != IntPtr.Zero) Marshal.Release(pUnk);
                        }

                        sb.Append("  pid=").Append(pid).Append(" (").Append(pn).Append(")")
                          .Append(extra)
                          .Append(pid == mine ? "   <-- agent, never touched" : "").Append("\r\n");
                    }
                    finally { Marshal.ReleaseComObject(s); }
                }
                Marshal.ReleaseComObject(se);
                Marshal.ReleaseComObject(mgr);
            }

            foreach (IMMDevice dev in devs) { try { Marshal.ReleaseComObject(dev); } catch { } }
            return sb.ToString();
        }
    }
}
