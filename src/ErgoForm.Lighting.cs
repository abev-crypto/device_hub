using System.Diagnostics;

namespace G600Studio;

internal sealed partial class ErgoPage
{
    private readonly System.Windows.Forms.Timer? ledTimer;
    private readonly Stopwatch ledClock = new();
    private PointF[] ledPositions = [];
    private int ledPressedKey = -1;
    private double ledPressTime;

    private void RebuildLedPositions()
    {
        if (lighting == null) return;
        var centers = original.Layout.Keys.Select(KeyCorners)
            .Select(corners => new PointF(corners.Average(p => p.X), corners.Average(p => p.Y))).ToArray();
        ledPressedKey = -1;
        ledPositions = centers;
        if (centers.Length == 0) return;
        float left = centers.Min(p => p.X), top = centers.Min(p => p.Y);
        float width = Math.Max(1, centers.Max(p => p.X) - left), height = Math.Max(1, centers.Max(p => p.Y) - top);
        for (int index = 0; index < centers.Length; index++)
            centers[index] = new((centers[index].X - left) / width, (centers[index].Y - top) / height);
    }

    private void PreviewKeyPress(int index)
    {
        if (lighting?.Preview is not { } settings || !VialLightingPreview.IsReactive(settings.Effect)) return;
        ledPressedKey = index;
        ledPressTime = ledClock.Elapsed.TotalSeconds;
    }

    private void RefreshKeyColors()
    {
        if (Disposing || IsDisposed) return;
        var settings = lighting?.Preview;
        bool preview = settings is { Effect: > 1, Brightness: > 0 } && ledPositions.Length == caps.Length;
        double seconds = ledClock.Elapsed.TotalSeconds;
        double sincePress = seconds - ledPressTime;
        PointF? pressed = ledPressedKey >= 0 ? ledPositions[ledPressedKey] : null;
        for (int index = 0; index < caps.Length; index++)
        {
            var key = caps[index];
            bool selected = selectedKeys.Contains(index);
            bool changed = KeyChangedInView(index);
            bool drop = IsDropHighlighted(index);
            Color background = selected ? Accent : KeyColor;
            Color foreground = selected ? Canvas : changed ? Changed : routes.ContainsKey(KeyCodeInView(index)) ? Accent : Ink;
            Color border = changed ? Changed : KeyColor;
            if (preview)
            {
                ushort code = edited[Layer][index];
                var color = VialLightingPreview.Sample(settings!, lighting!.Loaded!.MaxBrightness, ledPositions[index],
                    code is >= 0xe0 and <= 0xe7, index, seconds, pressed, sincePress);
                int LitChannel(int neutral, int light) => neutral + (255 - neutral) * light * 9 / 2550;
                background = Color.FromArgb(LitChannel(KeyColor.R, color.R), LitChannel(KeyColor.G, color.G), LitChannel(KeyColor.B, color.B));
                foreground = 299 * background.R + 587 * background.G + 114 * background.B >= 142000 ? Canvas : Ink;
                if (selected) border = Accent;
            }
            if (drop) border = DropOutline;
            int thickness = drop ? 3 : changed || (preview && selected) ? 2 : 1;
            if (key.BackColor != background) key.BackColor = background;
            if (key.ForeColor != foreground) key.ForeColor = foreground;
            if (key.FlatAppearance.BorderColor != border) key.FlatAppearance.BorderColor = border;
            if (key.FlatAppearance.BorderSize != thickness) key.FlatAppearance.BorderSize = thickness;
        }

        if (ledTimer != null)
            ledTimer.Enabled = Visible && preview && caps.Length != 0 && (VialLightingPreview.IsAnimated(settings!.Effect) ||
                (VialLightingPreview.IsReactive(settings.Effect) && pressed.HasValue && sincePress < 1.3));
    }
}
