namespace G600Studio;

internal sealed partial class ErgoPage
{
    private const string MapDragFormat = "DeviceHub.KeyboardAssignment";
    private static readonly Color DropOutline = Color.FromArgb(144, 183, 255);
    private readonly FlowLayoutPanel dragLayers = new() {
        Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
        MinimumSize = new Size(0, 36), WrapContents = true,
        BackColor = Canvas, Padding = new Padding(0, 1, 0, 0)
    };
    private MapDrag? activeDrag;
    private int dropTarget = -1;

    private abstract record MapDrag;
    private sealed record ChoiceDrag(KeyChoice Choice, KeyGesture Gesture) : MapDrag;
    private sealed record RawCodeDrag(ushort Code) : MapDrag;
    private sealed record KeyDrag(KeyMapSlot Source) : MapDrag;
    private sealed record SelectionCopyDrag(KeyMapSlot Source) : MapDrag;

    private void SetupMapDrag(Panel mapArea, Button applyRaw)
    {
        mapArea.Controls.Add(dragLayers);
        TrackDrag(choices, point => ChoiceFor(choices.At(point)));
        TrackDrag(apply, _ => ChoiceFor(choices.SelectedChoice));
        TrackDrag(applyRaw, _ => TryReadRawCode(out ushort code) ? new RawCodeDrag(code) : null);
        tips.SetToolTip(applyRaw, "入力した16進キーコードを、ボタンからキーまでドラッグできます。");
    }

    private ChoiceDrag? ChoiceFor(KeyChoice? choice) => choice != null && gestures.SelectedItem is KeyGesture gesture
        ? new(ResolveLayerCommand(choice), gesture) : null;

    private void RebuildDragLayers()
    {
        foreach (Control old in dragLayers.Controls.Cast<Control>().ToArray()) old.Dispose();
        dragLayers.Controls.Add(Caption("レイヤー", 9));
        for (int i = 0; i < original.Layers.Length; i++)
        {
            int layer = i;
            var tab = ActionButton($"L{layer}");
            tab.AllowDrop = true;
            tab.Margin = new Padding(2, 2, 2, 0);
            tab.Padding = new Padding(1, 0, 1, 0);
            tab.AccessibleName = $"Layer {layer}";
            tab.Click += (_, _) => SelectLayer(layer);
            tab.DragEnter += (_, e) => PreviewDragLayer(e, layer);
            tab.DragOver += (_, e) => PreviewDragLayer(e, layer);
            dragLayers.Controls.Add(tab);
        }
        tips.SetToolTip(dragLayers, "ドラッグ中に L0 などの上に重ねると、別のレイヤーに切り替わります。");
        RefreshDragLayers();
    }

    private void PreviewDragLayer(DragEventArgs e, int layer)
    {
        e.Effect = DragDropEffects.None;
        if (IsMapDrag(e)) SelectLayer(layer);
    }

    private void SelectLayer(int layer)
    {
        if (Layer == layer) return;
        Layer = layer;
        lighting?.FollowMapLayer(layer);
        dropTarget = -1;
        RefreshDragLayers();
        if (activeDrag == null && selectedKeys.Count == 1) SelectAssignedLayerCommand(selectedKeys.Single());
        RefreshBoard();
    }

    private void RefreshDragLayers()
    {
        int layer = 0;
        foreach (var tab in dragLayers.Controls.OfType<Button>())
        {
            Widgets.Highlight(tab, layer++ == Layer);
        }
    }

    private void EnableKeyDrag(Button key, int index)
    {
        TrackDrag(key, _ => PickKeyDrag(new(Layer, index), ModifierKeys));
        key.AllowDrop = true;
        key.DragEnter += (_, e) => ShowDrop(e, index);
        key.DragOver += (_, e) => ShowDrop(e, index);
        key.DragLeave += (_, _) => HighlightDrop(-1);
        key.DragDrop += (_, e) => DropOnKey(e, index);
    }

    private MapDrag? PickKeyDrag(KeyMapSlot source, Keys modifiers)
    {
        if ((modifiers & Keys.Alt) != 0) return new SelectionCopyDrag(source);
        if (tapDanceAction != null || (modifiers & Keys.Control) != 0) return null;
        return new KeyDrag(source);
    }

    private void TrackDrag(Control source, Func<Point, MapDrag?> pick)
    {
        MapDrag? pressed = null;
        Rectangle deadZone = Rectangle.Empty;
        source.MouseDown += (_, e) =>
        {
            if (e.Button != MouseButtons.Left || !HasMap || busy) return;
            pressed = pick(e.Location);
            if (pressed == null) return;
            source.Capture = true;
            var size = SystemInformation.DragSize;
            deadZone = new(e.X - size.Width / 2, e.Y - size.Height / 2, size.Width, size.Height);
        };
        source.MouseUp += (_, _) => pressed = null;
        source.MouseCaptureChanged += (_, _) => { if (!source.Capture) pressed = null; };
        source.MouseMove += (_, e) =>
        {
            if (pressed == null || (e.Button & MouseButtons.Left) == 0 || deadZone.Contains(e.Location)) return;
            var drag = pressed;
            pressed = null;
            source.Capture = false;
            RunMapDrag(source, drag);
        };
    }

    private void RunMapDrag(Control source, MapDrag drag)
    {
        if (activeDrag != null || busy) return;
        int priorLayer = Layer;
        activeDrag = drag;
        tips.Hide(source);
        var effect = DragDropEffects.None;
        try
        {
            effect = source.DoDragDrop(new DataObject(MapDragFormat, "keyboard assignment"),
                DragDropEffects.Copy | DragDropEffects.Move);
        }
        finally
        {
            activeDrag = null;
            if (effect == DragDropEffects.None) SelectLayer(priorLayer);
            HighlightDrop(-1);
            RefreshBoard();
        }
    }

    private bool IsMapDrag(DragEventArgs e) => !busy && activeDrag != null &&
        e.Data?.GetDataPresent(MapDragFormat, autoConvert: false) == true;

    private DragDropEffects GetDropEffect(DragEventArgs e, KeyMapSlot destination)
    {
        if (!IsMapDrag(e)) return DragDropEffects.None;
        if (activeDrag is SelectionCopyDrag)
            return selectedKeys.Contains(destination.Key) ? DragDropEffects.Copy : DragDropEffects.None;
        if (activeDrag is not KeyDrag key) return DragDropEffects.Copy;
        if (key.Source == destination) return DragDropEffects.None;
        const int controlPressed = 8; // MK_CONTROL in the Windows drop key state.
        return (e.KeyState & controlPressed) != 0 ? DragDropEffects.Copy : DragDropEffects.Move;
    }

    private void ShowDrop(DragEventArgs e, int index)
    {
        e.Effect = GetDropEffect(e, new(Layer, index));
        HighlightDrop(e.Effect == DragDropEffects.None ? -1 : index);
    }

    private void HighlightDrop(int index)
    {
        if (dropTarget == index) return;
        dropTarget = index;
        RefreshBoard();
    }

    private bool IsDropHighlighted(int index) => index == dropTarget ||
        (activeDrag is ChoiceDrag or RawCodeDrag or SelectionCopyDrag &&
            selectedKeys.Contains(dropTarget) && selectedKeys.Contains(index));

    private void DropOnKey(DragEventArgs e, int index)
    {
        var destination = new KeyMapSlot(Layer, index);
        var effect = GetDropEffect(e, destination);
        e.Effect = DragDropEffects.None;
        if (effect == DragDropEffects.None) return;

        var targets = selectedKeys.Contains(index) ? selectedKeys : new HashSet<int> { index };
        bool applied = activeDrag switch
        {
            ChoiceDrag choice => AssignChoice(choice.Choice, choice.Gesture, targets),
            RawCodeDrag rawCode => SetOrdinaryKey(rawCode.Code, targets),
            KeyDrag key => TransferMapKey(key.Source, destination, copy: effect == DragDropEffects.Copy),
            SelectionCopyDrag key => CopyKeyToSelection(key.Source),
            _ => false
        };
        if (!applied) return;
        if (activeDrag is KeyDrag || !selectedKeys.Contains(index)) SelectOnlyKey(index);
        ReportMapEdit();
        if (activeDrag is KeyDrag or SelectionCopyDrag)
        {
            string action = activeDrag is SelectionCopyDrag ? "選択キーにコピー" :
                effect == DragDropEffects.Copy ? "コピー" : "入れ替え";
            status.Text = Online ? $"{action}しました。「本体に保存」で反映します。" : $"{action}しました。JSON に保存できます。";
        }
        e.Effect = effect;
    }

    private bool TransferMapKey(KeyMapSlot source, KeyMapSlot destination, bool copy)
    {
        if (!copy) return source.TransferTo(edited, destination, copy: false);
        try { return TapDanceKeymap.Copy(edited, editedTapDances, source, destination); }
        catch (InvalidOperationException ex) { status.Text = ex.Message; return false; }
    }

    private bool CopyKeyToSelection(KeyMapSlot source)
    {
        if (tapDanceAction != null) return AssignTapDanceAction(KeyCodeInView(source), selectedKeys);
        try { return TapDanceKeymap.CopyToSelection(edited, editedTapDances, source, Layer, selectedKeys); }
        catch (InvalidOperationException ex) { status.Text = ex.Message; return false; }
    }
}
