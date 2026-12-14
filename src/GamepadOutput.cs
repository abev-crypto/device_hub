using System.ComponentModel;
using System.Runtime.InteropServices;

namespace G600Studio;

internal sealed class GamepadOutput
{
    // The pad and the macro player run on the same UI thread. Releasing one
    // source must not release Ctrl or a mouse button still held by the other.
    private static readonly Dictionary<(bool Mouse, int Code), int> owners = [];
    private readonly Dictionary<(bool Mouse, int Code), int> references = [];

    public void Change(PadAction action, bool down)
    {
        (bool Mouse, int Code)[] codes = action.Type == PadActionType.Mouse
            ? [(true, action.Code)] : action.KeyboardKeys().Select(k => (false, k)).ToArray();
        if (!down) Array.Reverse(codes);
        List<(bool Mouse, int Code)> changed = [];
        try
        {
            foreach (var code in codes)
            {
                int count = references.GetValueOrDefault(code);
                if (down)
                {
                    if (count == 0) Send(code, true);
                    references[code] = count + 1;
                }
                else
                {
                    if (count == 0) continue;
                    if (count == 1) { Send(code, false); references.Remove(code); }
                    else references[code] = count - 1;
                }
                changed.Add(code);
            }
        }
        catch when (down)
        {
            foreach (var code in changed.AsEnumerable().Reverse())
            {
                if (references[code] > 1) references[code]--;
                else if (TryRelease(code)) references.Remove(code);
            }
            throw;
        }
    }

    public void ReleaseAll()
    {
        foreach (var code in references.Keys.Reverse().ToArray())
            if (TryRelease(code)) references.Remove(code);
    }
    public bool Pending => references.Count != 0;

    private static bool TryRelease((bool Mouse, int Code) key)
    {
        try { Send(key, false); return true; }
        catch (Win32Exception) { return false; }
    }

    private static void Send((bool Mouse, int Code) key, bool down)
    {
        int count = owners.GetValueOrDefault(key);
        if (down && count > 0) { owners[key] = count + 1; return; }
        if (!down && count > 1) { owners[key] = count - 1; return; }
        Input input = new();
        if (key.Mouse)
        {
            input.Payload.Mouse.Flags = key.Code switch { 1 => 2u, 2 => 8u, 3 => 32u, _ => 128u };
            if (!down) input.Payload.Mouse.Flags <<= 1;
            if (key.Code > 3) input.Payload.Mouse.Data = (uint)(key.Code - 3);
        }
        else
        {
            input.Type = 1;
            input.Payload.Keyboard.Key = (ushort)key.Code;
            if (!down) input.Payload.Keyboard.Flags = 2;
            if (key.Code is 0x21 or 0x22 or 0x23 or 0x24 or 0x25 or 0x26 or 0x27 or 0x28 or 0x2d or 0x2e or 0x5b or 0x5c or 0x6f or 0xa3 or 0xa5)
                input.Payload.Keyboard.Flags |= 1;
        }
        if (SendInput(1, [input], Marshal.SizeOf<Input>()) != 1)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Windows が入力を受け付けませんでした。");
        if (down) owners.Add(key, 1);
        else owners.Remove(key);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Input { public uint Type; public Payload Payload; }
    [StructLayout(LayoutKind.Explicit)]
    private struct Payload { [FieldOffset(0)] public Mouse Mouse; [FieldOffset(0)] public Keyboard Keyboard; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Mouse { public int X, Y; public uint Data, Flags, Time; public nuint Extra; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Keyboard { public ushort Key, Scan; public uint Flags, Time; public nuint Extra; }
    [DllImport("user32.dll", SetLastError = true, ExactSpelling = true)]
    private static extern uint SendInput(uint count, Input[] inputs, int size);
}
