using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace G600Studio;

internal static class TrackballUsb
{
    private const string TrackballId = @"USB\VID_414D&PID_414E\";
    private const string BootloaderId = @"USB\VID_2E8A&PID_0003\";
    private static readonly PropertyKey LocationPaths = new(new("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 37);
    private static readonly PropertyKey InstanceId = new(new("78C34FC8-104A-4ACA-9EA4-524D52996E57"), 256);

    internal static string[] NormalPorts()
    {
        const uint presentUsb = 0x101; // Enumerator filter, present devices only.
        for (int attempt = 0; attempt < 3; attempt++)
        {
            Check(CM_Get_Device_ID_List_SizeW(out uint size, "USB", presentUsb));
            var buffer = new char[size];
            uint result = CM_Get_Device_ID_ListW("USB", buffer, size, presentUsb);
            if (result == 0x1A) continue;
            Check(result);
            return ReadStrings(buffer).Where(id => id.StartsWith(TrackballId, StringComparison.OrdinalIgnoreCase))
                .Select(id => CM_Locate_DevNodeW(out uint node, id, 0) == 0 ? ReadPort(node) : null)
                .OfType<string>().ToArray();
        }
        throw new IOException("USB 機器の接続状態が変化しました。もう一度お試しください。");
    }

    internal static string? FindBootDrive(string expectedPort)
    {
        var diskClass = new Guid("53F56307-B6BF-11D0-94F2-00A0C91EFB8B");
        Check(CM_Get_Device_Interface_List_SizeW(out uint size, ref diskClass, null, 0));
        var buffer = new char[size];
        uint result = CM_Get_Device_Interface_ListW(ref diskClass, null, buffer, size, 0);
        if (result == 0x1A) return null;
        Check(result);

        var disks = ReadStrings(buffer).Where(path => IsBootDiskAtPort(path, expectedPort))
            .Select(DiskNumber).OfType<uint>().ToHashSet();
        if (disks.Count == 0) return null;

        var roots = DriveInfo.GetDrives().Where(drive => IsBootVolume(drive, disks))
            .Select(drive => drive.Name).ToArray();
        if (roots.Length > 1)
            throw new IOException("同じ USB ポートに書き込み候補が複数見つかりました。");
        return roots.SingleOrDefault();
    }

    private static bool IsBootVolume(DriveInfo drive, HashSet<uint> disks)
    {
        if (drive.DriveType is not (DriveType.Removable or DriveType.Fixed) ||
            DiskNumber(@"\\.\" + drive.Name.TrimEnd('\\')) is not { } number || !disks.Contains(number))
            return false;
        try
        {
            return drive.VolumeLabel == "RPI-RP2" &&
                File.ReadLines(Path.Combine(drive.Name, "INFO_UF2.TXT")).Any(line => line.Trim() == "Board-ID: RPI-RP2");
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    private static bool IsBootDiskAtPort(string disk, string expectedPort)
    {
        var id = new char[512];
        uint size = (uint)id.Length * sizeof(char);
        if (CM_Get_Device_Interface_PropertyW(disk, in InstanceId, out uint type, id, ref size, 0) != 0 ||
            type != 0x12 || ReadStrings(id).FirstOrDefault() is not { } instance ||
            CM_Locate_DevNodeW(out uint node, instance, 0) != 0)
            return false;

        while (true)
        {
            if (CM_Get_Device_IDW(node, id, (uint)id.Length, 0) != 0) return false;
            if (new string(id, 0, BootloaderId.Length).Equals(BootloaderId, StringComparison.OrdinalIgnoreCase))
                return string.Equals(ReadPort(node), expectedPort, StringComparison.OrdinalIgnoreCase);
            if (CM_Get_Parent(out node, node, 0) != 0) return false;
        }
    }

    private static string? ReadPort(uint node)
    {
        var paths = new char[1024];
        uint size = (uint)paths.Length * sizeof(char);
        return CM_Get_DevNode_PropertyW(node, in LocationPaths, out uint type, paths, ref size, 0) == 0 && type == 0x2012
            ? ReadStrings(paths).FirstOrDefault(path => path.Contains("#USBROOT(", StringComparison.OrdinalIgnoreCase))
            : null;
    }

    private static uint? DiskNumber(string path)
    {
        using var handle = CreateFileW(path, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        var device = new uint[3];
        return !handle.IsInvalid && DeviceIoControl(handle, 0x002D1080, IntPtr.Zero, 0, device, 12, out uint length, IntPtr.Zero)
            && length == 12 && device[0] == 7 ? device[1] : null;
    }

    private static string[] ReadStrings(char[] buffer) => new string(buffer).Split('\0', StringSplitOptions.RemoveEmptyEntries);

    private static void Check(uint result)
    {
        if (result != 0) throw new IOException($"Windows の USB 機器の列挙に失敗しました（0x{result:X}）。");
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct PropertyKey(Guid Format, uint Id);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint CM_Get_Device_ID_List_SizeW(out uint size, string filter, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint CM_Get_Device_ID_ListW(string filter, [Out] char[] list, uint size, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint CM_Get_Device_Interface_List_SizeW(out uint size, ref Guid guid, string? device, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint CM_Get_Device_Interface_ListW(ref Guid guid, string? device, [Out] char[] list, uint size, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint CM_Get_Device_Interface_PropertyW(string path, in PropertyKey key,
        out uint type, [Out] char[] value, ref uint size, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint CM_Get_DevNode_PropertyW(uint node, in PropertyKey key,
        out uint type, [Out] char[] value, ref uint size, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint CM_Locate_DevNodeW(out uint node, string instance, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint CM_Get_Device_IDW(uint node, [Out] char[] instance, uint size, uint flags);

    [DllImport("cfgmgr32.dll", ExactSpelling = true)]
    private static extern uint CM_Get_Parent(out uint parent, uint node, uint flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security, uint disposition,
        uint flags, IntPtr template);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle handle, uint code, IntPtr input, uint inputSize,
        [Out] uint[] output, uint outputSize, out uint length, IntPtr overlapped);
}
