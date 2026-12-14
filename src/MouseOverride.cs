namespace G600Studio;

internal interface ILinkMouse : IDisposable
{
    string Path { get; }
    (int Profile, int DpiSlot, byte[] Raw) ReadActive();
    byte[] ReadProfile(int index);
    void SelectProfile(int index);
    void SelectDpi(int index);
}

// All methods run on the bridge worker. Keep the undo state until USB confirms restoration.
internal sealed class MouseOverride(Func<ILinkMouse> open)
{
    private sealed record Hold(string Path, int Profile, int Dpi, int Target, bool DpiOnly);
    private Hold? hold;
    private int? previousTarget;
    private bool restoringProfile;
    public bool Pending => hold != null;

    public bool TrySwitchMode(int target)
    {
        if (hold is not { DpiOnly: false } current || restoringProfile || target == current.Profile)
            return false;
        using var device = open();
        if (!StringComparer.OrdinalIgnoreCase.Equals(device.Path, current.Path) ||
            device.ReadActive().Profile != current.Target) return false;
        // Retain both possible physical states until the new mode is acknowledged.
        previousTarget = current.Target;
        hold = current with { Target = target };
        Select(device, target, false, target);
        previousTarget = null;
        return true;
    }

    public void Press(bool dpiOnly, int target)
    {
        if (hold != null) return;
        using var device = open();
        var before = device.ReadActive();
        if (before.Profile is < 0 or > 2) throw new IOException("G600 のモードを取得できません。");
        if (dpiOnly && device.ReadProfile(before.Profile)[14 + target] == 0)
            throw new IOException($"G600 の DPI スロット {target + 1} は無効です。");
        if ((dpiOnly ? before.DpiSlot : before.Profile) == target) return;
        hold = new(device.Path, before.Profile, before.DpiSlot, target, dpiOnly);
        restoringProfile = false;
        Select(device, target, dpiOnly, dpiOnly ? before.Profile : target);
    }

    public void Release()
    {
        if (hold is not { } h) return;
        using var device = open();
        if (!StringComparer.OrdinalIgnoreCase.Equals(device.Path, h.Path))
            throw new IOException("元の G600 の再接続を待っています。");
        var now = device.ReadActive();
        if (!h.DpiOnly && (now.Profile == h.Target || now.Profile == previousTarget))
        {
            restoringProfile = true;
            Select(device, h.Profile, false, h.Profile);
            now = device.ReadActive();
        }
        if (now.Profile == h.Profile && now.DpiSlot != h.Dpi &&
            (restoringProfile || (h.DpiOnly && now.DpiSlot == h.Target)))
            Select(device, h.Dpi, true, h.Profile);
        hold = null;
        previousTarget = null;
        restoringProfile = false;
    }

    private static void Select(ILinkMouse device, int slot, bool dpi, int profile)
    {
        for (int i = 0; i < 2; ++i)
        {
            if (dpi) device.SelectDpi(slot); else device.SelectProfile(slot);
            for (int read = 0; read < 8; ++read)
            {
                Thread.Sleep(25);
                var current = device.ReadActive();
                if (current.Profile == profile && (!dpi || current.DpiSlot == slot)) return;
                if (dpi && current.Profile != profile)
                    throw new IOException("G600 の使用中のモードが変わりました。");
            }
        }
        throw new IOException("G600 の切替を確認できませんでした。");
    }
}
