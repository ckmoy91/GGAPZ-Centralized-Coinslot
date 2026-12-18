using System;
using System.Security.Cryptography;
using System.Text;

namespace Pisonet.Server
{
    public static class Secrets
    {
        public static string Token()
        {
            byte[] b = new byte[32];
            using (RNGCryptoServiceProvider rng = new RNGCryptoServiceProvider())
            {
                rng.GetBytes(b);
            }
            return Convert.ToBase64String(b).Replace("+", "-").Replace("/", "_").TrimEnd('=');
        }

        public static string NewSalt()
        {
            byte[] b = new byte[16];
            using (RNGCryptoServiceProvider rng = new RNGCryptoServiceProvider())
            {
                rng.GetBytes(b);
            }
            return Convert.ToBase64String(b);
        }

        public static string Sha256Hex(string s)
        {
            using (SHA256 sha = SHA256.Create())
            {
                byte[] h = sha.ComputeHash(Encoding.UTF8.GetBytes(s ?? ""));
                StringBuilder sb = new StringBuilder();
                for (int i = 0; i < h.Length; i++) sb.Append(h[i].ToString("x2"));
                return sb.ToString();
            }
        }

        // PBKDF2 (100k iterations) for customer PINs.
        public static string PinHash(string pin, string saltBase64)
        {
            byte[] salt = Convert.FromBase64String(saltBase64);
            using (Rfc2898DeriveBytes kdf = new Rfc2898DeriveBytes(pin ?? "", salt, 100000))
            {
                return Convert.ToBase64String(kdf.GetBytes(32));
            }
        }

        public static bool FixedEquals(string a, string b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            int diff = 0;
            for (int i = 0; i < a.Length; i++) diff |= (a[i] ^ b[i]);
            return diff == 0;
        }
    }
}
