using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using RigWatch.App.Theme;

namespace RigWatch.App.Demo;

/// <summary>Draws the app, a pretend mouse and captions frame by frame, and hands the frames to ffmpeg.</summary>
internal sealed class Film : IDisposable
{
    public const int Width = 1440, Height = 810, Fps = 30;
    private static readonly Typeface Strong = new(new FontFamily("Segoe UI Variable Display, Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private static readonly Typeface Plain = new(new FontFamily("Segoe UI Variable Text, Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private static readonly Geometry Arrow = Geometry.Parse("M0,0 L0,17 L4,13.2 L6.7,19.4 L9.4,18.2 L6.7,12.2 L12.2,12 Z");

    private readonly Process _ffmpeg;
    private readonly RenderTargetBitmap _picture = new(Width, Height, 96, 96, PixelFormats.Pbgra32);
    private readonly byte[] _bytes = new byte[Width * Height * 4];
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private BitmapSource? _before;
    private double _fade, _ripple = 1, _captionShown;
    private string _caption = "", _shownCaption = "";
    private Point _mouse = new(Width * 0.62, Height * 0.6);

    public Film(string file, string ffmpeg)
    {
        _ffmpeg = Process.Start(new ProcessStartInfo(ffmpeg)
        {
            ArgumentList =
            {
                "-y", "-loglevel", "error", "-f", "rawvideo", "-pix_fmt", "bgra", "-s", $"{Width}x{Height}", "-r", $"{Fps}", "-i", "-",
                "-c:v", "libx264", "-preset", "slow", "-crf", "19", "-pix_fmt", "yuv420p", "-movflags", "+faststart", file,
            },
            RedirectStandardInput = true, UseShellExecute = false, CreateNoWindow = true,
        })!;
    }

    /// <summary>What to show: the app's window, or a card drawn by <see cref="Card"/>.</summary>
    public Visual? Scene { get; set; }

    /// <summary>An open list or the overlay, and where it is.</summary>
    public (BitmapSource Picture, Rect At)? OnTop { get; set; }

    public bool ShowMouse { get; set; }
    public string Caption { set => _caption = value; }

    public async Task HoldAsync(double seconds)
    {
        for (var i = 0; i < seconds * Fps; i++)
            await FrameAsync();
    }

    /// <summary>Moves the mouse there, calling <paramref name="moved"/> on the way.</summary>
    public async Task MoveAsync(Point to, double seconds = 0.7, Action<Point>? moved = null)
    {
        var from = _mouse;
        var frames = Math.Max(1, (int)(seconds * Fps));
        for (var i = 1; i <= frames; i++)
        {
            var t = (double)i / frames;
            _mouse = from + (to - from) * (t * t * (3 - 2 * t));
            moved?.Invoke(_mouse);
            await FrameAsync();
        }
    }

    public async Task ClickAsync(Point at, Action act, double moveSeconds = 0.7)
    {
        await MoveAsync(at, moveSeconds);
        _ripple = 0;
        await HoldAsync(0.12);
        await CutAsync(act);
    }

    /// <summary>Changes the scene, waits off camera until it is ready, and blends over from the last picture.</summary>
    public async Task CutAsync(Action act, int readyMs = 700)
    {
        _before = BitmapSource.Create(Width, Height, 96, 96, PixelFormats.Pbgra32, null, _bytes, Width * 4);
        act();
        await Task.Delay(readyMs);
        _fade = 1;
        await FrameAsync();
    }

    private async Task FrameAsync()
    {
        await Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
        _picture.Clear();
        var back = new DrawingVisual();
        using (var dc = back.RenderOpen())
            dc.DrawRectangle(Palette.Brush(Palette.Hex("#0F1115")), null, new Rect(0, 0, Width, Height));
        _picture.Render(back);
        if (Scene != null)
            _picture.Render(Scene);

        var front = new DrawingVisual();
        using (var dc = front.RenderOpen())
            DrawFront(dc);
        _picture.Render(front);
        _picture.CopyPixels(_bytes, Width * 4, 0);
        await _ffmpeg.StandardInput.BaseStream.WriteAsync(_bytes);

        // Not faster than the clock, or the live readings would seem to crawl.
        var ahead = 1000.0 / Fps - _clock.Elapsed.TotalMilliseconds;
        if (ahead > 1)
            await Task.Delay((int)ahead);
        _clock.Restart();
    }

    private void DrawFront(DrawingContext dc)
    {
        if (OnTop is { } top)
            dc.DrawImage(top.Picture, top.At);
        if (_fade > 0 && _before != null)
        {
            dc.PushOpacity(_fade);
            dc.DrawImage(_before, new Rect(0, 0, Width, Height));
            dc.Pop();
            _fade -= 0.125;
        }
        DrawCaption(dc);
        if (!ShowMouse)
            return;
        if (_ripple < 1)
        {
            var ring = new SolidColorBrush(Color.FromArgb((byte)(200 * (1 - _ripple)), 0x22, 0xD3, 0xEE));
            dc.DrawEllipse(null, new Pen(ring, 3), _mouse, 6 + 20 * _ripple, 6 + 20 * _ripple);
            _ripple += 0.09;
        }
        dc.PushTransform(new TranslateTransform(_mouse.X, _mouse.Y));
        dc.PushTransform(new ScaleTransform(1.35, 1.35));
        dc.DrawGeometry(Brushes.White, new Pen(Brushes.Black, 1.1), Arrow);
        dc.Pop();
        dc.Pop();
    }

    private void DrawCaption(DrawingContext dc)
    {
        // The old one goes before the new one comes.
        var change = _caption != _shownCaption;
        _captionShown = Math.Clamp(_captionShown + (change ? -0.17 : 0.12), 0, 1);
        if (change && _captionShown == 0)
            _shownCaption = _caption;
        if (_shownCaption.Length == 0 || _captionShown == 0)
            return;
        var text = Words(_shownCaption, 22, Strong, Palette.Text);
        var box = new Rect((Width - text.Width) / 2 - 26, Height - 74 + 10 * (1 - _captionShown), text.Width + 52, 48);
        dc.PushOpacity(_captionShown);
        dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(0xF2, 0x1B, 0x1F, 0x2B)), new Pen(Palette.Brush(Palette.Hex("#4C3F86")), 1.4), box, 24, 24);
        dc.DrawText(text, new Point(box.X + 26, box.Y + (box.Height - text.Height) / 2));
        dc.Pop();
    }

    public static FormattedText Words(string text, double size, Typeface face, Color color) =>
        new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, size, Palette.Brush(color), 1);

    /// <summary>The opening and closing card.</summary>
    public static DrawingVisual Card(string title, string line, string? small = null)
    {
        var card = new DrawingVisual();
        using var dc = card.RenderOpen();
        dc.DrawRectangle(new RadialGradientBrush(Palette.Hex("#1D1B33"), Palette.Hex("#0F1115")) { RadiusX = 0.7, RadiusY = 0.8 }, null, new Rect(0, 0, Width, Height));
        var logo = new BitmapImage(new Uri("pack://application:,,,/Assets/RigWatch.ico"));
        var largest = BitmapDecoder.Create(new Uri("pack://application:,,,/Assets/RigWatch.ico"), BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames.MaxBy(f => f.PixelWidth) ?? (BitmapSource)logo;
        dc.DrawImage(largest, new Rect(Width / 2.0 - 60, 200, 120, 120));
        void Middle(FormattedText t, double y) => dc.DrawText(t, new Point((Width - t.Width) / 2, y));
        Middle(Words(title, 62, Strong, Palette.Text), 346);
        Middle(Words(line, 25, Plain, Palette.TextSecondary), 440);
        if (small != null)
            Middle(Words(small, 17, Plain, Palette.TextMuted), 512);
        return card;
    }

    /// <summary>Some other program filling the screen, for the overlay to sit on.</summary>
    public static DrawingVisual OtherProgram()
    {
        var picture = new DrawingVisual();
        using var dc = picture.RenderOpen();
        dc.DrawRectangle(new LinearGradientBrush(Palette.Hex("#23324F"), Palette.Hex("#3A2A55"), 35), null, new Rect(0, 0, Width, Height));
        dc.DrawRoundedRectangle(Palette.Brush(Palette.Hex("#15181F")), new Pen(Palette.Brush(Palette.Hex("#2B303B")), 1), new Rect(120, 76, 1010, 640), 12, 12);
        dc.DrawRectangle(Palette.Brush(Palette.Hex("#1B1F28")), null, new Rect(121, 114, 200, 600));
        for (var i = 0; i < 3; i++)
            dc.DrawEllipse(Palette.Brush(Palette.Hex("#3A4150")), null, new Point(144 + i * 20, 95), 5.5, 5.5);
        var random = new Random(11);
        string[] inks = { "#7C8AA5", "#8B7CC8", "#5AA9A0", "#B58A5A", "#5B6475" };
        for (var i = 0; i < 11; i++)
            dc.DrawRoundedRectangle(Palette.Brush(Palette.Hex("#333A48")), null, new Rect(140, 136 + i * 30, 60 + random.Next(90), 9), 4, 4);
        for (var row = 0; row < 22; row++)
        {
            var x = 345.0 + random.Next(0, 4) * 26;
            for (var word = 0; word < 2 + random.Next(4); word++)
            {
                var width = 34 + random.Next(96);
                dc.DrawRoundedRectangle(Palette.Brush(Palette.Hex(inks[random.Next(inks.Length)])), null, new Rect(x, 132 + row * 25, width, 9), 4, 4);
                x += width + 12;
            }
        }
        return picture;
    }

    public void Dispose()
    {
        _ffmpeg.StandardInput.Close();
        if (!_ffmpeg.WaitForExit(60_000) || _ffmpeg.ExitCode != 0)
            throw new InvalidOperationException("ffmpeg could not finish the video.");
        _ffmpeg.Dispose();
    }
}
