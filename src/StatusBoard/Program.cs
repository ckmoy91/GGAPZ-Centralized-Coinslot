using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Pisonet.StatusBoard
{
    internal static class Program
    {
        private static readonly object ErrorLock = new object();
        private static int _errorCount;
        private static string _errorLine = "";

        internal static int ErrorCount
        {
            get { lock (ErrorLock) return _errorCount; }
        }

        internal static string ErrorLine
        {
            get { lock (ErrorLock) return _errorLine; }
        }

        internal static void NoteError()
        {
            lock (ErrorLock)
            {
                _errorCount++;
                _errorLine = "last at " + DateTime.Now.ToString("H:mm:ss");
            }
        }

        internal static void LogError(Exception ex)
        {
            try
            {
                string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "statusboard-error.log");
                if (File.Exists(path) && new FileInfo(path).Length > 64 * 1024) File.Delete(path);
                string text = DateTime.Now.ToString("s") + "  " +
                    (ex == null ? "Unknown error." : ex.ToString()) + Environment.NewLine;
                File.AppendAllText(path, text);
            }
            catch { }
            NoteError();
        }

        [STAThread]
        static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            Application.ThreadException += delegate(object s, System.Threading.ThreadExceptionEventArgs e)
            {
                LogError(e == null ? null : e.Exception);
            };
            AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e)
            {
                LogError(e == null ? null : e.ExceptionObject as Exception);
            };

            string url = StatusConfig.Load();
            if (string.IsNullOrEmpty(url))
            {
                using (SetupForm setup = new SetupForm())
                {
                    if (setup.ShowDialog() != DialogResult.OK) return;
                    url = setup.Url;
                    StatusConfig.Save(url);
                }
            }

            // The daily 04:07 task starts this same program with "keepfresh": it
            // checks whether the shop is idle and, if so, swaps in a fresh board.
            foreach (string a in Environment.GetCommandLineArgs())
                if (string.Equals(a, KeepFresh.Arg, StringComparison.OrdinalIgnoreCase))
                {
                    KeepFresh.Daily(url);
                    return;
                }

            try
            {
                BoardForm board = new BoardForm(url);
                string shot = null;
                foreach (string a in Environment.GetCommandLineArgs())
                    if (a.StartsWith("/shot:")) shot = a.Substring(6);

                if (!string.IsNullOrEmpty(shot))
                {
                    Timer shotTimer = new Timer();
                    shotTimer.Interval = 7000;
                    shotTimer.Tick += delegate
                    {
                        shotTimer.Stop();
                        try { board.TakeShot(shot); } catch (Exception ex) { LogError(ex); }
                        board.CloseForShot();
                    };
                    shotTimer.Start();
                }
                Application.Run(board);
            }
            catch (Exception ex)
            {
                LogError(ex);
            }
        }
    }

    internal static class StatusConfig
    {
        private const string KeyPath = @"Software\Pisonet\StatusBoard";
        private const string Value = "ServerUrl";

        internal static string Load()
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(KeyPath))
                {
                    if (k != null)
                    {
                        object v = k.GetValue(Value);
                        string s = v == null ? "" : v.ToString().Trim();
                        if (s.Length > 0) return s;
                    }
                }
                using (RegistryKey k = Registry.LocalMachine.OpenSubKey(KeyPath))
                {
                    if (k != null)
                    {
                        object v = k.GetValue(Value);
                        string s = v == null ? "" : v.ToString().Trim();
                        if (s.Length > 0) return s;
                    }
                }
            }
            catch { }
            return "";
        }

        internal static void Save(string url)
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(KeyPath))
                {
                    if (k == null) return;
                    k.SetValue(Value, (url ?? "").Trim());
                }
            }
            catch { }
        }
    }

    internal sealed class SetupForm : Form
    {
        private TextBox _urlBox;
        private Label _note;

        internal string Url { get; private set; }

        internal SetupForm()
        {
            Text = "Pisonet Status Board - setup";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterScreen;
            MaximizeBox = false;
            MinimizeBox = false;
            ClientSize = new Size(520, 210);
            BackColor = BoardForm.Bg;
            ForeColor = BoardForm.Fg;
            Font = BoardForm.FontOf("Segoe UI", 10f);
            Url = "http://localhost:8080";

            Label title = new Label();
            title.Text = "STATUS BOARD SETUP";
            title.Font = BoardForm.FontOf("Segoe UI", 14f, FontStyle.Bold);
            title.ForeColor = BoardForm.Accent;
            title.AutoSize = true;
            title.Location = new Point(24, 20);
            Controls.Add(title);

            Label prompt = new Label();
            prompt.Text = "Server address (for example http://192.168.1.10:8080)";
            prompt.AutoSize = true;
            prompt.ForeColor = BoardForm.Dim;
            prompt.Location = new Point(24, 62);
            Controls.Add(prompt);

            _urlBox = new TextBox();
            _urlBox.Text = Url;
            _urlBox.Font = BoardForm.FontOf("Segoe UI", 12f);
            _urlBox.BackColor = Color.FromArgb(32, 14, 16);
            _urlBox.ForeColor = BoardForm.Fg;
            _urlBox.BorderStyle = BorderStyle.FixedSingle;
            _urlBox.Location = new Point(24, 90);
            _urlBox.Width = 470;
            Controls.Add(_urlBox);

            _note = new Label();
            _note.Text = "";
            _note.AutoSize = false;
            _note.ForeColor = BoardForm.Bad;
            _note.Location = new Point(24, 124);
            _note.Size = new Size(470, 22);
            Controls.Add(_note);

            Button save = new Button();
            save.Text = "SAVE";
            save.FlatStyle = FlatStyle.Flat;
            save.BackColor = Color.FromArgb(40, 12, 16);
            save.ForeColor = BoardForm.Fg;
            save.FlatAppearance.BorderColor = BoardForm.Accent;
            save.Font = BoardForm.FontOf("Segoe UI", 10f, FontStyle.Bold);
            save.Size = new Size(120, 34);
            save.Location = new Point(254, 158);
            save.Click += delegate
            {
                string u = (_urlBox.Text ?? "").Trim();
                if (u.Length == 0) { _note.Text = "Type the server address."; return; }
                if (!u.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                    !u.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    u = "http://" + u;
                while (u.EndsWith("/")) u = u.Substring(0, u.Length - 1);
                Url = u;
                DialogResult = DialogResult.OK;
                Close();
            };
            Controls.Add(save);

            Button cancel = new Button();
            cancel.Text = "CANCEL";
            cancel.FlatStyle = FlatStyle.Flat;
            cancel.BackColor = Color.FromArgb(40, 12, 16);
            cancel.ForeColor = BoardForm.Fg;
            cancel.FlatAppearance.BorderColor = BoardForm.TileLine;
            cancel.Font = BoardForm.FontOf("Segoe UI", 10f, FontStyle.Bold);
            cancel.Size = new Size(120, 34);
            cancel.Location = new Point(384, 158);
            cancel.DialogResult = DialogResult.Cancel;
            Controls.Add(cancel);

            AcceptButton = save;
            CancelButton = cancel;
        }
    }

    internal sealed class AdminUnlockForm : Form
    {
        private TextBox _user;
        private TextBox _pin;
        private Label _note;

        internal string Username { get { return (_user.Text ?? "").Trim(); } }
        internal string Pin { get { return _pin.Text ?? ""; } }

        internal AdminUnlockForm()
        {
            Text = "Pisonet - Admin";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.CenterParent;
            MaximizeBox = false;
            MinimizeBox = false;
            ClientSize = new Size(400, 280);
            BackColor = BoardForm.Bg;
            ForeColor = BoardForm.Fg;
            Font = BoardForm.FontOf("Segoe UI", 10f);

            Label head = new Label();
            head.Text = "ADMIN";
            head.Font = BoardForm.FontOf("Segoe UI", 14f, FontStyle.Bold);
            head.ForeColor = BoardForm.Accent;
            head.AutoSize = true;
            head.Location = new Point(22, 16);
            Controls.Add(head);

            Label l1 = new Label();
            l1.Text = "USERNAME";
            l1.Font = BoardForm.FontOf("Segoe UI", 8f, FontStyle.Bold);
            l1.ForeColor = BoardForm.Dim;
            l1.AutoSize = true;
            l1.Location = new Point(22, 54);
            Controls.Add(l1);

            _user = new TextBox();
            _user.Font = BoardForm.FontOf("Segoe UI", 12f);
            _user.BackColor = Color.FromArgb(32, 14, 16);
            _user.ForeColor = BoardForm.Fg;
            _user.BorderStyle = BorderStyle.FixedSingle;
            _user.Location = new Point(22, 74);
            _user.Width = 356;
            Controls.Add(_user);

            Label l2 = new Label();
            l2.Text = "PASSWORD";
            l2.Font = BoardForm.FontOf("Segoe UI", 8f, FontStyle.Bold);
            l2.ForeColor = BoardForm.Dim;
            l2.AutoSize = true;
            l2.Location = new Point(22, 108);
            Controls.Add(l2);

            _pin = new TextBox();
            _pin.Font = BoardForm.FontOf("Segoe UI", 12f);
            _pin.BackColor = Color.FromArgb(32, 14, 16);
            _pin.ForeColor = BoardForm.Fg;
            _pin.BorderStyle = BorderStyle.FixedSingle;
            _pin.PasswordChar = '\u25CF';
            _pin.Location = new Point(22, 128);
            _pin.Width = 356;
            Controls.Add(_pin);

            _note = new Label();
            _note.Text = "Admin account only - customer PINs do not work here.";
            _note.ForeColor = BoardForm.Dim;
            _note.AutoSize = false;
            _note.Location = new Point(22, 164);
            _note.Size = new Size(356, 22);
            Controls.Add(_note);

            Button unlock = new Button();
            unlock.Text = "UNLOCK";
            unlock.FlatStyle = FlatStyle.Flat;
            unlock.BackColor = Color.FromArgb(40, 12, 16);
            unlock.ForeColor = BoardForm.Fg;
            unlock.FlatAppearance.BorderColor = BoardForm.Accent;
            unlock.Font = BoardForm.FontOf("Segoe UI", 10f, FontStyle.Bold);
            unlock.Size = new Size(120, 34);
            unlock.Location = new Point(124, 204);
            unlock.Click += delegate
            {
                if (Username.Length == 0 || Pin.Length == 0)
                {
                    _note.Text = "Enter the admin username and password.";
                    _note.ForeColor = BoardForm.Bad;
                    return;
                }
                DialogResult = DialogResult.OK;
                Close();
            };
            Controls.Add(unlock);

            Button cancel = new Button();
            cancel.Text = "Cancel";
            cancel.FlatStyle = FlatStyle.Flat;
            cancel.DialogResult = DialogResult.Cancel;
            cancel.Location = new Point(254, 204);
            cancel.Size = new Size(120, 34);
            cancel.BackColor = Color.FromArgb(40, 12, 16);
            cancel.ForeColor = BoardForm.Fg;
            cancel.FlatAppearance.BorderColor = BoardForm.TileLine;
            Controls.Add(cancel);

            AcceptButton = unlock;
            CancelButton = cancel;
            Shown += delegate { _user.Focus(); };
        }
    }

    internal sealed class LogoLabel : Control
    {
        internal LogoLabel()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw |
                     ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (StringFormat sf = new StringFormat())
            {
                sf.Alignment = StringAlignment.Center;
                sf.LineAlignment = StringAlignment.Center;
                using (SolidBrush b = new SolidBrush(BoardForm.Accent))
                {
                    e.Graphics.DrawString("GGAPZ", BoardForm.FontOf("Bahnschrift SemiCondensed", 34f, FontStyle.Bold),
                        b, new RectangleF(0, 8, Width, Height * 0.58f), sf);
                    e.Graphics.DrawString("NET CAFE", BoardForm.FontOf("Segoe UI", 11f, FontStyle.Bold),
                        b, new RectangleF(0, Height * 0.60f, Width, Height * 0.28f), sf);
                }
            }
        }
    }

    internal sealed class Toast : Control
    {
        private readonly Timer _anim = new Timer();
        private readonly Timer _wait = new Timer();
        private string _text = "";
        private bool _ok = true;
        private int _alpha;
        private bool _fadingOut;
        internal int BottomMargin = 26;

        internal Toast()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            Width = 390;
            Height = 64;
            Visible = false;
            _anim.Interval = 16;
            _anim.Tick += AnimTick;
            _wait.Interval = 3200;
            _wait.Tick += delegate
            {
                _wait.Stop();
                _fadingOut = true;
                _anim.Start();
            };
        }

        internal void Show(string text, bool ok)
        {
            _text = text ?? "";
            _ok = ok;
            _alpha = 0;
            _fadingOut = false;
            Visible = true;
            Reposition();
            BringToFront();
            _wait.Stop();
            _anim.Stop();
            _anim.Start();
            Invalidate();
        }

        internal void Reposition()
        {
            Control p = Parent;
            if (p == null) return;
            Left = Math.Max(0, (p.ClientSize.Width - Width) / 2);
            Top = Math.Max(0, p.ClientSize.Height - BottomMargin - Height);
        }

        private void AnimTick(object s, EventArgs e)
        {
            if (!_fadingOut)
            {
                _alpha += 48;
                if (_alpha >= 255)
                {
                    _alpha = 255;
                    _anim.Stop();
                    _wait.Start();
                }
            }
            else
            {
                _alpha -= 24;
                if (_alpha <= 0)
                {
                    _alpha = 0;
                    _anim.Stop();
                    Visible = false;
                }
            }
            Invalidate();
        }

        private static GraphicsPath Round(Rectangle r, int radius)
        {
            int d = radius * 2;
            GraphicsPath p = new GraphicsPath();
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (_alpha <= 0) return;
            Rectangle r = new Rectangle(1, 1, Width - 3, Height - 3);
            int a = _alpha;
            int bgA = a * 236 / 255;
            Color line = _ok ? BoardForm.Good : BoardForm.Accent;
            using (GraphicsPath path = Round(r, 14))
            using (SolidBrush fill = new SolidBrush(Color.FromArgb(bgA, 26, 12, 14)))
            using (Pen border = new Pen(Color.FromArgb(a, line.R, line.G, line.B), 2f))
            using (SolidBrush text = new SolidBrush(Color.FromArgb(a, 242, 242, 242)))
            using (StringFormat sf = new StringFormat())
            {
                sf.Alignment = StringAlignment.Center;
                sf.LineAlignment = StringAlignment.Center;
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                e.Graphics.FillPath(fill, path);
                e.Graphics.DrawPath(border, path);
                e.Graphics.DrawString(_text, BoardForm.FontOf("Segoe UI", 10f, FontStyle.Bold), text,
                    new RectangleF(12, 0, Width - 24, Height), sf);
            }
        }
    }

    internal static class LogoImage
    {
        internal static Image Load()
        {
            string[] names = { "logo.png", "logo.jpg", "ggapz.png", "ggapz.jpg" };
            foreach (string n in names)
            {
                Image img = LoadName(n);
                if (img != null) return img;
            }
            return null;
        }

        internal static Image LoadName(string name)
        {
            try
            {
                string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, name);
                if (!File.Exists(path)) return null;
                using (Image src = Image.FromFile(path))
                {
                    int w = src.Width, h = src.Height;
                    Bitmap bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
                    using (Graphics g = Graphics.FromImage(bmp))
                    {
                        g.Clear(Color.Transparent);
                        g.DrawImage(src, new Rectangle(0, 0, w, h));
                    }
                    RemoveWhite(bmp);
                    return bmp;
                }
            }
            catch { return null; }
        }

        // The supplied artwork has an opaque white background. Make near-white
        // pixels transparent so the logo and PC icon sit on the dark board.
        internal static void RemoveWhite(Bitmap bmp)
        {
            try
            {
                int w = bmp.Width, h = bmp.Height;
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
                            byte b = buf[o], g = buf[o + 1], r = buf[o + 2], a = buf[o + 3];
                            if (a > 0 && r > 235 && g > 235 && b > 235)
                                buf[o + 3] = 0;
                        }
                    }
                    Marshal.Copy(buf, 0, bd.Scan0, buf.Length);
                }
                finally { bmp.UnlockBits(bd); }
            }
            catch { }
        }
    }
}
