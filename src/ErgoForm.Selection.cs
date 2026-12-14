namespace G600Studio;

internal sealed partial class ErgoPage
{
    private readonly HashSet<int> selectedKeys = [];

    private void SelectKey(int index)
    {
        PreviewKeyPress(index);
        if ((ModifierKeys & Keys.Control) == 0)
            SelectOnlyKey(index);
        else if (!selectedKeys.Add(index) && selectedKeys.Count > 1)
            selectedKeys.Remove(index);
        if (selectedKeys.Count == 1) SelectAssignedLayerCommand(selectedKeys.Single());
        RefreshSelection();
    }

    private void RefreshSelection()
    {
        RefreshKeyColors();
        RefreshKeySelection();
    }

    private void SelectOnlyKey(int index)
    {
        selectedKeys.Clear();
        selectedKeys.Add(index);
    }

    private void RefreshKeySelection()
    {
        undo.Text = selectedKeys.Count > 1 ? "選択キーを戻す" : "このキーを戻す";
        undo.Enabled = selectedKeys.Any(KeyChangedInView);
        string view = tapDanceAction == null ? $"L{Layer}" : $"L{Layer} · {TapDanceViewName}";
        if (selectedKeys.Count == 1)
        {
            int index = selectedKeys.Single();
            var key = original.Layout.Keys[index];
            selection.Text = $"{view}   行 {key.Row} · 列 {key.Column}     {KeyNameInView(KeyCodeInView(index))}";
        }
        else
        {
            selection.Text = selectedKeys.Count == 0 ? "" : $"{view}   {selectedKeys.Count} キーを選択";
        }
    }

    private static bool ChoiceAllowsGesture(KeyChoice key) => key.Code is >= 4 and <= 255;

    private bool AssignChoice(KeyChoice key, KeyGesture gesture, IReadOnlySet<int> targets)
    {
        if (targets.Count == 0) return false;
        if (key.Code >= 0)
            return SetOrdinaryKey((ushort)(key.Code | (ChoiceAllowsGesture(key) ? gesture.Prefix : 0)), targets);

        var action = MouseTarget(-key.Code);
        var candidates = RouteCandidates().ToArray();
        int code = candidates.FirstOrDefault(candidate =>
            (routes.ContainsKey(candidate) || privateCapacity == 0) &&
            targets.Any(index => edited[Layer][index] == candidate) && !OtherKeyUses(candidate, targets), -1);
        if (code < 0)
        {
            try
            {
                var occupied = original.Layers.Concat(edited).SelectMany(row => row).Select(keycode => (int)keycode);
                code = MapSignals.Allocate(routes, action, candidates, occupied, baselineRoutes.Keys);
            }
            catch (InvalidOperationException ex) { status.Text = ex.Message; return false; }
        }
        else routes[code] = action;

        SetKeys((ushort)code, targets);
        return true;
    }

    private IEnumerable<int> RouteCandidates() => Enumerable.Range(MapSignals.Private, privateCapacity)
        .Concat(Enumerable.Range(MapSignals.F13, 12).Reverse().Except(bridge.ReservedSignals));

    private bool OtherKeyUses(int code, IReadOnlySet<int> targets)
    {
        for (int l = 0; l < edited.Length; l++)
        for (int i = 0; i < edited[l].Length; i++)
        {
            if (l == Layer && targets.Contains(i)) continue;
            if (MapSignals.Emitted(edited[l][i]) == code || MapSignals.Emitted(original.Layers[l][i]) == code) return true;
        }
        return false;
    }

    private bool SetOrdinaryKey(ushort code, IReadOnlySet<int> targets)
    {
        if (targets.Count == 0) return false;
        if (UseTapDanceEditing(targets) && (tapDanceAction != null || !IsNativeTapHold(code)))
            return AssignTapDanceAction(code, targets);
        int signal = MapSignals.Emitted(code);
        if (routes.ContainsKey(signal))
        {
            if (OtherKeyUses(signal, targets))
            {
                status.Text = "この信号は他のキーの G600 操作で使用中です。";
                return false;
            }
            routes.Remove(signal);
        }
        SetKeys(code, targets);
        return true;
    }

    private void SetKeys(ushort code, IReadOnlySet<int> targets)
    {
        foreach (int index in targets) edited[Layer][index] = code;
    }

    private void RestoreSelectedKeys()
    {
        if (RestoreTapDanceKeys()) return;
        var restoredMap = Copy(edited);
        var restoredRoutes = new Dictionary<int, MapAction>(routes);
        var restoreCodes = selectedKeys.Select(index => original.Layers[Layer][index]).ToHashSet();
        try
        {
            foreach (ushort code in restoreCodes)
            {
                var originalRoute = baselineRoutes.GetValueOrDefault(code);
                var currentRoute = restoredRoutes.GetValueOrDefault(code);
                if (currentRoute == originalRoute) continue;
                if (currentRoute != null)
                {
                    var others = restoredMap.SelectMany((row, l) => row.Select((keycode, i) => (keycode, l, i)))
                        .Where(slot => slot.keycode == code && (slot.l != Layer || !selectedKeys.Contains(slot.i))).ToArray();
                    if (others.Length != 0)
                    {
                        var candidates = RouteCandidates().Where(candidate => !restoreCodes.Contains((ushort)candidate));
                        var occupied = original.Layers.Concat(restoredMap).SelectMany(row => row).Select(keycode => (int)keycode);
                        int replacement = MapSignals.Allocate(restoredRoutes, currentRoute, candidates, occupied, baselineRoutes.Keys);
                        foreach (var (_, l, i) in others) restoredMap[l][i] = (ushort)replacement;
                    }
                }
                if (originalRoute == null) restoredRoutes.Remove(code); else restoredRoutes[code] = originalRoute;
            }
        }
        catch (InvalidOperationException ex) { status.Text = ex.Message; return; }

        foreach (int index in selectedKeys) restoredMap[Layer][index] = original.Layers[Layer][index];
        edited = restoredMap;
        routes = restoredRoutes;
        ReportMapEdit();
        if (!HasUnsavedChanges) status.Text = "割り当てを読み込み時の状態に戻しました。";
    }
}
