using System.Collections.Concurrent;

namespace G600Studio;

internal sealed class DeviceBridge : IDisposable
{
    private readonly BlockingCollection<Action> queue = new();
    private readonly Thread worker;
    private readonly BridgeInput input;
    private Dictionary<int, MapAction> mouseRoutes = [], keyboardRoutes = [];
    private readonly List<(int Id, MapAction Action)> mouseHeld = [], keyboardHeld = [];
    private MapAction? mouseAction, keyboardAction;
    private MapAction? desktopErgo, desktopMouse;
    private int desktopBall;
    private int desktopRevision;
    private bool ballActive, retryMouse;
    private long nextBall, nextMouse;
    private volatile string ballError = "", ergoError = "", mouseError = "";
    public string ProfileStatus => string.Join("  ", new[] { mouseError, ergoError, ballError }.Where(s => s.Length > 0));
    public BridgeSettings Settings { get; private set; } = new();
    public HashSet<int> ReservedSignals { get; set; } = [];
    public event Action? RoutesChanged;
    private volatile string status = "待機中";
    public string Status => status;
    private int paused;
    private int privateMask;
    private ErgoDevice? ergo;
    private int layerCount;
    private long nextPoll, nextRenew, nextRestore;
    private readonly MouseOverride mouseOverride = new(G600Device.Open);
    private bool restoring;


    public DeviceBridge()
    {
        input = new BridgeInput((mouse, code, down) => queue.Add(() => Key(mouse, code, down)));
        worker = new Thread(Loop) { IsBackground = true, Name = "Device link" };
        worker.Start();
        try { Configure(BridgeSettings.Load(), false); }
        catch (Exception e) { status = e.Message; }
    }

    public void Configure(BridgeSettings value, bool save = true)
    {
        value.Validate();
        input.Configure(value);
        try { if (save) value.Save(); }
        catch { input.Configure(Settings); throw; }
        Settings = value;
        RoutesChanged?.Invoke();
        queue.Add(() => {
            Reset();
            mouseRoutes = value.Routes(true);
            keyboardRoutes = value.Routes(false);
            nextPoll = 0;
            if (!restoring) status = value.Enabled ? "待機中" : "連携はオフです。";
        });
    }

    public void SaveRoutes(bool mouse, Dictionary<int, MapAction> routes)
    {
        var old = Settings.Routes(mouse);
        if (old.Count == routes.Count && !MapSignals.Different(old, routes, old.Keys)) return;
        Configure(Settings.WithRoutes(mouse, routes));
    }

    public async Task WhileEditing(Func<Task> edit)
    {
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        queue.Add(() => { try { if (++paused == 1) Reset(); } finally { ready.SetResult(); } });
        await ready.Task;
        try { await edit(); }
        finally { queue.Add(() => { paused--; nextPoll = 0; }); }
    }

    private void Loop()
    {
        while (!queue.IsCompleted)
        {
            try
            {
                bool periodic = restoring || mouseAction != null || PrivateKey || retryMouse || desktopBall > 0 || ballActive;
                int wait = paused == 0 && periodic ? 30 : Timeout.Infinite;
                if (queue.TryTake(out var task, wait)) task();
                if (paused == 0 && !queue.IsCompleted) Tick();
            }
            catch (Exception e) { status = e.Message; }
        }
        Reset();
        if (ballActive) UpdateBall(0);
    }

    private bool PrivateKey => keyboardRoutes.Keys.Any(MapSignals.IsPrivate);
    private void Tick()
    {
        UpdateTargets();
        long now = Environment.TickCount64;
        if (retryMouse && now >= nextMouse) SelectMouse();
        if ((desktopBall > 0 || ballActive) && now >= nextBall) UpdateBall(desktopBall);
        if (restoring && now >= nextRestore)
        {
            RestoreMouse();
            if (!restoring && keyboardAction != null) SelectMouse();
        }
        if (mouseAction != null && now >= nextRenew) SetLayer();
        if (PrivateKey && now >= nextPoll)
        {
            nextPoll = now + 35;
            try
            {
                var device = OpenErgo();
                device.LinkCommand(0).GetAwaiter().GetResult();
                UpdatePrivate(device.PrivateMask);
            }
            catch (Exception e)
            {
                CloseErgo();
                UpdatePrivate(0);
                nextPoll = Environment.TickCount64 + 2000;
                status = e.Message;
            }
        }
    }

    private ErgoDevice OpenErgo()
    {
        if (ergo != null) return ergo;
        ergo = ErgoDevice.Open();
        try { layerCount = ergo.LinkCommand(0).GetAwaiter().GetResult().Layers; }
        catch { CloseErgo(); throw; }
        return ergo;
    }

    private void CloseErgo() { ergo?.Dispose(); ergo = null; }

    private void UpdatePrivate(int mask)
    {
        for (int i = 0; i < MapSignals.PrivateCount; i++)
            if (((mask ^ privateMask) & (1 << i)) != 0)
                Key(false, MapSignals.Private + i, (mask & (1 << i)) != 0);
        privateMask = mask;
    }

    private void Key(bool mouse, int code, bool down)
    {
        var routes = mouse ? mouseRoutes : keyboardRoutes;
        if (routes.TryGetValue(code, out var action)) Hold(code, action, down);
    }

    public void GamepadHold(int control, MapAction action, bool down) =>
        queue.Add(() => Hold(-1 - control, action, down));

    public void SetDesktop(int mode, int ergoLayer, int? rgb, int ballLayer)
    {
        int revision = Interlocked.Increment(ref desktopRevision);
        queue.Add(() =>
        {
            if (revision != Volatile.Read(ref desktopRevision)) return;
            desktopMouse = mode == 0 ? null : new(MapOperation.Mode, mode);
            desktopErgo = ergoLayer == 0 ? null : new(MapOperation.Layer, ergoLayer, rgb);
            if (desktopBall != ballLayer)
            {
                desktopBall = ballLayer;
                nextBall = 0;
                ballError = "";
            }
        });
    }

    private void Hold(int code, MapAction action, bool down)
    {
        if (paused != 0) return;
        bool mouse = action.Operation == MapOperation.Layer;
        var held = mouse ? mouseHeld : keyboardHeld;
        int match = held.FindIndex(x => x.Id == code);
        if (down)
        {
            if (match >= 0) return;
            held.Add((code, action));
        }
        else
        {
            if (match < 0) return;
            held.RemoveAt(match);
        }
        UpdateTargets();
    }

    private void UpdateTargets()
    {
        // Momentary links take precedence until their last button is released.
        var layer = mouseHeld.Count == 0 ? desktopErgo : mouseHeld[^1].Action;
        if (mouseAction != layer)
        {
            mouseAction = layer;
            ergoError = "";
            if (layer == null) ReleaseLayer();
            nextRenew = 0;
        }
        var mode = keyboardHeld.Count == 0 ? desktopMouse : keyboardHeld[^1].Action;
        if (keyboardAction != mode)
        {
            keyboardAction = mode;
            retryMouse = false;
            mouseError = "";
            if (!restoring && mode?.Operation == MapOperation.Mode && mouseOverride.Pending)
            {
                try
                {
                    if (mouseOverride.TrySwitchMode(mode.Number - 1))
                    {
                        status = mode.Caption;
                        return;
                    }
                }
                catch (Exception e) { status = mouseError = e.Message; }
            }
            RestoreMouse();
            if (mode != null && !restoring) SelectMouse();
        }
    }

    private void UpdateBall(int layer)
    {
        if (!ErgoDevice.TrackballIo.Wait(0)) return;
        try
        {
            using var device = ErgoDevice.Open(KeyboardModel.Trackball61);
            device.SetDesktopLayer((byte)layer).GetAwaiter().GetResult();
            ballActive = layer > 0;
            ballError = "";
            nextBall = Environment.TickCount64 + 500;
        }
        catch (Exception e)
        {
            ballActive = false; // The board expires a lost lease independently.
            ballError = layer == 0 ? "" : e.Message;
            nextBall = Environment.TickCount64 + 3000;
        }
        finally { ErgoDevice.TrackballIo.Release(); }
    }

    private void SetLayer()
    {
        try
        {
            var action = mouseAction!;
            var device = OpenErgo();
            if (action.Number >= layerCount) throw new IOException($"Ergo68 のレイヤーは 0～{layerCount - 1} です。");
            device.LinkCommand(1, (byte)action.Number, action.Rgb.HasValue, action.Rgb ?? 0).GetAwaiter().GetResult();
            nextRenew = Environment.TickCount64 + 400;
            ergoError = "";
            status = action.Caption;
        }
        catch (Exception e)
        {
            nextRenew = Environment.TickCount64 + 2500;
            ergoError = e.Message;
            CloseErgo();
            status = e.Message;
        }
    }

    private void ReleaseLayer()
    {
        try
        {
            if (ergo != null) ergo.LinkCommand(2).GetAwaiter().GetResult();
            status = "G600 → Ergo68   解除";
        }
        catch (Exception e) { status = e.Message; CloseErgo(); }
        finally { if (!PrivateKey) CloseErgo(); }
    }

    private void SelectMouse()
    {
        try
        {
            var action = keyboardAction!;
            mouseOverride.Press(action.Operation == MapOperation.Dpi, action.Number - 1);
            retryMouse = false;
            mouseError = "";
            status = action.Caption;
        }
        catch (Exception e)
        {
            status = mouseError = e.Message;
            restoring = mouseOverride.Pending;
            retryMouse = !restoring;
            nextMouse = nextRestore = Environment.TickCount64 + 2500;
        }
    }

    private void RestoreMouse()
    {
        if (!mouseOverride.Pending) return;
        try
        {
            mouseOverride.Release();
            restoring = false;
            mouseError = "";
            status = "Ergo68 → G600   解除";
        }
        catch (Exception e)
        {
            restoring = true;
            mouseError = e.Message;
            nextRestore = Environment.TickCount64 + 2000;
            status = e.Message;
        }
    }

    private void Reset()
    {
        if (mouseAction != null) ReleaseLayer();
        CloseErgo();
        mouseHeld.Clear();
        keyboardHeld.Clear();
        mouseAction = keyboardAction = null;
        retryMouse = false;
        privateMask = 0;
        RestoreMouse();
    }

    public void Dispose()
    {
        input.Dispose();
        queue.CompleteAdding();
        worker.Join();
        queue.Dispose();
    }
}
