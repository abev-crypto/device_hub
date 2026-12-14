namespace G600Studio;

internal static class VialLightingPreview
{
    internal static bool IsReactive(ushort effect) => effect is 29 or (>= 31 and <= 42);
    internal static bool IsAnimated(ushort effect) => effect is >= 6 and <= 44 && !IsReactive(effect);

    internal static Color Sample(VialRgbSettings settings, byte maximum, PointF key, bool modifier, int index,
        double seconds, PointF? pressed, double sincePress)
    {
        if (settings.Effect is 0 or 1 || settings.Brightness == 0 || maximum == 0) return Color.Black;

        double hue = settings.Hue / 256.0, saturation = settings.Saturation / 255.0;
        double level = Math.Clamp(settings.Brightness / (double)maximum, 0, 1);
        double speed = settings.Speed / 255.0;
        double phase = seconds * (0.12 + speed * 0.9);
        double x = key.X - 0.5, y = key.Y - 0.5;
        double angle = Math.Atan2(y, x) / Math.Tau;
        double radius = Math.Sqrt(x * x + y * y);

        // Use the physical key positions to approximate the firmware effects on-screen.
        switch (settings.Effect)
        {
            case 3: if (modifier) hue += speed; break;
            case 4: hue += y * speed; break;
            case 5: hue += x * speed; break;
            case 6: level *= 0.12 + 0.88 * Wave(phase); break;
            case 7: saturation *= Wave(x - phase); break;
            case 8: level *= Wave(x - phase); break;
            case 9: saturation *= Wave(angle * 3 - phase); break;
            case 10: level *= Wave(angle * 3 - phase); break;
            case 11: saturation *= Wave(angle + radius - phase); break;
            case 12: level *= Wave(angle + radius - phase); break;
            case 13: hue -= phase; break;
            case 14: hue += x - phase; break;
            case 15: hue += y - phase; break;
            case 16: hue += x + Math.Abs(y) - phase; break;
            case 17: hue += radius - phase; break;
            case 18: hue += Math.Sqrt(Math.Pow(Math.Abs(x) - 0.26, 2) + y * y) - phase; break;
            case 19: hue += angle - phase; break;
            case 20: hue += angle + radius - phase; break;
            case 21: hue += x * Math.Cos(phase * Math.Tau) + y * Math.Sin(phase * Math.Tau); break;
            case 22: hue += angle * 2 - phase; break;
            case 23: hue += Math.Atan2(y, x - Math.Sign(x) * 0.26) / Math.Tau - phase; break;
            case 24:
            case 25:
            case 43:
                hue += Noise(index + (int)(phase * 5)) * (settings.Effect == 24 ? 0.18 : 1);
                level *= 0.08 + 0.92 * Math.Pow(Wave(Noise(index) - phase), 5);
                break;
            case 26: hue += 0.16 * Wave(phase); break;
            case 27: hue += 0.16 * Wave(x + Math.Sin(phase * Math.Tau) * 0.5); break;
            case 28: hue += 0.16 * Wave(x - phase); break;
            case 30:
                hue = 0.33;
                level *= Math.Pow(Wave(y - phase + Noise((int)Math.Round(key.X * 16))), 4);
                break;
            case 44: level *= Wave(Math.Abs(x) * 3 - phase); break;
        }

        if (IsReactive(settings.Effect))
        {
            double fade = Math.Clamp(1 - sincePress * (0.8 + speed), 0, 1);
            double strength = 0;
            if (pressed is { } hit && fade > 0)
            {
                double dx = Math.Abs(key.X - hit.X), dy = Math.Abs(key.Y - hit.Y);
                double distance = Math.Sqrt(dx * dx + dy * dy);
                strength = settings.Effect switch
                {
                    29 or 31 or 32 => key == hit ? fade : 0,
                    33 or 34 => fade * Math.Max(0, 1 - distance * 5),
                    35 or 36 => fade * Math.Max(0, 1 - Math.Min(dx, dy) * 20 - distance),
                    37 or 38 => fade * Math.Max(0, 1 - Math.Min(dx, dy) * 20 - Math.Abs(distance - sincePress * 0.3) * 7),
                    _ => fade * Math.Max(0, 1 - Math.Abs(distance - sincePress * 0.4) * 9)
                };
                if (settings.Effect is 29 or 32 or 39 or 40) hue += 0.25 * (1 - strength);
            }
            level *= settings.Effect == 32 ? 0.7 + strength * 0.3 : strength;
        }

        return Rgb(hue, saturation, level);
    }

    internal static Color Rgb(double hue, double saturation, double level)
    {
        double angle = (hue - Math.Floor(hue)) * 6;
        double middle = saturation * (1 - Math.Abs(angle % 2 - 1));
        var (r, g, b) = (int)angle switch
        {
            0 => (saturation, middle, 0.0), 1 => (middle, saturation, 0.0), 2 => (0.0, saturation, middle),
            3 => (0.0, middle, saturation), 4 => (middle, 0.0, saturation), _ => (saturation, 0.0, middle)
        };
        int Channel(double value) => (int)Math.Round((value + 1 - saturation) * level * 255);
        return Color.FromArgb(Channel(r), Channel(g), Channel(b));
    }

    private static double Wave(double position) => 0.5 + 0.5 * Math.Sin(position * Math.Tau);
    private static double Noise(int index) => ((uint)index * 2654435761u % 997) / 997.0;
}
