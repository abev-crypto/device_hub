using System.Drawing.Drawing2D;
using System.Globalization;

namespace G600Studio;

internal readonly record struct LedColor(double Hue, double Saturation, double Brightness)
{
    internal Color Rgb => VialLightingPreview.Rgb(Hue, Saturation, Brightness);
    internal Color TextColor
    {
        get
        {
            var rgb = Rgb;
            static double Linear(double channel)
            {
                double c = channel / 255;
                return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
            }
            double luminance = 0.2126 * Linear(rgb.R) + 0.7152 * Linear(rgb.G) + 0.0722 * Linear(rgb.B);
            return luminance > 0.179 ? Color.Black : Color.White;
        }
    }
    internal string Hex => $"#{Rgb.R:X2}{Rgb.G:X2}{Rgb.B:X2}";

    internal static LedColor FromRgb(Color color, double previousHue)
    {
        int low = Math.Min(color.R, Math.Min(color.G, color.B));
        int high = Math.Max(color.R, Math.Max(color.G, color.B));
        return new(high == low ? previousHue : color.GetHue() / 360.0,
            high == 0 ? 0 : (high - low) / (double)high, high / 255.0);
    }

    internal static bool TryParseHex(string value, double previousHue, out LedColor color)
    {
        var text = value.AsSpan().Trim();
        if (text.StartsWith("#")) text = text[1..];
        if (text.Length == 6 && int.TryParse(text, NumberStyles.AllowHexSpecifier, null, out int rgb))
        {
            color = FromRgb(Color.FromArgb(255, Color.FromArgb(rgb)), previousHue);
            return true;
        }
        color = default;
        return false;
    }
}

internal sealed class LedColorField : UserControl
{
    private readonly Button swatch = Widgets.ButtonFor("色を選択", 96);
    private readonly TextBox hex = Widgets.TextInput(84, "HEX 色コード");
    private LedColor current;
    internal event Action<LedColor>? Applied;
    internal event Action<LedColor?>? Preview;
    internal LedColor Value => current;

    internal LedColorField(string label, int width = 184)
    {
        AccessibleName = label;
        AutoScaleMode = AutoScaleMode.Inherit;
        Size = new Size(width, 35);
        Margin = new Padding(0, 0, 7, 6);
        swatch.AccessibleName = label + "の色を選択";
        swatch.Dock = DockStyle.Fill;
        swatch.Margin = Padding.Empty;
        swatch.FlatAppearance.BorderSize = 0;
        hex.AccessibleName = label + "の HEX 色コード";
        hex.MaxLength = 7;
        hex.TextAlign = HorizontalAlignment.Center;
        hex.BorderStyle = BorderStyle.None;
        hex.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        var code = new TableLayoutPanel
        {
            Dock = DockStyle.Right, Width = hex.Width, ColumnCount = 1, RowCount = 1, BackColor = hex.BackColor
        };
        code.Controls.Add(hex);
        Controls.AddRange([swatch, code]);
        swatch.Click += (_, _) => Choose();
        hex.DoubleClick += (_, _) => hex.SelectAll();
        hex.KeyDown += (_, e) =>
        {
            if (e.KeyCode is not (Keys.Enter or Keys.Escape)) return;
            e.SuppressKeyPress = true;
            if (e.KeyCode == Keys.Enter)
            {
                if (!LedColor.TryParseHex(hex.Text, current.Hue, out var value))
                {
                    hex.ForeColor = Widgets.Alert;
                    hex.SelectAll();
                    return;
                }
                Apply(value);
            }
            ResetHex();
            swatch.Focus();
        };
        hex.LostFocus += (_, _) => ResetHex();
    }

    internal void SetRgb(Color color) => SetValue(LedColor.FromRgb(color, current.Hue));

    internal void SetValue(LedColor value)
    {
        current = value;
        var rgb = value.Rgb;
        swatch.BackColor = rgb;
        swatch.ForeColor = value.TextColor;
        ResetHex();
    }

    private void ResetHex()
    {
        hex.Text = current.Hex;
        hex.ForeColor = Widgets.Ink;
    }

    private void Choose()
    {
        using var picker = new LedColorPicker(current) { Font = Font };
        picker.ColorChanged += value => Preview?.Invoke(value);
        DialogResult result;
        try { result = picker.ShowDialog(this); }
        finally { Preview?.Invoke(null); }
        if (result == DialogResult.OK) Apply(picker.SelectedColor);
    }

    private void Apply(LedColor value)
    {
        SetValue(value);
        Applied?.Invoke(value);
    }
}

internal sealed class LedColorPicker : Form
{
    private readonly ColorWheel wheel = new() { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 16, 0) };
    private readonly Label swatch = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter };
    private readonly NumericUpDown[] rgb = [Input(255), Input(255), Input(255)];
    private readonly NumericUpDown[] hsv = [Input(359), Input(100), Input(100)];
    private readonly TrackBar brightness = new()
    {
        Anchor = AnchorStyles.Left | AnchorStyles.Right, AutoSize = false, Height = 26,
        Minimum = 0, Maximum = 100, TickStyle = TickStyle.None
    };
    private bool syncing;
    internal LedColor SelectedColor { get; private set; }
    internal event Action<LedColor>? ColorChanged;

    internal LedColorPicker(LedColor initial)
    {
        Text = "LED の色";
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(475, 275);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = MaximizeBox = ShowInTaskbar = false;
        BackColor = Widgets.Surface;
        ForeColor = Widgets.Ink;

        var outer = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, Padding = new Padding(14) };
        outer.ColumnStyles.Add(new(SizeType.Percent, 49));
        outer.ColumnStyles.Add(new(SizeType.Percent, 51));
        outer.RowStyles.Add(new(SizeType.Percent, 100));
        outer.RowStyles.Add(new(SizeType.AutoSize));
        outer.Controls.Add(wheel, 0, 0);
        Controls.Add(outer);

        var inputs = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 5, Margin = Padding.Empty };
        inputs.ColumnStyles.Add(new(SizeType.AutoSize));
        for (int i = 0; i < 3; i++) inputs.ColumnStyles.Add(new(SizeType.Percent, 100f / 3));
        foreach (int height in new[] { 42, 25, 33, 33, 42 }) inputs.RowStyles.Add(new(SizeType.Absolute, height));
        inputs.Controls.Add(swatch, 0, 0);
        inputs.SetColumnSpan(swatch, 4);
        inputs.Controls.Add(Label("RGB"), 0, 2);
        inputs.Controls.Add(Label("HSV"), 0, 3);
        inputs.Controls.Add(Label("明るさ"), 0, 4);
        brightness.AccessibleName = "LED の明るさ (%)";
        inputs.Controls.Add(brightness, 1, 4);
        inputs.SetColumnSpan(brightness, 3);
        for (int i = 0; i < 3; i++)
        {
            rgb[i].AccessibleName = $"RGB {"RGB"[i]}";
            hsv[i].AccessibleName = $"HSV {"HSV"[i]}";
            inputs.Controls.Add(rgb[i], i + 1, 2);
            inputs.Controls.Add(hsv[i], i + 1, 3);
            rgb[i].ValueChanged += (_, _) => ReadRgb();
            hsv[i].ValueChanged += (_, _) => ReadHsv();
        }
        inputs.Controls.Add(Label("HSV は H° / S% / V%"), 0, 1);
        inputs.SetColumnSpan(inputs.GetControlFromPosition(0, 1)!, 4);
        outer.Controls.Add(inputs, 1, 0);

        var apply = Widgets.ButtonFor("適用", 94, true);
        apply.DialogResult = DialogResult.OK;
        var cancel = Widgets.ButtonFor("キャンセル", 112);
        cancel.DialogResult = DialogResult.Cancel;
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, WrapContents = false };
        actions.Controls.AddRange([cancel, apply]);
        outer.Controls.Add(actions, 0, 1);
        outer.SetColumnSpan(actions, 2);
        AcceptButton = apply;
        CancelButton = cancel;

        wheel.Changed += (hue, saturation) => ShowColor(SelectedColor with { Hue = hue, Saturation = saturation });
        brightness.ValueChanged += (_, _) =>
        {
            if (!syncing) ShowColor(SelectedColor with { Brightness = brightness.Value / 100.0 });
        };
        ShowColor(initial);
    }

    private static Label Label(string text) => new() { Text = text, Anchor = AnchorStyles.Left, AutoSize = true };
    private static NumericUpDown Input(int maximum)
    {
        var input = Widgets.Number(58, 0, maximum);
        input.Dock = DockStyle.Top;
        return input;
    }

    private void ReadRgb()
    {
        if (!syncing)
            ShowColor(LedColor.FromRgb(Color.FromArgb((int)rgb[0].Value, (int)rgb[1].Value, (int)rgb[2].Value), SelectedColor.Hue), rgb);
    }

    private void ReadHsv()
    {
        if (!syncing)
            ShowColor(new((double)hsv[0].Value / 360, (double)hsv[1].Value / 100, (double)hsv[2].Value / 100), hsv);
    }

    private void ShowColor(LedColor value, NumericUpDown[]? source = null)
    {
        syncing = true;
        SelectedColor = value;
        var color = value.Rgb;
        if (source != rgb) (rgb[0].Value, rgb[1].Value, rgb[2].Value) = (color.R, color.G, color.B);
        if (source != hsv) (hsv[0].Value, hsv[1].Value, hsv[2].Value) = (Math.Min(359, (int)Math.Round(value.Hue * 360)),
            (int)Math.Round(value.Saturation * 100), (int)Math.Round(value.Brightness * 100));
        brightness.Value = (int)Math.Round(value.Brightness * 100);
        swatch.Text = value.Hex;
        swatch.BackColor = color;
        swatch.ForeColor = value.TextColor;
        wheel.SetColor(value);
        syncing = false;
        ColorChanged?.Invoke(value);
    }

    private sealed class ColorWheel : Control
    {
        private Bitmap? image;
        private LedColor color;
        internal event Action<double, double>? Changed;

        internal ColorWheel() => DoubleBuffered = true;

        internal void SetColor(LedColor value)
        {
            color = value;
            Invalidate();
        }

        private int Diameter => Math.Max(1, Math.Min(Width, Height) - 12);
        private PointF Center => new(Width / 2f, Height / 2f);

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            int diameter = Diameter;
            double radius = diameter / 2.0;
            if (image?.Width != diameter)
            {
                image?.Dispose();
                image = new Bitmap(diameter, diameter);
                for (int y = 0; y < diameter; y++)
                for (int x = 0; x < diameter; x++)
                {
                    double dx = x + 0.5 - radius, dy = y + 0.5 - radius;
                    double saturation = Math.Sqrt(dx * dx + dy * dy) / radius;
                    if (saturation <= 1)
                        image.SetPixel(x, y, VialLightingPreview.Rgb(Math.Atan2(dy, dx) / Math.Tau, saturation, 1));
                }
            }
            var center = Center;
            e.Graphics.DrawImageUnscaled(image, (int)(center.X - radius), (int)(center.Y - radius));
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            float cursorX = center.X + (float)(Math.Cos(color.Hue * Math.Tau) * radius * color.Saturation);
            float cursorY = center.Y + (float)(Math.Sin(color.Hue * Math.Tau) * radius * color.Saturation);
            using var outline = new Pen(Color.Black, 3);
            e.Graphics.DrawEllipse(outline, cursorX - 5, cursorY - 5, 10, 10);
            e.Graphics.DrawEllipse(Pens.White, cursorX - 5, cursorY - 5, 10, 10);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left) Pick(e.Location);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (Capture && e.Button == MouseButtons.Left) Pick(e.Location);
        }

        private void Pick(Point point)
        {
            double dx = point.X - Center.X, dy = point.Y - Center.Y;
            double angle = Math.Atan2(dy, dx) / Math.Tau;
            Changed?.Invoke(angle - Math.Floor(angle), Math.Min(1, Math.Sqrt(dx * dx + dy * dy) * 2 / Diameter));
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) image?.Dispose();
            base.Dispose(disposing);
        }
    }
}
