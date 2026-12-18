using System;
using System.Diagnostics;
using System.IO;

namespace Pisonet.Agent
{
    // A breadcrumb trail. A kiosk that vanishes on its own is almost impossible
    // to explain afterwards, because nothing else records why it went. Only
    // notable events are written (start, close, idle shutdown, hotkey, unhandled
    // error), never the 1-second ticks, and the file rolls over at 256 KB so it
    // can never grow without limit on a shop PC.
    internal static class Diag
    {
        private static readonly object Gate = new object();

        private static string Dir
        {
            get
            {
                string d = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                    "GGAPZ");
                try { if (!Directory.Exists(d)) Directory.CreateDirectory(d); } catch { }
                return d;
            }
        }

        public static string FilePath { get { return Path.Combine(Dir, "agent.log"); } }

        public static void Log(string what)
        {
            try
            {
                lock (Gate)
                {
                    string path = FilePath;
                    FileInfo fi = new FileInfo(path);
                    if (fi.Exists && fi.Length > 256 * 1024)
                    {
                        string old = path + ".1";
                        try { if (File.Exists(old)) File.Delete(old); } catch { }
                        try { File.Move(path, old); } catch { }
                    }

                    int pid = 0;
                    try { using (Process p = Process.GetCurrentProcess()) pid = p.Id; } catch { }

                    File.AppendAllText(path,
                        DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  [" + pid + "]  " +
                        what + Environment.NewLine);
                }
            }
            catch { }
        }
    }
}
