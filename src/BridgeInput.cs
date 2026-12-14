using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace G600Studio;

// Only configured F13–F24 transitions from the two USB devices enter the bridge.
internal sealed class BridgeInput : NativeWindow, IDisposable
{
    private readonly Action<bool, int, bool> signal;
    private readonly Dictionary<(nint Device, int Code), bool> held = [];
    private Dictionary<int, MapAction> mouseRoutes = [], keyboardRoutes = [];
    private bool registered;
    private readonly System.Windows.Forms.Timer releaseCheck = new() { Interval = 400 };

    public BridgeInput(Action<bool, int, bool> signal)
    {
        this.signal = signal;
        releaseCheck.Tick += (_, _) =>
        {
            foreach (var (key, mouse) in held.ToArray())
            {
                int function = key.Code - MapSignals.F13 + 13;
                if ((GetAsyncKeyState(0x70 + function - 1) & 0x8000) == 0)
                {
                    Release(key, mouse);
                }
            }
            if (held.Count == 0) releaseCheck.Stop();
        };
        CreateHandle(new CreateParams { Parent = -3, Caption = "G600Studio.DeviceLink" });
    }

    public void Configure(BridgeSettings value)
    {
        var mouse = value.Routes(true);
        var keyboard = value.Routes(false);
        bool needed = mouse.Count != 0 || keyboard.Keys.Any(MapSignals.IsFunction);
        if (registered != needed)
        {
            var registration = new Registration { Page = 1, Usage = 6, Flags = needed ? 0x2100u : 1u,
                Window = needed ? Handle : 0 };
            if (!RegisterRawInputDevices([registration], 1, (uint)Marshal.SizeOf<Registration>()))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            registered = needed;
        }
        releaseCheck.Stop();
        held.Clear();
        mouseRoutes = mouse;
        keyboardRoutes = keyboard;
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x00FF) Read(m.LParam);
        if (m.Msg == 0x00FE && m.WParam == 2)
        {
            var removed = m.LParam;
            foreach (var (key, mouse) in held.Where(x => x.Key.Device == removed).ToArray())
                Release(key, mouse);
        }
        base.WndProc(ref m);
    }

    private void Read(nint packet)
    {
        int header = IntPtr.Size * 2 + 8;
        uint size = (uint)(header + 16);
        var bytes = new byte[size];
        if (GetRawInputData(packet, 0x10000003, bytes, ref size, (uint)header) != bytes.Length ||
            BitConverter.ToInt32(bytes) != 1) return;
        int function = BitConverter.ToUInt16(bytes, header + 6) - 0x70 + 1;
        int code = MapSignals.F13 + function - 13;
        if (!MapSignals.IsFunction(code) || (!mouseRoutes.ContainsKey(code) && !keyboardRoutes.ContainsKey(code))) return;
        nint device = IntPtr.Size == 8 ? (nint)BitConverter.ToInt64(bytes, 8) : BitConverter.ToInt32(bytes, 8);
        bool down = (BitConverter.ToUInt16(bytes, header + 2) & 1) == 0;
        var key = (device, code);
        if (held.TryGetValue(key, out bool mouse))
        {
            if (!down) Release(key, mouse);
            return;
        }
        if (!down) return;
        uint chars = 0;
        if (GetRawInputDeviceInfoW(device, 0x20000007, null, ref chars) == uint.MaxValue || chars is 0 or > 4096) return;
        var path = new StringBuilder((int)chars + 1);
        if (GetRawInputDeviceInfoW(device, 0x20000007, path, ref chars) == uint.MaxValue) return;
        var name = path.ToString();
        mouse = name.Contains("VID_046D&PID_C24A", StringComparison.OrdinalIgnoreCase);
        if (mouse ? !mouseRoutes.ContainsKey(code) :
            !keyboardRoutes.ContainsKey(code) ||
            !name.Contains("VID_3265&PID_0011", StringComparison.OrdinalIgnoreCase)) return;
        bool first = !held.Any(p => p.Key.Code == code && p.Value == mouse);
        held[key] = mouse;
        releaseCheck.Start();
        if (first) signal(mouse, code, true);
    }

    private void Release((nint Device, int Code) key, bool mouse)
    {
        held.Remove(key);
        if (!held.Any(p => p.Key.Code == key.Code && p.Value == mouse))
            signal(mouse, key.Code, false);
    }

    public void Dispose()
    {
        if (registered) Configure(new());
        releaseCheck.Dispose();
        DestroyHandle();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Registration { public ushort Page, Usage; public uint Flags; public nint Window; }

    [DllImport("user32")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32", SetLastError = true)]
    private static extern bool RegisterRawInputDevices(Registration[] devices, uint count, uint size);
    [DllImport("user32")]
    private static extern uint GetRawInputData(nint packet, uint command, [Out] byte[] buffer, ref uint size, uint header);
    [DllImport("user32", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint GetRawInputDeviceInfoW(nint device, uint command, StringBuilder? buffer, ref uint chars);
}
