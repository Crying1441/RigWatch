using System.Runtime.InteropServices;
using VRAMbo.App.Theme;
using VRAMbo.Core.Model;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace VRAMbo.App;

/// <summary>
/// Notification-area icon that shows the hottest current GPU temperature in the alert color, with
/// Open, Pause sampling and Exit. Balloon tips show as Windows notifications.
/// </summary>
public sealed class TrayIcon : IDisposable
{
    private readonly Forms.NotifyIcon _icon;
    private readonly Forms.ContextMenuStrip _menu;
    private readonly Forms.ToolStripMenuItem _pauseItem;
    private readonly Forms.ToolStripMenuItem _overlayItem;
    private readonly Forms.ToolStripMenuItem _clickItem;
    private IntPtr _hIcon;
    private string? _lastKey;
    private (double? Temp, Severity? Level, bool Paused) _shown;
    private long _lastToastMs;

    public TrayIcon(Action open, Action<bool> setPaused, Action<bool> setOverlay, Action<bool> setClickThrough, Action exit)
    {
        var menu = _menu = new Forms.ContextMenuStrip
        {
            Renderer = new Forms.ToolStripProfessionalRenderer(new MenuColors()),
            ShowImageMargin = false,
            ShowCheckMargin = true,
        };
        menu.Items.Add("Open VRAMbo", null, (_, _) => open());
        // Click, not CheckedChanged: the check marks also follow changes made in Settings.
        _overlayItem = new Forms.ToolStripMenuItem("Show overlay") { CheckOnClick = true };
        _overlayItem.Click += (_, _) => setOverlay(_overlayItem.Checked);
        menu.Items.Add(_overlayItem);
        _clickItem = new Forms.ToolStripMenuItem("Clicks pass through overlay") { CheckOnClick = true };
        _clickItem.Click += (_, _) => setClickThrough(_clickItem.Checked);
        menu.Items.Add(_clickItem);
        _pauseItem = new Forms.ToolStripMenuItem("Pause sampling") { CheckOnClick = true };
        _pauseItem.CheckedChanged += (_, _) => setPaused(_pauseItem.Checked);
        menu.Items.Add(_pauseItem);
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => exit());

        _icon = new Forms.NotifyIcon
        {
            Text = "VRAMbo",
            ContextMenuStrip = menu,
            Visible = true,
        };
        _icon.DoubleClick += (_, _) => open();
        _icon.MouseClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left)
                open();
        };
        FollowLook();
        Appearance.Changed += FollowLook;
    }

    private void FollowLook()
    {
        _menu.ForeColor = Gdi(Palette.Text);
        _menu.BackColor = Gdi(Palette.Raised);
        // The separators and items made earlier keep the color they were given.
        foreach (Forms.ToolStripItem item in _menu.Items)
            item.ForeColor = _menu.ForeColor;
        _lastKey = null;
        Render(_shown.Temp, _shown.Level, _shown.Paused);
    }

    private static Drawing.Color Gdi(System.Windows.Media.Color c) => Drawing.Color.FromArgb(255, c.R, c.G, c.B);

    public void ShowOverlayState(bool shown, bool clickThrough)
    {
        _overlayItem.Checked = shown;
        _clickItem.Checked = clickThrough;
        _clickItem.Enabled = shown;
    }

    public void Update(Sample sample, Severity? level, bool paused)
    {
        var hottest = new[] { SensorKeys.GpuTempCore, SensorKeys.GpuTempHotspot, SensorKeys.GpuTempMemory }
            .Select(sample.Get).Where(v => v != null).Select(v => v!.Value).DefaultIfEmpty(double.NaN).Max();
        Render(double.IsNaN(hottest) ? null : hottest, level, paused);

        var parts = new List<string> { "VRAMbo" };
        if (sample.Get(SensorKeys.GpuTempCore) is { } core) parts.Add($"GPU {core:0} °C");
        if (sample.Get(SensorKeys.GpuTempMemory) is { } mem) parts.Add($"memory {mem:0} °C");
        if (sample.Get(SensorKeys.GpuPower) is { } power) parts.Add($"{power:0} W");
        if (sample.Get(SensorKeys.GpuVramUsed) is { } vram && SensorCapacity.For(SensorKeys.GpuVramUsed, sample.Values) is { } cap)
            parts.Add($"VRAM {vram:0.0}/{cap.Nominal:0.#} GB");
        if (paused) parts.Add("paused");
        var text = string.Join(" · ", parts);
        _icon.Text = text.Length > 127 ? text[..127] : text;
    }

    public void Notify(EventRecord e)
    {
        var now = TimeUtil.NowMs();
        if (now - _lastToastMs < 30_000 && e.Severity != Severity.Critical)
            return;
        _lastToastMs = now;
        var icon = e.Severity == Severity.Critical ? Forms.ToolTipIcon.Error : Forms.ToolTipIcon.Warning;
        _icon.ShowBalloonTip(8000, e.Severity == Severity.Critical ? "VRAMbo: critical" : "VRAMbo: warning", e.Message, icon);
    }

    private void Render(double? temp, Severity? level, bool paused)
    {
        _shown = (temp, level, paused);
        if (Appearance.Settings.TrayShowsIcon)
        {
            RenderAppIcon(level, paused);
            return;
        }
        var text = temp is { } t ? Math.Min(999, Math.Round(t)).ToString("0") : "--";
        var key = $"{text}|{level}|{paused}";
        if (key == _lastKey)
            return;
        _lastKey = key;

        // On the taskbar and not in the app, so a light look must not make it dark on dark.
        var look = Appearance.Look.IsLight ? Look.Default : Appearance.Look;
        var color = paused ? look.TextMuted : level switch { Severity.Critical => look.Crit, Severity.Warning => look.Warn, _ => look.Ok };
        const int size = 32;
        using var bmp = new Drawing.Bitmap(size, size, Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = Drawing.Graphics.FromImage(bmp))
        {
            g.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.TextRenderingHint = Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            g.Clear(Drawing.Color.Transparent);
            using (var path = RoundedRect(new Drawing.RectangleF(0.5f, 0.5f, size - 1, size - 1), 7))
            using (var bg = new Drawing.SolidBrush(Drawing.Color.FromArgb(255, 23, 26, 33)))
            using (var border = new Drawing.Pen(Drawing.Color.FromArgb(255, color.R, color.G, color.B), 2.2f))
            {
                g.FillPath(bg, path);
                g.DrawPath(border, path);
            }

            var fontSize = text.Length >= 3 ? 12.5f : 16f;
            using var font = new Drawing.Font("Segoe UI", fontSize, Drawing.FontStyle.Bold, Drawing.GraphicsUnit.Pixel);
            using var brush = new Drawing.SolidBrush(Drawing.Color.FromArgb(255, color.R, color.G, color.B));
            var format = new Drawing.StringFormat { Alignment = Drawing.StringAlignment.Center, LineAlignment = Drawing.StringAlignment.Center };
            g.DrawString(text, font, brush, new Drawing.RectangleF(0, 1, size, size), format);
        }

        Show(bmp);
    }

    /// <summary>The app's icon, with a dot in the corner while there is an alert.</summary>
    private void RenderAppIcon(Severity? level, bool paused)
    {
        var (kind, tone) = (Appearance.Settings.Icon, Appearance.Settings.IconTone);
        var alert = !paused && level >= Severity.Warning;
        var key = $"{kind}|{tone}|{(alert ? level : null)}|{paused}";
        if (key == _lastKey)
            return;
        _lastKey = key;

        var size = Forms.SystemInformation.SmallIconSize.Width;
        using var picture = new Drawing.Bitmap(new System.IO.MemoryStream(AppIcon.Png(kind, tone, size)));
        using var bmp = new Drawing.Bitmap(size, size, Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = Drawing.Graphics.FromImage(bmp))
        {
            g.SmoothingMode = Drawing.Drawing2D.SmoothingMode.AntiAlias;
            var fade = new Drawing.Imaging.ImageAttributes();
            fade.SetColorMatrix(new Drawing.Imaging.ColorMatrix { Matrix33 = paused ? 0.45f : 1 });
            g.DrawImage(picture, new Drawing.Rectangle(0, 0, size, size), 0, 0, size, size, Drawing.GraphicsUnit.Pixel, fade);
            if (alert)
            {
                var d = size * 0.44f;
                using var dot = new Drawing.SolidBrush(Gdi(level == Severity.Critical ? Look.Default.Crit : Look.Default.Warn));
                using var edge = new Drawing.Pen(Drawing.Color.FromArgb(255, 20, 20, 20), Math.Max(1, size / 16f));
                g.FillEllipse(dot, size - d - 1, size - d - 1, d, d);
                g.DrawEllipse(edge, size - d - 1, size - d - 1, d, d);
            }
        }
        Show(bmp);
    }

    private void Show(Drawing.Bitmap bmp)
    {
        var hIcon = bmp.GetHicon();
        var old = _icon.Icon;
        _icon.Icon = Drawing.Icon.FromHandle(hIcon);
        old?.Dispose();
        if (_hIcon != IntPtr.Zero)
            DestroyIcon(_hIcon);
        _hIcon = hIcon;
    }

    private static Drawing.Drawing2D.GraphicsPath RoundedRect(Drawing.RectangleF r, float radius)
    {
        var d = radius * 2;
        var path = new Drawing.Drawing2D.GraphicsPath();
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    public void Dispose()
    {
        Appearance.Changed -= FollowLook;
        _icon.Visible = false;
        _icon.Dispose();
        if (_hIcon != IntPtr.Zero)
            DestroyIcon(_hIcon);
    }

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr handle);

    private sealed class MenuColors : Forms.ProfessionalColorTable
    {
        private static Drawing.Color Bg => Gdi(Palette.Raised);
        private static Drawing.Color Hover => Gdi(Palette.Over(Appearance.Look.IsLight ? Appearance.Look.Selected : Appearance.Look.Segment, Palette.Raised));
        private static Drawing.Color Line => Gdi(Palette.Border);

        public override Drawing.Color ToolStripDropDownBackground => Bg;
        public override Drawing.Color MenuBorder => Line;
        public override Drawing.Color MenuItemBorder => Hover;
        public override Drawing.Color MenuItemSelected => Hover;
        public override Drawing.Color MenuItemSelectedGradientBegin => Hover;
        public override Drawing.Color MenuItemSelectedGradientEnd => Hover;
        public override Drawing.Color ImageMarginGradientBegin => Bg;
        public override Drawing.Color ImageMarginGradientMiddle => Bg;
        public override Drawing.Color ImageMarginGradientEnd => Bg;
        public override Drawing.Color SeparatorDark => Line;
        public override Drawing.Color SeparatorLight => Line;
        public override Drawing.Color CheckBackground => Hover;
        public override Drawing.Color CheckSelectedBackground => Hover;
    }
}
