using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Pisonet.Agent
{
    // Shared look for the kiosk: same dark red / black theme as the Status Board.
    internal static class Theme
    {
        public static readonly Color Bg = Color.FromArgb(12, 7, 9);
        public static readonly Color Bg2 = Color.FromArgb(34, 8, 11);
        public static readonly Color Bg3 = Color.FromArgb(8, 5, 7);
        public static readonly Color Tile = Color.FromArgb(26, 12, 14);
        public static readonly Color TileHi = Color.FromArgb(38, 18, 21);
        public static readonly Color Line = Color.FromArgb(96, 28, 34);
        public static readonly Color Fg = Color.FromArgb(236, 232, 230);
        public static readonly Color Dim = Color.FromArgb(174, 142, 146);
        public static readonly Color Accent = Color.FromArgb(255, 70, 85);
        public static readonly Color AccentDark = Color.FromArgb(154, 24, 36);
        public static readonly Color Good = Color.FromArgb(52, 211, 153);
        public static readonly Color Bad = Color.FromArgb(255, 70, 85);
        public static readonly Color OnAccent = Color.FromArgb(24, 4, 6);

        public static Font Display(float size)
        {
            string[] names = new string[]
            {
                "Bahnschrift SemiCondensed", "Bahnschrift Condensed",
                "Bahnschrift", "Impact", "Segoe UI"
            };
            foreach (string n in names)
            {
                try
                {
                    Font f = new Font(n, size, FontStyle.Bold);
                    if (string.Equals(f.Name, n, StringComparison.OrdinalIgnoreCase) ||
                        f.Name.IndexOf("Bahnschrift", StringComparison.OrdinalIgnoreCase) >= 0)
                        return f;
                    f.Dispose();
                }
                catch { }
            }
            return new Font("Segoe UI", size, FontStyle.Bold);
        }

        public static Font Body(float size, bool bold)
        {
            return new Font("Segoe UI", size, bold ? FontStyle.Bold : FontStyle.Regular);
        }

        public static void GradientBackground(Graphics g, Rectangle bounds)
        {
            if (bounds.Width <= 0 || bounds.Height <= 0) return;
            using (LinearGradientBrush b = new LinearGradientBrush(bounds, Bg2, Bg3, 90f))
                g.FillRectangle(b, bounds);
        }

        public static GraphicsPath Round(Rectangle r, int radius)
        {
            GraphicsPath p = new GraphicsPath();
            int d = radius * 2;
            if (d > r.Height) d = r.Height;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static Button MakeButton(string text, bool primary)
        {
            Button b = new Button();
            b.Text = text;
            b.Font = Body(11f, primary);
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderSize = 1;
            b.Margin = new Padding(6, 4, 6, 4);
            if (primary)
            {
                b.BackColor = Accent;
                b.ForeColor = OnAccent;
                b.FlatAppearance.BorderColor = Accent;
                b.FlatAppearance.MouseOverBackColor = Color.FromArgb(255, 96, 110);
                b.FlatAppearance.MouseDownBackColor = AccentDark;
            }
            else
            {
                b.BackColor = Tile;
                b.ForeColor = Fg;
                b.FlatAppearance.BorderColor = Line;
                b.FlatAppearance.MouseOverBackColor = TileHi;
                b.FlatAppearance.MouseDownBackColor = AccentDark;
            }
            return b;
        }

        public static TextBox MakeBox()
        {
            TextBox b = new TextBox();
            b.Font = Body(16f, false);
            b.BackColor = Tile;
            b.ForeColor = Fg;
            b.BorderStyle = BorderStyle.FixedSingle;
            b.TextAlign = HorizontalAlignment.Center;
            return b;
        }
    }

    // Plain panel with double buffering turned on, so the border strip and the
    // labels on it repaint without flickering.
    public class FlatPanel : Panel
    {
        public FlatPanel()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw, true);
            DoubleBuffered = true;
        }
    }

    // Double-buffered TableLayoutPanel: the kiosk screens use one of these on
    // top of the wallpaper, and buffering here stops the label/button repaint
    // storm that causes flicker.
    public class DblTableLayoutPanel : TableLayoutPanel
    {
        public DblTableLayoutPanel()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.SupportsTransparentBackColor, true);
            DoubleBuffered = true;
        }
    }

    // Rounded bubble that slides in at the lower-right corner, same look as
    // the Status Board notification. It uses a rounded Region instead of a
    // transparent background, so it never repaints the wallpaper behind it.
    internal sealed class Toast : Control
    {
        private readonly Timer _anim = new Timer();
        private readonly Timer _wait = new Timer();
        private string _text = "";
        private bool _ok = true;
        private int _homeX;
        private int _fromX;
        private int _targetX;

        public Toast()
        {
            SetStyle(ControlStyles.UserPaint |
                     ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer, true);
            BackColor = Theme.Tile;
            Width = 390;
            Height = 64;
            Visible = false;
            UsingRoundedRegion();

            _anim.Interval = 16;
            _anim.Tick += delegate
            {
                int step = Math.Max(12, Math.Abs(_targetX - Left) / 4);
                if (Left < _targetX) Left = Math.Min(_targetX, Left + step);
                else if (Left > _targetX) Left = Math.Max(_targetX, Left - step);

                if (Left == _targetX)
                {
                    _anim.Stop();
                    if (_targetX == _homeX) { _wait.Stop(); _wait.Start(); }
                    else Visible = false;
                }
            };

            _wait.Interval = 3200;
            _wait.Tick += delegate
            {
                _wait.Stop();
                _targetX = _fromX;
                _anim.Start();
            };
        }

        private void UsingRoundedRegion()
        {
            using (GraphicsPath path = Theme.Round(new Rectangle(0, 0, Width, Height), 14))
            {
                Region = new Region(path);
            }
        }

        public void Notify(string text, bool ok)
        {
            if (string.IsNullOrEmpty(text) || Parent == null) return;
            if (Parent.ClientSize.Width < Width + 40) return;

            _text = text;
            _ok = ok;
            PlaceAtCorner();
            _fromX = Parent.ClientSize.Width + 10;
            _targetX = _homeX;
            Left = _fromX;
            Visible = true;
            BringToFront();
            _anim.Start();
        }

        // Keeps the bubble in the lower-right corner when the window resizes.
        public void Reposition()
        {
            if (Parent == null) return;
            PlaceAtCorner();
            if (Visible && _targetX == _homeX) Left = _homeX;
        }

        private void PlaceAtCorner()
        {
            _homeX = Math.Max(8, Parent.ClientSize.Width - Width - 26);
            Top = Math.Max(8, Parent.ClientSize.Height - Height - 26);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            Color accent = _ok ? Theme.Good : Theme.Accent;
            Rectangle r = new Rectangle(0, 0, Width - 1, Height - 1);

            using (GraphicsPath path = Theme.Round(r, 14))
            {
                using (SolidBrush fill = new SolidBrush(Theme.Tile))
                    g.FillPath(fill, path);
                using (Pen pen = new Pen(accent, 1.4f))
                    g.DrawPath(pen, path);
            }

            using (SolidBrush bar = new SolidBrush(accent))
                g.FillRectangle(bar, 14, 14, 4, Height - 28);

            using (SolidBrush dot = new SolidBrush(accent))
                g.FillEllipse(dot, Width - 28, 24, 12, 12);

            using (Font f = Theme.Body(10f, true))
            using (SolidBrush text = new SolidBrush(Theme.Fg))
            using (StringFormat sf = new StringFormat())
            {
                sf.LineAlignment = StringAlignment.Center;
                sf.Trimming = StringTrimming.EllipsisCharacter;
                sf.FormatFlags = StringFormatFlags.NoWrap;
                g.DrawString(_text, f, text, new RectangleF(30, 4, Width - 70, Height - 8), sf);
            }
        }
    }
}
