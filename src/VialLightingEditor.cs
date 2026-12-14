namespace G600Studio;

internal sealed class VialLightingEditor : UserControl
{
    public sealed record Change(int Layer, VialRgbSettings Before, VialRgbSettings After)
    {
        public string Target => Layer < 0 ? "共通設定" : $"Layer {Layer}";
    }

    private sealed record EffectChoice(ushort Id, string Name)
    {
        public override string ToString() => Name;
    }

    private static readonly string[] EffectNames =
    [
        "消灯", "外部制御", "単色", "英数字と修飾キー", "グラデーション・上下", "グラデーション・左右",
        "明滅", "彩度の帯", "明るさの帯", "彩度の風車", "明るさの風車", "彩度の渦", "明るさの渦",
        "レインボー・全体", "レインボー・左右", "レインボー・上下", "レインボー・山形",
        "レインボー・中心", "レインボー・両端", "レインボー・風車", "レインボー・渦",
        "デュアルビーコン", "レインボー・ビーコン", "レインボー・ピンホイール", "雨粒", "カラフルな雨粒",
        "色相の明滅", "色相の振り子", "色相の波", "タイピングヒートマップ", "デジタルレイン",
        "キー反応・シンプル", "キー反応", "キー反応・ワイド", "キー反応・マルチワイド",
        "キー反応・十字", "キー反応・マルチ十字", "キー反応・放射", "キー反応・マルチ放射",
        "波紋", "マルチ波紋", "単色の波紋", "単色のマルチ波紋", "ピクセルレイン", "ピクセルフラクタル"
    ];

    private readonly ComboBox effects = Widgets.Selector(160, "LED 点灯パターン");
    private readonly Label layer = new() { AutoSize = true, Anchor = AnchorStyles.Left };
    private readonly CheckBox preview = new() { Text = "LED プレビュー", AutoSize = true, Checked = true, Anchor = AnchorStyles.Left };
    private readonly TrackBar brightness = Level(), speed = Level();
    private readonly Label brightnessValue = new() { AutoSize = true }, speedValue = new() { AutoSize = true };
    private readonly LedColorField color = new("LED");
    private readonly Button undo;
    private readonly TableLayoutPanel settings;
    private VialRgbSettings[] savedLayers = [], drafts = [];
    private int currentSlot;
    private byte hue, saturation;
    private bool loading;
    public VialRgbState? Loaded { get; private set; }
    private VialRgbSettings? Saved => currentSlot == 0 ? Loaded?.Settings : savedLayers[currentSlot - 1];
    private VialRgbSettings? Draft => currentSlot == 0 ? sharedDraft : drafts[currentSlot - 1];
    private VialRgbSettings? Effective => Draft == VialRgbSettings.Inherit ? sharedDraft : Draft;
    private VialRgbSettings? Edited => effects.SelectedItem is EffectChoice effect
        ? effect.Id == ushort.MaxValue ? VialRgbSettings.Inherit : new(effect.Id, (byte)speed.Value, hue, saturation, (byte)brightness.Value)
        : null;
    public bool IsDirty => sharedDraft != Loaded?.Settings || !drafts.SequenceEqual(savedLayers);
    public bool CanSave => PendingChanges().All(change => change.After == VialRgbSettings.Inherit ||
        (change.After.Effect != 1 && Loaded!.Effects.Contains(change.After.Effect)));
    public VialRgbSettings? Preview => preview.Checked ? pickerPreview ?? Effective : null;
    private VialRgbSettings? sharedDraft;
    private VialRgbSettings? pickerPreview;
    public event EventHandler? Changed;

    public IEnumerable<Change> PendingChanges()
    {
        if (Loaded is { } loaded && sharedDraft is { } shared && shared != loaded.Settings)
            yield return new(-1, loaded.Settings, shared);
        for (int i = 0; i < drafts.Length; i++)
            if (drafts[i] != savedLayers[i])
                yield return new(i, savedLayers[i], drafts[i]);
    }

    public VialLightingEditor(Func<string, Button> button, Color surface, Color ink)
    {
        Dock = DockStyle.Bottom;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        BackColor = surface;
        ForeColor = ink;
        effects.Dock = DockStyle.Fill;
        effects.Margin = new Padding(3);
        undo = button("LED を戻す");
        settings = new TableLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 4, RowCount = 3, Padding = new Padding(8, 4, 8, 4)
        };
        settings.ColumnStyles.Add(new(SizeType.AutoSize));
        settings.ColumnStyles.Add(new(SizeType.Percent, 46));
        settings.ColumnStyles.Add(new(SizeType.AutoSize));
        settings.ColumnStyles.Add(new(SizeType.Percent, 54));
        foreach (int height in new[] { 30, 35, 35 }) settings.RowStyles.Add(new(SizeType.Absolute, height));
        Controls.Add(settings);
        settings.Controls.Add(layer, 0, 0);
        settings.SetColumnSpan(layer, 2);
        AddLabel("点灯", 2, 0);
        settings.Controls.Add(effects, 3, 0);
        AddLabel("色", 0, 1);
        color.Anchor = AnchorStyles.Left;
        color.Margin = new Padding(3, 1, 3, 1);
        settings.Controls.Add(color, 1, 1);
        AddLevel("明るさ", brightness, brightnessValue, 1);
        AddLevel("速さ", speed, speedValue, 2);
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = false, WrapContents = false, Margin = Padding.Empty };
        undo.Margin = new Padding(3, 0, 3, 0);
        undo.Padding = new Padding(4, 1, 4, 1);
        actions.Controls.AddRange([preview, undo]);
        settings.Controls.Add(actions, 0, 2);
        settings.SetColumnSpan(actions, 2);

        effects.SelectedIndexChanged += (_, _) => UpdateDraft();
        brightness.ValueChanged += (_, _) => UpdateLevels();
        speed.ValueChanged += (_, _) => UpdateLevels();
        color.Applied += ApplyColor;
        color.Preview += value =>
        {
            pickerPreview = value is { } next && Effective is { } existing ? ApplyColorTo(existing, next) : null;
            Changed?.Invoke(this, EventArgs.Empty);
        };
        preview.CheckedChanged += (_, _) => Changed?.Invoke(this, EventArgs.Empty);
        undo.Click += (_, _) =>
        {
            SetDraft(Saved!);
            ShowSettings(Draft);
        };
        LoadState(null);
    }

    private static TrackBar Level() => new() { AutoSize = false, Height = 26, Anchor = AnchorStyles.Left | AnchorStyles.Right, Maximum = 255, TickStyle = TickStyle.None,
        LargeChange = 16, SmallChange = 1 };

    private void AddLabel(string text, int column, int row)
    {
        var label = new Label { Text = text, AutoSize = true, Anchor = AnchorStyles.Right, Margin = new Padding(3, 0, 2, 0) };
        settings.Controls.Add(label, column, row);
    }

    private void AddLevel(string label, TrackBar slider, Label value, int row)
    {
        AddLabel(label, 2, row);
        slider.AccessibleName = "LED " + label;
        value.Anchor = AnchorStyles.Left;
        value.MinimumSize = new Size(34, 0);
        value.Margin = new Padding(1, 0, 0, 0);
        slider.Margin = new Padding(0, 2, 1, 0);
        var level = new TableLayoutPanel { ColumnCount = 2, RowCount = 1, Dock = DockStyle.Fill, Margin = Padding.Empty };
        level.ColumnStyles.Add(new(SizeType.Percent, 100));
        level.ColumnStyles.Add(new(SizeType.AutoSize));
        level.RowStyles.Add(new(SizeType.Percent, 100));
        level.Controls.Add(slider, 0, 0);
        level.Controls.Add(value, 1, 0);
        settings.Controls.Add(level, 3, row);
    }

    public void LoadState(VialRgbState? state, VialRgbSettings[]? profiles = null, int mapLayer = 0)
    {
        loading = true;
        Loaded = state;
        sharedDraft = state?.Settings;
        savedLayers = profiles?.ToArray() ?? [];
        drafts = savedLayers.ToArray();
        currentSlot = GetSlot(mapLayer);
        settings.Enabled = state != null;
        Visible = state != null;
        ShowSettings(Draft);
    }

    public void FollowMapLayer(int mapLayer)
    {
        int slot = GetSlot(mapLayer);
        if (slot == currentSlot) return;
        currentSlot = slot;
        // The enclosing keyboard refreshes its keys after switching layers.
        ShowSettings(Draft, notify: false);
    }

    private int GetSlot(int mapLayer) => mapLayer < drafts.Length ? mapLayer + 1 : 0;

    public void MarkSaved(Change change)
    {
        if (change.Layer < 0) Loaded = Loaded! with { Settings = change.After };
        else savedLayers[change.Layer] = change.After;
        RefreshValues();
    }

    private void ShowSettings(VialRgbSettings? value, bool notify = true)
    {
        loading = true;
        layer.Text = currentSlot == 0 ? "共通 LED" : $"L{currentSlot - 1} の LED";
        if (Loaded is { } state && value != null)
        {
            IEnumerable<ushort> choices = state.Effects.Where(id => id != 1).Append(value.Effect).Distinct().Order();
            if (currentSlot > 0)
                choices = choices.Where(id => id != ushort.MaxValue).Prepend(ushort.MaxValue);
            var ids = choices.ToArray();
            if (!effects.Items.Cast<EffectChoice>().Select(option => option.Id).SequenceEqual(ids))
            {
                effects.BeginUpdate();
                try
                {
                    effects.Items.Clear();
                    foreach (ushort id in ids)
                    {
                        string name = id == ushort.MaxValue ? "共通設定を使う" : id < EffectNames.Length ? EffectNames[id] : $"パターン {id}";
                        effects.Items.Add(new EffectChoice(id, name));
                    }
                }
                finally { effects.EndUpdate(); }
            }
            effects.SelectedIndex = Array.IndexOf(ids, value.Effect);
            var visible = value == VialRgbSettings.Inherit ? sharedDraft ?? state.Settings : value;
            brightness.Maximum = state.MaxBrightness;
            brightness.Value = Math.Min(visible.Brightness, state.MaxBrightness);
            speed.Value = visible.Speed;
            hue = visible.Hue;
            saturation = visible.Saturation;
        }
        else effects.Items.Clear();
        loading = false;
        RefreshValues(notify);
    }

    private void SetDraft(VialRgbSettings value)
    {
        if (currentSlot == 0) sharedDraft = value;
        else drafts[currentSlot - 1] = value;
    }

    private void UpdateDraft()
    {
        if (loading || Edited is not { } value) return;
        bool wasExternal = Draft?.Effect == 1;
        SetDraft(value);
        if (wasExternal || value == VialRgbSettings.Inherit) ShowSettings(value);
        else RefreshValues();
    }

    private void RefreshValues(bool notify = true)
    {
        bool adjustable = Effective is { Effect: > 1 and < ushort.MaxValue };
        color.Enabled = adjustable || Loaded?.Effects.Contains((ushort)2) == true;
        brightness.Enabled = speed.Enabled = adjustable;
        undo.Enabled = Draft != Saved;
        brightnessValue.Text = Loaded == null ? "" : $"{Math.Round(brightness.Value * 100.0 / brightness.Maximum)}%";
        speedValue.Text = Loaded == null ? "" : $"{Math.Round(speed.Value * 100.0 / speed.Maximum)}%";
        color.SetValue(CurrentColor);
        if (notify) Changed?.Invoke(this, EventArgs.Empty);
    }

    private void UpdateLevels()
    {
        if (loading) return;
        if (Draft == VialRgbSettings.Inherit && sharedDraft is { } shared)
        {
            SetDraft(shared with { Brightness = (byte)brightness.Value, Speed = (byte)speed.Value });
            ShowSettings(Draft);
        }
        else UpdateDraft();
    }

    private LedColor CurrentColor => new(hue / 256.0, saturation / 255.0, brightness.Value / (double)brightness.Maximum);

    private void ApplyColor(LedColor value)
    {
        if (Effective is not { } settings) return;
        SetDraft(ApplyColorTo(settings, value));
        ShowSettings(Draft);
    }

    private VialRgbSettings ApplyColorTo(VialRgbSettings settings, LedColor value) => settings with
    {
        Effect = settings.Effect is 0 or 1 ? (ushort)2 : settings.Effect,
        Hue = (byte)((int)Math.Round(value.Hue * 256) & 255),
        Saturation = (byte)Math.Round(value.Saturation * 255),
        Brightness = (byte)Math.Round(value.Brightness * brightness.Maximum)
    };
}
