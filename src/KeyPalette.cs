namespace G600Studio;

internal sealed class KeyPalette : Control
{
    private readonly VScrollBar scroll = new() { Dock = DockStyle.Right, TabStop = false };
    private readonly ToolTip tips = new();
    private KeyChoice[] entries = [];
    private int selected = -1, hovered = -1;
    private int TileSize => LogicalToDeviceUnits(51);
    private int Gap => LogicalToDeviceUnits(4);
    private int Pitch => TileSize + Gap;
    private int Columns => Math.Max(1, (ClientSize.Width - scroll.Width - Gap) / Pitch);
    private int VisibleRows => Math.Max(1, ClientSize.Height / Pitch);

    internal event EventHandler? SelectedChanged, AssignRequested;
    internal IReadOnlyList<KeyChoice> Choices => entries;
    internal KeyChoice? SelectedChoice => selected >= 0 ? entries[selected] : null;

    internal KeyPalette()
    {
        Dock = DockStyle.Fill;
        DoubleBuffered = true;
        TabStop = true;
        SetStyle(ControlStyles.Selectable | ControlStyles.StandardDoubleClick, true);
        AccessibleName = "割り当てるキーの候補";
        Controls.Add(scroll);
        scroll.ValueChanged += (_, _) => { hovered = -1; tips.Hide(this); Invalidate(); };
    }

    internal void SetChoices(IEnumerable<KeyChoice> choices)
    {
        entries = choices.ToArray();
        scroll.Value = 0;
        selected = entries.Length > 0 ? 0 : -1;
        hovered = -1;
        tips.Hide(this);
        UpdateScroll();
        SelectedChanged?.Invoke(this, EventArgs.Empty);
    }

    internal void SelectChoice(KeyChoice choice)
    {
        int index = Array.IndexOf(entries, choice);
        if (index >= 0) SelectIndex(index);
    }

    internal KeyChoice? At(Point point)
    {
        int index = IndexAt(point);
        return index < 0 ? null : entries[index];
    }

    private int IndexAt(Point point)
    {
        int x = point.X - Gap, y = point.Y - Gap;
        if (x < 0 || y < 0 || point.X >= ClientSize.Width - scroll.Width || x % Pitch >= TileSize || y % Pitch >= TileSize) return -1;
        int column = x / Pitch;
        int index = (scroll.Value + y / Pitch) * Columns + column;
        return column < Columns && index < entries.Length ? index : -1;
    }

    private void SelectIndex(int index)
    {
        if (index < 0 || index >= entries.Length) return;
        selected = index;
        int row = index / Columns;
        if (row < scroll.Value) scroll.Value = row;
        else if (row >= scroll.Value + VisibleRows) ScrollTo(row - VisibleRows + 1);
        Invalidate();
        SelectedChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ScrollTo(int row) => scroll.Value = Math.Clamp(row, 0, Math.Max(0, scroll.Maximum - scroll.LargeChange + 1));

    private void UpdateScroll()
    {
        int rows = (entries.Length + Columns - 1) / Columns;
        scroll.LargeChange = VisibleRows;
        scroll.Maximum = Math.Max(0, rows - 1);
        scroll.Enabled = rows > VisibleRows;
        ScrollTo(scroll.Value);
        Invalidate();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (scroll.Parent == this) UpdateScroll();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        int columns = Columns;
        int first = scroll.Value * columns;
        int last = Math.Min(entries.Length, first + (VisibleRows + 1) * columns);
        using var normal = new SolidBrush(Color.FromArgb(48, 60, 74));
        using var highlight = new SolidBrush(Color.FromArgb(118, 225, 196));
        using var border = new Pen(Color.FromArgb(79, 96, 115));
        for (int index = first; index < last; index++)
        {
            int offset = index - first;
            var rect = new Rectangle(Gap + offset % columns * Pitch, Gap + offset / columns * Pitch, TileSize, TileSize);
            bool active = index == selected;
            e.Graphics.FillRectangle(active ? highlight : normal, rect);
            e.Graphics.DrawRectangle(border, rect.X, rect.Y, rect.Width - 1, rect.Height - 1);
            rect.Inflate(-3, -3);
            var choice = entries[index];
            TextRenderer.DrawText(e.Graphics, choice.LayerCommand?.Name ?? choice.Legend ?? choice.Label, Font, rect,
                active ? BackColor : ForeColor, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left && IndexAt(e.Location) is var index && index >= 0)
        {
            Focus();
            SelectIndex(index);
        }
        base.OnMouseDown(e);
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        if (e.Button == MouseButtons.Left && IndexAt(e.Location) >= 0) AssignRequested?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int index = IndexAt(e.Location);
        if (index == hovered || e.Button != MouseButtons.None) return;
        hovered = index;
        tips.Hide(this);
        if (index >= 0) tips.Show(entries[index].Display, this, e.X + Gap, e.Y + TileSize / 2, 4000);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        hovered = -1;
        tips.Hide(this);
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        ScrollTo(scroll.Value - e.Delta / 120 * 2);
    }

    protected override bool IsInputKey(Keys keyData) =>
        (keyData & Keys.KeyCode) is Keys.Left or Keys.Right or Keys.Up or Keys.Down or Keys.Enter || base.IsInputKey(keyData);

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (entries.Length == 0) return;
        int delta = e.KeyCode switch
        {
            Keys.Left => -1, Keys.Right => 1, Keys.Up => -Columns, Keys.Down => Columns, _ => 0
        };
        if (delta != 0) SelectIndex(Math.Clamp(selected + delta, 0, entries.Length - 1));
        else if (e.KeyCode == Keys.Enter) AssignRequested?.Invoke(this, EventArgs.Empty);
        else return;
        e.Handled = true;
        e.SuppressKeyPress = true;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) tips.Dispose();
        base.Dispose(disposing);
    }
}
