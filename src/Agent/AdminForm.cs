using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using System.Web.Script.Serialization;

namespace Pisonet.Agent
{
    public class AdminForm : Form
    {
        private static readonly Color Bg = Theme.Bg;
        private static readonly Color Fg = Theme.Fg;
        private static readonly Color Dim = Theme.Dim;
        private static readonly Color Accent = Theme.Accent;
        private static readonly Color Bad = Theme.Bad;
        private static readonly Color Field = Theme.Tile;

        private readonly AgentConfig _cfg;
        private readonly bool _firstRun;

        private Panel _loginPanel;
        private TextBox _userBox;
        private TextBox _passBox;
        private Label _loginStatus;

        private Panel _mainPanel;
        private TabControl _tabs;

        // settings
        private TextBox _sServer;
        private Label _sMac;
        private TextBox _sPcName;
        private TextBox _sTimerUrl;
        private TextBox _sTimerToken;
        private CheckBox _sFull;
        private CheckBox _sNoRightClick;
        private CheckBox _sNoDownloads;
        private CheckBox _sNoTaskMgr;
        private ComboBox _sStart;
        private Label _sLockHint;
        private Timer _stampWatch;
        private int _stampTries;
        private DateTime _stampSince;
        private CheckBox _sMuteApps;

        // Shop-wide config read back from the server so a save can resend the
        // other fields intact; POST /config rejects a request that omits them.
        private int _cfgCentavos, _cfgMin, _cfgMax, _cfgIdle;
        private bool _cfgRefund, _cfgLoaded;
        private Label _sStatus;

        private string _adminToken = "";

        // accounts
        private TextBox _aSearch;
        private ListView _aList;
        private Label _aStatus;

        public AdminForm(AgentConfig cfg, bool firstRun)
            : this(cfg, firstRun, null, null)
        {
        }

        public AdminForm(AgentConfig cfg, bool firstRun, string preUser, string preToken)
        {
            _cfg = cfg;
            _firstRun = firstRun;

            Text = "GGAPZ NET CAFE - Admin";
            BackColor = Bg;
            ForeColor = Fg;
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            ClientSize = new Size(900, 620);

            BuildLogin();
            BuildMain();

            Controls.Add(_mainPanel);
            Controls.Add(_loginPanel);
            _mainPanel.Visible = false;

            if (!string.IsNullOrEmpty(preToken))
            {
                // The kiosk login already proved this is an admin account.
                _adminToken = preToken;
                if (!string.IsNullOrEmpty(preUser)) _userBox.Text = preUser;
                _loginPanel.Visible = false;
                _mainPanel.Visible = true;
                LoadSettings();
                LoadCustomers();
                _tabs.SelectedIndex = 1;
            }
            else if (_firstRun)
            {
                // No server settings yet: open Settings directly so the PC can be configured.
                _loginPanel.Visible = false;
                _mainPanel.Visible = true;
                LoadSettings();
                _tabs.SelectedIndex = 0;
                SetSettings("Fill in the server address and this PC's name, then Save. The server recognises this PC by its MAC address.", false);
            }
        }

        // ------------------------------------------------------------------ login

        private void BuildLogin()
        {
            _loginPanel = new Panel();
            _loginPanel.Dock = DockStyle.Fill;
            _loginPanel.BackColor = Bg;

            TableLayoutPanel t = new TableLayoutPanel();
            t.Dock = DockStyle.Fill;
            t.ColumnCount = 1;
            t.RowCount = 7;
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            t.RowStyles.Add(new RowStyle(SizeType.Percent, 26));
            t.RowStyles.Add(new RowStyle(SizeType.Absolute, 60));
            t.RowStyles.Add(new RowStyle(SizeType.Absolute, 52));
            t.RowStyles.Add(new RowStyle(SizeType.Absolute, 52));
            t.RowStyles.Add(new RowStyle(SizeType.Absolute, 56));
            t.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
            t.RowStyles.Add(new RowStyle(SizeType.Percent, 26));

            Label title = new Label();
            title.Text = "ADMIN";
            title.Font = new Font("Segoe UI", 26f, FontStyle.Bold);
            title.ForeColor = Accent;
            title.TextAlign = ContentAlignment.MiddleCenter;
            title.Size = new Size(500, 56);
            title.Anchor = AnchorStyles.None;
            t.Controls.Add(title, 0, 1);

            _userBox = MakeText("admin");
            _userBox.Width = 300;
            _userBox.Anchor = AnchorStyles.None;
            t.Controls.Add(_userBox, 0, 2);

            _passBox = MakeText("");
            _passBox.Width = 300;
            _passBox.PasswordChar = '\u25CF';
            _passBox.Anchor = AnchorStyles.None;
            t.Controls.Add(_passBox, 0, 3);

            Button login = MakeButton("LOGIN", true);
            login.AutoSize = false;
            login.Size = new Size(300, 42);
            login.Anchor = AnchorStyles.None;
            login.Click += delegate { DoLogin(); };
            t.Controls.Add(login, 0, 4);

            _loginStatus = new Label();
            _loginStatus.Font = new Font("Segoe UI", 10f);
            _loginStatus.ForeColor = Dim;
            _loginStatus.TextAlign = ContentAlignment.MiddleCenter;
            _loginStatus.Size = new Size(700, 34);
            _loginStatus.Anchor = AnchorStyles.None;
            t.Controls.Add(_loginStatus, 0, 5);

            _loginPanel.Controls.Add(t);
        }

        private void DoLogin()
        {
            string u = _userBox.Text.Trim();
            string p = _passBox.Text;

            if (Machine.Mac() == "")
            {
                _loginStatus.Text = "This PC has no usable network card address. Check the network adapter and try again.";
                _loginStatus.ForeColor = Bad;
                return;
            }

            try
            {
                Dictionary<string, object> d = AgentCall("/admin/login", new { username = u, pin = p });
                if (!Ok(d))
                {
                    _loginStatus.Text = Str(d, "message");
                    _loginStatus.ForeColor = Bad;
                    return;
                }
                _adminToken = Str(d, "adminToken");
            }
            catch (Exception ex)
            {
                _loginStatus.Text = "Server unreachable: " + ex.Message;
                _loginStatus.ForeColor = Bad;
                return;
            }

            _loginPanel.Visible = false;
            _mainPanel.Visible = true;
            LoadSettings();
            LoadCustomers();
        }

        // ------------------------------------------------------------------ main

        private void BuildMain()
        {
            _mainPanel = new Panel();
            _mainPanel.Dock = DockStyle.Fill;
            _mainPanel.BackColor = Bg;

            _tabs = new TabControl();
            _tabs.Dock = DockStyle.Fill;
            _tabs.Font = new Font("Segoe UI", 10f);

            TabPage settings = new TabPage("Settings");
            settings.BackColor = Bg;
            settings.ForeColor = Fg;
            BuildSettings(settings);

            TabPage accounts = new TabPage("Accounts");
            accounts.BackColor = Bg;
            accounts.ForeColor = Fg;
            BuildAccounts(accounts);

            _tabs.TabPages.Add(settings);
            _tabs.TabPages.Add(accounts);
            _mainPanel.Controls.Add(_tabs);
        }

        // ------------------------------------------------------------------ settings

        private void BuildSettings(TabPage page)
        {
            TableLayoutPanel t = new TableLayoutPanel();
            t.Dock = DockStyle.Fill;
            t.Padding = new Padding(18);
            t.ColumnCount = 2;
            t.RowCount = 15;
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 170));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (int i = 0; i < 15; i++) t.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
            // The button row and the status line need more room than a normal
            // row: a 43 px button in a 32 px row gets cut in half.
            t.RowStyles[13] = new RowStyle(SizeType.Absolute, 54);
            t.RowStyles[14] = new RowStyle(SizeType.Absolute, 40);

            AddRow(t, 0, "Server URL", out _sServer);
            AddMachineRow(t, 1);
            AddRow(t, 2, "PC name", out _sPcName);
            AddRow(t, 3, "Timer URL", out _sTimerUrl);
            AddRow(t, 4, "Timer token", out _sTimerToken);

            AddSectionLabel(t, 5, "This PC (this machine)");

            _sFull = new CheckBox();
            _sFull.Text = "Full screen kiosk";
            _sFull.ForeColor = Fg;
            _sFull.Dock = DockStyle.Fill;
            t.Controls.Add(_sFull, 1, 5);

            // One drop-down instead of three cramped radio buttons: only one of
            // these can be true at a time, and the long labels did not fit side
            // by side on one line.
            Label startLbl = new Label();
            startLbl.Text = "When Windows starts";
            startLbl.ForeColor = Fg;
            startLbl.TextAlign = ContentAlignment.MiddleLeft;
            startLbl.Dock = DockStyle.Fill;
            t.Controls.Add(startLbl, 0, 6);

            _sStart = new ComboBox();
            _sStart.DropDownStyle = ComboBoxStyle.DropDownList;
            _sStart.FlatStyle = FlatStyle.Flat;
            _sStart.BackColor = Bg;
            _sStart.ForeColor = Fg;
            _sStart.Font = new Font("Segoe UI", 10f);
            _sStart.Dock = DockStyle.Fill;
            _sStart.Items.Add("Do not start automatically");
            _sStart.Items.Add("Start with Windows (this signed-in user)");
            _sStart.Items.Add("Start with Windows, keep running (restarts in ~2 s if closed)");
            t.Controls.Add(_sStart, 1, 6);

            _sNoRightClick = new CheckBox();
            _sNoRightClick.Text = "Disable right-click menus";
            _sNoRightClick.ForeColor = Fg;
            _sNoRightClick.Dock = DockStyle.Fill;
            t.Controls.Add(_sNoRightClick, 1, 7);

            _sNoDownloads = new CheckBox();
            _sNoDownloads.Text = "Block downloads in Brave (all drives)";
            _sNoDownloads.ForeColor = Fg;
            _sNoDownloads.Dock = DockStyle.Fill;
            t.Controls.Add(_sNoDownloads, 1, 8);

            _sNoTaskMgr = new CheckBox();
            _sNoTaskMgr.Text = "Disable Task Manager (customers cannot end the kiosk)";
            _sNoTaskMgr.ForeColor = Fg;
            _sNoTaskMgr.Dock = DockStyle.Fill;
            t.Controls.Add(_sNoTaskMgr, 1, 9);
            // Says plainly which lockdowns are actually in force, because the
            // registry ones cannot be written without administrator rights.
            _sLockHint = new Label();
            _sLockHint.ForeColor = Dim;
            _sLockHint.Dock = DockStyle.Fill;
            _sLockHint.TextAlign = ContentAlignment.MiddleLeft;
            _sLockHint.Font = new Font("Segoe UI", 8.5f);
            t.Controls.Add(_sLockHint, 1, 10);

            AddSectionLabel(t, 11, "Shop-wide (server)");

            _sMuteApps = new CheckBox();
            _sMuteApps.Text = "Mute other apps at login (games, YouTube)";
            _sMuteApps.ForeColor = Fg;
            _sMuteApps.Dock = DockStyle.Fill;
            t.Controls.Add(_sMuteApps, 1, 11);

            FlowLayoutPanel row = new FlowLayoutPanel();
            row.Dock = DockStyle.Fill;
            row.WrapContents = false;

            Button save = MakeButton("Save settings", true);
            save.Click += delegate { SaveSettings(); };
            row.Controls.Add(save);

            Button test = MakeButton("Test connection", false);
            test.Click += delegate { TestConnection(); };
            row.Controls.Add(test);

            // The three lockdowns above live in Windows policies, which the
            // customer account cannot write, so this is the one button that
            // asks for administrator rights.
            Button lockBtn = MakeButton("Apply lockdown (admin)", false);
            lockBtn.Click += delegate { ApplyLockdown(); };
            row.Controls.Add(lockBtn);

            t.Controls.Add(row, 1, 13);

            _sStatus = new Label();
            _sStatus.ForeColor = Dim;
            _sStatus.Dock = DockStyle.Fill;
            _sStatus.TextAlign = ContentAlignment.MiddleLeft;
            t.Controls.Add(_sStatus, 1, 14);

            page.Controls.Add(t);
        }

        private static void AddSectionLabel(TableLayoutPanel t, int row, string text)
        {
            Label lbl = new Label();
            lbl.Text = text;
            lbl.ForeColor = Dim;
            lbl.Font = new Font("Segoe UI", 8.5f, FontStyle.Bold);
            lbl.TextAlign = ContentAlignment.MiddleLeft;
            lbl.Dock = DockStyle.Fill;
            t.Controls.Add(lbl, 0, row);
        }

        // Read-only: this PC's network card address is what the server pairs it
        // with, so the operator can see it and copy it into the counter page if
        // they ever need to.
        private void AddMachineRow(TableLayoutPanel t, int row)
        {
            Label l = new Label();
            l.Text = "This PC's MAC";
            l.ForeColor = Dim;
            l.TextAlign = ContentAlignment.MiddleLeft;
            l.Dock = DockStyle.Fill;
            t.Controls.Add(l, 0, row);

            _sMac = new Label();
            _sMac.ForeColor = Fg;
            _sMac.TextAlign = ContentAlignment.MiddleLeft;
            _sMac.Dock = DockStyle.Fill;
            _sMac.Font = new Font("Consolas", 11f);
            t.Controls.Add(_sMac, 1, row);
        }

        private void AddRow(TableLayoutPanel t, int row, string label, out TextBox box)
        {
            Label l = new Label();
            l.Text = label;
            l.ForeColor = Dim;
            l.TextAlign = ContentAlignment.MiddleLeft;
            l.Dock = DockStyle.Fill;
            t.Controls.Add(l, 0, row);

            box = MakeText("");
            box.Dock = DockStyle.Fill;
            t.Controls.Add(box, 1, row);
        }

        private void LoadSettings()
        {
            _sServer.Text = _cfg.ServerUrl;
            _sMac.Text = Machine.Mac() == "" ? "no network card found" : Machine.Mac();
            _sPcName.Text = _cfg.PcName;
            _sTimerUrl.Text = _cfg.TimerUrl;
            _sTimerToken.Text = _cfg.TimerToken;
            _sFull.Checked = _cfg.FullScreen;
            RefreshLockState();

            _cfgLoaded = false;
            _sMuteApps.Checked = true;
            _sMuteApps.Enabled = false;

            // On a first run there is no admin token yet, so the shop config is
            // not readable and the switches stay disabled rather than erroring.
            if (!string.IsNullOrEmpty(_adminToken)) LoadShopConfig();
        }

        // Read the shop-wide config so the two checkboxes start in the real
        // state and so a save can resend the numeric fields unchanged.
        private void LoadShopConfig()
        {
            try
            {
                Dictionary<string, object> d = AdminCall("GET", "/config", null);
                if (!Ok(d)) { SetSettings("Could not read shop config from the server.", true); return; }

                _cfgCentavos = Int(d, "centavosPerMinute");
                _cfgMin = Int(d, "minMinutes");
                _cfgMax = Int(d, "maxMinutes");
                _cfgIdle = Int(d, "idleShutdownSeconds");
                _cfgRefund = Bool(d, "refundUnused");
                _cfgLoaded = _cfgCentavos > 0 && _cfgMin > 0 && _cfgMax >= _cfgMin;

                _sMuteApps.Checked = !d.ContainsKey("muteOtherApps") || Bool(d, "muteOtherApps");
                _sMuteApps.Enabled = _cfgLoaded;

                if (!_cfgLoaded)
                    SetSettings("Shop config came back incomplete; the server switch is disabled.", true);
                else
                    SetSettings("Shop config loaded from the server.", false);
            }
            catch (Exception ex)
            {
                SetSettings("Cannot read shop config: " + ex.Message, true);
            }
        }

        // Everything the panel shows about this machine is read back from
        // Windows instead of remembered, so it cannot drift from reality.
        private void RefreshLockState()
        {
            int mode = Startup.Mode();
            _sStart.SelectedIndex = mode == Startup.ModeWatchdog ? 2 : (mode == Startup.ModeUser ? 1 : 0);
            _sNoRightClick.Checked = _cfg.BlockRightClick;
            _sNoDownloads.Checked = ClientLock.DownloadsBlocked();
            _sNoTaskMgr.Checked = ClientLock.TaskManagerDisabled();
            UpdateLockHint();
        }

        private void UpdateLockHint()
        {
            bool desk = ClientLock.RightClickBlocked();
            bool dl = ClientLock.DownloadsBlocked();
            bool tm = ClientLock.TaskManagerDisabled();

            bool pending = (_sNoRightClick.Checked && !desk)
                        || (_sNoDownloads.Checked && !dl)
                        || (_sNoTaskMgr.Checked && !tm);

            string txt = "In force:  Task Manager " + (tm ? "off" : "on") +
                         "  \u00b7  desktop right-click " + (desk ? "blocked" : "allowed") +
                         "  \u00b7  Brave downloads " + (dl ? "blocked" : "allowed");
            if (pending) txt += "   -   click Apply lockdown (admin)";

            _sLockHint.Text = txt;
            _sLockHint.ForeColor = pending ? Theme.Accent : Dim;
        }

        private int DesiredMode()
        {
            if (_sStart.SelectedIndex == 2) return Startup.ModeWatchdog;
            if (_sStart.SelectedIndex == 1) return Startup.ModeUser;
            return Startup.ModeOff;
        }

        private void ApplyLockdown()
        {
            SetSettings("Waiting for the administrator prompt - the desktop may restart briefly...", false);
            Application.DoEvents();

            ClientLock.ClearStamp();
            string err = ClientLock.ApplyElevated(_sNoRightClick.Checked, _sNoTaskMgr.Checked, _sNoDownloads.Checked);
            if (err != "") { SetSettings(err, true); return; }

            _stampSince = DateTime.Now;
            _stampTries = 0;
            if (_stampWatch == null)
            {
                _stampWatch = new Timer();
                _stampWatch.Interval = 1000;
                _stampWatch.Tick += delegate { WatchStamp(); };
            }
            _stampWatch.Start();
        }

        // The elevated helper writes a stamp file when it finishes. Waiting for
        // that is the only way to tell "operator declined the prompt" apart from
        // "it ran, and here is what changed".
        private void WatchStamp()
        {
            _stampTries++;
            if (ClientLock.StampIsNewerThan(_stampSince))
            {
                _stampWatch.Stop();
                RefreshLockState();
                SetSettings("Client lockdown applied.  Task Manager " +
                            (ClientLock.TaskManagerDisabled() ? "off" : "on") + ", desktop right-click " +
                            (ClientLock.RightClickBlocked() ? "blocked" : "allowed") + ", Brave downloads " +
                            (ClientLock.DownloadsBlocked() ? "blocked" : "allowed") + ".", false);
                return;
            }
            if (_stampTries > 120)
            {
                _stampWatch.Stop();
                SetSettings("No result came back - the administrator prompt was probably declined.", true);
            }
        }

        private static bool Bool(Dictionary<string, object> d, string key)
        {
            object v;
            if (d == null || !d.TryGetValue(key, out v) || v == null) return false;
            if (v is bool) return (bool)v;
            bool parsed;
            return bool.TryParse(v.ToString(), out parsed) && parsed;
        }

        private void SaveSettings()
        {
            _cfg.ServerUrl = _sServer.Text.Trim();
            // No PC token any more: the server pairs this PC by its MAC address.
            _cfg.PcName = _sPcName.Text.Trim();
            _cfg.TimerUrl = _sTimerUrl.Text.Trim();
            _cfg.TimerToken = _sTimerToken.Text.Trim();
            _cfg.FullScreen = _sFull.Checked;
            // Ignoring right-clicks inside the kiosk's own windows is ours to
            // do, so it takes effect the instant this saves.
            _cfg.BlockRightClick = _sNoRightClick.Checked;
            _cfg.Save();

            // Startup: all three modes are per-user, so no elevation is needed.
            int want = DesiredMode();
            string startupErr = Startup.Apply(want);

            // The three registry lockdowns do need rights; say so plainly rather
            // than saving a preference that silently does nothing.
            bool needsAdmin = (_sNoRightClick.Checked && !ClientLock.RightClickBlocked())
                           || (_sNoDownloads.Checked && !ClientLock.DownloadsBlocked())
                           || (_sNoTaskMgr.Checked && !ClientLock.TaskManagerDisabled());

            RefreshLockState();

            string baseMsg;
            if (startupErr != "") baseMsg = startupErr;
            else if (needsAdmin) baseMsg = "Saved. 'Apply lockdown (admin)' is still needed for the ticked items.";
            else baseMsg = "Settings saved.";
            SetSettings(baseMsg, startupErr != "" || needsAdmin);

            // Then the shop-wide switches, if we ever managed to read them.
            if (_cfgLoaded)
            {
                try
                {
                    Dictionary<string, object> r = AdminCall("POST", "/config", new
                    {
                        centavosPerMinute = _cfgCentavos,
                        minMinutes = _cfgMin,
                        maxMinutes = _cfgMax,
                        refundUnused = _cfgRefund,
                        idleShutdownSeconds = _cfgIdle,
                        muteOtherApps = _sMuteApps.Checked
                    });
                    SetSettings(Ok(r)
                        ? baseMsg + " Shop switches updated."
                        : baseMsg + " But the server refused the shop switches: " + Str(r, "message"),
                        Ok(r) && !needsAdmin && startupErr == "");

                    // Tell the kiosk on this PC so the new switch takes effect now
                    // rather than only after the panel is closed.
                    KioskForm owner = Owner as KioskForm;
                    if (owner != null) owner.ReloadShopSwitches();
                }
                catch (Exception ex)
                {
                    SetSettings("Local settings saved, but shop config failed: " + ex.Message, true);
                }
            }

            if (startupErr != "") SetSettings(startupErr, true);
        }
        private void TestConnection()
        {
            try
            {
                string url = _sServer.Text.Trim().TrimEnd('/') + "/api/ping";
                string text = Http.Get(url, null, null);
                SetSettings(text.IndexOf("\"ok\":true", StringComparison.OrdinalIgnoreCase) >= 0
                    ? "Server reachable." : "Unexpected reply: " + text, false);
            }
            catch (Exception ex)
            {
                SetSettings("Cannot reach server: " + ex.Message, true);
            }
        }

        // ------------------------------------------------------------------ accounts

        private void BuildAccounts(TabPage page)
        {
            Panel top = new Panel();
            top.Dock = DockStyle.Top;
            top.Height = 46;
            top.Padding = new Padding(10, 8, 10, 8);

            _aSearch = MakeText("");
            _aSearch.Width = 260;
            _aSearch.Left = 10;
            _aSearch.Top = 8;
            top.Controls.Add(_aSearch);

            Button find = MakeButton("Search", false);
            find.Left = 280;
            find.Top = 6;
            find.Click += delegate { LoadCustomers(); };
            top.Controls.Add(find);

            Button refresh = MakeButton("Refresh", false);
            refresh.Left = 380;
            refresh.Top = 6;
            refresh.Click += delegate { LoadCustomers(); };
            top.Controls.Add(refresh);

            _aList = new ListView();
            _aList.Dock = DockStyle.Fill;
            _aList.View = View.Details;
            _aList.FullRowSelect = true;
            _aList.GridLines = true;
            _aList.HideSelection = false;
            _aList.BackColor = Field;
            _aList.ForeColor = Fg;
            _aList.Columns.Add("ID", 50);
            _aList.Columns.Add("Username", 160);
            _aList.Columns.Add("PIN", 80);
            _aList.Columns.Add("Role", 70);
            _aList.Columns.Add("Balance", 100);
            _aList.Columns.Add("Status", 80);

            Panel bottom = new Panel();
            bottom.Dock = DockStyle.Bottom;
            bottom.Height = 96;
            bottom.Padding = new Padding(10, 6, 10, 6);

            FlowLayoutPanel pesos = new FlowLayoutPanel();
            pesos.Dock = DockStyle.Top;
            pesos.Height = 40;
            pesos.WrapContents = false;
            AddPesoButton(pesos, 1, 5);
            AddPesoButton(pesos, 5, 25);
            AddPesoButton(pesos, 10, 50);
            AddPesoButton(pesos, 20, 100);
            AddPesoButton(pesos, 50, 250);
            AddPesoButton(pesos, 100, 500);
            bottom.Controls.Add(pesos);

            FlowLayoutPanel actions = new FlowLayoutPanel();
            actions.Dock = DockStyle.Top;
            actions.Height = 40;
            actions.WrapContents = false;

            Button hist = MakeButton("History", false);
            hist.Click += delegate { ShowHistory(); };
            actions.Controls.Add(hist);

            Button reset = MakeButton("Reset PIN", false);
            reset.Click += delegate { ResetPin(); };
            actions.Controls.Add(reset);

            _aStatus = new Label();
            _aStatus.ForeColor = Dim;
            _aStatus.AutoSize = true;
            _aStatus.Margin = new Padding(12, 10, 0, 0);
            actions.Controls.Add(_aStatus);

            bottom.Controls.Add(actions);

            page.Controls.Add(_aList);
            page.Controls.Add(top);
            page.Controls.Add(bottom);
        }

        private void AddPesoButton(FlowLayoutPanel row, int peso, int minutes)
        {
            Button b = MakeButton("+P" + peso + " (" + minutes + "m)", false);
            b.Click += delegate { Topup(minutes, peso * 100); };
            row.Controls.Add(b);
        }

        private void LoadCustomers()
        {
            if (!HasToken()) return;
            try
            {
                Dictionary<string, object> d = AdminCall("GET", "/customers", null);
                if (!Ok(d))
                {
                    SetAcct(Str(d, "message"), true);
                    return;
                }

                List<Dictionary<string, object>> arr = DictList(d.ContainsKey("customers") ? d["customers"] : null);
                string q = _aSearch.Text.Trim();

                _aList.BeginUpdate();
                _aList.Items.Clear();
                foreach (Dictionary<string, object> c in arr)
                {
                    string name = Str(c, "username");
                    if (q.Length > 0 && name.IndexOf(q, StringComparison.OrdinalIgnoreCase) < 0) continue;

                    ListViewItem it = new ListViewItem(Int(c, "id").ToString());
                    it.SubItems.Add(name);
                    it.SubItems.Add(Str(c, "pinPlain"));
                    it.SubItems.Add(Str(c, "role"));
                    it.SubItems.Add(Int(c, "balanceMinutes") + " min");
                    it.SubItems.Add(Str(c, "status"));
                    it.Tag = Int(c, "id");
                    _aList.Items.Add(it);
                }
                _aList.EndUpdate();
                SetAcct(_aList.Items.Count + " account(s).", false);
            }
            catch (Exception ex)
            {
                SetAcct("Server error: " + ex.Message, true);
            }
        }

        private int SelectedId()
        {
            if (_aList.SelectedItems.Count == 0) return 0;
            object tag = _aList.SelectedItems[0].Tag;
            return tag is int ? (int)tag : 0;
        }

        private void Topup(int minutes, int centavos)
        {
            int id = SelectedId();
            if (id <= 0)
            {
                SetAcct("Select an account first.", true);
                return;
            }
            try
            {
                Dictionary<string, object> d = AdminCall("POST", "/customers/topup",
                    new { id = id, minutes = minutes, centavos = centavos });
                if (Ok(d))
                {
                    SetAcct("Added " + minutes + " min. New balance: " + Int(d, "balanceMinutes") + " min.", false);
                    LoadCustomers();
                }
                else
                {
                    SetAcct(Str(d, "message"), true);
                }
            }
            catch (Exception ex)
            {
                SetAcct("Server error: " + ex.Message, true);
            }
        }

        private void ResetPin()
        {
            int id = SelectedId();
            if (id <= 0)
            {
                SetAcct("Select an account first.", true);
                return;
            }
            string pin = Prompt.Show("New PIN (4-16 chars, letters/numbers/symbols)", "Reset PIN");
            if (string.IsNullOrEmpty(pin)) return;
            try
            {
                Dictionary<string, object> d = AdminCall("POST", "/customers/resetpin",
                    new { id = id, pin = pin.Trim() });
                SetAcct(Ok(d) ? "PIN changed." : Str(d, "message"), !Ok(d));
            }
            catch (Exception ex)
            {
                SetAcct("Server error: " + ex.Message, true);
            }
        }

        private void ShowHistory()
        {
            int id = SelectedId();
            if (id <= 0)
            {
                SetAcct("Select an account first.", true);
                return;
            }
            try
            {
                Dictionary<string, object> d = AdminCall("GET", "/customers/history?id=" + id, null);
                if (!Ok(d))
                {
                    SetAcct(Str(d, "message"), true);
                    return;
                }
                ShowHistoryDialog(d);
            }
            catch (Exception ex)
            {
                SetAcct("Server error: " + ex.Message, true);
            }
        }

        private void ShowHistoryDialog(Dictionary<string, object> d)
        {
            Form f = new Form();
            f.Text = "Account history";
            f.ClientSize = new Size(720, 460);
            f.StartPosition = FormStartPosition.CenterParent;
            f.BackColor = Bg;
            f.ForeColor = Fg;

            Dictionary<string, object> c = d.ContainsKey("customer")
                ? d["customer"] as Dictionary<string, object> : null;
            string who = c == null ? "" : Str(c, "username");
            string bal = c == null ? "" : Int(c, "balanceMinutes") + " min";

            Label head = new Label();
            head.Dock = DockStyle.Top;
            head.Height = 34;
            head.Text = "  " + who + "   -   balance " + bal;
            head.Font = new Font("Segoe UI", 11f, FontStyle.Bold);
            head.ForeColor = Accent;
            head.TextAlign = ContentAlignment.MiddleLeft;

            ListView list = new ListView();
            list.Dock = DockStyle.Fill;
            list.View = View.Details;
            list.FullRowSelect = true;
            list.GridLines = true;
            list.BackColor = Field;
            list.ForeColor = Fg;
            list.Columns.Add("When", 140);
            list.Columns.Add("Type", 100);
            list.Columns.Add("Reference", 200);
            list.Columns.Add("Minutes", 80);
            list.Columns.Add("Pesos", 80);
            list.Columns.Add("Balance", 80);

            List<Dictionary<string, object>> arr = DictList(d.ContainsKey("ledger") ? d["ledger"] : null);
            foreach (Dictionary<string, object> e in arr)
            {
                ListViewItem it = new ListViewItem(When(Int64(e, "createdAt")));
                it.SubItems.Add(Str(e, "kind"));
                it.SubItems.Add(Str(e, "refId"));
                it.SubItems.Add(Int(e, "minutesDelta").ToString());
                it.SubItems.Add((Int(e, "centavosDelta") / 100.0).ToString("0.00"));
                it.SubItems.Add(Int(e, "balanceAfter") + " min");
                list.Items.Add(it);
            }

            f.Controls.Add(list);
            f.Controls.Add(head);
            f.ShowDialog(this);
        }

        // ------------------------------------------------------------------ helpers

        private bool HasToken()
        {
            if (!string.IsNullOrEmpty(_adminToken)) return true;
            SetAcct("Not logged in as admin. Close and log in again.", true);
            return false;
        }

        private Dictionary<string, object> AdminCall(string method, string path, object body)
        {
            string url = _cfg.ServerUrl.TrimEnd('/') + "/api/admin" + path;
            string text = method == "GET"
                ? Http.Get(url, "X-Admin-Token", _adminToken)
                : Http.Post(url, "X-Admin-Token", _adminToken, Ser(body));
            return Deser(text);
        }

        private Dictionary<string, object> AgentCall(string path, object body)
        {
            string url = _cfg.ServerUrl.TrimEnd('/') + "/api/agent" + path;
            // The server knows this PC by its network card address, so no token
            // has to be copied from the server into every kiosk.
            string text = Http.Post(url, "X-Pc-Mac", Machine.Mac(), Ser(body));
            return Deser(text);
        }

        private static string Ser(object body)
        {
            JavaScriptSerializer ser = new JavaScriptSerializer();
            return ser.Serialize(body);
        }

        private static Dictionary<string, object> Deser(string text)
        {
            JavaScriptSerializer ser = new JavaScriptSerializer();
            ser.MaxJsonLength = int.MaxValue;
            return ser.Deserialize<Dictionary<string, object>>(text);
        }

        private static bool Ok(Dictionary<string, object> d)
        {
            object v;
            return d != null && d.TryGetValue("ok", out v) && v is bool && (bool)v;
        }

        private static string Str(Dictionary<string, object> d, string key)
        {
            object v;
            if (d != null && d.TryGetValue(key, out v) && v != null) return v.ToString();
            return "";
        }

        private static int Int(Dictionary<string, object> d, string key)
        {
            object v;
            if (d == null || !d.TryGetValue(key, out v) || v == null) return 0;
            try { return Convert.ToInt32(v); } catch { return 0; }
        }

        private static long Int64(Dictionary<string, object> d, string key)
        {
            object v;
            if (d == null || !d.TryGetValue(key, out v) || v == null) return 0;
            try { return Convert.ToInt64(v); } catch { return 0; }
        }

        private static List<Dictionary<string, object>> DictList(object value)
        {
            List<Dictionary<string, object>> list = new List<Dictionary<string, object>>();
            System.Collections.IEnumerable e = value as System.Collections.IEnumerable;
            if (e == null) return list;
            foreach (object o in e)
            {
                Dictionary<string, object> d = o as Dictionary<string, object>;
                if (d != null) list.Add(d);
            }
            return list;
        }

        private static List<string> StringList(object value)
        {
            List<string> list = new List<string>();
            System.Collections.IEnumerable e = value as System.Collections.IEnumerable;
            if (e == null)
            {
                if (value != null) list.Add(value.ToString());
                return list;
            }
            foreach (object o in e) list.Add(o == null ? "" : o.ToString());
            return list;
        }

        private static string When(long unix)
        {
            if (unix <= 0) return "";
            try { return DateTimeOffset.FromUnixTimeSeconds(unix).LocalDateTime.ToString("yyyy-MM-dd HH:mm"); }
            catch { return ""; }
        }

        private TextBox MakeText(string text)
        {
            TextBox b = new TextBox();
            b.Text = text;
            b.Font = new Font("Segoe UI", 11f);
            b.BackColor = Field;
            b.ForeColor = Fg;
            b.BorderStyle = BorderStyle.FixedSingle;
            b.Height = 30;
            return b;
        }

        private Button MakeButton(string text, bool primary)
        {
            Button b = new Button();
            b.Text = text;
            b.Font = new Font("Segoe UI", 10f, primary ? FontStyle.Bold : FontStyle.Regular);
            b.AutoSize = true;
            b.Padding = new Padding(10, 6, 10, 6);
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderSize = 1;
            if (primary)
            {
                b.BackColor = Accent;
                b.ForeColor = Theme.OnAccent;
                b.FlatAppearance.BorderColor = Accent;
            }
            else
            {
                b.BackColor = Field;
                b.ForeColor = Fg;
                b.FlatAppearance.BorderColor = Theme.Line;
            }
            b.Margin = new Padding(4, 4, 4, 4);
            return b;
        }

        private void SetSettings(string msg, bool bad)
        {
            _sStatus.Text = msg;
            _sStatus.ForeColor = bad ? Bad : Dim;
        }

        private void SetAcct(string msg, bool bad)
        {
            _aStatus.Text = msg;
            _aStatus.ForeColor = bad ? Bad : Dim;
        }
    }
}
