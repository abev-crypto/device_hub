using System.Drawing.Drawing2D;

namespace G600Studio;

internal sealed class OledCropView : Control
{
    [Flags]
    private enum Edit { None = 0, Draw = 1, Move = 2, Left = 4, Right = 8, Top = 16, Bottom = 32 }

    private static readonly RectangleF Whole = new(0, 0, 1, 1);
    private Bitmap? frame;
    private PointF origin;
    private Edit edit;
    private RectangleF selection;
    internal RectangleF Crop { get; private set; } = Whole;
    internal event EventHandler? CropChanged;

    internal OledCropView()
    {
        Dock = DockStyle.Fill;
        BackColor = Color.FromArgb(13, 18, 24);
        DoubleBuffered = true;
        AccessibleName = "ドラッグで表示範囲を指定";
    }

    internal void ShowFrame(Bitmap? image)
    {
        // The background renderer reads the source bitmap while this control repaints.
        var copy = image == null ? null : (Bitmap)image.Clone();
        frame?.Dispose();
        frame = copy;
        Cursor = frame == null ? Cursors.Default : Cursors.Cross;
        Invalidate();
    }

    internal void ResetCrop() => SetCrop(Whole);

    internal void CenterCrop()
    {
        if (frame == null) return;
        const float aspect = (float)TrackballOledStatus.Width / TrackballOledStatus.Height;
        float width = Math.Min(1, aspect * frame.Height / frame.Width);
        float height = Math.Min(1, frame.Width / (aspect * frame.Height));
        SetCrop(new((1 - width) / 2, (1 - height) / 2, width, height));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (frame == null) return;
        var bounds = ImageBounds();
        e.Graphics.InterpolationMode = InterpolationMode.HighQualityBilinear;
        e.Graphics.DrawImage(frame, bounds);
        var crop = edit != Edit.None ? selection : Crop;
        if (crop.Width <= 0 || crop.Height <= 0) return;
        var box = CropBounds(bounds, crop);
        using var shade = new SolidBrush(Color.FromArgb(170, 8, 12, 16));
        using var outside = new Region(bounds);
        outside.Exclude(box);
        e.Graphics.FillRegion(shade, outside);
        using var outline = new Pen(Color.FromArgb(118, 225, 196), 2);
        e.Graphics.DrawRectangle(outline, box);
        float size = LogicalToDeviceUnits(7), half = size / 2;
        using var handles = new SolidBrush(outline.Color);
        foreach (float x in new[] { box.Left, box.Right })
        foreach (float y in new[] { box.Top, box.Bottom })
            e.Graphics.FillRectangle(handles, x - half, y - half, size, size);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        var bounds = ImageBounds();
        if (e.Button != MouseButtons.Left || bounds.IsEmpty) return;
        edit = HitTest(e.Location, bounds);
        if (edit == Edit.None) return;
        origin = Fraction(e.Location, bounds);
        selection = edit == Edit.Draw ? RectangleF.Empty : Crop;
        Capture = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var bounds = ImageBounds();
        Cursor = EditCursor(edit == Edit.None ? HitTest(e.Location, bounds) : edit);
        if (edit == Edit.None || bounds.IsEmpty) return;
        var end = Fraction(e.Location, bounds);
        float dx = end.X - origin.X, dy = end.Y - origin.Y;
        if (edit == Edit.Draw)
            selection = RectangleF.FromLTRB(Math.Min(origin.X, end.X), Math.Min(origin.Y, end.Y),
                Math.Max(origin.X, end.X), Math.Max(origin.Y, end.Y));
        else if (edit == Edit.Move)
            selection = new(Math.Clamp(Crop.X + dx, 0, Math.Max(0, 1 - Crop.Width)),
                Math.Clamp(Crop.Y + dy, 0, Math.Max(0, 1 - Crop.Height)), Crop.Width, Crop.Height);
        else selection = ResizeCrop(dx, dy, bounds);
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (edit == Edit.None || e.Button != MouseButtons.Left) return;
        OnMouseMove(e);
        edit = Edit.None;
        Capture = false;
        var bounds = ImageBounds();
        if (selection.Width * bounds.Width >= 4 && selection.Height * bounds.Height >= 4)
            SetCrop(selection);
        Invalidate();
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (Capture) return;
        edit = Edit.None;
        Invalidate();
    }

    private Edit HitTest(Point location, RectangleF bounds)
    {
        if (bounds.IsEmpty) return Edit.None;
        var box = CropBounds(bounds, Crop);
        float pad = LogicalToDeviceUnits(5);
        Edit horizontal = Math.Abs(location.X - box.Left) <= pad ? Edit.Left
            : Math.Abs(location.X - box.Right) <= pad ? Edit.Right : Edit.None;
        Edit vertical = Math.Abs(location.Y - box.Top) <= pad ? Edit.Top
            : Math.Abs(location.Y - box.Bottom) <= pad ? Edit.Bottom : Edit.None;
        if (RectangleF.Inflate(box, pad, pad).Contains(location) && (horizontal | vertical) != Edit.None)
            return horizontal | vertical;
        if (Crop != Whole && box.Contains(location)) return Edit.Move;
        return bounds.Contains(location) ? Edit.Draw : Edit.None;
    }

    private static Cursor EditCursor(Edit action) => action switch
    {
        Edit.Left or Edit.Right => Cursors.SizeWE,
        Edit.Top or Edit.Bottom => Cursors.SizeNS,
        (Edit.Left | Edit.Top) or (Edit.Right | Edit.Bottom) => Cursors.SizeNWSE,
        (Edit.Right | Edit.Top) or (Edit.Left | Edit.Bottom) => Cursors.SizeNESW,
        Edit.Move => Cursors.SizeAll,
        Edit.Draw => Cursors.Cross,
        _ => Cursors.Default
    };

    private RectangleF ResizeCrop(float dx, float dy, RectangleF bounds)
    {
        float minimumWidth = Math.Min(Crop.Width, 8 / bounds.Width);
        float minimumHeight = Math.Min(Crop.Height, 8 / bounds.Height);
        return RectangleF.FromLTRB(
            edit.HasFlag(Edit.Left) ? Math.Clamp(Crop.Left + dx, 0, Crop.Right - minimumWidth) : Crop.Left,
            edit.HasFlag(Edit.Top) ? Math.Clamp(Crop.Top + dy, 0, Crop.Bottom - minimumHeight) : Crop.Top,
            edit.HasFlag(Edit.Right) ? Math.Clamp(Crop.Right + dx, Crop.Left + minimumWidth, 1) : Crop.Right,
            edit.HasFlag(Edit.Bottom) ? Math.Clamp(Crop.Bottom + dy, Crop.Top + minimumHeight, 1) : Crop.Bottom);
    }

    private void SetCrop(RectangleF value)
    {
        if (Crop == value) return;
        Crop = value;
        Invalidate();
        CropChanged?.Invoke(this, EventArgs.Empty);
    }

    private RectangleF ImageBounds()
    {
        if (frame == null || Width <= 4 || Height <= 4) return RectangleF.Empty;
        float scale = Math.Min((Width - 4f) / frame.Width, (Height - 4f) / frame.Height);
        float width = frame.Width * scale, height = frame.Height * scale;
        return new((Width - width) / 2, (Height - height) / 2, width, height);
    }

    private static RectangleF CropBounds(RectangleF bounds, RectangleF crop) => new(
        bounds.X + crop.X * bounds.Width, bounds.Y + crop.Y * bounds.Height,
        crop.Width * bounds.Width, crop.Height * bounds.Height);

    private static PointF Fraction(Point point, RectangleF bounds) => new(
        Math.Clamp((point.X - bounds.X) / bounds.Width, 0, 1), Math.Clamp((point.Y - bounds.Y) / bounds.Height, 0, 1));

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            frame?.Dispose();
            frame = null;
        }
        base.Dispose(disposing);
    }
}
