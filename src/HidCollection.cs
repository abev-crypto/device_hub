using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace G600Studio;

internal sealed record HidCollection(SafeFileHandle Handle, int FeatureLength, string Path) : IDisposable
{
    public static HidCollection Open(string name, string usbId, ushort usagePage, ushort usage,
        Func<string, bool> pathMatches, Func<ushort, ushort, ushort, bool> sizeMatches, bool asynchronous = false)
    {
        HidD_GetHidGuid(out var guid);
        for (var attempt = 0; attempt < 3; attempt++)
        {
            CheckConfig(CM_Get_Device_Interface_List_SizeW(out var size, ref guid, IntPtr.Zero, 0));
            var buffer = new char[size];
            var result = CM_Get_Device_Interface_ListW(ref guid, IntPtr.Zero, buffer, size, 0);
            if (result == 0x1a)
                continue;
            CheckConfig(result);

            var matches = new List<HidCollection>();
            var failedOpen = 0;
            foreach (var candidate in new string(buffer).Split('\0', StringSplitOptions.RemoveEmptyEntries))
            {
                if (!candidate.Contains(usbId, StringComparison.OrdinalIgnoreCase) ||
                    !pathMatches(candidate))
                    continue;

                // Query the collection with zero I/O access, then open only the vendor collection for reports.
                using var query = CreateFileW(candidate, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
                if (query.IsInvalid || !HidD_GetPreparsedData(query, out var data))
                {
                    failedOpen = Marshal.GetLastWin32Error();
                    continue;
                }

                var caps = new byte[64]; // HIDP_CAPS, including the 17 reserved USHORTs.
                int capsStatus;
                try { capsStatus = HidP_GetCaps(data, caps); }
                finally { HidD_FreePreparsedData(data); }
                if (capsStatus != 0x00110000 || BitConverter.ToUInt16(caps, 0) != usage ||
                    BitConverter.ToUInt16(caps, 2) != usagePage)
                    continue;

                var length = BitConverter.ToUInt16(caps, 8);
                if (!sizeMatches(BitConverter.ToUInt16(caps, 4), BitConverter.ToUInt16(caps, 6), length))
                    continue;

                var device = CreateFileW(candidate, 0xc0000000, 3, IntPtr.Zero, 3, asynchronous ? 0x40000000u : 0u, IntPtr.Zero);
                if (device.IsInvalid)
                {
                    failedOpen = Marshal.GetLastWin32Error();
                    device.Dispose();
                    continue;
                }
                matches.Add(new HidCollection(device, length, candidate));
            }

            if (matches.Count == 1)
                return matches[0];
            foreach (var match in matches)
                match.Dispose();
            if (matches.Count > 1)
                throw new IOException($"{name} が複数台見つかりました。設定する1台だけを接続してください。");
            if (failedOpen != 0)
                throw new Win32Exception(failedOpen, $"{name} の設定用接続を開けません（Windows エラー {failedOpen}）。");
            throw new IOException($"{name} の設定用接続が見つかりません。USB 接続を確認してください。");
        }
        throw new IOException("接続中の機器が変化しました。もう一度読み込んでください。");
    }

    private static void CheckConfig(int result)
    {
        if (result != 0)
            throw new IOException($"HID 接続の列挙に失敗しました（ConfigMgr 0x{result:X}）。");
    }

    public void Dispose() => Handle.Dispose();

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int CM_Get_Device_Interface_List_SizeW(out uint size, ref Guid guid, IntPtr device, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int CM_Get_Device_Interface_ListW(ref Guid guid, IntPtr device, [Out] char[] list, uint length, uint flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security,
        uint creation, uint flags, IntPtr template);

    [DllImport("hid.dll")]
    private static extern void HidD_GetHidGuid(out Guid guid);

    [DllImport("hid.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool HidD_GetPreparsedData(SafeFileHandle device, out IntPtr data);

    [DllImport("hid.dll")]
    [return: MarshalAs(UnmanagedType.U1)]
    private static extern bool HidD_FreePreparsedData(IntPtr data);

    [DllImport("hid.dll")]
    private static extern int HidP_GetCaps(IntPtr data, [Out] byte[] caps);
}
