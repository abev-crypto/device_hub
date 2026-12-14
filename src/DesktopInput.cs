using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace G600Studio;

// Register only the active profile's trigger keys. Raw motion is needed only while drawing.
internal sealed class DesktopInput : NativeWindow, IDisposable
{
    private readonly HashSet<int> registered = [];
    private readonly Dictionary<nint, bool> devices = [];
    private readonly byte[] packet = new byte[64];
    private ClipRect previousClip, captureClip;
    private bool capturing;
    private const int ForegroundMessage = 0x8001;
    private readonly WinEventProc foregroundCallback;
    private nint foregroundHook;
    public event Action<int>? Pressed;
    public event Action<int, int>? Moved;
    public event Action? ForegroundChanged;

    public DesktopInput()
    {
        CreateHandle(new CreateParams { Parent = -3, Caption = "DeviceHub.Gestures" });
        // Dispatch after Windows has finished activating the target window.
        foregroundCallback = (_, _, _, _, _, _, _) => PostMessageW(Handle, ForegroundMessage, 0, 0);
    }

    public void WatchForeground(bool enabled)
    {
        const uint foreground = 3;
        if (enabled && foregroundHook == 0)
            foregroundHook = SetWinEventHook(foreground, foreground, 0, foregroundCallback, 0, 0, 0);
        if (!enabled && foregroundHook != 0)
        {
            UnhookWinEvent(foregroundHook);
            foregroundHook = 0;
        }
    }

    public string Configure(IEnumerable<int> keys)
    {
        var wanted = keys.ToHashSet();
        foreach (int key in registered.Except(wanted).ToArray())
        {
            UnregisterHotKey(Handle, key);
            registered.Remove(key);
        }
        List<string> errors = [];
        foreach (int key in wanted.Except(registered).ToArray())
        {
            if (RegisterHotKey(Handle, key, 0x4000, (uint)(0x70 + key - 1))) registered.Add(key);
            else errors.Add($"F{key}");
        }
        return errors.Count == 0 ? "" : $"{string.Join("、", errors)} を登録できません。他の割り当てを確認してください。";
    }

    public void BeginStroke()
    {
        if (!GetClipCursor(out previousClip)) throw new Win32Exception(Marshal.GetLastWin32Error());
        devices.Clear();
        var mouse = new Registration { Page = 1, Usage = 2, Flags = 0x100, Window = Handle };
        if (!RegisterRawInputDevices([mouse], 1, (uint)Marshal.SizeOf<Registration>()))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        var point = Cursor.Position;
        captureClip = new(point.X, point.Y, point.X + 1, point.Y + 1);
        capturing = true;
        if (!ClipCursor(ref captureClip))
        {
            int error = Marshal.GetLastWin32Error();
            EndStroke();
            throw new Win32Exception(error);
        }
    }

    public void EndStroke()
    {
        if (!capturing) return;
        capturing = false;
        if (!GetClipCursor(out var current) || current == captureClip)
            ClipCursor(ref previousClip);
        RegisterRawInputDevices([new Registration { Page = 1, Usage = 2, Flags = 1 }], 1, (uint)Marshal.SizeOf<Registration>());
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == ForegroundMessage && foregroundHook != 0) ForegroundChanged?.Invoke();
        if (m.Msg == 0x0312 && registered.Contains((int)m.WParam)) Pressed?.Invoke((int)m.WParam);
        if (m.Msg == 0x00ff && capturing) ReadMotion(m.LParam);
        base.WndProc(ref m);
    }

    private void ReadMotion(nint data)
    {
        int header = IntPtr.Size * 2 + 8;
        uint length = (uint)packet.Length;
        if (GetRawInputData(data, 0x10000003, packet, ref length, (uint)header) != header + 24 ||
            BitConverter.ToInt32(packet) != 0 || (packet[header] & 1) != 0) return;
        nint device = IntPtr.Size == 8 ? (nint)BitConverter.ToInt64(packet, 8) : BitConverter.ToInt32(packet, 8);
        if (!devices.TryGetValue(device, out bool ball))
        {
            var name = new StringBuilder(1024);
            uint capacity = (uint)name.Capacity;
            ball = GetRawInputDeviceInfoW(device, 0x20000007, name, ref capacity) != uint.MaxValue &&
                name.ToString().Contains("VID_414D&PID_414E", StringComparison.OrdinalIgnoreCase);
            devices[device] = ball;
        }
        if (ball) Moved?.Invoke(BitConverter.ToInt32(packet, header + 12), BitConverter.ToInt32(packet, header + 16));
    }

    public void Dispose()
    {
        WatchForeground(false);
        EndStroke();
        Configure([]);
        DestroyHandle();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Registration { public ushort Page, Usage; public uint Flags; public nint Window; }
    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct ClipRect(int Left, int Top, int Right, int Bottom);
    private delegate void WinEventProc(nint hook, uint eventId, nint window, int obj, int child, uint thread, uint time);
    [DllImport("user32")]
    private static extern nint SetWinEventHook(uint min, uint max, nint module, WinEventProc callback, uint pid, uint tid, uint flags);
    [DllImport("user32")]
    private static extern bool UnhookWinEvent(nint hook);
    [DllImport("user32", ExactSpelling = true)]
    private static extern bool PostMessageW(nint window, int message, nint wParam, nint lParam);
    [DllImport("user32", SetLastError = true)]
    private static extern bool RegisterHotKey(nint window, int id, uint modifiers, uint key);
    [DllImport("user32")]
    private static extern bool UnregisterHotKey(nint window, int id);
    [DllImport("user32", SetLastError = true)]
    private static extern bool RegisterRawInputDevices(Registration[] devices, uint count, uint size);
    [DllImport("user32")]
    private static extern uint GetRawInputData(nint packet, uint command, [Out] byte[] bytes, ref uint size, uint header);
    [DllImport("user32", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint GetRawInputDeviceInfoW(nint device, uint command, StringBuilder buffer, ref uint chars);
    [DllImport("user32", SetLastError = true)]
    private static extern bool GetClipCursor(out ClipRect rect);
    [DllImport("user32", SetLastError = true)]
    private static extern bool ClipCursor(ref ClipRect rect);
}
