using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Windows.Forms;

namespace Pisonet.Agent
{
    // Loads the kiosk wallpaper from the folder next to Pisonet.Agent.exe.
    internal static class Wallpaper
    {
        private static Image _img;
        private static bool _tried;
        private static int _frames;
        private static int _delayMs;

        public static int FrameCount { get { return _frames; } }

        // Milliseconds per GIF frame as authored by the file itself.
        public static int DelayMs { get { return _delayMs; } }

        public static bool Animated { get { return _frames > 1; } }

        public static Image Load()
        {
            if (_tried) return _img;
            _tried = true;

            string dir = AppDomain.CurrentDomain.BaseDirectory;
            string[] names = new string[]
            {
                // Animated GIF first: GDI+ decodes GIF frames natively, so a
                // moving wallpaper needs no media runtime on the client.
                "wallpaper.gif", "wallpaper.animation.gif", "bg.gif", "background.gif",
                "wallpaper.jpg", "wallpaper.jpeg", "wallpaper.png",
                "bg.jpg", "bg.png", "background.jpg", "background.png"
            };

            foreach (string n in names)
            {
                string p = Path.Combine(dir, n);
                if (!File.Exists(p)) continue;
                try
                {
                    _img = Image.FromFile(p);
                    _frames = _img.GetFrameCount(FrameDimension.Time);
                    _delayMs = ReadDelayMs(_img, _frames);
                    break;
                }
                catch { }
            }
            return _img;
        }

        // The GGAPZ Net Cafe logo shown above the agent's login menu.
        private static Image _logo;
        private static bool _logoTried;

        public static Image LoadLogo()
        {
            if (_logoTried) return _logo;
            _logoTried = true;

            string dir = AppDomain.CurrentDomain.BaseDirectory;
            string[] names = new string[] { "agentlogo.png", "agentlogo.jpg", "logo.png" };
            foreach (string n in names)
            {
                string p = Path.Combine(dir, n);
                if (!File.Exists(p)) continue;
                try { _logo = Image.FromFile(p); break; }
                catch { }
            }
            return _logo;
        }

        // GIF frame delays live in the 0x5100 property as little-endian int32
        // hundredths of a second. Falls back to 50 ms (20 fps) if absent.
        private static int ReadDelayMs(Image img, int frames)
        {
            try
            {
                foreach (PropertyItem pi in img.PropertyItems)
                {
                    if (pi.Id != 0x5100 && pi.Id != 0x5101) continue;
                    if (pi.Value == null || pi.Value.Length < 4) continue;
                    int cnt = pi.Value.Length / 4;
                    if (cnt < frames) continue;
                    long sum = 0;
                    for (int i = 0; i < frames; i++) sum += BitConverter.ToInt32(pi.Value, i * 4);
                    int ms = (int)Math.Round(sum / (double)frames * 10.0);
                    return ms > 0 ? ms : 50;
                }
            }
            catch { }
            return 50;
        }
    }

    // Panel that paints the wallpaper as its background.
    //
    // The scaled + dimmed picture is rendered once into a cached bitmap and
    // then blitted 1:1, so painting and child transparency stay cheap and the
    // screen does not flicker. When the wallpaper is an animated GIF, that
    // cache is rebuilt once per animation tick and shared by every panel.
    public class WallPanel : Panel
    {
        // Shared cache: the login and account panels are the same size and use
        // the same picture, so they reuse one bitmap instead of building two.
        private static Bitmap _cache;
        private static Size _cacheSize = Size.Empty;
        private static Image _cacheWall;
        private static int _cacheDim = -1;
        private static int _cacheFrame = -1;

        // ---- animation -------------------------------------------------
        // Rebuilding the cache means stretching the frame to full screen,
        // which costs ~36 ms at 1920x1080 with high-quality bilinear. So the
        // GIF's own 20 fps is throttled: the cloud drift still reads smoothly
        // around 7 fps, and the timer only runs while a wallpaper panel is
        // actually on screen - i.e. while the machine waits for a customer.
        private static System.Windows.Forms.Timer _anim;
        private static readonly System.Collections.Generic.List<WallPanel> _live =
            new System.Collections.Generic.List<WallPanel>();
        private static int _frame;
        private static int _step = 1;

        // Measured on a 1920x1080 client at the login screen: roughly
        // 46 ms of CPU per second of wall time plus 37 ms per animated frame,
        // i.e. ~25% of one core at 5 fps and ~20% at 4 fps. Raise this for
        // smoother motion, lower it if the clients are old. The timer stops
        // entirely once a session starts, so gameplay is unaffected.
        public static int AnimFps = 5;
        public static InterpolationMode AnimQuality = InterpolationMode.HighQualityBilinear;
        public static bool AnimationEnabled = true;

        private Image _wall;
        private int _dim = 55;

        public WallPanel()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint |
                     ControlStyles.SupportsTransparentBackColor, true);
            DoubleBuffered = true;
            BackColor = Theme.Bg;
        }

        public Image Wall
        {
            get { return _wall; }
            set { _wall = value; Invalidate(); }
        }

        public int DimPercent
        {
            get { return _dim; }
            set { _dim = value; Invalidate(); }
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (DesignMode) return;
            if (Visible && FindForm() != null)
            {
                if (!_live.Contains(this)) _live.Add(this);
                SyncAnimation();
            }
            else
            {
                if (_live.Remove(this)) SyncAnimation();
            }
        }

        // Start, retune, or stop the single shared timer based on how many
        // wallpaper panels are currently visible.
        private static void SyncAnimation()
        {
            bool want = AnimationEnabled && _live.Count > 0 && Wallpaper.Animated;
            if (!want)
            {
                if (_anim != null) { _anim.Stop(); }
                return;
            }

            int gifFps = (int)Math.Round(1000.0 / Math.Max(1, Wallpaper.DelayMs));
            // Round UP so playback never exceeds AnimFps, and so a target below
            // the GIF's own rate always lands on a real frame boundary.
            _step = Math.Max(1, (int)Math.Ceiling(gifFps / (double)Math.Max(1, AnimFps)));
            int interval = Wallpaper.DelayMs * _step;

            if (_anim == null)
            {
                _anim = new System.Windows.Forms.Timer();
                _anim.Tick += delegate
                {
                    _frame += _step;
                    if (_frame >= Wallpaper.FrameCount) _frame %= Wallpaper.FrameCount;
                    for (int i = 0; i < _live.Count; i++)
                    {
                        WallPanel p = _live[i];
                        if (p != null && p.Visible) { p.Invalidate(); RefreshChildren(p); }
                    }
                };
            }
            if (_anim.Interval != interval) _anim.Interval = interval;
            if (!_anim.Enabled) _anim.Start();
        }

        // Controls with a transparent BackColor (the logo, the labels) borrow
        // their pixels from this panel. Invalidating only the panel would leave
        // them showing a stale frame, so they get invalidated as well.
        private static void RefreshChildren(Control parent)
        {
            foreach (Control c in parent.Controls)
            {
                c.Invalidate();
                if (c.HasChildren) RefreshChildren(c);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_live.Remove(this)) SyncAnimation();
            }
            base.Dispose(disposing);
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            Invalidate();
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            Size s = ClientSize;
            if (s.Width <= 0 || s.Height <= 0) return;

            Bitmap bmp = EnsureCache(s, _wall, _dim);
            if (bmp != null) e.Graphics.DrawImageUnscaled(bmp, 0, 0);
            else Theme.GradientBackground(e.Graphics, new Rectangle(0, 0, s.Width, s.Height));
        }

        private static Bitmap EnsureCache(Size s, Image wall, int dim)
        {
            int frame = Wallpaper.Animated ? _frame : 0;
            if (_cache != null && _cacheSize == s &&
                ReferenceEquals(_cacheWall, wall) && _cacheDim == dim && _cacheFrame == frame)
                return _cache;

            try
            {
                if (_cache != null) _cache.Dispose();
                _cache = new Bitmap(s.Width, s.Height, PixelFormat.Format24bppRgb);
                _cacheSize = s;
                _cacheWall = wall;
                _cacheDim = dim;
                _cacheFrame = frame;

                using (Graphics g = Graphics.FromImage(_cache))
                {
                    if (wall == null)
                    {
                        Theme.GradientBackground(g, new Rectangle(0, 0, s.Width, s.Height));
                        return _cache;
                    }

                    g.InterpolationMode = Wallpaper.Animated ? AnimQuality
                                                              : InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.SmoothingMode = SmoothingMode.None;

                    // Pick the current GIF frame before drawing. This mutates
                    // the shared Image, which is safe because painting happens
                    // right here on the UI thread.
                    if (Wallpaper.Animated && Wallpaper.FrameCount > 1)
                    {
                        try { wall.SelectActiveFrame(FrameDimension.Time, frame); }
                        catch { }
                    }

                    // Cover-fit: fill the screen, crop what sticks out.
                    double scale = Math.Max((double)s.Width / wall.Width,
                                            (double)s.Height / wall.Height);
                    int w = (int)Math.Round(wall.Width * scale);
                    int h = (int)Math.Round(wall.Height * scale);
                    int x = (s.Width - w) / 2;
                    int y = (s.Height - h) / 2;
                    g.DrawImage(wall, new Rectangle(x, y, w, h));

                    if (dim > 0)
                    {
                        int a = Math.Min(200, dim * 255 / 100);
                        using (SolidBrush b = new SolidBrush(Color.FromArgb(a, 10, 5, 6)))
                            g.FillRectangle(b, 0, 0, s.Width, s.Height);
                    }
                }
            }
            catch
            {
                if (_cache != null) { _cache.Dispose(); _cache = null; }
                _cacheSize = Size.Empty;
            }
            return _cache;
        }
    }
}
