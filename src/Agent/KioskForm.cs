using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace Pisonet.Agent
{
    public class KioskForm : Form
    {
        private static readonly Color Bg = Theme.Bg;
        private static readonly Color Fg = Theme.Fg;
        private static readonly Color Dim = Theme.Dim;
        private static readonly Color Accent = Theme.Accent;
        private static readonly Color Bad = Theme.Bad;
        private static readonly Color Good = Theme.Good;
        private static readonly Color Tile = Theme.Tile;
        private static readonly Color Line = Theme.Line;
        private static readonly Color Hot = Color.FromArgb(255, 40, 40);    // glow red

        private readonly AgentConfig _cfg;

        // The account panel is the kiosk's main screen: whose account the counter
        // put on this PC, their balance, and START / Insert coin / Log out. There is
        // no login here - the counter or the fingerprint reader decides who it is.
        private WallPanel _accountPanel;
        private Label _acctName;
        private Label _acctBalance;
        private Button _startBtn;
        private Button _coinBtn;
        private Button _loginBtn;
        private Button _acctLogoutBtn;
        private Label _acctStatus;
        private int _balance;
        // Seconds left in the counter insert window opened by INSERT COIN, and the
        // one-second timer that counts it down on the status line.
        private int _insertLeft;
        private Timer _insertTimer;

        // Idle countdown for the account panel itself: an account nobody touched for
        // this long is logged out again, so the next customer never finds somebody
        // else's name and balance waiting on the machine. 0 = never.
        private int _acctIdleLeft;
        private int _acctIdleTotal = 120;
        private Timer _acctTick;
        // Logo geometry, shared by every panel so the mark lands in exactly
        // the same place on screen whichever screen the customer is on.
        // Box is 656x194: the new "GG Ari-na! PC ZONE" mark is wider (3.46:1)
        // than the old one (2.6:1), so the box widens to keep the same visible
        // height. Row height stays 200, so nothing below the logo moves.
        private const int LogoW = 656;
        private const int LogoH = 194;
        private const int LogoRowH = 200;
        private const int LogoGap = 20;

        // Absolute top margin instead of a percentage: a percent row would grow
        // or shrink depending on how much content each panel has below it, and
        // then the logo would sit at a different height on login vs balance.
        //
        // Measured from the screen, not ClientSize: the panels are built in the
        // constructor, and WindowState=Maximized has not resized the client area
        // by then, so ClientSize.Height is still its pre-maximize value.
        private int LogoTop()
        {
            int h = _cfg != null && _cfg.FullScreen
                ? Screen.PrimaryScreen.Bounds.Height
                : 620;
            if (h >= 1000) return 110;
            if (h >= 860) return 80;
            if (h >= 768) return 56;
            if (h >= 700) return 32;
            return 12;
        }

        private bool _allowMute = true;

        // floating bar
        private FlatPanel _barPanel;
        private Label _barName;
        private Label _barSub;
        private Label _barTime;
        private Label _barDot;
        private Button _barCoinBtn;
        private Button _barLogoutBtn;
        // Coin slot opened from the floating session bar: the countdown while
        // the customer is dropping coins, and how much of it has already been
        // moved into the running session.
        private int _extLeft;
        private int _extEndsAt;
        // The polling balance is the account's live balance on the server: it
        // grows when coins land and drops by exactly what an extend moved into
        // the session a moment ago. So "minutes waiting to move" is simply
        // that live balance minus whatever we have already sent but not yet
        // heard back about — not compared with a session baseline.
        private int _extPending;      // minutes sent in the one in-flight extend call
        private bool _extInFlight;    // one extend request at a time
        private int _barBalance;      // last balance reported by the server

        // Other applications are silenced while nobody is playing; a session
        // releases them again.
        private Timer _muteSweep;

        private Timer _tick;
        private Timer _glowTick;
        private bool _glowing;
        private int _glowPhase;

        // Warning thresholds in the session countdown.
        const int WarnMinute = 60;   // first cue + slow glow
        const int WarnFinal = 10;    // second cue + fast glow
        private Timer _idleTick;
        private Label _idleLabel;
        // Owner entry point to the admin account. Ctrl+Shift+A does the same job,
        // but the kiosk has no login panel left to hide a menu in, so there is a
        // quiet corner button too.
        private Label _adminChip;
        private Label _pcTag;
        private string _pcName = "PC";
        private int _idleLeft;
        private int _idleTotal = 180;
        private DateTime _bootAt = DateTime.Now;
        private Toast _toast;
        private Image _wall;
        private Timer _cmdTick;
        private Timer _screenTick;

        // Consecutive failed polls against the server. The command poll runs
        // every 2 s, so NetFailLimit failures is roughly how long an outage has
        // to last before a paid session is cut short.
        private int _netFails;
        private const int NetFailLimit = 4;
        private bool _netWarn;
        private bool _cmdBusy;
        private bool _screenBusy;
        private bool _active;
        private bool _minimized;   // dropped out of the way for testing
        // While the kiosk is on the account screen (not a paid session) it must
        // stay in front and swallow the Windows shortcuts that switch away.
        // During a paid session all of this is off so the customer can alt-tab
        // to their game; when the time runs out it comes straight back on.
        private Timer _lockTick;
        private bool _lockArmed;   // a session has run; keep the panel locked until the owner steps in
        private IntPtr _kbHook = IntPtr.Zero;
        private LowLevelKeyboardProc _kbProc;
        private string _sessionId;
        private int _remaining;

        // ---- account ------------------------------------------------------
        // Only what the session bar needs: who is playing, learned from the
        // counter when it starts the session.
        private int _customerId;
        private int _elapsed;
        private int _beat;
        private bool _allowClose;

        private string _customer = "";

        private bool _barMode;
        private bool _warn60;
        private bool _warn12;
        private bool _snd60;
        private bool _snd12;
        private const string Snd60 = "warn60";
        private const string Snd12 = "warn12";
        private const string SndMusic = "bgmusic";
        private bool _musicOn;
        private FormBorderStyle _normalBorder;
        private FormWindowState _normalState;
        private Rectangle _normalBounds;

        private bool _dragging;
        private Point _dragStart;
        private Point _dragFormStart;

        public KioskForm(AgentConfig cfg)
        {
            _cfg = cfg;
            // A message filter sees every message queued for this program's own
            // windows, including the child controls, so one filter covers the
            // kiosk, the bar and the admin panel without subclassing each one.
            Application.AddMessageFilter(new RightClickFilter(this));

            BuildUi();
            _tick = new Timer();
            _tick.Interval = 1000;
            _tick.Tick += delegate { OnTick(); };
            _tick.Start();

            _cmdTick = new Timer();
            _cmdTick.Interval = 2000;
            _cmdTick.Tick += delegate { PollCommand(); };
            _cmdTick.Start();

            // Idle auto-shutdown: waits 10 s after start, then counts down.
            _idleTick = new Timer();
            _idleTick.Interval = 1000;
            _idleTick.Tick += delegate { OnIdleTick(); };
            _idleTick.Start();

            _acctTick = new Timer();
            _acctTick.Interval = 1000;
            _acctTick.Tick += delegate { OnAccountTick(); };
            _acctTick.Start();

            _lockTick = new Timer();
            _lockTick.Interval = 250;
            _lockTick.Tick += delegate { OnLockTick(); };
            _lockTick.Start();

            // Timer warning sounds, loaded once from the agent folder.
            string sndDir = AppDomain.CurrentDomain.BaseDirectory;
            _snd60 = Sound.Open(Snd60, Path.Combine(sndDir, "warn1min.mp3"));
            _snd12 = Sound.Open(Snd12, Path.Combine(sndDir, "warn12sec.mp3"));

            // Login-screen music, loops until somebody starts a session.
            _musicOn = Sound.OpenLoop(SndMusic, Path.Combine(sndDir, "bgmusic.mp3"));
            if (_musicOn) Sound.Play(SndMusic);
        }

        private void OnIdleTick()
        {
            if (_idleTotal <= 0)
            {
                SetIdleText("");
                return;
            }

            // Paused only for the admin menu, so nobody gets locked out mid-change.
            // The voucher prompt keeps the countdown running.
            Form active = Form.ActiveForm;
            if (active is AdminForm)
            {
                SetIdleText("");
                return;
            }

            // Only a running session cancels it. Just being logged in keeps
            // the countdown going.
            if (_active || _barMode)
            {
                _idleLeft = 0;
                SetIdleText("");
                return;
            }

            // 10 second grace period after the agent starts.
            if ((DateTime.Now - _bootAt).TotalSeconds < 10) return;

            if (_idleLeft <= 0)
            {
                _idleLeft = _idleTotal;
                return;
            }

            _idleLeft--;
            SetIdleText(_pcName + " shuts down in " + Format(_idleLeft));

            if (_idleLeft <= 0)
            {
                SetIdleText("");
                ShutdownNow();
            }
        }

        private void ResetIdleCountdown()
        {
            _idleLeft = 0;
            SetIdleText("");
        }

        // Put the account panel's idle countdown back to the start. Called when the
        // panel appears, when the counter puts a different account there, and on any
        // click or keypress - the panel only logs out when nobody is around.
        private void ResetAccountIdle()
        {
            _acctIdleLeft = _acctIdleTotal;
        }

        // One tick a second while the account panel is idle. A panel nobody touches
        // for the configured time logs itself out, so the next customer does not find
        // a stranger's name, balance and START button on the screen.
        private void OnAccountTick()
        {
            if (_active || _minimized) { _acctIdleLeft = _acctIdleTotal; return; }
            if (_customerId <= 0) { _acctIdleLeft = _acctIdleTotal; return; }
            if (_insertLeft > 0) { _acctIdleLeft = _acctIdleTotal; return; }   // the counter slot is open for them
            if (_accountPanel == null || !_accountPanel.Visible) { _acctIdleLeft = _acctIdleTotal; return; }
            if (_acctIdleTotal <= 0) return;   // switched off in the admin page

            if (_acctIdleLeft > 0) _acctIdleLeft--;
            if (_acctIdleLeft <= 0)
            {
                _acctIdleLeft = _acctIdleTotal;
                LogoutToLogin();
                return;
            }

            // Only shout about it at the end, and never over the coin window.
            // Nothing a customer does resets this countdown: same wait for everybody.
            if (_acctIdleLeft <= 20 && _insertLeft <= 0)
                SetAcctStatus("Logging out in " + _acctIdleLeft + "s", false);
        }

        private void PositionIdleLabel()
        {
            if (_idleLabel == null) return;
            _idleLabel.Location = new Point(
                Math.Max(6, ClientSize.Width - _idleLabel.Width - 14), 12);
        }

        private void SetPcName(string name)
        {
            if (string.IsNullOrEmpty(name)) return;
            _pcName = name;
            if (_pcTag != null)
            {
                _pcTag.Text = name;
                _pcTag.Location = new Point(14, 12);
                if (!_barMode) _pcTag.BringToFront();
            }
        }

        private void ShowTopLabels(bool show)
        {
            if (_pcTag != null)
            {
                _pcTag.Visible = show;
                if (show) _pcTag.BringToFront();
            }
            if (_idleLabel != null)
            {
                if (!show) _idleLabel.Visible = false;
                else if (_idleLabel.Text.Length > 0) { _idleLabel.Visible = true; _idleLabel.BringToFront(); }
            }
        }

        private void SetIdleText(string text)
        {
            if (_idleLabel == null) return;

            bool show = text.Length > 0 && !_barMode && !_active;
            if (_idleLabel.Text != text) _idleLabel.Text = text;

            if (!show)
            {
                _idleLabel.Visible = false;
                return;
            }

            PositionIdleLabel();

            if (!_idleLabel.Visible)
            {
                _idleLabel.Visible = true;
                _idleLabel.BringToFront();
            }
        }

        private void ShutdownNow()
        {
            try
            {
                Diag.Log("idle countdown reached zero - asking Windows to shut down");
                if (_toast != null) _toast.Notify("No activity - shutting down this PC.", false);
                System.Diagnostics.Process.Start(
                    new System.Diagnostics.ProcessStartInfo("shutdown", "/s /t 0 /f")
                    {
                        CreateNoWindow = true,
                        UseShellExecute = false
                    });
            }
            catch { }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            InstallKeyboardHook();
            // A fresh start cancels any pause left over from the last shift.
            Startup.ClearPause();
            ReloadShopSettings();

            // Nobody is paying yet, so other applications stay silent from the
            // first frame the login screen is up.
            ApplyAudioPolicy();
        }

        // ------------------------------------------------------------------ audio policy

        // Login / register / account screens: mute every other process on every
        // output device so a leftover game or browser cannot make noise. In a
        // session: everything audible. The agent's own process is never muted,
        // so the login music and the 1:00 / 0:10 warnings are always audible.
        private void ApplyAudioPolicy()
        {
            bool mute = _allowMute && !_active;

            if (mute)
            {
                AudioMute.Engage();
                if (_muteSweep == null)
                {
                    _muteSweep = new Timer();
                    _muteSweep.Interval = 2000;
                    _muteSweep.Tick += delegate { AudioMute.Sweep(); };
                }
                if (!_muteSweep.Enabled) _muteSweep.Start();
            }
            else
            {
                if (_muteSweep != null) _muteSweep.Stop();
                AudioMute.Disengage();
            }
        }

        // WM_RBUTTONDOWN / WM_RBUTTONUP / WM_RBUTTONDBLCLK / WM_CONTEXTMENU
        private class RightClickFilter : IMessageFilter
        {
            private readonly KioskForm _owner;

            public RightClickFilter(KioskForm owner) { _owner = owner; }

            public bool PreFilterMessage(ref Message m)
            {
                if (!_owner._cfg.BlockRightClick) return false;
                return m.Msg == 0x0104 || m.Msg == 0x0105 ||
                       m.Msg == 0x0205 || m.Msg == 0x007B;
            }
        }

        private void PollCommand()
        {
            if (_cmdBusy) return;
            _cmdBusy = true;
            string url = _cfg.ServerUrl.TrimEnd('/') + "/api/agent/command";
            // Naming the session lets the server credit exactly the time up to now
            // instead of only up to the last minute-long heartbeat. Naming the
            // account on screen is what lets the counter check that the PC it is
            // paying for is signed in as the right customer.
            string query = "";
            if (!string.IsNullOrEmpty(_sessionId))
                query += "&sid=" + Uri.EscapeDataString(_sessionId);
            if (_customerId > 0) query += "&who=" + _customerId;
            if (query.Length > 0) url += "?" + query.Substring(1);
            string mac = Machine.Mac();

            Task.Run(delegate
            {
                try
                {
                    string text = Http.Get(url, "X-Pc-Mac", mac);

                    // The server answered, whatever it answered with, so the
                    // line is alive again. Anything a lost session was owed is
                    // settled before this PC can start a new one.
                    _netFails = 0;
                    FlushPendingEnd();

                    JavaScriptSerializer ser = new JavaScriptSerializer();
                    Dictionary<string, object> d = ser.Deserialize<Dictionary<string, object>>(text);
                    string cmd = d != null && d.ContainsKey("command") && d["command"] != null
                        ? d["command"].ToString() : "";
                    if (cmd == "shutdown" || cmd == "restart")
                    {
                        string args = cmd == "restart" ? "/r /t 0 /f" : "/s /t 0 /f";
                        System.Diagnostics.Process.Start(
                            new System.Diagnostics.ProcessStartInfo("shutdown", args)
                            {
                                CreateNoWindow = true,
                                UseShellExecute = false
                            });
                    }

                    bool watch = false;
                    object w;
                    if (d != null && d.TryGetValue("watch", out w) && w != null)
                    {
                        try { watch = Convert.ToBoolean(w); } catch { }
                    }
                    string pcName = Str(d, "name");
                    BeginInvoke((Action)delegate
                    {
                        ClearNetWarning();
                        SetPcName(pcName);
                        SetWatch(watch);
                        ApplyShopSwitches(d);
                        ApplyAccount(d);
                        ApplyRemote(d);
                    });
                }
                catch { NoteNetworkFailure(); }
                finally { _cmdBusy = false; }
            });
        }

        // Called from the poll thread when the server could not be reached at
        // all (stopped, rebooted, network down). A wrong token is not this: the
        // server still answers with a JSON body, so the failure counter resets.
        // While a paid session is running the customer is warned on the bar and
        // with a toast, then cut off once NetFailLimit polls have failed.
        private void NoteNetworkFailure()
        {
            _netFails++;
            if (!_active) return;
            int fails = _netFails;
            try { BeginInvoke((Action)delegate { ShowNetWarning(fails); }); } catch { }
            if (fails < NetFailLimit) return;
            try { BeginInvoke((Action)HandleServerLoss); } catch { }
        }

        // The warning between "the server stopped answering" and "your
        // session is cut": the bar counts down the remaining seconds.
        private void ShowNetWarning(int fails)
        {
            if (!_active) return;
            int left = Math.Max(0, (NetFailLimit - fails) * 2);
            if (!_netWarn)
            {
                _netWarn = true;
                Note("Server connection lost - session ends in " + left + "s.");
            }
            if (_barSub != null)
            {
                _barSub.Text = left > 0 ? "NO SERVER " + left + "s" : "NO SERVER";
                _barSub.ForeColor = Hot;
            }
        }

        // The server answered again (or a new session started): put the bar's
        // normal caption back.
        private void ClearNetWarning()
        {
            if (_netWarn && _barSub != null)
            {
                _barSub.Text = "IN SESSION";
                _barSub.ForeColor = Dim;
            }
            _netWarn = false;
        }

        // The server went away during paid time. Keep the kiosk itself running,
        // but drop the customer back to the login page: with no server there is
        // nothing to track or bill the time against, so the shop cannot let the
        // machine keep playing.
        private void HandleServerLoss()
        {
            if (!_active) return;

            string sid = _sessionId;
            int el = _elapsed;
            if (!string.IsNullOrEmpty(sid))
            {
                try { PendingEnd.Save(sid, el); } catch { }
            }

            // EndSession also tries to report the end; that call will simply
            // fail while the server is down, and the parked record above is
            // what actually settles it later.
            EndSession(false, true);

            // The toast is a fixed 390 px pill and ellipsis-truncates anything
            // longer, so this has to stay short. The refund itself is automatic.
            Note("Server connection lost. Session ended.");
        }

        // Settle a session that was cut short by an outage. Runs on the poll
        // thread, right after the server has proved it is reachable.
        private void FlushPendingEnd()
        {
            string sid = PendingEnd.SessionId();
            if (string.IsNullOrEmpty(sid)) return;
            try
            {
                Call("/api/agent/end",
                    new { sessionId = sid, elapsedSeconds = PendingEnd.Elapsed(), refund = true });
                PendingEnd.Clear();
            }
            catch { }
        }

        private void SetWatch(bool on)
        {
            if (on)
            {
                if (_screenTick != null) return;
                _screenTick = new Timer();
                _screenTick.Interval = 120;
                _screenTick.Tick += delegate { CaptureScreen(); };
                _screenTick.Start();
                CaptureScreen();
            }
            else if (_screenTick != null)
            {
                _screenTick.Stop();
                _screenTick.Dispose();
                _screenTick = null;
            }
        }

        private void CaptureScreen()
        {
            if (_screenBusy) return;
            _screenBusy = true;
            string url = _cfg.ServerUrl.TrimEnd('/') + "/api/agent/screen";
            string mac = Machine.Mac();

            Task.Run(delegate
            {
                try
                {
                    Rectangle b = SystemInformation.VirtualScreen;
                    if (b.Width <= 0 || b.Height <= 0) return;
                    int w = Math.Min(1280, b.Width);
                    int h = (int)Math.Round(b.Height * (double)w / b.Width);

                    using (Bitmap full = new Bitmap(b.Width, b.Height))
                    {
                        using (Graphics g = Graphics.FromImage(full))
                            g.CopyFromScreen(b.Location, Point.Empty, b.Size);

                        using (Bitmap small = new Bitmap(w, h))
                        {
                            using (Graphics g = Graphics.FromImage(small))
                            {
                                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBilinear;
                                g.DrawImage(full, 0, 0, w, h);
                            }

                            using (MemoryStream ms = new MemoryStream())
                            {
                                ImageCodecInfo codec = null;
                                foreach (ImageCodecInfo c in ImageCodecInfo.GetImageEncoders())
                                {
                                    if (c.FormatID == ImageFormat.Jpeg.Guid) { codec = c; break; }
                                }
                                EncoderParameters ep = new EncoderParameters(1);
                                ep.Param[0] = new EncoderParameter(Encoder.Quality, 50L);
                                if (codec != null) small.Save(ms, codec, ep);
                                else small.Save(ms, ImageFormat.Jpeg);

                                string b64 = Convert.ToBase64String(ms.ToArray());
                                Http.Post(url, "X-Pc-Mac", mac, "{\"jpeg\":\"" + b64 + "\"}");
                            }
                        }
                    }
                }
                catch { }
                finally { _screenBusy = false; }
            });
        }

        // ------------------------------------------------------------------ UI

        private void BuildUi()
        {
            _wall = Wallpaper.Load();

            // Reduces repaint flicker on the kiosk window.
            DoubleBuffered = true;

            Text = "GGAPZ NET CAFE";
            BackColor = Bg;
            ForeColor = Fg;
            StartPosition = FormStartPosition.CenterScreen;
            if (_cfg.FullScreen)
            {
                FormBorderStyle = FormBorderStyle.None;
                WindowState = FormWindowState.Maximized;
                TopMost = true;
            }
            else
            {
                Width = 900;
                Height = 620;
            }

            _accountPanel = new WallPanel();
            _accountPanel.Dock = DockStyle.Fill;
            _accountPanel.Wall = _wall;
            _accountPanel.DimPercent = _wall == null ? 0 : 55;
            _accountPanel.BackColor = Bg;

            _barPanel = new FlatPanel();
            _barPanel.Dock = DockStyle.Fill;
            _barPanel.BackColor = Tile;
            _barPanel.Visible = false;
            _barPanel.Paint += delegate(object s, PaintEventArgs pe)
            {
                Panel p = (Panel)s;
                using (Pen pen = new Pen(Line))
                    pe.Graphics.DrawRectangle(pen, 0, 0, p.Width - 1, p.Height - 1);
                using (SolidBrush b = new SolidBrush(Accent))
                    pe.Graphics.FillRectangle(b, 0, 0, p.Width, 3);
            };

            _toast = new Toast();

            if (_cfg != null && !string.IsNullOrEmpty(_cfg.PcName)) _pcName = _cfg.PcName;

            _pcTag = new Label();
            _pcTag.Font = Theme.Display(24f);
            _pcTag.ForeColor = Color.FromArgb(255, 120, 128);
            _pcTag.BackColor = Tile;
            _pcTag.AutoSize = true;
            _pcTag.Padding = new Padding(12, 7, 12, 7);
            _pcTag.Location = new Point(14, 12);
            _pcTag.Text = _pcName;

            _idleLabel = new Label();
            _idleLabel.Font = Theme.Display(22f);
            _idleLabel.ForeColor = Accent;
            _idleLabel.BackColor = Tile;
            _idleLabel.AutoSize = true;
            _idleLabel.Padding = new Padding(14, 8, 14, 8);
            _idleLabel.Visible = false;

            _adminChip = new Label();
            _adminChip.Text = "\u2699 ADMIN";
            _adminChip.Font = Theme.Display(9f);
            _adminChip.ForeColor = Color.FromArgb(86, 66, 70);   // barely there
            _adminChip.BackColor = Color.Transparent;
            _adminChip.AutoSize = true;
            _adminChip.Cursor = Cursors.Hand;
            _adminChip.Click += delegate { OpenAdmin(); };
            _adminChip.MouseEnter += delegate { _adminChip.ForeColor = Dim; };
            _adminChip.MouseLeave += delegate { _adminChip.ForeColor = Color.FromArgb(86, 66, 70); };

            Controls.Add(_barPanel);
            Controls.Add(_accountPanel);
            Controls.Add(_pcTag);
            Controls.Add(_idleLabel);
            Controls.Add(_adminChip);
            Controls.Add(_toast);
            _adminChip.BringToFront();

            BuildAccount();
            BuildBar();

            Resize += delegate
            {
                if (_toast != null) _toast.Reposition();
                if (_pcTag != null) _pcTag.Location = new Point(14, 12);
                PositionIdleLabel();
                if (_adminChip != null)
                    // Bottom-LEFT: the toast lives in the bottom-right corner.
                    _adminChip.Location = new Point(16, Math.Max(6, ClientSize.Height - _adminChip.Height - 12));
            };
        }

        // The three rows every panel starts with: margin, logo, gap.
        private void AddLogoRows(TableLayoutPanel t)
        {
            t.RowStyles.Add(new RowStyle(SizeType.Absolute, LogoTop()));
            t.RowStyles.Add(new RowStyle(SizeType.Absolute, LogoRowH));
            t.RowStyles.Add(new RowStyle(SizeType.Absolute, LogoGap));
        }

        // The PNG is trimmed to its artwork bounds (328x126), so Zoom uses the
        // whole box for the visible mark, and the alpha channel lets the
        // wallpaper show through instead of a white rectangle.
        private void AddLogoCell(TableLayoutPanel t)
        {
            Image logo = Wallpaper.LoadLogo();
            if (logo == null) return;

            PictureBox box = new PictureBox();
            box.Image = logo;
            box.SizeMode = PictureBoxSizeMode.Zoom;
            box.BackColor = Color.Transparent;
            box.Size = new Size(LogoW, LogoH);
            box.Anchor = AnchorStyles.None;
            t.Controls.Add(box, 0, 1);
        }

        // The resting screen: the logo over the dimmed wallpaper, and that is all.
        // There is no login, no registration and no balance panel on a PC any more:
        // the counter board is where a customer signs in, adds money and starts a
        // session, and this machine simply gets told to play.
        // The kiosk's main screen. Same layout the old balance panel had - logo,
        // WELCOME BACK, the balance card and the three buttons - but nobody types
        // anything on it: the account shown is the one the counter put on this PC,
        // and it arrives on the 2-second poll.
        private void BuildAccount()
        {
            TableLayoutPanel t = new DblTableLayoutPanel();
            t.Dock = DockStyle.Fill;
            t.BackColor = Color.Transparent;
            t.ColumnCount = 1;
            t.RowCount = 10;
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            AddLogoRows(t);
            t.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));    // WELCOME BACK
            t.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));    // name
            t.RowStyles.Add(new RowStyle(SizeType.Absolute, 104));   // balance card
            t.RowStyles.Add(new RowStyle(SizeType.Absolute, 66));    // START
            t.RowStyles.Add(new RowStyle(SizeType.Absolute, 64));    // insert coin / log out
            t.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));    // status line
            t.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
            t.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            AddLogoCell(t);

            Label hello = new Label();
            hello.Text = "WELCOME BACK";
            hello.Font = Theme.Display(11f);
            hello.ForeColor = Dim;
            hello.TextAlign = ContentAlignment.MiddleCenter;
            hello.Size = new Size(600, 22);
            hello.Anchor = AnchorStyles.None;
            t.Controls.Add(hello, 0, 3);

            _acctName = new Label();
            _acctName.Text = "";
            _acctName.Font = Theme.Display(26f);
            _acctName.ForeColor = Accent;
            _acctName.TextAlign = ContentAlignment.MiddleCenter;
            _acctName.Size = new Size(600, 44);
            _acctName.Anchor = AnchorStyles.None;
            t.Controls.Add(_acctName, 0, 4);

            Panel bal = MakeTile(300, 96, true);
            bal.Anchor = AnchorStyles.None;

            Label lbl = new Label();
            lbl.Text = "REMAINING BALANCE";
            lbl.Font = Theme.Display(10f);
            lbl.ForeColor = Dim;
            lbl.SetBounds(18, 18, 200, 20);
            bal.Controls.Add(lbl);

            _acctBalance = new Label();
            _acctBalance.Text = "0 min";
            _acctBalance.Font = Theme.Display(30f);
            _acctBalance.ForeColor = Fg;
            _acctBalance.TextAlign = ContentAlignment.MiddleRight;
            _acctBalance.SetBounds(20, 40, 260, 44);
            bal.Controls.Add(_acctBalance);

            t.Controls.Add(bal, 0, 5);

            _startBtn = MakeButton("START", true);
            _startBtn.AutoSize = false;
            _startBtn.Font = Theme.Display(16f);
            _startBtn.Size = new Size(300, 48);
            _startBtn.Anchor = AnchorStyles.None;
            _startBtn.Click += delegate { StartSession(); };
            t.Controls.Add(_startBtn, 0, 6);

            FlowLayoutPanel row = new FlowLayoutPanel();
            row.AutoSize = true;
            row.WrapContents = false;
            row.Anchor = AnchorStyles.None;

            _loginBtn = MakeButton("Login", false);
            _loginBtn.Click += delegate { ShowPcLogin(); };
            row.Controls.Add(_loginBtn);

            _coinBtn = MakeButton("INSERT COIN", false);
            _coinBtn.Click += delegate { InsertCoins(); };
            row.Controls.Add(_coinBtn);

            _acctLogoutBtn = MakeButton("Log out", false);
            _acctLogoutBtn.Click += delegate { LogoutToLogin(); };
            row.Controls.Add(_acctLogoutBtn);

            t.Controls.Add(row, 0, 7);

            _acctStatus = new Label();
            _acctStatus.Font = Theme.Body(11f, false);
            _acctStatus.ForeColor = Dim;
            _acctStatus.BackColor = Color.Transparent;
            _acctStatus.TextAlign = ContentAlignment.MiddleCenter;
            _acctStatus.Size = new Size(760, 34);
            _acctStatus.Anchor = AnchorStyles.None;
            // Row 8 sits straight under the two buttons; row 9 is the spacer, and
            // a line parked there floats away down the wallpaper.
            t.Controls.Add(_acctStatus, 0, 8);

            _accountPanel.Controls.Add(t);

            // Start it in the empty state instead of blank labels: the panel is the
            // first thing on screen, before any poll has answered.
            PaintAccount();
        }

        // Puts the current account state on the panel. Called after a session and
        // on every poll, so the balance the customer sees is always the server's.
        private void PaintAccount()
        {
            if (_acctName == null) return;

            bool known = _customerId > 0 && _customer.Length > 0;
            _acctName.Text = known ? _customer : "NO ACCOUNT";
            _acctName.ForeColor = known ? Accent : Dim;
            _acctBalance.Text = FormatBalance(_balance);
            _acctBalance.ForeColor = _balance > 0 ? Good : Bad;
            bool canStart = known && _balance > 0 && !_active;
            _startBtn.Enabled = canStart;
            // A disabled button still paints in the theme colour, so dead it out by
            // hand: red only when pressing it would actually start a session.
            _startBtn.BackColor = canStart ? Accent : Color.FromArgb(46, 20, 24);
            _startBtn.ForeColor = canStart ? Color.FromArgb(20, 6, 8) : Dim;
            // 1.0.8: pressing INSERT COIN while a session is running or the
            // coin slot is already waiting must say why on the panel instead
            // of silently doing nothing, so the button stays clickable.
            _coinBtn.Enabled = known;
            // Signing in on the PC only makes sense when nobody is on it.
            _loginBtn.Enabled = !known && !_active;
            _acctLogoutBtn.Enabled = known && !_active;
            // While the counter slot is open for this account the countdown owns the
            // status line, so a coin landing here does not blank it.
            if (_insertLeft > 0)
            {
                SetAcctStatus("Insert coins at the counter - " + _insertLeft + "s", false);
                return;
            }
            SetAcctStatus(known
                ? (_balance > 0 ? "" : "No time left. Add money at the counter.")
                : "Log in at the counter, then press START there.",
                known && _balance <= 0);
        }

        // The counter assigned an account to this PC (or cleared it). Rides along on
        // the 2-second poll, which is what makes a top-up appear here by itself.
        private void ApplyAccount(Dictionary<string, object> d)
        {
            if (d == null) return;
            object raw;
            Dictionary<string, object> acct = null;
            if (d.TryGetValue("account", out raw) && raw != null)
                acct = raw as Dictionary<string, object>;

            int id = acct == null ? 0 : Int(acct, "id");
            string name = acct == null ? "" : Str(acct, "name");
            int bal = acct == null ? 0 : Int(acct, "balanceMinutes");
            if (_active)
            {
                // Playing: remember it for the panel that comes after, but leave
                // the bar on screen alone. A balance that grew while playing
                // (coins landed on the account) is moved into the session.
                bool same = id == _customerId;
                _customerId = id;
                _customer = name;
                _balance = bal;
                if (same)
                {
                    // While an extend is on the wire, the balance we saw may
                    // be before or after that extend being applied; only trust
                    // a balance when nothing is in flight.
                    if (!_extInFlight) _barBalance = bal;
                    FlushBarExtend();
                }
                return;
            }

            bool changed = id != _customerId || name != _customer || bal != _balance;
            if (id != _customerId) _acctIdleLeft = _acctIdleTotal;
            _customerId = id;
            _customer = name;
            _balance = bal;

            // The insert window is owned by the server: a coin or a click at the
            // counter restarts it there, so take its word over our own countdown.
            object rawCoin;
            if (_insertLeft > 0 && d.TryGetValue("coin", out rawCoin) && rawCoin != null)
            {
                Dictionary<string, object> coin = rawCoin as Dictionary<string, object>;
                if (coin != null)
                {
                    int left = Int(coin, "secondsLeft");
                    if (left > _insertLeft)
                    {
                        _insertLeft = left;
                        SetAcctStatus("Insert coins at the counter - " + left + "s", false);
                        return;
                    }
                }
            }
            if (changed) PaintAccount();
        }

        // The Login button on the account panel. The customer types the same
        // username and PIN the counter asks for, and the server puts that account
        // on this PC exactly as if the counter had done it. No session starts here.
        private void ShowPcLogin()
        {
            using (Form f = new Form())
            {
                f.Text = "Sign in";
                f.ClientSize = new Size(420, 268);
                f.FormBorderStyle = FormBorderStyle.FixedDialog;
                f.StartPosition = FormStartPosition.CenterParent;
                f.MinimizeBox = false;
                f.MaximizeBox = false;
                f.TopMost = true;
                f.BackColor = Bg;
                f.ForeColor = Fg;

                Label head = new Label();
                head.Text = "SIGN IN ON THIS PC";
                head.Font = Theme.Display(12f);
                head.ForeColor = Accent;
                head.SetBounds(22, 18, 370, 24);

                Label lu = new Label();
                lu.Text = "USERNAME";
                lu.Font = Theme.Display(8f);
                lu.ForeColor = Dim;
                lu.SetBounds(22, 54, 370, 18);

                TextBox user = new TextBox();
                user.SetBounds(22, 74, 370, 26);
                user.Font = Theme.Body(11f, false);

                Label lp = new Label();
                lp.Text = "PIN";
                lp.Font = Theme.Display(8f);
                lp.ForeColor = Dim;
                lp.SetBounds(22, 108, 370, 18);

                TextBox pin = new TextBox();
                pin.SetBounds(22, 128, 370, 26);
                pin.Font = Theme.Body(11f, false);
                pin.UseSystemPasswordChar = true;

                Label note = new Label();
                note.Text = "Same account you use at the counter.";
                note.Font = Theme.Body(9f, false);
                note.ForeColor = Dim;
                note.SetBounds(22, 162, 370, 20);

                Button go = Theme.MakeButton("SIGN IN", true);
                go.AutoSize = false;
                go.SetBounds(22, 200, 175, 40);
                go.DialogResult = DialogResult.OK;

                Button cancel = Theme.MakeButton("Cancel", false);
                cancel.AutoSize = false;
                cancel.SetBounds(217, 200, 175, 40);
                cancel.DialogResult = DialogResult.Cancel;

                f.Controls.Add(head);
                f.Controls.Add(lu);
                f.Controls.Add(user);
                f.Controls.Add(lp);
                f.Controls.Add(pin);
                f.Controls.Add(note);
                f.Controls.Add(go);
                f.Controls.Add(cancel);
                f.AcceptButton = go;
                f.CancelButton = cancel;

                if (f.ShowDialog(this) != DialogResult.OK) return;
                string u = user.Text.Trim();
                string p = pin.Text.Trim();
                if (u.Length == 0 || p.Length == 0)
                {
                    SetAcctStatus("Enter your username and PIN.", true);
                    return;
                }
                PcLogin(u, p);
            }
        }

        private async void PcLogin(string user, string pin)
        {
            try
            {
                Dictionary<string, object> d = await CallAsync("/api/agent/pclogin",
                    new { username = user, pin = pin });
                if (d == null) { SetAcctStatus("No answer from the server.", true); return; }

                object rawOk;
                bool ok = d.TryGetValue("ok", out rawOk) && rawOk != null && Convert.ToBoolean(rawOk);
                if (!ok)
                {
                    string msg = Str(d, "message");
                    SetAcctStatus(msg.Length > 0 ? msg : "Invalid username or PIN.", true);
                    return;
                }

                _customerId = Int(d, "id");
                _customer = Str(d, "name");
                _balance = Int(d, "balanceMinutes");
                _acctIdleLeft = _acctIdleTotal;
                PaintAccount();
                SetAcctStatus("Signed in as " + _customer + ". Press START.", false);
            }
            catch (Exception ex)
            {
                SetAcctStatus("Sign in failed: " + ex.Message, true);
            }
        }

        // START, for the account the counter put on this PC. No PIN: this machine
        // sends its own token, and the server plays the account it assigned here.
        private async void StartSession()
        {
            if (_active) return;
            if (_customerId <= 0)
            {
                SetAcctStatus("No account on this PC yet. Log in and press START at the counter.", true);
                return;
            }
            if (_balance <= 0)
            {
                SetAcctStatus("No time left. Add money at the counter.", true);
                return;
            }

            _startBtn.Enabled = false;
            _coinBtn.Enabled = false;
            _acctLogoutBtn.Enabled = false;
            SetAcctStatus("Contacting server...", false);

            string sessionId = null;
            int allowed = 0;
            try
            {
                Dictionary<string, object> d = await CallAsync("/api/agent/mystart", new { });
                if (!Ok(d))
                {
                    SetAcctStatus(Str(d, "message"), true);
                    return;
                }

                sessionId = Str(d, "sessionId");
                allowed = Int(d, "minutes");
                _customer = Str(d, "customer");

                bool timerOk = await Task.Run(() => SendToTimer(allowed * 60, sessionId));
                if (!timerOk)
                {
                    await Task.Run(delegate
                    {
                        try
                        {
                            Call("/api/agent/end",
                                new { sessionId = sessionId, elapsedSeconds = 0, refund = true });
                        }
                        catch { }
                    });
                    SetAcctStatus("Timer software did not accept the session. Nothing was charged.", true);
                    return;
                }

                _sessionId = sessionId;
                _remaining = allowed * 60;
                _elapsed = 0;
                _beat = 0;
                _warn60 = false;
                _warn12 = false;
                _balance = 0;
                _active = true;
                BeginBarSession(0);
                StopMusic();
                ShrinkToBar();
            }
            catch (Exception ex)
            {
                SetAcctStatus("Server unreachable: " + ex.Message, true);
            }
            finally
            {
                if (_insertTimer != null) _insertTimer.Stop();
                _insertLeft = 0;
                _startBtn.Enabled = true;
                _acctLogoutBtn.Enabled = true;
                PaintAccount();
            }
        }

        // INSERT COIN: signs this PC's account in at the counter and holds the coin
        // slot there for a short window, so money dropped into the central acceptor
        // lands on this account. The counter refuses when somebody else is signed in
        // there - two accounts must never share one drop.
        private async void InsertCoins()
        {
            if (_customerId <= 0)
            {
                SetAcctStatus("Sign in at the counter first.", true);
                return;
            }
            if (_active)
            {
                SetAcctStatus("A session is already running. Add time at the counter.", true);
                return;
            }
            if (_insertLeft > 0)
            {
                SetAcctStatus("The coin slot is already waiting for your coins - "
                    + _insertLeft + "s left.", false);
                return;
            }

            _coinBtn.Enabled = false;
            SetAcctStatus("Logging you in at the counter...", false);
            try
            {
                Dictionary<string, object> d = await CallAsync("/api/agent/insertcoin", new { });
                if (!Ok(d))
                {
                    // PaintAccount reloads the status line from the balance, so it
                    // has to run BEFORE the message or the message is wiped.
                    PaintAccount();
                    SetAcctStatus(Str(d, "message"), true);
                    return;
                }

                _insertLeft = Int(d, "seconds");
                if (_insertLeft <= 0) _insertLeft = 30;
                _balance = Int(d, "balanceMinutes");
                PaintAccount();
                SetAcctStatus("Insert coins at the counter - " + _insertLeft + "s", false);

                if (_insertTimer == null)
                {
                    _insertTimer = new Timer();
                    _insertTimer.Interval = 1000;
                    _insertTimer.Tick += delegate { InsertTick(); };
                }
                _insertTimer.Start();
            }
            catch (Exception ex)
            {
                PaintAccount();
                SetAcctStatus("Server unreachable: " + ex.Message, true);
            }
        }

        // One tick a second while the counter slot is open for this account.
        private void InsertTick()
        {
            if (_insertLeft > 0) _insertLeft--;
            if (_insertLeft > 0)
            {
                SetAcctStatus("Insert coins at the counter - " + _insertLeft + "s", false);
                return;
            }

            _insertTimer.Stop();
            _insertLeft = 0;
            PaintAccount();
            SetAcctStatus(_balance > 0
                ? "Time added: " + FormatBalance(_balance) + ". Press START."
                : "Insert window closed. Press INSERT COIN again to add more time.", false);
        }

        // Forget which account this PC was showing, so the next person does not see
        // somebody else's name and balance.
        private void LogoutToLogin()
        {
            RestoreLogin(false);
            _customer = "";
            _customerId = 0;
            _balance = 0;
            if (_insertTimer != null) _insertTimer.Stop();
            _insertLeft = 0;
            PaintAccount();
            try
            {
                Task.Run(delegate
                {
                    try { Call("/api/agent/dismiss", new { }); } catch { }
                });
            }
            catch { }
        }

        private void BuildBar()
        {
            _barDot = new Label();
            _barDot.Text = "\u25CF";
            _barDot.Font = Theme.Body(12f, false);
            _barDot.ForeColor = Good;
            _barDot.TextAlign = ContentAlignment.MiddleCenter;
            _barDot.SetBounds(12, 24, 16, 22);

            _barName = new Label();
            _barName.Text = "";
            _barName.Font = Theme.Display(12f);
            _barName.ForeColor = Fg;
            _barName.SetBounds(32, 12, 112, 20);

            _barSub = new Label();
            _barSub.Text = "IN SESSION";
            _barSub.Font = Theme.Display(8f);
            _barSub.ForeColor = Dim;
            _barSub.SetBounds(32, 32, 112, 16);

            _barTime = new Label();
            _barTime.Text = "00:00";
            _barTime.Font = Theme.Display(22f);
            _barTime.ForeColor = Accent;
            _barTime.TextAlign = ContentAlignment.MiddleRight;
            _barTime.SetBounds(148, 10, 140, 42);

            _barCoinBtn = Theme.MakeButton("INSERT COIN", false);
            _barCoinBtn.AutoSize = false;
            _barCoinBtn.Font = Theme.Display(8f);
            _barCoinBtn.SetBounds(296, 18, 118, 34);
            _barCoinBtn.Click += delegate { BarInsertCoin(); };

            _barLogoutBtn = Theme.MakeButton("Exit", false);
            _barLogoutBtn.AutoSize = false;
            _barLogoutBtn.SetBounds(420, 18, 52, 34);
            _barLogoutBtn.Click += delegate { LogoutBar(); };
            _barPanel.Controls.Add(_barDot);
            _barPanel.Controls.Add(_barName);
            _barPanel.Controls.Add(_barSub);
            _barPanel.Controls.Add(_barTime);
            _barPanel.Controls.Add(_barCoinBtn);
            _barPanel.Controls.Add(_barLogoutBtn);

            EnableDrag(_barPanel);
            EnableDrag(_barDot);
            EnableDrag(_barName);
            EnableDrag(_barSub);
            EnableDrag(_barTime);

            // Flashing frame while the last minute runs.
            _barPanel.Paint += delegate(object s, PaintEventArgs pe)
            {
                if (!_glowing) return;
                Color c = (_glowPhase & 1) == 0 ? Hot : Accent;
                using (Pen p = new Pen(c, 3))
                    pe.Graphics.DrawRectangle(p, 1, 1, _barPanel.Width - 3, _barPanel.Height - 3);
            };
        }

        private TextBox MakeBox(string placeholder)
        {
            TextBox b = Theme.MakeBox();
            b.Width = 420;
            b.Anchor = AnchorStyles.None;
            return b;
        }

        private Button MakeButton(string text, bool primary)
        {
            Button b = Theme.MakeButton(text, primary);
            b.AutoSize = true;
            b.Padding = new Padding(14, 6, 14, 6);
            b.Margin = new Padding(6, 3, 6, 3);
            return b;
        }

        // A tile in the Status Board style: dark panel, thin red border,
        // and a bright accent strip along the top.
        private static Panel MakeTile(int width, int height, bool accentTop)
        {
            FlatPanel p = new FlatPanel();
            p.Size = new Size(width, height);
            p.BackColor = Tile;
            if (accentTop)
            {
                p.Paint += delegate(object s, PaintEventArgs pe)
                {
                    Panel t = (Panel)s;
                    using (Pen pen = new Pen(Line))
                        pe.Graphics.DrawRectangle(pen, 0, 0, t.Width - 1, t.Height - 1);
                    using (SolidBrush b = new SolidBrush(Accent))
                        pe.Graphics.FillRectangle(b, 0, 0, t.Width, 3);
                };
            }
            else
            {
                p.Paint += delegate(object s, PaintEventArgs pe)
                {
                    Panel t = (Panel)s;
                    using (Pen pen = new Pen(Line))
                        pe.Graphics.DrawRectangle(pen, 0, 0, t.Width - 1, t.Height - 1);
                };
            }
            return p;
        }

        // ------------------------------------------------------------------ flow

        private async void ReloadShopSettings()
        {
            try
            {
                Dictionary<string, object> d = await CallAsync("/api/agent/handshake", new { });
                BeginInvoke((Action)delegate { ApplyShopSwitches(d); });
            }
            catch { }
        }

        // Shared by the handshake and the 2 s command poll: whichever reply
        // carries a field is the one that puts it into effect. A reply from an
        // older server simply omits them, so nothing changes. Registration is no
        // longer a thing a PC does, so only the mute switch is read here.
        private void ApplyShopSwitches(Dictionary<string, object> d)
        {
            if (d == null) return;

            if (d.ContainsKey("idleShutdownSeconds"))
            {
                int idle = Int(d, "idleShutdownSeconds");
                // Only reset the countdown when the number actually moved,
                // otherwise the poll would restart it every two seconds and it
                // would never reach zero.
                if (idle > 0 && idle != _idleTotal)
                {
                    _idleTotal = idle;
                    ResetIdleCountdown();
                }
            }

            if (d.ContainsKey("panelLogoutSeconds"))
            {
                int secs = Int(d, "panelLogoutSeconds");
                if (secs < 0) secs = 0;
                if (secs != _acctIdleTotal)
                {
                    _acctIdleTotal = secs;
                    if (_acctIdleLeft > secs) _acctIdleLeft = secs;
                }
            }

            if (d.ContainsKey("muteOtherApps"))
            {
                bool mute = Bool(d, "muteOtherApps");
                if (mute != _allowMute)
                {
                    _allowMute = mute;
                    ApplyAudioPolicy();
                }
            }

            string name = Str(d, "pcName");
            if (string.IsNullOrEmpty(name)) name = Str(d, "name");
            if (!string.IsNullOrEmpty(name)) SetPcName(name);
        }

        // Called by the admin panel right after it saves the shop-wide switches.
        public void ReloadShopSwitches() { ReloadShopSettings(); }

        private static bool Bool(Dictionary<string, object> d, string key)
        {
            object v;
            if (d == null || !d.TryGetValue(key, out v) || v == null) return false;
            if (v is bool) return (bool)v;
            bool parsed;
            return bool.TryParse(v.ToString(), out parsed) && parsed;
        }

        private void LogoutBar()
        {
            if (!_active)
            {
                RestoreLogin(false);
                return;
            }
            FlushBarExtend();
            string who = _customer;
            EndSession(false, true);
            Note("Session ended. Unused time is saved to " + who + ".");
        }

        // ---- coin slot during a running session ------------------------------
        // The bar's INSERT COIN button opens the same short coin window the
        // account panel uses. Coins land on the customer's balance on the
        // server, and the poll below moves that balance straight into the
        // running session so the customer never has to stop playing.
        private async void BarInsertCoin()
        {
            if (!_active || _customerId <= 0) return;
            if (_extEndsAt > 0 && _extLeft > 0)
            {
                Note("Coin slot is already open - " + _extLeft + "s left.");
                return;
            }
            if (_barCoinBtn != null) _barCoinBtn.Enabled = false;
            try
            {
                Dictionary<string, object> d = await CallAsync("/api/agent/insertcoin", new { });
                if (!Ok(d))
                {
                    Note(Str(d, "message").Length > 0 ? Str(d, "message") : "Coin slot is busy. Try again.");
                    return;
                }
                int secs = Int(d, "seconds");
                if (secs <= 0) secs = 30;
                _extEndsAt = UnixNow() + secs;
                _extLeft = secs;
                _barBalance = Int(d, "balanceMinutes");
                PaintBarCoin();
                Note("Coin slot open - insert coins at the counter.");
            }
            catch (Exception ex)
            {
                Note("Server unreachable: " + ex.Message);
            }
            finally
            {
                if (_barCoinBtn != null) _barCoinBtn.Enabled = true;
            }
        }

        private static int UnixNow()
        {
            return (int)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
        }

        private void PaintBarCoin()
        {
            if (_barCoinBtn == null || _barCoinBtn.IsDisposed) return;
            if (_extEndsAt > 0 && _extLeft > 0)
                _barCoinBtn.Text = "COIN SLOT " + _extLeft + "s";
            else
                _barCoinBtn.Text = "INSERT COIN";
        }

        private void ResetBarCoin()
        {
            _extLeft = 0;
            _extEndsAt = 0;
            _extPending = 0;
            PaintBarCoin();
        }

        // The session starts with the account balance normally at 0 (START
        // plays the whole balance), so anything the server reports above zero
        // while playing is new coin money waiting to be moved in.
        private void BeginBarSession(int balanceMinutes)
        {
            _barBalance = balanceMinutes;
            _extPending = 0;
            _extLeft = 0;
            _extEndsAt = 0;
            _extInFlight = false;
            PaintBarCoin();
        }

        // One tick while the bar's coin window is open.
        private void BarCoinTick()
        {
            if (!_active || _extEndsAt <= 0)
            {
                if (_extEndsAt > 0) ResetBarCoin();
                return;
            }
            int left = _extEndsAt - UnixNow();
            if (left <= 0)
            {
                // The window closed: anything already on the account is moved
                // into the session, then the button goes back to INSERT COIN.
                // The request must not be lost if the reply is late - it only
                // needs the session id.
                if (_extInFlight) return;
                bool had = _barBalance > 0;
                if (had) FlushBarExtend();
                Note(had ? "Coin slot closed - adding time to this session." : "Coin slot closed.");
                ResetBarCoin();
                return;
            }
            if (left != _extLeft)
            {
                _extLeft = left;
                PaintBarCoin();
            }
        }

        // Moves any balance that landed on the account while the session is
        // running into the session itself, on the server and on the timer.
        // Only one request may be on the wire at a time. The server takes the
        // minutes out of the account balance atomically, so even a retry after
        // a lost reply can never move the same minutes twice.
        private void FlushBarExtend()
        {
            if (!_active || string.IsNullOrEmpty(_sessionId) || _extInFlight) return;
            // _barBalance is what the server last reported: coins not yet
            // moved. Once an extend is sent, those minutes are "in flight"
            // until the reply comes back; the balance has meanwhile dropped
            // by the same amount, so nothing is counted twice.
            int want = _barBalance;
            if (want <= 0) return;
            string sid = _sessionId;
            _extInFlight = true;
            _extPending = want;
            // Consume the balance we are about to move: the poll may still
            // report the old number before the server's write lands, and we
            // must not read it as new coins and send it twice.
            _barBalance = 0;
            Task.Run(delegate
            {
                int added = 0;
                bool answered = false;
                try
                {
                    Dictionary<string, object> d = Call("/api/agent/extend",
                        new { sessionId = sid, minutes = want });
                    answered = Ok(d);
                    if (answered) added = Int(d, "minutes");
                }
                catch { }
                if (added > 0)
                    try { SendToTimer(added * 60, sid + "-ext-" + UnixNow() + "-" + added); } catch { }
                int secs = added * 60;
                try
                {
                    BeginInvoke((Action)delegate
                    {
                        _extInFlight = false;
                        _extPending = 0;
                        if (!_active || _sessionId != sid)
                        {
                            // The session ended while the request was on the
                            // wire. Anything that did not make it into the
                            // session is reported by the server as balance.
                            return;
                        }
                        if (answered && added > 0)
                        {
                            _remaining += secs;
                            _barTime.Text = Format(_remaining);
                            Note("Added " + added + " min to this session.");
                        }
                        if (_insertLeft > 0) return;
                        // A poll that arrived while this was in flight was
                        // ignored for the balance, so pull a fresh number on
                        // the next tick rather than trusting stale values.
                        if (_extEndsAt > 0 && _extLeft <= 0 && _barBalance <= 0)
                            ResetBarCoin();
                    });
                }
                catch { }
            });
        }

        private void OnTick()
        {
            Sound.Tick();     // keeps the looping music rolling on the MCI path

            if (!_active) return;

            BarCoinTick();

            if (_remaining > 0) _remaining--;
            _elapsed++;
            _barTime.Text = Format(_remaining);

            // If the last seconds ran out while an extend request was on the
            // wire, the minutes it brings back must not be lost: the session
            // is kept alive if the extension arrives before the next tick.
            if (_remaining <= 0 && _extInFlight) return;

            if (_remaining <= WarnMinute && _remaining > 0)
            {
                StartGlow();
                if (_glowTick != null) _glowTick.Interval = _remaining <= WarnFinal ? 150 : 300;
            }
            else
            {
                StopGlow();
                _barTime.ForeColor = Fg;
            }

            if (!_warn60 && _remaining <= WarnMinute && _remaining > WarnFinal)
            {
                _warn60 = true;
                PlayWarn(true);
            }

            if (!_warn12 && _remaining <= WarnFinal && _remaining > 0)
            {
                _warn12 = true;
                PlayWarn(false);
            }

            _beat++;
            if (_beat >= 60)
            {
                _beat = 0;
                string sid = _sessionId;
                int el = _elapsed;
                Task.Run(delegate
                {
                    try { Call("/api/agent/heartbeat", new { sessionId = sid, elapsedSeconds = el }); }
                    catch { }
                });
            }

            if (_remaining <= 0) EndSession(true, false);
        }

        // Login-screen music: plays whenever nobody is on the clock.
        private void StartMusic()
        {
            if (_musicOn && !_active) Sound.Play(SndMusic);
        }

        private void StopMusic()
        {
            if (_musicOn) Sound.Stop(SndMusic);
        }

        // --------------------------------------------------------- last-minute glow

        private void StartGlow()
        {
            if (_glowing) return;
            _glowing = true;
            _glowPhase = 0;

            if (_glowTick == null)
            {
                _glowTick = new Timer();
                _glowTick.Interval = 300;
                _glowTick.Tick += delegate { PulseBar(); };
            }
            _glowTick.Start();
            PulseBar();
        }

        private void StopGlow()
        {
            if (!_glowing) return;
            _glowing = false;
            if (_glowTick != null) _glowTick.Stop();

            _barTime.ForeColor = Accent;
            _barDot.ForeColor = Good;
            _barSub.ForeColor = Dim;
            _barPanel.BackColor = Tile;
            _barPanel.Invalidate();
        }

        private void PulseBar()
        {
            _glowPhase++;
            bool hot = (_glowPhase & 1) == 0;

            _barTime.ForeColor = hot ? Hot : Accent;
            _barDot.ForeColor = hot ? Accent : Hot;
            _barSub.ForeColor = hot ? Fg : Dim;
            _barPanel.BackColor = hot ? Color.FromArgb(122, 10, 20) : Tile;
            _barPanel.Invalidate();
        }

        // 1.mp3 at one minute left, 2.mp3 at twelve seconds left.
        private void PlayWarn(bool minute)
        {
            if (minute ? _snd60 : _snd12)
            {
                if (!minute) Sound.Stop(Snd60);   // never let the two overlap
                Sound.Play(minute ? Snd60 : Snd12);
                return;
            }

            // Sound file missing on this machine - fall back to tones.
            if (minute) WarnBeep(880, 350, 10, 1000);
            else WarnBeep(1320, 500, 12, 1000);
        }

        private void WarnBeep(int freq, int ms, int times, int gapMs)
        {
            Task.Run(delegate
            {
                for (int i = 0; i < times; i++)
                {
                    if (!_active) break;
                    try { Console.Beep(freq, ms); } catch { }
                    if (i < times - 1 && gapMs > 0)
                        System.Threading.Thread.Sleep(gapMs);
                }
            });
        }

        private void EndSession(bool timeUp, bool refund)
        {
            if (!_active) return;

            // Anything the bar's coin window put on the account belongs to this
            // session: settle it before the session is closed, on the same
            // worker, so the end request and the leftover refund (if any) run
            // in the right order.
            int want = _barBalance;
            _active = false;
            _extInFlight = false;
            _extPending = 0;
            ResetBarCoin();
            _barBalance = 0;

            Sound.Stop(Snd60);
            Sound.Stop(Snd12);

            string sid = _sessionId;
            int el = _elapsed;
            _sessionId = null;
            Diag.Log("session end: timeUp=" + timeUp + ", refund=" + refund
                + ", sid=" + (sid ?? "") + ", elapsed=" + el);

            Task.Run(delegate
            {
                try
                {
                    int moved = 0;
                    if (want > 0 && !string.IsNullOrEmpty(sid))
                    {
                        Dictionary<string, object> d = Call("/api/agent/extend",
                            new { sessionId = sid, minutes = want });
                        if (Ok(d))
                        {
                            moved = Int(d, "minutes");
                            if (moved > 0)
                                try { SendToTimer(moved * 60, sid + "-ext-" + UnixNow() + "-" + moved); } catch { }
                        }
                    }
                    // The session's planned minutes were raised by "moved"
                    // above; report the used time the same way so the end
                    // refund is computed against the real total.
                    Call("/api/agent/end",
                        new { sessionId = sid, elapsedSeconds = el, refund = refund });
                }
                catch { }
            });

            // Time ran out, or the session was ended from the bar. Either way the
            // customer lands back on the account panel, still theirs, with the
            // balance the server reports - so another round is one press away.
            if (timeUp) Note("Time is up on " + _pcName + ".");
            _balance = 0;
            RestoreLogin(true);
        }

        // ------------------------------------------------------------------ panel switching

        private void ShrinkToBar()
        {
            _normalBorder = FormBorderStyle;
            _normalState = WindowState;
            _normalBounds = Bounds;

            BeginBarSession(0);
            _barName.Text = _customer;
            _barTime.Text = Format(_remaining);
            _barTime.ForeColor = Accent;
            _netWarn = false;
            _barSub.Text = "IN SESSION";
            _barSub.ForeColor = Dim;

            _accountPanel.Visible = false;
            if (_adminChip != null) _adminChip.Visible = false;   // not over the bar
            _barPanel.Visible = true;
            _barPanel.BringToFront();

            WindowState = FormWindowState.Normal;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            Size = new Size(476, 72);

            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            Location = new Point(wa.Right - Width - 16, wa.Bottom - Height - 16);
            _barMode = true;
            ShowTopLabels(false);

            // Paid time: the customer should hear their own game.
            ApplyAudioPolicy();
        }

        // Out of the little session bar and back to whatever the panel was.
        private void RestoreWindow()
        {
            if (!(_barMode || (Width <= 400 && Height <= 100))) return;

            _barMode = false;
            ShowInTaskbar = true;

            if (_cfg.FullScreen)
            {
                // Go back the same way BuildUi set it up, instead of
                // replaying the bounds captured while maximized.
                TopMost = true;
                FormBorderStyle = FormBorderStyle.None;
                WindowState = FormWindowState.Normal;
                Bounds = Screen.PrimaryScreen.Bounds;
                WindowState = FormWindowState.Maximized;
            }
            else
            {
                TopMost = false;
                FormBorderStyle = _normalBorder;
                WindowState = FormWindowState.Normal;
                Bounds = _normalBounds;
                if (_normalState == FormWindowState.Maximized)
                    WindowState = FormWindowState.Maximized;
            }
        }

            // Home screen between sessions: back to the account panel.
            // resetCountdown = true only when a session actually ended.
            private void RestoreLogin(bool resetCountdown)
        {
            RestoreWindow();

            _active = false;
            _sessionId = null;
            _extInFlight = false;
            ResetBarCoin();
            _barBalance = 0;
            _remaining = 0;
            _elapsed = 0;
            _beat = 0;
            _barTime.Text = "00:00";
            _barTime.ForeColor = Accent;
            _netWarn = false;
            _barSub.Text = "IN SESSION";
            _barSub.ForeColor = Dim;
            StopGlow();

            _customer = "";
            _customerId = 0;

            _barPanel.Visible = false;
            _accountPanel.Visible = true;
            _accountPanel.BringToFront();
            if (_adminChip != null) { _adminChip.Visible = true; _adminChip.BringToFront(); }
            if (resetCountdown) ResetIdleCountdown();
            _acctIdleLeft = _acctIdleTotal;
            ShowTopLabels(true);
            StartMusic();
            PaintAccount();

            // Nobody is paying: silence other applications again.
            ApplyAudioPolicy();

            // A session just ended (time up, Exit, or server lost): reclaim the
            // screen right away and keep pulling it back until the owner steps
            // in (Ctrl+Shift+M, Ctrl+Shift+A, Ctrl+Shift+Q). This works even
            // when the kiosk is running in a window instead of full screen.
            if (resetCountdown) _lockArmed = true;
            BringKioskToFront();
            try
            {
                BeginInvoke((Action)delegate
                {
                    if (!_active && !_barMode && !_minimized) BringKioskToFront();
                });
            }
            catch { }
        }

        // ------------------------------------------------------------------ drag

        private void EnableDrag(Control c)
        {
            c.MouseDown += delegate(object s, MouseEventArgs e)
            {
                if (e.Button != MouseButtons.Left) return;
                _dragging = true;
                _dragStart = Cursor.Position;
                _dragFormStart = Location;
            };
            c.MouseMove += delegate(object s, MouseEventArgs e)
            {
                if (!_dragging) return;
                Point p = Cursor.Position;
                Location = new Point(
                    _dragFormStart.X + (p.X - _dragStart.X),
                    _dragFormStart.Y + (p.Y - _dragStart.Y));
            };
            c.MouseUp += delegate { _dragging = false; };
        }

        // ------------------------------------------------------------------ net

        private bool SendToTimer(int seconds, string sessionId)
        {
            if (string.IsNullOrEmpty(_cfg.TimerUrl)) return true;
            try
            {
                JavaScriptSerializer ser = new JavaScriptSerializer();
                string body = ser.Serialize(new { seconds = seconds, @ref = sessionId });
                Http.Post(_cfg.TimerUrl, "X-Timer-Token", _cfg.TimerToken, body);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private Dictionary<string, object> Call(string path, object body)
        {
            JavaScriptSerializer ser = new JavaScriptSerializer();
            string url = _cfg.ServerUrl.TrimEnd('/') + path;
            string text = Http.Post(url, "X-Pc-Mac", Machine.Mac(), ser.Serialize(body));
            return ser.Deserialize<Dictionary<string, object>>(text);
        }

        private Task<Dictionary<string, object>> CallAsync(string path, object body)
        {
            return Task.Run(() => Call(path, body));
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

        // ------------------------------------------------------------------ coin slot

        // The counter panel (status board) can start play on this PC. The server
        // hands the queued session over exactly once, on the poll after the
        // customer pressed START, so the bar appears here without anyone logging
        // in at the kiosk.
        private async void ApplyRemote(Dictionary<string, object> d)
        {
            if (_active || d == null || !d.ContainsKey("remote")) return;
            Dictionary<string, object> r = d["remote"] as Dictionary<string, object>;
            if (r == null) return;

            string sid = Str(r, "sessionId");
            int minutes = Int(r, "minutes");
            if (string.IsNullOrEmpty(sid) || minutes <= 0) return;

            // Same order as a local start: the timer software must accept the
            // session first, otherwise the customer is refunded instead of being
            // charged for a session nobody can play.
            bool timerOk = await Task.Run(() => SendToTimer(minutes * 60, sid));
            if (!timerOk)
            {
                try
                {
                    await Task.Run(delegate
                    {
                        try { Call("/api/agent/end", new { sessionId = sid, elapsedSeconds = 0, refund = true }); }
                        catch { }
                    });
                }
                catch { }
                Note("Timer software did not accept the session. Nothing was charged.");
                return;
            }

            _customer = Str(r, "username");
            _customerId = Int(r, "customerId");
            _sessionId = sid;
            BeginBarSession(0);
            _remaining = minutes * 60;
            _elapsed = 0;
            _beat = 0;
            _warn60 = false;
            _warn12 = false;
            _active = true;
            StopMusic();
            ShrinkToBar();
            Note("Started at the counter - " + minutes + " min on " + _cfg.PcName);
        }

        private static string Format(int totalSeconds)
        {
            if (totalSeconds < 0) totalSeconds = 0;
            int h = totalSeconds / 3600;
            int m = (totalSeconds % 3600) / 60;
            int s = totalSeconds % 60;
            if (h > 0) return string.Format("{0}:{1:00}:{2:00}", h, m, s);
            return string.Format("{0:00}:{1:00}", m, s);
        }

        private void Note(string msg)
        {
            if (_toast != null) _toast.Notify(msg, true);
        }

        // The quiet line under the account panel's buttons. No toast: this is
        // repainted from the poll, so a toast here would repeat every two seconds.
        private void SetAcctStatus(string msg, bool bad)
        {
            if (_acctStatus == null) return;
            _acctStatus.Text = msg ?? "";
            _acctStatus.ForeColor = bad ? Bad : Dim;
        }

        private static string FormatBalance(int minutes)
        {
            if (minutes < 60) return minutes + " min";
            int h = minutes / 60;
            int m = minutes % 60;
            return m == 0 ? h + "h" : h + "h " + m + "m";
        }

        // ------------------------------------------------------------------ kiosk lock

        private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct KbdHookData
        {
            public uint VkCode;
            public uint ScanCode;
            public uint Flags;
            public uint Time;
            public IntPtr ExtraInfo;
        }

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")]
        private static extern bool BringWindowToTop(IntPtr hWnd);
        [DllImport("user32.dll")]
        private static extern IntPtr SetFocus(IntPtr hWnd);
        [DllImport("user32.dll")]
        private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);
        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);
        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter,
            int x, int y, int cx, int cy, uint flags);
        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();
        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn,
            IntPtr hMod, uint dwThreadId);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);
        [DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
        [DllImport("kernel32.dll", CharSet = CharSet.Auto)]
        private static extern IntPtr GetModuleHandle(string lpModuleName);

        private static readonly IntPtr HwndTopMost = new IntPtr(-1);
        private const int WhKeyboardLL = 13;
        private const int SwShow = 5;
        private const uint SwpNoSize = 0x0001;
        private const uint SwpNoMove = 0x0002;
        private const uint SwpShowWindow = 0x0040;

        // True while the kiosk is showing the account panel and should hold the
        // customer on it. Off during a paid session (bar mode), while minimized
        // for the owner, while closing, and while one of our own dialogs (admin,
        // sign in) is up.
        private bool KioskLockActive()
        {
            if (_active || _barMode || _minimized || _allowClose) return false;
            Form active = Form.ActiveForm;
            if (active != null && active != this) return false;
            return true;
        }

        private bool IsOwnWindowForeground()
        {
            IntPtr fg = GetForegroundWindow();
            if (fg == IntPtr.Zero) return false;
            uint pid;
            GetWindowThreadProcessId(fg, out pid);
            return pid == (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
        }

        private void InstallKeyboardHook()
        {
            if (_kbHook != IntPtr.Zero) return;
            try
            {
                _kbProc = KeyboardHook;
                IntPtr mod = IntPtr.Zero;
                using (System.Diagnostics.Process p = System.Diagnostics.Process.GetCurrentProcess())
                {
                    if (p.MainModule != null) mod = GetModuleHandle(p.MainModule.ModuleName);
                }
                _kbHook = SetWindowsHookEx(WhKeyboardLL, _kbProc, mod, 0);
                if (_kbHook == IntPtr.Zero) Diag.Log("keyboard lock hook failed to install");
            }
            catch (Exception ex)
            {
                Diag.Log("keyboard lock hook error: " + ex.Message);
            }
        }

        private void UninstallKeyboardHook()
        {
            if (_kbHook == IntPtr.Zero) return;
            try { UnhookWindowsHookEx(_kbHook); } catch { }
            _kbHook = IntPtr.Zero;
            _kbProc = null;
        }

        private static bool IsKeyDown(int vk)
        {
            return (GetAsyncKeyState(vk) & 0x8000) != 0;
        }

        private IntPtr KeyboardHook(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && KioskLockActive() && IsOwnWindowForeground())
            {
                try
                {
                    KbdHookData k = (KbdHookData)Marshal.PtrToStructure(lParam, typeof(KbdHookData));
                    int vk = (int)k.VkCode;
                    bool alt = IsKeyDown(0x12) || ((k.Flags & 0x20) != 0);
                    bool ctrl = IsKeyDown(0x11);

                    bool block = false;
                    if (vk == 0x5B || vk == 0x5C) block = true;          // Win keys (start menu)
                    else if (vk == 0x09 && alt) block = true;            // Alt+Tab
                    else if (vk == 0x1B && alt) block = true;            // Alt+Esc
                    else if (vk == 0x1B && ctrl) block = true;           // Ctrl+Esc / Ctrl+Shift+Esc
                    else if (vk == 0x73 && alt) block = true;            // Alt+F4
                    else if (vk == 0x20 && alt) block = true;            // Alt+Space
                    else if (vk == 0x5D) block = true;                   // Apps/context-menu key
                    if (block) return new IntPtr(1);
                }
                catch { }
            }
            return CallNextHookEx(_kbHook, nCode, wParam, lParam);
        }

        private void OnLockTick()
        {
            if (_allowClose) return;
            if (!KioskLockActive()) return;
            if (IsOwnWindowForeground()) return;
            bool enforce = _lockArmed || (_cfg != null && _cfg.FullScreen);
            if (!enforce) return;
            BringKioskToFront();
        }

        private void BringKioskToFront()
        {
            try
            {
                if (IsDisposed || !IsHandleCreated) return;
                if (_barMode || _active) return;

                if (_minimized) return;
                if (WindowState == FormWindowState.Minimized)
                    WindowState = FormWindowState.Normal;

                if (_cfg != null && _cfg.FullScreen)
                {
                    if (FormBorderStyle != FormBorderStyle.None)
                        FormBorderStyle = FormBorderStyle.None;
                    if (WindowState != FormWindowState.Maximized)
                        WindowState = FormWindowState.Maximized;
                    TopMost = true;
                }

                ShowWindow(Handle, SwShow);
                if (!TopMost) TopMost = true;
                SetWindowPos(Handle, HwndTopMost, 0, 0, 0, 0,
                    SwpNoMove | SwpNoSize | SwpShowWindow);
                BringToFront();
                Activate();

                IntPtr fg = GetForegroundWindow();
                if (fg != Handle)
                {
                    uint fgPid;
                    uint fgThread = GetWindowThreadProcessId(fg, out fgPid);
                    uint me = GetCurrentThreadId();
                    bool attached = false;
                    if (fgThread != 0 && fgThread != me)
                        attached = AttachThreadInput(me, fgThread, true);
                    SetForegroundWindow(Handle);
                    BringWindowToTop(Handle);
                    SetFocus(Handle);
                    Activate();
                    if (attached) AttachThreadInput(me, fgThread, false);
                }
            }
            catch { }
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == (Keys.Control | Keys.Shift | Keys.Q))
            {
                // The owner is closing the kiosk on purpose. Without this the
                // 2-second watcher would put it straight back. Pause(0) means it
                // stays closed until the owner starts it again (launching the
                // kiosk clears the pause), not merely for an hour.
                Startup.Pause(0);
                _allowClose = true;
                Diag.Log("Ctrl+Shift+Q - pause written, closing the kiosk on purpose");
                Close();
                return true;
            }
            if (keyData == (Keys.Control | Keys.Shift | Keys.A))
            {
                // Owner only: opens the admin login, which then asks for the admin
                // username and PIN. The same as the quiet ADMIN button in the corner.
                OpenAdmin();
                return true;
            }
            if (keyData == (Keys.Control | Keys.Shift | Keys.M))
            {
                // Testing convenience: drop the kiosk out of the way so the
                // status board (or anything else) can be looked at. The clock
                // keeps running; Ctrl+Shift+M or the taskbar button brings it
                // back. Owners only - customers do not know this combination.
                if (!_minimized) MinimizeKiosk(); else RestoreKiosk();
                return true;
            }
            if (keyData == (Keys.Control | Keys.Shift | Keys.L))
            {
                if (_barMode)
                {
                    TopMost = false;
                    TopMost = true;
                    Activate();
                }
                return true;
            }
            if (keyData == (Keys.Alt | Keys.F4)) return true;
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private void OpenAdmin()
        {
            using (AdminForm f = new AdminForm(_cfg, false)) f.ShowDialog(this);
            ReloadShopSettings();
        }

        // ---- testing: drop the kiosk out of the way -----------------------
        // The countdown keeps running while minimized, so this is safe to use
        // mid-session. Ctrl+Shift+M toggles it, and the taskbar button works too.
        private void MinimizeKiosk()
        {
            _minimized = true;
            Diag.Log("Ctrl+Shift+M - kiosk minimized for testing");
            TopMost = false;
            ShowInTaskbar = true;
            WindowState = FormWindowState.Minimized;
        }

        private void RestoreKiosk()
        {
            _minimized = false;
            WindowState = FormWindowState.Normal;
            ApplyKioskGeometry();
            Activate();
        }

        // Puts the kiosk (or the playing bar) back the way it should look. Run
        // again from the message loop when Windows is still finishing its own
        // restore animation, otherwise the border and the maximised rect can
        // come back from the pre-minimise state.
        private void ApplyKioskGeometry()
        {
            if (_barMode)
            {
                FormBorderStyle = FormBorderStyle.None;
                ShowInTaskbar = false;
                TopMost = true;
                Size = new Size(476, 72);
                Rectangle wa = Screen.PrimaryScreen.WorkingArea;
                Location = new Point(wa.Right - Width - 16, wa.Bottom - Height - 16);
            }
            else if (_cfg.FullScreen)
            {
                FormBorderStyle = FormBorderStyle.None;
                ShowInTaskbar = false;
                TopMost = true;
                WindowState = FormWindowState.Normal;
                Bounds = Screen.PrimaryScreen.Bounds;
                WindowState = FormWindowState.Maximized;
            }
        }

        protected override void OnActivated(EventArgs e)
        {
            base.OnActivated(e);
            if (!_minimized || WindowState == FormWindowState.Minimized) return;
            _minimized = false;
            // Defer: at this instant the window is still being restored.
            BeginInvoke((Action)delegate { ApplyKioskGeometry(); });
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            // Windows asking us to close must be obeyed: that is the idle
            // auto-shutdown, an admin's remote shutdown/restart, or a log off.
            // Refusing it made the kiosk fight its own shutdown command - Windows
            // terminated the kiosk, the power-off was aborted because an app had
            // refused, the watcher restarted the kiosk two seconds later, and the
            // whole thing repeated every idle period without the PC ever turning
            // off. Anything else (a stray close, a customer probing) is refused.
            bool windowsWantsIt = e.CloseReason == CloseReason.WindowsShutDown;
            if (!_allowClose && !windowsWantsIt)
            {
                e.Cancel = true;
                Diag.Log("close requested from outside (" + e.CloseReason +
                         ") - refused, the kiosk stays up");
                return;
            }
            Diag.Log("close allowed (" + e.CloseReason + ")");
            UninstallKeyboardHook();
            // Never leave the machine muted after the agent goes away.
            if (_muteSweep != null) _muteSweep.Stop();
            AudioMute.Disengage();
            Sound.Close(Snd60);
            Sound.Close(Snd12);
            Sound.Close(SndMusic);
            base.OnFormClosing(e);
        }
    }
}
