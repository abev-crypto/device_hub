using System.Diagnostics.CodeAnalysis;

namespace G600Studio;

internal sealed record LayerKeyCommand(string Name, int BaseCode, int TargetCount);

internal sealed record KeyChoice(int Code, string Label, string Symbol, string Group, string? Description = null,
    string? Legend = null, LayerKeyCommand? LayerCommand = null)
{
    public string Display => Description is null ? Label : $"{Description} ({Label})";
}
internal sealed record KeyGesture(string Name, int Prefix)
{
    public override string ToString() => Name;
}

internal sealed class ErgoKeycodes
{
    private static readonly string[] ModifierNames = ["Ctrl", "Shift", "Alt", "Win"];
    internal readonly List<KeyChoice> Choices = [];
    internal readonly List<KeyGesture> Gestures = [new("通常", 0)];
    private readonly Dictionary<int, string> names = [];
    private readonly Dictionary<int, string> legends = [];
    private readonly Dictionary<int, string> descriptions = [];
    private readonly Dictionary<int, (KeyChoice Concrete, KeyChoice Grouped)> layerPaletteByCode = [];

    public ErgoKeycodes(int protocol, int layers, int? vialProtocol = null, KeyChoice[]? custom = null)
    {
        KeyChoice Add(int code, string label, string symbol, string group)
        {
            var choice = new KeyChoice(code, label, symbol, group);
            Choices.Add(choice);
            names[code] = label;
            return choice;
        }
        void Sequence(int start, string group, string symbols, string labels)
        {
            var tags = symbols.Split(' ');
            var captions = labels.Split('|');
            for (int i = 0; i < tags.Length; i++)
                Add(start + i, captions[i], "KC_" + tags[i], group);
        }

        const string basic = "基本", edit = "編集・移動", media = "メディア", mouse = "マウス";
        for (int i = 0; i < 26; i++)
        {
            string key = ((char)('A' + i)).ToString();
            Add(4 + i, key, "KC_" + key, basic);
        }
        for (int i = 0; i < 10; i++)
        {
            string key = ((i + 1) % 10).ToString();
            Add(30 + i, key, "KC_" + key, basic);
        }
        Sequence(0x28, basic, "ENT ESC BSPC TAB SPC MINS EQL LBRC RBRC BSLS NUHS SCLN QUOT GRV COMM DOT SLSH CAPS",
            "Enter|Esc|Backspace|Tab|Space|-|=|[|]|\\|ISO #|;|'|`|,|.|/|Caps Lock");
        Sequence(0xe0, basic, "LCTL LSFT LALT LGUI RCTL RSFT RALT RGUI",
            "L Ctrl|L Shift|L Alt|L Win|R Ctrl|R Shift|R Alt|R Win");
        Sequence(0x46, edit, "PSCR SLCK PAUS INS HOME PGUP DEL END PGDN RGHT LEFT DOWN UP",
            "Print Screen|Scroll Lock|Pause|Insert|Home|Page Up|Delete|End|Page Down|→|←|↓|↑");
        Sequence(0x65, edit, "APP", "Menu");
        for (int i = 1; i <= 24; i++)
            Add((i <= 12 ? 0x39 : 0x5b) + i, $"F{i}", $"KC_F{i}", "ファンクション");
        Sequence(0x53, "テンキー", "NLCK PSLS PAST PMNS PPLS PENT P1 P2 P3 P4 P5 P6 P7 P8 P9 P0 PDOT",
            "Num Lock|Num /|Num *|Num −|Num +|Num Enter|Num 1|Num 2|Num 3|Num 4|Num 5|Num 6|Num 7|Num 8|Num 9|Num 0|Num .");
        Add(0x67, "Num =", "KC_PEQL", "テンキー");
        Sequence(0x87, "日本語", "RO KANA JYEN HENK MHEN", "ろ|かな|円記号|変換|無変換");
        Sequence(0x90, "日本語", "LANG1 LANG2", "かな (Mac)|英数 (Mac)");
        Sequence(0xa8, media, "MUTE VOLU VOLD MNXT MPRV MSTP MPLY", "消音|音量＋|音量－|次の曲|前の曲|停止|再生 / 一時停止");
        bool modern = vialProtocol.HasValue ? vialProtocol.Value >= 6 : protocol >= 11;
        if (modern && vialProtocol == null)
            Add(0x7e00, "ハブ専用キー（連携ファーム）", "HUB_KEY QK_KB_0", "機器連携");
        int mouseBase = modern ? 0xcd : 0xf0;
        Sequence(mouseBase, mouse, "MS_UP MS_DOWN MS_LEFT MS_RIGHT MS_BTN1 MS_BTN2 MS_BTN3 MS_BTN4 MS_BTN5",
            "上へ|下へ|左へ|右へ|左クリック|右クリック|中央クリック|ボタン4|ボタン5");
        Sequence(modern ? 0xd9 : 0xf9, mouse, "MS_WH_UP MS_WH_DOWN MS_WH_LEFT MS_WH_RIGHT",
            "ホイール上|ホイール下|ホイール左|ホイール右");

        Add(1, "透過", "KC_TRNS", "レイヤー");
        Add(0, "無効", "KC_NO", "レイヤー");
        var actions = new[] {
            ("MO", "押している間", "Hold", 0x5100, 0x5220), ("TG", "切り替え", "Toggle", 0x5300, 0x5260),
            ("TO", "移動", "Go to", protocol == 9 ? 0x5010 : 0x5000, 0x5200),
            ("OSL", "次の1回", "One Shot", 0x5400, 0x5280), ("DF", "既定レイヤー", "Default", 0x5200, 0x5240),
            ("TT", "タップ切り替え", "Tap Toggle", 0x5800, 0x52c0) };
        foreach (var (action, description, legend, legacy, modernBase) in actions)
        {
            int baseCode = modern ? modernBase : legacy;
            int targetCount = !modern && protocol == 9 && action == "TO" ? Math.Min(16, layers) : layers;
            var grouped = new KeyChoice(baseCode, action, $"{action}(layer) {description}", "レイヤー", description,
                LayerCommand: new(action, baseCode, targetCount));
            for (int layer = 0; layer < targetCount; layer++)
            {
                string label = $"{action}({layer})";
                int code = baseCode + layer;
                var concrete = Add(code, label, $"{label} {description}", "レイヤー");
                layerPaletteByCode.Add(code, (concrete, grouped));
                legends[code] = $"{legend}\nL{layer}";
                descriptions[code] = $"L{layer} {description} ({label})";
            }
        }

        foreach (var key in custom ?? [])
        {
            Choices.Add(key);
            names[key.Code] = key.Label;
            legends[key.Code] = key.Legend ?? key.Label;
            descriptions[key.Code] = key.Display;
        }

        for (int mask = 1; mask < 16; mask++)
        {
            var parts = ModifierNames.Where((_, i) => (mask & (1 << i)) != 0);
            Gestures.Add(new(string.Join("+", parts), mask << 8));
        }
        for (int i = 0; i < ModifierNames.Length; i++)
            Gestures.Add(new("長押し " + ModifierNames[i], (modern ? 0x2000 : 0x6000) | (1 << (8 + i))));
        for (int i = 0; i < Math.Min(16, layers); i++)
            Gestures.Add(new($"長押し L{i}", 0x4000 | (i << 8)));
    }

    public IEnumerable<KeyChoice> PaletteChoices()
    {
        foreach (var choice in Choices)
        {
            if (!layerPaletteByCode.TryGetValue(choice.Code, out var pair) || !ReferenceEquals(choice, pair.Concrete))
                yield return choice;
            else if (choice.Code == pair.Grouped.Code)
                yield return pair.Grouped;
        }
    }

    public bool TryGetLayerCommand(int keycode, [MaybeNullWhen(false)] out KeyChoice command, out int targetLayer)
    {
        if (layerPaletteByCode.TryGetValue(keycode, out var pair))
        {
            command = pair.Grouped;
            targetLayer = keycode - command.Code;
            return true;
        }
        command = null;
        targetLayer = -1;
        return false;
    }

    public string Name(int code)
    {
        if (names.TryGetValue(code, out var name)) return name;
        if (HeldModifiers(code) is { } modifiers) return modifiers;
        var gesture = Gestures.Find(g => g.Prefix != 0 && g.Prefix == (code & 0xff00));
        if (gesture != null && names.TryGetValue(code & 0xff, out name))
            return gesture.Name.StartsWith("長押し") ? $"{name} / {gesture.Name}" : $"{gesture.Name}+{name}";
        return $"0x{code:X4}";
    }

    public string Detail(int code) => descriptions.TryGetValue(code, out var text) ? text : Name(code);

    public string Legend(int code)
    {
        if (legends.TryGetValue(code, out var legend)) return legend;
        if (HeldModifiers(code) is { } modifiers) return modifiers.Replace("+", "+\n");
        var gesture = Gestures.Find(g => g.Prefix != 0 && g.Prefix == (code & 0xff00));
        if (!names.ContainsKey(code) && gesture != null && names.TryGetValue(code & 0xff, out var tap))
            return gesture.Name.StartsWith("長押し ", StringComparison.Ordinal)
                ? $"{tap}\nHold {gesture.Name[4..]}" : $"{gesture.Name}\n+ {tap}";
        return Name(code) switch
        {
            "Print Screen" => "Print\nScreen", "Backspace" => "Back\nspace",
            "Caps Lock" => "Caps\nLock", "Scroll Lock" => "Scroll\nLock", "Num Lock" => "Num\nLock",
            "Page Up" => "Page\nUp", "Page Down" => "Page\nDown", "再生 / 一時停止" => "再生 /\n一時停止",
            "左クリック" => "左\nクリック", "右クリック" => "右\nクリック", "中央クリック" => "中央\nクリック",
            var name => name
        };
    }

    private static string? HeldModifiers(int code)
    {
        if (code is < 0x0100 or > 0x1f00 || (code & 0xff) != 0 || (code & 0x0f00) == 0) return null;
        string side = (code & 0x1000) != 0 ? "R " : "";
        return string.Join("+", ModifierNames.Where((_, i) => (code & (0x0100 << i)) != 0).Select(name => side + name));
    }
}
