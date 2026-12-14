using System.Text.Json;

namespace G600Studio;

internal sealed record BridgeSettings(bool MouseEnabled = false, int MouseKey = 23, int Layer = 2,
    bool ShowColor = true, int Rgb = 0x408BFF, bool KeyboardEnabled = false, int KeyboardKey = 24,
    bool UseDpi = false, int Slot = 2, Dictionary<int, MapAction>? MouseMap = null, Dictionary<int, MapAction>? KeyboardMap = null)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Enabled => MouseEnabled || KeyboardEnabled || MouseMap?.Count > 0 || KeyboardMap?.Count > 0;
    public Dictionary<int, MapAction> Routes(bool mouse)
    {
        var map = new Dictionary<int, MapAction>((mouse ? MouseMap : KeyboardMap) ?? []);
        if (mouse && MouseEnabled)
            map.TryAdd(MapSignals.F13 + MouseKey - 13, new(MapOperation.Layer, Layer, ShowColor ? Rgb : null));
        if (!mouse && KeyboardEnabled)
            map.TryAdd(KeyboardKey == 0 ? MapSignals.Private : MapSignals.F13 + KeyboardKey - 13,
                new(UseDpi ? MapOperation.Dpi : MapOperation.Mode, Slot));
        return map;
    }

    public BridgeSettings WithRoutes(bool mouse, Dictionary<int, MapAction> routes) => mouse
        ? this with { MouseEnabled = false, MouseMap = routes }
        : this with { KeyboardEnabled = false, KeyboardMap = routes };
    private static string FileName => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "G600Studio", "device-link.json");

    public void Validate()
    {
        if (MouseKey is < 13 or > 24 || (KeyboardKey != 0 && KeyboardKey is < 13 or > 24) ||
            Layer is < 1 or > 31 || Rgb is < 0 or > 0xFFFFFF || Slot < 1 || Slot > (UseDpi ? 4 : 3))
            throw new InvalidDataException("機器連携の設定値が範囲外です。");
        foreach (bool mouse in new[] { true, false })
        foreach (var (code, target) in Routes(mouse))
        {
            if (target == null || !(MapSignals.IsFunction(code) || (!mouse && MapSignals.IsPrivate(code))))
                throw new InvalidDataException("機器操作の信号が不正です。");
            target.Validate(mouse);
        }
    }

    public static BridgeSettings Load()
    {
        if (!File.Exists(FileName)) return new();
        var value = JsonSerializer.Deserialize<BridgeSettings>(File.ReadAllText(FileName))
            ?? throw new InvalidDataException("機器連携の設定ファイルが空です。");
        value.Validate();
        return value;
    }

    public void Save()
    {
        Validate();
        Directory.CreateDirectory(Path.GetDirectoryName(FileName)!);
        var temp = FileName + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temp, FileName, overwrite: true);
    }
}
