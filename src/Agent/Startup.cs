using System;
using System.Diagnostics;
using System.IO;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Pisonet.Agent
{
    // How the kiosk comes back after a restart. All of this is per-user and
    // needs no administrator rights.
    //
    // "As SYSTEM" is deliberately NOT offered: a SYSTEM task runs in session 0,
    // which is isolated from the desktop, so the kiosk window would never appear
    // on the customer's screen. The way to stop customers ending it is a
    // watchdog that puts it back, plus switching Task Manager off for them.
    public static class Startup
    {
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string ValueName = "PisonetAgent";

        public const int ModeOff = 0;
        public const int ModeUser = 1;
        public const int ModeWatchdog = 2;

        private const string WatchTaskName = "PisonetAgentWatchdog";

        // The watchdog script's folder must not contain a space: schtasks stores
        // the task action as one unquoted token, so a path like
        // "C:\Users\GGAPZ PC3\..." fails at run time with 0x80070002.
        private static string DataDir
        {
            get
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                    "GGAPZ");
                try { if (!Directory.Exists(dir)) Directory.CreateDirectory(dir); } catch { }
                if (Directory.Exists(dir)) return dir;

                // Fallback: C:\Users\Public\Documents - always writable, still
                // no spaces in the path.
                string alt = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.CommonDocuments), "GGAPZ");
                try { if (!Directory.Exists(alt)) Directory.CreateDirectory(alt); } catch { }
                return alt;
            }
        }

        private static string BatPath { get { return Path.Combine(DataDir, "watchdog.bat"); } }
        private static string TaskXmlPath { get { return Path.Combine(DataDir, "watchdog-task.xml"); } }
        private static string FlagPath { get { return Path.Combine(DataDir, "watchdog.flag"); } }

        // The task definition is written as XML and imported, because that is the
        // only way to hand Task Scheduler an executable path that contains a space.
        private static void WriteTaskXml(string watch)
        {
            string p = watch.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
            string xml =
                "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" +
                "<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\r\n" +
                "  <RegistrationInfo><Description>GGAPZ kiosk watchdog safety net</Description></RegistrationInfo>\r\n" +
                "  <Triggers>\r\n" +
                "    <CalendarTrigger>\r\n" +
                "      <StartBoundary>2000-01-01T00:00:00</StartBoundary>\r\n" +
                "      <Enabled>true</Enabled>\r\n" +
                "      <Repetition><Interval>PT1M</Interval><StopAtDurationEnd>false</StopAtDurationEnd></Repetition>\r\n" +
                "      <ScheduleByDay><DaysInterval>1</DaysInterval></ScheduleByDay>\r\n" +
                "    </CalendarTrigger>\r\n" +
                "  </Triggers>\r\n" +
                "  <Principals>\r\n" +
                "    <Principal id=\"Author\">\r\n" +
                "      <LogonType>InteractiveToken</LogonType>\r\n" +
                "      <RunLevel>LeastPrivilege</RunLevel>\r\n" +
                "    </Principal>\r\n" +
                "  </Principals>\r\n" +
                "  <Settings>\r\n" +
                "    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>\r\n" +
                "    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>\r\n" +
                "    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>\r\n" +
                "    <AllowHardTerminate>true</AllowHardTerminate>\r\n" +
                "    <StartWhenAvailable>false</StartWhenAvailable>\r\n" +
                "    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>\r\n" +
                "    <IdleSettings><StopOnIdleEnd>false</StopOnIdleEnd><RestartOnIdle>false</RestartOnIdle></IdleSettings>\r\n" +
                "    <AllowStartOnDemand>true</AllowStartOnDemand>\r\n" +
                "    <Enabled>true</Enabled>\r\n" +
                "    <Hidden>true</Hidden>\r\n" +
                "    <RunOnlyIfIdle>false</RunOnlyIfIdle>\r\n" +
                "    <WakeToRun>false</WakeToRun>\r\n" +
                "    <ExecutionTimeLimit>PT1H</ExecutionTimeLimit>\r\n" +
                "    <Priority>7</Priority>\r\n" +
                "  </Settings>\r\n" +
                "  <Actions Context=\"Author\">\r\n" +
                "    <Exec><Command>" + p + "</Command></Exec>\r\n" +
                "  </Actions>\r\n" +
                "</Task>\r\n";
            File.WriteAllText(TaskXmlPath, xml, System.Text.Encoding.Unicode);
        }

        public static bool IsRunningAsSystem()
        {
            try { return System.Security.Principal.WindowsIdentity.GetCurrent().IsSystem; }
            catch { return false; }
        }

        public static string ExePath()
        {
            try { return Application.ExecutablePath; }
            catch { return ""; }
        }

        // ------------------------------------------------------------------ run key

        public static bool IsEnabled()
        {
            string want = Clean(ExePath());
            if (want == "") return false;
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey))
                {
                    if (k == null) return false;
                    object v = k.GetValue(ValueName);
                    if (v == null) return false;
                    return string.Equals(Clean(v.ToString()), want, StringComparison.OrdinalIgnoreCase);
                }
            }
            catch { return false; }
        }

        public static string SetEnabled(bool on)
        {
            if (on)
            {
                string exe = ExePath();
                if (exe == "") return "Cannot work out the agent's own folder.";
                try
                {
                    using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey))
                    {
                        // Quoted: the shop folder is "C:\PISONET TIMER" and an
                        // unquoted path with a space will not launch.
                        k.SetValue(ValueName, "\"" + exe + "\"", RegistryValueKind.String);
                    }
                    Approve(true);
                    return "";
                }
                catch (Exception ex) { return "Cannot write the startup entry: " + ex.Message; }
            }

            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey, true))
                {
                    if (k != null && k.GetValue(ValueName) != null) k.DeleteValue(ValueName, false);
                }
                Approve(false);
                return "";
            }
            catch (Exception ex) { return "Cannot remove the startup entry: " + ex.Message; }
        }

        // Windows only launches Run entries the shell has approved. An entry
        // missing from this list is skipped at logon, which is exactly what
        // happened before this was written: Steam and Riot started from the same
        // key while the kiosk did not.
        private static void Approve(bool on)
        {
            const string ApprovedKey =
                @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
            byte[] enabled = new byte[] { 0x02, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 };
            try
            {
                if (on)
                {
                    using (RegistryKey k = Registry.CurrentUser.CreateSubKey(ApprovedKey))
                        k.SetValue(ValueName, enabled, RegistryValueKind.Binary);
                }
                else
                {
                    using (RegistryKey k = Registry.CurrentUser.OpenSubKey(ApprovedKey, true))
                        if (k != null && k.GetValue(ValueName) != null) k.DeleteValue(ValueName, false);
                }
            }
            catch { }
        }

        // ------------------------------------------------------------------ watchdog

        private const string WatchValueName = "PisonetWatchdog";

        private static string WatchExe
        {
            get
            {
                string dir = Path.GetDirectoryName(ExePath());
                return string.IsNullOrEmpty(dir) ? "" : Path.Combine(dir, "Pisonet.Watchdog.exe");
            }
        }

        public static bool WatchdogInstalled()
        {
            try { return File.Exists(FlagPath) && File.Exists(WatchExe); }
            catch { return false; }
        }

        // Installs the 2-second watcher plus a once-a-minute task as a backup.
        // The task is the slow safety net: Windows will not repeat a scheduled
        // task faster than once a minute, which is why the real watch is a
        // separate process.
        public static string InstallWatchdog()
        {
            try
            {
                string exe = ExePath();
                string watch = WatchExe;
                if (exe == "") return "Cannot work out the agent's own folder.";
                if (!File.Exists(watch)) return "Pisonet.Watchdog.exe is missing from " +
                                                  "the kiosk folder - rebuild first.";

                WriteTaskXml(watch);

                // Both start at logon. The backup task restores the watchdog, and
                // the watchdog restores the kiosk within two seconds.
                SetRunValue(WatchValueName, watch, true);

                // The task points at the watchdog itself, not at a .bat.
                // Two reasons: Task Scheduler launches a .bat through cmd.exe,
                // which paints a console window for a split second - that was the
                // flash every minute. And "schtasks /tr" splits its argument on
                // spaces, so pointing it at "C:\PISONET TIMER\..." stores
                // Execute=C:\PISONET with the rest as arguments and the task then
                // fails with 0x80070002. Importing XML keeps the path intact, and
                // Pisonet.Watchdog.exe is a windowless program, so nothing appears.
                string err = RunSchtasks("/create /tn " + WatchTaskName +
                                         " /xml \"" + TaskXmlPath + "\" /f");
                if (err == "" || err.IndexOf("already exists", StringComparison.OrdinalIgnoreCase) >= 0)
                    err = "";
                if (err != "") return err;

                try { if (File.Exists(BatPath)) File.Delete(BatPath); } catch { }

                File.WriteAllText(FlagPath, "watchdog installed");
                ClearPause();
                StartWatchdog();
                return "";
            }
            catch (Exception ex) { return "Cannot install the watchdog: " + ex.Message; }
        }

        public static string RemoveWatchdog()
        {
            try
            {
                RunSchtasks("/delete /tn " + WatchTaskName + " /f");
                KillWatchdog();
                SetRunValue(WatchValueName, null, false);
                try { if (File.Exists(FlagPath)) File.Delete(FlagPath); } catch { }
                try { if (File.Exists(BatPath)) File.Delete(BatPath); } catch { }
                try { if (File.Exists(TaskXmlPath)) File.Delete(TaskXmlPath); } catch { }
                ClearPause();
                return "";
            }
            catch (Exception ex) { return "Cannot remove the watchdog: " + ex.Message; }
        }

        public static void StartWatchdog()
        {
            try
            {
                if (Process.GetProcessesByName("Pisonet.Watchdog").Length > 0) return;
                string watch = WatchExe;
                if (!File.Exists(watch)) return;
                ProcessStartInfo psi = new ProcessStartInfo(watch);
                psi.WorkingDirectory = Path.GetDirectoryName(watch);
                psi.UseShellExecute = false;
                Process.Start(psi);
            }
            catch { }
        }

        private static void KillWatchdog()
        {
            try
            {
                foreach (Process p in Process.GetProcessesByName("Pisonet.Watchdog"))
                {
                    try { p.Kill(); } catch { }
                    try { p.WaitForExit(3000); } catch { }
                }
            }
            catch { }
        }

        // The owner has to be able to stop the kiosk on purpose. Ctrl+Shift+Q
        // writes this file so the watcher stops putting the kiosk back.
        // Pause(0) means "until I start it myself": the file simply says 0 and
        // nothing expires it, so the kiosk stays down through everything except
        // the owner launching it (which clears the file) or a reboot (the logon
        // entry starts it and clears the file).
        private static string PauseFile { get { return Path.Combine(DataDir, "stop.until"); } }

        public static void Pause(int minutes)
        {
            try
            {
                if (minutes <= 0) { File.WriteAllText(PauseFile, "0"); return; }
                long until = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1)).TotalSeconds
                             + minutes * 60L;
                File.WriteAllText(PauseFile, until.ToString());
            }
            catch { }
        }

        public static void ClearPause()
        {
            try { if (File.Exists(PauseFile)) File.Delete(PauseFile); } catch { }
        }

        private static void SetRunValue(string name, string exe, bool on)
        {
            const string ApprovedKey =
                @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
            byte[] enabled = new byte[] { 0x02, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 };
            try
            {
                if (on)
                {
                    using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey))
                        k.SetValue(name, "\"" + exe + "\"", RegistryValueKind.String);
                    using (RegistryKey k = Registry.CurrentUser.CreateSubKey(ApprovedKey))
                        k.SetValue(name, enabled, RegistryValueKind.Binary);
                }
                else
                {
                    using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey, true))
                        if (k != null && k.GetValue(name) != null) k.DeleteValue(name, false);
                    using (RegistryKey k = Registry.CurrentUser.OpenSubKey(ApprovedKey, true))
                        if (k != null && k.GetValue(name) != null) k.DeleteValue(name, false);
                }
            }
            catch { }
        }

        private static string RunSchtasks(string args)
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo("schtasks", args);
                psi.CreateNoWindow = true;
                psi.UseShellExecute = false;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                using (Process p = Process.Start(psi))
                {
                    string outp = p.StandardOutput.ReadToEnd();
                    string errp = p.StandardError.ReadToEnd();
                    p.WaitForExit(15000);
                    if (p.ExitCode == 0) return "";
                    string msg = (outp + " " + errp).Trim();
                    if (msg.Length > 160) msg = msg.Substring(0, 160);
                    return "Windows refused the scheduled task: " + msg;
                }
            }
            catch (Exception ex) { return "Could not run schtasks: " + ex.Message; }
        }

        // ------------------------------------------------------------------ mode

        public static int Mode()
        {
            if (WatchdogInstalled()) return ModeWatchdog;
            if (IsEnabled()) return ModeUser;
            return ModeOff;
        }

        public static string Describe(int mode)
        {
            if (mode == ModeWatchdog) return "starts with Windows and is restarted if closed";
            if (mode == ModeUser) return "starts with Windows";
            return "does not start automatically";
        }

        // Applies a mode that needs no rights. ModeWatchdog also keeps the plain
        // Run entry, so a reboot after a broken task still brings the kiosk up.
        public static string Apply(int mode)
        {
            if (mode == ModeOff)
            {
                RemoveWatchdog();
                return SetEnabled(false);
            }

            string err = SetEnabled(true);
            if (err != "") return err;

            if (mode == ModeWatchdog) return InstallWatchdog();
            return RemoveWatchdog();
        }

        private static string Clean(string s)
        {
            if (s == null) return "";
            s = s.Trim();
            if (s.Length >= 2 && s[0] == '"' && s[s.Length - 1] == '"')
                s = s.Substring(1, s.Length - 2);
            return s.Trim();
        }
    }

}
