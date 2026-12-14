using System.Runtime.InteropServices;
using System.Text.Json;

namespace G600Studio;

internal sealed class VialDefinition(JsonElement root, int protocol)
{
    private readonly JsonElement layouts = root.GetProperty("layouts");
    public bool HasOptions => layouts.TryGetProperty("labels", out var labels) && labels.GetArrayLength() != 0;
    public bool HasRgb => Text(root, "lighting") == "vialrgb";
    public const string AutoMouseGroup = "自動マウスレイヤー";

    public KeyboardLayout CreateLayout(uint options)
    {
        var matrix = root.GetProperty("matrix");
        int rows = matrix.GetProperty("rows").GetInt32(), columns = matrix.GetProperty("cols").GetInt32();
        if (rows is < 1 or > 255 || columns is < 1 or > 255)
            throw new InvalidDataException("Vial のマトリクスサイズが範囲外です。");

        int[] selections = ReadOptions(options);
        var caps = new List<(ErgoKey Key, int Group, int Choice, bool Decal)>();
        float x = 0, y = 0, originX = 0, originY = 0, angle = 0, width = 1, height = 1;
        int alignment = 4;
        bool decal = false;
        foreach (var row in layouts.GetProperty("keymap").EnumerateArray())
        {
            if (row.ValueKind == JsonValueKind.Object) continue; // KLE metadata
            foreach (var value in row.EnumerateArray())
            {
                if (value.ValueKind == JsonValueKind.Object)
                {
                    if (value.TryGetProperty("r", out var r)) angle = r.GetSingle();
                    if (value.TryGetProperty("rx", out var rx)) { originX = rx.GetSingle(); x = originX; y = originY; }
                    if (value.TryGetProperty("ry", out var ry)) { originY = ry.GetSingle(); x = originX; y = originY; }
                    if (value.TryGetProperty("a", out var a)) alignment = a.GetInt32();
                    if (value.TryGetProperty("d", out var d)) decal = d.GetBoolean();
                    x += Measure(value, "x", 0);
                    y += Measure(value, "y", 0);
                    width = Measure(value, "w", width);
                    height = Measure(value, "h", height);
                    continue;
                }
                if (alignment is < 0 or > 7 || !float.IsFinite(x) || !float.IsFinite(y) ||
                    !float.IsFinite(angle) || Math.Abs(angle) > 360 || Math.Abs(x) > 512 || Math.Abs(y) > 512 ||
                    width is <= 0 or > 32 || height is <= 0 or > 32)
                    throw new InvalidDataException("Vial のキー配置データが範囲外です。");

                string[] legends = value.GetString()!.Split('\n');
                // Only alignments 0 and 4 have a bottom-right legend.
                string? option = alignment is 0 or 4 && legends.Length > 3 ? legends[3] : null;
                int group = -1, choice = 0;
                if (!string.IsNullOrWhiteSpace(option) &&
                    (!Pair(option, out group, out choice) || group >= selections.Length))
                    throw new InvalidDataException("Vial のレイアウトオプションが不正です。");
                if (!legends.Skip(1).Contains("e"))
                {
                    bool address = Pair(legends[0], out int rowIndex, out int columnIndex);
                    if (address && !decal && (rowIndex >= rows || columnIndex >= columns))
                        throw new InvalidDataException("Vial のキー位置がマトリクスの範囲外です。");
                    if (decal || address)
                        caps.Add((new((byte)rowIndex, (byte)columnIndex, x, y, height, width, angle, originX, originY),
                            group, choice, decal));
                }
                x += width;
                width = height = 1;
                decal = false;
            }
            x = originX;
            y++;
        }

        var keys = caps.Where(cap => cap.Group == -1 && !cap.Decal).Select(cap => cap.Key).ToList();
        foreach (var group in caps.Where(cap => cap.Group >= 0).GroupBy(cap => cap.Group))
        {
            var active = group.Where(cap => cap.Choice == selections[group.Key]).ToArray();
            if (active.Length == 0) continue;
            var reference = group.Where(cap => cap.Choice == 0).ToArray();
            float dx = reference.Length == 0 ? 0 : reference.Min(cap => cap.Key.X) - active.Min(cap => cap.Key.X);
            float dy = reference.Length == 0 ? 0 : reference.Min(cap => cap.Key.Y) - active.Min(cap => cap.Key.Y);
            keys.AddRange(active.Where(cap => !cap.Decal).Select(cap => cap.Key with
            {
                X = cap.Key.X + dx, Y = cap.Key.Y + dy, OriginX = cap.Key.OriginX + dx, OriginY = cap.Key.OriginY + dy
            }));
        }
        if (keys.Count == 0 || keys.Select(key => (key.Row, key.Column)).Distinct().Count() != keys.Count)
            throw new InvalidDataException("Vial の配列にキーがないか、同じ位置が複数あります。");
        return new(rows, columns, keys.ToArray(), ReadCustomKeys());
    }

    private int[] ReadOptions(uint options)
    {
        if (!HasOptions) return [];
        var labels = layouts.GetProperty("labels");
        var choices = new int[labels.GetArrayLength()];
        int usedBits = 0;
        for (int i = choices.Length - 1; i >= 0; i--)
        {
            var label = labels[i];
            int count = label.ValueKind == JsonValueKind.Array ? label.GetArrayLength() - 1 : 2;
            if (count is < 1 or > 256) throw new InvalidDataException("Vial のレイアウトオプションが不正です。");
            int bits = 1;
            while ((1 << bits) < count) bits++;
            usedBits += bits;
            choices[i] = (int)(options & ((1u << bits) - 1));
            if (usedBits > 32 || choices[i] >= count)
                throw new InvalidDataException("Vial のレイアウトオプションが範囲外です。");
            options >>= bits;
        }
        return choices;
    }

    private KeyChoice[] ReadCustomKeys()
    {
        if (!root.TryGetProperty("customKeycodes", out var custom) || custom.ValueKind == JsonValueKind.Null)
            return [];
        int start = protocol >= 6 ? 0x7e00 : 0x5f80;
        return custom.EnumerateArray().Take(128)
            .Select((entry, i) => CustomKey(start + i, $"USER{i:00}", entry))
            .ToArray();
    }

    private static KeyChoice CustomKey(int code, string symbol, JsonElement entry)
    {
        string? name = Text(entry, "name"), title = Text(entry, "title");
        string label = Text(entry, "shortName") ?? name ?? symbol;
        string? autoLabel = title?.ToUpperInvariant() switch
        {
            "AUTO-MODE TOGGLE" => "自動切替のオン / オフ",
            "AUTO POINTER LAYER INCREASE 50MS" => "戻るまでの時間 +50 ms",
            "AUTO POINTER LAYER DECREASE 50MS" => "戻るまでの時間 −50 ms",
            "AUTO POINTER LAYER INCREASE 100MS" => "戻るまでの時間 +100 ms",
            "AUTO_THRESHOLD" => "反応しきい値",
            "TRACKBALL INFO" => "トラックボール情報",
            "SAVE AUTO POINTER LAYER" => "自動切替設定を本体に記録",
            _ => null
        };
        string? legend = label switch
        {
            "Snp+" => "Sniping\nDPI +", "Snp-" => "Sniping\nDPI −", "Snp" => "Hold\nSniping", "SnpT" => "Toggle\nSniping",
            "Drg" => "Hold\nScroll", "DrgT" => "Toggle\nScroll", "Drg+" => "Scroll\nDPI +", "Drg-" => "Scroll\nDPI −",
            "ATG" => "Auto\nLayer", "A50" => "Auto\n+50 ms", "A50-" => "Auto\n−50 ms", "A100" => "Auto\n+100 ms",
            "ATV" => "Auto\nThreshold", "TInfo" => "Ball\nInfo", "T_SAVE" => "Save\nAuto",
            _ => null
        };
        return new(code, label, string.Join(" ", symbol, name, title),
            autoLabel is null ? "キーボード固有" : AutoMouseGroup, autoLabel ?? title ?? name, legend);
    }

    private static float Measure(JsonElement value, string name, float fallback) =>
        value.TryGetProperty(name, out var property) ? property.GetSingle() : fallback;
    private static string? Text(JsonElement value, string name) =>
        value.TryGetProperty(name, out var property) ? property.GetString() : null;
    private static bool Pair(string value, out int first, out int second)
    {
        first = second = 0;
        var parts = value.Split(',');
        if (parts.Length != 2 || !byte.TryParse(parts[0], out var row) || !byte.TryParse(parts[1], out var column))
            return false;
        first = row;
        second = column;
        return true;
    }
}

internal static class VialCompression
{
    public static byte[] Decode(byte[] compressed)
    {
        if (!compressed.AsSpan().StartsWith(new byte[] { 0xfd, 0x37, 0x7a, 0x58, 0x5a, 0 }))
            throw new InvalidDataException("Vial の配列データが XZ 形式ではありません。");
        IntPtr archive;
        try { archive = archive_read_new(); }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            throw new IOException("Vial の配列を開くには XZ 展開に対応する Windows 11 が必要です。", ex);
        }
        if (archive == IntPtr.Zero) throw new IOException("Vial の配列を展開できませんでした。");
        var input = GCHandle.Alloc(compressed, GCHandleType.Pinned);
        try
        {
            Check(archive_read_support_filter_xz(archive));
            Check(archive_read_support_format_raw(archive));
            Check(archive_read_open_memory(archive, input.AddrOfPinnedObject(), (nuint)compressed.Length));
            Check(archive_read_next_header(archive, out _));
            using var result = new MemoryStream();
            var chunk = new byte[4096];
            while (true)
            {
                nint length = archive_read_data(archive, chunk, (nuint)chunk.Length);
                if (length < 0 || result.Length + length > 1024 * 1024)
                    throw new InvalidDataException("展開した Vial の配列データが不正です。");
                if (length == 0) return result.ToArray();
                result.Write(chunk, 0, (int)length);
            }
        }
        finally
        {
            archive_read_free(archive);
            input.Free();
        }
    }

    private static void Check(int status)
    {
        if (status != 0) throw new InvalidDataException("Vial の配列を展開できませんでした。");
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("archiveint.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr archive_read_new();
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("archiveint.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int archive_read_support_filter_xz(IntPtr archive);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("archiveint.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int archive_read_support_format_raw(IntPtr archive);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("archiveint.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int archive_read_open_memory(IntPtr archive, IntPtr input, nuint length);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("archiveint.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int archive_read_next_header(IntPtr archive, out IntPtr entry);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("archiveint.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern nint archive_read_data(IntPtr archive, [Out] byte[] output, nuint length);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("archiveint.dll", CallingConvention = CallingConvention.Cdecl)]
    private static extern int archive_read_free(IntPtr archive);
}
