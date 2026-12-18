using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using Microsoft.Win32;

namespace Pisonet.Agent
{
    // Client lockdown that lives in Windows policies rather than in this
    // program. On the shop PCs the policy registry trees are read-only for the
    // customer account, so every write here needs one elevated run; the reads
    // work either way, which is what lets the admin panel show the truth instead
    // of remembering what it last tried to do.
    public static class ClientLock
    {
        private const string ExplorerPolicy =
            @"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer";
        private const string SystemPolicy =
            @"Software\Microsoft\Windows\CurrentVersion\Policies\System";
        private const string BravePolicy = @"Software\Policies\BraveSoftware\Brave";
        private const string ChromePolicy = @"Software\Policies\Google\Chrome";

        // Chromium's DownloadRestrictions: 0 = anything, 1 = block dangerous,
        // 2 = also block unwanted, 3 = block every download.
        private const int BlockAllDownloads = 3;

        // ------------------------------------------------------------------ state

        public static bool RightClickBlocked()
        {
            return DWord(Registry.CurrentUser, ExplorerPolicy, "NoViewContextMenu") == 1;
        }

        // The single most effective way to stop a customer ending the kiosk:
        // without Task Manager they have no list of processes to end at all.
        public static bool TaskManagerDisabled()
        {
            return DWord(Registry.CurrentUser, SystemPolicy, "DisableTaskMgr") == 1;
        }

        public static bool DownloadsBlocked()
        {
            return DWord(Registry.LocalMachine, BravePolicy, "DownloadRestrictions") == BlockAllDownloads
                || DWord(Registry.CurrentUser, BravePolicy, "DownloadRestrictions") == BlockAllDownloads;
        }

        private static int DWord(RegistryKey root, string path, string name)
        {
            try
            {
                using (RegistryKey k = root.OpenSubKey(path))
                {
                    if (k == null) return -1;
                    object v = k.GetValue(name);
                    return v == null ? -1 : Convert.ToInt32(v);
                }
            }
            catch { return -1; }
        }

        // ------------------------------------------------------------------ apply

        // Writes the desired state to a script and asks Windows to run it with
        // administrator rights (one UAC prompt). Returns "" when the prompt was
        // shown, or the reason it could not be.
        public static string ApplyElevated(bool rightClick, bool taskManager, bool downloads)
        {
            string script = BuildScript(rightClick, taskManager, downloads);
            try
            {
                string path = Path.Combine(Path.GetTempPath(), "ggapz_client_lockdown.ps1");
                File.WriteAllText(path, script, Encoding.UTF8);

                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = "powershell.exe";
                psi.Arguments = "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"" + path + "\"";
                psi.Verb = "runas";                 // this is what raises the UAC prompt
                psi.UseShellExecute = true;
                Process.Start(psi);
                return "";
            }
            catch (Exception ex)
            {
                // The operator pressing "No" on UAC arrives here too, and that is
                // not a fault worth a stack trace about.
                string m = ex.Message;
                if (m.IndexOf("canceled", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    m.IndexOf("cancelled", StringComparison.OrdinalIgnoreCase) >= 0)
                    return "Administrator prompt was cancelled - nothing was changed.";
                return "Could not start the elevated setup: " + m;
            }
        }

        // The script writes a stamp file when it finishes, so the panel can tell
        // "the operator said no" apart from "it ran but the policy is odd".
        public static string StampPath
        {
            get { return Path.Combine(Path.GetTempPath(), "ggapz_client_lockdown.done"); }
        }

        public static void ClearStamp()
        {
            try { if (File.Exists(StampPath)) File.Delete(StampPath); } catch { }
        }

        public static bool StampIsNewerThan(DateTime since)
        {
            try { return File.Exists(StampPath) && File.GetLastWriteTime(StampPath) > since; }
            catch { return false; }
        }

        private static string BuildScript(bool rightClick, bool taskManager, bool downloads)
        {
            StringBuilder s = new StringBuilder();
            s.AppendLine("$ErrorActionPreference = 'SilentlyContinue'");
            s.AppendLine("function Ensure($p) { if (-not (Test-Path $p)) { New-Item -Path $p -Force | Out-Null } }");
            s.AppendLine("$changed = 0");
            s.AppendLine("");

            s.AppendLine("# ---- right-click menus: hides desktop, taskbar and Explorer menus ----");
            s.AppendLine("$rcPath = 'HKCU:\\Software\\Microsoft\\Windows\\CurrentVersion\\Policies\\Explorer'");
            s.AppendLine("Ensure $rcPath");
            s.AppendLine("$rcBefore = (Get-ItemProperty -Path $rcPath -Name NoViewContextMenu -EA SilentlyContinue).NoViewContextMenu");
            s.AppendLine("Set-ItemProperty -Path $rcPath -Name NoViewContextMenu -Type DWord -Value " + (rightClick ? 1 : 0));
            s.AppendLine("$rcAfter = (Get-ItemProperty -Path $rcPath -Name NoViewContextMenu -EA SilentlyContinue).NoViewContextMenu");
            s.AppendLine("if ($rcBefore -ne $rcAfter) { $changed = 1 }");
            s.AppendLine("");

            s.AppendLine("# ---- Task Manager: with it off there is no process list to end the kiosk from ----");
            s.AppendLine("$tmPath = 'HKCU:\\Software\\Microsoft\\Windows\\CurrentVersion\\Policies\\System'");
            s.AppendLine("Ensure $tmPath");
            s.AppendLine("Set-ItemProperty -Path $tmPath -Name DisableTaskMgr -Type DWord -Value " + (taskManager ? 1 : 0));
            s.AppendLine("");

            s.AppendLine("# ---- Brave and Chrome downloads: 3 blocks every download, to any drive ----");
            s.AppendLine("foreach ($root in @('HKLM:\\SOFTWARE\\Policies', 'HKCU:\\Software\\Policies')) {");
            s.AppendLine("  foreach ($app in @('BraveSoftware\\Brave', 'Google\\Chrome')) {");
            s.AppendLine("    $p = Join-Path $root $app");
            s.AppendLine("    Ensure $p");
            if (downloads)
                s.AppendLine("    Set-ItemProperty -Path $p -Name DownloadRestrictions -Type DWord -Value " + BlockAllDownloads);
            else
                s.AppendLine("    Remove-ItemProperty -Path $p -Name DownloadRestrictions");
            s.AppendLine("  }");
            s.AppendLine("}");
            s.AppendLine("");

            s.AppendLine("# the shell must reload for the right-click policy to bite - and only");
            s.AppendLine("# when it actually moved, so pressing the button twice does not blink");
            s.AppendLine("# the desktop for no reason");
            s.AppendLine("if ($changed -eq 1) { Stop-Process -Name explorer -Force }");
            s.AppendLine("");
            s.AppendLine("Set-Content -Path '" + StampPath.Replace("'", "''") + "' -Value ('done ' + (Get-Date).ToString('s'))");
            return s.ToString();
        }
    }
}
