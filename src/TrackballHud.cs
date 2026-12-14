using System.ComponentModel;

namespace G600Studio;

internal sealed class TrackballHud : IDisposable
{
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 400 };
    private SettingsPopup? popup;
    private (string Path, TrackballHudState Value)? previous;
    private bool polling, disposed;

    public TrackballHud()
    {
        timer.Tick += async (_, _) => await Poll();
        timer.Start();
    }

    public bool Enabled => timer.Enabled;
    public bool HasDevice => previous.HasValue;

    public void SetEnabled(bool enabled)
    {
        timer.Enabled = enabled;
        if (enabled) timer.Interval = 400;
        else
        {
            previous = null;
            popup?.Dismiss();
        }
    }

    private async Task Poll()
    {
        if (polling || !ErgoDevice.TrackballIo.Wait(0)) return;
        polling = true;
        (string Path, TrackballHudState Value)? sample = null;
        try
        {
            sample = await Task.Run<(string, TrackballHudState)?>(async () =>
            {
                using var device = ErgoDevice.Open(KeyboardModel.Trackball61);
                var state = await device.ReadTrackballHud();
                return state == null ? null : (device.Path, state);
            });
        }
        catch (IOException) { }
        catch (Win32Exception) { }
        finally
        {
            ErgoDevice.TrackballIo.Release();
            polling = false;
        }

        if (disposed || !Enabled) return;
        timer.Interval = sample?.Value.Layer != null ? 120 : sample.HasValue ? 400 : 3000;
        if (sample is { } next && previous is { } before && next.Value != before.Value &&
            StringComparer.OrdinalIgnoreCase.Equals(before.Path, next.Path))
        {
            var lines = Changes(before.Value, next.Value);
            if (lines.Count > 0) (popup ??= new()).ShowSettings(lines);
        }
        previous = sample;
    }

    internal static List<string> Changes(TrackballHudState beforeState, TrackballHudState nextState)
    {
        var before = beforeState.Settings;
        var next = nextState.Settings;
        var lines = new List<string>();
        if (before.PointerDpi != next.PointerDpi) lines.Add($"通常　{next.PointerDpi} DPI");
        if (before.PrecisionDpi != next.PrecisionDpi) lines.Add($"精密　{next.PrecisionDpi} DPI");
        if (before.ScrollDpi != next.ScrollDpi) lines.Add($"スクロール　{next.ScrollDpi} DPI");
        if (before.AutoEnabled != next.AutoEnabled)
            lines.Add(next.AutoEnabled ? $"自動マウスレイヤー　L{next.AutoLayer}" : "自動マウスレイヤー　オフ");
        else if (before.AutoLayer != next.AutoLayer) lines.Add($"自動切替先　L{next.AutoLayer}");
        if (before.AutoDelay != next.AutoDelay)
            lines.Add($"戻るまで　{(next.AutoDelay == 0 ? 1000 : next.AutoDelay)} ms");
        if (before.AutoThreshold != next.AutoThreshold)
            lines.Add(next.PrecisionThreshold.HasValue ? $"通常のしきい値　{next.AutoThreshold}" : $"反応しきい値　{next.AutoThreshold}");
        if (before.PrecisionThreshold != next.PrecisionThreshold && next.PrecisionThreshold is { } precision)
            lines.Add($"精密のしきい値　{precision}");
        if (beforeState.Layer is { } prior && nextState.Layer?.ChangeSince(prior) is { } change)
            lines.Add(change.Intermediate is { } intermediate
                ? $"レイヤー　L{intermediate} → L{change.Destination}"
                : $"レイヤー　L{change.Destination}");
        return lines;
    }

    public void Dispose()
    {
        disposed = true;
        timer.Dispose();
        popup?.Dispose();
    }

    internal sealed class SettingsPopup : Form
    {
        private GestureStroke? stroke;
        private readonly System.Windows.Forms.Timer hideTimer = new() { Interval = 1900 };
        private readonly Font titleFont = new("Yu Gothic UI", 10);
        private readonly Font valueFont = new("Yu Gothic UI", 15, FontStyle.Bold);
        private string contents = "";

        private readonly string headingText;

        private readonly bool center;
        public SettingsPopup(string headingText = "Trackball 61", bool center = false)
        {
            this.headingText = headingText;
            this.center = center;
            Text = headingText + " の画面通知";
            BackColor = Color.FromArgb(28, 35, 44);
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            Enabled = false;
            DoubleBuffered = true;
            Opacity = 0.97;
            hideTimer.Tick += (_, _) => Dismiss();
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                const int noActivate = 0x08000000, toolWindow = 0x80, transparent = 0x20;
                var parameters = base.CreateParams;
                parameters.ExStyle |= noActivate | toolWindow | transparent;
                return parameters;
            }
        }

        public void ShowSettings(List<string> lines, GestureStroke? gesture = null)
        {
            stroke = gesture;
            var screen = Screen.FromPoint(Cursor.Position);
            var workArea = screen.WorkingArea;
            if (!IsHandleCreated || Screen.FromControl(this).DeviceName != screen.DeviceName)
                Location = new(workArea.Left + 24, workArea.Top + 24);
            _ = Handle;
            int Scale(int pixels) => LogicalToDeviceUnits(pixels);
            contents = string.Join(Environment.NewLine, lines);
            int textHeight = Math.Max(Scale(32 * lines.Count), TextRenderer.MeasureText(contents, valueFont).Height);
            ClientSize = new(Scale(360), Scale(52) + textHeight + (gesture == null ? 0 : Scale(130)));
            int x = center ? workArea.Left + (workArea.Width - Width) / 2 : workArea.Right - Width - Scale(24);
            Location = new(x, workArea.Bottom - Height - Scale(24));
            if (!Visible) Show();
            Invalidate();
            hideTimer.Stop();
            if (gesture == null) hideTimer.Start();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            int padding = LogicalToDeviceUnits(17);
            int width = ClientSize.Width - 2 * padding;
            int valueTop = LogicalToDeviceUnits(36);
            var heading = new Rectangle(padding, LogicalToDeviceUnits(9), width, LogicalToDeviceUnits(25));
            var body = new Rectangle(padding, valueTop, width, ClientSize.Height - valueTop);
            TextRenderer.DrawText(e.Graphics, headingText, titleFont, heading, Color.FromArgb(141, 222, 201),
                TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(e.Graphics, contents, valueFont, body, Color.FromArgb(246, 248, 250),
                TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            if (stroke?.Points is { Count: > 1 } points)
            {
                float left = points.Min(p => p.X), top = points.Min(p => p.Y);
                float dx = points.Max(p => p.X) - left, dy = points.Max(p => p.Y) - top;
                float height = LogicalToDeviceUnits(104);
                float scale = Math.Min(width / Math.Max(dx, 1), height / Math.Max(dy, 1));
                float x = padding + (width - dx * scale) / 2;
                float y = ClientSize.Height - padding - (height + dy * scale) / 2;
                var path = points.Select(p => new PointF(x + (p.X - left) * scale, y + (p.Y - top) * scale)).ToArray();
                using var pen = new Pen(Widgets.Accent, LogicalToDeviceUnits(3));
                e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                e.Graphics.DrawLines(pen, path);
                e.Graphics.FillEllipse(Brushes.White, path[^1].X - 4, path[^1].Y - 4, 8, 8);
            }
        }

        public void Dismiss()
        {
            hideTimer.Stop();
            Hide();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                hideTimer.Dispose();
                titleFont.Dispose();
                valueFont.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
