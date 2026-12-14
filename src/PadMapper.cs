namespace G600Studio;

internal sealed class PadMapper
{
    private readonly PadGate gate = new();
    private readonly HashSet<int> down = [];
    private readonly Dictionary<int, PadAction> held = [];
    private readonly List<(int Index, int Layer)> temporaryLayers = [];
    private readonly List<int> pressed = [];
    private int? toggledLayer;
    private int baseLayer;

    internal int ActiveLayer => temporaryLayers.Count == 0 ? toggledLayer ?? baseLayer : temporaryLayers[^1].Layer;

    internal void Update(GamepadProfile profile, IReadOnlyList<PadControl> controls, PadSample sample,
        Action<int, PadAction, bool> change, int profileLayer = 0)
    {
        baseLayer = profileLayer;
        pressed.Clear();
        double threshold = profile.Threshold / 100d;
        for (int i = 0; i < controls.Count; i++)
        {
            string control = controls[i].Id;
            if (gate.Read(control, GamepadDevice.Level(sample, control), threshold))
            {
                if (down.Add(i)) pressed.Add(i);
            }
            else if (down.Remove(i) && held.Remove(i, out var action))
            {
                if (action.Type == PadActionType.LayerHold) temporaryLayers.RemoveAll(layer => layer.Index == i);
                else if (!action.SwitchesLayer) change(i, action, false);
            }
        }

        // Resolve switches against the same layer, then resolve new outputs after switching.
        int layerBeforePresses = ActiveLayer;
        foreach (int i in pressed)
        {
            var action = profile.Resolve(layerBeforePresses, controls[i].Id);
            if (action?.SwitchesLayer != true) continue;
            held[i] = action;
            if (action.Type == PadActionType.LayerHold) temporaryLayers.Add((i, action.Code));
            else toggledLayer = toggledLayer == action.Code ? null : action.Code;
        }

        int layer = ActiveLayer;
        foreach (int i in pressed)
        {
            if (held.ContainsKey(i)) continue;
            var action = profile.Resolve(layer, controls[i].Id);
            if (action == null || action.SwitchesLayer || action.Type == PadActionType.Disabled) continue;
            change(i, action, true);
            held[i] = action;
        }
    }

    internal void Reset(Action<int, PadAction, bool> release)
    {
        foreach (var (index, action) in held)
            if (!action.SwitchesLayer) release(index, action, false);
        held.Clear();
        down.Clear();
        gate.Reset();
        temporaryLayers.Clear();
        toggledLayer = null;
        baseLayer = 0;
    }
}
