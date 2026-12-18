using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace Pisonet.Server
{
    public static class Api
    {
        public static string AdminHtml = "<h1>admin.html not found</h1>";

        private static readonly object ScreenGate = new object();
        private static readonly Dictionary<int, byte[]> Screens = new Dictionary<int, byte[]>();
        private static readonly Dictionary<int, long> ScreenAt = new Dictionary<int, long>();
        private static readonly Dictionary<int, long> ScreenFetchedAt = new Dictionary<int, long>();
        private static long ScreenSeq;

        // ---- who is signed in on each kiosk -------------------------------
        // Every kiosk names the account it has on screen with its 2-second poll.
        // The counter reads that list, so it can refuse to start play on a PC
        // that is signed in as somebody else. Kept in memory: a kiosk repeats it
        // every two seconds, and a session must never depend on it surviving a
        // server restart.
        private static readonly object SignedInGate = new object();
        private static readonly Dictionary<int, SignedIn> SignedInByPc = new Dictionary<int, SignedIn>();

        private class SignedIn
        {
            public int CustomerId;
            public string Name = "";
            public long At;
        }

        private static void RememberSignedIn(int pcId, int customerId, string name)
        {
            lock (SignedInGate)
            {
                if (customerId <= 0) { SignedInByPc.Remove(pcId); return; }
                SignedIn s = new SignedIn();
                s.CustomerId = customerId;
                s.Name = name ?? "";
                s.At = Now();
                SignedInByPc[pcId] = s;
            }
        }

        // Copy taken before the store is touched, so the two locks never nest.
        private static Dictionary<int, SignedIn> SignedInSnapshot()
        {
            Dictionary<int, SignedIn> copy = new Dictionary<int, SignedIn>();
            lock (SignedInGate)
            {
                long t = Now();
                foreach (KeyValuePair<int, SignedIn> kv in SignedInByPc)
                    if ((t - kv.Value.At) < 20) copy[kv.Key] = kv.Value;
            }
            return copy;
        }

        // ---- assigned account ----------------------------------------------
        // Which customer the counter last put on each PC. The kiosk has no login
        // of its own any more, so this is what its account panel shows: the person
        // the counter just started on that machine. Memory only - losing it just
        // means the PC shows an empty account panel again.
        private static readonly object AssignGate = new object();
        private static readonly Dictionary<int, int> AssignedByPc = new Dictionary<int, int>();

        private static void AssignCustomer(int pcId, int customerId)
        {
            lock (AssignGate)
            {
                if (customerId <= 0) AssignedByPc.Remove(pcId);
                else AssignedByPc[pcId] = customerId;
            }
        }

        // The same thing, written through to MySQL so a PC's account panel survives
        // a server restart. Called from a mutation block that already holds the db,
        // which is why the caller passes the Pc it already has.
        private static void AssignCustomer(Pc p, int customerId)
        {
            if (p == null) return;
            p.AssignedCustomer = Math.Max(0, customerId);
            AssignCustomer(p.Id, customerId);
        }

        // Puts back the assignments after the server starts again: without this the
        // kiosks would all fall back to "NO ACCOUNT" whenever the server restarts.
        private static void SeedAssignments(IStore s)
        {
            s.Read(db =>
            {
                foreach (Pc p in db.Pcs)
                    if (p.AssignedCustomer > 0) AssignCustomer(p.Id, p.AssignedCustomer);
                return 0;
            });
        }

        private static int AssignedCustomer(int pcId)
        {
            lock (AssignGate)
            {
                int id;
                return AssignedByPc.TryGetValue(pcId, out id) ? id : 0;
            }
        }

        // ---- who is signed in at the counter --------------------------------
        // Normally the counter is staffed and the board logs a customer in by
        // itself. But a PC can also push its own account onto the board: pressing
        // INSERT COIN on a kiosk signs that person in here for the short insert
        // window, so the coins dropped at the counter land on the right account
        // without anybody typing anything. A pushed login carries an expiry; one
        // typed at the board does not.
        private static readonly object BoardGate = new object();
        private static int _boardId;
        private static string _boardName = "";
        private static int _boardPcId;
        private static string _boardPcName = "";
        private static long _boardUntil;   // when this login stops being valid
        private static bool _boardPushed;  // came from a kiosk: the board must not stretch it
        private static long _boardClearedAt;   // last deliberate logout, to kill stragglers

        // A login typed at the board is kept alive by the board's own 2 s account
        // poll. That way a board that is closed (or a server that restarted) does
        // not leave the counter permanently "busy" for every kiosk's INSERT COIN.
        private const int BoardKeepAliveSeconds = 15;

        private static void SetBoardLogin(int customerId, string name, int pcId, string pcName,
                                          int seconds, bool pushed)
        {
            lock (BoardGate)
            {
                _boardId = customerId;
                _boardName = name ?? "";
                _boardPcId = customerId > 0 && !pushed ? 0 : pcId;
                _boardPcName = customerId > 0 ? (pcName ?? "") : "";
                _boardPushed = customerId > 0 && pushed;
                _boardUntil = customerId > 0 && seconds > 0 ? Now() + seconds : 0;
            }
        }

        // The board's account poll doubles as a heartbeat: it says "this customer
        // is still at the counter". If the server has nobody (it just restarted, or
        // the board did), the board's word is taken again.
        private static void TouchBoardLogin(int customerId, string name)
        {
            if (customerId <= 0) return;
            lock (BoardGate)
            {
                if (_boardId == customerId)
                {
                    if (!_boardPushed) _boardUntil = Now() + BoardKeepAliveSeconds;
                    return;
                }
                if (_boardId != 0) return;   // somebody else owns the counter
                // No resurrection: a heartbeat that arrives right after a logout is
                // a leftover request, not somebody signing in again.
                if (_boardClearedAt > 0 && (Now() - _boardClearedAt) < 8) return;
                _boardId = customerId;
                _boardName = name ?? "";
                _boardPcId = 0;
                _boardPcName = "";
                _boardPushed = false;
                _boardUntil = Now() + BoardKeepAliveSeconds;
            }
        }

        private static void ClearBoardLogin(int customerId)
        {
            lock (BoardGate)
            {
                if (customerId > 0 && _boardId != customerId) return;
                _boardId = 0;
                _boardName = "";
                _boardPcId = 0;
                _boardPcName = "";
                _boardUntil = 0;
                _boardPushed = false;
                // A request that was already in flight when the board logged out
                // must not quietly sign the customer back in. Ignore heartbeats for
                // a moment after a deliberate logout.
                _boardClearedAt = Now();
            }
        }

        // Reads the counter login, dropping a pushed one once its window closed.
        private static bool BoardLogin(out int customerId, out string name, out int pcId,
                                       out string pcName, out int secondsLeft, out bool pushed)
        {
            lock (BoardGate)
            {
                long now = Now();
                if (_boardId > 0 && _boardUntil > 0 && _boardUntil <= now) ClearBoardLogin(0);
                customerId = _boardId;
                name = _boardName;
                pcId = _boardPcId;
                pcName = _boardPcName;
                pushed = _boardPushed;
                secondsLeft = _boardId > 0 && _boardUntil > 0 ? (int)Math.Max(0, _boardUntil - now) : 0;
                return _boardId > 0;
            }
        }

        // ---- coin slot ----------------------------------------------------
        // One central acceptor. Only one customer can hold it at a time: they
        // press "Insert coins" on their kiosk, and the money goes to THAT account.
        // Coins that arrive with nobody holding it are kept, not dropped, and the
        // owner assigns them from the admin panel.
        public static readonly CoinSlot Coin = new CoinSlot();
        private static readonly object CoinGate = new object();
        private static CoinArm _arm;
        private static int _coinCarryCentavos;   // leftover centavos below one minute

        private class CoinArm
        {
            public int CustomerId;
            public int PcId;
            public long Until;
            public int Pulses;
            public int Centavos;
            public int Minutes;
        }

        public static void StartCoins(IStore s)
        {
            Coin.OnBurst = delegate(int pulses) { CoinArrived(s, pulses); };
            Coin.Apply(s.Read(db => db.Config.CoinEnabled), s.Read(db => db.Config.CoinComPort));
            SeedAssignments(s);
        }

        // Snapshot for the shop status board: today's takings, the pool of coins
        // nobody claimed, who is holding the slot right now, and the last drop so
        // the board can flash "P5 accepted".
        private static object BoardCoins(IStore s)
        {
            long now = Now();
            long dayStart = new DateTimeOffset(DateTime.Now.Date).ToUnixTimeSeconds();

            int todayCentavos = 0, todayPulses = 0, unclaimedCentavos = 0, unclaimedCount = 0;
            int unclaimedMinutes = 0;
            long lastAt = 0;
            int lastCentavos = 0, lastMinutes = 0, lastPc = 0;

            s.Read(db =>
            {
                foreach (CoinEvent e in db.Coins)
                {
                    if (e.CustomerId == 0)
                    {
                        unclaimedCentavos += e.Centavos;
                        unclaimedCount++;
                        unclaimedMinutes += e.Minutes;
                    }
                    if (e.At >= dayStart) { todayCentavos += e.Centavos; todayPulses += e.Pulses; }
                    if (e.At > lastAt)
                    {
                        lastAt = e.At; lastCentavos = e.Centavos;
                        lastMinutes = e.Minutes; lastPc = e.PcId;
                    }
                }
                return 0;
            });

            Config cfg = s.Read(db => db.Config);
            object armed = null;
            lock (CoinGate)
            {
                if (_arm != null && _arm.Until >= now)
                {
                    int custId = _arm.CustomerId;
                    string who = s.Read(db => db.Customers.Where(c => c.Id == custId)
                                                          .Select(c => c.Username).FirstOrDefault() ?? "");
                    armed = new
                    {
                        customer = who,
                        pcId = _arm.PcId,
                        secondsLeft = (int)(_arm.Until - now),
                        centavos = _arm.Centavos
                    };
                }
            }

            return new
            {
                enabled = cfg.CoinEnabled,
                comPort = cfg.CoinComPort,
                comOpen = Coin.IsOpen,
                comError = Coin.LastError,
                pulseCentavos = cfg.CoinPulseCentavos,
                centavosPerMinute = cfg.CentavosPerMinute,
                todayCentavos = todayCentavos,
                todayPulses = todayPulses,
                unclaimedCentavos = unclaimedCentavos,
                unclaimedCount = unclaimedCount,
                unclaimedMinutes = unclaimedMinutes,
                armed = armed,
                lastAt = lastAt,
                lastCentavos = lastCentavos,
                lastMinutes = lastMinutes,
                lastPcId = lastPc
            };
        }

        // A burst of pulses finished: turn it into money and give it to whoever
        // holds the slot, or park it as unclaimed.
        public static void CoinArrived(IStore s, int pulses)
        {
            if (pulses <= 0) return;

            CoinArm arm;
            lock (CoinGate)
            {
                arm = (_arm != null && _arm.Until >= Now()) ? _arm : null;
                if (arm == null) _arm = null;
            }

            s.Mutate(db =>
            {
                Config cfg = db.Config;
                int centavos = pulses * Math.Max(0, cfg.CoinPulseCentavos);
                int perMinute = cfg.CentavosPerMinute <= 0 ? 25 : cfg.CentavosPerMinute;

                int minutes;
                lock (CoinGate)
                {
                    int pot = centavos + _coinCarryCentavos;
                    minutes = pot / perMinute;
                    _coinCarryCentavos = pot % perMinute;
                }

                Customer cust = null;
                if (arm != null)
                    cust = db.Customers.FirstOrDefault(x => x.Id == arm.CustomerId && x.Status == "active");

                CoinEvent e = new CoinEvent();
                e.Id = Guid.NewGuid().ToString("N");
                e.At = Now();
                e.Pulses = pulses;
                e.Centavos = centavos;
                e.Minutes = minutes;
                e.PcId = arm == null ? 0 : arm.PcId;
                e.CustomerId = cust == null ? 0 : cust.Id;
                e.Note = "auto";
                db.Coins.Add(e);

                if (arm != null)
                {
                    lock (CoinGate)
                    {
                        if (ReferenceEquals(_arm, arm))
                        {
                            _arm.Pulses += pulses;
                            _arm.Centavos += centavos;
                            _arm.Minutes += minutes;
                        }
                    }
                }

                // Credits the account the same way a voucher does, so the balance
                // grows, a running session extends, and the ledger records it.
                if (cust != null && minutes > 0)
                {
                    cust.BalanceMinutes += minutes;
                    AddLedger(db, cust.Id, minutes, centavos, "coin", e.Id, cust.BalanceMinutes, Now());
                }

                // A coin dropped while an INSERT COIN window is open restarts that
                // window: the customer is standing there feeding the slot and must
                // not be cut off in the middle of a handful of coins.
                if (arm != null) RefreshInsertWindow(arm.CustomerId, cfg.CoinInsertSeconds);
            });
        }

        // Restarts the short window a kiosk's INSERT COIN opened, so the counter keeps
        // taking that customer's coins while they are still dropping them.
        private static void RefreshInsertWindow(int customerId, int seconds)
        {
            if (customerId <= 0) return;
            if (seconds <= 0) seconds = 30;
            if (seconds < 5) seconds = 5;
            if (seconds > 600) seconds = 600;

            long now = Now();
            bool pushed;
            lock (BoardGate)
            {
                pushed = _boardId == customerId && _boardPushed;
                if (pushed) _boardUntil = now + seconds;
            }
            if (!pushed) return;

            lock (CoinGate)
            {
                if (_arm != null && _arm.CustomerId == customerId && _arm.Until >= now)
                    _arm.Until = now + seconds;
            }
        }

        private static readonly object LoginGate = new object();
        private static readonly Dictionary<string, Attempt> Attempts =
            new Dictionary<string, Attempt>(StringComparer.OrdinalIgnoreCase);

        private class Attempt { public int Count; public long Until; }

        // ------------------------------------------------------------------ util

        public static long Now() { return DateTimeOffset.UtcNow.ToUnixTimeSeconds(); }

        private static Dictionary<string, object> Err(string code, string msg)
        {
            Dictionary<string, object> d = new Dictionary<string, object>();
            d["ok"] = false;
            d["error"] = code;
            d["message"] = msg;
            return d;
        }

        public static void WriteJson(HttpListenerResponse res, int status, object body)
        {
            JavaScriptSerializer ser = new JavaScriptSerializer();
            ser.MaxJsonLength = int.MaxValue;
            byte[] bytes = Encoding.UTF8.GetBytes(ser.Serialize(body));
            res.StatusCode = status;
            res.ContentType = "application/json; charset=utf-8";
            res.Headers["Cache-Control"] = "no-store";
            res.ContentLength64 = bytes.Length;
            res.OutputStream.Write(bytes, 0, bytes.Length);
        }

        private static void WriteHtml(HttpListenerResponse res, int status, string html)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(html);
            res.StatusCode = status;
            res.ContentType = "text/html; charset=utf-8";
            res.ContentLength64 = bytes.Length;
            res.OutputStream.Write(bytes, 0, bytes.Length);
        }

        private static T Body<T>(HttpListenerRequest req) where T : new()
        {
            using (StreamReader r = new StreamReader(req.InputStream, Encoding.UTF8))
            {
                string text = r.ReadToEnd();
                if (string.IsNullOrEmpty(text)) return new T();
                JavaScriptSerializer ser = new JavaScriptSerializer();
                ser.MaxJsonLength = int.MaxValue;
                T value = ser.Deserialize<T>(text);
                return value == null ? new T() : value;
            }
        }

        // ------------------------------------------------------------------ router

        public static void Handle(IStore s, string method, string path,
                                  HttpListenerRequest req, HttpListenerResponse res)
        {
            if (method == "GET" && (path == "/" || path == "/admin"))
            {
                WriteHtml(res, 200, AdminHtml);
                return;
            }
            if (method == "GET" && (path == "/logo.png" || path == "/logo.jpg"))
            {
                string file = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, path.TrimStart('/'));
                if (!File.Exists(file))
                {
                    WriteJson(res, 404, Err("not_found", path));
                    return;
                }
                byte[] bytes = File.ReadAllBytes(file);
                res.StatusCode = 200;
                res.ContentType = path.EndsWith(".jpg") ? "image/jpeg" : "image/png";
                res.Headers["Cache-Control"] = "no-cache";
                res.ContentLength64 = bytes.Length;
                res.OutputStream.Write(bytes, 0, bytes.Length);
                return;
            }

            if (method == "GET" && path == "/api/ping")
            {
                WriteJson(res, 200, new { ok = true, time = Now() });
                return;
            }

            if (method == "POST" && path == "/api/status/wake")
            {
                WakeReq r = Body<WakeReq>(req);
                Pc pc = s.Read(db => db.Pcs.FirstOrDefault(p => p.Id == (r == null ? 0 : r.Id)));
                if (pc == null) { WriteJson(res, 200, Err("not_found", "No such PC.")); return; }
                if (string.IsNullOrEmpty(pc.MacAddress))
                {
                    WriteJson(res, 200, Err("no_mac", "No MAC address saved for this PC."));
                    return;
                }
                bool sent = SendWol(pc.MacAddress);
                WriteJson(res, 200, sent ? (object)new { ok = true } : Err("bad_mac", "Invalid MAC address."));
                return;
            }

            // Public read-only PC status for the status board display.
            if (method == "GET" && path == "/api/status/pcs")
            {
                long now = Now();
                // A session the counter queued but no kiosk ever claimed is given
                // back instead of holding the customer's minutes forever.
                bool stalePending = s.Read(db => db.Sessions.Any(
                    x => x.Status == "pending" && (Now() - x.StartedAt) > 90));
                if (stalePending)
                {
                    s.Mutate(db =>
                    {
                        long t = Now();
                        foreach (Session x in db.Sessions.Where(x => x.Status == "pending").ToList())
                            if ((t - x.StartedAt) > 90) CloseSessionWithRefund(db, x, t);
                    });
                }
                Dictionary<int, SignedIn> signedIn = SignedInSnapshot();
                List<object> list = s.Read(db => db.Pcs.Select(p =>
                {
                    Session run = db.Sessions
                        .Where(x => x.PcId == p.Id && x.Status == "active")
                        .OrderByDescending(x => x.StartedAt)
                        .FirstOrDefault();
                    // A session whose kiosk stopped talking is dead even if the
                    // sweeper has not closed it yet: do not show stale time on the
                    // board.
                    if (run != null && (now - p.LastSeen) > 45) run = null;
                    int left = 0;
                    string who = "";
                    int cents = 0;
                    if (run != null)
                    {
                        long used = run.ActualSeconds > 0
                            ? run.ActualSeconds
                            : Math.Max(0, now - run.StartedAt);
                        left = (int)Math.Max(0, run.PlannedMinutes * 60L - used);
                        who = db.Customers.Where(c => c.Id == run.CustomerId)
                                          .Select(c => c.Username).FirstOrDefault() ?? "";
                        cents = run.PlannedMinutes * db.Config.CentavosPerMinute;
                    }
                    bool online = (now - p.LastSeen) < 10;
                    SignedIn si = null;
                    signedIn.TryGetValue(p.Id, out si);
                    return (object)new
                    {
                        id = p.Id, name = p.Name, status = p.Status,
                        macAddress = p.MacAddress,
                        online = online, lastSeen = p.LastSeen,
                        secondsLeft = left, customer = who, sessionCentavos = cents,
                        // Who is signed in on that PC's kiosk, session or not.
                        loginId = online && si != null ? si.CustomerId : 0,
                        loginName = online && si != null ? si.Name : ""
                    };
                }).ToList());
                // Who the board currently has signed in. A kiosk can push this, so
                // the board has to pick it up on its own 1-2 s poll.
                object counter = null;
                int cId;
                string cName, cPcName;
                int cPcId, cLeft;
                bool cPushed;
                if (BoardLogin(out cId, out cName, out cPcId, out cPcName, out cLeft, out cPushed))
                {
                    int bal = s.Read(db => db.Customers.Where(x => x.Id == cId)
                                                      .Select(x => x.BalanceMinutes).FirstOrDefault());
                    counter = new
                    {
                        id = cId, name = cName, balanceMinutes = bal,
                        pcId = cPcId, pcName = cPcName,
                        pushed = cPushed, secondsLeft = cLeft
                    };
                }
                WriteJson(res, 200, new
                {
                    ok = true, pcs = list, coins = BoardCoins(s), counter = counter,
                    // How long an untouched account panel logs itself out. The board
                    // shows the same customer panel and follows the same setting.
                    panelLogoutSeconds = s.Read(db => db.Config.PanelLogoutSeconds)
                });
                return;
            }

            // ---- status board / counter panel ---------------------------------
            // The board is a second front desk: a customer logs in with the same
            // username + PIN the kiosks use, drops coins, and starts play on the
            // PC they picked. A session created here is born "pending"; the agent
            // on that PC claims it on its next 2 s poll and the bar appears there.
            if (method == "POST" && path == "/api/status/register")
            {
                RegisterReq r = Body<RegisterReq>(req);
                Config cfg = s.Read(db => db.Config);
                if (!cfg.AllowRegister)
                {
                    WriteJson(res, 200, Err("closed",
                        "Self-registration is turned off. Please ask the staff to create your account."));
                    return;
                }
                if (!ValidUsername(r == null ? null : r.Username))
                {
                    WriteJson(res, 200, Err("bad_username",
                        "Username must be 3-20 characters: letters, numbers, . _ -"));
                    return;
                }
                if (!ValidPin(r.Pin))
                {
                    WriteJson(res, 200, Err("bad_pin",
                        "PIN must be 4-16 characters: letters, numbers or symbols, no spaces."));
                    return;
                }

                string regErr = null;
                int newId = 0;
                s.Mutate(db =>
                {
                    if (FindCustomer(db, r.Username) != null) { regErr = "exists"; return; }
                    Customer c = new Customer();
                    c.Id = db.NextCustomerId++;
                    c.Username = r.Username.Trim();
                    c.PinSalt = Secrets.NewSalt();
                    c.PinHash = Secrets.PinHash(r.Pin, c.PinSalt);
                    c.PinPlain = r.Pin;
                    c.Role = "customer";
                    c.BalanceMinutes = 0;
                    c.Status = "active";
                    c.CreatedAt = Now();
                    db.Customers.Add(c);
                    newId = c.Id;
                });

                if (regErr == "exists")
                {
                    WriteJson(res, 200, Err("exists", "That username is already taken."));
                    return;
                }
                WriteJson(res, 200, new
                {
                    ok = true, id = newId, name = r.Username.Trim(), balanceMinutes = 0
                });
                return;
            }

            if (method == "POST" && path == "/api/status/claim-coins")
            {
                // Unclaimed coins dropped at the counter can be added to whichever
                // account is signed in on the board. Same move as the admin page's
                // assign action, with the figures the board needs for its receipt.
                CoinAssignReq r = Body<CoinAssignReq>(req);
                if (r == null || r.CustomerId <= 0)
                {
                    WriteJson(res, 200, Err("bad_request", "Log in first, then claim the coins."));
                    return;
                }
                int given = 0, count = 0, cents = 0, balance = 0;
                string claimErr = null;
                s.Mutate(db =>
                {
                    Customer c = db.Customers.FirstOrDefault(
                        x => x.Id == r.CustomerId && x.Status == "active");
                    if (c == null) { claimErr = "bad_customer"; return; }
                    long now = Now();
                    foreach (CoinEvent e in db.Coins)
                    {
                        if (e.CustomerId != 0) continue;
                        e.CustomerId = c.Id;
                        e.Note = "assigned";
                        count++;
                        cents += e.Centavos;
                        if (e.Minutes <= 0) continue;
                        c.BalanceMinutes += e.Minutes;
                        AddLedger(db, c.Id, e.Minutes, e.Centavos, "coin", e.Id, c.BalanceMinutes, now);
                        given += e.Minutes;
                    }
                    balance = c.BalanceMinutes;
                });
                if (claimErr != null)
                {
                    WriteJson(res, 200, Err(claimErr, "That account is not active."));
                    return;
                }
                WriteJson(res, 200, new
                {
                    ok = true, minutes = given, coins = count, centavos = cents,
                    balanceMinutes = balance
                });
                return;
            }

            if (method == "POST" && path == "/api/status/login")
            {
                LoginReq r = Body<LoginReq>(req);
                if (r == null) { WriteJson(res, 200, Err("bad_input", "Nothing sent.")); return; }
                string blocked = LoginBlocked(r.Username);
                if (blocked != null) { WriteJson(res, 429, Err("locked", blocked)); return; }

                Customer c = s.Read(db => FindCustomer(db, r.Username));
                bool good = c != null && c.Status == "active"
                    && Secrets.FixedEquals(Secrets.PinHash(r.Pin, c.PinSalt), c.PinHash);
                if (!good)
                {
                    LoginFailed(r.Username);
                    WriteJson(res, 200, Err("bad_login", "Invalid username or PIN."));
                    return;
                }
                LoginOk(r.Username);
                // Typed at the board: kept alive by the board's own account poll,
                // with no push countdown, so the counter owns the session until the
                // customer leaves and LOG OUT is pressed.
                SetBoardLogin(c.Id, c.Username, 0, "", BoardKeepAliveSeconds, false);
                WriteJson(res, 200, new
                {
                    ok = true, id = c.Id, name = c.Username, balanceMinutes = c.BalanceMinutes
                });
                return;
            }

            if (method == "POST" && path == "/api/status/logout")
            {
                // The counter let the customer go: release the coin slot too, so
                // the next person's money cannot land on the account that left.
                ClearBoardLogin(0);
                lock (CoinGate) { _arm = null; }
                WriteJson(res, 200, new { ok = true });
                return;
            }

            if (method == "GET" && path == "/api/status/account")
            {
                int id;
                long since;
                int.TryParse(req.QueryString["id"] ?? "", out id);
                long.TryParse(req.QueryString["since"] ?? "", out since);
                if (id <= 0) { WriteJson(res, 200, Err("bad_input", "No account.")); return; }

                Customer c = s.Read(db => db.Customers.FirstOrDefault(x => x.Id == id));
                if (c == null) { WriteJson(res, 200, Err("not_found", "No such account.")); return; }

                // The board polls its own account every 2 s; that is also how it says
                // "still at the counter" so the login cannot go stale on the server.
                // Only a coin restarts a kiosk's short INSERT COIN window - poking the
                // screen must not buy extra time on the coin slot.
                TouchBoardLogin(c.Id, c.Username);

                int cash = 0, coinMinutes = 0, drops = 0;
                s.Read(db =>
                {
                    foreach (CoinEvent e in db.Coins)
                    {
                        if (e.CustomerId != id || e.At < since) continue;
                        cash += e.Centavos; coinMinutes += e.Minutes; drops++;
                    }
                    return 0;
                });

                Config cfg2 = s.Read(db => db.Config);
                bool armed = false;
                int armLeft = 0;
                lock (CoinGate)
                {
                    if (_arm != null && _arm.Until >= Now() && _arm.CustomerId == id)
                    {
                        armed = true;
                        armLeft = (int)(_arm.Until - Now());
                    }
                }

                WriteJson(res, 200, new
                {
                    ok = true, id = c.Id, name = c.Username,
                    balanceMinutes = c.BalanceMinutes,
                    cashCentavos = cash, coinMinutes = coinMinutes, drops = drops,
                    armed = armed, armSecondsLeft = armLeft,
                    centavosPerMinute = cfg2.CentavosPerMinute
                });
                return;
            }

            if (method == "POST" && path == "/api/status/coin-arm")
            {
                CoinsArmReq r = Body<CoinsArmReq>(req);
                if (r == null || r.CustomerId <= 0)
                {
                    WriteJson(res, 200, Err("bad_customer", "No account selected."));
                    return;
                }
                bool exists = s.Read(db => db.Customers.Any(x => x.Id == r.CustomerId && x.Status == "active"));
                if (!exists) { WriteJson(res, 200, Err("bad_customer", "That account is not active.")); return; }

                long now = Now();
                int secs = s.Read(db => db.Config.CoinArmSeconds);
                if (secs <= 0) secs = 120;
                // The counter panel holds the slot for as long as the customer is
                // standing there, so ask for a longer window than a kiosk does.
                secs = Math.Min(900, secs * 3);

                // ...unless the login was pushed from a kiosk, which asked for its
                // own short insert window. Re-arming here must never stretch that.
                int pId; string pName, pPc; int pPcId, pLeft; bool pPushed;
                if (BoardLogin(out pId, out pName, out pPcId, out pPc, out pLeft, out pPushed)
                    && pPushed && pId == r.CustomerId)
                    secs = Math.Max(5, pLeft);

                string busyName = null;
                lock (CoinGate)
                {
                    // The counter is staffed, so whoever logs in there is the person
                    // standing at the slot: a newer login takes the slot over instead
                    // of being refused. Refusing used to leave the previous customer's
                    // stale arm in place for up to six minutes, and coins dropped by
                    // the new customer then landed silently on the old account.
                    _arm = new CoinArm();
                    _arm.CustomerId = r.CustomerId;
                    _arm.PcId = 0;          // counter, not a kiosk
                    _arm.Until = now + secs;
                }
                if (busyName != null)
                {
                    WriteJson(res, 200, Err("busy", "The coin slot is in use by " + busyName + "."));
                    return;
                }
                WriteJson(res, 200, new { ok = true, seconds = secs });
                return;
            }

            if (method == "POST" && path == "/api/status/coin-cancel")
            {
                lock (CoinGate) { _arm = null; }
                WriteJson(res, 200, new { ok = true });
                return;
            }

            if (method == "POST" && path == "/api/status/start")
            {
                BoardStartReq r = Body<BoardStartReq>(req);
                if (r == null || r.CustomerId <= 0 || r.PcId <= 0)
                {
                    WriteJson(res, 200, Err("bad_input", "Pick a PC and log in first."));
                    return;
                }

                string err = null;
                string errMsg = null;
                string pcName = "";
                Session sess = null;
                Dictionary<int, SignedIn> signedNow = SignedInSnapshot();
                s.Mutate(db =>
                {
                    Pc p = db.Pcs.FirstOrDefault(x => x.Id == r.PcId);
                    if (p == null) { err = "no_pc"; return; }
                    pcName = p.Name;
                    if (p.Status != "active") { err = "pc_disabled"; return; }

                    Customer c = db.Customers.FirstOrDefault(x => x.Id == r.CustomerId);
                    if (c == null || c.Status != "active") { err = "bad_customer"; return; }

                    long now = Now();
                    // Only a PC whose kiosk is actually talking can take a remote
                    // start; otherwise the money would sit in a session nobody runs.
                    if ((now - p.LastSeen) > 15) { err = "pc_offline"; return; }

                    // START cannot steal an account (1.0.7 rule). If this PC
                    // already has an account on its panel - put there by the
                    // counter, a kiosk login, or reported by the kiosk itself -
                    // refuse to start a different customer there. No minutes are
                    // deducted when it is refused; the board shows the reason.
                    int onPc = AssignedCustomer(p.Id);
                    if (onPc <= 0) onPc = p.AssignedCustomer;
                    if (onPc <= 0)
                    {
                        SignedIn si;
                        if (signedNow.TryGetValue(p.Id, out si) && si.CustomerId > 0)
                            onPc = si.CustomerId;
                    }
                    if (onPc > 0 && onPc != c.Id)
                    {
                        Customer occupant = db.Customers.FirstOrDefault(x => x.Id == onPc);
                        string occName = occupant == null ? "" : occupant.Username;
                        err = "pc_signed_in";
                        errMsg = occName.Length > 0
                            ? "That PC is signed in as " + occName + ". Log that account out first."
                            : "That PC already has an account signed in. Log it out first.";
                        return;
                    }

                    if (db.Sessions.Any(x => x.PcId == p.Id && (x.Status == "active" || x.Status == "pending")))
                    {
                        err = "pc_busy";
                        return;
                    }
                    if (db.Sessions.Any(x => x.CustomerId == c.Id && x.Status == "active"))
                    {
                        err = "in_use";
                        return;
                    }
                    int minutes = c.BalanceMinutes;
                    if (minutes < db.Config.MinMinutes) { err = "insufficient"; return; }

                    c.BalanceMinutes -= minutes;
                    sess = new Session();
                    sess.Id = "s_" + Secrets.Token().Substring(0, 12);
                    sess.PcId = p.Id;
                    sess.CustomerId = c.Id;
                    sess.StartedAt = now;
                    sess.LastSeen = now;
                    sess.PlannedMinutes = minutes;
                    sess.ActualSeconds = 0;
                    sess.Status = "pending";
                    db.Sessions.Add(sess);
                    AddLedger(db, c.Id, -minutes, 0, "session", sess.Id, c.BalanceMinutes, now);
                });

                if (err != null)
                {
                    WriteJson(res, 200, Err(err, errMsg != null ? errMsg
                        : err == "pc_offline" ? "That PC is offline. Wake it first."
                        : err == "pc_busy" ? "That PC is already in use."
                        : err == "in_use" ? "This account is already playing on another PC."
                        : err == "insufficient" ? "No time on this account yet. Insert coins first."
                        : err == "pc_disabled" ? "That PC is disabled."
                        : "Could not start."));
                    return;
                }

                lock (CoinGate) { _arm = null; }
                // Starting commits the money, so the short insert window no longer
                // applies: the counter keeps the login the normal way from here.
                int bId; string bName, bPc; int bPcId, bLeft; bool bPushed;
                if (BoardLogin(out bId, out bName, out bPcId, out bPc, out bLeft, out bPushed)
                    && bPushed && bId == r.CustomerId)
                    SetBoardLogin(bId, bName, 0, "", BoardKeepAliveSeconds, false);
                    // The kiosk's own account panel shows whoever the counter just put
                    // on this machine, and START there can play them for more. Written
                    // to MySQL too, so a server restart does not blank every panel.
                    s.Mutate(db =>
                    {
                        Pc p = db.Pcs.FirstOrDefault(x => x.Id == r.PcId);
                        AssignCustomer(p, r.CustomerId);
                    });
                WriteJson(res, 200, new
                {
                    ok = true, sessionId = sess.Id, minutes = sess.PlannedMinutes, pcName = pcName
                });
                return;
            }

            // Public admin account endpoints (no token yet).
            if (method == "GET" && path == "/api/admin/status")
            {
                bool has = s.Read(db => db.Customers.Any(c => c.Role == "admin" && c.Status == "active"));
                WriteJson(res, 200, new { ok = true, hasAdmin = has });
                return;
            }
            if (method == "POST" && path == "/api/admin/setup")
            {
                AdminLoginReq r = Body<AdminLoginReq>(req);
                if (r == null || !ValidUsername(r.Username) || !ValidPin(r.Pin))
                {
                    WriteJson(res, 200, Err("bad_input", "Username 3-20 chars, password 4-16 chars."));
                    return;
                }
                bool exists = s.Read(db => db.Customers.Any(c => c.Role == "admin"));
                if (exists)
                {
                    WriteJson(res, 200, Err("already_setup", "An admin account already exists. Log in instead."));
                    return;
                }
                s.Mutate(db =>
                {
                    Customer c = new Customer();
                    c.Id = db.NextCustomerId++;
                    c.Username = r.Username.Trim();
                    c.PinSalt = Secrets.NewSalt();
                    c.PinHash = Secrets.PinHash(r.Pin, c.PinSalt);
                    c.PinPlain = r.Pin;
                    c.Role = "admin";
                    c.BalanceMinutes = 0;
                    c.Status = "active";
                    c.CreatedAt = Now();
                    db.Customers.Add(c);
                });
                string token = s.Read(db => db.Config.AdminToken);
                WriteJson(res, 200, new { ok = true, adminToken = token, username = r.Username.Trim() });
                return;
            }
            if (method == "POST" && path == "/api/admin/login")
            {
                AdminLoginReq r = Body<AdminLoginReq>(req);
                Customer c = s.Read(db => db.Customers.FirstOrDefault(x =>
                    x.Role == "admin" && string.Equals(x.Username, (r == null ? "" : r.Username), StringComparison.OrdinalIgnoreCase)));
                bool good = c != null && c.Status == "active" && r != null &&
                    Secrets.FixedEquals(Secrets.PinHash(r.Pin, c.PinSalt), c.PinHash);
                if (!good)
                {
                    WriteJson(res, 200, Err("bad_login", "Wrong admin username or password."));
                    return;
                }
                string token = s.Read(db => db.Config.AdminToken);
                WriteJson(res, 200, new { ok = true, adminToken = token, username = c.Username });
                return;
            }

            if (path.StartsWith("/api/admin"))
            {
                if (!IsAdmin(s, req))
                {
                    WriteJson(res, 401, Err("unauthorized", "Bad admin token."));
                    return;
                }
                Admin(s, method, path.Substring("/api/admin".Length), req, res);
                return;
            }

            if (path.StartsWith("/api/agent"))
            {
                Pc pc = AuthPc(s, req);
                if (pc == null)
                {
                    WriteJson(res, 401, Err("unauthorized", "Bad or missing PC token."));
                    return;
                }
                Agent(s, pc, method, path.Substring("/api/agent".Length), req, res);
                return;
            }

            WriteJson(res, 404, Err("not_found", path));
        }

        private static bool IsAdmin(IStore s, HttpListenerRequest req)
        {
            string got = req.Headers["X-Admin-Token"];
            if (string.IsNullOrEmpty(got)) got = req.QueryString["token"];
            string want = s.Read(db => db.Config.AdminToken);
            return got != null && want != null && Secrets.FixedEquals(got, want);
        }

        private static Pc AuthPc(IStore s, HttpListenerRequest req)
        {
            string token = req.Headers["X-Pc-Token"];
            string mac = NormalizeMac(req.Headers["X-Pc-Mac"]);
            if (string.IsNullOrEmpty(token) && string.IsNullOrEmpty(mac)) return null;

            string hash = string.IsNullOrEmpty(token) ? "" : Secrets.Sha256Hex(token);
            return s.MutateR(db =>
            {
                Pc pc = null;

                // The address the PC was set up with comes first: there is no
                // shared secret to lose or copy to another machine, and on a
                // LAN the card address identifies the PC by itself.
                if (mac != null)
                {
                    pc = db.Pcs.FirstOrDefault(p => p.MacAddress == mac && p.Status != "retired");
                    if (pc == null)
                    {
                        // First time this machine shows up. A place is only
                        // waiting for a PC when the counter added a client and
                        // gave it no name; that entry is filled in here. A PC
                        // that is already set up (a name, a token, or nothing
                        // but a name) is never handed to a machine on its own:
                        // the shop uses "Set MAC" there. That is what keeps a
                        // second PC from slipping into another PC's place.
                        pc = db.Pcs.FirstOrDefault(p => p.Status != "retired" &&
                                        string.IsNullOrEmpty(p.MacAddress) &&
                                        string.IsNullOrEmpty(p.TokenHash) &&
                                        (p.Name == null || p.Name.Trim().Length == 0));
                        if (pc == null)
                        {
                            // A machine nobody registered yet. It gets its own
                            // entry, so every card that turns up is accounted
                            // for and the shop can see it before it is named.
                            pc = new Pc();
                            pc.Id = db.NextPcId++;
                            pc.Name = "PC-" + pc.Id.ToString("00");
                            db.Pcs.Add(pc);
                        }
                        pc.MacAddress = mac;
                        if (string.IsNullOrEmpty(pc.TokenHash))
                        {
                            // Keep the old token route working for this PC too.
                            pc.TokenPlain = Secrets.Token();
                            pc.TokenHash = Secrets.Sha256Hex(pc.TokenPlain);
                        }
                    }
                }
                else
                {
                    pc = db.Pcs.FirstOrDefault(p => p.TokenHash == hash);
                }

                if (pc != null) pc.LastSeen = Now();
                return pc;
            });
        }

        // ------------------------------------------------------------------ agent

        public class LoginReq { public string Username { get; set; } public string Pin { get; set; } }
        public class AdminLoginReq { public string Username { get; set; } public string Pin { get; set; } }
        public class StartReq { public string Username { get; set; } public string Pin { get; set; } public int Minutes { get; set; } }
        public class HeartbeatReq { public string SessionId { get; set; } public int ElapsedSeconds { get; set; } }
        public class EndReq { public string SessionId { get; set; } public int ElapsedSeconds { get; set; } public bool Failed { get; set; } public bool Refund { get; set; } }
        public class RedeemReq { public string Username { get; set; } public string Pin { get; set; } public string Code { get; set; } }
        public class CoinsArmReq { public int CustomerId { get; set; } }
        public class BoardStartReq { public int CustomerId { get; set; } public int PcId { get; set; } }
        public class ExtendReq { public string SessionId { get; set; } public int Minutes { get; set; } }
        public class RegisterReq { public string Username { get; set; } public string Pin { get; set; } }

        private static void Agent(IStore s, Pc pc, string method, string suffix,
                                  HttpListenerRequest req, HttpListenerResponse res)
        {
            switch (suffix)
            {
                case "/handshake":
                    {
                        Config cfg = s.Read(db => db.Config);
                        WriteJson(res, 200, new
                        {
                            ok = true,
                            serverTime = Now(),
                            pcId = pc.Id,
                            pcName = pc.Name,
                            centavosPerMinute = cfg.CentavosPerMinute,
                            minMinutes = cfg.MinMinutes,
                            maxMinutes = cfg.MaxMinutes,
                            allowRegister = cfg.AllowRegister,
                            idleShutdownSeconds = cfg.IdleShutdownSeconds,
                            muteOtherApps = cfg.MuteOtherApps
                        });
                        return;
                    }

                // Signing in on the PC itself. The kiosk's Login button sends the
                // same username and PIN the counter asks for, and the server puts
                // that account on this PC exactly as if the counter had done it.
                // It never starts a session: the customer still presses START.
                case "/pclogin":
                    {
                        if (s.Read(db => db.Sessions.Any(x => x.PcId == pc.Id && x.Status == "active")))
                        {
                            WriteJson(res, 200, Err("in_session",
                                "A session is already running on this PC."));
                            return;
                        }
                        LoginReq r = Body<LoginReq>(req);
                        string user = r == null || r.Username == null ? "" : r.Username.Trim();
                        string pin = r == null || r.Pin == null ? "" : r.Pin.Trim();
                        if (user.Length == 0 || pin.Length == 0)
                        {
                            WriteJson(res, 200, Err("bad_input", "Enter your username and PIN."));
                            return;
                        }
                        string blocked = LoginBlocked(user);
                        if (blocked != null) { WriteJson(res, 429, Err("locked", blocked)); return; }

                        Customer c = s.Read(db => FindCustomer(db, user));
                        bool good = c != null && c.Status == "active"
                            && Secrets.FixedEquals(Secrets.PinHash(pin, c.PinSalt), c.PinHash);
                        if (!good)
                        {
                            LoginFailed(user);
                            WriteJson(res, 200, Err("bad_login", "Invalid username or PIN."));
                            return;
                        }
                        LoginOk(user);
                        AssignCustomer(pc, c.Id);
                        WriteJson(res, 200, new
                        {
                            ok = true, id = c.Id, name = c.Username,
                            balanceMinutes = c.BalanceMinutes
                        });
                        return;
                    }

                case "/login":
                    {
                        CloseAllSessionsForPc(s, pc.Id);
                        LoginReq r = Body<LoginReq>(req);
                        string blocked = LoginBlocked(r.Username);
                        if (blocked != null) { WriteJson(res, 429, Err("locked", blocked)); return; }

                        Customer c = s.Read(db => FindCustomer(db, r.Username));
                        bool good = c != null && c.Status == "active"
                            && Secrets.FixedEquals(Secrets.PinHash(r.Pin, c.PinSalt), c.PinHash);
                        if (!good)
                        {
                            LoginFailed(r.Username);
                            WriteJson(res, 200, Err("bad_login", "Invalid username or PIN."));
                            return;
                        }
                        LoginOk(r.Username);
                        string adminToken = c.Role == "admin"
                            ? s.Read(db => db.Config.AdminToken) : "";
                        WriteJson(res, 200, new
                        {
                            ok = true, id = c.Id, name = c.Username, role = c.Role,
                            balanceMinutes = c.BalanceMinutes, adminToken = adminToken
                        });
                        return;
                    }

                case "/admin/login":
                    {
                        AdminLoginReq r = Body<AdminLoginReq>(req);
                        Config cfg = s.Read(db => db.Config);
                        string user = r == null || r.Username == null ? "" : r.Username.Trim();
                        string pin = r == null || r.Pin == null ? "" : r.Pin.Trim();

                        Customer c = s.Read(db => db.Customers.FirstOrDefault(x =>
                            x.Role == "admin" &&
                            string.Equals(x.Username, user, StringComparison.OrdinalIgnoreCase)));
                        bool good = c != null && c.Status == "active" &&
                            Secrets.FixedEquals(Secrets.PinHash(pin, c.PinSalt), c.PinHash);

                        // Backward compatibility with the old config PIN.
                        if (!good && string.Equals(user, "admin", StringComparison.OrdinalIgnoreCase) &&
                            Secrets.FixedEquals(pin, cfg.AgentAdminPin ?? ""))
                            good = true;

                        if (!good)
                        {
                            WriteJson(res, 200, Err("bad_admin", "Wrong admin username or password."));
                            return;
                        }
                        WriteJson(res, 200, new { ok = true, adminToken = cfg.AdminToken });
                        return;
                    }

                case "/start":
                    {
                        StartReq r = Body<StartReq>(req);
                        string blocked = LoginBlocked(r.Username);
                        if (blocked != null) { WriteJson(res, 429, Err("locked", blocked)); return; }

                        string err = null;
                        string inUsePc = null;
                        Session sess = null;
                        s.Mutate(db =>
                        {
                            Customer c = FindCustomer(db, r.Username);
                            if (c == null || c.Status != "active" ||
                                !Secrets.FixedEquals(Secrets.PinHash(r.Pin, c.PinSalt), c.PinHash))
                            {
                                err = "bad_login";
                                return;
                            }
                            Config cfg = db.Config;
                            // The agent always plays the whole balance, so do not cap it
                            // with MaxMinutes. The balance check below is the real limit.
                            if (r.Minutes < cfg.MinMinutes)
                            {
                                err = "bad_minutes";
                                return;
                            }
                            long now = Now();
                            // A session the counter queued for this PC but that was
                            // never claimed (kiosk closed) must not block a new one.
                            Session pend = db.Sessions.FirstOrDefault(x => x.PcId == pc.Id && x.Status == "pending");
                            if (pend != null) CloseSessionWithRefund(db, pend, now);
                            Session stale = db.Sessions.FirstOrDefault(x => x.PcId == pc.Id && x.Status == "active");
                            if (stale != null) CloseSessionWithRefund(db, stale, now);

                            Session other = db.Sessions.FirstOrDefault(x =>
                                x.CustomerId == c.Id && x.Status == "active" && x.PcId != pc.Id);
                            if (other != null)
                            {
                                if ((now - other.LastSeen) > 45)
                                {
                                    CloseSessionWithRefund(db, other, now);
                                }
                                else
                                {
                                    Pc op = db.Pcs.FirstOrDefault(x => x.Id == other.PcId);
                                    inUsePc = op != null ? op.Name : ("PC #" + other.PcId);
                                    err = "in_use";
                                    return;
                                }
                            }

                            if (c.BalanceMinutes < r.Minutes)
                            {
                                err = "insufficient";
                                return;
                            }

                            c.BalanceMinutes -= r.Minutes;
                            sess = new Session();
                            sess.Id = "s_" + Secrets.Token().Substring(0, 12);
                            sess.PcId = pc.Id;
                            sess.CustomerId = c.Id;
                            sess.StartedAt = now;
                            sess.LastSeen = now;
                            sess.PlannedMinutes = r.Minutes;
                            sess.ActualSeconds = 0;
                            sess.Status = "active";
                            db.Sessions.Add(sess);
                            AddLedger(db, c.Id, -r.Minutes, 0, "session", sess.Id, c.BalanceMinutes, now);
                        });

                        if (err != null)
                        {
                            if (err == "bad_login") LoginFailed(r.Username); else LoginOk(r.Username);
                            WriteJson(res, 200, Err(err, err == "insufficient"
                                ? "Not enough minutes on this account."
                                : err == "bad_minutes" ? "Requested time is out of range."
                                : err == "in_use" ? "This account is already playing on " + inUsePc + "."
                                : "Invalid username or PIN."));
                            return;
                        }
                        LoginOk(r.Username);
                        WriteJson(res, 200, new
                        {
                            ok = true,
                            sessionId = sess.Id,
                            minutes = sess.PlannedMinutes,
                            endsAt = sess.StartedAt + sess.PlannedMinutes * 60
                        });
                        return;
                    }

                case "/register":
                    {
                        RegisterReq r = Body<RegisterReq>(req);
                        Config cfg = s.Read(db => db.Config);
                        if (!cfg.AllowRegister)
                        {
                            WriteJson(res, 200, Err("closed",
                                "Self-registration is turned off. Please ask the staff to create your account."));
                            return;
                        }
                        if (!ValidUsername(r == null ? null : r.Username))
                        {
                            WriteJson(res, 200, Err("bad_username",
                                "Username must be 3-20 characters: letters, numbers, . _ -"));
                            return;
                        }
                        if (!ValidPin(r.Pin))
                        {
                            WriteJson(res, 200, Err("bad_pin",
                                "PIN must be 4-16 characters: letters, numbers or symbols, no spaces."));
                            return;
                        }

                        string err = null;
                        int id = 0;
                        s.Mutate(db =>
                        {
                            if (FindCustomer(db, r.Username) != null) { err = "exists"; return; }
                            Customer c = new Customer();
                            c.Id = db.NextCustomerId++;
                            c.Username = r.Username.Trim();
                            c.PinSalt = Secrets.NewSalt();
                            c.PinHash = Secrets.PinHash(r.Pin, c.PinSalt);
                            c.PinPlain = r.Pin;
                            c.Role = "customer";
                            c.BalanceMinutes = 0;
                            c.Status = "active";
                            c.CreatedAt = Now();
                            db.Customers.Add(c);
                            id = c.Id;
                        });

                        if (err == "exists")
                        {
                            WriteJson(res, 200, Err("exists", "That username is already taken."));
                            return;
                        }
                        WriteJson(res, 200, new { ok = true, id = id, name = r.Username.Trim(), balanceMinutes = 0 });
                        return;
                    }

                case "/coins/arm":
                    {
                        // The kiosk has a logged-in customer and is asking for the
                        // slot. Refused if someone else is already dropping money,
                        // so two customers can never fight over one acceptor.
                        CoinsArmReq r = Body<CoinsArmReq>(req);
                        int cust = r != null && r.CustomerId > 0
                            ? r.CustomerId
                            : s.Read(db =>
                            {
                                Session live = db.Sessions.FirstOrDefault(
                                    x => x.PcId == pc.Id && x.Status == "active");
                                return live == null ? 0 : live.CustomerId;
                            });
                        if (cust <= 0)
                        {
                            WriteJson(res, 200, Err("not_logged_in", "Log in first, then insert coins."));
                            return;
                        }
                        bool exists = s.Read(db => db.Customers.Any(x => x.Id == cust && x.Status == "active"));
                        if (!exists)
                        {
                            WriteJson(res, 200, Err("bad_customer", "That account is not active."));
                            return;
                        }
                        long now = Now();
                        int secs = s.Read(db => db.Config.CoinArmSeconds);
                        if (secs <= 0) secs = 120;
                        string busyName = null;
                        lock (CoinGate)
                        {
                            if (_arm != null && _arm.Until >= now && _arm.CustomerId != cust)
                            {
                                busyName = s.Read(db =>
                                {
                                    Customer c = db.Customers.FirstOrDefault(x => x.Id == _arm.CustomerId);
                                    return c == null ? "another customer" : c.Username;
                                });
                            }
                            else
                            {
                                _arm = new CoinArm();
                                _arm.CustomerId = cust;
                                _arm.PcId = pc.Id;
                                _arm.Until = now + secs;
                            }
                        }
                        if (busyName != null)
                        {
                            WriteJson(res, 200, Err("busy",
                                "The coin slot is in use by " + busyName + ". Please wait a moment."));
                            return;
                        }
                        WriteJson(res, 200, new { ok = true, seconds = secs });
                        return;
                    }

                case "/coins/cancel":
                    {
                        lock (CoinGate) { _arm = null; }
                        WriteJson(res, 200, new { ok = true });
                        return;
                    }

                case "/extend":
                    {
                        // Coins dropped during play: the money already landed on the
                        // account, so move that much of the balance into the running
                        // session instead of making the customer stop and restart.
                        ExtendReq r = Body<ExtendReq>(req);
                        int added = 0;
                        string why = null;
                        int want = r == null ? 0 : r.Minutes;
                        if (want <= 0) want = int.MaxValue;
                        s.Mutate(db =>
                        {
                            Session sess = db.Sessions.FirstOrDefault(x => x.Id == r.SessionId &&
                                                        x.PcId == pc.Id && x.Status == "active");
                            if (sess == null) { why = "no_session"; return; }
                            Customer c = db.Customers.FirstOrDefault(x => x.Id == sess.CustomerId);
                            if (c == null) { why = "no_customer"; return; }
                            int mins = Math.Min(want, c.BalanceMinutes);
                            if (mins <= 0) { why = "no_balance"; return; }
                            c.BalanceMinutes -= mins;
                            sess.PlannedMinutes += mins;
                            sess.LastSeen = Now();
                            AddLedger(db, c.Id, -mins, 0, "session", sess.Id, c.BalanceMinutes, Now());
                            added = mins;
                        });
                        if (why != null)
                        {
                            WriteJson(res, 200, Err(why, why == "no_balance"
                                ? "No paid time left to add." : "That session is no longer running."));
                            return;
                        }
                        WriteJson(res, 200, new { ok = true, minutes = added });
                        return;
                    }

                case "/command":
                    {
                        SweepStaleSessions(s, pc.Id);
                        // The agent tells us which session it is running, so this
                        // 2-second poll can keep that session's clock honest.
                        // Without it a customer could play 25 seconds, end the
                        // kiosk in Task Manager and be refunded the whole
                        // session, because the only other heartbeat is a minute
                        // apart. The id is also what proves the poll belongs to
                        // the running session: a restarted kiosk sends none, so a
                        // dead session still goes stale and gets closed.
                        string sid = req.QueryString["sid"] ?? "";
                        // Who is on this kiosk's account screen right now. The
                        // counter uses it to refuse a start on the wrong PC.
                        int whoId = 0;
                        int.TryParse(req.QueryString["who"] ?? "", out whoId);
                        if (whoId > 0)
                        {
                            string whoName = s.Read(db =>
                            {
                                Customer c = db.Customers.FirstOrDefault(x => x.Id == whoId);
                                return c == null ? "" : c.Username;
                            });
                            RememberSignedIn(pc.Id, whoName.Length > 0 ? whoId : 0, whoName);
                        }
                        else RememberSignedIn(pc.Id, 0, "");
                        // The counter panel can start play on this PC. A queued
                        // session is claimed here, once, and its clock starts now
                        // (not when the customer pressed START) so the customer is
                        // never charged for the walk to the seat.
                        object remote = s.MutateR<object>(db =>
                        {
                            Session pend = db.Sessions
                                .Where(x => x.PcId == pc.Id && x.Status == "pending")
                                .OrderByDescending(x => x.StartedAt)
                                .FirstOrDefault();
                            if (pend == null) return null;
                            long t = Now();
                            pend.Status = "active";
                            pend.StartedAt = t;
                            pend.LastSeen = t;
                            pend.ActualSeconds = 0;
                            Customer c = db.Customers.FirstOrDefault(x => x.Id == pend.CustomerId);
                            return new
                            {
                                sessionId = pend.Id,
                                minutes = pend.PlannedMinutes,
                                customerId = pend.CustomerId,
                                username = c == null ? "" : c.Username
                            };
                        });
                        string cmd = s.MutateR(db =>
                        {
                            Pc p = db.Pcs.FirstOrDefault(x => x.Id == pc.Id);
                            if (p == null) return "";

                            if (!string.IsNullOrEmpty(sid))
                            {
                                Session live = db.Sessions.FirstOrDefault(
                                    x => x.Id == sid && x.PcId == pc.Id && x.Status == "active");
                                if (live != null)
                                {
                                    long now = Now();
                                    live.LastSeen = now;
                                    int el = (int)(now - live.StartedAt);
                                    if (el > live.ActualSeconds) live.ActualSeconds = el;
                                }
                            }

                            if (string.IsNullOrEmpty(p.PendingCommand)) return "";
                            string c = p.PendingCommand;
                            p.PendingCommand = "";
                            return c;
                        });
                        bool watch = s.Read(db =>
                        {
                            Pc p = db.Pcs.FirstOrDefault(x => x.Id == pc.Id);
                            return p != null && p.ScreenWatch;
                        });
                        // Who the counter put on this PC, if anyone. Sent as a small
                        // object so the kiosk can name the account and show its balance.
                        int assignedId = AssignedCustomer(pc.Id);
                        object accountInfo = null;
                        if (assignedId > 0)
                        {
                            Customer ac = s.Read(db => db.Customers.FirstOrDefault(x => x.Id == assignedId));
                            if (ac != null && ac.Status == "active")
                                accountInfo = new
                                {
                                    id = ac.Id,
                                    name = ac.Username,
                                    balanceMinutes = ac.BalanceMinutes
                                };
                            else
                            {
                                // The account went away (disabled/deleted): forget it
                                // here and in the database, not just in memory.
                                s.Mutate(db =>
                                {
                                    Pc p2 = db.Pcs.FirstOrDefault(x => x.Id == pc.Id);
                                    AssignCustomer(p2, 0);
                                });
                            }
                        }
                        if (watch)
                        {
                            long at = 0;
                            lock (ScreenGate) { ScreenFetchedAt.TryGetValue(pc.Id, out at); }
                            if (at == 0 || (Now() - at) > 20) watch = false;
                        }
                        // The shop switches ride along on this 2 s poll so a client
                        // picks up a change (or its first real value, when it started
                        // while the server was down) without waiting for a restart.
                        Config cfg = s.Read(db => db.Config);
                        int armCust = 0;
                        object coinState;
                        lock (CoinGate)
                        {
                            bool armed = _arm != null && _arm.Until >= Now() && _arm.PcId == pc.Id;
                            if (armed) armCust = _arm.CustomerId;
                            coinState = new
                            {
                                enabled = cfg.CoinEnabled,
                                armed = armed,
                                customerId = armCust,
                                secondsLeft = armed ? (int)(_arm.Until - Now()) : 0,
                                pulses = armed ? _arm.Pulses : 0,
                                centavos = armed ? _arm.Centavos : 0,
                                minutes = armed ? _arm.Minutes : 0,
                                balance = 0
                            };
                        }
                        // Coins land on the server instantly, so the kiosk reads the
                        // account's real balance from this poll instead of guessing.
                        if (armCust > 0)
                        {
                            int bal = s.Read(db => db.Customers.Where(c => c.Id == armCust)
                                                                .Select(c => c.BalanceMinutes).FirstOrDefault());
                            coinState = new
                            {
                                enabled = cfg.CoinEnabled,
                                armed = true,
                                customerId = armCust,
                                secondsLeft = 0,
                                pulses = 0,
                                centavos = 0,
                                minutes = 0,
                                balance = bal
                            };
                            lock (CoinGate)
                            {
                                if (_arm != null && _arm.CustomerId == armCust)
                                    coinState = new
                                    {
                                        enabled = cfg.CoinEnabled,
                                        armed = true,
                                        customerId = armCust,
                                        secondsLeft = (int)(_arm.Until - Now()),
                                        pulses = _arm.Pulses,
                                        centavos = _arm.Centavos,
                                        minutes = _arm.Minutes,
                                        balance = bal
                                    };
                            }
                        }
                        WriteJson(res, 200, new
                        {
                            command = cmd,
                            watch = watch,
                            name = pc.Name,
                            idleShutdownSeconds = cfg.IdleShutdownSeconds,
                            panelLogoutSeconds = cfg.PanelLogoutSeconds,
                            allowRegister = cfg.AllowRegister,
                            muteOtherApps = cfg.MuteOtherApps,
                            coin = coinState,
                            remote = remote,
                            // The account this PC is meant to show. The kiosk has no
                            // login: the counter puts a customer here, and the panel
                            // shows their balance and lets them press START.
                            account = accountInfo
                        });
                        return;
                    }

                case "/screen":
                    {
                        ScreenReq r = Body<ScreenReq>(req);
                        if (r == null || string.IsNullOrEmpty(r.Jpeg))
                        {
                            WriteJson(res, 200, Err("bad_frame", "No image data."));
                            return;
                        }
                        byte[] jpg;
                        try { jpg = Convert.FromBase64String(r.Jpeg); }
                        catch
                        {
                            WriteJson(res, 200, Err("bad_frame", "Invalid base64 image."));
                            return;
                        }
                        if (jpg.Length > 4 * 1024 * 1024)
                        {
                            WriteJson(res, 200, Err("too_large", "Frame too large."));
                            return;
                        }
                        lock (ScreenGate) { Screens[pc.Id] = jpg; ScreenAt[pc.Id] = ++ScreenSeq; }
                        WriteJson(res, 200, new { ok = true });
                        return;
                    }

                case "/heartbeat":
                    {
                        HeartbeatReq r = Body<HeartbeatReq>(req);
                        s.Mutate(db =>
                        {
                            Session sess = db.Sessions.FirstOrDefault(x => x.Id == r.SessionId && x.PcId == pc.Id);
                            if (sess != null && sess.Status == "active")
                            {
                                sess.LastSeen = Now();
                                if (r.ElapsedSeconds > sess.ActualSeconds) sess.ActualSeconds = r.ElapsedSeconds;
                            }
                        });
                        WriteJson(res, 200, new { ok = true });
                        return;
                    }

                case "/end":
                    {
                        EndReq r = Body<EndReq>(req);
                        s.Mutate(db =>
                        {
                            Session sess = db.Sessions.FirstOrDefault(x => x.Id == r.SessionId && x.PcId == pc.Id);
                            if (sess == null || sess.Status != "active") return;

                            sess.Status = "closed";
                            sess.LastSeen = Now();
                            if (r.ElapsedSeconds > sess.ActualSeconds) sess.ActualSeconds = r.ElapsedSeconds;

                            if (r.Failed || r.Refund || db.Config.RefundUnused)
                            {
                                int used = (int)Math.Ceiling(sess.ActualSeconds / 60.0);
                                int refund = sess.PlannedMinutes - Math.Min(sess.PlannedMinutes, used);
                                if (refund > 0)
                                {
                                    Customer c = db.Customers.FirstOrDefault(x => x.Id == sess.CustomerId);
                                    if (c != null)
                                    {
                                        c.BalanceMinutes += refund;
                                        AddLedger(db, c.Id, refund, 0,
                                            r.Failed ? "refund" : "refund_unused",
                                            sess.Id, c.BalanceMinutes, Now());
                                    }
                                }
                            }
                        });
                        WriteJson(res, 200, new { ok = true });
                        return;
                    }

                case "/mystart":
                    {
                        // The kiosk's own START, with no PIN: the account is the one
                        // the counter put on this PC, and the caller has already proved
                        // it is that machine by sending its X-Pc-Token.
                        int custId = AssignedCustomer(pc.Id);
                        if (custId <= 0)
                        {
                            WriteJson(res, 200, Err("no_account",
                                "No account on this PC yet. Log in and press START at the counter."));
                            return;
                        }

                        string err = null;
                        Session sess = null;
                        s.Mutate(db =>
                        {
                            Customer c = db.Customers.FirstOrDefault(x => x.Id == custId);
                            if (c == null || c.Status != "active") { err = "bad_customer"; return; }
                            Config cfg = db.Config;
                            long now = Now();

                            // A session the counter queued for this PC but that was
                            // never claimed, or one the kiosk lost track of, must not
                            // block a fresh start.
                            Session pend = db.Sessions.FirstOrDefault(x => x.PcId == pc.Id && x.Status == "pending");
                            if (pend != null) CloseSessionWithRefund(db, pend, now);
                            Session stale = db.Sessions.FirstOrDefault(x => x.PcId == pc.Id && x.Status == "active");
                            if (stale != null) CloseSessionWithRefund(db, stale, now);

                            int minutes = c.BalanceMinutes;
                            if (minutes < cfg.MinMinutes) { err = "insufficient"; return; }

                            c.BalanceMinutes -= minutes;
                            sess = new Session();
                            sess.Id = "s_" + Secrets.Token().Substring(0, 12);
                            sess.PcId = pc.Id;
                            sess.CustomerId = c.Id;
                            sess.StartedAt = now;
                            sess.LastSeen = now;
                            sess.PlannedMinutes = minutes;
                            sess.ActualSeconds = 0;
                            sess.Status = "active";
                            db.Sessions.Add(sess);
                            AddLedger(db, c.Id, -minutes, 0, "session", sess.Id, c.BalanceMinutes, now);
                        });

                        if (err != null)
                        {
                            WriteJson(res, 200, Err(err, err == "insufficient"
                                ? "No time on this account. Add money at the counter."
                                : "Could not start."));
                            return;
                        }
                        WriteJson(res, 200, new
                        {
                            ok = true,
                            sessionId = sess.Id,
                            minutes = sess.PlannedMinutes,
                            customer = s.Read(db => db.Customers.Where(c => c.Id == custId)
                                                              .Select(c => c.Username).FirstOrDefault() ?? "")
                        });
                        return;
                    }

                case "/insertcoin":
                    {
                        // INSERT COIN on the kiosk. It signs this PC's account in on
                        // the counter board and holds the coin slot for the short
                        // insert window, so the money dropped at the counter lands on
                        // this account without anybody typing a username there.
                        // Refused when somebody else is signed in at the counter: two
                        // accounts must never share one drop.
                        int custId = AssignedCustomer(pc.Id);
                        if (custId <= 0)
                        {
                            WriteJson(res, 200, Err("no_account",
                                "Sign in at the counter first, then press INSERT COIN."));
                            return;
                        }

                        Customer c = s.Read(db => db.Customers.FirstOrDefault(x => x.Id == custId));
                        if (c == null || c.Status != "active")
                        {
                            WriteJson(res, 200, Err("bad_customer", "That account is not active."));
                            return;
                        }

                        int bId; string bName, bPc; int bPcId, bLeft; bool bPushed;
                        if (BoardLogin(out bId, out bName, out bPcId, out bPc, out bLeft, out bPushed)
                            && bId != custId)
                        {
                            WriteJson(res, 200, Err("board_busy",
                                (string.IsNullOrEmpty(bName) ? "Another account" : bName)
                                + " is signed in at the counter. Ask the staff to press LOG OUT there first."));
                            return;
                        }

                        int secs = s.Read(db => db.Config.CoinInsertSeconds);
                        if (secs <= 0) secs = 30;
                        if (secs < 5) secs = 5;
                        if (secs > 600) secs = 600;

                        // 1.0.8 rule: INSERT COIN is refused while the coin slot
                        // is already waiting for a different customer's coins.
                        // Otherwise the first customer's open window would be
                        // silently stolen and their coins would land on the
                        // account that pressed the button last.
                        int holder = 0;
                        lock (CoinGate)
                        {
                            if (_arm != null && _arm.Until >= Now() && _arm.CustomerId != c.Id)
                                holder = _arm.CustomerId;
                        }
                        if (holder > 0)
                        {
                            string busyName = s.Read(db =>
                            {
                                Customer h = db.Customers.FirstOrDefault(x => x.Id == holder);
                                return h == null ? "" : h.Username;
                            });
                            WriteJson(res, 200, Err("busy",
                                "The coin slot is in use by "
                                + (busyName.Length > 0 ? busyName : "another customer")
                                + ". Please wait a moment."));
                            return;
                        }

                        SetBoardLogin(c.Id, c.Username, pc.Id, pc.Name, secs, true);
                        lock (CoinGate)
                        {
                            _arm = new CoinArm();
                            _arm.CustomerId = c.Id;
                            _arm.PcId = pc.Id;
                            _arm.Until = Now() + secs;
                        }

                        WriteJson(res, 200, new
                        {
                            ok = true, id = c.Id, name = c.Username,
                            balanceMinutes = c.BalanceMinutes, seconds = secs
                        });
                        return;
                    }

                case "/dismiss":
                    {
                        // Log out on the kiosk: forget which account this PC was
                        // showing, so the next person sees an empty panel.
                        AssignCustomer(pc, 0);
                        s.Mutate(db =>
                        {
                            Pc p = db.Pcs.FirstOrDefault(x => x.Id == pc.Id);
                            AssignCustomer(p, 0);
                        });
                        WriteJson(res, 200, new { ok = true });
                        return;
                    }

                case "/voucher":
                    {
                        RedeemReq r = Body<RedeemReq>(req);
                        string err = null;
                        int mins = 0;
                        s.Mutate(db =>
                        {
                            Customer c = FindCustomer(db, r.Username);
                            if (c == null || c.Status != "active" ||
                                !Secrets.FixedEquals(Secrets.PinHash(r.Pin, c.PinSalt), c.PinHash))
                            {
                                err = "bad_login";
                                return;
                            }
                            string code = NormalizeCode(r.Code);
                            Voucher v = db.Vouchers.FirstOrDefault(x => x.Code == code && x.Status == "active");
                            if (v == null) { err = "bad_voucher"; return; }
                            if (v.ExpiresAt > 0 && v.ExpiresAt < Now())
                            {
                                v.Status = "expired";
                                err = "expired";
                                return;
                            }
                            v.Status = "redeemed";
                            v.RedeemedAt = Now();
                            v.RedeemedBy = c.Id;
                            c.BalanceMinutes += v.Minutes;
                            mins = v.Minutes;
                            AddLedger(db, c.Id, v.Minutes, v.ValueCentavos, "voucher", v.Code, c.BalanceMinutes, Now());
                        });

                        if (err != null)
                        {
                            WriteJson(res, 200, Err(err,
                                err == "expired" ? "That voucher has expired."
                                : err == "bad_voucher" ? "Voucher not found or already used."
                                : "Invalid username or PIN."));
                            return;
                        }
                        WriteJson(res, 200, new { ok = true, minutes = mins });
                        return;
                    }
            }
            WriteJson(res, 404, Err("not_found", suffix));
        }

        // ------------------------------------------------------------------ admin

        public class NameReq { public string Name { get; set; } }
        public class IdReq { public int Id { get; set; } }
        public class CustomerReq { public string Username { get; set; } public string Pin { get; set; } public int Minutes { get; set; } }
        public class TopupReq { public int Id { get; set; } public int Minutes { get; set; } public int Centavos { get; set; } }
        public class ResetPinReq { public int Id { get; set; } public string Pin { get; set; } }
        public class StatusReq { public int Id { get; set; } public string Status { get; set; } }
        public class RoleReq { public int Id { get; set; } public string Role { get; set; } }
        public class PcMacReq { public int Id { get; set; } public string Mac { get; set; } }
        public class PcCmdReq { public int Id { get; set; } public string Command { get; set; } }
        public class PcWatchReq { public int Id { get; set; } public bool On { get; set; } }
        public class ScreenReq { public string Jpeg { get; set; } }
        public class WakeReq { public int Id { get; set; } }
        public class BatchReq { public int Count { get; set; } public int Minutes { get; set; } public int ValueCentavos { get; set; } public int Days { get; set; } public string Batch { get; set; } }
        public class CodeReq { public string Code { get; set; } }
        public class VoucherStatusReq { public string Code { get; set; } public string Status { get; set; } }
        public class CodesReq { public string[] Codes { get; set; } public string Status { get; set; } }
        public class ConfigReq
        {
            public int CentavosPerMinute { get; set; }
            public int MinMinutes { get; set; }
            public int MaxMinutes { get; set; }
            public bool RefundUnused { get; set; }
            public bool? AllowRegister { get; set; }
            public int? IdleShutdownSeconds { get; set; }
            public int? PanelLogoutSeconds { get; set; }
            public bool? MuteOtherApps { get; set; }
        }

        public class CoinSetReq
        {
            public bool? Enabled { get; set; }
            public int? PulseCentavos { get; set; }
            public int? ArmSeconds { get; set; }
            public int? InsertSeconds { get; set; }
            public string ComPort { get; set; }
        }
        public class CoinSimReq { public int Pulses { get; set; } }
        public class CoinAssignReq { public int CustomerId { get; set; } public string[] Ids { get; set; } }

        private static void Admin(IStore s, string method, string suffix,
                                  HttpListenerRequest req, HttpListenerResponse res)
        {
            string route = method + " " + suffix;

            switch (route)
            {
                case "GET /pcs":
                    {
                        long now = Now();
                        List<object> list = s.Read(db => db.Pcs.Select(p => (object)new
                        {
                            id = p.Id, name = p.Name, status = p.Status,
                            tokenPlain = p.TokenPlain, macAddress = p.MacAddress,
                            lastSeen = p.LastSeen, online = (now - p.LastSeen) < 10
                        }).ToList());
                        WriteJson(res, 200, new { ok = true, pcs = list });
                        return;
                    }

                case "POST /pcs":
                    {
                        NameReq r = Body<NameReq>(req);
                        if (r == null || string.IsNullOrEmpty(r.Name) || r.Name.Trim().Length == 0)
                        {
                            WriteJson(res, 200, Err("bad_name", "PC name is required."));
                            return;
                        }
                        int id = 0;
                        s.Mutate(db =>
                        {
                            Pc p = new Pc();
                            p.Id = db.NextPcId++;
                            p.Name = r.Name.Trim();
                            // No token any more: the PC is recognised by the
                            // address of its network card when it first calls.
                            p.TokenHash = "";
                            p.TokenPlain = "";
                            p.Status = "active";
                            p.LastSeen = 0;
                            db.Pcs.Add(p);
                            id = p.Id;
                        });
                        WriteJson(res, 200, new { ok = true, id = id });
                        return;
                    }

                case "POST /pcs/mac":
                    {
                        PcMacReq r = Body<PcMacReq>(req);
                        string mac = NormalizeMac(r == null ? null : r.Mac);
                        if (mac == null)
                        {
                            WriteJson(res, 200, Err("bad_mac", "Use AA:BB:CC:DD:EE:FF."));
                            return;
                        }
                        bool ok = s.MutateR(db =>
                        {
                            Pc p = db.Pcs.FirstOrDefault(x => x.Id == r.Id);
                            if (p == null) return false;
                            p.MacAddress = mac;
                            return true;
                        });
                        WriteJson(res, 200, ok ? (object)new { ok = true } : Err("not_found", "No such PC."));
                        return;
                    }

                case "GET /stream":
                    {
                        int id = (int)ParseLong(req.QueryString["id"], 0);
                        res.StatusCode = 200;
                        res.ContentType = "multipart/x-mixed-replace; boundary=frame";
                        res.Headers["Cache-Control"] = "no-store";
                        res.Headers["Pragma"] = "no-cache";
                        res.SendChunked = true;

                        byte[] boundary = Encoding.ASCII.GetBytes("--frame\r\nContent-Type: image/jpeg\r\n");
                        byte[] crlf = Encoding.ASCII.GetBytes("\r\n");
                        long last = 0;
                        DateTime stopAt = DateTime.UtcNow.AddHours(1);

                        try
                        {
                            while (DateTime.UtcNow < stopAt)
                            {
                                byte[] jpg;
                                long at;
                                lock (ScreenGate)
                                {
                                    Screens.TryGetValue(id, out jpg);
                                    ScreenAt.TryGetValue(id, out at);
                                    ScreenFetchedAt[id] = Now();
                                }

                                if (jpg != null && at != last)
                                {
                                    last = at;
                                    byte[] len = Encoding.ASCII.GetBytes("Content-Length: " + jpg.Length + "\r\n\r\n");
                                    res.OutputStream.Write(boundary, 0, boundary.Length);
                                    res.OutputStream.Write(len, 0, len.Length);
                                    res.OutputStream.Write(jpg, 0, jpg.Length);
                                    res.OutputStream.Write(crlf, 0, crlf.Length);
                                    res.OutputStream.Flush();
                                }
                                Thread.Sleep(40);
                            }
                        }
                        catch { }
                        return;
                    }

                case "GET /screen":
                    {
                        int id = (int)ParseLong(req.QueryString["id"], 0);
                        byte[] jpg;
                        lock (ScreenGate)
                        {
                            Screens.TryGetValue(id, out jpg);
                            ScreenFetchedAt[id] = Now();
                        }
                        if (jpg == null)
                        {
                            WriteJson(res, 404, Err("no_frame", "No screen frame yet."));
                            return;
                        }
                        res.StatusCode = 200;
                        res.ContentType = "image/jpeg";
                        res.Headers["Cache-Control"] = "no-store";
                        res.ContentLength64 = jpg.Length;
                        res.OutputStream.Write(jpg, 0, jpg.Length);
                        return;
                    }

                case "POST /pcs/watch":
                    {
                        PcWatchReq r = Body<PcWatchReq>(req);
                        long now = Now();
                        string result = s.MutateR(db =>
                        {
                            Pc p = db.Pcs.FirstOrDefault(x => x.Id == (r == null ? 0 : r.Id));
                            if (p == null) return "not_found";
                            if (r.On && (now - p.LastSeen) >= 10) return "offline";
                            p.ScreenWatch = r.On;
                            return "ok";
                        });
                        lock (ScreenGate)
                        {
                            if (r != null && r.On) ScreenFetchedAt[r.Id] = Now();
                            else if (r != null) { ScreenFetchedAt.Remove(r.Id); Screens.Remove(r.Id); }
                        }
                        if (result == "ok")
                            WriteJson(res, 200, new { ok = true, watching = r != null && r.On });
                        else if (result == "offline")
                            WriteJson(res, 200, Err("offline", "PC is offline."));
                        else
                            WriteJson(res, 200, Err("not_found", "No such PC."));
                        return;
                    }

                case "POST /pcs/command":
                    {
                        PcCmdReq r = Body<PcCmdReq>(req);
                        string cmd = (r == null || r.Command == null ? "" : r.Command.Trim().ToLowerInvariant());
                        if (cmd != "shutdown" && cmd != "restart")
                        {
                            WriteJson(res, 200, Err("bad_command", "Command must be shutdown or restart."));
                            return;
                        }
                        long now = Now();
                        string result = s.MutateR(db =>
                        {
                            Pc p = db.Pcs.FirstOrDefault(x => x.Id == r.Id);
                            if (p == null) return "not_found";
                            if ((now - p.LastSeen) >= 10) return "offline";
                            p.PendingCommand = cmd;
                            return "ok";
                        });
                        if (result == "ok")
                            WriteJson(res, 200, new { ok = true });
                        else if (result == "offline")
                            WriteJson(res, 200, Err("offline", "PC is offline."));
                        else
                            WriteJson(res, 200, Err("not_found", "No such PC."));
                        return;
                    }

                case "POST /pcs/wake":
                    {
                        WakeReq r = Body<WakeReq>(req);
                        Pc p = s.Read(db => db.Pcs.FirstOrDefault(x => x.Id == r.Id));
                        if (p == null) { WriteJson(res, 200, Err("not_found", "No such PC.")); return; }
                        if (string.IsNullOrEmpty(p.MacAddress))
                        {
                            WriteJson(res, 200, Err("no_mac", "No MAC address saved for this PC."));
                            return;
                        }
                        bool sent = SendWol(p.MacAddress);
                        WriteJson(res, 200, sent ? (object)new { ok = true } : Err("bad_mac", "Invalid MAC address."));
                        return;
                    }

                case "POST /pcs/rotate":
                    {
                        IdReq r = Body<IdReq>(req);
                        string token = Secrets.Token();
                        string hash = Secrets.Sha256Hex(token);
                        bool found = s.MutateR(db =>
                        {
                            Pc p = db.Pcs.FirstOrDefault(x => x.Id == r.Id);
                            if (p == null) return false;
                            p.TokenHash = hash;
                            p.TokenPlain = token;
                            return true;
                        });
                        if (!found) { WriteJson(res, 200, Err("not_found", "No such PC.")); return; }
                        WriteJson(res, 200, new { ok = true, token = token });
                        return;
                    }

                case "POST /pcs/delete":
                    {
                        IdReq r = Body<IdReq>(req);
                        s.Mutate(db => { db.Pcs.RemoveAll(x => x.Id == r.Id); });
                        WriteJson(res, 200, new { ok = true });
                        return;
                    }

                case "GET /customers":
                    {
                        List<object> list = s.Read(db => db.Customers.Select(c => (object)new
                        {
                            id = c.Id, username = c.Username, pinPlain = c.PinPlain,
                            role = c.Role, balanceMinutes = c.BalanceMinutes,
                            status = c.Status, createdAt = c.CreatedAt
                        }).ToList());
                        WriteJson(res, 200, new { ok = true, customers = list });
                        return;
                    }

                case "GET /customers/history":
                    {
                        int id = (int)ParseLong(req.QueryString["id"], 0);
                        Dictionary<string, object> d = s.Read(db =>
                        {
                            Customer c = db.Customers.FirstOrDefault(x => x.Id == id);
                            if (c == null) return null;
                            Dictionary<string, object> o = new Dictionary<string, object>();
                            o["customer"] = new
                            {
                                id = c.Id, username = c.Username, pinPlain = c.PinPlain,
                                role = c.Role, balanceMinutes = c.BalanceMinutes,
                                status = c.Status, createdAt = c.CreatedAt
                            };
                            o["ledger"] = db.Ledger.Where(e => e.CustomerId == id)
                                .OrderByDescending(e => e.CreatedAt).Take(500)
                                .Select(e => (object)new
                                {
                                    minutesDelta = e.MinutesDelta, centavosDelta = e.CentavosDelta,
                                    kind = e.Kind, refId = e.Ref, balanceAfter = e.BalanceAfter,
                                    createdAt = e.CreatedAt
                                }).ToList();
                            o["sessions"] = db.Sessions.Where(x => x.CustomerId == id)
                                .OrderByDescending(x => x.StartedAt).Take(200)
                                .Select(x => (object)new
                                {
                                    id = x.Id, pcId = x.PcId, startedAt = x.StartedAt,
                                    plannedMinutes = x.PlannedMinutes, actualSeconds = x.ActualSeconds,
                                    status = x.Status
                                }).ToList();
                            return o;
                        });
                        if (d == null) { WriteJson(res, 200, Err("not_found", "No such customer.")); return; }
                        d["ok"] = true;
                        WriteJson(res, 200, d);
                        return;
                    }

                case "GET /admins":
                    {
                        List<object> list = s.Read(db => db.Customers
                            .Where(c => c.Role == "admin")
                            .Select(c => (object)new
                            {
                                id = c.Id, username = c.Username, pinPlain = c.PinPlain,
                                status = c.Status, createdAt = c.CreatedAt
                            }).ToList());
                        WriteJson(res, 200, new { ok = true, admins = list });
                        return;
                    }

                case "POST /admins":
                    {
                        AdminLoginReq r = Body<AdminLoginReq>(req);
                        if (r == null || !ValidUsername(r.Username) || !ValidPin(r.Pin))
                        {
                            WriteJson(res, 200, Err("bad_input", "Username 3-20 chars, password 4-16 chars."));
                            return;
                        }
                        string err = null;
                        s.Mutate(db =>
                        {
                            if (FindCustomer(db, r.Username) != null) { err = "exists"; return; }
                            Customer c = new Customer();
                            c.Id = db.NextCustomerId++;
                            c.Username = r.Username.Trim();
                            c.PinSalt = Secrets.NewSalt();
                            c.PinHash = Secrets.PinHash(r.Pin, c.PinSalt);
                            c.PinPlain = r.Pin;
                            c.Role = "admin";
                            c.BalanceMinutes = 0;
                            c.Status = "active";
                            c.CreatedAt = Now();
                            db.Customers.Add(c);
                        });
                        if (err == "exists") { WriteJson(res, 200, Err("exists", "That username is taken.")); return; }
                        WriteJson(res, 200, new { ok = true });
                        return;
                    }

                case "POST /admins/delete":
                    {
                        IdReq r = Body<IdReq>(req);
                        bool ok = s.MutateR(db =>
                        {
                            if (db.Customers.Count(x => x.Role == "admin") <= 1) return false;
                            Customer c = db.Customers.FirstOrDefault(x => x.Id == r.Id && x.Role == "admin");
                            if (c == null) return false;
                            db.Customers.Remove(c);
                            return true;
                        });
                        WriteJson(res, 200, ok ? (object)new { ok = true } : Err("not_allowed", "Cannot delete the last admin."));
                        return;
                    }

                case "POST /admins/resetpin":
                    {
                        ResetPinReq r = Body<ResetPinReq>(req);
                        if (!ValidPin(r.Pin)) { WriteJson(res, 200, Err("bad_pin", "Password must be 4-16 characters.")); return; }
                        bool ok = s.MutateR(db =>
                        {
                            Customer c = db.Customers.FirstOrDefault(x => x.Id == r.Id && x.Role == "admin");
                            if (c == null) return false;
                            c.PinSalt = Secrets.NewSalt();
                            c.PinHash = Secrets.PinHash(r.Pin, c.PinSalt);
                            c.PinPlain = r.Pin;
                            return true;
                        });
                        WriteJson(res, 200, ok ? (object)new { ok = true } : Err("not_found", "No such admin."));
                        return;
                    }

                case "POST /customers":
                    {
                        CustomerReq r = Body<CustomerReq>(req);
                        if (r == null || !ValidUsername(r.Username))
                        {
                            WriteJson(res, 200, Err("bad_username", "Username must be 3-20 chars: letters, digits, . _ -"));
                            return;
                        }
                        if (!ValidPin(r.Pin))
                        {
                            WriteJson(res, 200, Err("bad_pin", "PIN must be 4-6 digits."));
                            return;
                        }
                        string err = null;
                        s.Mutate(db =>
                        {
                            if (FindCustomer(db, r.Username) != null) { err = "exists"; return; }
                            Customer c = new Customer();
                            c.Id = db.NextCustomerId++;
                            c.Username = r.Username.Trim();
                            c.PinSalt = Secrets.NewSalt();
                            c.PinHash = Secrets.PinHash(r.Pin, c.PinSalt);
                            c.PinPlain = r.Pin;
                            c.Role = "customer";
                            c.BalanceMinutes = 0;
                            c.Status = "active";
                            c.CreatedAt = Now();
                            db.Customers.Add(c);
                            if (r.Minutes > 0)
                            {
                                c.BalanceMinutes += r.Minutes;
                                AddLedger(db, c.Id, r.Minutes, 0, "topup", "initial", c.BalanceMinutes, Now());
                            }
                        });
                        if (err == "exists") { WriteJson(res, 200, Err("exists", "That username is taken.")); return; }
                        WriteJson(res, 200, new { ok = true });
                        return;
                    }

                case "POST /customers/topup":
                    {
                        TopupReq r = Body<TopupReq>(req);
                        if (r == null || r.Minutes <= 0)
                        {
                            WriteJson(res, 200, Err("bad_amount", "Minutes must be greater than zero."));
                            return;
                        }
                        int bal = -1;
                        s.Mutate(db =>
                        {
                            Customer c = db.Customers.FirstOrDefault(x => x.Id == r.Id);
                            if (c == null) return;
                            c.BalanceMinutes += r.Minutes;
                            bal = c.BalanceMinutes;
                            AddLedger(db, c.Id, r.Minutes, r.Centavos, "topup", "admin", c.BalanceMinutes, Now());
                        });
                        if (bal < 0) { WriteJson(res, 200, Err("not_found", "No such customer.")); return; }
                        WriteJson(res, 200, new { ok = true, balanceMinutes = bal });
                        return;
                    }

                case "POST /customers/adjust":
                    {
                        TopupReq r = Body<TopupReq>(req);
                        int bal = -1;
                        s.Mutate(db =>
                        {
                            Customer c = db.Customers.FirstOrDefault(x => x.Id == r.Id);
                            if (c == null) return;
                            c.BalanceMinutes += r.Minutes;
                            if (c.BalanceMinutes < 0) c.BalanceMinutes = 0;
                            bal = c.BalanceMinutes;
                            AddLedger(db, c.Id, r.Minutes, 0, "adjust", "admin", c.BalanceMinutes, Now());
                        });
                        if (bal < 0) { WriteJson(res, 200, Err("not_found", "No such customer.")); return; }
                        WriteJson(res, 200, new { ok = true, balanceMinutes = bal });
                        return;
                    }

                case "POST /customers/delete":
                    {
                        IdReq r = Body<IdReq>(req);
                        string err = null;
                        bool ok = s.MutateR(db =>
                        {
                            Customer c = db.Customers.FirstOrDefault(x => x.Id == r.Id);
                            if (c == null) { err = "not_found"; return false; }
                            if (c.Role == "admin" && db.Customers.Count(x => x.Role == "admin") <= 1)
                            {
                                err = "last_admin";
                                return false;
                            }

                            Session active = db.Sessions.FirstOrDefault(x =>
                                x.CustomerId == c.Id && x.Status == "active");
                            if (active != null)
                            {
                                Pc ap = db.Pcs.FirstOrDefault(x => x.Id == active.PcId);
                                err = "active:" + (ap != null ? ap.Name : ("PC #" + active.PcId));
                                return false;
                            }

                            db.Customers.Remove(c);
                            return true;
                        });
                        if (ok) WriteJson(res, 200, new { ok = true });
                        else if (err == "last_admin")
                            WriteJson(res, 200, Err("last_admin", "Cannot delete the only admin account."));
                        else if (err != null && err.StartsWith("active:"))
                            WriteJson(res, 200, Err("active",
                                "This account is still playing on " + err.Substring(7) + ". End the session first."));
                        else
                            WriteJson(res, 200, Err("not_found", "No such account."));
                        return;
                    }

                case "POST /customers/resetpin":
                    {
                        ResetPinReq r = Body<ResetPinReq>(req);
                        if (!ValidPin(r.Pin)) { WriteJson(res, 200, Err("bad_pin", "PIN must be 4-6 digits.")); return; }
                        bool ok = s.MutateR(db =>
                        {
                            Customer c = db.Customers.FirstOrDefault(x => x.Id == r.Id);
                            if (c == null) return false;
                            c.PinSalt = Secrets.NewSalt();
                            c.PinHash = Secrets.PinHash(r.Pin, c.PinSalt);
                            c.PinPlain = r.Pin;
                            return true;
                        });
                        WriteJson(res, 200, ok ? (object)new { ok = true } : Err("not_found", "No such customer."));
                        return;
                    }

                case "POST /customers/role":
                    {
                        RoleReq r = Body<RoleReq>(req);
                        string role = r != null && r.Role == "admin" ? "admin" : "customer";
                        bool ok = s.MutateR(db =>
                        {
                            Customer c = db.Customers.FirstOrDefault(x => x.Id == r.Id);
                            if (c == null) return false;
                            c.Role = role;
                            return true;
                        });
                        WriteJson(res, 200, ok ? (object)new { ok = true } : Err("not_found", "No such account."));
                        return;
                    }

                case "POST /customers/status":
                    {
                        StatusReq r = Body<StatusReq>(req);
                        string st = (r.Status == "inactive") ? "inactive" : "active";
                        bool ok = s.MutateR(db =>
                        {
                            Customer c = db.Customers.FirstOrDefault(x => x.Id == r.Id);
                            if (c == null) return false;
                            c.Status = st;
                            return true;
                        });
                        WriteJson(res, 200, ok ? (object)new { ok = true } : Err("not_found", "No such customer."));
                        return;
                    }

                case "POST /vouchers/batch":
                    {
                        BatchReq r = Body<BatchReq>(req);
                        if (r == null || r.Count < 1 || r.Count > 2000 || r.Minutes < 1)
                        {
                            WriteJson(res, 200, Err("bad_request", "Count 1-2000 and minutes >= 1 required."));
                            return;
                        }
                        string batch = string.IsNullOrEmpty(r.Batch) ? ("B" + Now().ToString()) : r.Batch.Trim();
                        long exp = r.Days > 0 ? Now() + (long)r.Days * 86400 : 0;
                        List<string> codes = new List<string>();
                        s.Mutate(db =>
                        {
                            HashSet<string> taken = new HashSet<string>(db.Vouchers.Select(v => v.Code));
                            for (int i = 0; i < r.Count; i++)
                            {
                                string code = NewVoucherCode(taken);
                                taken.Add(code);
                                Voucher v = new Voucher();
                                v.Code = code;
                                v.Minutes = r.Minutes;
                                v.ValueCentavos = r.ValueCentavos;
                                v.Batch = batch;
                                v.CreatedAt = Now();
                                v.ExpiresAt = exp;
                                v.Status = "active";
                                db.Vouchers.Add(v);
                                codes.Add(code);
                            }
                        });
                        WriteJson(res, 200, new { ok = true, batch = batch, count = codes.Count, codes = codes });
                        return;
                    }

                case "GET /vouchers":
                    {
                        string batch = req.QueryString["batch"];
                        List<object> list = s.Read(db => db.Vouchers
                            .Where(v => string.IsNullOrEmpty(batch) || v.Batch == batch)
                            .OrderByDescending(v => v.CreatedAt)
                            .Take(2000)
                            .Select(v => (object)new
                            {
                                code = v.Code, minutes = v.Minutes, valueCentavos = v.ValueCentavos,
                                batch = v.Batch, status = v.Status, expiresAt = v.ExpiresAt,
                                redeemedAt = v.RedeemedAt, redeemedBy = v.RedeemedBy,
                                exportedAt = v.ExportedAt
                            }).ToList());
                        WriteJson(res, 200, new { ok = true, vouchers = list });
                        return;
                    }

                case "POST /vouchers/mark-exported":
                    {
                        // Called by the admin panel right after a file is written,
                        // so the next export hands out the following codes instead
                        // of printing the same ones again.
                        CodesReq r = Body<CodesReq>(req);
                        if (r == null || r.Codes == null || r.Codes.Length == 0)
                        {
                            WriteJson(res, 200, Err("bad_request", "No codes supplied."));
                            return;
                        }
                        HashSet<string> want = new HashSet<string>();
                        foreach (string c in r.Codes)
                        {
                            string code = NormalizeCode(c);
                            if (!string.IsNullOrEmpty(code)) want.Add(code);
                        }
                        int marked = s.MutateR(db =>
                        {
                            long now = Now();
                            int n = 0;
                            foreach (Voucher v in db.Vouchers)
                            {
                                if (!want.Contains(v.Code) || v.ExportedAt > 0) continue;
                                v.ExportedAt = now;
                                n++;
                            }
                            return n;
                        });
                        WriteJson(res, 200, new { ok = true, marked = marked });
                        return;
                    }

                case "POST /vouchers/clear-exported":
                    {
                        // The way back, so a mistaken export can be undone instead of
                        // silently hiding 25 codes from every future export.
                        CodesReq r = Body<CodesReq>(req);
                        HashSet<string> want = new HashSet<string>();
                        if (r != null && r.Codes != null)
                            foreach (string c in r.Codes)
                            {
                                string code = NormalizeCode(c);
                                if (!string.IsNullOrEmpty(code)) want.Add(code);
                            }
                        int cleared = s.MutateR(db =>
                        {
                            int n = 0;
                            foreach (Voucher v in db.Vouchers)
                            {
                                if (v.ExportedAt <= 0) continue;
                                // An empty list means "everything" - the panel always
                                // names the codes it means, so this is the explicit
                                // "un-mark all" case.
                                if (want.Count > 0 && !want.Contains(v.Code)) continue;
                                v.ExportedAt = 0;
                                n++;
                            }
                            return n;
                        });
                        WriteJson(res, 200, new { ok = true, cleared = cleared });
                        return;
                    }

                case "POST /vouchers/void":
                    {
                        CodeReq r = Body<CodeReq>(req);
                        string code = NormalizeCode(r.Code);
                        bool ok = s.MutateR(db =>
                        {
                            Voucher v = db.Vouchers.FirstOrDefault(x => x.Code == code);
                            if (v == null) return false;
                            v.Status = "void";
                            return true;
                        });
                        WriteJson(res, 200, ok ? (object)new { ok = true } : Err("not_found", "No such voucher."));
                        return;
                    }

                case "POST /agentpin":
                    {
                        ResetPinReq r = Body<ResetPinReq>(req);
                        string pin = r == null || r.Pin == null ? "" : r.Pin.Trim();
                        if (pin.Length < 4 || pin.Length > 16)
                        {
                            WriteJson(res, 200, Err("bad_pin", "Admin PIN must be 4-16 characters."));
                            return;
                        }
                        s.Mutate(db => { db.Config.AgentAdminPin = pin; });
                        WriteJson(res, 200, new { ok = true });
                        return;
                    }

                case "POST /vouchers/status":
                    {
                        VoucherStatusReq r = Body<VoucherStatusReq>(req);
                        string code = NormalizeCode(r == null ? null : r.Code);
                        string st = r == null ? null : r.Status;
                        if (st != "active" && st != "redeemed" && st != "void")
                        {
                            WriteJson(res, 200, Err("bad_status", "Status must be active, redeemed or void."));
                            return;
                        }
                        bool ok = s.MutateR(db =>
                        {
                            Voucher v = db.Vouchers.FirstOrDefault(x => x.Code == code);
                            if (v == null) return false;
                            v.Status = st;
                            if (st == "redeemed") v.RedeemedAt = Now();
                            return true;
                        });
                        WriteJson(res, 200, ok ? (object)new { ok = true } : Err("not_found", "No such voucher."));
                        return;
                    }

                case "POST /vouchers/delete":
                    {
                        CodeReq r = Body<CodeReq>(req);
                        string code = NormalizeCode(r == null ? null : r.Code);
                        bool ok = s.MutateR(db => db.Vouchers.RemoveAll(x => x.Code == code) > 0);
                        WriteJson(res, 200, ok ? (object)new { ok = true } : Err("not_found", "No such voucher."));
                        return;
                    }

                case "POST /vouchers/delete-bulk":
                    {
                        CodesReq r = Body<CodesReq>(req);
                        if (r == null || r.Codes == null || r.Codes.Length == 0)
                        {
                            WriteJson(res, 200, Err("bad_request", "Select at least one voucher."));
                            return;
                        }
                        HashSet<string> set = new HashSet<string>();
                        foreach (string c in r.Codes) set.Add(NormalizeCode(c));
                        int removed = 0;
                        s.Mutate(db => { removed = db.Vouchers.RemoveAll(v => set.Contains(v.Code)); });
                        WriteJson(res, 200, new { ok = true, removed = removed });
                        return;
                    }

                case "POST /vouchers/status-bulk":
                    {
                        CodesReq r = Body<CodesReq>(req);
                        string st = r == null ? null : r.Status;
                        if (r == null || r.Codes == null || r.Codes.Length == 0 ||
                            (st != "active" && st != "redeemed" && st != "void"))
                        {
                            WriteJson(res, 200, Err("bad_request", "Select vouchers and a valid status."));
                            return;
                        }
                        HashSet<string> set = new HashSet<string>();
                        foreach (string c in r.Codes) set.Add(NormalizeCode(c));
                        int changed = 0;
                        s.Mutate(db =>
                        {
                            foreach (Voucher v in db.Vouchers)
                            {
                                if (!set.Contains(v.Code)) continue;
                                v.Status = st;
                                if (st == "redeemed") v.RedeemedAt = Now();
                                changed++;
                            }
                        });
                        WriteJson(res, 200, new { ok = true, changed = changed });
                        return;
                    }

                case "GET /config":
                    {
                        Config cfg = s.Read(db => db.Config);
                        WriteJson(res, 200, new
                        {
                            ok = true,
                            centavosPerMinute = cfg.CentavosPerMinute,
                            minMinutes = cfg.MinMinutes,
                            maxMinutes = cfg.MaxMinutes,
                            refundUnused = cfg.RefundUnused,
                            reportResetAt = cfg.ReportResetAt,
                            allowRegister = cfg.AllowRegister,
                            idleShutdownSeconds = cfg.IdleShutdownSeconds,
                            panelLogoutSeconds = cfg.PanelLogoutSeconds,
                            muteOtherApps = cfg.MuteOtherApps
                        });
                        return;
                    }

                case "POST /config":
                    {
                        ConfigReq r = Body<ConfigReq>(req);
                        if (r.CentavosPerMinute < 1 || r.MinMinutes < 1 || r.MaxMinutes < r.MinMinutes)
                        {
                            WriteJson(res, 200, Err("bad_config", "Check the rate and minute range."));
                            return;
                        }
                        s.Mutate(db =>
                        {
                            db.Config.CentavosPerMinute = r.CentavosPerMinute;
                            db.Config.MinMinutes = r.MinMinutes;
                            db.Config.MaxMinutes = r.MaxMinutes;
                            db.Config.RefundUnused = r.RefundUnused;
                            if (r.AllowRegister.HasValue) db.Config.AllowRegister = r.AllowRegister.Value;
                            if (r.MuteOtherApps.HasValue) db.Config.MuteOtherApps = r.MuteOtherApps.Value;
                            if (r.IdleShutdownSeconds.HasValue)
                            {
                                int v = r.IdleShutdownSeconds.Value;
                                if (v < 0) v = 0;
                                if (v > 86400) v = 86400;
                                db.Config.IdleShutdownSeconds = v;
                            }
                            if (r.PanelLogoutSeconds.HasValue)
                            {
                                // 0 = the panel stays until somebody logs out by hand.
                                // Anything under 20 s is nonsense (the panel would vanish
                                // before anyone could read it), so it is treated as 20.
                                int v = r.PanelLogoutSeconds.Value;
                                if (v < 0) v = 0;
                                if (v > 0 && v < 20) v = 20;
                                if (v > 3600) v = 3600;
                                db.Config.PanelLogoutSeconds = v;
                            }
                        });
                        WriteJson(res, 200, new { ok = true });
                        return;
                    }

                case "GET /coins":
                    {
                        long now = Now();
                        DateTime localMidnight = DateTime.Now.Date;
                        long dayStart = new DateTimeOffset(localMidnight).ToUnixTimeSeconds();

                        List<object> recent = s.Read(db => db.Coins
                            .OrderByDescending(x => x.At)
                            .Take(60)
                            .Select(x => (object)new
                            {
                                id = x.Id,
                                at = x.At,
                                pulses = x.Pulses,
                                centavos = x.Centavos,
                                minutes = x.Minutes,
                                pcId = x.PcId,
                                customerId = x.CustomerId,
                                customer = db.Customers.Where(c => c.Id == x.CustomerId)
                                                       .Select(c => c.Username).FirstOrDefault() ?? "",
                                note = x.Note
                            }).ToList());

                        int unclaimedCentavos = 0, unclaimedCount = 0;
                        int todayCentavos = 0, todayPulses = 0;
                        s.Read(db =>
                        {
                            foreach (CoinEvent e in db.Coins)
                            {
                                if (e.CustomerId == 0) { unclaimedCentavos += e.Centavos; unclaimedCount++; }
                                if (e.At >= dayStart) { todayCentavos += e.Centavos; todayPulses += e.Pulses; }
                            }
                            return 0;
                        });

                        Config cfg = s.Read(db => db.Config);
                        object armed = null;
                        lock (CoinGate)
                        {
                            if (_arm != null && _arm.Until >= now)
                            {
                                string who = s.Read(db => db.Customers.Where(c => c.Id == _arm.CustomerId)
                                                                      .Select(c => c.Username).FirstOrDefault() ?? "");
                                armed = new
                                {
                                    customer = who,
                                    customerId = _arm.CustomerId,
                                    pcId = _arm.PcId,
                                    secondsLeft = (int)(_arm.Until - now),
                                    pulses = _arm.Pulses,
                                    centavos = _arm.Centavos,
                                    minutes = _arm.Minutes
                                };
                            }
                        }

                        CoinSlotReading rd = Coin.Reading();
                        WriteJson(res, 200, new
                        {
                            ok = true,
                            enabled = cfg.CoinEnabled,
                            comPort = cfg.CoinComPort,
                            comOpen = Coin.IsOpen,
                            comError = Coin.LastError,
                            pulseCentavos = cfg.CoinPulseCentavos,
                            armSeconds = cfg.CoinArmSeconds,
                            insertSeconds = cfg.CoinInsertSeconds,
                            centavosPerMinute = cfg.CentavosPerMinute,
                            pulsesTotal = Coin.PulsesTotal,
                            // 1.0.12: what the slot itself is reading, so a coin
                            // that does not credit can be traced to hardware or
                            // software from the admin page.
                            reading = new
                            {
                                enabled = rd.Enabled,
                                open = rd.Open,
                                port = rd.Port,
                                error = rd.LastError,
                                lineKnown = rd.LineKnown,
                                lineHigh = rd.LineHigh,
                                inPulse = rd.InPulse,
                                lastPulseMs = rd.LastPulseMs,
                                avgPulseMs = Math.Round(rd.AvgPulseMs, 1),
                                avgGapMs = Math.Round(rd.AvgGapMs, 1),
                                typicalPeriodMs = Math.Round(rd.TypicalPeriodMs, 1),
                                debounceMs = Math.Round(rd.DebounceMs, 1),
                                minPeriodMs = Math.Round(rd.MinPeriodMs, 1),
                                pulsesTotal = rd.PulsesTotal,
                                pulsesSinceStart = rd.PulsesSinceStart,
                                burstsTotal = rd.BurstsTotal,
                                glitchesIgnored = rd.GlitchesIgnored,
                                doublesRejected = rd.DoublesRejected,
                                lastPulseAt = rd.LastPulseAt,
                                lastBurstAt = rd.LastBurstAt,
                                lastBurstPulses = rd.LastBurstPulses,
                                lastBurstSource = rd.LastBurstSource
                            },
                            armed = armed,
                            unclaimedCentavos = unclaimedCentavos,
                            unclaimedCount = unclaimedCount,
                            todayCentavos = todayCentavos,
                            todayPulses = todayPulses,
                            recent = recent
                        });
                        return;
                    }

                case "POST /coins/settings":
                    {
                        CoinSetReq r = Body<CoinSetReq>(req);
                        if (r == null)
                        {
                            WriteJson(res, 200, Err("bad_request", "No settings sent."));
                            return;
                        }
                        s.Mutate(db =>
                        {
                            if (r.Enabled.HasValue) db.Config.CoinEnabled = r.Enabled.Value;
                            if (r.PulseCentavos.HasValue)
                            {
                                int v = r.PulseCentavos.Value;
                                if (v < 1) v = 1;
                                if (v > 10000) v = 10000;
                                db.Config.CoinPulseCentavos = v;
                            }
                            if (r.ArmSeconds.HasValue)
                            {
                                int v = r.ArmSeconds.Value;
                                if (v < 15) v = 15;
                                if (v > 600) v = 600;
                                db.Config.CoinArmSeconds = v;
                            }
                            if (r.InsertSeconds.HasValue)
                            {
                                // How long a kiosk's INSERT COIN keeps the counter
                                // slot open for that account.
                                int v = r.InsertSeconds.Value;
                                if (v < 5) v = 5;
                                if (v > 300) v = 300;
                                db.Config.CoinInsertSeconds = v;
                            }
                            if (!string.IsNullOrEmpty(r.ComPort))
                            {
                                string p = r.ComPort.Trim().ToUpperInvariant();
                                if (!p.StartsWith("COM")) p = "COM" + p;
                                db.Config.CoinComPort = p;
                            }
                        });
                        Config cfg = s.Read(db => db.Config);
                        Coin.Apply(cfg.CoinEnabled, cfg.CoinComPort);
                        WriteJson(res, 200, new
                        {
                            ok = true,
                            comOpen = Coin.IsOpen,
                            comError = Coin.LastError
                        });
                        return;
                    }

                case "POST /coins/simulate":
                    {
                        // No coinslot attached? This feeds the exact same code path
                        // the hardware uses, so the whole money flow can be tested.
                        CoinSimReq r = Body<CoinSimReq>(req);
                        int n = r == null ? 0 : r.Pulses;
                        if (n <= 0 || n > 500)
                        {
                            WriteJson(res, 200, Err("bad_pulses", "Send between 1 and 500 pulses."));
                            return;
                        }
                        CoinArrived(s, n);
                        Coin.RecordSimulated(n);
                        WriteJson(res, 200, new { ok = true, pulses = n });
                        return;
                    }

                case "POST /coins/assign":
                    {
                        CoinAssignReq r = Body<CoinAssignReq>(req);
                        if (r == null || r.CustomerId <= 0)
                        {
                            WriteJson(res, 200, Err("bad_request", "Pick a customer."));
                            return;
                        }
                        HashSet<string> only = (r.Ids != null && r.Ids.Length > 0)
                            ? new HashSet<string>(r.Ids) : null;
                        int given = 0, count = 0;
                        string err = null;
                        s.Mutate(db =>
                        {
                            Customer c = db.Customers.FirstOrDefault(x => x.Id == r.CustomerId && x.Status == "active");
                            if (c == null) { err = "bad_customer"; return; }
                            foreach (CoinEvent e in db.Coins)
                            {
                                if (e.CustomerId != 0) continue;
                                if (only != null && !only.Contains(e.Id)) continue;
                                e.CustomerId = c.Id;
                                e.Note = "assigned";
                                count++;
                                if (e.Minutes <= 0) continue;
                                c.BalanceMinutes += e.Minutes;
                                AddLedger(db, c.Id, e.Minutes, e.Centavos, "coin", e.Id, c.BalanceMinutes, Now());
                                given += e.Minutes;
                            }
                        });
                        if (err != null)
                        {
                            WriteJson(res, 200, Err(err, "That account is not active."));
                            return;
                        }
                        WriteJson(res, 200, new { ok = true, minutes = given, coins = count });
                        return;
                    }

                case "POST /report/reset":                    {
                        long now = Now();
                        s.Mutate(db => { db.Config.ReportResetAt = now; });
                        WriteJson(res, 200, new { ok = true, resetAt = now });
                        return;
                    }

                case "POST /report/unreset":
                    {
                        s.Mutate(db => { db.Config.ReportResetAt = 0; });
                        WriteJson(res, 200, new { ok = true, resetAt = 0 });
                        return;
                    }

                case "GET /report":
                    {
                        long resetAt = s.Read(db => db.Config.ReportResetAt);
                        long from = ParseLong(req.QueryString["from"], Now() - 86400);
                        if (from < resetAt) from = resetAt;
                        long to = ParseLong(req.QueryString["to"], Now());
                        Dictionary<string, object> rep = s.Read(db =>
                        {
                            int topup = 0, voucher = 0, minutesUsed = 0, sessions = 0;
                            foreach (LedgerEntry e in db.Ledger)
                            {
                                if (e.CreatedAt < from || e.CreatedAt > to) continue;
                                if (e.Kind == "topup") topup += e.CentavosDelta;
                                if (e.Kind == "voucher") voucher += e.CentavosDelta;
                            }
                            foreach (Session x in db.Sessions)
                            {
                                if (x.StartedAt < from || x.StartedAt > to) continue;
                                sessions++;
                                minutesUsed += (int)Math.Ceiling(x.ActualSeconds / 60.0);
                            }
                            Dictionary<string, object> d = new Dictionary<string, object>();
                            d["topupCentavos"] = topup;
                            d["voucherCentavos"] = voucher;
                            d["sessions"] = sessions;
                            d["minutesUsed"] = minutesUsed;
                            d["customers"] = db.Customers.Count;

                            Dictionary<int, int> perCustomer = new Dictionary<int, int>();
                            foreach (Session x in db.Sessions)
                            {
                                if (x.StartedAt < from || x.StartedAt > to) continue;
                                int m = (int)Math.Ceiling(x.ActualSeconds / 60.0);
                                if (m <= 0) continue;
                                int cur;
                                perCustomer.TryGetValue(x.CustomerId, out cur);
                                perCustomer[x.CustomerId] = cur + m;
                            }
                            Dictionary<string, long[]> daily = new Dictionary<string, long[]>();
                            Dictionary<string, long[]> monthly = new Dictionary<string, long[]>();
                            long allTopup = 0, allVoucher = 0;
                            foreach (LedgerEntry e in db.Ledger)
                            {
                                if (e.CreatedAt < resetAt) continue;
                                if (e.Kind != "topup" && e.Kind != "voucher") continue;

                                DateTime local = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)
                                    .AddSeconds(e.CreatedAt).ToLocalTime();
                                string day = local.ToString("yyyy-MM-dd");
                                string mon = local.ToString("yyyy-MM");

                                long[] da, mo;
                                if (!daily.TryGetValue(day, out da)) { da = new long[2]; daily[day] = da; }
                                if (!monthly.TryGetValue(mon, out mo)) { mo = new long[2]; monthly[mon] = mo; }

                                if (e.Kind == "topup")
                                {
                                    da[0] += e.CentavosDelta; mo[0] += e.CentavosDelta; allTopup += e.CentavosDelta;
                                }
                                else
                                {
                                    da[1] += e.CentavosDelta; mo[1] += e.CentavosDelta; allVoucher += e.CentavosDelta;
                                }
                            }
                            d["daily"] = daily.OrderByDescending(kv => kv.Key).Select(kv => (object)new
                            {
                                date = kv.Key,
                                topupCentavos = kv.Value[0],
                                voucherCentavos = kv.Value[1],
                                totalCentavos = kv.Value[0] + kv.Value[1]
                            }).ToList();
                            d["monthly"] = monthly.OrderByDescending(kv => kv.Key).Select(kv => (object)new
                            {
                                date = kv.Key,
                                topupCentavos = kv.Value[0],
                                voucherCentavos = kv.Value[1],
                                totalCentavos = kv.Value[0] + kv.Value[1]
                            }).ToList();
                            d["salesTopupCentavos"] = allTopup;
                            d["salesVoucherCentavos"] = allVoucher;
                            d["salesTotalCentavos"] = allTopup + allVoucher;

                            d["topCustomers"] = perCustomer
                                .OrderByDescending(kv => kv.Value)
                                .Take(10)
                                .Select(kv =>
                                {
                                    Customer c = db.Customers.FirstOrDefault(x => x.Id == kv.Key);
                                    return (object)new
                                    {
                                        username = c == null ? ("account " + kv.Key) : c.Username,
                                        minutes = kv.Value
                                    };
                                }).ToList();
                            return d;
                        });
                        rep["ok"] = true;
                        rep["from"] = from;
                        rep["to"] = to;
                        rep["resetAt"] = resetAt;
                        WriteJson(res, 200, rep);
                        return;
                    }

                case "GET /report/coins":
                    {
                        // What the coin acceptor actually took, by day, month, PC and
                        // account. This is the money that went through the slot - not
                        // vouchers, and not top-ups typed in by hand. Simulated drops
                        // (the test buttons) are counted separately, because they were
                        // never real money.
                        long from = ParseLong(req.QueryString["from"], Now() - 30 * 86400L);
                        long to = ParseLong(req.QueryString["to"], Now());

                        Dictionary<string, object> rep = s.Read(db =>
                        {
                            int centavos = 0, pulses = 0, drops = 0, minutes = 0;
                            int unclaimedCentavos = 0, unclaimedDrops = 0;
                            int simCentavos = 0, simDrops = 0;

                            Dictionary<string, long[]> daily = new Dictionary<string, long[]>();
                            Dictionary<string, long[]> monthly = new Dictionary<string, long[]>();
                            Dictionary<int, long[]> perPc = new Dictionary<int, long[]>();
                            Dictionary<int, long[]> perAccount = new Dictionary<int, long[]>();

                            foreach (CoinEvent e in db.Coins)
                            {
                                if (e.At < from || e.At > to) continue;
                                if (string.Equals(e.Note, "sim", StringComparison.OrdinalIgnoreCase))
                                {
                                    simDrops++;
                                    simCentavos += e.Centavos;
                                    continue;
                                }

                                centavos += e.Centavos;
                                pulses += e.Pulses;
                                minutes += e.Minutes;
                                drops++;
                                if (e.CustomerId == 0) { unclaimedDrops++; unclaimedCentavos += e.Centavos; }

                                DateTime local = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)
                                    .AddSeconds(e.At).ToLocalTime();
                                string day = local.ToString("yyyy-MM-dd");
                                string mon = local.ToString("yyyy-MM");

                                long[] da, mo;
                                if (!daily.TryGetValue(day, out da)) { da = new long[4]; daily[day] = da; }
                                if (!monthly.TryGetValue(mon, out mo)) { mo = new long[4]; monthly[mon] = mo; }
                                da[0] += e.Centavos; da[1] += e.Pulses; da[2] += e.Minutes; da[3]++;
                                mo[0] += e.Centavos; mo[1] += e.Pulses; mo[2] += e.Minutes; mo[3]++;

                                if (e.PcId > 0)
                                {
                                    long[] pc;
                                    if (!perPc.TryGetValue(e.PcId, out pc)) { pc = new long[4]; perPc[e.PcId] = pc; }
                                    pc[0] += e.Centavos; pc[1] += e.Minutes; pc[2]++; pc[3] += e.Pulses;
                                }
                                if (e.CustomerId > 0)
                                {
                                    long[] ac;
                                    if (!perAccount.TryGetValue(e.CustomerId, out ac)) { ac = new long[4]; perAccount[e.CustomerId] = ac; }
                                    ac[0] += e.Centavos; ac[1] += e.Minutes; ac[2]++; ac[3] += e.Pulses;
                                }
                            }

                            Dictionary<string, object> d = new Dictionary<string, object>();
                            d["centavos"] = centavos;
                            d["pulses"] = pulses;
                            d["drops"] = drops;
                            d["minutes"] = minutes;
                            d["claimedCentavos"] = centavos - unclaimedCentavos;
                            d["unclaimedCentavos"] = unclaimedCentavos;
                            d["unclaimedDrops"] = unclaimedDrops;
                            d["simCentavos"] = simCentavos;
                            d["simDrops"] = simDrops;

                            d["daily"] = daily.OrderByDescending(kv => kv.Key).Select(kv => (object)new
                            {
                                date = kv.Key,
                                centavos = kv.Value[0],
                                pulses = kv.Value[1],
                                minutes = kv.Value[2],
                                drops = kv.Value[3]
                            }).ToList();
                            d["monthly"] = monthly.OrderByDescending(kv => kv.Key).Select(kv => (object)new
                            {
                                date = kv.Key,
                                centavos = kv.Value[0],
                                pulses = kv.Value[1],
                                minutes = kv.Value[2],
                                drops = kv.Value[3]
                            }).ToList();
                            d["perPc"] = perPc.OrderByDescending(kv => kv.Value[0]).Select(kv =>
                            {
                                Pc p = db.Pcs.FirstOrDefault(x => x.Id == kv.Key);
                                return (object)new
                                {
                                    pcId = kv.Key,
                                    name = p == null ? ("PC " + kv.Key) : p.Name,
                                    centavos = kv.Value[0],
                                    minutes = kv.Value[1],
                                    drops = kv.Value[2],
                                    pulses = kv.Value[3]
                                };
                            }).ToList();
                            d["perAccount"] = perAccount.OrderByDescending(kv => kv.Value[0]).Take(20).Select(kv =>
                            {
                                Customer c = db.Customers.FirstOrDefault(x => x.Id == kv.Key);
                                return (object)new
                                {
                                    account = c == null ? ("account " + kv.Key) : c.Username,
                                    centavos = kv.Value[0],
                                    minutes = kv.Value[1],
                                    drops = kv.Value[2],
                                    pulses = kv.Value[3]
                                };
                            }).ToList();
                            return d;
                        });
                        rep["ok"] = true;
                        rep["from"] = from;
                        rep["to"] = to;
                        WriteJson(res, 200, rep);
                        return;
                    }
            }

            WriteJson(res, 404, Err("not_found", route));
        }

        // ------------------------------------------------------------------ helpers

        private static Customer FindCustomer(Db db, string username)
        {
            if (string.IsNullOrEmpty(username)) return null;
            string u = username.Trim();
            return db.Customers.FirstOrDefault(c => string.Equals(c.Username, u, StringComparison.OrdinalIgnoreCase));
        }

        private static void AddLedger(Db db, int customerId, int minutes, int centavos,
                                      string kind, string refId, int balanceAfter, long now)
        {
            LedgerEntry e = new LedgerEntry();
            e.Id = db.NextLedgerId++;
            e.CustomerId = customerId;
            e.MinutesDelta = minutes;
            e.CentavosDelta = centavos;
            e.Kind = kind;
            e.Ref = refId;
            e.BalanceAfter = balanceAfter;
            e.CreatedAt = now;
            db.Ledger.Add(e);
        }

        private static void CloseAllSessionsForPc(IStore s, int pcId)
        {
            s.Mutate(db =>
            {
                long now = Now();
                List<Session> active = db.Sessions
                    .Where(x => x.PcId == pcId && x.Status == "active")
                    .ToList();
                foreach (Session x in active) CloseSessionWithRefund(db, x, now);
            });
        }

        private static void SweepStaleSessions(IStore s, int pcId)
        {
            s.Mutate(db =>
            {
                long now = Now();
                List<Session> stale = db.Sessions
                    .Where(x => x.PcId == pcId && x.Status == "active" && (now - x.LastSeen) > 45)
                    .ToList();
                foreach (Session x in stale) CloseSessionWithRefund(db, x, now);
            });
        }

        private static void CloseSessionWithRefund(Db db, Session sess, long now)
        {
            if (sess == null || sess.Status != "active") return;

            long last = sess.LastSeen > 0 ? sess.LastSeen : now;
            sess.Status = "closed";
            sess.LastSeen = now;

            long usedSeconds = Math.Max(sess.ActualSeconds, last - sess.StartedAt);
            int used = (int)Math.Ceiling(usedSeconds / 60.0);
            if (used < 0) used = 0;
            if (used > sess.PlannedMinutes) used = sess.PlannedMinutes;

            int refund = sess.PlannedMinutes - used;
            if (refund <= 0) return;

            Customer c = db.Customers.FirstOrDefault(x => x.Id == sess.CustomerId);
            if (c == null) return;

            c.BalanceMinutes += refund;
            AddLedger(db, c.Id, refund, 0, "refund_unused", sess.Id, c.BalanceMinutes, now);
        }

        private static bool ValidUsername(string u)
        {
            if (string.IsNullOrEmpty(u)) return false;
            string t = u.Trim();
            if (t.Length < 3 || t.Length > 20) return false;
            for (int i = 0; i < t.Length; i++)
            {
                char ch = t[i];
                bool ok = char.IsLetterOrDigit(ch) || ch == '.' || ch == '_' || ch == '-';
                if (!ok) return false;
            }
            return true;
        }

        private static bool ValidPin(string pin)
        {
            if (string.IsNullOrEmpty(pin)) return false;
            if (pin.Length < 4 || pin.Length > 16) return false;
            for (int i = 0; i < pin.Length; i++)
            {
                char ch = pin[i];
                if (ch < 33 || ch > 126) return false;   // printable, no spaces
            }
            return true;
        }

        // Letters only; I and O are left out so codes are easy to read aloud.
        private const string Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ";

        private static string NewVoucherCode(HashSet<string> taken)
        {
            byte[] b = new byte[5];
            while (true)
            {
                using (System.Security.Cryptography.RNGCryptoServiceProvider rng =
                       new System.Security.Cryptography.RNGCryptoServiceProvider())
                {
                    rng.GetBytes(b);
                }
                StringBuilder sb = new StringBuilder();
                for (int i = 0; i < 5; i++) sb.Append(Alphabet[b[i] % Alphabet.Length]);
                string code = sb.ToString();
                if (!taken.Contains(code)) return code;
            }
        }

        private static string NormalizeCode(string code)
        {
            if (code == null) return "";
            StringBuilder sb = new StringBuilder();
            foreach (char ch in code.ToUpperInvariant())
            {
                if ((ch >= 'A' && ch <= 'Z') || (ch >= '0' && ch <= '9')) sb.Append(ch);
            }
            string s = sb.ToString();
            if (s.Length == 12) return s.Substring(0, 4) + "-" + s.Substring(4, 4) + "-" + s.Substring(8, 4);
            return s;
        }

        private static string NormalizeMac(string mac)
        {
            if (string.IsNullOrEmpty(mac)) return null;
            StringBuilder sb = new StringBuilder();
            foreach (char ch in mac)
            {
                if (ch == ':' || ch == '-' || ch == ' ' || ch == '.') continue;
                if ((ch >= '0' && ch <= '9') || (ch >= 'a' && ch <= 'f') || (ch >= 'A' && ch <= 'F'))
                    sb.Append(ch);
                else
                    return null;
            }
            string s = sb.ToString();
            if (s.Length != 12) return null;
            StringBuilder o = new StringBuilder();
            for (int i = 0; i < 12; i += 2)
            {
                if (i > 0) o.Append(':');
                o.Append(s.Substring(i, 2).ToUpperInvariant());
            }
            return o.ToString();
        }

        private static bool SendWol(string mac)
        {
            string norm = NormalizeMac(mac);
            if (norm == null) return false;
            byte[] addr = new byte[6];
            string[] parts = norm.Split(':');
            for (int i = 0; i < 6; i++) addr[i] = Convert.ToByte(parts[i], 16);

            byte[] packet = new byte[6 + 16 * 6];
            for (int i = 0; i < 6; i++) packet[i] = 0xFF;
            for (int r = 0; r < 16; r++) Array.Copy(addr, 0, packet, 6 + r * 6, 6);

            try
            {
                using (UdpClient udp = new UdpClient())
                {
                    udp.EnableBroadcast = true;
                    udp.Send(packet, packet.Length, new IPEndPoint(IPAddress.Broadcast, 9));
                    udp.Send(packet, packet.Length, new IPEndPoint(IPAddress.Broadcast, 7));
                }
                return true;
            }
            catch { return false; }
        }

        private static long ParseLong(string s, long fallback)
        {
            long v;
            if (!string.IsNullOrEmpty(s) && long.TryParse(s, out v)) return v;
            return fallback;
        }

        private static string LoginBlocked(string key)
        {
            if (string.IsNullOrEmpty(key)) return null;
            lock (LoginGate)
            {
                Attempt a;
                if (Attempts.TryGetValue(key, out a) && a.Until > Now())
                    return "Too many attempts. Try again in " + (a.Until - Now()) + "s.";
            }
            return null;
        }

        private static void LoginFailed(string key)
        {
            if (string.IsNullOrEmpty(key)) return;
            lock (LoginGate)
            {
                Attempt a;
                if (!Attempts.TryGetValue(key, out a)) { a = new Attempt(); Attempts[key] = a; }
                a.Count++;
                if (a.Count >= 5) { a.Until = Now() + 60; a.Count = 0; }
            }
        }

        private static void LoginOk(string key)
        {
            if (string.IsNullOrEmpty(key)) return;
            lock (LoginGate) { Attempts.Remove(key); }
        }
    }
}
