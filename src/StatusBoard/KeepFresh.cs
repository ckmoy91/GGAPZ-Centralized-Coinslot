using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Pisonet.StatusBoard
{
    // The board stays on a TV for days at a time, so it is restarted once a day from a
    // clean process. Windows' own task tool creates the job, which runs this same
    // program with "keepfresh" every day at 04:07. No scripting host is involved and
    // nothing here needs an administrator.
    //
    // It only ever restarts THIS board - never the Pisonet server, and never a PC
    // somebody is playing on. It also declines to restart while the shop is in use:
    // if a PC has time left, or somebody is signed in at a kiosk or at the counter, it
    // leaves everything alone and writes why to statusboard-schedule.log.
    internal static class KeepFresh
    {
        internal const string TaskName = "Pisonet Status Board";
        internal const string Arg = "keepfresh";
        private const string KeyPath = @"Software\Pisonet\StatusBoard";
        private const string Value = "FreshSince";

        // 04:07, after the nightly window and before the shop opens.
        private const int RestartHour = 4;
        private const int RestartMinute = 7;

        // ---- what the scheduled task actually runs -------------------------
        internal static void Daily(string server)
        {
            Say("daily check");

            // Repair the task if something removed it (a Windows upgrade, a new
            // Windows account), so tomorrow still works.
            if (!TaskExists()) Create();

            int busy = BusySessions(server);
            if (busy < 0)
            {
                // No answer from the server: leave the board exactly as it is. An
                // unknown shop is treated as a busy shop.
                Say("skipped: the server did not answer");
                return;
            }
            if (busy > 0)
            {
                Say("skipped: " + busy + " session" + (busy == 1 ? "" : "s") + " in use");
                return;
            }

            Restart();
        }

        // How many things are in use right now: sessions with time left, kiosks with
        // somebody signed in, and the counter board itself. -1 means "cannot tell".
        private static int BusySessions(string server)
        {
            try
            {
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(
                    server.TrimEnd('/') + "/api/status/pcs");
                req.Method = "GET";
                req.Timeout = 6000;
                req.ReadWriteTimeout = 6000;
                string text;
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                using (StreamReader r = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                    text = r.ReadToEnd();

                JavaScriptSerializer ser = new JavaScriptSerializer();
                ser.MaxJsonLength = int.MaxValue;
                Dictionary<string, object> d = ser.Deserialize<Dictionary<string, object>>(text);
                if (d == null) return -1;

                int busy = 0;

                // Somebody logged in at the counter board.
                object counter;
                if (d.TryGetValue("counter", out counter) && counter != null) busy++;

                object pcs;
                if (d.TryGetValue("pcs", out pcs) && pcs != null)
                {
                    System.Collections.IEnumerable list = pcs as System.Collections.IEnumerable;
                    if (list != null)
                    {
                        foreach (object o in list)
                        {
                            Dictionary<string, object> p = o as Dictionary<string, object>;
                            if (p == null) continue;
                            if (Num(p, "secondsLeft") > 0) { busy++; continue; }
                            if (Num(p, "loginId") > 0) busy++;
                        }
                    }
                }
                return busy;
            }
            catch (Exception ex) { Say("server check failed: " + ex.Message); return -1; }
        }

        private static int Num(Dictionary<string, object> d, string key)
        {
            object v;
            if (d == null || !d.TryGetValue(key, out v) || v == null) return 0;
            try { return Convert.ToInt32(v); } catch { return 0; }
        }

        // Start the new board, make sure it is really there, and only then stop the
        // old one - so the TV is never left with nothing on it.
        private static void Restart()
        {
            try
            {
                int me = System.Diagnostics.Process.GetCurrentProcess().SessionId;
                List<System.Diagnostics.Process> old = new List<System.Diagnostics.Process>();
                foreach (System.Diagnostics.Process p in System.Diagnostics.Process.GetProcessesByName("Pisonet.StatusBoard"))
                {
                    try
                    {
                        if (p.Id == System.Diagnostics.Process.GetCurrentProcess().Id) continue;
                        // Only the board in this same Windows session: the one on the
                        // TV. A task running as the system account lives in another
                        // session and must not touch it.
                        if (p.SessionId != me) continue;
                        old.Add(p);
                    }
                    catch { }
                }
                if (old.Count == 0) { Say("skipped: no board running in this session"); return; }

                List<int> oldIds = new List<int>();
                foreach (System.Diagnostics.Process p in old) oldIds.Add(p.Id);

                System.Diagnostics.ProcessStartInfo psi = new System.Diagnostics.ProcessStartInfo(
                    Application.ExecutablePath);
                psi.WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory;
                psi.UseShellExecute = false;
                System.Diagnostics.Process.Start(psi);

                int fresh = 0;
                for (int i = 0; i < 16; i++)
                {
                    System.Threading.Thread.Sleep(500);
                    foreach (System.Diagnostics.Process p in System.Diagnostics.Process.GetProcessesByName("Pisonet.StatusBoard"))
                    {
                        if (oldIds.Contains(p.Id)) continue;
                        try { if (p.SessionId != me) continue; } catch { continue; }
                        fresh = p.Id;
                        break;
                    }
                    if (fresh > 0) break;
                }

                if (fresh == 0)
                {
                    Say("skipped: the new board did not start, the old one was left running");
                    return;
                }

                foreach (System.Diagnostics.Process p in old)
                {
                    try { p.Kill(); } catch { }
                }
                Say("restarted the board (old " + string.Join(",", oldIds.ConvertAll(x => x.ToString()).ToArray()) +
                    " -> new " + fresh + ")");
            }
            catch (Exception ex) { Say("restart failed: " + ex.Message); }
        }

        // ---- registering the task -----------------------------------------
        internal static bool TaskExists()
        {
            try
            {
                System.Diagnostics.ProcessStartInfo psi = new System.Diagnostics.ProcessStartInfo(
                    "schtasks.exe", "/Query /TN \"" + TaskName + "\"");
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                using (System.Diagnostics.Process p = System.Diagnostics.Process.Start(psi))
                {
                    if (p == null) return false;
                    p.StandardOutput.ReadToEnd();
                    string err = p.StandardError.ReadToEnd();
                    if (!p.WaitForExit(15000)) { try { p.Kill(); } catch { } return false; }
                    if (p.ExitCode != 0 && err.Length > 0) Say("query: " + err.Trim());
                    return p.ExitCode == 0;
                }
            }
            catch { return false; }
        }

        // Created or replaced through schtasks, which needs no scripting host and no
        // administrator for a task in the user's own account.
        internal static bool Create()
        {
            string exe = Application.ExecutablePath;
            string xml = "<?xml version=\"1.0\" encoding=\"UTF-16\"?>" + Environment.NewLine +
                "<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">" +
                "<RegistrationInfo><Description>Pisonet status board - daily restart</Description></RegistrationInfo>" +
                "<Triggers><CalendarTrigger><StartBoundary>2000-01-01T" +
                RestartHour.ToString("00") + ":" + RestartMinute.ToString("00") + ":00</StartBoundary>" +
                "<Enabled>true</Enabled><ScheduleByDay><DaysInterval>1</DaysInterval></ScheduleByDay>" +
                "</CalendarTrigger></Triggers>" +
                "<Principals><Principal id=\"Author\"><RunLevel>LeastPrivilege</RunLevel></Principal></Principals>" +
                "<Settings><MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>" +
                "<DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>" +
                "<StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>" +
                "<StartWhenAvailable>true</StartWhenAvailable>" +
                "<ExecutionTimeLimit>PT10M</ExecutionTimeLimit>" +
                "<Hidden>true</Hidden><Enabled>true</Enabled></Settings>" +
                "<Actions Context=\"Author\"><Exec><Command>" + Esc(exe) + "</Command>" +
                "<Arguments>" + Arg + "</Arguments></Exec></Actions></Task>";

            string dir = Path.Combine(Path.GetTempPath(), "pisonet-statusboard-task");
            Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, Guid.NewGuid().ToString("N") + ".xml");
            // schtasks reads the definition as UTF-16, which is what the declaration says.
            File.WriteAllText(file, xml, Encoding.Unicode);
            try
            {
                System.Diagnostics.ProcessStartInfo psi = new System.Diagnostics.ProcessStartInfo(
                    "schtasks.exe", "/Create /F /TN \"" + TaskName + "\" /XML \"" + file + "\"");
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                using (System.Diagnostics.Process p = System.Diagnostics.Process.Start(psi))
                {
                    if (p == null) return false;
                    p.StandardOutput.ReadToEnd();
                    string err = p.StandardError.ReadToEnd();
                    if (!p.WaitForExit(20000)) { try { p.Kill(); } catch { } return false; }
                    if (p.ExitCode != 0)
                    {
                        Say("could not create the task: " + err.Trim());
                        return false;
                    }
                    return true;
                }
            }
            finally { try { File.Delete(file); } catch { } }
        }

        private static string Esc(string s)
        {
            return (s ?? "").Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;")
                            .Replace("\"", "&quot;");
        }

        // Runs when the board starts, and again after the daily check. Repairs a
        // missing task, and does nothing at all when the task is already there.
        internal static void Schedule()
        {
            try
            {
                if (TaskExists())
                {
                    using (RegistryKey k = Registry.CurrentUser.CreateSubKey(KeyPath))
                        if (k != null && k.GetValue(Value) == null) k.SetValue(Value, "1");
                    return;
                }

                Say("registering the daily restart");
                if (Create()) Say("task registered");
            }
            catch (Exception ex) { Say("schedule failed: " + ex.Message); }
        }

        internal static void Say(string text)
        {
            try
            {
                string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "statusboard-schedule.log");
                // Keep it small: this file is only ever read when something is wrong.
                if (File.Exists(path) && new FileInfo(path).Length > 64 * 1024) File.Delete(path);
                File.AppendAllText(path, DateTime.Now.ToString("s") + "  " + text + Environment.NewLine);
            }
            catch { }
        }
    }
}
