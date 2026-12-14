namespace G600Studio;

internal readonly record struct ErgoKey(byte Row, byte Column, float X, float Y, float Height,
    float Width = 1, float Rotation = 0, float OriginX = 0, float OriginY = 0)
{
    public int Cell => Row * ErgoLayout.Columns + Column;
}

internal static class ErgoLayout
{
    public const int Columns = 7;
    public const int Cells = 10 * Columns;

    // QMK keyboards/yushakobo/ergo68/keyboard.json, LAYOUT order (right columns are mirrored).
    public static readonly ErgoKey[] Keys =
    [
        new(0, 0, 0f, 0.6f, 1),
        new(0, 1, 1f, 0.6f, 1),
        new(0, 2, 2f, 0.2f, 1),
        new(0, 3, 3f, 0f, 1),
        new(0, 4, 4f, 0.2f, 1),
        new(0, 5, 5f, 0.4f, 1),
        new(5, 5, 10f, 0.4f, 1),
        new(5, 4, 11f, 0.2f, 1),
        new(5, 3, 12f, 0f, 1),
        new(5, 2, 13f, 0.2f, 1),
        new(5, 1, 14f, 0.6f, 1),
        new(5, 0, 15f, 0.6f, 1),

        new(1, 0, 0f, 1.6f, 1),
        new(1, 1, 1f, 1.6f, 1),
        new(1, 2, 2f, 1.2f, 1),
        new(1, 3, 3f, 1f, 1),
        new(1, 4, 4f, 1.2f, 1),
        new(1, 5, 5f, 1.4f, 1),
        new(1, 6, 6f, 0.8f, 1),
        new(6, 6, 9f, 0.8f, 1),
        new(6, 5, 10f, 1.4f, 1),
        new(6, 4, 11f, 1.2f, 1),
        new(6, 3, 12f, 1f, 1),
        new(6, 2, 13f, 1.2f, 1),
        new(6, 1, 14f, 1.6f, 1),
        new(6, 0, 15f, 1.6f, 1),

        new(2, 0, 0f, 2.6f, 1),
        new(2, 1, 1f, 2.6f, 1),
        new(2, 2, 2f, 2.2f, 1),
        new(2, 3, 3f, 2f, 1),
        new(2, 4, 4f, 2.2f, 1),
        new(2, 5, 5f, 2.4f, 1),
        new(2, 6, 6f, 1.8f, 1),
        new(7, 6, 9f, 1.8f, 1),
        new(7, 5, 10f, 2.4f, 1),
        new(7, 4, 11f, 2.2f, 1),
        new(7, 3, 12f, 2f, 1),
        new(7, 2, 13f, 2.2f, 1),
        new(7, 1, 14f, 2.6f, 1),
        new(7, 0, 15f, 2.6f, 1),

        new(3, 0, 0f, 3.6f, 1),
        new(3, 1, 1f, 3.6f, 1),
        new(3, 2, 2f, 3.2f, 1),
        new(3, 3, 3f, 3f, 1),
        new(3, 4, 4f, 3.2f, 1),
        new(3, 5, 5f, 3.4f, 1),
        new(3, 6, 6f, 2.8f, 1),
        new(8, 6, 9f, 2.8f, 1),
        new(8, 5, 10f, 3.4f, 1),
        new(8, 4, 11f, 3.2f, 1),
        new(8, 3, 12f, 3f, 1),
        new(8, 2, 13f, 3.2f, 1),
        new(8, 1, 14f, 3.6f, 1),
        new(8, 0, 15f, 3.6f, 1),

        new(4, 0, 0f, 4.6f, 1),
        new(4, 1, 1f, 4.6f, 1),
        new(4, 2, 2f, 4.2f, 1),
        new(4, 3, 3.5f, 4.2f, 1),
        new(4, 4, 4.5f, 4.4f, 1),
        new(4, 5, 5.5f, 4.4f, 2),
        new(4, 6, 6.5f, 4.6f, 2),
        new(9, 6, 8.5f, 4.6f, 2),
        new(9, 5, 9.5f, 4.4f, 2),
        new(9, 4, 10.5f, 4.4f, 1),
        new(9, 3, 11.5f, 4.2f, 1),
        new(9, 2, 13f, 4.2f, 1),
        new(9, 1, 14f, 4.6f, 1),
        new(9, 0, 15f, 4.6f, 1),
    ];

    public static KeyboardLayout Definition { get; } = new(10, Columns, Keys, []);
}

internal sealed record KeyboardLayout(int Rows, int Columns, ErgoKey[] Keys, KeyChoice[] CustomKeys);

internal readonly record struct KeyMapSlot(int Layer, int Key)
{
    public bool TransferTo(ushort[][] map, KeyMapSlot destination, bool copy)
    {
        ushort from = map[Layer][Key], to = map[destination.Layer][destination.Key];
        if (from == to) return false;
        map[destination.Layer][destination.Key] = from;
        if (!copy) map[Layer][Key] = to;
        return true;
    }
}

internal sealed record KeyboardModel(string Name, string UsbId, bool IsVial = false)
{
    public static KeyboardModel Ergo68 { get; } = new("Ergo68", "vid_3265&pid_0011");
    public static KeyboardModel Trackball61 { get; } = new("Trackball 61 V3.1", "vid_414d&pid_414e", true);
}
