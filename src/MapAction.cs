namespace G600Studio;

internal enum MapOperation { Layer, Mode, Dpi }
internal sealed record MapAction(MapOperation Operation, int Number, int? Rgb = null)
{
    public string Caption => Operation switch {
        MapOperation.Layer => $"Ergo68 L{Number}",
        MapOperation.Mode => $"G600 モード{Number}",
        _ => $"G600 DPI枠{Number}"
    };

    public void Validate(bool mouse)
    {
        int max = Operation switch { MapOperation.Layer => 31, MapOperation.Mode => 3, MapOperation.Dpi => 4, _ => 0 };
        if (mouse != (Operation == MapOperation.Layer) || Number < 1 || Number > max ||
            Rgb is < 0 or > 0xffffff || (!mouse && Rgb.HasValue))
            throw new InvalidDataException("マップの機器操作が範囲外です。");
    }
}

internal static class MapSignals
{
    public const int F13 = 0x68, F24 = 0x73, Private = 0x7e00, PrivateCount = 7;
    public static bool IsFunction(int code) => code is >= F13 and <= F24;
    public static bool IsPrivate(int code) => code >= Private && code < Private + PrivateCount;
    public static bool IsSignal(int code) => IsFunction(code) || IsPrivate(code);

    // Mod-Tap / Layer-Tap / modified keystrokes can also emit their low-byte key.
    public static int Emitted(int code) => IsPrivate(code) ? code : code & 0xff;

    public static int Allocate(Dictionary<int, MapAction> actions, MapAction target, IEnumerable<int> candidates,
        IEnumerable<int> occupied, IEnumerable<int> liveSignals)
    {
        var allowed = candidates.ToArray();
        foreach (int code in allowed)
            if (actions.GetValueOrDefault(code) == target) return code;
        var used = occupied.Select(Emitted).Concat(liveSignals).ToHashSet();
        foreach (int code in allowed)
        {
            if (used.Contains(code)) continue;
            actions[code] = target;
            return code;
        }
        throw new InvalidOperationException("この操作用の空き信号がありません。不要な割り当てを解除して保存してください。");
    }

    public static Dictionary<int, MapAction> Used(IReadOnlyDictionary<int, MapAction> actions, IEnumerable<int> codes)
        => codes.Distinct().Where(actions.ContainsKey).ToDictionary(k => k, k => actions[k]);

    public static bool Different(IReadOnlyDictionary<int, MapAction> a, IReadOnlyDictionary<int, MapAction> b, IEnumerable<int> codes)
        => codes.Any(code => a.GetValueOrDefault(code) != b.GetValueOrDefault(code));
}
