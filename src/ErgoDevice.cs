using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;

namespace G600Studio;

internal sealed record VialIdentity(int Protocol, ulong Uid, string DefinitionHash, uint? Options);
internal sealed record VialRgbSettings(ushort Effect, byte Speed, byte Hue, byte Saturation, byte Brightness)
{
    public static VialRgbSettings Inherit { get; } = new(ushort.MaxValue, 0, 0, 0, 0);
}
internal sealed record VialRgbState(VialRgbSettings Settings, byte MaxBrightness, ushort[] Effects);
internal sealed record TrackballAutoLayer(bool Enabled, byte Layer, byte? NormalThreshold = null, byte? PrecisionThreshold = null);
internal sealed record TrackballSettings(ushort PointerDpi, ushort PrecisionDpi, ushort ScrollDpi,
    bool AutoEnabled, byte AutoLayer, ushort AutoDelay, byte AutoThreshold, byte? PrecisionThreshold = null, bool? OledInfo = null)
{
    internal TrackballPointerSettings? WritablePointerSettings => OledInfo is { } oled
        ? new(PointerDpi, PrecisionDpi, ScrollDpi, AutoDelay, oled) : null;
}
internal sealed record TrackballPointerSettings(ushort PointerDpi, ushort PrecisionDpi, ushort ScrollDpi, ushort AutoDelay, bool OledInfo);
internal readonly record struct KeyboardLayerStatus(byte Current, byte Previous, ushort Revision)
{
    internal (byte? Intermediate, byte Destination)? ChangeSince(KeyboardLayerStatus before)
    {
        int changes = unchecked((ushort)(Revision - before.Revision));
        if (changes is 0 or > short.MaxValue) return null;
        return (changes > 1 ? Previous : null, Current);
    }
}
internal sealed record TrackballHudState(TrackballSettings Settings, KeyboardLayerStatus? Layer);
internal readonly record struct VialTapDance(ushort Tap, ushort Hold, ushort DoubleTap, ushort TapHold, ushort TappingTerm)
{
    public const int KeycodeBase = 0x5700;
}
internal sealed record ErgoMap(string Path, int Protocol, ushort[][] Layers,
    KeyboardLayout? Definition = null, VialIdentity? Vial = null, bool HasVialRgb = false, bool HasTrackballSettings = false,
    VialTapDance[]? TapDances = null, bool HasTrackballMotion = false, bool HasTrackballMotionTuning = false)
{
    public KeyboardLayout Layout => Definition ?? ErgoLayout.Definition;
}
internal sealed record ErgoBackup(string Keyboard, int Version, int Protocol, ushort[][] Layers, Dictionary<int, MapAction>? Actions = null);
internal sealed record VialBackup(string Keyboard, int Version, int ViaProtocol, VialIdentity Device, ushort[][] Layers,
    VialTapDance[]? TapDances = null);

internal sealed partial class ErgoDevice : IDisposable
{
    internal static SemaphoreSlim TrackballIo { get; } = new(1);
    private readonly Stream stream;
    private readonly KeyboardModel model;
    public string Path { get; }
    internal ErgoDevice(Stream stream, string path, KeyboardModel? model = null)
    {
        Path = path;
        this.stream = stream;
        this.model = model ?? KeyboardModel.Ergo68;
    }

    public static ErgoDevice Open() => Open(KeyboardModel.Ergo68);

    public static ErgoDevice Open(KeyboardModel model)
    {
        var hid = HidCollection.Open(model.Name, model.UsbId, 0xff60, 0x61,
            _ => true, (input, output, _) => input == 33 && output == 33, asynchronous: true);
        try { return new ErgoDevice(new FileStream(hid.Handle, FileAccess.ReadWrite, 1, isAsync: true), hid.Path, model); }
        catch { hid.Dispose(); throw; }
    }

    // Windows includes report ID 0 in the 33-byte buffer. VIA uses the next 32 bytes.
    private async Task<byte[]> Command(byte command, byte[] arguments, int echoBytes = 0, bool hubExtension = false)
    {
        var reply = await Exchange(command, arguments).ConfigureAwait(false);
        if (hubExtension && reply[1] == 0xFF)
            throw new IOException("この Ergo68 には機器連携ファームが必要です。");
        if (reply[1] != command || !reply.AsSpan(2, echoBytes).SequenceEqual(arguments.AsSpan(0, echoBytes)))
            throw new IOException($"{model.Name} の VIA 応答が一致しません (0x{command:X2})。");
        return reply;
    }

    private async Task<byte[]> Exchange(byte command, byte[] arguments, int timeoutSeconds = 2)
    {
        var packet = new byte[33];
        packet[1] = command;
        arguments.CopyTo(packet, 2);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));
        var reply = new byte[33];
        try
        {
            await stream.WriteAsync(packet, timeout.Token).ConfigureAwait(false);
            var length = await stream.ReadAsync(reply, timeout.Token).ConfigureAwait(false);
            if (length != reply.Length || reply[0] != 0)
                throw new IOException($"{model.Name} の HID 応答が不正です (0x{command:X2})。");
        }
        catch (OperationCanceledException)
        {
            throw new IOException($"{model.Name} が応答しません。Remap / VIA / Vial を閉じて、USB 接続を確認してください。");
        }
        return reply;
    }

    private async Task<(int Protocol, ulong Uid)> IdentifyVial()
    {
        var id = await Exchange(0xfe, [0]);
        int protocol = BinaryPrimitives.ReadInt32LittleEndian(id.AsSpan(1));
        ulong uid = BinaryPrimitives.ReadUInt64LittleEndian(id.AsSpan(5));
        if (protocol is < 0 or > 6 || uid == 0)
            throw new IOException($"未対応の Vial 応答です ({protocol})。");
        return (protocol, uid);
    }

    private async Task<(int Protocol, ulong Uid, byte[] Definition)> ReadVial()
    {
        var (protocol, uid) = await IdentifyVial();
        var sizeReply = await Exchange(0xfe, [1]);
        uint size = BinaryPrimitives.ReadUInt32LittleEndian(sizeReply.AsSpan(1));
        if (size is < 32 or > 65536) throw new IOException("Vial の配列データのサイズが範囲外です。");
        var definition = new byte[size];
        for (int offset = 0; offset < definition.Length; offset += 32)
        {
            int page = offset / 32;
            var reply = await Exchange(0xfe, [2, (byte)page, (byte)(page >> 8), 0, 0]);
            Array.Copy(reply, 1, definition, offset, Math.Min(32, definition.Length - offset));
        }
        return (protocol, uid, definition);
    }

    private async Task<int> ReadTapDanceCount() => (await Exchange(0xfe, [0x0d, 0]))[1];

    private async Task<VialTapDance> ReadTapDance(byte index)
    {
        var reply = await Exchange(0xfe, [0x0d, 1, index]);
        if (reply[1] != 0) throw new IOException($"TD({index}) の読み込みに失敗しました。");
        return new(BinaryPrimitives.ReadUInt16LittleEndian(reply.AsSpan(2)),
            BinaryPrimitives.ReadUInt16LittleEndian(reply.AsSpan(4)), BinaryPrimitives.ReadUInt16LittleEndian(reply.AsSpan(6)),
            BinaryPrimitives.ReadUInt16LittleEndian(reply.AsSpan(8)), BinaryPrimitives.ReadUInt16LittleEndian(reply.AsSpan(10)));
    }

    private async Task SaveTapDances(VialTapDance[] baseline, VialTapDance[] edited, int protocol)
    {
        if (baseline.SequenceEqual(edited)) return;
        if (await ReadTapDanceCount() != baseline.Length)
            throw new IOException("本体のタップダンス枠数が変わりました。再読み込みしてください。");

        ushort boot = protocol >= 6 ? (ushort)0x7c00 : (ushort)0x5c00;
        bool needsUnlock = edited.Where((entry, index) => entry != baseline[index]).Any(entry =>
                entry.Tap == boot || entry.Hold == boot || entry.DoubleTap == boot || entry.TapHold == boot);
        if (needsUnlock && (await Exchange(0xfe, [5]))[1] != 1)
            throw new IOException("QK_BOOT を含むタップダンスを保存するには、Vial で本体をアンロックしてください。");

        for (byte index = 0; index < edited.Length; index++)
        {
            var wanted = edited[index];
            if (wanted == baseline[index]) continue;
            var current = await ReadTapDance(index);
            if (current != wanted)
            {
                if (current != baseline[index])
                    throw new IOException($"TD({index}) は別の操作で変更されています。再読み込みしてください。");

                var payload = new byte[13];
                payload[0] = 0x0d;
                payload[1] = 2;
                payload[2] = index;
                BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(3), wanted.Tap);
                BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(5), wanted.Hold);
                BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(7), wanted.DoubleTap);
                BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(9), wanted.TapHold);
                BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(11), wanted.TappingTerm);
                var reply = await Exchange(0xfe, payload);
                if (reply[1] != 0 || await ReadTapDance(index) != wanted)
                    throw new IOException($"TD({index}) の保存結果が一致しません。");
            }
            baseline[index] = wanted;
        }
    }

    private async Task VerifyRgbDevice(ErgoMap map)
    {
        if (!model.IsVial || !map.HasVialRgb || map.Vial is not { } identity)
            throw new IOException("この機器は VialRGB を公開していません。");
        if (!StringComparer.OrdinalIgnoreCase.Equals(Path, map.Path) ||
            await IdentifyVial() != (identity.Protocol, identity.Uid))
            throw new IOException("読み込み時と機器が変わりました。再読み込みしてください。");
    }

    public async Task<VialRgbState> ReadRgb(ErgoMap map)
    {
        await VerifyRgbDevice(map);
        var info = await Command(0x08, [0x40], 1);
        if (BinaryPrimitives.ReadUInt16LittleEndian(info.AsSpan(3)) != 1 || info[5] == 0)
            throw new IOException("未対応の VialRGB 応答です。");

        var effects = new List<ushort> { 0 }; // Off is not enumerated by firmware.
        ushort after = 0;
        for (int page = 0; page < 64; page++)
        {
            var reply = await Command(0x08, [0x42, (byte)after, (byte)(after >> 8)], 1);
            for (int index = 3; index < reply.Length; index += 2)
            {
                var effect = BinaryPrimitives.ReadUInt16LittleEndian(reply.AsSpan(index));
                if (effect == ushort.MaxValue)
                    return new(await ReadRgbMode(), info[5], effects.ToArray());
                if (effect <= after) throw new IOException("VialRGB の点灯パターン一覧が不正です。");
                effects.Add(effect);
                after = effect;
            }
        }
        throw new IOException("VialRGB の点灯パターン一覧が長すぎます。");
    }

    public async Task SaveRgb(ErgoMap map, VialRgbState loaded, VialRgbSettings edited)
    {
        if (edited == loaded.Settings) return;
        if (edited.Effect == 1 || !loaded.Effects.Contains(edited.Effect) || edited.Brightness > loaded.MaxBrightness)
            throw new InvalidDataException("本体の対応範囲内で LED の設定を選んでください。");
        await VerifyRgbDevice(map);
        var current = await ReadRgbMode();
        if (current != edited)
        {
            if (current != loaded.Settings)
                throw new IOException("LED の設定が別の操作で変更されました。LED を再読み込みしてください。");
            await Command(0x07, [0x41, (byte)edited.Effect, (byte)(edited.Effect >> 8),
                edited.Speed, edited.Hue, edited.Saturation, edited.Brightness], 1);
            if (await ReadRgbMode() != edited)
                throw new IOException("LED の設定の読み戻しが一致しません。LED を再読み込みしてください。");
        }
        await Command(0x09, []);
    }

    private async Task<VialRgbSettings> ReadRgbMode()
    {
        var mode = await Command(0x08, [0x41], 1);
        return new(BinaryPrimitives.ReadUInt16LittleEndian(mode.AsSpan(3)), mode[5], mode[6], mode[7], mode[8]);
    }

    private const byte TrackballCommandId = 0xd8, TrackballSignature = 0xa6;

    private async Task<byte[]?> TrackballCommand(byte action, byte layer = 0, byte[]? payload = null)
    {
        byte[] header = [(byte)'D', (byte)'H', 1, action, layer];
        var reply = await Exchange(TrackballCommandId, payload == null ? header : [..header, ..payload], action is 11 or 12 ? 10 : 2);
        if (action is 0 or 5 or 8 && (reply[1] == 0xff || reply[7] != TrackballSignature)) return null;
        if (reply[1] != TrackballCommandId || !reply.AsSpan(2, header.Length).SequenceEqual(header) || reply[7] != TrackballSignature)
            throw new IOException("Trackball 61 の設定応答が一致しません。再読み込みしてください。");
        if (reply[8] == 2) throw new IOException("設定が別の操作で変更されました。再読み込みしてください。");
        if (action is 5 or 8 && reply[8] == 1) return null;
        if (reply[8] != 0) throw new IOException("Trackball 61 が設定を保存できませんでした。");
        return reply[9..];
    }

    internal async Task SetDesktopLayer(byte layer)
    {
        var info = await TrackballCommand(0).ConfigureAwait(false);
        if (info == null || info[4] != 1)
            throw new IOException("Trackball 61 の自動切替には 1.17 以降の同梱ファームが必要です。");
        if (layer >= info[0]) throw new IOException("Trackball 61 のレイヤーが範囲外です。");
        var result = await TrackballCommand(17, layer).ConfigureAwait(false);
        if (result == null || result[0] != layer || result[1] != 1)
            throw new IOException("Trackball 61 のレイヤーを確認できません。");
    }

    public async Task<TrackballSettings?> ReadTrackballSettings() => (await ReadTrackballHud().ConfigureAwait(false))?.Settings;

    internal async Task<TrackballHudState?> ReadTrackballHud()
    {
        if (model != KeyboardModel.Trackball61) return null;
        var reply = await TrackballCommand(5).ConfigureAwait(false);
        if (reply == null) return null;
        ushort pointer = BinaryPrimitives.ReadUInt16LittleEndian(reply);
        ushort precision = BinaryPrimitives.ReadUInt16LittleEndian(reply.AsSpan(2));
        ushort scroll = BinaryPrimitives.ReadUInt16LittleEndian(reply.AsSpan(4));
        ushort delay = BinaryPrimitives.ReadUInt16LittleEndian(reply.AsSpan(8));
        byte? precisionThreshold = reply[12] == 1 ? reply[11] : null;
        bool writable = (reply[13] & 1) != 0;
        if (pointer == 0 || precision == 0 || scroll == 0 || reply[6] > 1 || reply[7] >= 32 || reply[10] > 7 ||
            precisionThreshold is > 7 || (writable && reply[14] > 1))
            throw new IOException("Trackball 61 の通知用設定が範囲外です。");
        var settings = new TrackballSettings(pointer, precision, scroll, reply[6] == 1, reply[7], delay, reply[10],
            precisionThreshold, writable ? reply[14] == 1 : null);
        KeyboardLayerStatus? layer = reply[15] == 1 && reply[16] < 32 && reply[17] < 32
            ? new(reply[16], reply[17], BinaryPrimitives.ReadUInt16LittleEndian(reply.AsSpan(18))) : null;
        return new(settings, layer);
    }

    public async Task SavePointerSettings(ErgoMap map, TrackballPointerSettings before, TrackballPointerSettings after)
    {
        if (before == after) return;
        if (after.PointerDpi is < 400 or > 3400 || after.PointerDpi % 200 != 0 ||
            after.PrecisionDpi is < 200 or > 500 || after.PrecisionDpi % 100 != 0 ||
            (before.ScrollDpi != after.ScrollDpi && (after.ScrollDpi is < 50 or > 500 || after.ScrollDpi % 50 != 0)) ||
            (before.AutoDelay != after.AutoDelay && after.AutoDelay > 3000))
            throw new InvalidDataException("DPI と戻り時間は本体の対応範囲から選んでください。");

        await VerifyTrackballSettings(map);
        byte[] desired = EncodePointerSettings(after);
        var reply = await TrackballCommand(7, payload: [.. EncodePointerSettings(before), .. desired]);
        if (!reply!.AsSpan(0, desired.Length).SequenceEqual(desired))
            throw new IOException("DPI・戻り時間・OLED 設定の読み戻しが一致しません。");
    }

    private static byte[] EncodePointerSettings(TrackballPointerSettings settings)
    {
        var data = new byte[9];
        BinaryPrimitives.WriteUInt16LittleEndian(data, settings.PointerDpi);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(2), settings.PrecisionDpi);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(4), settings.ScrollDpi);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(6), settings.AutoDelay);
        data[8] = settings.OledInfo ? (byte)1 : (byte)0;
        return data;
    }

    private async Task VerifyTrackballSettings(ErgoMap map)
    {
        if (!map.HasTrackballSettings) throw new IOException("この設定には Device Hub 対応ファームウェアが必要です。");
        await VerifyRgbDevice(map);
    }

    public async Task<TrackballAutoLayer> ReadAutoLayer(ErgoMap map)
    {
        await VerifyTrackballSettings(map);
        return DecodeAutoLayer((await TrackballCommand(1))!, map.Layers.Length);
    }

    public async Task SaveAutoLayer(ErgoMap map, TrackballAutoLayer before, TrackballAutoLayer after)
    {
        if (before == after) return;
        if (after.Layer >= map.Layers.Length) throw new InvalidDataException("切替先のレイヤーを選んでください。");
        await VerifyTrackballSettings(map);
        byte beforeEnabled = before.Enabled ? (byte)1 : (byte)0, afterEnabled = after.Enabled ? (byte)1 : (byte)0;
        byte operation = 2;
        byte[] payload;
        if (before is { NormalThreshold: { } oldNormal, PrecisionThreshold: { } oldPrecision } &&
            after is { NormalThreshold: <= 7 and { } normal, PrecisionThreshold: <= 7 and { } precision })
        {
            operation = 6;
            payload = [beforeEnabled, before.Layer, oldNormal, oldPrecision, afterEnabled, after.Layer, normal, precision];
        }
        else if (before.NormalThreshold == null && before.PrecisionThreshold == null &&
                 after.NormalThreshold == null && after.PrecisionThreshold == null)
            payload = [beforeEnabled, before.Layer, afterEnabled, after.Layer];
        else throw new InvalidDataException("反応しきい値は通常・精密ともに 0～7 を選んでください。");

        if (DecodeAutoLayer((await TrackballCommand(operation, payload: payload))!, map.Layers.Length) != after)
            throw new IOException("自動切替の設定の読み戻しが一致しません。");
    }

    private static TrackballAutoLayer DecodeAutoLayer(byte[] data, int count)
    {
        bool separateThresholds = data[4] == 1;
        if (data[0] > 1 || data[1] >= count || (separateThresholds && (data[2] > 7 || data[3] > 7)))
            throw new IOException("Trackball 61 の自動切替設定が範囲外です。");
        return new(data[0] != 0, data[1], separateThresholds ? data[2] : null, separateThresholds ? data[3] : null);
    }

    public async Task<VialRgbSettings[]> ReadLayerRgb(ErgoMap map, VialRgbState capabilities)
    {
        await VerifyTrackballSettings(map);
        var settings = new VialRgbSettings[map.Layers.Length];
        for (byte layer = 0; layer < settings.Length; layer++)
            settings[layer] = DecodeLayerRgb((await TrackballCommand(3, layer))!, capabilities);
        return settings;
    }

    public async Task SaveLayerRgb(ErgoMap map, VialRgbState capabilities, byte layer, VialRgbSettings before, VialRgbSettings after)
    {
        if (before == after) return;
        if (layer >= map.Layers.Length || !ValidLayerRgb(after, capabilities))
            throw new InvalidDataException("本体の対応範囲内でレイヤーと LED 設定を選んでください。");
        await VerifyTrackballSettings(map);
        byte[] payload = [..EncodeLayerRgb(before), ..EncodeLayerRgb(after)];
        if (DecodeLayerRgb((await TrackballCommand(4, layer, payload))!, capabilities) != after)
            throw new IOException("レイヤー別 LED の設定の読み戻しが一致しません。");
    }

    private static bool ValidLayerRgb(VialRgbSettings settings, VialRgbState capabilities) =>
        settings == VialRgbSettings.Inherit || (settings.Effect != 1 && capabilities.Effects.Contains(settings.Effect) &&
            settings.Brightness <= capabilities.MaxBrightness);

    private static byte[] EncodeLayerRgb(VialRgbSettings settings) => [(byte)settings.Effect, (byte)(settings.Effect >> 8),
        settings.Speed, settings.Hue, settings.Saturation, settings.Brightness];

    private static VialRgbSettings DecodeLayerRgb(byte[] data, VialRgbState capabilities)
    {
        var result = new VialRgbSettings(BinaryPrimitives.ReadUInt16LittleEndian(data), data[2], data[3], data[4], data[5]);
        return ValidLayerRgb(result, capabilities) ? result : throw new IOException("本体のレイヤー別 LED 設定が範囲外です。");
    }

    private async Task<uint?> ReadLayoutOptions(bool hasOptions)
    {
        if (!hasOptions) return null;
        var reply = await Command(0x02, [0x02], 1);
        return BinaryPrimitives.ReadUInt32BigEndian(reply.AsSpan(3));
    }

    public async Task<(int Protocol, int Layers)> Identify()
    {
        var version = await Command(0x01, []);
        int protocol = BinaryPrimitives.ReadUInt16BigEndian(version.AsSpan(2));
        if (protocol is < 9 or > 13)
            throw new IOException($"未対応の VIA プロトコルです ({protocol})。対応範囲は 9～13 です。");
        var count = (await Command(0x11, []))[2];
        if (count is < 1 or > 32)
            throw new IOException($"レイヤー数が範囲外です ({count})。");
        return (protocol, count);
    }

    internal int PrivateCapacity { get; private set; }
    internal int PrivateMask { get; private set; }
    internal async Task<(int Layers, bool KeyDown)> LinkCommand(byte action, byte layer = 0,
        bool showColor = false, int rgb = 0)
    {
        byte[] args = [(byte)'D', (byte)'H', 1, action, layer, (byte)(showColor ? 1 : 0),
            (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb];
        var reply = await Command(0xD7, args, args.Length, hubExtension: true);
        if (reply[11] != 0xA5 || reply[12] is < 1 or > 32 || reply[13] > 1)
            throw new IOException("Ergo68 の連携応答を確認できません。専用ファームと対象レイヤーを確認してください。");
        PrivateCapacity = reply[14] == 0xb2 ? MapSignals.PrivateCount : 1;
        PrivateMask = PrivateCapacity == 1 ? reply[13] : reply[15] & 0x7f;
        return (reply[12], reply[13] == 1);
    }

    public async Task<ErgoMap> ReadMap()
    {
        var (protocol, count) = await Identify();
        var layout = ErgoLayout.Definition;
        VialIdentity? identity = null;
        bool hasRgb = false, hasTrackballSettings = false, hasTrackballMotion = false, hasTrackballMotionTuning = false;
        VialTapDance[]? tapDances = null;
        if (model.IsVial)
        {
            var (vialProtocol, uid, compressed) = await ReadVial();
            using var json = JsonDocument.Parse(VialCompression.Decode(compressed));
            var definition = new VialDefinition(json.RootElement, vialProtocol);
            var options = await ReadLayoutOptions(definition.HasOptions);
            layout = definition.CreateLayout(options.GetValueOrDefault());
            hasRgb = definition.HasRgb;
            identity = new(vialProtocol, uid, Convert.ToHexString(SHA256.HashData(compressed)), options);
            if (hasRgb && (await TrackballCommand(0)) is { } info && info[0] == count)
            {
                hasTrackballSettings = true;
                hasTrackballMotion = info[1] == 1 && info[2] == 4;
                hasTrackballMotionTuning = hasTrackballMotion && info[3] == 1;
            }
            if (vialProtocol >= 4)
            {
                tapDances = new VialTapDance[await ReadTapDanceCount()];
                for (byte index = 0; index < tapDances.Length; index++)
                    tapDances[index] = await ReadTapDance(index);
            }
        }
        var layers = new ushort[count][];
        var bytes = new byte[layout.Rows * layout.Columns * 2];
        if (bytes.Length * count > 65536)
            throw new IOException("キーマップのマトリクスサイズが範囲外です。");
        for (int layer = 0; layer < count; layer++)
        {
            for (int offset = 0; offset < bytes.Length; offset += 28)
            {
                int absolute = layer * bytes.Length + offset;
                byte size = (byte)Math.Min(28, bytes.Length - offset);
                var reply = await Command(0x12, [(byte)(absolute >> 8), (byte)absolute, size], 3);
                Array.Copy(reply, 5, bytes, offset, size);
            }
            layers[layer] = layout.Keys.Select(key =>
                BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan((key.Row * layout.Columns + key.Column) * 2))).ToArray();
        }
        return new ErgoMap(Path, protocol, layers, layout, identity, hasRgb, hasTrackballSettings, tapDances,
            hasTrackballMotion, hasTrackballMotionTuning);
    }

    public async Task SaveChanges(ErgoMap original, ushort[][] edited, VialTapDance[]? tapDances = null)
    {
        if (!StringComparer.OrdinalIgnoreCase.Equals(Path, original.Path) ||
            await Identify() != (original.Protocol, original.Layers.Length) ||
            model.IsVial != (original.Vial != null))
            throw new IOException("読み込み時と機器構成が変わりました。再読み込みしてください。");

        if (original.Vial is { } expected)
        {
            var (protocol, uid, compressed) = await ReadVial();
            var current = new VialIdentity(protocol, uid, Convert.ToHexString(SHA256.HashData(compressed)),
                await ReadLayoutOptions(expected.Options.HasValue));
            if (current != expected)
                throw new IOException("読み込み時と Vial の配列が変わりました。再読み込みしてください。");
        }

        var keys = original.Layout.Keys;
        if (edited.Length != original.Layers.Length || edited.Any(layer => layer.Length != keys.Length))
            throw new InvalidDataException("編集したキーマップのサイズが本体と一致しません。");
        if (tapDances is { Length: > 0 })
        {
            if (original.Vial is not { } identity || original.TapDances is not { } baseline || baseline.Length != tapDances.Length)
                throw new InvalidDataException("編集したタップダンスの枠数が本体と一致しません。");
            await SaveTapDances(baseline, tapDances, identity.Protocol);
        }
        for (int layer = 0; layer < edited.Length; layer++)
        for (int index = 0; index < keys.Length; index++)
        {
            ushort wanted = edited[layer][index], before = original.Layers[layer][index];
            if (wanted == before) continue;
            var key = keys[index];
            byte[] address = [(byte)layer, key.Row, key.Column];
            var current = await ReadKey(address);
            if (current != wanted)
            {
                if (current != before)
                    throw new IOException($"L{layer} 行{key.Row} 列{key.Column} は別の操作で変更されています。再読み込みしてください。");
                await Command(0x05, [.. address, (byte)(wanted >> 8), (byte)wanted], 5);
                if (await ReadKey(address) != wanted)
                    throw new IOException($"L{layer} 行{key.Row} 列{key.Column} の保存結果が一致しません。");
            }
            // If a later transfer fails, retry only entries that are still outstanding.
            original.Layers[layer][index] = wanted;
        }
    }

    private async Task<ushort> ReadKey(byte[] address)
    {
        var reply = await Command(0x04, address, 3);
        return BinaryPrimitives.ReadUInt16BigEndian(reply.AsSpan(5));
    }

    public void Dispose() => stream.Dispose();
}
