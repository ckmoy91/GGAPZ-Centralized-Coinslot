using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;

namespace Pisonet.Server
{
    public class DbConfig
    {
        public string Driver { get; set; }
        public string Server { get; set; }
        public int Port { get; set; }
        public string Database { get; set; }
        public string User { get; set; }
        public string Password { get; set; }

        public DbConfig()
        {
            Driver = "MariaDB ODBC 3.1 Driver";
            Server = "localhost";
            Port = 3306;
            Database = "pisonet";
            User = "root";
            Password = "";
        }

        public string ConnectionString()
        {
            return "Driver={" + InstalledDriver(Driver) + "};Server=" + Server + ";Port=" + Port +
                   ";Database=" + Database + ";User=" + User + ";Password=" + Password + ";Option=3;";
        }

        // db.config usually names the driver that was on the machine it was
        // written on ("MariaDB ODBC 3.1 Driver"). A shop PC with 3.2 instead
        // used to get "data source name not found"; take the configured driver
        // when it is installed, otherwise the first MariaDB/MySQL one that is.
        public static string InstalledDriver(string wanted)
        {
            string[] keys = new string[]
            {
                @"SOFTWARE\ODBC\ODBCINST.INI\ODBC Drivers",
                @"SOFTWARE\WOW6432Node\ODBC\ODBCINST.INI\ODBC Drivers"
            };
            List<string> names = new List<string>();
            foreach (string key in keys)
            {
                try
                {
                    using (Microsoft.Win32.RegistryKey k =
                        Microsoft.Win32.Registry.LocalMachine.OpenSubKey(key))
                    {
                        if (k != null) names.AddRange(k.GetValueNames());
                    }
                }
                catch { }
            }
            if (names.Count == 0) return wanted;
            foreach (string n in names)
                if (string.Equals(n, wanted, StringComparison.OrdinalIgnoreCase)) return n;
            foreach (string n in names)
                if (n.IndexOf("MariaDB", StringComparison.OrdinalIgnoreCase) >= 0) return n;
            foreach (string n in names)
                if (n.IndexOf("MySQL", StringComparison.OrdinalIgnoreCase) >= 0) return n;
            return wanted;
        }
    }

    // MySQL/MariaDB-backed store.
    //
    // Uses the ODBC provider through DbProviderFactories, so the compiler does
    // NOT need System.Data.Odbc.dll. Windows loads it at runtime by its
    // registered name. (This is what fixed CS0006.)
    public class MySqlStore : IStore
    {
        private readonly object _gate = new object();
        private readonly JavaScriptSerializer _json = new JavaScriptSerializer();
        private readonly string _connStr;
        private readonly DbProviderFactory _factory;

        private Db _db;
        private string _lastJson;
        private string _configSnap = "";
        private Dictionary<int, string> _pcSnap = new Dictionary<int, string>();
        private Dictionary<int, string> _custSnap = new Dictionary<int, string>();
        private Dictionary<string, string> _sessSnap = new Dictionary<string, string>();
        private Dictionary<string, string> _vouchSnap = new Dictionary<string, string>();
        private Dictionary<string, string> _coinSnap = new Dictionary<string, string>();
        private long _ledgerMax;

        public Db Db { get { return _db; } }

        public MySqlStore(string configPath)
        {
            _json.MaxJsonLength = int.MaxValue;
            if (!File.Exists(configPath))
                throw new Exception("db.config not found: " + configPath);

            DbConfig cfg = _json.Deserialize<DbConfig>(File.ReadAllText(configPath));
            if (cfg == null) cfg = new DbConfig();
            _connStr = cfg.ConnectionString();

            try
            {
                _factory = DbProviderFactories.GetFactory("System.Data.Odbc");
            }
            catch (Exception ex)
            {
                throw new Exception(
                    "The .NET ODBC provider is not available on this PC " +
                    "(System.Data.Odbc). MySQL mode cannot start. Details: " + ex.Message);
            }

            try
            {
                LoadAll();
            }
            catch (Exception ex)
            {
                throw new Exception(
                    "Could not use MySQL. Check db.config (Driver/Server/User/Password) " +
                    "and make sure db/schema.sql was run in phpMyAdmin. Details: " + ex.Message);
            }
        }

        // ------------------------------------------------------------- IStore

        public T Read<T>(Func<Db, T> f)
        {
            lock (_gate) { return f(_db); }
        }

        public void Mutate(Action<Db> f)
        {
            lock (_gate)
            {
                f(_db);
                string now = _json.Serialize(_db);
                if (now == _lastJson) return;

                try
                {
                    SyncAll();
                    _lastJson = now;
                    BuildSnapshots();
                }
                catch
                {
                    _db = _json.Deserialize<Db>(_lastJson);
                    throw;
                }
            }
        }

        public T MutateR<T>(Func<Db, T> f)
        {
            lock (_gate)
            {
                T result = f(_db);
                string now = _json.Serialize(_db);
                if (now != _lastJson)
                {
                    try
                    {
                        SyncAll();
                        _lastJson = now;
                        BuildSnapshots();
                    }
                    catch
                    {
                        _db = _json.Deserialize<Db>(_lastJson);
                        throw;
                    }
                }
                return result;
            }
        }

        // ------------------------------------------------------------- connection

        private DbConnection Open()
        {
            DbConnection cn = _factory.CreateConnection();
            cn.ConnectionString = _connStr;
            cn.Open();
            return cn;
        }

        private static DbCommand Cmd(DbConnection cn, DbTransaction tx, string sql)
        {
            DbCommand c = cn.CreateCommand();
            c.CommandText = sql;
            if (tx != null) c.Transaction = tx;
            return c;
        }

        // ------------------------------------------------------------- load

        private void LoadAll()
        {
            _db = new Db();

            using (DbConnection cn = Open())
            {
                // Older databases do not have these columns yet.
                EnsureColumn(cn, "config", "agent_admin_pin", "VARCHAR(64) NOT NULL DEFAULT '1234'");
                EnsureColumn(cn, "customers", "pin_plain", "VARCHAR(16) NOT NULL DEFAULT ''");
                EnsureColumn(cn, "customers", "role", "VARCHAR(16) NOT NULL DEFAULT 'customer'");
                EnsureColumn(cn, "pcs", "token_plain", "VARCHAR(128) NOT NULL DEFAULT ''");
                EnsureColumn(cn, "pcs", "mac_address", "VARCHAR(32) NOT NULL DEFAULT ''");
                EnsureColumn(cn, "pcs", "pending_command", "VARCHAR(32) NOT NULL DEFAULT ''");
                EnsureColumn(cn, "pcs", "screen_watch", "TINYINT(1) NOT NULL DEFAULT 0");
                EnsureColumn(cn, "pcs", "assigned_customer", "INT NOT NULL DEFAULT 0");
                EnsureColumn(cn, "config", "report_reset_at", "BIGINT NOT NULL DEFAULT 0");
                EnsureColumn(cn, "config", "allow_register", "TINYINT(1) NOT NULL DEFAULT 1");
                EnsureColumn(cn, "config", "idle_shutdown_seconds", "INT NOT NULL DEFAULT 180");
                EnsureColumn(cn, "vouchers", "exported_at", "BIGINT NOT NULL DEFAULT 0");
                EnsureColumn(cn, "config", "mute_other_apps", "TINYINT(1) NOT NULL DEFAULT 1");
                EnsureColumn(cn, "config", "coin_enabled", "TINYINT(1) NOT NULL DEFAULT 0");
                EnsureColumn(cn, "config", "coin_pulse_centavos", "INT NOT NULL DEFAULT 100");
                EnsureColumn(cn, "config", "coin_arm_seconds", "INT NOT NULL DEFAULT 120");
                EnsureColumn(cn, "config", "coin_insert_seconds", "INT NOT NULL DEFAULT 30");
                EnsureColumn(cn, "config", "panel_logout_seconds", "INT NOT NULL DEFAULT 120");
                EnsureColumn(cn, "config", "coin_com_port", "VARCHAR(32) NOT NULL DEFAULT 'COM3'");
                using (DbCommand c = Cmd(cn, null,
                    "CREATE TABLE IF NOT EXISTS coin_events (" +
                    "id VARCHAR(40) NOT NULL PRIMARY KEY, at BIGINT NOT NULL, pulses INT NOT NULL, " +
                    "centavos INT NOT NULL, minutes INT NOT NULL, pc_id INT NOT NULL, " +
                    "customer_id INT NOT NULL, note VARCHAR(16) NOT NULL) ENGINE=InnoDB"))
                    c.ExecuteNonQuery();

                using (DbCommand c = Cmd(cn, null,
                    "SELECT centavos_per_minute,min_minutes,max_minutes,refund_unused,admin_token,agent_admin_pin,report_reset_at,allow_register,idle_shutdown_seconds,mute_other_apps," +
                    "coin_enabled,coin_pulse_centavos,coin_arm_seconds,coin_com_port,coin_insert_seconds," +
                    "panel_logout_seconds " +
                    "FROM config WHERE id=1"))
                using (DbDataReader r = c.ExecuteReader())
                {
                    if (r.Read())
                    {
                        _db.Config.CentavosPerMinute = Convert.ToInt32(r[0]);
                        _db.Config.MinMinutes = Convert.ToInt32(r[1]);
                        _db.Config.MaxMinutes = Convert.ToInt32(r[2]);
                        _db.Config.RefundUnused = Convert.ToInt32(r[3]) != 0;
                        _db.Config.AdminToken = r[4] == DBNull.Value ? "" : r[4].ToString();
                        _db.Config.AgentAdminPin = r[5] == DBNull.Value ? "1234" : r[5].ToString();
                        _db.Config.ReportResetAt = r[6] == DBNull.Value ? 0 : Convert.ToInt64(r[6]);
                        _db.Config.AllowRegister = r[7] == DBNull.Value || Convert.ToInt32(r[7]) != 0;
                        _db.Config.IdleShutdownSeconds = r[8] == DBNull.Value ? 180 : Convert.ToInt32(r[8]);
                        _db.Config.MuteOtherApps = r[9] == DBNull.Value || Convert.ToInt32(r[9]) != 0;
                        _db.Config.CoinEnabled = r[10] != DBNull.Value && Convert.ToInt32(r[10]) != 0;
                        _db.Config.CoinPulseCentavos = r[11] == DBNull.Value ? 100 : Convert.ToInt32(r[11]);
                        _db.Config.CoinArmSeconds = r[12] == DBNull.Value ? 120 : Convert.ToInt32(r[12]);
                        _db.Config.CoinComPort = r[13] == DBNull.Value || r[13].ToString() == ""
                            ? "COM3" : r[13].ToString();
                        _db.Config.CoinInsertSeconds = r[14] == DBNull.Value ? 30 : Convert.ToInt32(r[14]);
                        if (_db.Config.CoinInsertSeconds <= 0) _db.Config.CoinInsertSeconds = 30;
                        _db.Config.PanelLogoutSeconds = r[15] == DBNull.Value ? 120 : Convert.ToInt32(r[15]);
                    }
                }

                // Generate the admin token on first run and save it to MySQL.
                // The server never prints it; the admin page receives it directly.
                if (string.IsNullOrEmpty(_db.Config.AdminToken) ||
                    _db.Config.AdminToken == "CHANGE-THIS-TO-A-LONG-RANDOM-TOKEN")
                {
                    _db.Config.AdminToken = Secrets.Token();
                    using (DbCommand c = ConfigCommand(cn, null)) c.ExecuteNonQuery();
                }

                LoadPcs(cn);
                LoadCustomers(cn);
                LoadSessions(cn);
                LoadVouchers(cn);
                LoadCoins(cn);
                LoadLedger(cn);
            }

            _db.NextPcId = _db.Pcs.Count == 0 ? 1 : _db.Pcs.Max(x => x.Id) + 1;
            _db.NextCustomerId = _db.Customers.Count == 0 ? 1 : _db.Customers.Max(x => x.Id) + 1;
            _db.NextLedgerId = _db.Ledger.Count == 0 ? 1 : _db.Ledger.Max(x => x.Id) + 1;

            _lastJson = _json.Serialize(_db);
            BuildSnapshots();
        }

        private void LoadPcs(DbConnection cn)
        {
            using (DbCommand c = Cmd(cn, null, "SELECT id,name,token_hash,token_plain,mac_address,pending_command,screen_watch,last_seen,status,assigned_customer FROM pcs"))
            using (DbDataReader r = c.ExecuteReader())
            {
                while (r.Read())
                {
                    Pc p = new Pc();
                    p.Id = Convert.ToInt32(r["id"]);
                    p.Name = r["name"].ToString();
                    p.TokenHash = r["token_hash"].ToString();
                    p.TokenPlain = r["token_plain"] == DBNull.Value ? "" : r["token_plain"].ToString();
                    p.MacAddress = r["mac_address"] == DBNull.Value ? "" : r["mac_address"].ToString();
                    p.PendingCommand = r["pending_command"] == DBNull.Value ? "" : r["pending_command"].ToString();
                    p.ScreenWatch = r["screen_watch"] != DBNull.Value && Convert.ToInt32(r["screen_watch"]) != 0;
                    p.LastSeen = Convert.ToInt64(r["last_seen"]);
                    p.Status = r["status"].ToString();
                    p.AssignedCustomer = r["assigned_customer"] == DBNull.Value
                        ? 0 : Convert.ToInt32(r["assigned_customer"]);
                    _db.Pcs.Add(p);
                }
            }
        }

        private void LoadCustomers(DbConnection cn)
        {
            using (DbCommand c = Cmd(cn, null,
                "SELECT id,username,pin_hash,pin_salt,pin_plain,`role`,balance_minutes,status,created_at FROM customers"))
            using (DbDataReader r = c.ExecuteReader())
            {
                while (r.Read())
                {
                    Customer x = new Customer();
                    x.Id = Convert.ToInt32(r["id"]);
                    x.Username = r["username"].ToString();
                    x.PinHash = r["pin_hash"].ToString();
                    x.PinSalt = r["pin_salt"].ToString();
                    x.PinPlain = r["pin_plain"] == DBNull.Value ? "" : r["pin_plain"].ToString();
                    x.Role = r["role"] == DBNull.Value ? "customer" : r["role"].ToString();
                    x.BalanceMinutes = Convert.ToInt32(r["balance_minutes"]);
                    x.Status = r["status"].ToString();
                    x.CreatedAt = Convert.ToInt64(r["created_at"]);
                    _db.Customers.Add(x);
                }
            }
        }

        private void LoadSessions(DbConnection cn)
        {
            using (DbCommand c = Cmd(cn, null,
                "SELECT id,pc_id,customer_id,started_at,planned_minutes,last_seen,actual_seconds,status " +
                "FROM sessions"))
            using (DbDataReader r = c.ExecuteReader())
            {
                while (r.Read())
                {
                    Session s = new Session();
                    s.Id = r["id"].ToString();
                    s.PcId = Convert.ToInt32(r["pc_id"]);
                    s.CustomerId = Convert.ToInt32(r["customer_id"]);
                    s.StartedAt = Convert.ToInt64(r["started_at"]);
                    s.PlannedMinutes = Convert.ToInt32(r["planned_minutes"]);
                    s.LastSeen = Convert.ToInt64(r["last_seen"]);
                    s.ActualSeconds = Convert.ToInt32(r["actual_seconds"]);
                    s.Status = r["status"].ToString();
                    _db.Sessions.Add(s);
                }
            }
        }

        private void LoadVouchers(DbConnection cn)
        {
            using (DbCommand c = Cmd(cn, null,
                "SELECT code,minutes,value_centavos,batch,created_at,expires_at,status,redeemed_at,redeemed_by,exported_at " +
                "FROM vouchers"))
            using (DbDataReader r = c.ExecuteReader())
            {
                while (r.Read())
                {
                    Voucher v = new Voucher();
                    v.Code = r["code"].ToString();
                    v.Minutes = Convert.ToInt32(r["minutes"]);
                    v.ValueCentavos = Convert.ToInt32(r["value_centavos"]);
                    v.Batch = r["batch"].ToString();
                    v.CreatedAt = Convert.ToInt64(r["created_at"]);
                    v.ExpiresAt = Convert.ToInt64(r["expires_at"]);
                    v.Status = r["status"].ToString();
                    v.RedeemedAt = Convert.ToInt64(r["redeemed_at"]);
                    v.RedeemedBy = Convert.ToInt32(r["redeemed_by"]);
                    v.ExportedAt = Convert.ToInt64(r["exported_at"]);
                    _db.Vouchers.Add(v);
                }
            }
        }

        private void LoadCoins(DbConnection cn)
        {
            using (DbCommand c = Cmd(cn, null,
                "SELECT id,at,pulses,centavos,minutes,pc_id,customer_id,note FROM coin_events ORDER BY at DESC LIMIT 5000"))
            using (DbDataReader r = c.ExecuteReader())
            {
                while (r.Read())
                {
                    CoinEvent e = new CoinEvent();
                    e.Id = r["id"].ToString();
                    e.At = Convert.ToInt64(r["at"]);
                    e.Pulses = Convert.ToInt32(r["pulses"]);
                    e.Centavos = Convert.ToInt32(r["centavos"]);
                    e.Minutes = Convert.ToInt32(r["minutes"]);
                    e.PcId = Convert.ToInt32(r["pc_id"]);
                    e.CustomerId = Convert.ToInt32(r["customer_id"]);
                    e.Note = r["note"].ToString();
                    _db.Coins.Add(e);
                }
            }
        }

        private void LoadLedger(DbConnection cn)
        {
            using (DbCommand c = Cmd(cn, null,
                "SELECT id,customer_id,minutes_delta,centavos_delta,kind,ref,balance_after,created_at " +
                "FROM ledger ORDER BY id"))
            using (DbDataReader r = c.ExecuteReader())
            {
                while (r.Read())
                {
                    LedgerEntry e = new LedgerEntry();
                    e.Id = Convert.ToInt64(r["id"]);
                    e.CustomerId = Convert.ToInt32(r["customer_id"]);
                    e.MinutesDelta = Convert.ToInt32(r["minutes_delta"]);
                    e.CentavosDelta = Convert.ToInt32(r["centavos_delta"]);
                    e.Kind = r["kind"].ToString();
                    e.Ref = r["ref"].ToString();
                    e.BalanceAfter = Convert.ToInt32(r["balance_after"]);
                    e.CreatedAt = Convert.ToInt64(r["created_at"]);
                    _db.Ledger.Add(e);
                }
            }
        }

        // ------------------------------------------------------------- save

        private void SyncAll()
        {
            using (DbConnection cn = Open())
            using (DbTransaction tx = cn.BeginTransaction())
            {
                try
                {
                    SyncConfig(cn, tx);
                    SyncPcs(cn, tx);
                    SyncCustomers(cn, tx);
                    SyncSessions(cn, tx);
                    SyncVouchers(cn, tx);
                    SyncCoins(cn, tx);
                    SyncLedger(cn, tx);
                    tx.Commit();
                }
                catch
                {
                    try { tx.Rollback(); } catch { }
                    throw;
                }
            }
        }

        private DbCommand ConfigCommand(DbConnection cn, DbTransaction tx)
        {
            DbCommand c = Cmd(cn, tx,
                "REPLACE INTO config (id,centavos_per_minute,min_minutes,max_minutes,refund_unused,admin_token,agent_admin_pin,report_reset_at,allow_register,idle_shutdown_seconds,mute_other_apps," +
                "coin_enabled,coin_pulse_centavos,coin_arm_seconds,coin_com_port,coin_insert_seconds," +
                "panel_logout_seconds) " +
                "VALUES (1,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?)");
            AddInt(c, _db.Config.CentavosPerMinute);
            AddInt(c, _db.Config.MinMinutes);
            AddInt(c, _db.Config.MaxMinutes);
            AddBit(c, _db.Config.RefundUnused);
            AddStr(c, _db.Config.AdminToken);
            AddStr(c, _db.Config.AgentAdminPin);
            AddLong(c, _db.Config.ReportResetAt);
            AddBit(c, _db.Config.AllowRegister);
            AddInt(c, _db.Config.IdleShutdownSeconds);
            AddBit(c, _db.Config.MuteOtherApps);
            AddBit(c, _db.Config.CoinEnabled);
            AddInt(c, _db.Config.CoinPulseCentavos);
            AddInt(c, _db.Config.CoinArmSeconds);
            AddStr(c, _db.Config.CoinComPort);
            AddInt(c, _db.Config.CoinInsertSeconds);
            AddInt(c, _db.Config.PanelLogoutSeconds);
            return c;
        }

        private void SyncConfig(DbConnection cn, DbTransaction tx)
        {
            string js = _json.Serialize(_db.Config);
            if (js == _configSnap) return;
            using (DbCommand c = ConfigCommand(cn, tx)) c.ExecuteNonQuery();
        }

        private void SyncPcs(DbConnection cn, DbTransaction tx)
        {
            HashSet<int> seen = new HashSet<int>();
            foreach (Pc p in _db.Pcs)
            {
                seen.Add(p.Id);
                string js = _json.Serialize(p);
                string old;
                if (_pcSnap.TryGetValue(p.Id, out old) && old == js) continue;

                using (DbCommand c = Cmd(cn, tx,
                    "INSERT INTO pcs (id,name,token_hash,token_plain,mac_address,pending_command,screen_watch,last_seen,status,assigned_customer) VALUES (?,?,?,?,?,?,?,?,?,?) " +
                    "ON DUPLICATE KEY UPDATE name=VALUES(name),token_hash=VALUES(token_hash)," +
                    "token_plain=VALUES(token_plain),mac_address=VALUES(mac_address)," +
                    "pending_command=VALUES(pending_command),screen_watch=VALUES(screen_watch)," +
                    "last_seen=VALUES(last_seen),status=VALUES(status)," +
                    "assigned_customer=VALUES(assigned_customer)"))
                {
                    AddInt(c, p.Id); AddStr(c, p.Name); AddStr(c, p.TokenHash); AddStr(c, p.TokenPlain);
                    AddStr(c, p.MacAddress); AddStr(c, p.PendingCommand);
                    AddInt(c, p.ScreenWatch ? 1 : 0);
                    AddLong(c, p.LastSeen); AddStr(c, p.Status); AddInt(c, p.AssignedCustomer);
                    c.ExecuteNonQuery();
                }
            }
            foreach (int gone in _pcSnap.Keys.Where(k => !seen.Contains(k)).ToList())
            {
                using (DbCommand c = Cmd(cn, tx, "DELETE FROM pcs WHERE id=?"))
                {
                    AddInt(c, gone); c.ExecuteNonQuery();
                }
            }
        }

        private void SyncCustomers(DbConnection cn, DbTransaction tx)
        {
            HashSet<int> seen = new HashSet<int>();
            foreach (Customer x in _db.Customers)
            {
                seen.Add(x.Id);
                string js = _json.Serialize(x);
                string old;
                if (_custSnap.TryGetValue(x.Id, out old) && old == js) continue;

                using (DbCommand c = Cmd(cn, tx,
                    "INSERT INTO customers (id,username,pin_hash,pin_salt,pin_plain,`role`,balance_minutes,status,created_at) " +
                    "VALUES (?,?,?,?,?,?,?,?,?) ON DUPLICATE KEY UPDATE username=VALUES(username)," +
                    "pin_hash=VALUES(pin_hash),pin_salt=VALUES(pin_salt),pin_plain=VALUES(pin_plain)," +
                    "`role`=VALUES(`role`),balance_minutes=VALUES(balance_minutes)," +
                    "status=VALUES(status),created_at=VALUES(created_at)"))
                {
                    AddInt(c, x.Id); AddStr(c, x.Username); AddStr(c, x.PinHash); AddStr(c, x.PinSalt);
                    AddStr(c, x.PinPlain); AddStr(c, x.Role);
                    AddInt(c, x.BalanceMinutes); AddStr(c, x.Status); AddLong(c, x.CreatedAt);
                    c.ExecuteNonQuery();
                }
            }
            foreach (int gone in _custSnap.Keys.Where(k => !seen.Contains(k)).ToList())
            {
                using (DbCommand c = Cmd(cn, tx, "DELETE FROM customers WHERE id=?"))
                {
                    AddInt(c, gone); c.ExecuteNonQuery();
                }
            }
        }

        private void SyncSessions(DbConnection cn, DbTransaction tx)
        {
            HashSet<string> seen = new HashSet<string>();
            foreach (Session s in _db.Sessions)
            {
                seen.Add(s.Id);
                string js = _json.Serialize(s);
                string old;
                if (_sessSnap.TryGetValue(s.Id, out old) && old == js) continue;

                using (DbCommand c = Cmd(cn, tx,
                    "INSERT INTO sessions (id,pc_id,customer_id,started_at,planned_minutes,last_seen,actual_seconds,status) " +
                    "VALUES (?,?,?,?,?,?,?,?) ON DUPLICATE KEY UPDATE pc_id=VALUES(pc_id)," +
                    "customer_id=VALUES(customer_id),started_at=VALUES(started_at)," +
                    "planned_minutes=VALUES(planned_minutes),last_seen=VALUES(last_seen)," +
                    "actual_seconds=VALUES(actual_seconds),status=VALUES(status)"))
                {
                    AddStr(c, s.Id); AddInt(c, s.PcId); AddInt(c, s.CustomerId);
                    AddLong(c, s.StartedAt); AddInt(c, s.PlannedMinutes); AddLong(c, s.LastSeen);
                    AddInt(c, s.ActualSeconds); AddStr(c, s.Status);
                    c.ExecuteNonQuery();
                }
            }
            foreach (string gone in _sessSnap.Keys.Where(k => !seen.Contains(k)).ToList())
            {
                using (DbCommand c = Cmd(cn, tx, "DELETE FROM sessions WHERE id=?"))
                {
                    AddStr(c, gone); c.ExecuteNonQuery();
                }
            }
        }

        private void SyncVouchers(DbConnection cn, DbTransaction tx)
        {
            HashSet<string> seen = new HashSet<string>();
            foreach (Voucher v in _db.Vouchers)
            {
                seen.Add(v.Code);
                string js = _json.Serialize(v);
                string old;
                if (_vouchSnap.TryGetValue(v.Code, out old) && old == js) continue;

                using (DbCommand c = Cmd(cn, tx,
                    "INSERT INTO vouchers (code,minutes,value_centavos,batch,created_at,expires_at,status,redeemed_at,redeemed_by,exported_at) " +
                    "VALUES (?,?,?,?,?,?,?,?,?,?) ON DUPLICATE KEY UPDATE minutes=VALUES(minutes)," +
                    "value_centavos=VALUES(value_centavos),batch=VALUES(batch),created_at=VALUES(created_at)," +
                    "expires_at=VALUES(expires_at),status=VALUES(status),redeemed_at=VALUES(redeemed_at)," +
                    "redeemed_by=VALUES(redeemed_by),exported_at=VALUES(exported_at)"))
                {
                    AddStr(c, v.Code); AddInt(c, v.Minutes); AddInt(c, v.ValueCentavos);
                    AddStr(c, v.Batch); AddLong(c, v.CreatedAt); AddLong(c, v.ExpiresAt);
                    AddStr(c, v.Status); AddLong(c, v.RedeemedAt); AddInt(c, v.RedeemedBy);
                    AddLong(c, v.ExportedAt);
                    c.ExecuteNonQuery();
                }
            }
            foreach (string gone in _vouchSnap.Keys.Where(k => !seen.Contains(k)).ToList())
            {
                using (DbCommand c = Cmd(cn, tx, "DELETE FROM vouchers WHERE code=?"))
                {
                    AddStr(c, gone); c.ExecuteNonQuery();
                }
            }
        }

        private void SyncCoins(DbConnection cn, DbTransaction tx)
        {
            // Append + reassign only. A coin that arrived is never deleted, so the
            // day's takings can always be reconciled against the ledger.
            foreach (CoinEvent e in _db.Coins)
            {
                string js = _json.Serialize(e);
                string old;
                if (_coinSnap.TryGetValue(e.Id, out old) && old == js) continue;

                using (DbCommand c = Cmd(cn, tx,
                    "INSERT INTO coin_events (id,at,pulses,centavos,minutes,pc_id,customer_id,note) " +
                    "VALUES (?,?,?,?,?,?,?,?) ON DUPLICATE KEY UPDATE pulses=VALUES(pulses)," +
                    "centavos=VALUES(centavos),minutes=VALUES(minutes),pc_id=VALUES(pc_id)," +
                    "customer_id=VALUES(customer_id),note=VALUES(note)"))
                {
                    AddStr(c, e.Id); AddLong(c, e.At); AddInt(c, e.Pulses); AddInt(c, e.Centavos);
                    AddInt(c, e.Minutes); AddInt(c, e.PcId); AddInt(c, e.CustomerId); AddStr(c, e.Note);
                    c.ExecuteNonQuery();
                }
            }
        }

        private void SyncLedger(DbConnection cn, DbTransaction tx)
        {
            foreach (LedgerEntry e in _db.Ledger)
            {
                if (e.Id <= _ledgerMax) continue;
                using (DbCommand c = Cmd(cn, tx,
                    "INSERT INTO ledger (id,customer_id,minutes_delta,centavos_delta,kind,ref,balance_after,created_at) " +
                    "VALUES (?,?,?,?,?,?,?,?)"))
                {
                    AddLong(c, e.Id); AddInt(c, e.CustomerId); AddInt(c, e.MinutesDelta);
                    AddInt(c, e.CentavosDelta); AddStr(c, e.Kind); AddStr(c, e.Ref);
                    AddInt(c, e.BalanceAfter); AddLong(c, e.CreatedAt);
                    c.ExecuteNonQuery();
                }
            }
        }

        private void BuildSnapshots()
        {
            _configSnap = _json.Serialize(_db.Config);
            _pcSnap = _db.Pcs.ToDictionary(p => p.Id, p => _json.Serialize(p));
            _custSnap = _db.Customers.ToDictionary(x => x.Id, x => _json.Serialize(x));
            _sessSnap = _db.Sessions.ToDictionary(s => s.Id, s => _json.Serialize(s));
            _vouchSnap = _db.Vouchers.ToDictionary(v => v.Code, v => _json.Serialize(v));
            _coinSnap = _db.Coins.ToDictionary(c => c.Id, c => _json.Serialize(c));
            _ledgerMax = _db.Ledger.Count == 0 ? 0 : _db.Ledger.Max(e => e.Id);
        }

        // ------------------------------------------------------------- parameters

        private static void EnsureColumn(DbConnection cn, string table, string column, string definition)
        {
            try
            {
                using (DbCommand c = Cmd(cn, null,
                    "SELECT COUNT(*) FROM INFORMATION_SCHEMA.COLUMNS " +
                    "WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME=? AND COLUMN_NAME=?"))
                {
                    AddStr(c, table);
                    AddStr(c, column);
                    object v = c.ExecuteScalar();
                    if (v != null && Convert.ToInt32(v) > 0) return;
                }
                using (DbCommand c = Cmd(cn, null,
                    "ALTER TABLE " + table + " ADD COLUMN `" + column + "` " + definition))
                    c.ExecuteNonQuery();
            }
            catch { }
        }

        private static void AddInt(DbCommand c, int v)
        {
            DbParameter p = c.CreateParameter();
            p.ParameterName = "p" + c.Parameters.Count;
            p.DbType = DbType.Int32;
            p.Value = v;
            c.Parameters.Add(p);
        }

        private static void AddLong(DbCommand c, long v)
        {
            DbParameter p = c.CreateParameter();
            p.ParameterName = "p" + c.Parameters.Count;
            p.DbType = DbType.Int64;
            p.Value = v;
            c.Parameters.Add(p);
        }

        private static void AddStr(DbCommand c, string v)
        {
            DbParameter p = c.CreateParameter();
            p.ParameterName = "p" + c.Parameters.Count;
            p.DbType = DbType.String;
            p.Size = 4000;
            p.Value = v == null ? "" : v;
            c.Parameters.Add(p);
        }

        private static void AddBit(DbCommand c, bool v)
        {
            DbParameter p = c.CreateParameter();
            p.ParameterName = "p" + c.Parameters.Count;
            p.DbType = DbType.Int32;
            p.Value = v ? 1 : 0;
            c.Parameters.Add(p);
        }
    }
}
