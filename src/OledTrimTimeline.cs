namespace G600Studio;

internal sealed class OledTrimTimeline : Control
{
    private decimal duration, start, end;
    private decimal? playhead;
    private bool? draggingStart;
    private int grabOffset;
    private bool changed;
    private int HandleWidth => LogicalToDeviceUnits(10);
    private int Inset => LogicalToDeviceUnits(15);
    private int TrackWidth => Math.Max(1, ClientSize.Width - Inset * 2);

    internal event Action<decimal, decimal>? RangeChanged;
    internal event EventHandler? RangeCommitted;
    internal event Action<decimal>? FrameRequested;

    internal OledTrimTimeline()
    {
        Dock = DockStyle.Fill;
        DoubleBuffered = true;
        AccessibleName = "ループ範囲。左右のつまみをドラッグ。";
    }

    internal void SetRange(decimal length, decimal first, decimal last)
    {
        if (duration != length) playhead = null;
        duration = Math.Max(0, length);
        start = Math.Clamp(first, 0, duration);
        end = Math.Clamp(last, start, duration);
        Invalidate();
    }

    internal void SetPlayhead(decimal position)
    {
        playhead = position;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        int height = LogicalToDeviceUnits(12), top = LogicalToDeviceUnits(7);
        using var track = new SolidBrush(Color.FromArgb(61, 75, 92));
        e.Graphics.FillRectangle(track, Inset, top, TrackWidth, height);
        if (duration <= 0) return;

        int left = Position(start), right = Position(end);
        using var range = new SolidBrush(Color.FromArgb(41, 108, 100));
        using var handle = new SolidBrush(Enabled ? Color.FromArgb(118, 225, 196) : Color.FromArgb(105, 138, 135));
        e.Graphics.FillRectangle(range, left, top, right - left, height);
        if (playhead is { } time)
        {
            int x = Position(time);
            e.Graphics.DrawLine(Pens.White, x, top - 1, x, top + height);
        }
        e.Graphics.FillRectangle(handle, left - HandleWidth, top - 3, HandleWidth, height + 6);
        e.Graphics.FillRectangle(handle, right, top - 3, HandleWidth, height + 6);
        using var tick = new Pen(Color.FromArgb(31, 70, 67));
        e.Graphics.DrawLine(tick, left - HandleWidth / 2, top + 2, left - HandleWidth / 2, top + height - 2);
        e.Graphics.DrawLine(tick, right + HandleWidth / 2, top + 2, right + HandleWidth / 2, top + height - 2);

        var labels = new Rectangle(0, top + height + LogicalToDeviceUnits(4), ClientSize.Width, Font.Height + 2);
        TextRenderer.DrawText(e.Graphics, "0 秒", Font, labels, ForeColor, TextFormatFlags.Left | TextFormatFlags.NoPadding);
        TextRenderer.DrawText(e.Graphics, $"{duration:0.##} 秒", Font, labels, ForeColor, TextFormatFlags.Right | TextFormatFlags.NoPadding);
        string hint = "両端をドラッグ、クリックでその時点を表示";
        if (playhead is { } position) hint += $"　·　表示 {position:0.00} 秒";
        TextRenderer.DrawText(e.Graphics, hint, Font, labels, ForeColor,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPadding);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left || duration <= 0 || !OverTrack(e.Y)) return;
        draggingStart = HandleAt(e.X);
        changed = false;
        if (draggingStart is { } first)
        {
            grabOffset = e.X - Position(first ? start : end);
            Capture = true;
        }
        else FrameRequested?.Invoke(TimeAt(e.X));
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        Cursor = draggingStart.HasValue || (OverTrack(e.Y) && HandleAt(e.X).HasValue) ? Cursors.SizeWE
            : OverTrack(e.Y) && duration > 0 ? Cursors.Hand : Cursors.Default;
        if (draggingStart is not { } first) return;
        const decimal minimum = 0.01m;
        decimal time = TimeAt(e.X - grabOffset);
        decimal nextStart = first ? Math.Min(time, Math.Max(0, end - minimum)) : start;
        decimal nextEnd = first ? end : Math.Max(time, Math.Min(duration, start + minimum));
        if (start == nextStart && end == nextEnd) return;
        changed = true;
        RangeChanged?.Invoke(nextStart, nextEnd);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        bool commit = e.Button == MouseButtons.Left && draggingStart.HasValue && changed;
        draggingStart = null;
        Capture = false;
        base.OnMouseUp(e);
        if (commit) RangeCommitted?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (!Capture) draggingStart = null;
    }

    private int Position(decimal time) => Inset + (int)Math.Round(TrackWidth * Math.Clamp(time, 0, duration) / duration);
    private decimal TimeAt(int x) => Math.Clamp((x - Inset) / (decimal)TrackWidth, 0, 1) * duration;
    private bool OverTrack(int y) => y >= 0 && y <= LogicalToDeviceUnits(23);

    private bool? HandleAt(int x)
    {
        if (duration <= 0) return null;
        int left = Position(start), right = Position(end);
        if (x >= left - HandleWidth - 3 && x < left + 2 && (left != right || x <= left)) return true;
        if (x >= right - 2 && x <= right + HandleWidth + 3) return false;
        return null;
    }
}
