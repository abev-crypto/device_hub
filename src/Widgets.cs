namespace G600Studio;

internal static class Widgets
{
    internal static readonly Color Canvas = Color.FromArgb(20, 24, 31);
    internal static readonly Color Surface = Color.FromArgb(30, 36, 46);
    internal static readonly Color ControlColor = Color.FromArgb(42, 51, 65);
    internal static readonly Color Ink = Color.FromArgb(241, 246, 252);
    internal static readonly Color Muted = Color.FromArgb(177, 192, 208);
    internal static readonly Color Accent = Color.FromArgb(107, 225, 197);
    internal static readonly Color AccentBackground = Color.FromArgb(31, 71, 71);
    internal static readonly Color Alert = Color.FromArgb(255, 181, 161);

    internal static TextBox TextInput(int width, string label, int maxLength = 32767, string hint = "") => new()
    {
        Width = width, AccessibleName = label, MaxLength = maxLength, PlaceholderText = hint, BackColor = ControlColor,
        ForeColor = Ink, BorderStyle = BorderStyle.FixedSingle
    };

    internal static NumericUpDown Number(int width, decimal min, decimal max, decimal? value = null,
        string label = "", decimal increment = 1, int decimals = 0) => new()
    {
        Width = width, AccessibleName = label, Minimum = min, Maximum = max, Value = value ?? min,
        Increment = increment, DecimalPlaces = decimals,
        BackColor = ControlColor, ForeColor = Ink, BorderStyle = BorderStyle.FixedSingle
    };

    internal static ComboBox Selector(int width, string label = "")
    {
        var box = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList, BackColor = ControlColor, ForeColor = Ink,
            DrawMode = DrawMode.OwnerDrawFixed, FlatStyle = FlatStyle.Flat, Width = width,
            AccessibleName = label, MaxDropDownItems = 14,
            Margin = new Padding(0, 0, 0, 6)
        };
        box.DrawItem += (_, item) =>
        {
            var selected = (item.State & DrawItemState.Selected) != 0;
            using var fill = new SolidBrush(selected ? AccentBackground : ControlColor);
            item.Graphics.FillRectangle(fill, item.Bounds);
            if (item.Index >= 0)
            {
                var bounds = new Rectangle(item.Bounds.X + 5, item.Bounds.Y, item.Bounds.Width - 8, item.Bounds.Height);
                TextRenderer.DrawText(item.Graphics, box.GetItemText(box.Items[item.Index]), box.Font, bounds,
                    !box.Enabled ? Muted : selected ? Accent : Ink,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
            }
            item.DrawFocusRectangle();
        };
        return box;
    }

    internal static FlowLayoutPanel Card() => OpaqueSurface(Stack(new Padding(16)), Surface);

    internal static T OpaqueSurface<T>(T panel, Color color) where T : Panel
    {
        panel.BackColor = color;
        panel.HandleCreated += (_, _) => panel.BeginInvoke(() =>
        {
            // Let the panel create its child controls before redirecting their paint output.
            if (panel.IsHandleCreated)
                WindowBackdrop.MakeOpaque(panel.Handle);
        });
        return panel;
    }

    internal static FlowLayoutPanel Stack(Padding padding = default) => new()
    {
        FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true,
        AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = Padding.Empty, Padding = padding
    };

    internal static FlowLayoutPanel Row() => new()
    {
        FlowDirection = FlowDirection.LeftToRight, WrapContents = false, AutoSize = true,
        AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = Padding.Empty
    };

    internal static void Space(FlowLayoutPanel panel, int height) =>
        panel.Controls.Add(new Panel { Width = 1, Height = height, Margin = Padding.Empty, TabStop = false });

    internal static Label LabelFor(string text, float size, Color color, bool bold = false) => new()
    {
        Text = text, ForeColor = color, AutoSize = true, Margin = new Padding(0, 0, 0, 5),
        Font = new Font("Yu Gothic UI", size, bold ? FontStyle.Bold : FontStyle.Regular)
    };

    internal static void Highlight(Button button, bool selected)
    {
        var background = selected ? AccentBackground : ControlColor;
        var border = selected ? Accent : ControlColor;
        if (button.BackColor != background)
            button.BackColor = background;
        if (button.ForeColor != (selected ? Accent : Ink))
            button.ForeColor = selected ? Accent : Ink;
        if (button.FlatAppearance.BorderColor != border)
            button.FlatAppearance.BorderColor = border;
    }

    internal static Button ButtonFor(string text, int width, bool primary = false)
    {
        var button = new HubButton
        {
            Text = text, UseMnemonic = false, Size = new Size(width, 35), FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand,
            BackColor = primary ? Accent : ControlColor, ForeColor = primary ? Canvas : Ink,
            Margin = new Padding(0, 0, 7, 6), UseVisualStyleBackColor = false
        };
        button.FlatAppearance.BorderColor = primary ? Accent : ControlColor;
        return button;
    }

    private sealed class HubButton : Button
    {
        protected override void OnPaint(PaintEventArgs e)
        {
            if (Enabled) { base.OnPaint(e); return; }
            // Windows' disabled system text has too little contrast on the dark surface.
            e.Graphics.Clear(ControlColor);
            var bounds = Rectangle.Inflate(ClientRectangle, -Padding.Left, 0);
            var align = TextAlign == ContentAlignment.MiddleLeft ? TextFormatFlags.Left : TextFormatFlags.HorizontalCenter;
            TextRenderer.DrawText(e.Graphics, Text, Font, bounds, Muted,
                align | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        }
    }
}
