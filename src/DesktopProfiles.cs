using System.Text.Json;

namespace G600Studio;

internal sealed record MacroStep(PadAction? Input, int Milliseconds)
{
    public override string ToString() => Input == null ? $"{Milliseconds} ms 待機" : $"{Input.Caption}　({Milliseconds} ms)";
}

internal sealed record DesktopMacro(string Name, string Trigger, MacroStep[] Steps)
{
    public override string ToString() => $"{Trigger}　{Name}";
}

internal sealed record DesktopProfile(string Name, string Application, int MouseMode, int ErgoLayer,
    int? ErgoColor, int BallLayer, int? PadLayer, int GestureKey, int Distance, DesktopMacro[] Macros)
{
    internal static DesktopProfile Default => new("デフォルト", "", 0, 0, null, 0, null, 0, 40, []);
    public override string ToString() => Name;

    internal IEnumerable<int> Hotkeys()
    {
        if (GestureKey > 0) yield return GestureKey;
        foreach (var macro in Macros)
            if (macro.Trigger.StartsWith('F')) yield return int.Parse(macro.Trigger[1..]);
    }

    internal static readonly string[] Directions = ["↑", "↓", "←", "→"];
    internal static readonly string[] Triggers = [
        .. Enumerable.Range(13, 12).Select(i => $"F{i}"),
        "タップ", .. Directions,
        .. Directions.SelectMany(a => Directions.Where(b => b != a).Select(b => a + b))
    ];

    internal void Validate()
    {
        if (string.IsNullOrWhiteSpace(Name) || Name.Length > 64 || Application == null ||
            (Application.Length > 0 && (!Path.IsPathFullyQualified(Application) ||
                !Application.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))))
            throw new InvalidDataException("名前とアプリの exe ファイルを確認してください。");
        if (MouseMode is < 0 or > 3 || ErgoLayer is < 0 or > 31 || ErgoColor is < 0 or > 0xffffff ||
            BallLayer is < 0 or > 9 || PadLayer is < -1 or > 3 || GestureKey is not (0 or >= 13 and <= 24) ||
            Distance is < 4 or > 400 || Macros == null)
            throw new InvalidDataException("プロファイルの設定値が範囲外です。");
        var used = new HashSet<string> { $"F{GestureKey}" };
        foreach (var macro in Macros)
        {
            if (macro == null || string.IsNullOrWhiteSpace(macro.Name) || macro.Name.Length > 64 ||
                !Triggers.Contains(macro.Trigger) || macro.Steps is not { Length: > 0 and <= 128 })
                throw new InvalidDataException("マクロ名・操作・手順（1～128 件）を確認してください。");
            if (!used.Add(macro.Trigger))
                throw new InvalidDataException($"{macro.Trigger} の割り当てが重複しています。");
            foreach (var step in macro.Steps)
            {
                if (step == null || step.Milliseconds is < 1 or > 60000 ||
                    step.Input is { } input && (!input.Valid() ||
                        input.Type is not (PadActionType.Keyboard or PadActionType.Mouse) ||
                        input.Type == PadActionType.Keyboard && input.Code is >= (int)Keys.F13 and <= (int)Keys.F24))
                    throw new InvalidDataException("マクロには通常キー、マウスボタン、待機を指定してください。F13～F24 は起動用です。");
            }
        }
    }
}

internal sealed record DesktopProfiles(bool Enabled, bool Notify, DesktopProfile[] Items)
{
    public static DesktopProfiles Empty => new(false, true, [DesktopProfile.Default]);
    private static string FileName => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "G600Studio", "desktop-profiles.json");
    internal DesktopProfile? Resolve(string path, int? pinned)
    {
        if (!Enabled) return null;
        if (pinned is int index && index >= 0 && index < Items.Length) return Items[index];
        return Items.FirstOrDefault(p => string.Equals(p.Application, path, StringComparison.OrdinalIgnoreCase)) ?? Items[0];
    }

    internal void Validate()
    {
        if (Items is not { Length: > 0 } || Items.Any(p => p == null) || Items[0].Application != "")
            throw new InvalidDataException("デフォルトのプロファイルが必要です。");
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var profile in Items)
        {
            profile.Validate();
            if (!paths.Add(profile.Application))
                throw new InvalidDataException("同じアプリが既に登録されています。");
        }
    }

    internal static DesktopProfiles Load()
    {
        if (!File.Exists(FileName)) return Empty;
        var settings = JsonSerializer.Deserialize<DesktopProfiles>(File.ReadAllBytes(FileName))
            ?? throw new InvalidDataException("プロファイルの設定が空です。");
        settings.Validate();
        return settings;
    }

    internal void Save()
    {
        Validate();
        Directory.CreateDirectory(Path.GetDirectoryName(FileName)!);
        var temp = FileName + ".tmp";
        File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(this, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temp, FileName, true);
    }
}

internal sealed class GestureStroke(int distance)
{
    private double x, y;
    public string Direction { get; private set; } = "";
    public string Trigger => Direction == "" ? "タップ" : Direction;
    public List<PointF> Points { get; } = [PointF.Empty];

    public void Add(int dx, int dy)
    {
        if (dx == 0 && dy == 0) return;
        var last = Points[^1];
        if (Points.Count >= 1024) Points.RemoveRange(1, 256);
        Points.Add(new(last.X + dx, last.Y + dy));
        x += dx;
        y += dy;
        if (x * x + y * y < distance * distance) return;
        string next = Math.Abs(x) >= Math.Abs(y) ? x > 0 ? "→" : "←" : y > 0 ? "↓" : "↑";
        if (Direction.Length < 3 && !Direction.EndsWith(next, StringComparison.Ordinal)) Direction += next;
        // Keep the residual along a straight stroke small enough to detect a turn.
        x = y = 0;
    }
}
