namespace G600Studio;

internal sealed class GamepadService : IDisposable
{
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 16 };
    private readonly DeviceBridge bridge;
    private readonly GamepadOutput output = new();
    private readonly PadMapper mapper = new();
    private GamepadSettings settings = new(null, []);
    private long nextDiscovery;
    private bool editing, recovering, discovering, disposed;
    private int? desktopLayer;
    private GamepadDevice? active;
    private PadControl[] controls = [];
    public IReadOnlyList<GamepadDevice> Devices { get; private set; } = [];
    public string? ActiveId => settings.Active;
    public bool Enabled => settings.Active is { } id && Profile(id) is { Enabled: true, HasBindings: true };
    public string Status { get; private set; } = "";
    public event Action? DevicesChanged;
    public event Action<GamepadDevice, PadSample?>? Sampled;

    public GamepadService(DeviceBridge bridge)
    {
        this.bridge = bridge;
        try { settings = GamepadSettings.Load(); }
        catch (Exception e) { Status = e.Message; }
        timer.Tick += (_, _) => Tick();
        UpdateTimer();
    }

    public GamepadProfile Profile(string id) => settings.Profiles.GetValueOrDefault(id) ?? GamepadProfile.Empty();

    public void SetDesktopLayer(int? layer)
    {
        if (desktopLayer == layer) return;
        Clear();
        desktopLayer = layer;
        UpdateTimer();
    }

    public void Save(string id, GamepadProfile profile)
    {
        var next = new GamepadSettings(profile.Enabled ? id : settings.Active == id ? null : settings.Active,
            new Dictionary<string, GamepadProfile>(settings.Profiles) { [id] = profile });
        // At most one controller emits actions. Keep the other controller's map for later.
        if (profile.Enabled && settings.Active is { } old && old != id)
            next.Profiles[old] = Profile(old) with { Enabled = false };
        next.Save();
        Clear();
        settings = next;
        Status = "";
        UpdateTimer();
    }

    public void Edit(bool value)
    {
        editing = value;
        Clear();
        if (editing && Environment.TickCount64 >= nextDiscovery) _ = RefreshDevices();
        UpdateTimer();
    }

    public async Task RefreshDevices()
    {
        if (discovering || disposed) return;
        discovering = true;
        GamepadDevice[] found;
        try { found = await Task.Run(() => GamepadDevice.Discover().ToArray()); }
        catch (Exception e) { Status = e.Message; return; }
        finally
        {
            nextDiscovery = Environment.TickCount64 + 1000;
            discovering = false;
        }
        if (disposed) return;
        if (found.Select(d => d.ProfileId).SequenceEqual(Devices.Select(d => d.ProfileId))) return;
        Devices = found;
        DevicesChanged?.Invoke();
    }

    private void UpdateTimer() => timer.Enabled = editing || (Enabled && desktopLayer != -1) || recovering;

    private void Tick()
    {
        if (recovering)
        {
            output.ReleaseAll();
            recovering = output.Pending;
            UpdateTimer();
        }
        if (Environment.TickCount64 >= nextDiscovery) _ = RefreshDevices();
        if (editing)
        {
            foreach (var pad in Devices) Sampled?.Invoke(pad, pad.Read());
            return;
        }
        var device = Enabled && desktopLayer != -1 ? Devices.FirstOrDefault(d => d.ProfileId == settings.Active) : null;
        if (active != device)
        {
            Clear();
            active = device;
            controls = device?.Controls().ToArray() ?? [];
        }
        if (device == null) return;
        var sample = device.Read();
        if (sample == null) { Clear(); return; }
        if (recovering) return;
        var profile = Profile(device.ProfileId);
        try
        {
            mapper.Update(profile, controls, sample, Change, desktopLayer ?? 0);
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            Clear();
            Status = e.Message;
        }
    }

    private void Change(int id, PadAction action, bool down)
    {
        if (action.DeviceAction is { } target) bridge.GamepadHold(id, target, down);
        else output.Change(action, down);
    }

    private void Clear()
    {
        mapper.Reset((id, action, down) =>
        {
            if (action.DeviceAction is { } target) bridge.GamepadHold(id, target, down);
        });
        output.ReleaseAll();
        recovering = output.Pending;
        controls = [];
        active = null;
    }

    public void Dispose()
    {
        disposed = true;
        timer.Dispose();
        Clear();
    }
}
