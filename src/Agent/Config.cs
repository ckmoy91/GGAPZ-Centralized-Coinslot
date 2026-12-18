using System;
using Microsoft.Win32;

namespace Pisonet.Agent
{
    public class AgentConfig
    {
        private const string KeyPath = @"Software\Pisonet\Agent";

        public string ServerUrl { get; set; }
        public string PcToken { get; set; }
        public string PcName { get; set; }
        public string TimerUrl { get; set; }
        public string TimerToken { get; set; }
        public bool FullScreen { get; set; }
        // Ignoring right-clicks inside the kiosk's own windows. This part needs
        // no rights at all, so it applies the moment the panel saves; blocking
        // the desktop and Explorer menus is the separate system policy.
        public bool BlockRightClick { get; set; }

        public AgentConfig()
        {
            ServerUrl = "http://192.168.1.10:8080";
            PcToken = "";
            PcName = "PC-01";
            TimerUrl = "http://127.0.0.1:9000/addtime";
            TimerToken = "timer-secret";
            FullScreen = true;
            BlockRightClick = true;
        }

        public static AgentConfig Load()
        {
            AgentConfig c = new AgentConfig();
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(KeyPath))
                {
                    if (k != null)
                    {
                        c.ServerUrl = Str(k, "ServerUrl", c.ServerUrl);
                        c.PcToken = Str(k, "PcToken", c.PcToken);
                        c.PcName = Str(k, "PcName", c.PcName);
                        c.TimerUrl = Str(k, "TimerUrl", c.TimerUrl);
                        c.TimerToken = Str(k, "TimerToken", c.TimerToken);
                        object full = k.GetValue("FullScreen");
                        if (full != null) c.FullScreen = Convert.ToInt32(full) != 0;
                        object rmb = k.GetValue("BlockRightClick");
                        if (rmb != null) c.BlockRightClick = Convert.ToInt32(rmb) != 0;
                    }
                }
                // A fresh install writes the address machine-wide; pick it up
                // when this user has never opened the admin panel.
                if (string.IsNullOrEmpty(c.ServerUrl))
                {
                    using (RegistryKey m = Registry.LocalMachine.OpenSubKey(KeyPath))
                    {
                        if (m != null) c.ServerUrl = Str(m, "ServerUrl", c.ServerUrl);
                    }
                }
            }
            catch { }
            return c;
        }

        public void Save()
        {
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(KeyPath))
            {
                k.SetValue("ServerUrl", ServerUrl ?? "");
                k.SetValue("PcToken", PcToken ?? "");
                k.SetValue("PcName", PcName ?? "");
                k.SetValue("TimerUrl", TimerUrl ?? "");
                k.SetValue("TimerToken", TimerToken ?? "");
                k.SetValue("FullScreen", FullScreen ? 1 : 0, RegistryValueKind.DWord);
                k.SetValue("BlockRightClick", BlockRightClick ? 1 : 0, RegistryValueKind.DWord);
            }
        }

        private static string Str(RegistryKey k, string name, string fallback)
        {
            object v = k.GetValue(name);
            return v == null ? fallback : v.ToString();
        }
    }

    // A session that had to be cut short because the server stopped answering
    // is parked here, so the customer's unused minutes are credited back the
    // moment the server can be reached again - even if the PC reboots first.
    public static class PendingEnd
    {
        private const string KeyPath = @"Software\Pisonet\Agent";

        public static void Save(string sessionId, int elapsedSeconds)
        {
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(KeyPath))
            {
                k.SetValue("PendingSessionId", sessionId ?? "");
                k.SetValue("PendingElapsed", elapsedSeconds, RegistryValueKind.DWord);
            }
        }

        public static string SessionId()
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(KeyPath))
                {
                    if (k == null) return "";
                    object v = k.GetValue("PendingSessionId");
                    return v == null ? "" : v.ToString();
                }
            }
            catch { return ""; }
        }

        public static int Elapsed()
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(KeyPath))
                {
                    if (k == null) return 0;
                    object v = k.GetValue("PendingElapsed");
                    return v == null ? 0 : Convert.ToInt32(v);
                }
            }
            catch { return 0; }
        }

        public static void Clear()
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(KeyPath, true))
                {
                    if (k == null) return;
                    k.DeleteValue("PendingSessionId", false);
                    k.DeleteValue("PendingElapsed", false);
                }
            }
            catch { }
        }
    }
}
