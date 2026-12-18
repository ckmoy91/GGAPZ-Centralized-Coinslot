using System;
using System.Windows.Forms;

namespace Pisonet.Agent
{
    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            // Leave a trail: if the kiosk disappears on its own, this says why.
            Diag.Log("=== agent starting (pid of this run), args: " +
                     (args == null || args.Length == 0 ? "(none)" : string.Join(" ", args)));
            AppDomain.CurrentDomain.UnhandledException +=
                delegate(object s, UnhandledExceptionEventArgs e)
                {
                    Diag.Log("UNHANDLED EXCEPTION: " + e.ExceptionObject);
                };
            AppDomain.CurrentDomain.ProcessExit +=
                delegate
                {
                    // Reaching here means the process is ending by itself. If a
                    // disappearance is NOT preceded by this line, the process was
                    // terminated from outside instead.
                    Diag.Log("process is exiting normally, exit code " + Environment.ExitCode);
                };
            Application.ThreadException +=
                delegate(object s, System.Threading.ThreadExceptionEventArgs e)
                {
                    Diag.Log("UI THREAD EXCEPTION: " + e.Exception);
                };

            // Setup without the panel: lets the same command be run on every
            // shop PC from a script. Exits immediately, no window.
            if (args != null && args.Length > 0 && args[0].StartsWith("/startup:", StringComparison.OrdinalIgnoreCase))
            {
                string mode = args[0].Substring("/startup:".Length).Trim().ToLowerInvariant();
                int m = Startup.ModeOff;
                if (mode == "watchdog") m = Startup.ModeWatchdog;
                else if (mode == "user") m = Startup.ModeUser;
                else if (mode != "off")
                {
                    Environment.ExitCode = 2;   // unknown value
                    return;
                }
                string err = Startup.Apply(m);
                Environment.ExitCode = err == "" ? 0 : 1;
                return;
            }

            AgentConfig cfg = AgentConfig.Load();

            // No token to enter any more: the server knows this PC by its MAC
            // address. Only a machine without a usable network card needs the
            // settings window before the kiosk can talk to the shop.
            if (Machine.Mac() == "")
            {
                using (AdminForm setup = new AdminForm(cfg, true))
                {
                    setup.ShowDialog();
                }
                cfg = AgentConfig.Load();
                if (Machine.Mac() == "") return;
            }

            Application.Run(new KioskForm(cfg));

            // A kiosk that has closed should be gone. If a COM teardown ever
            // leaves a thread behind, this guarantees the process really ends, so
            // the watcher starts a fresh kiosk instead of believing this one is
            // still up and leaving the shop with no kiosk at all.
            Environment.Exit(0);
        }
    }
}
