using System;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace Pisonet.Watchdog
{
    // Keeps the kiosk running. A separate process on purpose: an in-app check
    // dies with the app, so the thing watching has to be something else.
    //
    // Why this exists rather than a scheduled task: Windows Task Scheduler will
    // not repeat faster than once a minute, and a customer who ends the kiosk
    // should be back at the login screen in seconds, not a minute.
    internal static class Program
    {
        private const string AgentName = "Pisonet.Agent";
        private const int PollMs = 2000;

        private static string DataDir
        {
            get
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                    "GGAPZ");
                try { if (!Directory.Exists(dir)) Directory.CreateDirectory(dir); } catch { }
                return dir;
            }
        }

        private static string StopFile { get { return Path.Combine(DataDir, "stop.until"); } }

        private static void Main()
        {
            // One watchdog only. If a second copy starts, it leaves quietly.
            bool mine;
            using (Mutex gate = new Mutex(true, "Global\\GGAPZ_Watchdog", out mine))
            {
                if (!mine) return;
                try { Loop(); }
                finally { try { gate.ReleaseMutex(); } catch { } }
            }
        }

        private static void Loop()
        {
            string agent = Path.Combine(
                Path.GetDirectoryName(typeof(Program).Assembly.Location), "Pisonet.Agent.exe");

            while (true)
            {
                try
                {
                    // The owner pressed Ctrl+Shift+Q or stopped it from the panel:
                    // stay out of the way until that pause runs out.
                    if (!Paused() && !Running(AgentName) && File.Exists(agent))
                    {
                        ProcessStartInfo psi = new ProcessStartInfo(agent);
                        psi.WorkingDirectory = Path.GetDirectoryName(agent);
                        psi.UseShellExecute = false;
                        try { Process.Start(psi); } catch { }
                    }
                }
                catch { }

                Thread.Sleep(PollMs);
            }
        }

        // A pause file holds the time it expires, so a stale file cannot keep the
        // kiosk down forever. The single value 0 means "the owner closed it on
        // purpose, leave it closed until they start it themselves" - that is what
        // Ctrl+Shift+Q writes, and nothing expires it.
        private static bool Paused()
        {
            try
            {
                if (!File.Exists(StopFile)) return false;
                string t = File.ReadAllText(StopFile).Trim();
                long until;
                if (!long.TryParse(t, out until)) return false;
                if (until == 0) return true;
                long now = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalSeconds;
                if (now >= until)
                {
                    try { File.Delete(StopFile); } catch { }
                    return false;
                }
                return true;
            }
            catch { return false; }
        }

        private static bool Running(string name)
        {
            try { return Process.GetProcessesByName(name).Length > 0; }
            catch { return true; }   // if in doubt, do not start a second copy
        }
    }
}
