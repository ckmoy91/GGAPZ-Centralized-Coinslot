using System;
using System.IO;
using System.Net;
using System.Threading;

namespace Pisonet.Server
{
    internal static class Program
    {
        // Only a server told to hold keeps its window up, and only when it exits
        // with an error. Nothing on this machine passes --hold on its own: the
        // watchdog and the launchers never do, and Leave-Open.cmd does it on
        // purpose, which is how the shop reads a reason without chasing logs.
        private static void HoldIfAsked(bool hold, int code)
        {
            if (!hold || code == 0) return;
            try
            {
                Console.WriteLine();
                Console.WriteLine("Press any key to close this window.");
                Console.ReadKey(true);
            }
            catch { }
        }

        // A server started by double-clicking runs in a console that vanishes the
        // moment it exits, so a startup problem looks like "it just closes". Keep
        // the same words in a file next to the exe; the shop can read that.
        private static void RecordFatal(string text)
        {
            try
            {
                File.WriteAllText(
                    Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "server-error.log"),
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "\r\n\r\n" + text + "\r\n");
            }
            catch { }
        }

        private static int Main(string[] args)
        {
            // Nothing may leave a window behind that looks like the server while
            // the real one is running: the watchdog, the launchers and the setup
            // all start programs hidden. Open the door for this server alone:
            // Inno Setup hands down an environment marker, and a server on an
            // admin's console (or one started by hand during a port check) uses
            // --hold to keep its own window up until a key is pressed.
            string hold = Environment.GetEnvironmentVariable("PISONET_HOLD");
            bool holdWindow = (hold != null && hold.Length > 0);
            for (int i = 0; i < args.Length; i++)
                if (string.Equals(args[i], "--hold", StringComparison.OrdinalIgnoreCase))
                    holdWindow = true;

            int port = 8080;
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--port" && i + 1 < args.Length) int.TryParse(args[++i], out port);
            }

            string errorLog = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "server-error.log");
            try { if (File.Exists(errorLog)) File.Delete(errorLog); } catch { }

            string dbConfigPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "db.config");
            if (!File.Exists(dbConfigPath))
            {
                string m = "db.config not found next to the server exe.\r\n" +
                           "Copy db.config.example to db.config and fill in your XAMPP settings.";
                Console.WriteLine(m);
                RecordFatal(m);
                HoldIfAsked(holdWindow, 1);
                return 1;
            }

            IStore store = null;
            try
            {
                store = new MySqlStore(dbConfigPath);
            }
            catch (Exception ex)
            {
                string m = "MySQL startup failed:\r\n  " + ex.Message + "\r\n\r\n" +
                           "Check db.config (Driver / Server / User / Password) and make sure\r\n" +
                           "db/schema.sql was imported into phpMyAdmin.";
                Console.WriteLine(m);
                RecordFatal(m);
                HoldIfAsked(holdWindow, 1);
                return 1;
            }

            if (store == null) { HoldIfAsked(holdWindow, 1); return 1; }

            string adminPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "admin.html");
            if (File.Exists(adminPath))
            {
                // The page authenticates itself; the owner never types the token.
                Api.AdminHtml = File.ReadAllText(adminPath)
                    .Replace("__ADMIN_TOKEN__", store.Db.Config.AdminToken);
            }
            else
            {
                Api.AdminHtml = "<h1>admin.html missing next to the server exe</h1>";
            }

            // Coin slot: reads the central acceptor's pulses in the background.
            // Does nothing (just retries quietly) while it is switched off.
            try { Api.StartCoins(store); }
            catch (Exception ex) { Console.WriteLine("coin slot not started: " + ex.Message); }

            // --local-only keeps the server to this PC (http://localhost:port/).
            // Windows only lets an administrator open a port on the HTTP stack
            // for the whole network; localhost needs no permission, which is
            // what a one-PC shop uses and what the test rig relies on.
            bool localOnly = false;
            for (int i = 0; i < args.Length; i++)
                if (string.Equals(args[i], "--local-only", StringComparison.OrdinalIgnoreCase))
                    localOnly = true;
            string prefix = localOnly ? "http://localhost:" + port + "/" : "http://+:" + port + "/";
            HttpListener listener = new HttpListener();
            listener.Prefixes.Add(prefix);
            try
            {
                listener.Start();
            }
            catch (HttpListenerException ex)
            {
                string m = "Could not bind " + prefix + " -> " + ex.Message + "\r\n\r\n" +
                    "Windows only lets an administrator open a port on the HTTP stack.\r\n" +
                    "Run this once, in a Command Prompt started with \"Run as administrator\":\r\n\r\n" +
                    "  netsh http add urlacl url=" + prefix + " user=Everyone\r\n" +
                    "  netsh advfirewall firewall add rule name=\"Pisonet Server\" dir=in action=allow protocol=TCP localport=" + port + "\r\n\r\n" +
                    "Then start the server again. Installing the setup again also does it.";
                Console.WriteLine(m);
                RecordFatal(m);
                HoldIfAsked(holdWindow, 1);
                return 1;
            }

            Console.WriteLine("Storage    : MySQL / MariaDB  (" + dbConfigPath + ")");
            Console.WriteLine("Listening  : " + prefix);
            Console.WriteLine("Admin page : http://localhost:" + port + "/");
            Console.WriteLine("Press Ctrl+C to stop.");

            while (true)
            {
                HttpListenerContext ctx;
                try { ctx = listener.GetContext(); }
                catch { break; }

                ThreadPool.QueueUserWorkItem(delegate(object state)
                {
                    HttpListenerContext c = (HttpListenerContext)state;
                    try
                    {
                        string path = c.Request.Url.AbsolutePath.TrimEnd('/');
                        if (path.Length == 0) path = "/";
                        Api.Handle(store, c.Request.HttpMethod.ToUpperInvariant(), path, c.Request, c.Response);
                    }
                    catch (Exception ex)
                    {
                        try { Api.WriteJson(c.Response, 500, new { ok = false, error = "server_error", message = ex.Message }); }
                        catch { }
                        Console.WriteLine("ERR " + ex.Message);
                    }
                    finally
                    {
                        try { c.Response.Close(); } catch { }
                    }
                }, ctx);
            }
            return 0;
        }
    }
}
