namespace G600Studio;

internal enum TrackballMotionMode : byte { Pointer, BlockAuto, DirectionKeys }

internal sealed record TrackballMotionProfile(TrackballMotionMode Mode, byte Right, byte DownRight, byte Down,
    byte DownLeft, byte Left, byte UpLeft, byte Up, byte UpRight, byte Distance = TrackballMotionProfile.DefaultDistance,
    bool Repeat = false)
{
    internal const byte MinDistance = 4, MaxDistance = 120, DefaultDistance = 24;

    internal byte[] Keys => [Right, DownRight, Down, DownLeft, Left, UpLeft, Up, UpRight];
    internal bool IsValid => Mode <= TrackballMotionMode.DirectionKeys && Distance is >= MinDistance and <= MaxDistance &&
        Keys.All(key => IsAssignableKey(key));

    internal static bool IsAssignableKey(int code) => code is 0 or (>= 0x04 and <= 0xa4) or (>= 0xa8 and <= 0xc2);

    internal static TrackballMotionProfile FromKeys(TrackballMotionMode mode, ReadOnlySpan<byte> keys) =>
        new(mode, keys[0], keys[1], keys[2], keys[3], keys[4], keys[5], keys[6], keys[7]);
}

internal sealed partial class ErgoDevice
{
    internal async Task<TrackballMotionProfile> ReadLayerMotion(ErgoMap map, byte layer)
    {
        await VerifyLayerMotion(map, layer);
        bool tuned = map.HasTrackballMotionTuning;
        return DecodeLayerMotion((await TrackballCommand(tuned ? (byte)15 : (byte)13, layer))!, tuned);
    }

    internal async Task SaveLayerMotion(ErgoMap map, byte layer, TrackballMotionProfile before, TrackballMotionProfile after)
    {
        if (before == after) return;
        if (!after.IsValid)
            throw new InvalidDataException("割り当てるキーと反応距離を対応範囲から選んでください。");

        bool tuned = map.HasTrackballMotionTuning;
        if (!tuned && (after.Distance != TrackballMotionProfile.DefaultDistance || after.Repeat))
            throw new IOException("反応距離と連続入力を設定するには、同梱ファームウェアに更新してください。");
        await VerifyLayerMotion(map, layer);
        byte[] payload = [.. EncodeLayerMotion(before, tuned), .. EncodeLayerMotion(after, tuned)];
        if (DecodeLayerMotion((await TrackballCommand(tuned ? (byte)16 : (byte)14, layer, payload))!, tuned) != after)
            throw new IOException("ボール動作の設定の読み戻しが一致しません。");
    }

    private async Task VerifyLayerMotion(ErgoMap map, byte layer)
    {
        if (!map.HasTrackballMotion)
            throw new IOException("ボール動作の設定には同梱ファームウェアの更新が必要です。");
        if (layer >= map.Layers.Length) throw new InvalidDataException("ボール動作を変更するレイヤーを選んでください。");
        await VerifyTrackballSettings(map);
    }

    private static byte[] EncodeLayerMotion(TrackballMotionProfile profile, bool tuned) => tuned
        ? [(byte)profile.Mode, .. profile.Keys, profile.Distance, profile.Repeat ? (byte)1 : (byte)0]
        : [(byte)profile.Mode, .. profile.Keys];

    private static TrackballMotionProfile DecodeLayerMotion(byte[] data, bool tuned)
    {
        var profile = TrackballMotionProfile.FromKeys((TrackballMotionMode)data[0], data.AsSpan(1, 8));
        if (tuned)
        {
            if (data[10] > 1) throw new IOException("Trackball 61 の連続入力設定が範囲外です。");
            profile = profile with { Distance = data[9], Repeat = data[10] == 1 };
        }
        if (!profile.IsValid)
            throw new IOException("Trackball 61 のボール動作設定が範囲外です。");
        return profile;
    }
}
