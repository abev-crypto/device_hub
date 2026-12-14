using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace G600Studio;

internal sealed class G600Device(SafeFileHandle handle, int reportSize, string path) : ILinkMouse
{
    public const int ProfileCount = 3;
    public const int ProfileSize = 154;
    public string Path { get; } = path;

    public static G600Device Open()
    {
        var hid = HidCollection.Open("G600", "vid_046d&pid_c24a", 0xff80, 0x80,
            path => path.Contains("mi_01", StringComparison.OrdinalIgnoreCase),
            (_, _, length) => length >= ProfileSize);
        return new G600Device(hid.Handle, hid.FeatureLength, hid.Path);
    }

    public (int Profile, int DpiSlot, byte[] Raw) ReadActive()
    {
        var raw = Read(0xf0, 4);
        return (raw[1] >> 4, (raw[1] >> 1) & 3, raw);
    }

    public byte[] ReadProfile(int index) => Read(ProfileId(index), ProfileSize);

    public void WriteProfile(int index, byte[] report)
    {
        if (report.Length != ProfileSize || report[0] != ProfileId(index))
            throw new InvalidDataException("プロファイルの形式が一致しません。");
        try { Write(report); }
        finally
        {
            // The G600 programs this report in chunks. A GET during that
            // interval can interrupt the transfer and corrupt the profile.
            Thread.Sleep(2400);
        }
    }

    public void SelectProfile(int index)
    {
        _ = ProfileId(index);
        Write([0xf0, (byte)(0x80 | (index << 4)), 0, 0]);
    }

    public void SelectDpi(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(index, 3);
        Write([0xf0, (byte)(0x40 | (index << 1)), 0, 0]);
    }

    private byte[] Read(byte id, int length)
    {
        var buffer = new byte[reportSize];
        buffer[0] = id;
        if (!HidD_GetFeature(handle, buffer, buffer.Length))
            throw ReportError("読み込み", id);
        if (buffer[0] != id)
            throw new IOException($"G600 から想定外の応答がありました（0x{buffer[0]:X2}）。");
        return buffer[..length];
    }

    private void Write(byte[] report)
    {
        var buffer = new byte[reportSize];
        report.CopyTo(buffer, 0);
        if (!HidD_SetFeature(handle, buffer, buffer.Length))
            throw ReportError("書き込み", buffer[0]);
    }

    internal static byte ProfileId(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, ProfileCount);
        return (byte)(0xf3 + index);
    }

    private static Win32Exception ReportError(string action, byte id)
    {
        var error = Marshal.GetLastWin32Error();
        return new Win32Exception(error, $"G600 の{action}に失敗しました（レポート 0x{id:X2}、Windows エラー {error}）。");
    }


    public void Dispose() => handle.Dispose();


    [DllImport("hid.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool HidD_GetFeature(SafeFileHandle device, [In, Out] byte[] report, int length);

    [DllImport("hid.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool HidD_SetFeature(SafeFileHandle device, [In] byte[] report, int length);
}
