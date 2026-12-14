using static G600Studio.Widgets;
namespace G600Studio;

internal sealed class GamepadPage : UserControl
{
    private static readonly Color TileColor = ControlColor;
    private const string LearnText = "パッドを押して選択";
    private const string RecordText = "キー入力を登録";
    private static readonly ActionOption[] Actions =
    [
        new(PadActionType.Keyboard, "キー・ショートカット"),
        new(PadActionType.Mouse, "マウスボタン"),
        new(PadActionType.HubKey, "マクロ・ジェスチャー起動キー"),
        new(PadActionType.LayerHold, "パッドのレイヤー（押している間）"),
        new(PadActionType.LayerToggle, "パッドのレイヤー（押すたび）"),
        new(PadActionType.G600Mode, "G600 のモード（押している間）"),
        new(PadActionType.G600Dpi, "G600 の DPI（押している間）"),
        new(PadActionType.ErgoLayer, "Ergo68 のレイヤー（押している間）")
    ];
    private readonly GamepadService service;
    private readonly ComboBox devices = Combo(), kind = Combo(), value = Combo();
    private readonly FlowLayoutPanel map = Stack(), inspector = Stack();
    private readonly Label caption = Label("入力を選択"), status = Label(""), actionHint = Label("");
    private readonly CheckBox enabled = new() { Text = "このパッドの割り当てを有効にする", AutoSize = true };
    private readonly NumericUpDown threshold = Number(64, 10, 95, 55, "アナログ入力のしきい値（%）");
    private readonly Button save = Button("このPCに保存", 132), record = Button(RecordText, 232);
    private readonly Button learn = Button(LearnText, 174);
    private readonly Button[] layers = Enumerable.Range(0, GamepadProfile.LayerCount)
        .Select(index => Button(LayerName(index), index == 0 ? 88 : 49)).ToArray();
    private readonly ToolTip tips = new();
    private readonly Dictionary<string, Button> tiles = [];
    private readonly Dictionary<string, PadControl> controls = [];
    private readonly Dictionary<string, double> learnBaseline = [];
    private GamepadDevice? device;
    private IReadOnlyList<GamepadDevice>? listedDevices;
    private Dictionary<int, Dictionary<string, PadAction>> edited = [];
    private int editingLayer;
    private Dictionary<string, PadAction> CurrentBindings => edited[editingLayer];
    private string? selected;
    private bool updating, capturing, learning, dirty;
    private PadAction? shortcut;

    public bool HasUnsavedChanges => dirty;
    private bool editing;

    public GamepadPage(GamepadService service)
    {
        this.service = service;
        Text = "ゲームパッド";
        AutoScaleMode = AutoScaleMode.Inherit;
        ForeColor = Ink;
        BackColor = Canvas;

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(18), ColumnCount = 2, RowCount = 3 };
        layout.ColumnStyles.Add(new(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new(SizeType.Absolute, 284));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.Absolute, 74));
        Controls.Add(layout);
        var header = Stack();
        header.AutoSize = true;
        header.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        header.Controls.Add(new Label { Text = "ゲームパッド", Font = new Font(Font.FontFamily, 21, FontStyle.Bold), AutoSize = true });
        var refresh = Button("再検出", 90);
        devices.Width = 335;
        devices.AccessibleName = "設定するゲームパッド";
        header.Controls.Add(Row(devices, refresh, learn));
        var layerRow = Row(Label("編集レイヤー"));
        for (int i = 0; i < layers.Length; i++)
        {
            int layer = i;
            layers[i].Click += (_, _) => SelectLayer(layer);
            layerRow.Controls.Add(layers[i]);
        }
        header.Controls.Add(layerRow);
        layout.Controls.Add(header, 0, 0);
        layout.SetColumnSpan(header, 2);

        map.Dock = DockStyle.Fill;
        map.Padding = new Padding(4, 10, 4, 12);
        map.AutoScroll = true;
        layout.Controls.Add(map, 0, 1);
        inspector.Dock = DockStyle.Fill;
        inspector.Padding = new Padding(14);
        inspector.BackColor = Surface;
        inspector.AutoScroll = true;
        caption.Font = new Font(Font.FontFamily, 14, FontStyle.Bold);
        caption.MaximumSize = actionHint.MaximumSize = new Size(242, 0);
        caption.ForeColor = Ink;
        inspector.Controls.AddRange([caption, Label("割り当てる動作"), kind, value, record, actionHint,
            Label("アナログ入力のしきい値"), Row(threshold, Label("%"))]);
        kind.Width = value.Width = 238;
        kind.DropDownWidth = 272;
        kind.AccessibleName = "割り当てる動作";
        value.AccessibleName = "割り当て先";
        layout.Controls.Add(inspector, 1, 1);

        var footer = Stack();
        footer.Controls.Add(Row(enabled, save));
        footer.Controls.Add(status);
        layout.Controls.Add(footer, 0, 2);
        layout.SetColumnSpan(footer, 2);

        refresh.Click += async (_, _) => await service.RefreshDevices();
        devices.SelectionChangeCommitted += (_, _) =>
        {
            if (devices.SelectedItem is not DeviceItem item) return;
            if (ConfirmDiscard()) LoadMap(item.Device);
            else SelectDevice();
        };
        enabled.CheckedChanged += (_, _) => Changed();
        threshold.ValueChanged += (_, _) => Changed();
        kind.SelectedIndexChanged += (_, _) => ChangedKind();
        value.SelectedIndexChanged += (_, _) => UpdateBinding();
        record.Click += (_, _) => { capturing = true; record.Text = "登録するキーを押す（Esc で取消）"; };
        learn.Click += (_, _) =>
        {
            learning = !learning;
            learnBaseline.Clear();
            learn.Text = learning ? "入力待ち…（クリックで取消）" : LearnText;
        };
        save.Click += (_, _) => SaveMap();

    }

    public void SetEditing(bool value)
    {
        if (editing == value) return;
        editing = value;
        if (editing)
        {
            service.Edit(true);
            service.DevicesChanged += DevicesChanged;
            service.Sampled += HighlightInputs;
            if (listedDevices != service.Devices) DevicesChanged();
        }
        else
        {
            service.DevicesChanged -= DevicesChanged;
            service.Sampled -= HighlightInputs;
            learnBaseline.Clear();
            learning = capturing = false;
            learn.Text = LearnText;
            record.Text = shortcut?.Caption ?? RecordText;
            foreach (var id in tiles.Keys) PaintTile(id, false);
            service.Edit(false);
        }
    }

    private void SelectDevice() => devices.SelectedItem = devices.Items.Cast<DeviceItem>().FirstOrDefault(x => x.Device.ProfileId == device?.ProfileId);
    private void DevicesChanged()
    {
        listedDevices = service.Devices;
        devices.Items.Clear();
        devices.Items.AddRange(listedDevices.Select(p => new DeviceItem(p)).ToArray());
        if (device == null)
            LoadMap(service.Devices.FirstOrDefault(d => d.ProfileId == service.ActiveId) ?? service.Devices.FirstOrDefault());
        SelectDevice();
        if (device != null && devices.SelectedIndex < 0)
        {
            status.Text = "パッドが切断されました。編集はそのまま続けられます。";
            foreach (var id in tiles.Keys) PaintTile(id, false);
        }
        else if (!dirty && device != null)
            status.Text = "接続中。別のページに移動すると保存済みの割り当てが動作します。";
    }
    private sealed record DeviceItem(GamepadDevice Device) { public override string ToString() => Device.Label; }
    private sealed record ActionOption(PadActionType? Type, string Label) { public override string ToString() => Label; }

    private static string LayerName(int layer) => layer == 0 ? "L0 基本" : $"L{layer}";

    private void LoadMap(GamepadDevice? pad)
    {
        device = pad;
        var profile = pad == null ? GamepadProfile.Empty() : service.Profile(pad.ProfileId);
        edited = Enumerable.Range(0, GamepadProfile.LayerCount).ToDictionary(layer => layer, layer =>
            new Dictionary<string, PadAction>((layer == 0 ? profile.Bindings : profile.Layers?.GetValueOrDefault(layer)) ?? []));
        editingLayer = 0;
        selected = null;
        updating = true;
        enabled.Checked = profile.Enabled;
        threshold.Value = profile.Threshold;
        updating = false;
        dirty = false;
        learning = capturing = false;
        learnBaseline.Clear();
        learn.Text = LearnText;
        tiles.Clear();
        controls.Clear();
        foreach (Control child in map.Controls.Cast<Control>().ToArray()) child.Dispose();
        if (pad != null)
        {
            foreach (var control in pad.Controls()) controls[control.Id] = control;
            if (pad.Standard)
            {
                AddGroup("ショルダー", ["a8", "b8", "b9", "a9"], 4);
                AddGroup("十字キー・中央ボタン", ["b0", "b2", "b1", "b3", "b5", "b4"], 6);
                AddGroup("ABXY", ["b12", "b13", "b14", "b15"], 4);
                AddGroup("左スティック", ["a3", "a0", "a2", "a1", "b6"], 5);
                AddGroup("右スティック", ["a7", "a4", "a6", "a5", "b7"], 5);
            }
            else
            {
                AddGroup("ボタン", controls.Keys.Where(k => k[0] == 'b'), 5);
                AddGroup("十字", controls.Keys.Where(k => k[0] == 'h'), 5);
                AddGroup("軸方向", controls.Keys.Where(k => k[0] == 'a'), 5);
            }
            status.Text = "割り当てたいボタンや方向を選択してください。";
        }
        else
        {
            var hint = Label("ゲームパッドを接続してください。");
            hint.Padding = new Padding(12);
            map.Controls.Add(hint);
            status.Text = service.Status;
        }
        enabled.Enabled = learn.Enabled = threshold.Enabled = pad != null;
        save.Enabled = false;
        SelectLayer(0);
        SelectInput(pad?.Standard == true ? "b12" : controls.Keys.FirstOrDefault());
    }

    private void SelectLayer(int layer)
    {
        editingLayer = layer;
        for (int i = 0; i < layers.Length; i++)
        {
            var tab = layers[i];
            tab.Enabled = device != null;
            Highlight(tab, i == layer);
        }
        foreach (var id in tiles.Keys) RefreshTile(id);
        SelectInput(selected);
    }

    private void AddGroup(string header, IEnumerable<string> ids, int columns)
    {
        var keys = ids.ToArray();
        if (keys.Length == 0) return;
        var title = Label(header);
        title.Margin = new Padding(3, 5, 3, 2);
        map.Controls.Add(title);
        foreach (var group in keys.Chunk(columns))
        {
            var row = Row();
            foreach (string id in group)
            {
                var tile = new InputTile { Size = new Size(columns == 6 ? 76 : 90, 40), BackColor = TileColor, ForeColor = Ink,
                    FlatStyle = FlatStyle.Flat, UseMnemonic = false };
                tile.Click += (_, _) => SelectInput(id);
                tiles[id] = tile;
                RefreshTile(id);
                row.Controls.Add(tile);
            }
            map.Controls.Add(row);
        }
    }

    private void RefreshTile(string id)
    {
        var tile = tiles[id];
        var action = CurrentBindings.GetValueOrDefault(id);
        var inherited = editingLayer != 0 && action == null ? edited[0].GetValueOrDefault(id) : null;
        var control = controls[id];
        string? assignment = action?.TileCaption ?? (inherited == null ? null : $"L0 · {inherited.TileCaption}");
        tile.Text = assignment == null ? control.ShortLabel : $"{control.ShortLabel}\n{assignment}";
        string? description = action?.Caption ?? (inherited == null ? null : $"L0 · {inherited.Caption}");
        string fullText = description == null ? control.Label : $"{control.Label}  {description}";
        tile.AccessibleName = fullText;
        tips.SetToolTip(tile, fullText);
        PaintTile(id, false);
    }

    private void PaintTile(string id, bool down)
    {
        var tile = tiles[id];
        bool assigned = CurrentBindings.TryGetValue(id, out var action) && action.Type != PadActionType.Disabled;
        Color fill = down || selected == id ? Color.FromArgb(47, 89, 91) : TileColor;
        if (tile.BackColor != fill) tile.BackColor = fill;
        var fore = down || assigned ? Accent : tile.Text.Contains('\n') ? Muted : Ink;
        if (tile.ForeColor != fore) tile.ForeColor = fore;
        var border = selected == id ? Accent : fill;
        if (tile.FlatAppearance.BorderColor != border) tile.FlatAppearance.BorderColor = border;
    }

    private void SelectInput(string? id)
    {
        var previous = selected;
        selected = id;
        if (previous != null && tiles.ContainsKey(previous)) PaintTile(previous, false);
        if (id != null) PaintTile(id, false);
        caption.Text = id == null ? "入力を選択" : controls[id].Label;
        capturing = false;
        var action = id == null ? null : CurrentBindings.GetValueOrDefault(id);
        kind.Enabled = id != null;
        updating = true;
        kind.Items.Clear();
        kind.Items.Add(new ActionOption(null, editingLayer == 0 ? "割り当てなし" : "L0 の割り当てを使う"));
        if (editingLayer != 0) kind.Items.Add(new ActionOption(PadActionType.Disabled, "このレイヤーでは無効"));
        kind.Items.AddRange(Actions);
        kind.SelectedItem = kind.Items.Cast<ActionOption>().FirstOrDefault(option => option.Type == action?.Type) ?? kind.Items[0];
        FillValue(action);
        updating = false;
    }

    private void ChangedKind()
    {
        if (updating) return;
        var type = (kind.SelectedItem as ActionOption)?.Type;
        var previous = selected == null ? null : CurrentBindings.GetValueOrDefault(selected);
        FillValue(type == previous?.Type ? previous : null);
        if (type != PadActionType.Keyboard) UpdateBinding();
    }

    private void FillValue(PadAction? action)
    {
        bool was = updating;
        updating = true;
        capturing = false;
        var type = (kind.SelectedItem as ActionOption)?.Type;
        record.Visible = type == PadActionType.Keyboard;
        shortcut = action?.Type == PadActionType.Keyboard ? action : null;
        record.Text = shortcut?.Caption ?? RecordText;
        var options = type switch
        {
            PadActionType.Mouse => PadAction.MouseNames,
            PadActionType.HubKey => Enumerable.Range(13, 12).Select(i => $"F{i}").ToArray(),
            PadActionType.G600Mode => Enumerable.Range(1, 3).Select(i => $"モード {i}").ToArray(),
            PadActionType.G600Dpi => Enumerable.Range(1, 4).Select(i => $"DPI スロット {i}").ToArray(),
            PadActionType.ErgoLayer => Enumerable.Range(1, 31).Select(LayerName).ToArray(),
            PadActionType.LayerHold or PadActionType.LayerToggle =>
                Enumerable.Range(1, GamepadProfile.LayerCount - 1).Select(LayerName).ToArray(),
            _ => []
        };
        value.Visible = options.Length != 0;
        value.Items.Clear();
        value.Items.AddRange(options);
        if (options.Length != 0) value.SelectedIndex = Math.Clamp((action?.Code ?? 1) - 1, 0, options.Length - 1);
        actionHint.Text = type switch
        {
            PadActionType.LayerHold => "ボタンを離すと元のレイヤーに戻ります。",
            PadActionType.LayerToggle => "同じ動作をもう一度実行すると L0 に戻ります。",
            PadActionType.ErgoLayer => "Ergo68 の連携ファームが必要です。",
            PadActionType.HubKey => "統合プロファイルで同じ F キーに操作を設定してください。",
            null when editingLayer != 0 && selected != null =>
                $"L0 の動作  {edited[0].GetValueOrDefault(selected)?.Caption ?? "割り当てなし"}",
            _ => ""
        };
        actionHint.Visible = actionHint.Text.Length != 0;
        updating = was;
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (!capturing) return base.ProcessCmdKey(ref msg, keyData);
        var key = keyData & Keys.KeyCode;
        if (key is Keys.ControlKey or Keys.ShiftKey or Keys.Menu) return true;
        capturing = false;
        if (key != Keys.Escape)
        {
            int mods = ((keyData & Keys.Control) != 0 ? 1 : 0) |
                ((keyData & Keys.Shift) != 0 ? 2 : 0) | ((keyData & Keys.Alt) != 0 ? 4 : 0);
            shortcut = new(PadActionType.Keyboard, (int)key, mods);
            UpdateBinding();
        }
        record.Text = shortcut?.Caption ?? RecordText;
        return true;
    }

    private void UpdateBinding()
    {
        if (updating || selected == null) return;
        var type = (kind.SelectedItem as ActionOption)?.Type;
        var action = type switch
        {
            null => null,
            PadActionType.Keyboard => shortcut,
            PadActionType.Disabled => new PadAction(PadActionType.Disabled, 0),
            _ => new PadAction(type.Value, value.SelectedIndex + 1)
        };
        if (action != null && !action.Valid()) return;
        if (action == CurrentBindings.GetValueOrDefault(selected)) return;
        if (action == null) CurrentBindings.Remove(selected);
        else CurrentBindings[selected] = action;
        RefreshTile(selected);
        Changed();
    }

    private void HighlightInputs(GamepadDevice pad, PadSample? sample)
    {
        if (device?.ProfileId != pad.ProfileId || sample == null) return;
        foreach (var id in tiles.Keys)
        {
            double level = GamepadDevice.Level(sample, id);
            PaintTile(id, level >= (double)threshold.Value / 100);
            if (!learning) continue;
            if (!learnBaseline.TryGetValue(id, out var before)) learnBaseline[id] = level;
            else if (before < .25 && level >= (double)threshold.Value / 100)
            {
                SelectInput(id);
                learning = false;
                learn.Text = LearnText;
            }
            else if (level < .25) learnBaseline[id] = level;
        }
    }

    private void Changed()
    {
        if (updating || device == null) return;
        dirty = save.Enabled = true;
        status.Text = "未保存の変更があります。";
    }

    private bool ConfirmDiscard() => !dirty || MessageBox.Show(this, "未保存の割り当てを破棄しますか？", Text,
        MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;

    private void SaveMap()
    {
        if (device == null) return;
        try
        {
            var extraLayers = edited.Where(entry => entry.Key != 0 && entry.Value.Count > 0)
                .ToDictionary(entry => entry.Key, entry => new Dictionary<string, PadAction>(entry.Value));
            service.Save(device.ProfileId, new(enabled.Checked, (int)threshold.Value, new(edited[0]),
                extraLayers.Count == 0 ? null : extraLayers));
            dirty = save.Enabled = false;
            status.Text = enabled.Checked ? "保存しました。別のページに移動すると割り当てが有効になります。" : "保存しました。割り当てはオフです。";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { status.Text = ex.Message; }
    }

    private sealed class InputTile : Button
    {
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(BackColor);
            ControlPaint.DrawBorder(e.Graphics, ClientRectangle, FlatAppearance.BorderColor, ButtonBorderStyle.Solid);
            var lines = Text.Split('\n', 2);
            var flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
            var inside = Rectangle.Inflate(ClientRectangle, -4, -2);
            if (lines.Length == 1) TextRenderer.DrawText(e.Graphics, lines[0], Font, inside, ForeColor, flags);
            else
            {
                int half = inside.Height / 2;
                TextRenderer.DrawText(e.Graphics, lines[0], Font, new Rectangle(inside.X, inside.Y, inside.Width, half), Ink, flags);
                TextRenderer.DrawText(e.Graphics, lines[1], Font, new Rectangle(inside.X, inside.Y + half, inside.Width, half), ForeColor, flags);
            }
            if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(e.Graphics, inside);
        }
    }

    private static Label Label(string text) => new() { Text = text, ForeColor = Muted, AutoSize = true, Margin = new Padding(3, 6, 3, 5) };
    private static Button Button(string text, int width)
    {
        var button = ButtonFor(text, width, text == "このPCに保存");
        button.Margin = new Padding(3);
        button.Height = 32;
        return button;
    }
    private static ComboBox Combo() => Selector(120);
    private static FlowLayoutPanel Stack() => new() { FlowDirection = FlowDirection.TopDown, WrapContents = false, Dock = DockStyle.Fill };
    private static FlowLayoutPanel Row(params Control[] children)
    {
        var row = new FlowLayoutPanel { WrapContents = false, AutoSize = true, Margin = Padding.Empty };
        row.Controls.AddRange(children);
        return row;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            SetEditing(false);
            tips.Dispose();
        }
        base.Dispose(disposing);
    }
}
