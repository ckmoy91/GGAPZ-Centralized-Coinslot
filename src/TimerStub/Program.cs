using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace Pisonet.TimerStub
{
    // Stand-in for the customer's custom timer software.
    // Shows the exact contract the real timer needs to implement:
    //   POST /addtime  header X-Timer-Token  body {"seconds":1200,"ref":"s_abc"}
    internal static class Program
    {
        private static readonly object Gate = new object();
        private static readonly HashSet<string> Seen = new HashSet<string>();
        private static long _endsAt;
        private static string _token = "timer-secret";

        private static int Main(string[] args)
        {
            int port = 9000;
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--port" && i + 1 < args.Length) int.TryParse(args[++i], out port);
                else if (args[i] == "--token" && i + 1 < args.Length) _token = args[++i];
            }

            string prefix = "http://127.0.0.1:" + port + "/";
            HttpListener listener = new HttpListener();
            listener.Prefixes.Add(prefix);
            try
            {
                listener.Start();
            }
            catch (HttpListenerException ex)
            {
                Console.WriteLine("Cannot bind " + prefix + ": " + ex.Message);
                Console.WriteLine("Try: netsh http add urlacl url=" + prefix + " user=%USERNAME%");
                return 1;
            }

            Console.WriteLine("Simulated timer on " + prefix);
            Console.WriteLine("Token: " + _token);
            Console.WriteLine("Contract: POST /addtime  header X-Timer-Token  body {\"seconds\":N,\"ref\":\"...\"}");
            Console.WriteLine("Press Ctrl+C to stop.");

            while (true)
            {
                HttpListenerContext ctx;
                try { ctx = listener.GetContext(); }
                catch { break; }
                ThreadPool.QueueUserWorkItem(delegate(object st) { Handle((HttpListenerContext)st); }, ctx);
            }
            return 0;
        }

        private static void Handle(HttpListenerContext ctx)
        {
            try
            {
                string path = ctx.Request.Url.AbsolutePath.TrimEnd('/');
                if (path.Length == 0) path = "/";

                if (ctx.Request.HttpMethod == "POST" && path == "/addtime")
                {
                    if (!SecretsEquals(ctx.Request.Headers["X-Timer-Token"]))
                    {
                        Respond(ctx, 401, Dict("ok", false, "error", "unauthorized"));
                        return;
                    }

                    Dictionary<string, object> body;
                    using (StreamReader r = new StreamReader(ctx.Request.InputStream, Encoding.UTF8))
                    {
                        string text = r.ReadToEnd();
                        body = string.IsNullOrEmpty(text)
                            ? new Dictionary<string, object>()
                            : new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(text);
                    }

                    int seconds = ToInt(body.ContainsKey("seconds") ? body["seconds"] : null);
                    string refId = body.ContainsKey("ref") && body["ref"] != null ? body["ref"].ToString() : "";

                    bool dup = false;
                    long now = Now();
                    lock (Gate)
                    {
                        if (refId.Length > 0 && Seen.Contains(refId))
                        {
                            dup = true;
                        }
                        else
                        {
                            if (refId.Length > 0) Seen.Add(refId);
                            long baseTime = _endsAt > now ? _endsAt : now;
                            _endsAt = baseTime + seconds;
                        }
                    }

                    Dictionary<string, object> resp = Dict("ok", true, "duplicate", dup);
                    resp["remainingSeconds"] = Remaining();
                    Respond(ctx, 200, resp);
                    Console.WriteLine(DateTime.Now.ToString("HH:mm:ss") + "  addtime " + seconds + "s ref=" + refId +
                                      (dup ? "  (duplicate ignored)" : ""));
                    return;
                }

                if (ctx.Request.HttpMethod == "GET" && path == "/status")
                {
                    Dictionary<string, object> resp = Dict("ok", true);
                    resp["remainingSeconds"] = Remaining();
                    resp["endsAt"] = _endsAt;
                    Respond(ctx, 200, resp);
                    return;
                }

                Respond(ctx, 404, Dict("ok", false, "error", "not_found"));
            }
            catch (Exception ex)
            {
                try
                {
                    Dictionary<string, object> err = Dict("ok", false, "error", "server_error");
                    err["message"] = ex.Message;
                    Respond(ctx, 500, err);
                }
                catch { }
            }
            finally
            {
                try { ctx.Response.Close(); } catch { }
            }
        }

        private static Dictionary<string, object> Dict(string k1, object v1)
        {
            Dictionary<string, object> d = new Dictionary<string, object>();
            d[k1] = v1;
            return d;
        }

        private static Dictionary<string, object> Dict(string k1, object v1, string k2, object v2)
        {
            Dictionary<string, object> d = Dict(k1, v1);
            d[k2] = v2;
            return d;
        }

        private static void Respond(HttpListenerContext ctx, int status, Dictionary<string, object> body)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(body));
            ctx.Response.StatusCode = status;
            ctx.Response.ContentType = "application/json; charset=utf-8";
            ctx.Response.ContentLength64 = bytes.Length;
            ctx.Response.OutputStream.Write(bytes, 0, bytes.Length);
        }

        private static long Now()
        {
            return DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        }

        private static long Remaining()
        {
            long r = _endsAt - Now();
            return r > 0 ? r : 0;
        }

        private static int ToInt(object o)
        {
            if (o == null) return 0;
            try { return Convert.ToInt32(o); } catch { return 0; }
        }

        private static bool SecretsEquals(string a)
        {
            if (a == null || a.Length != _token.Length) return false;
            int diff = 0;
            for (int i = 0; i < a.Length; i++) diff |= (a[i] ^ _token[i]);
            return diff == 0;
        }
    }
}
