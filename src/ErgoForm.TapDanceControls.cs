namespace G600Studio;

internal sealed partial class ErgoPage
{
    private readonly List<(Button Button, TapDanceAction? Action)> tapDanceModeButtons = [];
    private FlowLayoutPanel? tapDanceControls, tapDanceTiming;
    private NumericUpDown? tapDanceTermInput;
    private bool refreshingTapDanceTerm;

    private void SetupTapDanceControls(Panel mapArea)
    {
        tapDanceControls = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = Padding.Empty,
            WrapContents = true, BackColor = Canvas, Padding = new Padding(0, 1, 0, 3),
            AccessibleName = "タップダンスの動作", Visible = false
        };
        tapDanceControls.Controls.Add(Caption("動作", 9));
        (TapDanceAction? Action, string Text)[] modes =
        [
            (null, "通常"), (TapDanceAction.Hold, "長押し"),
            (TapDanceAction.DoubleTap, "2回押し"), (TapDanceAction.TapHold, "1回押し→長押し")
        ];
        foreach (var (action, text) in modes)
        {
            var button = ActionButton(text);
            button.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            button.Margin = new Padding(2, 2, 2, 0);
            button.Click += (_, _) => SelectTapDanceAction(action);
            tapDanceModeButtons.Add((button, action));
            tapDanceControls.Controls.Add(button);
        }

        tapDanceTiming = new FlowLayoutPanel
        {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false,
            Margin = new Padding(8, 1, 0, 0)
        };
        tapDanceTiming.Controls.Add(Caption("共通の判定時間 (ms)", 9));
        var input = tapDanceTermInput = Widgets.Number(78, 0, ushort.MaxValue, label: "タップダンス共通の判定時間 (ms)");
        tips.SetToolTip(input, "タップダンス全体の判定時間です。通常のタップ・長押しには本体の判定時間が適用されます。");
        input.ValueChanged += (_, _) =>
        {
            if (!refreshingTapDanceTerm) SetCommonTapDanceTerm((ushort)input.Value);
        };
        tapDanceTiming.Controls.Add(input);
        tapDanceControls.Controls.Add(tapDanceTiming);

        var layerControls = new TableLayoutPanel
        {
            Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1, RowCount = 2, Margin = Padding.Empty, BackColor = Canvas
        };
        layerControls.ColumnStyles.Add(new(SizeType.Percent, 100));
        layerControls.RowStyles.Add(new(SizeType.AutoSize));
        layerControls.RowStyles.Add(new(SizeType.AutoSize));
        dragLayers.Dock = DockStyle.Fill;
        dragLayers.Margin = Padding.Empty;
        layerControls.Controls.Add(dragLayers, 0, 0);
        layerControls.Controls.Add(tapDanceControls, 0, 1);
        mapArea.Controls.Add(layerControls);
        layerControls.SendToBack();
    }

    private void RefreshTapDanceControls()
    {
        if (tapDanceControls == null || tapDanceTiming == null || tapDanceTermInput == null) return;
        tapDanceControls.Visible = editedTapDances.Length > 0;
        if (editedTapDances.Length == 0) return;

        foreach (var (button, action) in tapDanceModeButtons)
        {
            bool current = action == tapDanceAction;
            Widgets.Highlight(button, current);
            button.AccessibleDescription = current ? "選択中" : null;
        }

        tapDanceTiming.Visible = tapDanceAction != null;
        refreshingTapDanceTerm = true;
        tapDanceTermInput.Value = commonTapDanceTerm;
        refreshingTapDanceTerm = false;
    }
}
