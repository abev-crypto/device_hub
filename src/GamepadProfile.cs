using System.Text.Json;

namespace G600Studio;

internal enum PadActionType { Keyboard, Mouse, G600Mode, G600Dpi, ErgoLayer, LayerHold, LayerToggle, Disabled, HubKey }

internal sealed record PadAction(PadActionType Type, int Code, int Modifiers = 0)
{
    internal bool SwitchesLayer => Type is PadActionType.LayerHold or PadActionType.LayerToggle;
    internal static readonly string[] MouseNames = ["左クリック", "右クリック", "中クリック", "戻る", "進む"];
    internal string TileCaption => Type switch
    {
        PadActionType.LayerHold => $"L{Code} 保持",
        PadActionType.LayerToggle => $"L{Code} 切替",
        _ => Caption
    };

    internal MapAction? DeviceAction => Type switch
    {
        PadActionType.G600Mode => new(MapOperation.Mode, Code),
        PadActionType.G600Dpi => new(MapOperation.Dpi, Code),
        PadActionType.ErgoLayer => new(MapOperation.Layer, Code),
        _ => null
    };

    public string Caption => Type switch
    {
        PadActionType.Keyboard => string.Join(" + ", KeyboardKeys().Select(k => (Keys)k switch
        {
            Keys.LControlKey => "Ctrl", Keys.LShiftKey => "Shift", Keys.LMenu => "Alt",
            Keys.Back => "Backspace", Keys.Return => "Enter", Keys.Escape => "Esc",
            Keys.Left => "←", Keys.Right => "→", Keys.Up => "↑", Keys.Down => "↓",
            >= Keys.D0 and <= Keys.D9 => (k - (int)Keys.D0).ToString(),
            >= Keys.NumPad0 and <= Keys.NumPad9 => $"テンキー {k - (int)Keys.NumPad0}",
            _ => ((Keys)k).ToString()
        })),
        PadActionType.Mouse => MouseNames[Code - 1],
        PadActionType.HubKey => $"F{Code + 12}",
        PadActionType.LayerHold => $"L{Code}（押している間）",
        PadActionType.LayerToggle => $"L{Code}（押すたび）",
        PadActionType.Disabled => "無効",
        PadActionType.G600Mode => $"G600 モード {Code}",
        PadActionType.G600Dpi => $"G600 DPI {Code}",
        _ => $"Ergo68 L{Code}"
    };

    internal IEnumerable<int> KeyboardKeys()
    {
        if ((Modifiers & 1) != 0) yield return (int)Keys.LControlKey;
        if ((Modifiers & 2) != 0) yield return (int)Keys.LShiftKey;
        if ((Modifiers & 4) != 0) yield return (int)Keys.LMenu;
        yield return Type == PadActionType.HubKey ? (int)Keys.F13 + Code - 1 : Code;
    }

    internal bool Valid() => Type switch
    {
        PadActionType.Keyboard => Code is >= 8 and <= 254 && Modifiers is >= 0 and <= 7,
        PadActionType.Mouse => Code is >= 1 and <= 5 && Modifiers == 0,
        PadActionType.HubKey => Code is >= 1 and <= 12 && Modifiers == 0,
        PadActionType.G600Mode => Code is >= 1 and <= 3 && Modifiers == 0,
        PadActionType.G600Dpi => Code is >= 1 and <= 4 && Modifiers == 0,
        PadActionType.ErgoLayer => Code is >= 1 and <= 31 && Modifiers == 0,
        PadActionType.LayerHold or PadActionType.LayerToggle => Code is > 0 and < GamepadProfile.LayerCount && Modifiers == 0,
        PadActionType.Disabled => Code == 0 && Modifiers == 0,
        _ => false
    };
}

internal sealed record GamepadProfile(bool Enabled, int Threshold, Dictionary<string, PadAction> Bindings,
    Dictionary<int, Dictionary<string, PadAction>>? Layers = null)
{
    internal const int LayerCount = 4;
    internal static GamepadProfile Empty() => new(false, 55, []);

    internal PadAction? Resolve(int layer, string control) =>
        Layers?.GetValueOrDefault(layer)?.GetValueOrDefault(control) ?? Bindings.GetValueOrDefault(control);

    internal bool HasBindings => Bindings.Count > 0 || Layers?.Values.Any(layer => layer.Count > 0) == true;

    internal bool Valid() => Threshold is >= 10 and <= 95 && ValidBindings(Bindings) &&
        (Layers == null || Layers.All(layer => layer.Key is > 0 and < LayerCount && ValidBindings(layer.Value)));

    private static bool ValidBindings(Dictionary<string, PadAction>? bindings) =>
        bindings != null && bindings.Values.All(action => action?.Valid() == true);
}

internal sealed record GamepadSettings(string? Active, Dictionary<string, GamepadProfile> Profiles)
{
    private static string FileName => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "G600Studio", "gamepad-maps.json");
    internal static GamepadSettings Load()
    {
        if (!File.Exists(FileName)) return new(null, []);
        using var stream = File.OpenRead(FileName);
        if (stream.Length > 1024 * 1024) throw new InvalidDataException("ゲームパッド設定のサイズが不正です。");
        var settings = JsonSerializer.Deserialize<GamepadSettings>(stream);
        if (settings?.Profiles == null || settings.Profiles.Values.Any(profile => profile?.Valid() != true))
            throw new InvalidDataException("ゲームパッドの設定を読み込めません。");
        return settings;
    }

    internal void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FileName)!);
        var tmp = FileName + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(tmp, FileName, overwrite: true);
    }
}

internal sealed class PadGate
{
    private readonly HashSet<string> armed = [], down = [];

    // Require release first after opening, applying, or reconnecting.
    public bool Read(string control, double level, double threshold)
    {
        double release = threshold * .78;
        if (level <= release)
        {
            armed.Add(control);
            down.Remove(control);
        }
        else if (level >= threshold && armed.Contains(control))
            down.Add(control);
        return down.Contains(control);
    }

    public void Reset() { armed.Clear(); down.Clear(); }
}
