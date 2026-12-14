namespace G600Studio;

internal sealed partial class ErgoPage
{
    private VialTapDance[] editedTapDances = [];
    private TapDanceAction? tapDanceAction;
    private ushort commonTapDanceTerm;

    private int PendingTapDances => editedTapDances.Where((entry, index) => entry != original.TapDances![index]).Count();
    private TapDanceAction CurrentTapDanceAction => tapDanceAction ?? TapDanceAction.Tap;
    private bool? NativeTapHoldFormat => editedTapDances.Length > 0 && original.Vial is { } vial ? vial.Protocol >= 6 : null;
    private string TapDanceViewName => tapDanceModeButtons.First(mode => mode.Action == tapDanceAction).Button.Text;

    private void ResetTapDanceDraft()
    {
        tapDanceAction = null;
        commonTapDanceTerm = TapDanceKeymap.CommonTerm(edited, editedTapDances);
    }

    private void SelectTapDanceAction(TapDanceAction? action)
    {
        if (busy || editedTapDances.Length == 0 || tapDanceAction == action) return;
        tapDanceAction = action;
        ResetGestureChoices();
        PopulateChoices();
        if (selectedKeys.Count == 1) SelectAssignedLayerCommand(selectedKeys.Single());
        status.Text = "";
        RefreshBoard();
    }

    private void ResetGestureChoices()
    {
        gestures.DataSource = tapDanceAction == null ? catalog.Gestures :
            catalog.Gestures.Where(gesture => !gesture.Name.StartsWith("長押し")).ToArray();
        gestures.SelectedIndex = 0;
        gestureCaption.Text = tapDanceAction == null ? "修飾キー・長押し" : "修飾キー";
    }

    private void SetCommonTapDanceTerm(ushort term)
    {
        if (busy || editedTapDances.Length == 0 || commonTapDanceTerm == term) return;
        commonTapDanceTerm = term;
        TapDanceKeymap.SetCommonTerm(editedTapDances, term);
        ReportMapEdit();
    }

    private ushort KeyCodeInView(int index) => KeyCodeInView(new KeyMapSlot(Layer, index));

    private ushort KeyCodeInView(KeyMapSlot slot) =>
        TapDanceKeymap.ActionCode(edited[slot.Layer][slot.Key], editedTapDances, CurrentTapDanceAction, NativeTapHoldFormat);

    private string KeyNameInView(ushort code) => tapDanceAction != null && code == 0 ? "設定なし" : KeyName(code);

    private bool KeyChangedInView(int index)
    {
        if (original.TapDances is not { Length: > 0 } baseline) return ChangedAt(Layer, index);
        ushort originalCode = original.Layers[Layer][index];
        bool currentIsDance = TapDanceKeymap.IsAssigned(edited[Layer][index], editedTapDances);
        ushort originalAction = originalCode == 1 && CurrentTapDanceAction == TapDanceAction.Tap &&
            currentIsDance
            ? TapDanceKeymap.BaseTap(edited, editedTapDances, index, NativeTapHoldFormat)
            : TapDanceKeymap.ActionCode(originalCode, baseline, CurrentTapDanceAction, NativeTapHoldFormat);
        return originalAction != KeyCodeInView(index);
    }

    private bool UseTapDanceEditing(IReadOnlySet<int> targets) => tapDanceAction != null ||
        targets.Any(index => HasPressActions(edited[Layer][index], editedTapDances));

    private bool HasPressActions(ushort code, VialTapDance[] definitions) =>
        TapDanceKeymap.IsAssigned(code, definitions) || IsNativeTapHold(code);

    private bool IsNativeTapHold(ushort code) => NativeTapHoldFormat is bool modern &&
        TapDanceKeymap.TryDecodeTapHold(code, modern, out _, out _);

    private bool AssignTapDanceAction(ushort code, IReadOnlySet<int> targets)
    {
        if (tapDanceAction != null && code == 1)
        {
            status.Text = "透過は「通常」で設定できます。";
            return false;
        }
        if (IsNativeTapHold(code))
        {
            status.Text = "タップ・長押しの組み合わせは「通常」で割り当てます。押し方ごとに設定する場合は個別の動作を選んでください。";
            return false;
        }
        try
        {
            return TapDanceKeymap.Assign(edited, editedTapDances, Layer, targets, CurrentTapDanceAction, code,
                commonTapDanceTerm, NativeTapHoldFormat, original);
        }
        catch (InvalidOperationException ex) { status.Text = ex.Message; return false; }
    }

    private bool RestoreTapDanceKeys()
    {
        if (original.TapDances is not { Length: > 0 } baseline) return false;
        if (!UseTapDanceEditing(selectedKeys) &&
            !selectedKeys.Any(index => HasPressActions(original.Layers[Layer][index], baseline))) return false;
        try
        {
            if (TapDanceKeymap.Restore(edited, editedTapDances, original.Layers, baseline, Layer, selectedKeys,
                CurrentTapDanceAction, commonTapDanceTerm, NativeTapHoldFormat))
                ReportMapEdit();
        }
        catch (InvalidOperationException ex) { status.Text = ex.Message; }
        return true;
    }
}
