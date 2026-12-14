using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;

namespace G600Studio;

internal sealed record TrackballFirmwareTarget(string Port, ErgoMap Map, string BackupFile);

internal static class TrackballFirmware
{
    private const string FileName = "Trackball61-V3.1-DeviceHub.uf2";
    private const string BundledSha256 = "223F92214AA4EA66326A3FB42E71E53B561447D8A9A8C2E3624A96AF139126B1";

    internal static byte[] ReadBundledImage()
    {
        using var resource = typeof(TrackballFirmware).Assembly.GetManifestResourceStream(FileName)
            ?? throw new IOException("同梱の Trackball 61 ファームウェアが見つかりません。");
        using var buffer = new MemoryStream();
        resource.CopyTo(buffer);
        var image = buffer.ToArray();
        if (Convert.ToHexString(SHA256.HashData(image)) != BundledSha256)
            throw new IOException("同梱ファームウェアのチェックサムが一致しません。");
        return image;
    }

    internal static async Task<TrackballFirmwareTarget> BackUp(string side, CancellationToken token)
    {
        var ports = TrackballUsb.NormalPorts();
        if (ports is not [var port])
            throw new IOException("通常モードの Trackball 61 を、更新する片側だけ USB で接続してください。");

        using var device = ErgoDevice.Open(KeyboardModel.Trackball61);
        var map = await device.ReadMap();
        if (map.Vial is not { } vial || map.Layout.Keys.Length != 61 || map.Layers.Length != 10 ||
            !TrackballUsb.NormalPorts().SequenceEqual(ports, StringComparer.OrdinalIgnoreCase))
            throw new IOException("同梱ファームウェアに対応する Trackball 61 の USB 接続を確認できません。");

        token.ThrowIfCancellationRequested();
        Directory.CreateDirectory(BackupFile.DirectoryPath);
        string file = Path.Combine(BackupFile.DirectoryPath, $"Trackball61-{side}-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.json");
        var dances = map.TapDances is { Length: > 0 } ? map.TapDances : null;
        var backup = new VialBackup(KeyboardModel.Trackball61.UsbId, dances == null ? 1 : 2, map.Protocol, vial, map.Layers, dances);
        using var output = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        JsonSerializer.Serialize(output, backup, new JsonSerializerOptions { WriteIndented = true });
        output.Flush(flushToDisk: true);
        return new(port, map, file);
    }

    internal static async Task<string> WaitForBootloader(string port, CancellationToken token)
    {
        var elapsed = Stopwatch.StartNew();
        do
        {
            token.ThrowIfCancellationRequested();
            if (TrackballUsb.FindBootDrive(port) is { } drive) return drive;
            await Task.Delay(500, token);
        } while (elapsed.Elapsed < TimeSpan.FromMinutes(2));
        throw new IOException("同じ PC 側 USB ポートで RPI-RP2 を検出できませんでした。");
    }

    internal static async Task<string> Flash(TrackballFirmwareTarget target, string drive, byte[] image)
    {
        if (!string.Equals(TrackballUsb.FindBootDrive(target.Port), drive, StringComparison.OrdinalIgnoreCase))
            throw new IOException("書き込み前にブートローダーの接続が変わりました。");

        await using (var output = new FileStream(Path.Combine(drive, FileName), FileMode.CreateNew, FileAccess.Write,
            FileShare.None, bufferSize: 64 * 1024, useAsync: true))
            await output.WriteAsync(image);

        var elapsed = Stopwatch.StartNew();
        while (elapsed.Elapsed < TimeSpan.FromSeconds(20))
        {
            await Task.Delay(500);
            if (TrackballUsb.NormalPorts() is [var port] && string.Equals(port, target.Port, StringComparison.OrdinalIgnoreCase))
            {
                ErgoDevice device;
                try { device = ErgoDevice.Open(KeyboardModel.Trackball61); }
                catch (IOException) { continue; }
                catch (Win32Exception) { continue; }
                using (device)
                {
                    var after = await device.ReadMap();
                    if (!after.HasTrackballMotionTuning || await device.ReadOledAnimation(after) == null ||
                        (await device.ReadTrackballHud())?.Layer == null)
                        throw new IOException("再接続されましたが、同梱版の Trackball 61 機能を確認できませんでした。");

                    if (after.Protocol != target.Map.Protocol || after.Vial != target.Map.Vial ||
                        after.Layers.Length != target.Map.Layers.Length ||
                        after.TapDances?.Length != target.Map.TapDances?.Length ||
                        !after.Layout.Keys.SequenceEqual(target.Map.Layout.Keys))
                        return "キーマップの形式が変わったため JSON バックアップを保存しました。";

                    try
                    {
                        await device.SaveChanges(after, target.Map.Layers, target.Map.TapDances);
                        return "キーマップとタップダンスを確認しました。";
                    }
                    catch (IOException error)
                    {
                        return $"キーマップの復元を確認できませんでした。JSON バックアップから復元できます。\r\n{error.Message}";
                    }
                }
            }
        }
        throw new IOException("UF2 を送りましたが、Trackball 61 の再接続を確認できませんでした。");
    }
}
