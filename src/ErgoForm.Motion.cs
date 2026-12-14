namespace G600Studio;

internal sealed partial class ErgoPage
{
    private async Task EditLayerMotion()
    {
        if (busy || !Online) return;
        if (!original.HasTrackballMotion)
        {
            status.Text = "上下左右のボール動作を使うには、同梱ファームウェアに更新して本体を再読み込みしてください。";
            return;
        }

        byte layer = (byte)Layer;
        TrackballMotionProfile? before = null;
        await RunIo($"L{layer} のボール動作を読み込み中…", async () =>
        {
            using var device = ErgoDevice.Open(model);
            before = await device.ReadLayerMotion(original, layer);
            status.Text = "";
        });
        if (before == null) return;

        using var dialog = new Form
        {
            Text = $"L{layer} のボール動作", AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent,
            ShowInTaskbar = false, MinimizeBox = false, MaximizeBox = false, BackColor = Surface, ForeColor = Ink, Font = Font
        };
        var content = new FlowLayoutPanel
        {
            AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false,
            Padding = new Padding(16), Dock = DockStyle.Fill
        };
        var mode = Selector(250);
        mode.AccessibleName = "ボール動作";
        mode.Items.AddRange(["通常", "自動切替を抑止", "方向別にキー入力"]);
        mode.SelectedIndex = (int)before.Mode;
        content.Controls.Add(mode);

        var guidance = Caption("", 10);
        content.Controls.Add(guidance);
        var fields = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, Margin = Padding.Empty };
        fields.ColumnStyles.Add(new(SizeType.AutoSize));
        fields.ColumnStyles.Add(new(SizeType.AutoSize));
        content.Controls.Add(fields);
        (string Label, byte Key)[] directions = [("↑ 上", before.Up), ("↓ 下", before.Down),
            ("← 左", before.Left), ("→ 右", before.Right)];
        var entries = new KeyChoice[] { new(0, "割り当てなし", "KC_NO", "") }
            .Concat(catalog.Choices.Where(choice => choice.Code != 0 && TrackballMotionProfile.IsAssignableKey(choice.Code)))
            .DistinctBy(choice => choice.Code).ToArray();
        var inputs = new ComboBox[directions.Length];
        for (int i = 0; i < directions.Length; i++)
        {
            var (direction, key) = directions[i];
            var input = inputs[i] = Selector(185);
            input.AccessibleName = direction;
            input.DisplayMember = nameof(KeyChoice.Display);
            input.Items.AddRange(entries);
            var selected = entries.FirstOrDefault(choice => choice.Code == key);
            if (selected == null)
            {
                var label = $"0x{key:X2}";
                selected = new KeyChoice(key, label, label, "");
                input.Items.Add(selected);
            }
            input.SelectedItem = selected;
            fields.Controls.Add(Caption(direction, 10), 0, i);
            fields.Controls.Add(input, 1, i);
        }

        var distance = Widgets.Number(80, TrackballMotionProfile.MinDistance, TrackballMotionProfile.MaxDistance,
            before.Distance, "反応距離");
        var repeat = new CheckBox { Text = "転がしている間は連続入力する", AutoSize = true, Checked = before.Repeat };
        int tuningRow = directions.Length;
        fields.Controls.Add(Caption("反応距離（小さいほど敏感）", 10), 0, tuningRow);
        fields.Controls.Add(distance, 1, tuningRow);
        fields.Controls.Add(repeat, 0, tuningRow + 1);
        fields.SetColumnSpan(repeat, 2);
        if (!original.HasTrackballMotionTuning)
        {
            distance.Enabled = repeat.Enabled = false;
            var update = Caption("反応距離と連続入力はファームウェア更新後に設定できます。", 9);
            fields.Controls.Add(update, 0, tuningRow + 2);
            fields.SetColumnSpan(update, 2);
        }

        void RefreshMode()
        {
            fields.Enabled = mode.SelectedIndex == (int)TrackballMotionMode.DirectionKeys;
            guidance.Text = mode.SelectedIndex switch
            {
                (int)TrackballMotionMode.BlockAuto => "カーソルやスクロールは通常どおり動きます。",
                (int)TrackballMotionMode.DirectionKeys => "方向キー入力中はポインター移動と自動切替を抑止します。",
                _ => "自動マウスレイヤーの共通設定に従います。"
            };
        }
        mode.SelectedIndexChanged += (_, _) => RefreshMode();
        RefreshMode();

        var applySettings = ActionButton("本体に保存");
        applySettings.DialogResult = DialogResult.OK;
        var cancel = ActionButton("キャンセル");
        cancel.DialogResult = DialogResult.Cancel;
        var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        buttons.Controls.AddRange([applySettings, cancel]);
        content.Controls.Add(buttons);
        dialog.Controls.Add(content);
        dialog.AcceptButton = applySettings;
        dialog.CancelButton = cancel;
        if (dialog.ShowDialog(this) != DialogResult.OK) return;

        byte AssignedKey(int index) => (byte)((KeyChoice)inputs[index].SelectedItem!).Code;
        var next = before with
        {
            Mode = (TrackballMotionMode)mode.SelectedIndex,
            Up = AssignedKey(0), Down = AssignedKey(1), Left = AssignedKey(2), Right = AssignedKey(3),
            Distance = (byte)distance.Value, Repeat = repeat.Checked
        };
        if (before == next) return;
        await RunIo($"L{layer} のボール動作を保存中…", async () =>
        {
            using var device = ErgoDevice.Open(model);
            await device.SaveLayerMotion(original, layer, before, next);
            status.Text = $"L{layer} のボール動作を本体に保存し、読み戻して確認しました。";
        });
    }
}
