using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace G600Studio;

internal sealed class DesktopService : IDisposable
{
    private readonly DeviceBridge bridge;
    private readonly GamepadService gamepad;
    private readonly DesktopInput input = new();
    private readonly GamepadOutput output = new();
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 120 };
    private readonly TrackballHud.SettingsPopup popup = new("Device Hub", center: true);
    private nint foreground;
    private uint foregroundPid;
    private string hotkeyError = "", error = "";
    private GestureStroke? stroke;
    private long started, due;
    private DesktopMacro? playing;
    private int step;
    private bool redraw;
    public DesktopProfiles Settings { get; private set; } = DesktopProfiles.Empty;
    public DesktopProfile? Current { get; private set; }
    public int? Pinned { get; private set; }
    public string Status => string.Join("　", new[] {
        Current == null ? "オフ" : $"{(Pinned.HasValue ? "固定" : "適用中")}　{Current.Name}",
        hotkeyError, error, bridge.ProfileStatus }.Where(s => s.Length > 0));

    public DesktopService(DeviceBridge bridge, GamepadService gamepad)
    {
        this.bridge = bridge;
        this.gamepad = gamepad;
        timer.Tick += (_, _) => Tick();
        input.ForegroundChanged += () => RefreshProfile(false);
        input.Pressed += Press;
        input.Moved += (dx, dy) =>
        {
            stroke?.Add(dx, dy);
            redraw = true;
        };
        try { Settings = DesktopProfiles.Load(); }
        catch (Exception e) { error = e.Message; }
        bridge.RoutesChanged += Rebind;
        ReserveKeys();
        RefreshProfile(true);
    }

    public void Save(DesktopProfiles settings, int? pin)
    {
        settings.Save();
        Settings = settings;
        Pinned = pin;
        ReserveKeys();
        error = "";
        RefreshProfile(true);
    }

    public void Pin(int? index)
    {
        Pinned = index;
        RefreshProfile(true);
    }

    private void RefreshProfile(bool force)
    {
        nint window = GetForegroundWindow();
        GetWindowThreadProcessId(window, out uint pid);
        if (!force && window == foreground && foregroundPid == pid) return;
        Cancel();
        foreground = window;
        if (!force && foregroundPid == pid) return;
        foregroundPid = pid;
        input.WatchForeground(Settings.Enabled);
        var next = Settings.Resolve(Settings.Enabled && Pinned == null ? Executable(pid) : "", Pinned);
        if (!force && next == Current) return;
        Current = next;
        gamepad.SetDesktopLayer(next?.PadLayer);
        bridge.SetDesktop(next?.MouseMode ?? 0, next?.ErgoLayer ?? 0, next?.ErgoColor, next?.BallLayer ?? 0);
        Rebind();
        popup.Dismiss();
        if (next != null && Settings.Notify) popup.ShowSettings([next.Name]);
        timer.Enabled = Settings.Enabled || output.Pending;
    }

    private void ReserveKeys() => bridge.ReservedSignals = Settings.Enabled
        ? Settings.Items.SelectMany(p => p.Hotkeys()).Select(key => MapSignals.F13 + key - 13).ToHashSet() : [];

    public bool LinkUses(int key)
    {
        int code = MapSignals.F13 + key - 13;
        return bridge.Settings.Routes(true).ContainsKey(code) || bridge.Settings.Routes(false).ContainsKey(code);
    }

    private void Rebind()
    {
        int[] wanted = Current?.Hotkeys().ToArray() ?? [];
        var reserved = wanted.Where(LinkUses).ToArray();
        hotkeyError = input.Configure(wanted.Except(reserved));
        foreach (int key in reserved)
            hotkeyError += $" F{key} は機器連携で使用中です。";
    }

    private void Press(int key)
    {
        RefreshProfile(false);
        if (Current == null || foregroundPid == Environment.ProcessId || foreground == 0 || stroke != null) return;
        Cancel();
        if (output.Pending) return;
        error = "";
        if (key == Current.GestureKey)
        {
            try
            {
                input.BeginStroke();
                stroke = new(Current.Distance);
                started = Environment.TickCount64;
                timer.Interval = 15;
                DrawGuide();
            }
            catch (Win32Exception e) { Cancel(); error = e.Message; }
        }
        else Play($"F{key}");
    }

    private void DrawGuide()
    {
        if (stroke == null || Current == null) return;
        var action = Current.Macros.FirstOrDefault(m => m.Trigger == stroke.Trigger);
        var lines = new List<string> { $"{stroke.Trigger}　{action?.Name ?? "未割り当て"}" };
        foreach (var macro in Current.Macros.Where(m => !m.Trigger.StartsWith('F') && m.Trigger != "タップ" &&
            m.Trigger.Length == stroke.Direction.Length + 1 && m.Trigger.StartsWith(stroke.Direction, StringComparison.Ordinal)))
            lines.Add($"{macro.Trigger}　{macro.Name}");
        popup.ShowSettings(lines, stroke);
        redraw = false;
    }

    private void Play(string trigger)
    {
        playing = Current?.Macros.FirstOrDefault(m => m.Trigger == trigger);
        if (playing == null) return;
        step = 0;
        timer.Interval = 15;
        Advance();
    }

    private void Advance()
    {
        if (playing == null) return;
        output.ReleaseAll();
        if (output.Pending) { Cancel(); return; }
        if (step == playing.Steps.Length) { Cancel(); return; }
        var next = playing.Steps[step++];
        try
        {
            if (next.Input != null) output.Change(next.Input, true);
            due = Environment.TickCount64 + next.Milliseconds;
        }
        catch (Win32Exception e)
        {
            Cancel();
            error = e.Message;
            popup.ShowSettings(["マクロを停止しました"]);
        }
    }

    private void Tick()
    {
        RefreshProfile(false);
        if ((stroke != null || playing != null) && Down(Keys.Escape)) { Cancel(); return; }
        if (stroke != null && Current != null)
        {
            if (Environment.TickCount64 - started >= 8000) { Cancel(); return; }
            if (!Down(Keys.F1 + (Current.GestureKey - 1)))
            {
                string trigger = stroke.Trigger;
                Cancel();
                Play(trigger);
            }
            else if (redraw) DrawGuide();
        }
        else if (playing != null)
        {
            if (Environment.TickCount64 >= due) Advance();
        }
        else if (output.Pending)
        {
            output.ReleaseAll();
            timer.Enabled = Settings.Enabled || output.Pending;
        }
    }

    private void Cancel()
    {
        input.EndStroke();
        if (stroke != null) popup.Dismiss();
        stroke = null;
        playing = null;
        output.ReleaseAll();
        timer.Interval = 120;
    }

    public void Dispose()
    {
        Cancel();
        bridge.RoutesChanged -= Rebind;
        timer.Dispose();
        input.Dispose();
        popup.Dispose();
    }

    internal static string Executable(uint pid)
    {
        if (pid == 0) return "";
        try
        {
            using var process = Process.GetProcessById((int)pid);
            return process.MainModule?.FileName ?? "";
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or ArgumentException or NotSupportedException)
        {
            return "";
        }
    }

    private static bool Down(Keys key) => (GetAsyncKeyState((int)key) & 0x8000) != 0;
    [DllImport("user32")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32")] private static extern nint GetForegroundWindow();
    [DllImport("user32")] private static extern uint GetWindowThreadProcessId(nint window, out uint pid);
}
