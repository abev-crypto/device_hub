using System.Buffers.Binary;

namespace G600Studio;

internal sealed record TrackballOledStatus(byte MaxFrames, byte SavedFrames, bool Enabled, uint Hash)
{
    internal const int Width = 128, Height = 32, FrameBytes = 2 + Width * Height / 8, MaximumFrames = 48;

    internal static uint HashData(ReadOnlySpan<byte> data)
    {
        uint hash = 2166136261;
        foreach (byte value in data) hash = unchecked((hash ^ value) * 16777619);
        return hash;
    }
}

internal sealed partial class ErgoDevice
{
    internal async Task<TrackballOledStatus?> ReadOledAnimation(ErgoMap map)
    {
        if (!map.HasTrackballSettings) return null;
        await VerifyTrackballSettings(map);
        var reply = await TrackballCommand(8);
        return reply == null ? null : DecodeOledStatus(reply);
    }

    internal async Task SaveOledAnimation(ErgoMap map, byte[] frames, IProgress<int> progress)
    {
        var capabilities = await ReadOledAnimation(map) ?? throw new IOException("OLED アニメーション対応ファームウェアが必要です。");
        int count = frames.Length / TrackballOledStatus.FrameBytes;
        if (count == 0 || count > capabilities.MaxFrames || frames.Length % TrackballOledStatus.FrameBytes != 0)
            throw new InvalidDataException("OLED のフレーム数が対応範囲外です。");
        for (int offset = 0; offset < frames.Length; offset += TrackballOledStatus.FrameBytes)
            if (BinaryPrimitives.ReadUInt16LittleEndian(frames.AsSpan(offset)) is < 45 or > 10000)
                throw new InvalidDataException("OLED のフレーム間隔が対応範囲外です。");

        uint hash = TrackballOledStatus.HashData(frames);
        byte[] metadata = [(byte)count, 0, 0, 0, 0];
        BinaryPrimitives.WriteUInt32LittleEndian(metadata.AsSpan(1), hash);
        await TrackballCommand(9, payload: metadata);
        const int chunkSize = 24;
        int displayed = 0;
        for (int offset = 0; offset < frames.Length; offset += chunkSize)
        {
            int length = Math.Min(chunkSize, frames.Length - offset);
            byte[] packet = new byte[length + 2];
            BinaryPrimitives.WriteUInt16LittleEndian(packet, (ushort)offset);
            frames.AsSpan(offset, length).CopyTo(packet.AsSpan(2));
            await TrackballCommand(10, payload: packet);
            int percent = (offset + length) * 100 / frames.Length;
            if (percent > displayed)
            {
                displayed = percent;
                progress.Report(percent);
            }
        }

        var saved = DecodeOledStatus((await TrackballCommand(11, payload: metadata))!);
        if (!saved.Enabled || saved.SavedFrames != count || saved.Hash != hash)
            throw new IOException("OLED アニメーションの保存結果が一致しません。");
    }

    internal async Task SetOledAnimationEnabled(ErgoMap map, bool enabled)
    {
        var current = await ReadOledAnimation(map) ?? throw new IOException("OLED アニメーション対応ファームウェアが必要です。");
        if (current.SavedFrames == 0) return;
        var saved = DecodeOledStatus((await TrackballCommand(12, payload: [enabled ? (byte)1 : (byte)0]))!);
        if (saved.Enabled != enabled || saved.SavedFrames != current.SavedFrames || saved.Hash != current.Hash)
            throw new IOException("OLED 表示設定の読み戻しが一致しません。");
    }

    private static TrackballOledStatus DecodeOledStatus(byte[] data)
    {
        if (data[0] != 1 || data[1] != TrackballOledStatus.Width || data[2] != TrackballOledStatus.Height ||
            data[3] is 0 or > TrackballOledStatus.MaximumFrames || data[4] > data[3] || data[5] > 1 || (data[4] == 0 && data[5] != 0))
            throw new IOException("OLED の応答がアプリと互換性のない形式です。");
        return new(data[3], data[4], data[5] == 1, BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(6)));
    }
}
