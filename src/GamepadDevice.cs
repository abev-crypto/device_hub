using System.Runtime.InteropServices;

namespace G600Studio;

internal sealed record PadControl(string Id, string Label, string? TileLabel = null)
{
    public string ShortLabel => TileLabel ?? Label;
}
internal sealed record PadSample(ulong Buttons, int Hat, double[] Axes);

internal sealed class GamepadDevice(int slot, bool xinput, string name, int buttonCount, int axisMask, bool hasHat, uint[] limits, string identity = "")
{
    private static readonly string[] XboxNames = ["十字キー ↑", "十字キー ↓", "十字キー ←", "十字キー →",
        "Menu ボタン", "View ボタン", "左スティック押し込み（LS）", "右スティック押し込み（RS）", "LB", "RB",
        "", "", "A", "B", "X", "Y"];
    private static readonly string[] XboxTiles = ["↑", "↓", "←", "→", "Menu", "View", "押し込み", "押し込み", "LB", "RB",
        "", "", "A", "B", "X", "Y"];
    private static readonly string[] HatNames = ["↑", "→", "↓", "←"];
    private static readonly string[] GenericAxes = ["X", "Y", "Z", "R", "U", "V"];
    private static readonly string[] XboxAxes = ["左スティック ←", "左スティック →", "左スティック ↓", "左スティック ↑",
        "右スティック ←", "右スティック →", "右スティック ↓", "右スティック ↑", "LT", "RT"];
    public string ProfileId => xinput ? $"xinput:{slot}" : $"joystick:{identity}";
    public string Label => xinput ? $"Xbox 互換パッド {slot + 1}（XInput）" : $"{name}（ジョイスティック {slot + 1}）";
    public bool Standard => xinput;
    public int Slot => slot;

    public static IEnumerable<GamepadDevice> Discover()
    {
        for (int i = 0; i < 4; i++)
            if (XInputGetState(i, out _) == 0)
                yield return new(i, true, "", 16, 0x3f, false, []);
        for (int i = 0; i < Math.Min(joyGetNumDevs(), 16); i++)
        {
            if (!ReadJoy(i, out _)) continue;
            var bytes = new byte[728]; // JOYCAPSW has no pointer fields on either x86 or x64.
            if (joyGetDevCapsW((nuint)i, bytes, (uint)bytes.Length) != 0) continue;
            uint Read(int offset) => BitConverter.ToUInt32(bytes, offset);
            string product = System.Text.Encoding.Unicode.GetString(bytes, 4, 64).TrimEnd('\0');
            string id = Convert.ToHexString(bytes.AsSpan(0, 4)) + $":{i}";
            int axisFlags = 3 | ((int)Read(128) & 15) << 2;
            yield return new(i, false, product, (int)Math.Min(32, Read(92)), axisFlags, (Read(128) & 16) != 0,
                [Read(68), Read(72), Read(76), Read(80), Read(84), Read(88),
                 Read(104), Read(108), Read(112), Read(116), Read(120), Read(124)], id);
        }
    }

    public IEnumerable<PadControl> Controls()
    {
        for (int i = 0; i < buttonCount; i++)
            if (!xinput || XboxNames[i].Length != 0)
                yield return xinput ? new($"b{i}", XboxNames[i], XboxTiles[i]) : new($"b{i}", $"ボタン {i + 1}");
        if (hasHat)
            for (int i = 0; i < 4; i++) yield return new($"h{i}", $"十字 {HatNames[i]}");
        if (xinput)
        {
            for (int i = 0; i < XboxAxes.Length; i++)
                yield return new($"a{i}", XboxAxes[i], i < 8 ? XboxAxes[i][^1..] : null);
            yield break;
        }
        for (int i = 0; i < GenericAxes.Length; i++)
            if ((axisMask & (1 << i)) != 0)
            {
                yield return new($"a{i * 2}", $"{GenericAxes[i]} −");
                yield return new($"a{i * 2 + 1}", $"{GenericAxes[i]} ＋");
            }
    }

    public PadSample? Read()
    {
        if (xinput)
        {
            if (XInputGetState(slot, out var s) != 0) return null;
            return new(s.Buttons, -1, [Math.Max(0,-s.LX/32768d), Math.Max(0,s.LX/32767d),
                Math.Max(0,-s.LY/32768d), Math.Max(0,s.LY/32767d), Math.Max(0,-s.RX/32768d), Math.Max(0,s.RX/32767d),
                Math.Max(0,-s.RY/32768d), Math.Max(0,s.RY/32767d), s.LT/255d, s.RT/255d]);
        }
        if (!ReadJoy(slot, out var j)) return null;
        uint[] raw = [j.X, j.Y, j.Z, j.R, j.U, j.V];
        var axes = new double[12];
        for (int i = 0; i < 6; i++)
        {
            uint low = limits[i * 2], high = limits[i * 2 + 1];
            if ((axisMask & (1 << i)) == 0 || high <= low) continue;
            double value = Math.Clamp(2 * (raw[i] - (double)low) / (high - low) - 1, -1, 1);
            axes[i * 2] = Math.Max(0, -value);
            axes[i * 2 + 1] = Math.Max(0, value);
        }
        return new(j.Buttons, hasHat && j.Pov <= 35999 ? (int)((j.Pov + 2250) / 4500) % 8 : -1, axes);
    }

    public static double Level(PadSample sample, string control)
    {
        int index = int.Parse(control.AsSpan(1), System.Globalization.CultureInfo.InvariantCulture);
        return control[0] switch
        {
            'b' => ((sample.Buttons >> index) & 1) != 0 ? 1 : 0,
            'h' => sample.Hat >= 0 && (sample.Hat - index * 2 + 9) % 8 <= 2 ? 1 : 0,
            _ => index < sample.Axes.Length ? sample.Axes[index] : 0
        };
    }

    private static bool ReadJoy(int slot, out JoyState s)
    {
        s = new JoyState { Size = 52, Flags = 0xff };
        return joyGetPosEx(slot, ref s) == 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XState { public uint Packet; public ushort Buttons; public byte LT, RT; public short LX, LY, RX, RY; }
    [StructLayout(LayoutKind.Sequential)]
    private struct JoyState { public uint Size, Flags, X, Y, Z, R, U, V, Buttons, ButtonNumber, Pov, Reserved1, Reserved2; }
    [DllImport("xinput1_4.dll")] private static extern uint XInputGetState(int index, out XState state);
    [DllImport("winmm.dll")] private static extern uint joyGetNumDevs();
    [DllImport("winmm.dll", ExactSpelling = true)] private static extern uint joyGetDevCapsW(nuint id, [Out] byte[] caps, uint size);
    [DllImport("winmm.dll")] private static extern uint joyGetPosEx(int id, ref JoyState state);
}
