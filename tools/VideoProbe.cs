using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

// VideoProbe.exe - run this on ONE pisonet client to find out which video
// backends that machine can actually use. Writes VideoProbe.log next to itself.
class VideoProbe
{
    [DllImport("winmm.dll", CharSet = CharSet.Unicode)]
    static extern int mciSendStringW(string cmd, StringBuilder ret, int len, IntPtr hwnd);

    [DllImport("mfplat.dll")] static extern int MFStartup(int v, int f);
    [DllImport("mfplat.dll")] static extern int MFCreateAttributes(out IntPtr attrs, int count);
    [DllImport("mfreadwrite.dll", CharSet = CharSet.Unicode)]
    static extern int MFCreateSourceReaderFromURL(string url, IntPtr attrs, out IntPtr reader);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int QIFn(IntPtr self, ref Guid iid, out IntPtr obj);

    static StringBuilder log = new StringBuilder();
    static void Say(string s) { Console.WriteLine(s); log.AppendLine(s); }

    static int RawQI(IntPtr unk, string iid)
    {
        try
        {
            IntPtr vt = Marshal.ReadIntPtr(unk);
            IntPtr fn = Marshal.ReadIntPtr(vt, 0);
            QIFn d = (QIFn)Marshal.GetDelegateForFunctionPointer(fn, typeof(QIFn));
            Guid g = new Guid(iid);
            IntPtr p;
            int hr = d(unk, ref g, out p);
            if (hr == 0 && p != IntPtr.Zero) Marshal.Release(p);
            return hr;
        }
        catch (Exception e) { return -1; }
    }

    static void Main(string[] a)
    {
        Say("VideoProbe  " + DateTime.Now);
        Say("OS: " + Environment.OSVersion + "  64-bit process: " + Environment.Is64BitProcess);

        // ---- 1. Windows Media Player automation object (audio already uses this)
        try
        {
            Type wmp = Type.GetTypeFromProgID("WMPlayer.OCX");
            Say("[1] WMP automation (WMPlayer.OCX)      : " + (wmp == null ? "MISSING" : "PRESENT"));
        }
        catch (Exception e) { Say("[1] WMP automation error: " + e.Message); }

        // ---- 2. WMP ActiveX control (needed to draw video inside our window)
        try
        {
            Guid clsid = new Guid("6BF52A52-394A-11D3-87C9-0000486023C0");
            Guid iidUnk = new Guid("00000000-0000-0000-C000-000000000046");
            IntPtr o;
            int hr = CoCreateInstance(ref clsid, IntPtr.Zero, 4, ref iidUnk, out o);
            Say("[2] WMP ActiveX control               : " + (hr == 0 ? "CAN BE EMBEDDED" : "hr=0x" + hr.ToString("X8") + " (not registered)"));
            if (hr == 0) Marshal.Release(o);
        }
        catch (Exception e) { Say("[2] WMP ActiveX error: " + e.Message); }

        // ---- 3. DirectShow filter graph (classic video-into-child-window route)
        try
        {
            Guid clsid = new Guid("E430EBB8-524C-11CE-8F20-00402606680A");
            Guid iidUnk = new Guid("00000000-0000-0000-C000-000000000046");
            IntPtr o;
            int hr = CoCreateInstance(ref clsid, IntPtr.Zero, 4, ref iidUnk, out o);
            Say("[3] DirectShow FilterGraph            : " + (hr == 0 ? "AVAILABLE" : "hr=0x" + hr.ToString("X8") + " (not registered)"));
            if (hr == 0) Marshal.Release(o);
        }
        catch (Exception e) { Say("[3] DirectShow error: " + e.Message); }

        // ---- 4. MCI driver table
        try
        {
            StringBuilder sb = new StringBuilder(256);
            int hr = mciSendStringW("list devices", sb, 256, IntPtr.Zero);
            string outp = sb.ToString().Trim();
            Say("[4] MCI 'list devices'                : hr=0x" + hr.ToString("X8") +
                (hr == 0 ? " devices=" + outp.Split('\n').Length : " (no MCI driver table)"));
        }
        catch (Exception e) { Say("[4] MCI error: " + e.Message); }

        // ---- 5. Media Foundation + can we get at its COM interfaces?
        //
        // Control first: QI a COM object we KNOW this process can create (WMP
        // automation). If that QI also fails, the QI test below is meaningless.
        try
        {
            Type wt = Type.GetTypeFromProgID("WMPlayer.OCX");
            if (wt != null)
            {
                object wmpObj = Activator.CreateInstance(wt);
                IntPtr u = Marshal.GetIUnknownForObject(wmpObj);
                int qid = RawQI(u, "00020400-0000-0000-C000-000000000046");   // IDispatch
                int qunk = RawQI(u, "00000000-0000-0000-C000-000000000046");  // IUnknown
                int qbogus = RawQI(u, "2CD53492-E59D-4700-9B52-513FA57D957B"); // IMFAttributes
                Say("[0] QI control on WMP object       : IUnknown=0x" + qunk.ToString("X8") +
                    " IDispatch=0x" + qid.ToString("X8") +
                    " (IMFAttributes should fail: 0x" + qbogus.ToString("X8") + ")");
                Say("     -> QI plumbing is " + (qid == 0 ? "WORKING, so the MF result below is real" : "BROKEN - ignore [5]") );
                Marshal.Release(u);
                Marshal.ReleaseComObject(wmpObj);
            }
        }
        catch (Exception e) { Say("[0] QI control error: " + e.Message); }
        try
        {
            int st = MFStartup(0x00020000, 0);
            Say("[5a] MFStartup                        : hr=0x" + st.ToString("X8"));
            IntPtr at;
            int ca = MFCreateAttributes(out at, 16);
            int qi = ca == 0 ? RawQI(at, "2CD53492-E59D-4700-9B52-513FA57D957B") : ca;
            Say("[5b] MFCreateAttributes + QI IMFAttributes : create=0x" + ca.ToString("X8") +
                " QI=0x" + qi.ToString("X8") + (qi == 0 ? "  (MF usable)" : "  (MF interfaces NOT reachable)"));

            string vid = a.Length > 0 ? a[0] : Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "bgvideo.mp4");
            if (File.Exists(vid))
            {
                IntPtr r;
                int cr = MFCreateSourceReaderFromURL(vid, IntPtr.Zero, out r);
                int qr = cr == 0 ? RawQI(r, "70AE62A3-B83C-46A7-A809-9544BD5C6ABF") : cr;
                Say("[5c] source reader for " + Path.GetFileName(vid) + " : create=0x" + cr.ToString("X8") +
                    " QI IMFSourceReader=0x" + qr.ToString("X8"));
            }
            else Say("[5c] no test video found at: " + vid);
        }
        catch (Exception e) { Say("[5] Media Foundation error: " + e.GetType().Name + " " + e.Message); }

        string p = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "VideoProbe.log");
        File.WriteAllText(p, log.ToString());
        Say("");
        Say("Log written to: " + p);
        Say("Press Enter to close.");
        try { Console.ReadLine(); } catch { }
    }

    [DllImport("ole32.dll")]
    static extern int CoCreateInstance(ref Guid clsid, IntPtr outer, int ctx, ref Guid iid, out IntPtr obj);
}
