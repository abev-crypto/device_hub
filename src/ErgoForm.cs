using System.Globalization;
using System.Text.Json;

namespace G600Studio;

internal sealed partial class ErgoPage : UserControl
{
    private static readonly Color Canvas = Widgets.Canvas;
    private static readonly Color Surface = Widgets.Surface;
    private static readonly Color KeyColor = Widgets.ControlColor;
    private static readonly Color Ink = Widgets.Ink;
    private static readonly Color Muted = Widgets.Muted;
    private static readonly Color Accent = Widgets.Accent;
    private static readonly Color Changed = Color.FromArgb(253, 194, 104);

    private readonly Panel board = new() { Dock = DockStyle.Fill, BackColor = Canvas };
    private readonly ComboBox groups = Selector(220), gestures = Selector(220);
    private readonly TextBox search = Widgets.TextInput(220, "キーを検索", hint: "キー名・QMK 名を検索");
    private readonly TextBox raw = Widgets.TextInput(90, "16進キーコード", hint: "0x0000");
    private readonly KeyPalette choices = new() { BackColor = Surface, ForeColor = Ink };
    private readonly Button connect = ActionButton("本体を読み込む"), save = ActionButton("本体に保存");
    private readonly Button undo = ActionButton("このキーを戻す"), apply = ActionButton("選択キーに割り当て");
    private Button[] caps = [];
    private readonly Panel editor;
    private readonly Button export = ActionButton("JSON 保存"), import = ActionButton("JSON 読込");
    private readonly Button? autoMouse, ballMotion;
    private readonly VialLightingEditor? lighting;
    private readonly Label status = Caption("", 10), selection = Caption("", 12), connection = Caption("未接続", 10);
    private readonly Label gestureCaption = Caption("修飾キー・長押し", 9);
    private readonly ToolTip tips = new();
    private readonly Font[] keyFonts;
    private ErgoMap original;
    private ushort[][] edited;
    private ErgoKeycodes catalog;
    private bool busy, populating;
    private int Layer { get; set; }
    private bool Online => original.Path.Length != 0;
    private bool HasMap => original.Layout.Keys.Length != 0;
    private int Pending => edited.SelectMany((keys, l) => keys.Where((_, i) => ChangedAt(l, i))).Count();

    private readonly DeviceBridge bridge;
    private readonly KeyboardModel model;
    private Dictionary<int, MapAction> routes, baselineRoutes;
    private int privateCapacity;
    private bool needsRouteSave;
    private string KeyName(ushort code) => routes.GetValueOrDefault(code)?.Caption ?? catalog.Detail(code);
    private bool ChangedAt(int layer, int i) => original.Layers[layer][i] != edited[layer][i] ||
        routes.GetValueOrDefault(edited[layer][i]) != baselineRoutes.GetValueOrDefault(edited[layer][i]);
    public bool Busy => busy;
    public bool HasUnsavedChanges => Pending != 0 || PendingTapDances != 0 || needsRouteSave || lighting?.IsDirty == true;

    public ErgoPage(DeviceBridge bridge, KeyboardModel model)
    {
        this.bridge = bridge;
        this.model = model;
        baselineRoutes = model.IsVial ? [] : bridge.Settings.Routes(false);
        routes = new(baselineRoutes);
        Text = model.Name + " キーマップ";
        AutoScaleMode = AutoScaleMode.Inherit;
        ForeColor = Ink;
        BackColor = Canvas;
        keyFonts = new[] { 9f, 8f, 7f, 6f }.Select(size => new Font("Yu Gothic UI", size)).ToArray();
        catalog = new ErgoKeycodes(12, 4);
        original = model.IsVial ? new("", 9, [[]], new(0, 0, [], [])) : CreatePreview();
        edited = Copy(original.Layers);

        var frame = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(16), ColumnCount = 2, RowCount = 4 };
        frame.ColumnStyles.Add(new(SizeType.Percent, 100));
        frame.ColumnStyles.Add(new(SizeType.Absolute, 250));
        frame.RowStyles.Add(new(SizeType.Absolute, 58));
        frame.RowStyles.Add(new(SizeType.Absolute, 48));
        frame.RowStyles.Add(new(SizeType.Percent, 100));
        frame.RowStyles.Add(new(SizeType.Absolute, 82));
        Controls.Add(frame);
        var head = Flow();
        head.Controls.Add(Caption(model.Name, model.IsVial ? 17 : 22));
        head.Controls.Add(connection);
        head.Controls.Add(connect);
        head.Controls.Add(export);
        head.Controls.Add(import);
        head.Controls.Add(save);
        frame.Controls.Add(head, 0, 0);
        frame.SetColumnSpan(head, 2);

        var layerBar = Flow();
        frame.Controls.Add(layerBar, 0, 1);
        var mapArea = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        mapArea.Controls.Add(board);
        frame.Controls.Add(mapArea, 0, 2);
        if (model.IsVial)
        {
            autoMouse = ActionButton("自動マウスレイヤー");
            autoMouse.Click += async (_, _) => await EditAutoLayer();
            tips.SetToolTip(autoMouse, "ボールを動かしたときの切替先を設定します。");
            layerBar.Controls.Add(autoMouse);
            if (model == KeyboardModel.Trackball61)
            {
                ballMotion = ActionButton("ボール動作");
                ballMotion.Click += async (_, _) => await EditLayerMotion();
                tips.SetToolTip(ballMotion, "表示中のレイヤーでボールを動かしたときの動作を設定します。");
                layerBar.Controls.Add(ballMotion);
                var firmware = ActionButton("ファームウェア更新");
                firmware.Click += async (_, _) => await UpdateTrackballFirmware();
                layerBar.Controls.Add(firmware);
                var oled = ActionButton("OLED アニメーション");
                oled.Click += async (_, _) => await EditOledAnimation();
                layerBar.Controls.Add(oled);
            }
            lighting = new VialLightingEditor(ActionButton, Surface, Ink);
            mapArea.Controls.Add(lighting);
            lighting.SendToBack();
            ledTimer = new() { Interval = 50 };
            ledTimer.Tick += (_, _) => RefreshKeyColors();
            ledClock.Start();
            VisibleChanged += (_, _) =>
            {
                if (Visible) RefreshKeyColors();
                else ledTimer.Stop();
            };
            lighting.Changed += (_, _) =>
            {
                RefreshKeyColors();
                RefreshMapSaveButton();
            };
        }
        else
        {
            var mouseTargets = ActionButton("G600 の操作");
            mouseTargets.Click += (_, _) => { search.Clear(); groups.SelectedItem = "G600 の操作"; choices.Focus(); };
            layerBar.Controls.Add(mouseTargets);
        }
        board.Resize += (_, _) => PositionKeys();
        SetupSelectionDrag();

        var keyEditor = new TableLayoutPanel {
            BackColor = Surface, RowCount = 8, ColumnCount = 1, Padding = new Padding(10), Dock = DockStyle.Fill };
        editor = keyEditor;
        foreach (int h in new[] { 32, 34, 34, 0, 24, 34, 40, 38 })
            keyEditor.RowStyles.Add(new(h == 0 ? SizeType.Percent : SizeType.Absolute, h == 0 ? 100 : h));
        frame.Controls.Add(editor, 1, 1);
        frame.SetRowSpan(editor, 2);
        var paletteHeader = Flow();
        paletteHeader.Controls.Add(Caption("割り当てるキー", 11));
        var layerCommands = ActionButton("レイヤー操作");
        layerCommands.Padding = new Padding(2, 0, 2, 0);
        layerCommands.Click += (_, _) => ShowLayerCommands();
        paletteHeader.Controls.Add(layerCommands);
        keyEditor.Controls.Add(paletteHeader, 0, 0);
        search.Dock = DockStyle.Top;
        keyEditor.Controls.Add(search, 0, 1);
        keyEditor.Controls.Add(groups, 0, 2);
        keyEditor.Controls.Add(choices, 0, 3);
        keyEditor.Controls.Add(apply, 0, 6);
        var advanced = Flow();
        var applyRaw = ActionButton("16進で指定");
        advanced.Controls.Add(raw);
        advanced.Controls.Add(applyRaw);
        keyEditor.Controls.Add(advanced, 0, 7);
        SetupLayerCommandEditor(keyEditor);
        SetupMapDrag(mapArea, applyRaw);
        if (model.IsVial) SetupTapDanceControls(mapArea);

        var bottom = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        var selectedRow = Flow();
        selectedRow.AutoSize = true;
        selectedRow.Controls.Add(selection);
        selectedRow.Controls.Add(undo);
        bottom.Controls.Add(selectedRow);
        bottom.Controls.Add(status);
        frame.Controls.Add(bottom, 0, 3);
        frame.SetColumnSpan(bottom, 2);

        connect.Click += async (_, _) => await Reload();
        save.Click += async (_, _) => await Save();
        groups.SelectedIndexChanged += (_, _) => PopulateChoices();
        search.TextChanged += (_, _) => PopulateChoices();
        choices.SelectedChanged += (_, _) => RefreshLayerCommandEditor();
        choices.AssignRequested += (_, _) => AssignChoice();
        apply.Click += (_, _) => AssignChoice();
        undo.Click += (_, _) =>
        {
            RestoreSelectedKeys();
            if (selectedKeys.Count == 1) SelectAssignedLayerCommand(selectedKeys.Single());
        };
        applyRaw.Click += (_, _) =>
        {
            if (!TryReadRawCode(out ushort code))
                status.Text = "キーコードを 0000～FFFF の16進数で入力してください。";
            else if (SetOrdinaryKey(code, selectedKeys))
                ReportMapEdit();
        };
        export.Click += (_, _) => Export();
        import.Click += (_, _) => Import();
        ResetControls();
    }

    private static Button ActionButton(string text)
    {
        var b = Widgets.ButtonFor(text, 1, text == "本体に保存");
        b.AutoSize = true;
        b.Margin = new Padding(3);
        b.Padding = new Padding(6, 2, 6, 2);
        return b;
    }
    private static Label Caption(string text, int size) => new() { Text = text, AutoSize = true,
        ForeColor = size >= 12 ? Ink : Muted, Font = new Font("Yu Gothic UI", size),
        Margin = new Padding(3, 6, 8, 3), UseMnemonic = false };
    private static ComboBox Selector(int width) => Widgets.Selector(width);
    private static FlowLayoutPanel Flow() => new() { Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty };
    private static ushort[][] Copy(ushort[][] layers) => layers.Select(row => row.ToArray()).ToArray();

    private ErgoMap CreatePreview()
    {
        const string keys = "ESC 1 2 3 4 5 6 7 8 9 0 PSCR TAB Q W E R T LBRC RBRC Y U I O P BSLS " +
            "CAPS A S D F G MINS EQL H J K L SCLN ENT LSFT Z X C V B DEL BSPC N M COMM DOT SLSH RSFT " +
            "LCTL LGUI LALT MO(1) SPC SPC SPC SPC SPC SPC SPC RALT APP LCTL";
        var blank = Enumerable.Range(0, 4).Select(_ => Enumerable.Repeat((ushort)1, ErgoLayout.Keys.Length).ToArray()).ToArray();
        blank[0] = keys.Split(' ').Select(s => (ushort)catalog.Choices.First(k => k.Symbol == "KC_" + s || k.Label == s).Code).ToArray();
        return new("", 12, blank);
    }

    private void ResetControls()
    {
        populating = true;
        catalog = new(original.Protocol, original.Layers.Length, original.Vial?.Protocol, original.Layout.CustomKeys);
        ResetTapDanceDraft();
        for (int i = 1; !model.IsVial && i <= 7; i++)
        {
            var target = MouseTarget(i);
            catalog.Choices.Add(new(-i, target.Caption + "（押下中）", target.Caption, "G600 の操作"));
        }
        Layer = 0;
        RebuildDragLayers();
        groups.Items.Clear();
        groups.Items.Add("すべて");
        groups.Items.AddRange(catalog.Choices.Select(c => c.Group).Distinct().ToArray());
        groups.SelectedIndex = 0;
        search.Clear();
        ResetGestureChoices();
        RebuildKeys();
        editor.Enabled = export.Enabled = import.Enabled = HasMap;
        dragLayers.Visible = HasMap;
        populating = false;
        PopulateChoices();
        if (selectedKeys.Count == 1) SelectAssignedLayerCommand(selectedKeys.Single());
        RefreshBoard();
    }

    private void RebuildKeys()
    {
        board.SuspendLayout();
        try
        {
            CreateKeyButtons();
            RebuildLedPositions();
            PositionKeys();
        }
        finally { board.ResumeLayout(false); }
    }

    private void CreateKeyButtons()
    {
        foreach (var cap in caps)
        {
            tips.SetToolTip(cap, null);
            cap.Dispose();
        }
        caps = new Button[original.Layout.Keys.Length];
        selectedKeys.RemoveWhere(index => index >= caps.Length);
        if (caps.Length > 0 && selectedKeys.Count == 0) selectedKeys.Add(0);
        for (int i = 0; i < caps.Length; i++)
        {
            int index = i;
            var key = caps[i] = ActionButton("");
            key.AutoSize = false;
            key.Padding = key.Margin = Padding.Empty;
            key.TextAlign = ContentAlignment.MiddleCenter;
            key.UseMnemonic = false;
            key.Font = keyFonts[0];
            key.Click += (_, _) => SelectKey(index);
            EnableKeyDrag(key, index);
            EnableSelectionDrag(key, index);
            board.Controls.Add(key);
        }
    }

    private void PopulateChoices()
    {
        if (populating) return;
        string query = search.Text.Trim();
        string? group = groups.SelectedItem as string;
        var candidates = catalog.PaletteChoices().Where(choice => tapDanceAction == null || choice.Code != 1);
        if (tapDanceAction != null)
            candidates = candidates.OrderBy(choice => choice.Code != 0)
                .Select(choice => choice.Code == 0 ? choice with { Label = "設定なし" } : choice);
        choices.SetChoices(candidates.Where(c => (group == "すべて" || c.Group == group) && MatchesPaletteChoice(c, query)));
        apply.Enabled = choices.SelectedChoice != null;
    }

    private static bool MatchesPaletteChoice(KeyChoice choice, string query) =>
        choice.Display.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        choice.Symbol.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        (choice.LayerCommand is { } command && Enumerable.Range(0, command.TargetCount).Any(layer =>
            $"{command.Name}({layer})".Contains(query, StringComparison.OrdinalIgnoreCase)));

    private static MapAction MouseTarget(int index) => index <= 3
        ? new(MapOperation.Mode, index) : new(MapOperation.Dpi, index - 3);

    private void AssignChoice()
    {
        if (ChoiceFor(choices.SelectedChoice) is { } candidate && AssignChoice(candidate.Choice, candidate.Gesture, selectedKeys))
            ReportMapEdit();
    }

    private bool TryReadRawCode(out ushort code)
    {
        var value = raw.Text.Trim();
        if (value.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) value = value[2..];
        return ushort.TryParse(value, NumberStyles.AllowHexSpecifier, null, out code) && value.Length <= 4;
    }

    private void ReportMapEdit()
    {
        status.Text = Online ? "変更内容を本体に反映するには「本体に保存」を押してください。" : "見本を編集中。JSON に保存できます。";
        RefreshBoard();
    }

    private void PositionKeys()
    {
        if (caps.Length == 0) return;
        var polygons = original.Layout.Keys.Select(KeyCorners).ToArray();
        var points = polygons.SelectMany(corners => corners).ToArray();
        float minX = points.Min(p => p.X), minY = points.Min(p => p.Y);
        float width = points.Max(p => p.X) - minX, height = points.Max(p => p.Y) - minY;
        float unit = Math.Min(board.ClientSize.Width / (width + 0.25f), board.ClientSize.Height / (height + 0.25f));
        if (unit <= 0) return;
        float left = (board.ClientSize.Width - unit * width) / 2 - minX * unit;
        float top = (board.ClientSize.Height - unit * height) / 2 - minY * unit;
        for (int i = 0; i < caps.Length; i++)
        {
            PointF[] scaled = polygons[i].Select(p => new PointF(left + p.X * unit, top + p.Y * unit)).ToArray();
            float cx = scaled.Average(p => p.X), cy = scaled.Average(p => p.Y);
            float inset = Math.Clamp(1 - 3 / unit, 0.2f, 1);
            var shape = scaled.Select(p => new PointF(cx + (p.X - cx) * inset, cy + (p.Y - cy) * inset)).ToArray();
            int l = (int)Math.Floor(shape.Min(p => p.X)), t = (int)Math.Floor(shape.Min(p => p.Y));
            int r = (int)Math.Ceiling(shape.Max(p => p.X)), b = (int)Math.Ceiling(shape.Max(p => p.Y));
            caps[i].SetBounds(l, t, Math.Max(1, r - l), Math.Max(1, b - t));
            FitLegend(caps[i]);
            if (original.Layout.Keys[i].Rotation != 0)
            {
                using var path = new System.Drawing.Drawing2D.GraphicsPath();
                path.AddPolygon(shape.Select(p => new PointF(p.X - l, p.Y - t)).ToArray());
                var previous = caps[i].Region;
                caps[i].Region = new Region(path);
                previous?.Dispose();
            }
        }
    }

    private static PointF[] KeyCorners(ErgoKey key)
    {
        float right = key.X + key.Width, bottom = key.Y + key.Height;
        PointF[] points = [new(key.X, key.Y), new(right, key.Y), new(right, bottom), new(key.X, bottom)];
        if (key.Rotation == 0) return points;
        var (sin, cos) = MathF.SinCos(key.Rotation * (MathF.PI / 180));
        return points.Select(p =>
        {
            float x = p.X - key.OriginX, y = p.Y - key.OriginY;
            return new PointF(key.OriginX + x * cos - y * sin, key.OriginY + x * sin + y * cos);
        }).ToArray();
    }

    private void RefreshBoard()
    {
        board.SuspendLayout();
        try { RefreshLegends(); }
        finally { board.ResumeLayout(false); }
        RefreshKeyColors();
        RefreshMapSaveButton();
        RefreshKeySelection();
        connection.Text = original.Vial is { } vial ? $"読込済み  ·  Vial {vial.Protocol}" :
            Online ? $"読込済み  ·  VIA {original.Protocol}" : HasMap ? "未接続  ·  見本" : "未読込";
        connect.Text = Online ? "再読み込み" : "本体を読み込む";
        if (autoMouse != null) autoMouse.Enabled = original.HasTrackballSettings || groups.Items.Contains(VialDefinition.AutoMouseGroup);
        if (ballMotion != null) ballMotion.Enabled = Online;
        RefreshTapDanceControls();
    }

    private void RefreshLegends()
    {
        for (int i = 0; i < caps.Length; i++)
        {
            var b = caps[i];
            ushort code = KeyCodeInView(i);
            string name = KeyNameInView(code);
            var mapped = routes.GetValueOrDefault(code);
            string legend = mapped != null
                ? $"G600\n{(mapped.Operation == MapOperation.Dpi ? "DPI" : "M")}{mapped.Number}"
                : tapDanceAction != null && code == 0 ? "" : catalog.Legend(code);
            if (b.Text != legend)
            {
                b.Text = legend;
                FitLegend(b);
            }
            var position = original.Layout.Keys[i];
            string details = $"L{Layer}  [{position.Row}, {position.Column}]  {name}  (0x{code:X4})\nCtrl + クリック / ドラッグで複数選択\nAlt + ドラッグで選択キーにコピー";
            if (tapDanceAction == null) details += "\nドラッグで入れ替え";
            if (tips.GetToolTip(b) != details) tips.SetToolTip(b, details);
        }
    }

    private void RefreshMapSaveButton()
    {
        int count = Pending + PendingTapDances + (lighting?.PendingChanges().Count() ?? 0);
        save.Text = count == 0 ? "本体に保存" : $"本体に保存 ({count})";
        save.Enabled = Online && (count > 0 || needsRouteSave) && lighting?.CanSave != false;
    }

    private void FitLegend(Button key)
    {
        const TextFormatFlags flags = TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
        var available = new Size(key.Width - 6, key.Height - 6);
        if (available.Width <= 0 || available.Height <= 0 || key.Text.Length == 0) return;
        key.Font = keyFonts.FirstOrDefault(font =>
        {
            var size = TextRenderer.MeasureText(key.Text, font, Size.Empty, flags);
            return size.Width <= available.Width && size.Height <= available.Height;
        }) ?? keyFonts[^1];
    }

    private bool ConfirmDiscard() => !HasUnsavedChanges || MessageBox.Show(this, "編集中の変更を破棄しますか？",
        Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;

    private async Task UpdateTrackballFirmware()
    {
        if (HasUnsavedChanges)
        {
            status.Text = "編集中の変更を保存してからファームウェアを更新してください。";
            return;
        }
        await RunIo("ファームウェア更新中…", () =>
        {
            using var dialog = new TrackballFirmwareForm();
            dialog.ShowDialog(FindForm());
            status.Text = dialog.Summary;
            return Task.CompletedTask;
        });
    }

    public async Task Reload()
    {
        if (busy || !ConfirmDiscard()) return;
        await RunIo($"{model.Name} を読み込み中…", async () =>
        {
            using var device = await Task.Run(() => ErgoDevice.Open(model));
            var loaded = await Task.Run(device.ReadMap);
            privateCapacity = 0;
            if (!model.IsVial)
            {
                try { await device.LinkCommand(0); privateCapacity = device.PrivateCapacity; }
                catch (IOException) { /* Stock VIA still supports F13–F24. */ }
            }
            baselineRoutes = model.IsVial ? [] : bridge.Settings.Routes(false);
            routes = new(baselineRoutes);
            needsRouteSave = false;
            lighting?.LoadState(null);
            original = loaded;
            edited = Copy(loaded.Layers);
            editedTapDances = loaded.TapDances?.ToArray() ?? [];
            ResetControls();
            status.Text = $"{loaded.Layers.Length} レイヤーを読み込みました。候補から割り当て、キー同士で入れ替えができます。";
            if (lighting == null || !loaded.HasVialRgb) return;
            try
            {
                var shared = await Task.Run(() => device.ReadRgb(loaded));
                var profiles = loaded.HasTrackballSettings ? await Task.Run(() => device.ReadLayerRgb(loaded, shared)) : null;
                lighting.LoadState(shared, profiles, Layer);
                status.Text = $"{loaded.Layers.Length} レイヤーのキーマップと LED 設定を読み込みました。";
            }
            catch (Exception error) when (error is IOException or System.ComponentModel.Win32Exception)
            {
                status.Text = $"キーマップを読み込みました。LED の読み込みに失敗しました。{error.Message}";
            }
        });
    }

    private async Task SaveLighting(ErgoDevice device, VialLightingEditor.Change[] changes)
    {
        if (lighting?.Loaded is not { } loaded) return;
        int saved = 0;
        foreach (var change in changes)
        {
            try
            {
                if (change.Layer < 0) await device.SaveRgb(original, loaded, change.After);
                else await device.SaveLayerRgb(original, loaded, (byte)change.Layer, change.Before, change.After);
            }
            catch (Exception ex)
            {
                throw new IOException($"{change.Target} の LED を保存できませんでした。保存済み {saved}/{changes.Length} 件。{ex.Message}", ex);
            }
            lighting.MarkSaved(change);
            saved++;
        }
    }

    private async Task EditAutoLayer()
    {
        if (busy) return;
        if (!original.HasTrackballSettings)
        {
            search.Clear();
            groups.SelectedItem = VialDefinition.AutoMouseGroup;
            gestures.SelectedIndex = 0;
            choices.Focus();
            status.Text = "ATG キーで自動切替をオン / オフできます。切替先の指定には Device Hub 対応ファームウェアが必要です。";
            return;
        }

        TrackballAutoLayer? before = null;
        TrackballSettings? current = null;
        await RunIo("自動マウスレイヤーを読み込み中…", async () =>
        {
            using var device = ErgoDevice.Open(model);
            before = await device.ReadAutoLayer(original);
            current = await device.ReadTrackballSettings();
            status.Text = "";
        });
        if (before == null) return;

        using var dialog = new Form { Text = "自動マウスレイヤー", AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent,
            ShowInTaskbar = false, MinimizeBox = false, MaximizeBox = false, BackColor = Surface, ForeColor = Ink,
            Font = Font };
        var content = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false,
            Padding = new Padding(16), Dock = DockStyle.Fill };
        var enabled = new CheckBox { Text = "ボールの動きで自動切替を有効にする", AutoSize = true, Checked = before.Enabled };
        var picker = Selector(158);
        for (int i = 0; i < original.Layers.Length; i++) picker.Items.Add($"Layer {i}");
        picker.SelectedIndex = before.Layer;
        picker.AccessibleName = "切替先";
        var applySettings = ActionButton("本体に保存");
        applySettings.DialogResult = DialogResult.OK;
        var cancel = ActionButton("キャンセル");
        cancel.DialogResult = DialogResult.Cancel;
        var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        buttons.Controls.AddRange([applySettings, cancel]);
        content.Controls.Add(enabled);
        var fields = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, Margin = Padding.Empty };
        fields.ColumnStyles.Add(new(SizeType.AutoSize));
        fields.ColumnStyles.Add(new(SizeType.AutoSize));
        content.Controls.Add(fields);
        void AddField(string label, Control input)
        {
            input.AccessibleName = label;
            int row = fields.RowCount++;
            fields.RowStyles.Add(new(SizeType.AutoSize));
            fields.Controls.Add(Caption(label, 10), 0, row);
            fields.Controls.Add(input, 1, row);
        }
        AddField("自動切替先", picker);
        NumericUpDown? normalThreshold = null, precisionThreshold = null;
        if (before is { NormalThreshold: { } normal, PrecisionThreshold: { } precision })
        {
            NumericUpDown AddThreshold(string label, byte current)
            {
                var input = Widgets.Number(80, 0, 7, current, label);
                AddField(label, input);
                return input;
            }
            normalThreshold = AddThreshold("通常の反応しきい値", normal);
            precisionThreshold = AddThreshold("精密モードの反応しきい値", precision);
        }

        var pointerBefore = current?.WritablePointerSettings;
        ComboBox? pointer = null, precisionDpi = null, scroll = null, oled = null;
        NumericUpDown? delay = null;
        if (pointerBefore is { } settings)
        {
            ComboBox Dpi(string label, ushort selected, int minimum, int step, int count)
            {
                var input = Selector(158);
                input.Items.AddRange(Enumerable.Range(0, count).Select(i => (object)(ushort)(minimum + step * i))
                    .Append(selected).Distinct().OrderBy(value => (ushort)value).ToArray());
                input.SelectedItem = selected;
                AddField(label, input);
                return input;
            }
            pointer = Dpi("通常 DPI", settings.PointerDpi, 400, 200, 16);
            precisionDpi = Dpi("精密 DPI", settings.PrecisionDpi, 200, 100, 4);
            scroll = Dpi("スクロール DPI", settings.ScrollDpi, 50, 50, 10);
            delay = Widgets.Number(80, 0, Math.Max(3000, (int)settings.AutoDelay), settings.AutoDelay, "戻り時間 (ms)", 50);
            AddField("戻り時間 (ms・0 は既定値)", delay);
            oled = Selector(158);
            oled.Items.AddRange(["タイピング（WPM）", "トラックボール情報"]);
            oled.SelectedIndex = settings.OledInfo ? 1 : 0;
            AddField("右側 OLED", oled);
        }
        else
        {
            if (current is { } readOnly)
                content.Controls.Add(Caption($"DPI　通常 {readOnly.PointerDpi} ／ 精密 {readOnly.PrecisionDpi} ／ スクロール {readOnly.ScrollDpi}", 9));
            content.Controls.Add(Caption("DPI・戻り時間・OLED の編集は同梱ファームウェアの更新後に使えます。", 9));
        }
        content.Controls.Add(buttons);
        dialog.Controls.Add(content);
        dialog.AcceptButton = applySettings;
        dialog.CancelButton = cancel;
        if (dialog.ShowDialog(this) != DialogResult.OK) return;

        var next = new TrackballAutoLayer(enabled.Checked, (byte)picker.SelectedIndex,
            (byte?)normalThreshold?.Value, (byte?)precisionThreshold?.Value);
        TrackballPointerSettings? pointerNext = pointerBefore == null ? null : new((ushort)pointer!.SelectedItem!,
            (ushort)precisionDpi!.SelectedItem!, (ushort)scroll!.SelectedItem!, (ushort)delay!.Value, oled!.SelectedIndex == 1);
        if (before == next && pointerBefore == pointerNext) return;
        await RunIo("自動マウスレイヤーを保存中…", async () =>
        {
            using var device = ErgoDevice.Open(model);
            if (pointerBefore != null && pointerNext != null) await device.SavePointerSettings(original, pointerBefore, pointerNext);
            await device.SaveAutoLayer(original, before, next);
            status.Text = "トラックボールの設定を本体に保存しました。";
        });
    }

    private async Task Save()
    {
        bool saveTapDance = PendingTapDances > 0;
        bool saveMap = Pending != 0 || saveTapDance || needsRouteSave;
        var ledChanges = lighting?.PendingChanges().ToArray() ?? [];
        await RunIo("変更内容を本体に書き込み中…", async () =>
        {
            using var device = ErgoDevice.Open(model);
            if (saveMap) await device.SaveChanges(original, edited, editedTapDances);
            if (!model.IsVial)
            {
                var used = MapSignals.Used(routes, edited.SelectMany(k => k).Select(k => (int)k));
                needsRouteSave = true;
                bridge.SaveRoutes(false, used);
                needsRouteSave = false;
                routes = new(used);
                baselineRoutes = new(used);
            }
            await SaveLighting(device, ledChanges);
            if (ledChanges.Length != 0)
                status.Text = saveMap ? "キーマップと LED の変更を本体に保存し、読み戻して確認しました。"
                    : "LED の変更を本体に保存し、読み戻して確認しました。";
            else
                status.Text = saveTapDance ? "タップダンスを含む変更を本体に保存し、読み戻して確認しました。"
                    : "本体に保存しました。変更したキーは読み戻して確認済みです。";
        });
    }

    private async Task RunIo(string message, Func<Task> work)
    {
        if (busy) return;
        busy = true;
        Enabled = false;
        status.Text = message;
        try
        {
            if (model.IsVial)
            {
                await ErgoDevice.TrackballIo.WaitAsync();
                try { await work(); }
                finally { ErgoDevice.TrackballIo.Release(); }
            }
            else await bridge.WhileEditing(work);
        }
        catch (Exception ex) { status.Text = ex.Message; }
        finally { busy = false; Enabled = true; RefreshBoard(); }
    }

    private void Export()
    {
        using var dialog = new SaveFileDialog { Filter = "キーマップ (*.json)|*.json", FileName = model.Name + "-keymap.json" };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            object backup = original.Vial is { } vial
                ? new VialBackup(model.UsbId, editedTapDances.Length == 0 ? 1 : 2, original.Protocol, vial, edited,
                    editedTapDances.Length == 0 ? null : editedTapDances)
                : new ErgoBackup("yushakobo/ergo68", 2, original.Protocol, edited,
                    MapSignals.Used(routes, edited.SelectMany(k => k).Select(k => (int)k)));
            File.WriteAllText(dialog.FileName, JsonSerializer.Serialize(backup, new JsonSerializerOptions { WriteIndented = true }));
            status.Text = editedTapDances.Length == 0 ? "編集中の全レイヤーを JSON に保存しました。" :
                "編集中の全レイヤーとタップダンスを JSON に保存しました。";
        }
        catch (Exception ex) { status.Text = ex.Message; }
    }

    private void Import()
    {
        using var dialog = new OpenFileDialog { Filter = "キーマップ (*.json)|*.json" };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            if (model.IsVial)
            {
                ImportVial(File.ReadAllText(dialog.FileName));
                return;
            }
            var backup = JsonSerializer.Deserialize<ErgoBackup>(File.ReadAllText(dialog.FileName));
            if (backup is not { Keyboard: "yushakobo/ergo68", Version: 1 or 2, Protocol: >= 9 and <= 13, Layers.Length: >= 1 and <= 32 } ||
                backup.Layers.Any(row => row?.Length != caps.Length))
                throw new InvalidDataException("Ergo68 キーマップ JSON の形式が一致しません。");
            if (Online && (backup.Protocol != original.Protocol || backup.Layers.Length != original.Layers.Length))
                throw new InvalidDataException("本体の VIA バージョンまたはレイヤー数と一致しません。");
            var imported = backup.Version == 2
                ? new Dictionary<int, MapAction>(backup.Actions ?? throw new InvalidDataException("機器操作の設定がありません。"))
                : new Dictionary<int, MapAction>(baselineRoutes);
            new BridgeSettings(KeyboardMap: imported).Validate();
            if (Online)
            {
                foreach (int old in imported.Keys.Where(k => MapSignals.IsPrivate(k) &&
                    k >= MapSignals.Private + privateCapacity).ToArray())
                {
                    int replacement = MapSignals.Allocate(imported, imported[old],
                        RouteCandidates(),
                        backup.Layers.SelectMany(row => row).Select(k => (int)k), imported.Keys);
                    foreach (var row in backup.Layers)
                        for (int i = 0; i < row.Length; i++) if (row[i] == old) row[i] = (ushort)replacement;
                    imported.Remove(old);
                }
            }
            if (!ConfirmDiscard()) return;
            routes = imported;
            if (!Online) baselineRoutes = new(imported);
            if (!Online) original = new("", backup.Protocol, Copy(backup.Layers));
            edited = Copy(backup.Layers);
            ResetControls();
            status.Text = Online ? "JSON を読み込みました。内容を確認して「本体に保存」を押してください。" : "JSON を開きました。本体へ適用するには、接続後にもう一度 JSON を読み込んでください。";
        }
        catch (Exception ex) { status.Text = ex.Message; }
    }

    private void ImportVial(string json)
    {
        var backup = JsonSerializer.Deserialize<VialBackup>(json);
        if (original.Vial is not { } identity || backup is not { Version: 1 or 2, Layers: not null } ||
            backup.Keyboard != model.UsbId || backup.ViaProtocol != original.Protocol || backup.Device != identity ||
            backup.Layers.Length != original.Layers.Length || backup.Layers.Any(row => row?.Length != caps.Length))
            throw new InvalidDataException("バックアップのキーマップが、読み込んだ本体の配列と一致しません。");
        if (backup.Version == 2 && (backup.TapDances == null || backup.TapDances.Length != editedTapDances.Length))
            throw new InvalidDataException("バックアップのタップダンス枠数が、読み込んだ本体と一致しません。");
        if (!ConfirmDiscard()) return;
        edited = Copy(backup.Layers);
        editedTapDances = (backup.Version == 2 ? backup.TapDances : original.TapDances)?.ToArray() ?? [];
        ResetControls();
        status.Text = "JSON を読み込みました。内容を確認して「本体に保存」を押してください。";
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            ledTimer?.Dispose();
            tips.Dispose();
        }
        base.Dispose(disposing);
        if (disposing)
            foreach (var font in keyFonts) font.Dispose();
    }
}
