using System;
using System.Collections;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace Pisonet.StatusBoard
{
    internal sealed class BufferedPanel : Panel
    {
        internal BufferedPanel()
        {
            DoubleBuffered = true;
            ResizeRedraw = true;
        }
    }

    internal sealed class BufferedFlow : FlowLayoutPanel
    {
        internal BufferedFlow()
        {
            DoubleBuffered = true;
            ResizeRedraw = true;
        }
    }

    internal sealed class BoardForm : Form
    {
        internal static readonly Color Bg = Color.FromArgb(12, 7, 9);
        internal static readonly Color Fg = Color.FromArgb(236, 232, 230);
        internal static readonly Color Dim = Color.FromArgb(174, 142, 146);
        internal static readonly Color Accent = Color.FromArgb(255, 70, 85);
        internal static readonly Color Good = Color.FromArgb(52, 211, 153);
        internal static readonly Color Bad = Color.FromArgb(255, 70, 85);
        internal static readonly Color Tile = Color.FromArgb(26, 12, 14);
        internal static readonly Color TileLine = Color.FromArgb(96, 28, 34);
        internal static readonly Color StripBg = Color.FromArgb(20, 9, 11);

        // ---- font cache -----------------------------------------------------
        // Fonts are created once and reused for the life of the process. Building
        // new ones for every tile on every poll is what made the board slow down
        // after a day or two: GDI+ allows about 10,000 objects per process.
        private static readonly Dictionary<string, Font> _fonts = new Dictionary<string, Font>();
        private static string _displayFace;
        private static string _logoFace;

        internal static Font FontOf(string face, float size)
        {
            return FontOf(face, size, FontStyle.Regular);
        }

        internal static Font FontOf(string face, float size, FontStyle style)
        {
            string key = face + "|" + size.ToString("0.##", CultureInfo.InvariantCulture) + "|" + (int)style;
            Font f;
            if (_fonts.TryGetValue(key, out f) && f != null) return f;
            f = new Font(face, size, style);
            _fonts[key] = f;
            return f;
        }

        private static string PickFace(string[] candidates, float probeSize, FontStyle style)
        {
            foreach (string face in candidates)
            {
                try
                {
                    using (Font probe = new Font(face, probeSize, style))
                    {
                        if (string.Equals(probe.Name, face, StringComparison.OrdinalIgnoreCase) ||
                            probe.Name.IndexOf("Bahnschrift", StringComparison.OrdinalIgnoreCase) >= 0)
                            return face;
                    }
                }
                catch { }
            }
            return "Segoe UI";
        }

        private static string DisplayFace
        {
            get
            {
                if (_displayFace == null)
                    _displayFace = PickFace(new string[]
                    {
                        "Bahnschrift SemiCondensed", "Bahnschrift Condensed",
                        "Bahnschrift", "Impact", "Segoe UI"
                    }, 10f, FontStyle.Bold);
                return _displayFace;
            }
        }

        private static string LogoFace
        {
            get
            {
                if (_logoFace == null)
                    _logoFace = PickFace(new string[]
                    {
                        "Bahnschrift SemiCondensed", "Bahnschrift Condensed",
                        "Bahnschrift", "Impact", "Arial Narrow"
                    }, 34f, FontStyle.Bold);
                return _logoFace;
            }
        }

        private static Font DisplayFont(float size)
        {
            return FontOf(DisplayFace, size, FontStyle.Bold);
        }

        private static Font LogoFont(float size)
        {
            return FontOf(LogoFace, size, FontStyle.Bold);
        }

        // ---- fields ---------------------------------------------------------
        private readonly string _server;
        private BufferedFlow _grid;
        private Panel _gridHost;
        private int _gridCols = 5;
        private int _gridRows = 2;
        private Image _pcIcon;
        private Image _pcIconGray;
        private Panel _header;
        private Panel _accentLine;
        private Label _statusTitle;
        private Label _dateLabel;
        private Label _timeLabel;
        private Label _coinToday;
        private Label _coinUnclaimed;
        private Label _coinSlot;
        private Label _coinHeld;
        private Panel _coinStrip;
        private Panel _panelHost;
        private Panel _l1;
        private Panel _l2;
        private Panel _l3;
        private Label _selPcLabel;
        private Label _selPcHead;
        private Label _l1Note;
        private Label _l2Note;
        private Label _l3User;
        private Label _l3Coin;
        private Label _l3Note;
        private Label _cashVal;
        private Label _minVal;
        private Label _balVal;
        private Button _claimBtn;
        private Button _loginBtn;
        private Button _regBtn;
        private Button _regCreateBtn;
        private Button _startBtn;
        private Button _logoutBtn;
        private Panel _regCard;
        private int _unclaimedCentavos;
        private int _unclaimedCount;
        private int _unclaimedMinutes;
        private TextBox _userBox;
        private TextBox _pinBox;
        private TextBox _regUserBox;
        private TextBox _regPinBox;
        private TextBox _regPin2Box;
        private Label _regNote;
        private Timer _acctTimer;
        private Timer _acctTick;
        private int _selPcId;
        private string _selPcName = "";
        private string _selPcUser = "";
        private bool _selPcOnline;
        private int _selPcLoginId;
        private string _selPcLoginName = "";
        private int _boardCustomerId;
        private string _boardCustomerName = "";
        private long _boardSince;
        private int _boardBalance;
        private bool _boardBusy;
        private bool _boardPushed;
        private bool _armNoteShown;
        private int _acctIdleLeft;
        private int _acctIdleTotal = 120;
        private bool _coinSlotOn;
        private int _coinSlotLeft;
        private DateTime _noAdoptUntil;
        private Toast _toast;
        private bool _offlineShown;
        private Timer _timer;
        private Timer _clockTimer;
        private bool _allowClose;
        private bool _minimized;
        private Label _adminChip;
        private Label _errorChip;
        private IntPtr _hook = IntPtr.Zero;
        private LowLevelKeyboardProc _proc;
        private int _endCount;
        private DateTime _endLast = DateTime.MinValue;
        private int _panelSpan;
        private readonly Dictionary<Control, int> _baseLeft = new Dictionary<Control, int>();
        private string _l1NoteText = "";
        private string _l2NoteText = "";
        private string _l3NoteText = "";
        private string _l3NoteState = "";
        private int _panelBuiltAt;
        private int _lastCoinAt;
        private int _lastCashCentavos;
        private int _lastCoinMinutes;

        // tile scaling
        private double _tileFx = 1;
        private double _tileFy = 1;
        private double _tileScale = 1;
        private int _pitchX = 230;
        private int _pitchY = 210;
        private int _gapH = 20;
        private int _wallH;

        private sealed class TileInfo
        {
            internal int Id;
            internal Panel Tile;
            internal Label StatusLabel;
            internal Label NameLabel;
            internal Label SecsLabel;
            internal Label DotLabel;
            internal PictureBox IconBox;
            internal Button ActionBtn;
            internal bool Online;
            internal string PcName = "";
            internal string PcUser = "";
            internal float BtnFontSize = -1f;
        }

        private readonly Dictionary<int, Panel> _tilesById = new Dictionary<int, Panel>();
        private readonly Dictionary<int, TileInfo> _tileInfo = new Dictionary<int, TileInfo>();
        private readonly List<int> _tileOrder = new List<int>();
        private readonly Dictionary<int, int> _loginIds = new Dictionary<int, int>();
        private readonly Dictionary<int, string> _loginNames = new Dictionary<int, string>();
        private List<Dictionary<string, object>> _lastPcs;
        private int _lastTileW;
        private int _lastTileH;
        private int _lastGapH = -1;
        private int _lastGapV = -1;

        // ---- native keyboard hook ------------------------------------------
        private delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct KBDLLHOOKSTRUCT
        {
            public uint vkCode;
            public uint scanCode;
            public uint flags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern IntPtr GetModuleHandle(string lpModuleName);

        [DllImport("user32.dll")]
        private static extern short GetAsyncKeyState(int vKey);

        // ---- construction ---------------------------------------------------
        internal BoardForm(string server)
        {
            _server = server ?? "";
            Text = "Pisonet - PC Status";
            BackColor = Bg;
            ForeColor = Fg;
            FormBorderStyle = FormBorderStyle.None;
            WindowState = FormWindowState.Maximized;
            TopMost = true;
            ShowInTaskbar = false;
            KeyPreview = true;
            DoubleBuffered = true;
            StartPosition = FormStartPosition.Manual;

            BuildUi();

            _pcIcon = LogoImage.LoadName("pcicon.png") as Image;
            if (_pcIcon != null) _pcIconGray = ToGray(_pcIcon);

            _timer = new Timer();
            _timer.Interval = 3000;
            _timer.Tick += delegate { RefreshPcs(); };

            _clockTimer = new Timer();
            _clockTimer.Interval = 1000;
            _clockTimer.Tick += delegate { UpdateClock(); };
            UpdateClock();
            _clockTimer.Start();

            Resize += delegate { LayoutBoard(); };
            Shown += OnShown;
            FormClosing += OnFormClosing;
        }

        private static void SetText(Control c, string text)
        {
            if (c != null && !c.IsDisposed && c.Text != text) c.Text = text;
        }

        private static void SetColor(Control c, Color color)
        {
            if (c != null && !c.IsDisposed && c.ForeColor != color) c.ForeColor = color;
        }

        private void BuildUi()
        {
            SuspendLayout();

            _gridHost = new Panel();
            _gridHost.BackColor = Bg;
            _gridHost.AutoScroll = false;
            _gridHost.Resize += delegate { CenterGrid(); };
            Controls.Add(_gridHost);

            _grid = new BufferedFlow();
            _grid.AutoScroll = false;
            _grid.WrapContents = true;
            _grid.FlowDirection = FlowDirection.LeftToRight;
            _grid.BackColor = Bg;
            _grid.Padding = new Padding(0);
            _grid.Margin = new Padding(0);
            _grid.Location = new Point(0, 0);
            _gridHost.Controls.Add(_grid);

            _toast = new Toast();
            Controls.Add(_toast);

            _selPcHead = new Label();
            _selPcHead.Text = "";
            _selPcHead.Font = DisplayFont(20f);
            _selPcHead.ForeColor = Good;
            _selPcHead.BackColor = Bg;
            _selPcHead.TextAlign = ContentAlignment.MiddleCenter;
            _selPcHead.AutoEllipsis = true;
            Controls.Add(_selPcHead);

            _statusTitle = new Label();
            _statusTitle.Text = "PC  STATUS";
            _statusTitle.Font = FontOf("Segoe UI", 10f);
            _statusTitle.ForeColor = Dim;
            _statusTitle.BackColor = Bg;
            _statusTitle.TextAlign = ContentAlignment.MiddleCenter;
            Controls.Add(_statusTitle);

            _accentLine = new Panel();
            _accentLine.BackColor = Accent;
            Controls.Add(_accentLine);

            _header = new Panel();
            _header.BackColor = Bg;
            BuildHeader();
            Controls.Add(_header);

            BuildCounterPanel();
            BuildCoinStrip();

            _adminChip = new Label();
            _adminChip.Text = "\u2699 ADMIN";
            _adminChip.Font = FontOf("Segoe UI", 8f, FontStyle.Bold);
            _adminChip.ForeColor = Color.FromArgb(90, 68, 72);
            _adminChip.BackColor = Color.Transparent;
            _adminChip.AutoSize = true;
            _adminChip.Cursor = Cursors.Hand;
            _adminChip.Location = new Point(14, 10);
            _adminChip.Click += delegate { AdminMinimize(); };
            _adminChip.MouseEnter += delegate { _adminChip.ForeColor = Accent; };
            _adminChip.MouseLeave += delegate { _adminChip.ForeColor = Color.FromArgb(90, 68, 72); };
            Controls.Add(_adminChip);
            _adminChip.BringToFront();

            // The full error text stays in statusboard-error.log; the TV only shows a
            // small chip, because a message box on a locked kiosk can never be closed.
            _errorChip = new Label();
            _errorChip.AutoSize = true;
            _errorChip.BackColor = Color.FromArgb(60, 12, 16);
            _errorChip.ForeColor = Color.FromArgb(255, 120, 130);
            _errorChip.Font = FontOf("Segoe UI", 9f, FontStyle.Bold);
            _errorChip.Padding = new Padding(8, 4, 8, 4);
            _errorChip.Visible = false;
            Controls.Add(_errorChip);

            ResumeLayout(false);
        }

        private void BuildHeader()
        {
            TableLayoutPanel t = new TableLayoutPanel();
            t.Dock = DockStyle.Fill;
            t.BackColor = Bg;
            t.ColumnCount = 5;
            t.RowCount = 1;
            t.Margin = new Padding(0);
            t.Padding = new Padding(0);

            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 262f));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
            t.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

            _dateLabel = new Label();
            _dateLabel.AutoSize = true;
            _dateLabel.Text = "";
            _dateLabel.Font = DisplayFont(20f);
            _dateLabel.ForeColor = Fg;
            _dateLabel.BackColor = Bg;
            _dateLabel.TextAlign = ContentAlignment.MiddleLeft;
            _dateLabel.Anchor = AnchorStyles.None;
            _dateLabel.Margin = new Padding(0, 0, 14, 0);
            t.Controls.Add(_dateLabel, 1, 0);

            Image logo = LogoImage.Load();
            if (logo != null)
            {
                PictureBox pic = new PictureBox();
                pic.Image = logo;
                pic.SizeMode = PictureBoxSizeMode.Zoom;
                pic.Dock = DockStyle.Fill;
                pic.BackColor = Bg;
                pic.Margin = new Padding(0);
                t.Controls.Add(pic, 2, 0);
            }
            else
            {
                LogoLabel ll = new LogoLabel();
                ll.Dock = DockStyle.Fill;
                ll.Margin = new Padding(0);
                t.Controls.Add(ll, 2, 0);
            }

            _timeLabel = new Label();
            _timeLabel.AutoSize = true;
            _timeLabel.Text = "";
            _timeLabel.Font = DisplayFont(20f);
            _timeLabel.ForeColor = Accent;
            _timeLabel.BackColor = Bg;
            _timeLabel.TextAlign = ContentAlignment.MiddleRight;
            _timeLabel.Anchor = AnchorStyles.None;
            _timeLabel.Margin = new Padding(14, 0, 0, 0);
            t.Controls.Add(_timeLabel, 3, 0);

            _header.Controls.Add(t);
        }

        private void BuildCounterPanel()
        {
            _panelHost = new Panel();
            _panelHost.BackColor = Bg;
            _panelHost.Dock = DockStyle.None;

            _l1 = new Panel();
            _l1.Dock = DockStyle.Fill;
            _l1.BackColor = Bg;

            _l2 = new Panel();
            _l2.Dock = DockStyle.Fill;
            _l2.BackColor = Bg;
            _l2.Visible = false;

            _l3 = new Panel();
            _l3.Dock = DockStyle.Fill;
            _l3.BackColor = Bg;
            _l3.Visible = false;

            _panelHost.Controls.Add(_l1);
            _panelHost.Controls.Add(_l2);
            _panelHost.Controls.Add(_l3);

            BuildPanelLayouts(1460);
            Controls.Add(_panelHost);

            _panelHost.Resize += delegate
            {
                CenterPanelContent(_l1);
                CenterPanelContent(_l2);
                CenterPanelContent(_l3);
            };

            _acctTimer = new Timer();
            _acctTimer.Interval = 2000;
            _acctTimer.Tick += delegate { PollAccount(); };

            _acctTick = new Timer();
            _acctTick.Interval = 1000;
            _acctTick.Tick += delegate { OnAccountTick(); };
            _acctTick.Start();
        }

        // The board has no footer text at all any more: the label strip that
        // used to sit under the counter cards is a plain spacer so the cards
        // stay where they are, and every message goes through the toast.
        private void Say(string text)
        {
            string t = text ?? "";
            if (t.Length == 0) return;
            if (_toast != null) _toast.Show(t, false);
        }

        private void BuildCoinStrip()
        {
            // The bottom coin strip (COINS TODAY / UNCLAIMED COINS / COIN SLOT /
            // SLOT HELD BY) is no longer on the board. The fields stay null so
            // the coin status updates simply skip their labels.
        }

        private static Label CoinCell(TableLayoutPanel table, int col, string title, Color color)
        {
            Panel p = new Panel();
            p.Dock = DockStyle.Fill;
            p.BackColor = StripBg;
            p.Margin = new Padding(0);

            Label val = new Label();
            val.Text = "-";
            val.Font = DisplayFont(19f);
            val.ForeColor = color;
            val.Dock = DockStyle.Fill;
            val.TextAlign = ContentAlignment.MiddleCenter;
            p.Controls.Add(val);

            Label t = new Label();
            t.Text = title;
            t.Font = FontOf("Segoe UI", 9f, FontStyle.Bold);
            t.ForeColor = Dim;
            t.Dock = DockStyle.Top;
            t.Height = 22;
            t.TextAlign = ContentAlignment.MiddleCenter;
            p.Controls.Add(t);

            table.Controls.Add(p, col, 0);
            return val;
        }

        // ---- panel helpers --------------------------------------------------
        private Panel Card(Control parent, int x, int y, int w, int h, string title)
        {
            return Card(parent, x, y, w, h, title, Accent);
        }

        private Panel Card(Control parent, int x, int y, int w, int h, string title, Color titleColor)
        {
            Panel p = new BufferedPanel();
            p.SetBounds(x, y, w, h);
            p.BackColor = Tile;
            p.Paint += delegate(object s, PaintEventArgs e)
            {
                using (Pen pen = new Pen(TileLine))
                    e.Graphics.DrawRectangle(pen, 0, 0, p.Width - 1, p.Height - 1);
            };

            Label l = new Label();
            l.Text = title;
            l.Font = FontOf("Segoe UI", 9f, FontStyle.Bold);
            l.ForeColor = titleColor;
            l.BackColor = Tile;
            l.SetBounds(14, 8, Math.Max(10, w - 28), 18);
            p.Controls.Add(l);

            parent.Controls.Add(p);
            return p;
        }

        private Label Strip(Control parent, string initial)
        {
            Label l = new Label();
            l.Text = "";
            l.Dock = DockStyle.Bottom;
            l.Height = 180;
            l.BackColor = StripBg;
            l.ForeColor = Accent;
            l.Font = DisplayFont(20f);
            l.TextAlign = ContentAlignment.MiddleCenter;
            l.AutoEllipsis = false;
            parent.Controls.Add(l);
            return l;
        }

        private TextBox DarkBox(Panel card, int x, int y, int w, bool password, bool loginOnEnter)
        {
            TextBox box = new TextBox();
            box.SetBounds(x, y, w, 30);
            box.Font = FontOf("Segoe UI", 13f);
            box.BackColor = Color.FromArgb(32, 14, 16);
            box.ForeColor = Fg;
            box.BorderStyle = BorderStyle.FixedSingle;
            if (password) box.PasswordChar = '\u25CF';
            box.KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter && loginOnEnter)
                {
                    e.SuppressKeyPress = true;
                    DoLogin();
                }
            };
            card.Controls.Add(box);
            return box;
        }

        private Button Ghost(Control parent, int x, int y, int w, int h, string text)
        {
            Button b = new Button();
            b.Text = text;
            b.SetBounds(x, y, w, h);
            b.FlatStyle = FlatStyle.Flat;
            b.BackColor = Color.FromArgb(40, 12, 16);
            b.ForeColor = Fg;
            b.Font = FontOf("Segoe UI", 10f, FontStyle.Bold);
            b.FlatAppearance.BorderColor = Accent;
            b.TabStop = false;
            parent.Controls.Add(b);
            return b;
        }

        private Label StatCard(Control parent, int x, int y, int w, string title, Color valueColor)
        {
            Panel p = new BufferedPanel();
            p.SetBounds(x, y, w, 100);
            p.BackColor = Tile;
            p.Paint += delegate(object s, PaintEventArgs e)
            {
                using (Pen pen = new Pen(TileLine))
                    e.Graphics.DrawRectangle(pen, 0, 0, p.Width - 1, p.Height - 1);
            };

            Label l = new Label();
            l.Text = title;
            l.Font = FontOf("Segoe UI", 8f, FontStyle.Bold);
            l.ForeColor = Dim;
            l.BackColor = Tile;
            l.SetBounds(12, 8, Math.Max(10, w - 24), 16);
            p.Controls.Add(l);

            Label v = new Label();
            v.Text = "-";
            v.Font = DisplayFont(22f);
            v.ForeColor = valueColor;
            v.BackColor = Tile;
            v.SetBounds(12, 28, Math.Max(10, w - 24), 60);
            p.Controls.Add(v);

            parent.Controls.Add(p);
            return v;
        }

        private void ClearControls(Control parent)
        {
            List<Control> old = new List<Control>();
            foreach (Control c in parent.Controls) old.Add(c);
            foreach (Control c in old) c.Dispose();
            parent.Controls.Clear();
        }

        private void BuildPanelLayouts(int wallW)
        {
            if (_l1 == null || _l2 == null || _l3 == null) return;
            bool v1 = _l1.Visible, v2 = _l2.Visible, v3 = _l3.Visible;
            _baseLeft.Clear();
            ClearControls(_l1);
            ClearControls(_l2);
            ClearControls(_l3);
            _l1Note = null;
            _l2Note = null;
            _l3Note = null;
            _l3User = null;
            _l3Coin = null;
            _l3NoteState = _l3NoteState ?? "";

            _panelSpan = wallW;
            BuildLayout1(wallW);
            BuildLayout2(wallW);
            BuildLayout3(wallW);
            CenterPanelContent(_l1);
            CenterPanelContent(_l2);
            CenterPanelContent(_l3);
            _l1.Visible = v1;
            _l2.Visible = v2;
            _l3.Visible = v3;

            if (!string.IsNullOrEmpty(_boardCustomerName) && _l3User != null)
                _l3User.Text = _boardCustomerName.ToUpperInvariant();
            // Footer text is gone in every panel; kept empty on rebuild.
            if (_boardCustomerId > 0)
            {
                if (_cashVal != null) _cashVal.Text = Peso2(_lastCashCentavos);
                if (_minVal != null) _minVal.Text = _lastCoinMinutes + " min";
                if (_balVal != null) _balVal.Text = HoursMinutes(_boardBalance);
            }
            UpdateSelectionState();
            UpdateStartButton();
            UpdateClaimButton();
            PaintCoinSlot();
        }

        private void BuildLayout1(int wallW)
        {
            int leftW = (int)Math.Round((wallW - 20) * 0.56);
            int rightW = wallW - 20 - leftW;
            if (leftW < 260) leftW = 260;
            if (rightW < 200) rightW = 200;
            int rightX = 40 + leftW + 20;

            Panel card = Card(_l1, 40, 14, leftW, 176, "CAFE NOTICE");

            Label notice = new Label();
            notice.Text = "1. Click the PC you want to use above.\n2. Log in with your username and PIN.\n3. Insert coins if your balance is empty, then press START.";
            notice.Font = FontOf("Segoe UI", 11f);
            notice.ForeColor = Dim;
            notice.BackColor = Tile;
            notice.SetBounds(16, 32, Math.Max(40, leftW - 34), 62);
            card.Controls.Add(notice);

            int inner = Math.Max(200, leftW - 32);
            int userW = Math.Max(170, inner - 150 - 150 - 32);
            int pinW = 150;
            int loginW = 150;
            int pinX = 16 + userW + 16;
            int loginX = pinX + pinW + 16;

            Label lUser = new Label();
            lUser.Text = "USERNAME";
            lUser.Font = FontOf("Segoe UI", 8f, FontStyle.Bold);
            lUser.ForeColor = Dim;
            lUser.BackColor = Tile;
            lUser.SetBounds(16, 96, 120, 16);
            card.Controls.Add(lUser);

            _userBox = DarkBox(card, 16, 113, userW, false, true);

            Label lPin = new Label();
            lPin.Text = "PIN";
            lPin.Font = FontOf("Segoe UI", 8f, FontStyle.Bold);
            lPin.ForeColor = Dim;
            lPin.BackColor = Tile;
            lPin.SetBounds(pinX, 96, 80, 16);
            card.Controls.Add(lPin);

            _pinBox = DarkBox(card, pinX, 113, pinW, true, true);

            _loginBtn = Ghost(card, loginX, 112, loginW, 32, "LOG IN");
            _loginBtn.Click += delegate { DoLogin(); };

            _l1Note = Strip(_l1, "");

            Panel right = Card(_l1, rightX, 14, rightW, 176, "USER", Dim);
            _selPcLabel = new Label();
            _selPcLabel.Text = "NONE SELECTED";
            _selPcLabel.Font = DisplayFont(21f);
            _selPcLabel.ForeColor = Dim;
            _selPcLabel.BackColor = Tile;
            _selPcLabel.SetBounds(10, 30, Math.Max(40, rightW - 34), 34);
            right.Controls.Add(_selPcLabel);

            _regBtn = Ghost(right, 16, 72, 170, 34, "REGISTER");
            _regBtn.Click += delegate { OpenRegister(); };

            Label rdesc = new Label();
            rdesc.Text = "Create your own account here.";
            rdesc.Font = FontOf("Segoe UI", 9f);
            rdesc.ForeColor = Dim;
            rdesc.BackColor = Tile;
            rdesc.SetBounds(16, 112, Math.Max(40, rightW - 34), 20);
            right.Controls.Add(rdesc);

            Label rdesc2 = new Label();
            rdesc2.Text = "Username and PIN only - no fingerprint needed.";
            rdesc2.Font = FontOf("Segoe UI", 9f);
            rdesc2.ForeColor = Dim;
            rdesc2.BackColor = Tile;
            rdesc2.SetBounds(16, 138, Math.Max(40, rightW - 34), 20);
            right.Controls.Add(rdesc2);
        }

        private void BuildLayout2(int wallW)
        {
            int leftW = (int)Math.Round((wallW - 20) * 0.56);
            int rightW = wallW - 20 - leftW;
            if (leftW < 300) leftW = 300;
            if (rightW < 200) rightW = 200;
            int rightX = 40 + leftW + 20;

            Panel card = Card(_l2, 40, 14, leftW, 176, "CREATE ACCOUNT");

            Label desc = new Label();
            desc.Text = "Pick a username and a PIN. No fingerprint needed.\nUsername: 3-20 letters, numbers, . _ -   PIN: 4-16 characters, no spaces.";
            desc.Font = FontOf("Segoe UI", 10.5f);
            desc.ForeColor = Dim;
            desc.BackColor = Tile;
            desc.SetBounds(16, 30, Math.Max(60, leftW - 34), 44);
            card.Controls.Add(desc);

            int inner = Math.Max(260, leftW - 32);
            int gap = 16;
            int pinW = Math.Max(140, (inner - 2 * gap) / 4);
            int userW = inner - 2 * pinW - 2 * gap;
            int xPin = 16 + userW + gap;
            int xPin2 = xPin + pinW + gap;

            Label lUser = new Label();
            lUser.Text = "USERNAME";
            lUser.Font = FontOf("Segoe UI", 8f, FontStyle.Bold);
            lUser.ForeColor = Dim;
            lUser.BackColor = Tile;
            lUser.SetBounds(16, 80, 120, 16);
            card.Controls.Add(lUser);

            Label lPin = new Label();
            lPin.Text = "PIN";
            lPin.Font = FontOf("Segoe UI", 8f, FontStyle.Bold);
            lPin.ForeColor = Dim;
            lPin.BackColor = Tile;
            lPin.SetBounds(xPin, 80, 80, 16);
            card.Controls.Add(lPin);

            Label lPin2 = new Label();
            lPin2.Text = "CONFIRM PIN";
            lPin2.Font = FontOf("Segoe UI", 8f, FontStyle.Bold);
            lPin2.ForeColor = Dim;
            lPin2.BackColor = Tile;
            lPin2.SetBounds(xPin2, 80, 120, 16);
            card.Controls.Add(lPin2);

            _regUserBox = DarkBox(card, 16, 97, userW, false, false);
            _regPinBox = DarkBox(card, xPin, 97, pinW, true, false);
            _regPin2Box = DarkBox(card, xPin2, 97, pinW, true, false);

            _regUserBox.KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; if (_regPinBox != null) _regPinBox.Focus(); }
            };
            _regPinBox.KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; if (_regPin2Box != null) _regPin2Box.Focus(); }
            };
            _regPin2Box.KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; DoRegister(); }
            };

            Label foot = new Label();
            foot.Text = "Your account starts with 0 minutes. Insert coins after signing in.";
            foot.Font = FontOf("Segoe UI", 9f);
            foot.ForeColor = Dim;
            foot.BackColor = Tile;
            foot.SetBounds(16, 140, Math.Max(60, leftW - 34), 20);
            card.Controls.Add(foot);

            _l2Note = Strip(_l2, "");

            _regCard = Card(_l2, rightX, 14, rightW, 176, "ACCOUNT");
            _regNote = new Label();
            _regNote.Text = "Choose a username and PIN, then press CREATE ACCOUNT.";
            _regNote.Font = FontOf("Segoe UI", 10f);
            _regNote.ForeColor = Dim;
            _regNote.BackColor = Tile;
            _regNote.SetBounds(16, 32, Math.Max(60, rightW - 34), 48);
            _regCard.Controls.Add(_regNote);

            _regCreateBtn = Ghost(_regCard, 16, 88, 220, 44, "CREATE ACCOUNT");
            _regCreateBtn.Font = FontOf("Segoe UI", 11f, FontStyle.Bold);
            _regCreateBtn.BackColor = Accent;
            _regCreateBtn.ForeColor = Color.FromArgb(20, 6, 8);
            _regCreateBtn.FlatAppearance.BorderColor = Accent;
            _regCreateBtn.Click += delegate { DoRegister(); };

            Button back = Ghost(_regCard, 16, 140, 160, 30, "BACK");
            back.Click += delegate
            {
                if (_regUserBox != null) _regUserBox.Clear();
                if (_regPinBox != null) _regPinBox.Clear();
                if (_regPin2Box != null) _regPin2Box.Clear();
                ShowLayout(1);
            };
        }

        private void BuildLayout3(int wallW)
        {
            int cardW = Math.Max(120, (wallW - 40) / 3);
            int x1 = 40;
            int x2 = 40 + cardW + 20;
            int x3 = 40 + 2 * (cardW + 20);

            _l3User = new Label();
            _l3User.Text = "";
            _l3User.Font = DisplayFont(20f);
            _l3User.ForeColor = Fg;
            _l3User.BackColor = Bg;
            _l3User.SetBounds(40, 10, Math.Max(120, wallW / 2), 30);
            _l3.Controls.Add(_l3User);

            _l3Coin = new Label();
            _l3Coin.Text = "";
            _l3Coin.Font = DisplayFont(15f);
            _l3Coin.ForeColor = Accent;
            _l3Coin.BackColor = Tile;
            _l3Coin.TextAlign = ContentAlignment.MiddleCenter;
            _l3Coin.Visible = false;
            _l3Coin.SetBounds(x3, 8, cardW, 30);
            _l3Coin.Paint += delegate(object s, PaintEventArgs e)
            {
                using (Pen p = new Pen(TileLine))
                    e.Graphics.DrawRectangle(p, 0, 0, _l3Coin.Width - 1, _l3Coin.Height - 1);
            };
            _l3.Controls.Add(_l3Coin);

            _cashVal = StatCard(_l3, x1, 48, cardW, "TOTAL CASH INSERTED", Accent);
            _minVal = StatCard(_l3, x2, 48, cardW, "BALANCE ACCUMULATED", Fg);
            _balVal = StatCard(_l3, x3, 48, cardW, "TOTAL BALANCE", Good);

            _claimBtn = Ghost(_l3, x3, 158, cardW, 50, "NO UNCLAIMED COINS");
            _claimBtn.Font = DisplayFont(13f);
            _claimBtn.Enabled = false;
            _claimBtn.Click += delegate { DoClaimCoins(); };

            _startBtn = Ghost(_l3, x1, 158, cardW, 50, "START");
            _startBtn.Font = DisplayFont(17f);
            _startBtn.BackColor = Accent;
            _startBtn.ForeColor = Color.FromArgb(20, 6, 8);
            _startBtn.FlatAppearance.BorderColor = Accent;
            _startBtn.Enabled = false;
            _startBtn.Click += delegate { DoStart(); };

            _logoutBtn = Ghost(_l3, x2, 158, 200, 50, "LOG OUT");
            _logoutBtn.Click += delegate { DoLogout(); };

            _l3Note = Strip(_l3, "");
        }

        private void CenterPanelContent(Control panel)
        {
            if (panel == null || panel.ClientSize.Width <= 0) return;
            int minLeft = int.MaxValue;
            int maxRight = int.MinValue;
            foreach (Control c in panel.Controls)
            {
                if (c.Dock != DockStyle.None) continue;
                int left;
                if (!_baseLeft.TryGetValue(c, out left))
                {
                    left = c.Left;
                    _baseLeft[c] = left;
                }
                if (left < minLeft) minLeft = left;
                if (left + c.Width > maxRight) maxRight = left + c.Width;
            }
            if (minLeft == int.MaxValue) return;
            int shift = Math.Max(0, (panel.ClientSize.Width - (maxRight - minLeft)) / 2) - minLeft;
            foreach (Control c in panel.Controls)
            {
                if (c.Dock != DockStyle.None) continue;
                int left;
                if (_baseLeft.TryGetValue(c, out left)) c.Left = left + shift;
            }
        }

        // ---- lag fixes: rebuild the counter panel only when the wall moved ----
        private void EnsurePanelSpan(int wallW)
        {
            if (wallW < 400) return;
            // Rebuild only when the wall has really changed, and never twice in a
            // row while it is still settling: each rebuild recreates the counter
            // panel's controls, and doing that every poll is pure churn.
            if (Math.Abs(wallW - _panelSpan) < 8) return;
            int now = Environment.TickCount;
            if (now - _panelBuiltAt < 700) return;
            _panelBuiltAt = now;
            BuildPanelLayouts(wallW);
        }

        // ---- board layout ---------------------------------------------------
        private void LayoutBoard()
        {
            int W = ClientSize.Width;
            int H = ClientSize.Height;
            if (W <= 0 || H <= 0) return;

            if (_header != null) _header.SetBounds(0, 0, W, 143);
            if (_accentLine != null) _accentLine.SetBounds(0, 143, W, 2);
            if (_statusTitle != null) _statusTitle.SetBounds(0, 145, W, 20);
            if (_selPcHead != null) _selPcHead.SetBounds(0, 165, W, 40);
            if (_panelHost != null) _panelHost.SetBounds(0, H - 394, W, 394);
            if (_gridHost != null) _gridHost.SetBounds(0, 205, W, Math.Max(40, H - 394 - 205));
            if (_adminChip != null) _adminChip.Location = new Point(14, 10);
            if (_toast != null) _toast.Reposition();
            CenterPanelContent(_l1);
            CenterPanelContent(_l2);
            CenterPanelContent(_l3);
            if (_lastPcs != null) Render(_lastPcs);
            else CenterGrid();
        }

        private void CenterGrid()
        {
            if (_grid == null || _gridHost == null) return;
            int w = _gridHost.ClientSize.Width;
            int h = _gridHost.ClientSize.Height;
            int wall = _wallH > 0 ? _wallH : _gridRows * _pitchY;
            _grid.Left = Math.Max(0, (w - _grid.Width) / 2);
            _grid.Top = Math.Max(0, (h - wall) / 2);
            _grid.Height = Math.Min(wall, h);
        }

        // ---- font and color helpers ----------------------------------------
        private int TX(int px)
        {
            return (int)Math.Round(px * _tileFx);
        }

        private int TY(int px)
        {
            return (int)Math.Round(px * _tileFy);
        }

        private float TF(float size)
        {
            return (float)(size * _tileScale);
        }

        // ---- ticking --------------------------------------------------------
        private void OnShown(object sender, EventArgs e)
        {
            Bounds = Screen.PrimaryScreen.Bounds;
            LayoutBoard();
            InstallHook();
            ShowLayout(1);
            RefreshPcs();
            UpdateSelectionState();
            _timer.Start();
            try { KeepFresh.Schedule(); } catch { }
        }

        private void UpdateClock()
        {
            DateTime now = DateTime.Now;
            if (_dateLabel != null)
                SetText(_dateLabel, now.ToString("M/d/yyyy", CultureInfo.InvariantCulture));
            if (_timeLabel != null)
                SetText(_timeLabel, now.ToString("h:mm:ss tt", CultureInfo.InvariantCulture));
            ShowErrorState();
        }

        // The full error text stays in statusboard-error.log; the TV only shows a
        // small chip, because a message box on a locked kiosk can never be closed.
        private void ShowErrorState()
        {
            if (_errorChip == null) return;
            int count = Program.ErrorCount;
            if (count <= 0)
            {
                if (_errorChip.Visible) _errorChip.Visible = false;
                return;
            }
            string text = "! " + count + " error" + (count == 1 ? "" : "s") +
                " - " + Program.ErrorLine;
            if (_errorChip.Text != text) _errorChip.Text = text;
            if (!_errorChip.Visible) _errorChip.Visible = true;
            _errorChip.BringToFront();
            _errorChip.Left = Math.Max(8, ClientSize.Width - _errorChip.Width - 12);
            _errorChip.Top = 6;
        }

        private void OnAccountTick()
        {
            if (_minimized || _boardBusy)
            {
                _acctIdleLeft = _acctIdleTotal;
                return;
            }
            if (_boardCustomerId <= 0)
            {
                _acctIdleLeft = _acctIdleTotal;
                return;
            }
            if (_coinSlotOn)
            {
                _acctIdleLeft = _acctIdleTotal;
                if (_coinSlotLeft > 0) _coinSlotLeft--;
                PaintCoinSlot();
                return;
            }
            if (_acctIdleTotal <= 0) return;
            if (_acctIdleLeft > 0) _acctIdleLeft--;
            if (_acctIdleLeft > 0)
            {
                if (_acctIdleTotal > 0 && _acctIdleLeft <= 20 && !_coinSlotOn)
                {
                    _idleNoteShown = true;
                    ShowIdleChip(_acctIdleLeft);
                }
                return;
            }
            _acctIdleLeft = _acctIdleTotal;
            _idleNoteShown = false;
            DoLogout();
            if (_toast != null)
                _toast.Show("Logged out after idle timeout.", false);
        }

        private void OnFormClosing(object sender, FormClosingEventArgs e)
        {
            if (!_allowClose)
            {
                e.Cancel = true;
                return;
            }
            if (_timer != null) _timer.Stop();
            if (_clockTimer != null) _clockTimer.Stop();
            if (_acctTimer != null) _acctTimer.Stop();
            if (_acctTick != null) _acctTick.Stop();
            if (_hook != IntPtr.Zero)
            {
                UnhookWindowsHookEx(_hook);
                _hook = IntPtr.Zero;
            }
        }

        protected override void OnActivated(EventArgs e)
        {
            base.OnActivated(e);
            if (_minimized && WindowState != FormWindowState.Minimized)
            {
                _minimized = false;
                ShowInTaskbar = false;
                FormBorderStyle = FormBorderStyle.None;
                Bounds = Screen.PrimaryScreen.Bounds;
                WindowState = FormWindowState.Maximized;
                LayoutBoard();
            }
        }

        // ---- keyboard hook --------------------------------------------------
        private void InstallHook()
        {
            _proc = new LowLevelKeyboardProc(HookCallback);
            _hook = SetWindowsHookEx(13, _proc, GetModuleHandle(null), 0);
        }

        private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0 && (wParam == (IntPtr)256 || wParam == (IntPtr)260))
            {
                KBDLLHOOKSTRUCT k = (KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(KBDLLHOOKSTRUCT));
                int vk = (int)k.vkCode;
                bool ctrl = (GetAsyncKeyState(17) & 32768) != 0;
                bool alt = (GetAsyncKeyState(18) & 32768) != 0;
                bool shift = (GetAsyncKeyState(16) & 32768) != 0;

                if (vk == 35)
                {
                    if (ctrl && alt)
                    {
                        BeginExit();
                        return (IntPtr)1;
                    }
                    DateTime now = DateTime.UtcNow;
                    if ((now - _endLast).TotalSeconds > 2) _endCount = 0;
                    _endCount++;
                    _endLast = now;
                    if (_endCount >= 3)
                    {
                        BeginExit();
                        return (IntPtr)1;
                    }
                }

                bool block = false;
                if (vk == 9 && alt) block = true;                    // Alt+Tab
                if (vk == 27 && (alt || ctrl || (ctrl && shift))) block = true; // Esc combos
                if (vk == 115 && alt) block = true;                  // Alt+F4
                if (vk == 91 || vk == 92) block = true;              // Windows keys
                if (block && !_minimized) return (IntPtr)1;
            }
            return CallNextHookEx(_hook, nCode, wParam, lParam);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == (Keys.Control | Keys.Alt | Keys.End))
            {
                BeginExit();
                return true;
            }
            if (keyData == Keys.End)
            {
                DateTime now = DateTime.UtcNow;
                if ((now - _endLast).TotalSeconds > 2) _endCount = 0;
                _endCount++;
                _endLast = now;
                if (_endCount >= 3)
                {
                    BeginExit();
                    return true;
                }
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private void BeginExit()
        {
            _allowClose = true;
            if (_hook != IntPtr.Zero)
            {
                UnhookWindowsHookEx(_hook);
                _hook = IntPtr.Zero;
            }
            Close();
        }

        internal void CloseForShot()
        {
            try
            {
                if (InvokeRequired) { BeginInvoke(new MethodInvoker(BeginExit)); return; }
                BeginExit();
            }
            catch { try { Application.Exit(); } catch { } }
        }

        internal void TakeShot(string path)
        {
            try
            {
                int w = Math.Max(1, Width), h = Math.Max(1, Height);
                using (Bitmap bmp = new Bitmap(w, h))
                {
                    DrawToBitmap(bmp, new Rectangle(0, 0, w, h));
                    bmp.Save(path, ImageFormat.Png);
                }
            }
            catch (Exception ex) { Program.LogError(ex); }
        }

        private void AdminMinimize()
        {
            using (AdminUnlockForm f = new AdminUnlockForm())
            {
                if (f.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    string body = "{\"username\":\"" + Escape(f.Username) + "\",\"pin\":\"" + Escape(f.Pin) + "\"}";
                    Dictionary<string, object> d = Api("POST", "/api/admin/login", body);
                    if (!Bool(d, "ok"))
                    {
                        string msg = Str(d, "message");
                        _toast.Show(msg.Length > 0 ? msg : "Wrong admin username or password.", false);
                        return;
                    }
                }
                catch (Exception ex)
                {
                    _toast.Show("Server unreachable: " + ex.Message, false);
                    return;
                }
                MinimizeBoard();
            }
        }

        private void MinimizeBoard()
        {
            _minimized = true;
            TopMost = false;
            ShowInTaskbar = true;
            WindowState = FormWindowState.Minimized;
        }

        private bool _idleNoteShown;

        // ---- JSON helpers ---------------------------------------------------
        private static string Escape(string s)
        {
            if (s == null) return "";
            StringBuilder sb = new StringBuilder();
            foreach (char c in s)
            {
                switch (c)
                {
                    case '\\': sb.Append("\\\\"); break;
                    case '"': sb.Append("\\\""); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 32) sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            return sb.ToString();
        }

        private static Dictionary<string, object> Dict(object o)
        {
            return o as Dictionary<string, object>;
        }

        private static List<Dictionary<string, object>> DictList(object o)
        {
            List<Dictionary<string, object>> list = new List<Dictionary<string, object>>();
            IEnumerable e = o as IEnumerable;
            if (e == null) return list;
            foreach (object item in e)
            {
                Dictionary<string, object> d = item as Dictionary<string, object>;
                if (d != null) list.Add(d);
            }
            return list;
        }

        private static int Int(Dictionary<string, object> d, string key)
        {
            object v;
            if (d == null || !d.TryGetValue(key, out v) || v == null) return 0;
            try { return Convert.ToInt32(v); } catch { return 0; }
        }

        private static string Str(Dictionary<string, object> d, string key)
        {
            object v;
            if (d == null || !d.TryGetValue(key, out v) || v == null) return "";
            return v.ToString();
        }

        private static bool Bool(Dictionary<string, object> d, string key)
        {
            object v;
            if (d == null || !d.TryGetValue(key, out v)) return false;
            return v is bool && (bool)v;
        }

        private static string Get(string url)
        {
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "GET";
            req.Timeout = 6000;
            req.ReadWriteTimeout = 6000;
            string text;
            using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
            using (StreamReader r = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                text = r.ReadToEnd();
            return text;
        }

        private static string Post(string url, string body)
        {
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = "POST";
            req.ContentType = "application/json; charset=utf-8";
            req.Timeout = 6000;
            req.ReadWriteTimeout = 6000;
            byte[] bytes = Encoding.UTF8.GetBytes(body ?? "");
            req.ContentLength = bytes.Length;
            using (Stream s = req.GetRequestStream()) s.Write(bytes, 0, bytes.Length);
            string text;
            using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
            using (StreamReader r = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                text = r.ReadToEnd();
            return text;
        }

        private Dictionary<string, object> Api(string method, string path, string body)
        {
            string url = _server.TrimEnd('/') + path;
            string text = string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase)
                ? Get(url) : Post(url, body ?? "{}");
            JavaScriptSerializer ser = new JavaScriptSerializer();
            ser.MaxJsonLength = int.MaxValue;
            return ser.Deserialize<Dictionary<string, object>>(text);
        }

        // ---- format helpers -------------------------------------------------
        private static string Peso(int centavos)
        {
            double d = centavos / 100.0;
            if (d >= 1000)
                return "P" + d.ToString("N0", CultureInfo.InvariantCulture);
            return "P" + d.ToString("0.00", CultureInfo.InvariantCulture);
        }

        private static string Peso2(int centavos)
        {
            return Peso(centavos);
        }

        private static string HoursMinutes(int minutes)
        {
            if (minutes < 0) minutes = 0;
            return string.Format("{0}:{1:00}", minutes / 60, minutes % 60);
        }

        private static string FmtTime(int seconds)
        {
            if (seconds < 0) seconds = 0;
            int h = seconds / 3600;
            int m = (seconds % 3600) / 60;
            int s = seconds % 60;
            if (h > 0) return string.Format("{0}:{1:00}:{2:00}", h, m, s);
            return string.Format("{0}:{1:00}", m, s);
        }

        private static Image ToGray(Image src)
        {
            try
            {
                int w = src.Width, h = src.Height;
                Bitmap bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
                using (Graphics g = Graphics.FromImage(bmp))
                    g.DrawImage(src, new Rectangle(0, 0, w, h));
                Rectangle rect = new Rectangle(0, 0, w, h);
                BitmapData bd = bmp.LockBits(rect, ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
                try
                {
                    int stride = Math.Abs(bd.Stride);
                    byte[] buf = new byte[stride * h];
                    Marshal.Copy(bd.Scan0, buf, 0, buf.Length);
                    for (int y = 0; y < h; y++)
                    {
                        int row = y * stride;
                        for (int x = 0; x < w; x++)
                        {
                            int o = row + x * 4;
                            int b = buf[o], g = buf[o + 1], r = buf[o + 2];
                            int gray = (int)(0.299 * r + 0.587 * g + 0.114 * b);
                            if (gray < 0) gray = 0;
                            if (gray > 255) gray = 255;
                            buf[o] = (byte)gray;
                            buf[o + 1] = (byte)gray;
                            buf[o + 2] = (byte)gray;
                        }
                    }
                    Marshal.Copy(buf, 0, bd.Scan0, buf.Length);
                }
                finally { bmp.UnlockBits(bd); }
                return bmp;
            }
            catch { return src; }
        }

        // ---- coin strip / account status ------------------------------------
        private void ApplyCoins(Dictionary<string, object> d)
        {
            if (d == null) return;
            if (_coinToday != null) SetText(_coinToday, Peso(Int(d, "todayCentavos")));

            int cents = Int(d, "unclaimedCentavos");
            int count = Int(d, "unclaimedCount");
            _unclaimedCentavos = cents;
            _unclaimedCount = count;
            _unclaimedMinutes = Int(d, "unclaimedMinutes");
            UpdateClaimButton();

            int lastAt = Int(d, "lastAt");
            if (lastAt > _lastCoinAt && _lastCoinAt > 0)
            {
                int lastCents = Int(d, "lastCentavos");
                int lastMinutes = Int(d, "lastMinutes");
                int lastPc = Int(d, "lastPcId");
                string msg = "COIN " + Peso(lastCents) + " accepted";
                if (lastPc > 0) msg += " - PC " + lastPc;
                else msg += " - unclaimed";
                if (lastMinutes > 0) msg += "  (+" + lastMinutes + " min)";
                if (_toast != null) _toast.Show(msg, lastPc > 0);
            }
            if (lastAt > 0) _lastCoinAt = lastAt;
        }

        private void ApplyCounter(Dictionary<string, object> d)
        {
            int id = d == null ? 0 : Int(d, "id");
            if (id > 0 && _boardCustomerId == 0)
            {
                if (DateTime.UtcNow < _noAdoptUntil)
                {
                    ShowCoinSlot(false, 0);
                    return;
                }
                string name = Str(d, "name");
                string pcName = Str(d, "pcName");
                _boardCustomerId = id;
                _boardCustomerName = name;
                _boardBalance = Int(d, "balanceMinutes");
                _boardSince = UnixNow();
                _boardPushed = Bool(d, "pushed");
                _armNoteShown = false;
                if (_l3User != null) _l3User.Text = name.ToUpperInvariant();
                ShowLayout(3);
                if (_cashVal != null) _cashVal.Text = "P0.00";
                if (_minVal != null) _minVal.Text = "0 min";
                if (_balVal != null) _balVal.Text = HoursMinutes(_boardBalance);
                _lastCashCentavos = 0;
                _lastCoinMinutes = 0;
                string msg = pcName.Length > 0
                    ? "Signed in from " + pcName + " - insert coins now."
                    : "Insert coins now.";
                _l3NoteState = Note(_l3Note, msg);
                if (_acctTimer != null) _acctTimer.Start();
                _acctIdleLeft = _acctIdleTotal;
                UpdateSelectionState();
                UpdateClaimButton();
                return;
            }
            if (id == 0 && _boardCustomerId > 0 && _boardPushed)
            {
                ClearBoardState();
                return;
            }
            ShowCoinSlot(id > 0 ? Bool(d, "pushed") : false, d == null ? 0 : Int(d, "secondsLeft"));
        }

        private void ShowCoinSlot(bool on, int secondsLeft)
        {
            _coinSlotOn = on && secondsLeft > 0;
            _coinSlotLeft = secondsLeft;
            if (_coinSlotOn) _idleNoteShown = false;
            PaintCoinSlot();
        }

        private void ShowIdleChip(int seconds)
        {
            if (_l3Coin == null) return;
            SetText(_l3Coin, "SIGN OFF " + seconds + "s");
            SetColor(_l3Coin, Bad);
            _l3Coin.Visible = true;
            _l3Coin.BringToFront();
        }

        private void PaintCoinSlot()
        {
            if (_l3Coin == null) return;
            if (!_coinSlotOn || _coinSlotLeft <= 0)
            {
                if (!_idleNoteShown) _l3Coin.Visible = false;
                return;
            }
            SetText(_l3Coin, "COIN SLOT " + FmtTime(_coinSlotLeft));
            SetColor(_l3Coin, _coinSlotLeft > 5 ? Accent : Bad);
            _l3Coin.Visible = true;
            _l3Coin.BringToFront();
        }

        // ---- network refresh ------------------------------------------------
        private void RefreshPcs()
        {
            try
            {
                JavaScriptSerializer ser = new JavaScriptSerializer();
                ser.MaxJsonLength = int.MaxValue;
                string text = Get(_server.TrimEnd('/') + "/api/status/pcs");
                Dictionary<string, object> d = ser.Deserialize<Dictionary<string, object>>(text);
                if (d == null || !d.ContainsKey("pcs")) return;

                List<Dictionary<string, object>> pcs = DictList(d["pcs"]);

                // A kiosk that has gone quiet must stop looking like it is playing:
                // an offline PC would otherwise keep its countdown on the wall.
                long nowUnix = UnixNow();
                foreach (Dictionary<string, object> pc in pcs)
                {
                    if (!Bool(pc, "online")) continue;
                    int seen = Int(pc, "lastSeen");
                    if (seen > 0 && nowUnix - seen > 10) pc["online"] = false;
                }

                Render(pcs);

                object coinsObj;
                if (d.TryGetValue("coins", out coinsObj))
                    ApplyCoins(Dict(coinsObj));

                object counterObj;
                if (d.TryGetValue("counter", out counterObj))
                    ApplyCounter(Dict(counterObj));

                object plo;
                if (d.TryGetValue("panelLogoutSeconds", out plo) && plo != null)
                {
                    int secs = 0;
                    try { secs = Convert.ToInt32(plo); } catch { secs = 0; }
                    if (secs < 0) secs = 0;
                    if (secs != _acctIdleTotal)
                    {
                        _acctIdleTotal = secs;
                        _acctIdleLeft = secs;
                    }
                }

                if (_offlineShown)
                {
                    _offlineShown = false;
                    if (_toast != null) _toast.Show("Server connected.", true);
                }
            }
            catch (Exception ex)
            {
                if (!_offlineShown)
                {
                    _offlineShown = true;
                    if (_toast != null) _toast.Show("Server unreachable: " + ex.Message, false);
                }
            }
        }

        // ---- PC tiles -------------------------------------------------------
        private static long UnixNow()
        {
            return (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
        }

        private void DisposeTiles()
        {
            if (_grid == null) return;
            _grid.SuspendLayout();
            foreach (TileInfo ti in _tileInfo.Values)
            {
                if (ti.Tile != null && !ti.Tile.IsDisposed) ti.Tile.Dispose();
            }
            _tileInfo.Clear();
            _tilesById.Clear();
            _tileOrder.Clear();
            while (_grid.Controls.Count > 0)
            {
                Control c = _grid.Controls[0];
                _grid.Controls.RemoveAt(0);
                c.Dispose();
            }
            _grid.ResumeLayout(false);
        }

        private TileInfo CreateTile(int id, int index, int tileW, int tileH, int gapH, int gapV, int cols, int rows, double scale)
        {
            int col = cols > 0 ? index % cols : 0;
            int row = cols > 0 ? index / cols : 0;

            TileInfo ti = new TileInfo();
            ti.Id = id;
            Panel tile = new BufferedPanel();
            tile.Size = new Size(tileW, tileH);
            tile.Margin = new Padding(col == 0 ? 0 : gapH, row == 0 ? 0 : gapV,
                col == cols - 1 ? 0 : gapH, row == rows - 1 ? 0 : gapV);
            tile.BackColor = Tile;
            tile.Paint += delegate(object s, PaintEventArgs pe)
            {
                bool sel = _selPcId == ti.Id;
                bool online = ti.Online;
                Color line = sel ? Accent : TileLine;
                using (Pen p = new Pen(line, sel ? 2f : 1f))
                {
                    if (sel) pe.Graphics.DrawRectangle(p, 1, 1, tile.Width - 3, tile.Height - 3);
                    else pe.Graphics.DrawRectangle(p, 0, 0, tile.Width - 1, tile.Height - 1);
                }
                using (Pen top = new Pen(online ? Good : Accent, Math.Max(1f, 3f)))
                    pe.Graphics.DrawLine(top, 0, 1, tile.Width, 1);
            };
            tile.Click += delegate { SelectPc(ti.Id, ti.PcName, ti.Online, ti.PcUser); };
            ti.Tile = tile;

            Label status = new Label();
            status.Text = "OFFLINE";
            status.Font = FontOf("Segoe UI", TF(9f), FontStyle.Bold);
            status.ForeColor = Bad;
            status.BackColor = Tile;
            status.SetBounds(0, TY(4), tileW, TY(20));
            status.TextAlign = ContentAlignment.MiddleCenter;
            status.Click += delegate { SelectPc(ti.Id, ti.PcName, ti.Online, ti.PcUser); };
            tile.Controls.Add(status);
            ti.StatusLabel = status;

            Label name = new Label();
            name.Text = "";
            name.Font = FontOf("Segoe UI", TF(11f), FontStyle.Bold);
            name.ForeColor = Fg;
            name.BackColor = Tile;
            name.SetBounds(0, TY(24), tileW, TY(24));
            name.TextAlign = ContentAlignment.MiddleCenter;
            name.AutoEllipsis = true;
            name.Click += delegate { SelectPc(ti.Id, ti.PcName, ti.Online, ti.PcUser); };
            tile.Controls.Add(name);
            ti.NameLabel = name;

            if (_pcIcon != null)
            {
                PictureBox pic = new PictureBox();
                int iw = TX(99), ih = TY(54);
                pic.SetBounds((tileW - iw) / 2, TY(58), iw, ih);
                pic.SizeMode = PictureBoxSizeMode.Zoom;
                pic.BackColor = Tile;
                pic.Image = _pcIconGray;
                pic.Click += delegate { SelectPc(ti.Id, ti.PcName, ti.Online, ti.PcUser); };
                tile.Controls.Add(pic);
                ti.IconBox = pic;
            }
            else
            {
                Label dot = new Label();
                dot.Text = "\u25CF";
                dot.Font = FontOf("Segoe UI", TF(40f), FontStyle.Bold);
                dot.ForeColor = Bad;
                dot.BackColor = Tile;
                dot.SetBounds(0, TY(54), tileW, TY(50));
                dot.TextAlign = ContentAlignment.MiddleCenter;
                dot.Click += delegate { SelectPc(ti.Id, ti.PcName, ti.Online, ti.PcUser); };
                tile.Controls.Add(dot);
                ti.DotLabel = dot;
            }

            Label secs = new Label();
            secs.Text = "";
            secs.Font = FontOf("Segoe UI", TF(11f), FontStyle.Bold);
            secs.ForeColor = Accent;
            secs.BackColor = Tile;
            secs.SetBounds(0, TY(114), tileW, TY(24));
            secs.TextAlign = ContentAlignment.MiddleCenter;
            secs.Visible = false;
            secs.Click += delegate { SelectPc(ti.Id, ti.PcName, ti.Online, ti.PcUser); };
            tile.Controls.Add(secs);
            ti.SecsLabel = secs;

            Button btn = new Button();
            btn.Text = "WAKE";
            btn.FlatStyle = FlatStyle.Flat;
            btn.BackColor = Color.FromArgb(40, 12, 16);
            btn.ForeColor = Fg;
            btn.FlatAppearance.BorderColor = Accent;
            btn.Font = FontOf("Segoe UI", TF(9f), FontStyle.Bold);
            btn.TabStop = false;
            int bw = (int)Math.Round(tileW * 0.55, MidpointRounding.AwayFromZero);
            if (bw < TX(120)) bw = TX(120);
            if (bw > tileW - 24) bw = Math.Max(20, tileW - 24);
            int bh = Math.Max(TY(30), 28);
            btn.SetBounds((tileW - bw) / 2, TY(142), bw, bh);
            btn.Click += delegate
            {
                if (!ti.Online) WakePc(ti.Id);
            };
            tile.Controls.Add(btn);
            ti.ActionBtn = btn;

            _grid.Controls.Add(tile);
            _tileInfo[ti.Id] = ti;
            _tilesById[ti.Id] = tile;
            return ti;
        }

        private void UpdateTile(TileInfo ti, Dictionary<string, object> pc, double scale)
        {
            bool online = Bool(pc, "online");
            string name = Str(pc, "name");
            string status = Str(pc, "status");
            int loginId = Int(pc, "loginId");
            string loginName = Str(pc, "loginName");
            string customer = Str(pc, "customer");
            if (customer.Length == 0) customer = loginName;

            if (ti.Online != online) ti.Tile.Invalidate();
            ti.Online = online;
            ti.PcName = name;
            ti.PcUser = customer;

            int id = Int(pc, "id");
            if (loginId > 0)
            {
                _loginIds[id] = loginId;
                _loginNames[id] = loginName;
            }

            string st = online ? "ONLINE" : (status == "inactive" ? "DISABLED" : "OFFLINE");
            SetText(ti.StatusLabel, st);
            SetColor(ti.StatusLabel, online ? Good : Bad);
            SetText(ti.NameLabel, name);
            if (ti.IconBox != null)
            {
                Image img = online ? _pcIcon : _pcIconGray;
                if (ti.IconBox.Image != img) ti.IconBox.Image = img;
            }
            if (ti.DotLabel != null) SetColor(ti.DotLabel, online ? Good : Bad);

            int secs = Int(pc, "secondsLeft");
            if (online && secs > 0)
            {
                SetText(ti.SecsLabel, FmtTime(secs) + " LEFT");
                SetColor(ti.SecsLabel, secs >= 300 ? Accent : Bad);
                if (!ti.SecsLabel.Visible) ti.SecsLabel.Visible = true;
            }
            else if (ti.SecsLabel.Visible)
            {
                ti.SecsLabel.Visible = false;
            }

            string user = (customer ?? "").Trim();
            string btnText = online ? (user.Length > 0 ? user.ToUpperInvariant() : "ONLINE") : "WAKE";
            SetText(ti.ActionBtn, btnText);
            if (ti.ActionBtn.Enabled != !online) ti.ActionBtn.Enabled = !online;
            SetColor(ti.ActionBtn, online ? Good : Fg);
            Color bc = online ? TileLine : Accent;
            if (ti.ActionBtn.FlatAppearance.BorderColor != bc) ti.ActionBtn.FlatAppearance.BorderColor = bc;
            float fsize = (float)((user.Length <= 12 ? 9.0 : 8.0) * scale);
            if (Math.Abs(ti.BtnFontSize - fsize) > 0.01f)
            {
                ti.ActionBtn.Font = FontOf("Segoe UI", fsize, FontStyle.Bold);
                ti.BtnFontSize = fsize;
            }

            if (ti.Id == _selPcId)
            {
                _selPcName = name;
                _selPcOnline = online;
                _selPcUser = customer;
                _selPcLoginId = loginId;
                _selPcLoginName = loginName;
            }
        }

        private void Render(List<Dictionary<string, object>> pcs)
        {
            _lastPcs = pcs;
            if (_grid == null || _gridHost == null) return;
            int count = pcs == null ? 0 : pcs.Count;
            _gridCols = Math.Min(5, Math.Max(1, count));
            _gridRows = Math.Max(1, (count + 4) / 5);

            int gw = _gridHost.ClientSize.Width;
            int gh = _gridHost.ClientSize.Height;
            double scale = 1.0;
            if (gw > 300 && gh > 120)
            {
                double wall = Math.Min(1460.0, gw - 12.0);
                scale = (wall / (230.0 * _gridCols - 20.0)) * 0.672;
                double byH = (gh / (double)Math.Max(1, _gridRows) - 16.0) / 190.0;
                scale = Math.Min(scale, byH);
            }
            if (scale < 0.55) scale = 0.55;
            _tileFx = scale;
            _tileFy = scale;
            _tileScale = scale;

            int tileW = TX(210);
            int tileH = TY(190);
            int gapH = _gridCols <= 1 ? 0 : 25;
            if (_gridCols > 1)
            {
                int g = (gw - 12 - _gridCols * tileW) / (2 * (_gridCols - 1));
                if (g < gapH) gapH = Math.Max(2, g);
            }
            int gapV = gapH;
            if (_gridRows > 1)
            {
                int g = (gh - _gridRows * tileH) / (2 * (_gridRows - 1));
                if (g < gapV) gapV = Math.Max(0, g);
            }
            _pitchX = tileW + 2 * gapH;
            _pitchY = tileH + 2 * gapV;
            _wallH = _gridRows * tileH + Math.Max(0, _gridRows - 1) * 2 * gapV;
            _gapH = gapH;
            int gridW = _gridCols * tileW + 2 * (_gridCols - 1) * gapH;
            if (_grid.Width != gridW) _grid.Width = gridW;
            EnsurePanelSpan(gridW);

            List<int> ids = new List<int>();
            if (pcs != null)
                foreach (Dictionary<string, object> pc in pcs) ids.Add(Int(pc, "id"));

            bool rebuild = tileW != _lastTileW || tileH != _lastTileH ||
                           gapH != _lastGapH || gapV != _lastGapV ||
                           ids.Count != _tileOrder.Count;
            if (!rebuild)
            {
                for (int i = 0; i < ids.Count; i++)
                    if (ids[i] != _tileOrder[i]) { rebuild = true; break; }
            }

            _loginIds.Clear();
            _loginNames.Clear();

            if (rebuild)
            {
                DisposeTiles();
                _lastTileW = tileW;
                _lastTileH = tileH;
                _lastGapH = gapH;
                _lastGapV = gapV;
                _grid.SuspendLayout();
                if (pcs != null)
                {
                    for (int i = 0; i < pcs.Count; i++)
                    {
                        int id = Int(pcs[i], "id");
                        TileInfo ti = CreateTile(id, i, tileW, tileH, gapH, gapV, _gridCols, _gridRows, scale);
                        _tileOrder.Add(id);
                        UpdateTile(ti, pcs[i], scale);
                    }
                }
                _grid.ResumeLayout(true);
            }
            else if (pcs != null)
            {
                for (int i = 0; i < pcs.Count; i++)
                {
                    int id = Int(pcs[i], "id");
                    TileInfo ti;
                    if (_tileInfo.TryGetValue(id, out ti)) UpdateTile(ti, pcs[i], scale);
                }
            }

            UpdateSelectionState();
            CenterGrid();
        }

        private void SelectPc(int id, string name, bool online, string user)
        {
            _selPcId = id;
            _selPcName = name ?? "";
            _selPcOnline = online;
            _selPcUser = user ?? "";
            _selPcLoginId = 0;
            _selPcLoginName = "";
            int lid;
            if (_loginIds.TryGetValue(id, out lid)) _selPcLoginId = lid;
            string lname;
            if (_loginNames.TryGetValue(id, out lname)) _selPcLoginName = lname ?? "";
            UpdateSelectionState();
            if (_boardCustomerId > 0 && _selPcLoginId > 0 && _selPcLoginId != _boardCustomerId)
            {
                _l3NoteState = Note(_l3Note, _selPcName + " is signed in as " + _selPcLoginName +
                    ". Log that account out first, or pick another PC.");
            }
        }

        private void UpdateSelectionState()
        {
            if (_selPcLabel != null)
            {
                if (_selPcId <= 0)
                {
                    SetText(_selPcLabel, "NONE SELECTED");
                    SetColor(_selPcLabel, Dim);
                }
                else if (_selPcOnline)
                {
                    string who = (_selPcUser ?? "").Trim();
                    SetText(_selPcLabel, who.Length > 0 ? who : "ONLINE");
                    SetColor(_selPcLabel, Good);
                }
                else
                {
                    SetText(_selPcLabel, "OFFLINE");
                    SetColor(_selPcLabel, Bad);
                }
            }
            foreach (Panel p in _tilesById.Values)
            {
                if (p != null && !p.IsDisposed) p.Invalidate();
            }
            if (_selPcHead != null)
            {
                SetText(_selPcHead, _selPcId > 0 ? _selPcName.ToUpperInvariant() : "");
                SetColor(_selPcHead, _selPcOnline ? Good : Bad);
            }
            UpdateStartButton();
        }

        private void UpdateStartButton()
        {
            if (_startBtn == null) return;
            bool inUse = _boardCustomerId > 0 && _selPcLoginId > 0 && _selPcLoginId != _boardCustomerId;
            bool on = _boardCustomerId > 0 && !_boardBusy && _selPcId > 0 &&
                      _selPcOnline && _boardBalance > 0 && !inUse;
            if (_startBtn.Enabled != on) _startBtn.Enabled = on;
            Color back = on ? Accent : Color.FromArgb(46, 20, 24);
            if (_startBtn.BackColor != back) _startBtn.BackColor = back;
            Color fore = on ? Color.FromArgb(20, 6, 8) : Dim;
            SetColor(_startBtn, fore);

            string text;
            if (_boardCustomerId <= 0) text = "START";
            else if (_selPcId <= 0) text = "PICK A PC";
            else if (!_selPcOnline) text = _selPcName.ToUpperInvariant() + " IS OFFLINE";
            else if (inUse) text = "PC IN USE";
            else if (_boardBalance <= 0) text = "INSERT COINS";
            else if (_boardBusy) text = "WAIT...";
            else text = "START";
            SetText(_startBtn, text);
        }

        private void UpdateClaimButton()
        {
            if (_claimBtn == null || _claimBtn.IsDisposed) return;
            bool has = _unclaimedCentavos > 0;
            bool on = has && _boardCustomerId > 0;
            if (_claimBtn.Enabled != on) _claimBtn.Enabled = on;
            Color back = on ? Color.FromArgb(14, 38, 30) : Color.FromArgb(30, 28, 30);
            if (_claimBtn.BackColor != back) _claimBtn.BackColor = back;
            SetColor(_claimBtn, on ? Good : Dim);
            Color border = on ? Good : Color.FromArgb(74, 70, 74);
            if (_claimBtn.FlatAppearance.BorderColor != border) _claimBtn.FlatAppearance.BorderColor = border;

            string amount = _unclaimedMinutes > 0 ? _unclaimedMinutes + " min" : Peso(_unclaimedCentavos);
            if (!has) { SetText(_claimBtn, "NO UNCLAIMED COINS"); return; }
            if (_boardCustomerId <= 0) { SetText(_claimBtn, "LOG IN TO CLAIM " + amount); return; }
            SetText(_claimBtn, "CLAIM " + amount);
        }

        // ---- operations -----------------------------------------------------
        private string Note(Label label, string text)
        {
            string t = text ?? "";
            // Footer labels are never drawn with text any more. Callers that
            // still pass a footer label get the message as a toast instead.
            if (label == _l1Note) _l1NoteText = "";
            if (label == _l2Note) _l2NoteText = "";
            if (label == _l3Note) _l3NoteText = "";
            if (label == _l1Note || label == _l2Note || label == _l3Note)
            {
                if (t.Length > 0) Say(t);
                return t;
            }
            if (label != null && !label.IsDisposed && label.Text != t) label.Text = t;
            return t;
        }

        private void SetRegNote(string text, bool error)
        {
            if (_regNote == null || _regNote.IsDisposed) return;
            SetText(_regNote, text ?? "");
            SetColor(_regNote, error ? Bad : Dim);
        }

        private void OpenRegister()
        {
            if (_boardCustomerId > 0) return;
            if (_regUserBox != null) { _regUserBox.Clear(); _regUserBox.Enabled = true; }
            if (_regPinBox != null) _regPinBox.Clear();
            if (_regPin2Box != null) _regPin2Box.Clear();
            if (_regCreateBtn != null) _regCreateBtn.Enabled = true;
            SetRegNote("Choose a username and PIN, then press CREATE ACCOUNT.", false);
            ShowLayout(2);
        }

        private void DoRegister()
        {
            if (_boardCustomerId > 0) return;
            string user = _regUserBox == null ? "" : (_regUserBox.Text ?? "").Trim();
            string pin = _regPinBox == null ? "" : (_regPinBox.Text ?? "").Trim();
            string pin2 = _regPin2Box == null ? "" : (_regPin2Box.Text ?? "").Trim();
            if (user.Length == 0) { SetRegNote("Type the username you want.", true); return; }
            if (pin.Length == 0) { SetRegNote("Type a PIN.", true); return; }
            if (pin != pin2) { SetRegNote("The two PINs do not match.", true); return; }
            if (_regCreateBtn != null) _regCreateBtn.Enabled = false;
            SetRegNote("Creating account...", false);
            try
            {
                string body = "{\"username\":\"" + Escape(user) + "\",\"pin\":\"" + Escape(pin) + "\"}";
                Dictionary<string, object> d = Api("POST", "/api/status/register", body);
                if (!Bool(d, "ok"))
                {
                    string msg = Str(d, "message");
                    SetRegNote(msg.Length > 0 ? msg : "Could not create the account.", true);
                    if (_regPinBox != null) { _regPinBox.Clear(); _regPinBox.Focus(); }
                    if (_regPin2Box != null) _regPin2Box.Clear();
                    return;
                }
                if (_userBox != null) _userBox.Text = user;
                if (_pinBox != null) _pinBox.Text = pin;
                if (_regUserBox != null) _regUserBox.Clear();
                if (_regPinBox != null) _regPinBox.Clear();
                if (_regPin2Box != null) _regPin2Box.Clear();
                ShowLayout(1);
                DoLogin();
            }
            catch (Exception ex)
            {
                SetRegNote("Server unreachable: " + ex.Message, true);
            }
            finally
            {
                if (_regCreateBtn != null && !_regCreateBtn.IsDisposed) _regCreateBtn.Enabled = true;
            }
        }

        private void DoLogin()
        {
            if (_boardCustomerId > 0 || _loginBtn == null || !_loginBtn.Enabled) return;
            string user = _userBox == null ? "" : (_userBox.Text ?? "").Trim();
            string pin = _pinBox == null ? "" : (_pinBox.Text ?? "").Trim();
            if (user.Length == 0)
            {
                if (_toast != null) _toast.Show("Type your username first.", false);
                return;
            }
            if (pin.Length == 0)
            {
                if (_toast != null) _toast.Show("Type your PIN.", false);
                return;
            }
            _loginBtn.Enabled = false;
            try
            {
                string body = "{\"username\":\"" + Escape(user) + "\",\"pin\":\"" + Escape(pin) + "\"}";
                Dictionary<string, object> d = Api("POST", "/api/status/login", body);
                if (!Bool(d, "ok"))
                {
                    string msg = Str(d, "message");
                    if (_toast != null)
                        _toast.Show(msg.Length > 0 ? msg : "Invalid username or PIN.", false);
                    if (_pinBox != null) _pinBox.Clear();
                    return;
                }
                _boardCustomerId = Int(d, "id");
                _boardCustomerName = Str(d, "name");
                _boardBalance = Int(d, "balanceMinutes");
                _boardPushed = false;
                _acctIdleLeft = _acctIdleTotal;
                _boardSince = UnixNow();
                if (_pinBox != null) _pinBox.Clear();
                if (_l3User != null) _l3User.Text = _boardCustomerName.ToUpperInvariant();
                ShowLayout(3);
                if (_cashVal != null) _cashVal.Text = "P0.00";
                if (_minVal != null) _minVal.Text = "0 min";
                if (_balVal != null) _balVal.Text = HoursMinutes(_boardBalance);
                _lastCashCentavos = 0;
                _lastCoinMinutes = 0;
                _l3NoteState = Note(_l3Note, _boardBalance > 0
                    ? "Insert coins to add time, then pick a PC and press START."
                    : "No time on this account - insert coins now.");
                ArmCoins();
                UpdateSelectionState();
                UpdateClaimButton();
                if (_acctTimer != null) _acctTimer.Start();
            }
            catch (Exception ex)
            {
                if (_toast != null) _toast.Show("Server unreachable: " + ex.Message, false);
            }
            finally
            {
                if (_loginBtn != null && !_loginBtn.IsDisposed) _loginBtn.Enabled = true;
            }
        }

        private void DoLogout()
        {
            try { Api("POST", "/api/status/coin-cancel", "{}"); } catch { }
            try { Api("POST", "/api/status/logout", "{}"); } catch { }
            ClearBoardState();
            ShowLayout(1);
        }

        private void ClearBoardState()
        {
            _boardCustomerId = 0;
            _boardCustomerName = "";
            _boardBalance = 0;
            _boardBusy = false;
            _boardPushed = false;
            _armNoteShown = false;
            _coinSlotOn = false;
            _coinSlotLeft = 0;
            _idleNoteShown = false;
            _lastCashCentavos = 0;
            _lastCoinMinutes = 0;
            if (_l3Coin != null) _l3Coin.Visible = false;
            _noAdoptUntil = DateTime.UtcNow.AddSeconds(4);
            if (_acctTimer != null) _acctTimer.Stop();
            if (_userBox != null && _pinBox != null)
            {
                _userBox.Clear();
                _pinBox.Clear();
            }
            if (_l3User != null) _l3User.Text = "";
            if (_cashVal != null) _cashVal.Text = "P0.00";
            if (_minVal != null) _minVal.Text = "0 min";
            if (_balVal != null) _balVal.Text = HoursMinutes(0);
            ShowLayout(1);
            UpdateStartButton();
            UpdateClaimButton();
        }

        private void ArmCoins()
        {
            if (_boardCustomerId <= 0) return;
            try
            {
                string body = "{\"customerId\":" + _boardCustomerId + "}";
                Dictionary<string, object> d = Api("POST", "/api/status/coin-arm", body);
                if (!Bool(d, "ok") && !_armNoteShown)
                {
                    Note(_l3Note, Str(d, "message"));
                    _armNoteShown = true;
                }
            }
            catch { }
        }

        private void PollAccount()
        {
            if (_boardCustomerId <= 0) return;
            try
            {
                Dictionary<string, object> d = Api("GET",
                    "/api/status/account?id=" + _boardCustomerId + "&since=" + _boardSince, "");
                if (!Bool(d, "ok")) return;
                int cash = Int(d, "cashCentavos");
                int coinMinutes = Int(d, "coinMinutes");
                _lastCashCentavos = cash;
                _lastCoinMinutes = coinMinutes;
                _boardBalance = Int(d, "balanceMinutes");
                if (_cashVal != null) SetText(_cashVal, Peso2(cash));
                if (_minVal != null) SetText(_minVal, coinMinutes + " min");
                if (_balVal != null) SetText(_balVal, HoursMinutes(_boardBalance));
                bool armed = Bool(d, "armed");
                int armLeft = Int(d, "armSecondsLeft");
                if (!armed || armLeft < 20) ArmCoins();
                if (_coinSlotOn && armLeft > 0) ShowCoinSlot(true, armLeft);
                if (_boardBalance > 0 && _l3NoteState != null && _l3NoteState.StartsWith("No time"))
                    _l3NoteState = Note(_l3Note, "Balance is ready - pick a PC and press START.");
                UpdateStartButton();
            }
            catch { }
        }

        private void DoClaimCoins()
        {
            if (_boardCustomerId <= 0 || _unclaimedCentavos <= 0) return;
            if (_claimBtn == null || !_claimBtn.Enabled) return;
            _claimBtn.Enabled = false;
            try
            {
                string body = "{\"customerId\":" + _boardCustomerId + "}";
                Dictionary<string, object> d = Api("POST", "/api/status/claim-coins", body);
                if (!Bool(d, "ok"))
                {
                    string msg = Str(d, "message");
                    Note(_l3Note, msg.Length > 0 ? msg : "Could not claim the coins.");
                    return;
                }
                int minutes = Int(d, "minutes");
                int coins = Int(d, "coins");
                int cents = Int(d, "centavos");
                _boardBalance = Int(d, "balanceMinutes");
                if (_balVal != null) SetText(_balVal, HoursMinutes(_boardBalance));
                _unclaimedCentavos = 0;
                _unclaimedCount = 0;
                _unclaimedMinutes = 0;
                if (coins <= 0)
                {
                    if (_toast != null) _toast.Show("No unclaimed coins left.", false);
                }
                else
                {
                    string msg = "CLAIMED " + Peso(cents);
                    if (minutes > 0) msg += " - +" + minutes + " min";
                    if (_toast != null) _toast.Show(msg, true);
                }
                _l3NoteState = Note(_l3Note, "Unclaimed coins added. Balance is now " +
                    HoursMinutes(_boardBalance) + ".");
                UpdateStartButton();
            }
            catch (Exception ex)
            {
                Note(_l3Note, "Server unreachable: " + ex.Message);
            }
            finally
            {
                UpdateClaimButton();
            }
        }

        private void DoStart()
        {
            if (_boardCustomerId <= 0 || _boardBusy) return;
            if (_selPcId <= 0)
            {
                Note(_l3Note, "Click the PC you want to use above.");
                return;
            }
            if (_selPcLoginId > 0 && _selPcLoginId != _boardCustomerId)
            {
                _l3NoteState = Note(_l3Note, _selPcName + " is signed in as " +
                    (_selPcLoginName.Length > 0 ? _selPcLoginName : "another account") +
                    ". Log that account out first.");
                return;
            }
            if (_boardBalance <= 0)
            {
                Note(_l3Note, "Insert coins first.");
                return;
            }
            _boardBusy = true;
            UpdateStartButton();
            _l3NoteState = Note(_l3Note, "Starting on " + _selPcName + "...");
            try
            {
                string body = "{\"customerId\":" + _boardCustomerId + ",\"pcId\":" + _selPcId + "}";
                Dictionary<string, object> d = Api("POST", "/api/status/start", body);
                if (!Bool(d, "ok"))
                {
                    string msg = Str(d, "message");
                    _l3NoteState = Note(_l3Note, msg.Length > 0 ? msg : "Could not start.");
                    return;
                }
                int minutes = Int(d, "minutes");
                string pcName = Str(d, "pcName");
                _l3NoteState = Note(_l3Note, "Playing on " + pcName + " for " + minutes +
                    " min. Please go to your seat.");
                if (_toast != null)
                    _toast.Show(_boardCustomerName + " started on " + pcName + " - " + minutes + " min", true);
                DoLogout();
            }
            catch (Exception ex)
            {
                Note(_l3Note, "Server unreachable: " + ex.Message);
            }
            finally
            {
                _boardBusy = false;
                UpdateStartButton();
            }
        }

        private void WakePc(int id)
        {
            try
            {
                string text = Post(_server.TrimEnd('/') + "/api/status/wake", "{\"id\":" + id + "}");
                JavaScriptSerializer ser = new JavaScriptSerializer();
                ser.MaxJsonLength = int.MaxValue;
                Dictionary<string, object> d = ser.Deserialize<Dictionary<string, object>>(text);
                if (Bool(d, "ok"))
                {
                    if (_toast != null) _toast.Show("Wake packet sent to PC #" + id + ".", true);
                }
                else
                {
                    string msg = Str(d, "message");
                    if (_toast != null) _toast.Show(msg.Length > 0 ? msg : "Wake failed.", false);
                }
            }
            catch (Exception ex)
            {
                if (_toast != null) _toast.Show("Wake failed: " + ex.Message, false);
            }
        }

        private void ShowLayout(int n)
        {
            if (_l1 == null) return;
            _l1.Visible = n == 1;
            _l2.Visible = n == 2;
            _l3.Visible = n == 3;
            CenterPanelContent(_l1);
            CenterPanelContent(_l2);
            CenterPanelContent(_l3);
            if (n == 1)
            {
                if (_userBox != null) _userBox.Focus();
            }
            else if (n == 2)
            {
                if (_regUserBox != null && _regUserBox.Enabled) _regUserBox.Focus();
            }
        }
    }
}
