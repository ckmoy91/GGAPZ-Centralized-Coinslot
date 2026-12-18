using System;
using System.Net.NetworkInformation;
using System.Text;

namespace Pisonet.Agent
{
    // This PC's own network card address, sent with every call so the server
    // can tell which machine is talking without a token to copy around.
    public static class Machine
    {
        private static string _mac;
        private static bool _looked;

        public static string Mac()
        {
            if (_looked) return _mac;
            _looked = true;

            // A card that is up with an address talks to the shop server, so
            // it is the one that matters. Otherwise take the first real card:
            // not a loopback, not a virtual/VPN tunnel, and never randomised.
            string best = "";
            try
            {
                NetworkInterface[] all = NetworkInterface.GetAllNetworkInterfaces();
                foreach (NetworkInterface ni in all)
                {
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    byte[] a = ni.GetPhysicalAddress().GetAddressBytes();
                    if (a == null || a.Length != 6) continue;
                    if (!IsRealCard(a)) continue;

                    if (ni.OperationalStatus == OperationalStatus.Up)
                    {
                        bool hasAddress = false;
                        foreach (UnicastIPAddressInformation u in ni.GetIPProperties().UnicastAddresses)
                            if (u.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork &&
                                !System.Net.IPAddress.IsLoopback(u.Address))
                                hasAddress = true;
                        if (hasAddress) { best = Format(a); break; }
                    }
                    if (best == "") best = Format(a);
                }
            }
            catch { }

            _mac = best;
            return _mac;
        }

        private static bool IsRealCard(byte[] a)
        {
            // All zeros or broadcast: not an address a card would have.
            bool any = false, all = true;
            foreach (byte b in a) { if (b != 0) any = true; if (b != 0xFF) all = false; }
            if (!any || all) return false;

            // The locally-administered bit is set by Windows on a randomised
            // ("private") address, and by Hyper-V and Wi-Fi Direct adapters.
            // Those change or disappear, so a PC must not be known by one.
            if ((a[0] & 0x02) != 0) return false;
            return true;
        }

        public static string Format(byte[] a)
        {
            StringBuilder sb = new StringBuilder(17);
            for (int i = 0; i < a.Length; i++)
            {
                if (i > 0) sb.Append(':');
                sb.Append(a[i].ToString("X2"));
            }
            return sb.ToString();
        }

        // The same spelling the server stores: 30:56:0F:2B:87:77
        public static string Normalize(string mac)
        {
            if (string.IsNullOrEmpty(mac)) return "";
            StringBuilder sb = new StringBuilder();
            foreach (char ch in mac)
            {
                if (ch == ':' || ch == '-' || ch == ' ' || ch == '.') continue;
                if ((ch >= '0' && ch <= '9') || (ch >= 'a' && ch <= 'f') || (ch >= 'A' && ch <= 'F'))
                    sb.Append(ch);
                else
                    return "";
            }
            if (sb.Length != 12) return "";
            string s = sb.ToString().ToUpperInvariant();
            StringBuilder o = new StringBuilder(17);
            for (int i = 0; i < 12; i += 2)
            {
                if (i > 0) o.Append(':');
                o.Append(s.Substring(i, 2));
            }
            return o.ToString();
        }
    }
}
