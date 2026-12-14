namespace G600Studio;

internal sealed partial class ErgoPage
{
    private sealed class SelectionDrag(Control owner, Point start, int? startKey, HashSet<int> startingKeys)
    {
        public Control Owner { get; set; } = owner;
        public Point Start { get; } = start;
        public Point Last { get; set; } = start;
        public int? StartKey { get; } = startKey;
        public HashSet<int> StartingKeys { get; } = startingKeys;
        public bool Active { get; set; }
        public Rectangle Marquee { get; set; }
    }

    private SelectionDrag? selectionDrag;

    private void SetupSelectionDrag()
    {
        EnableSelectionDrag(board);
        board.Paint += (_, e) =>
        {
            if (selectionDrag is not { Marquee: { IsEmpty: false } bounds }) return;
            using var pen = new Pen(DropOutline) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dash };
            e.Graphics.DrawRectangle(pen, bounds.X, bounds.Y, bounds.Width - 1, bounds.Height - 1);
        };
    }

    private void EnableSelectionDrag(Control source, int? index = null)
    {
        source.MouseDown += (_, e) =>
        {
            if (e.Button != MouseButtons.Left || !HasMap || busy || selectionDrag != null ||
                (ModifierKeys & (Keys.Control | Keys.Alt)) != Keys.Control) return;
            selectionDrag = new(source, board.PointToClient(source.PointToScreen(e.Location)), index, new(selectedKeys));
            source.Capture = true;
            if (!source.Capture) EndSelectionDrag();
        };
        source.MouseMove += (_, e) => MoveSelectionDrag(source, e);
        source.MouseUp += (_, e) =>
        {
            if (e.Button != MouseButtons.Left || selectionDrag?.Owner != source) return;
            if (selectionDrag.Active) MoveSelectionDrag(source, e);
            EndSelectionDrag();
        };
        source.MouseCaptureChanged += (_, _) =>
        {
            if (selectionDrag?.Owner == source && !source.Capture) EndSelectionDrag();
        };
    }

    private void MoveSelectionDrag(Control source, MouseEventArgs e)
    {
        if (selectionDrag is not { } drag || drag.Owner != source || (e.Button & MouseButtons.Left) == 0) return;
        var position = board.PointToClient(source.PointToScreen(e.Location));
        if (!drag.Active)
        {
            Size size = SystemInformation.DragSize;
            var deadZone = new Rectangle(drag.Start.X - size.Width / 2, drag.Start.Y - size.Height / 2, size.Width, size.Height);
            if (deadZone.Contains(position)) return;
            drag.Active = true;
            // Send mouse-up to the board so the source button cannot toggle its selection after the gesture.
            drag.Owner = board;
            board.Capture = true;
            if (!board.Capture) { EndSelectionDrag(); return; }
            tips.Hide(source);
        }

        if (drag.StartKey is int startKey)
        {
            var sweep = SelectionBounds(drag.Last, position);
            bool changed = selectedKeys.Add(startKey);
            for (int i = 0; i < caps.Length; i++)
            {
                if (!selectedKeys.Contains(i) && caps[i].Bounds.IntersectsWith(sweep) && DragPassesKey(caps[i], drag.Last, position))
                    changed |= selectedKeys.Add(i);
            }
            drag.Last = position;
            if (changed) RefreshSelection();
        }
        else
        {
            var bounds = Rectangle.Intersect(SelectionBounds(drag.Start, position), board.ClientRectangle);
            var before = drag.Marquee;
            drag.Marquee = bounds;
            var keys = new HashSet<int>(drag.StartingKeys);
            for (int i = 0; i < caps.Length; i++)
            {
                var hit = Rectangle.Intersect(bounds, caps[i].Bounds);
                if (hit.Width <= 0 || hit.Height <= 0) continue;
                hit.Offset(-caps[i].Left, -caps[i].Top);
                if (caps[i].Region?.IsVisible(hit) != false) keys.Add(i);
            }
            if (!selectedKeys.SetEquals(keys))
            {
                selectedKeys.Clear();
                selectedKeys.UnionWith(keys);
                RefreshSelection();
            }
            board.Invalidate(before.IsEmpty ? bounds : Rectangle.Union(before, bounds));
        }
    }

    private void EndSelectionDrag()
    {
        if (selectionDrag is not { } drag) return;
        selectionDrag = null;
        if (!drag.Marquee.IsEmpty) board.Invalidate(drag.Marquee);
        if (drag.Active && drag.Owner.Capture) drag.Owner.Capture = false;
    }

    private static Rectangle SelectionBounds(Point a, Point b) => Rectangle.FromLTRB(
        Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X) + 1, Math.Max(a.Y, b.Y) + 1);

    private static bool DragPassesKey(Button key, Point start, Point end)
    {
        int dx = end.X - start.X, dy = end.Y - start.Y;
        int steps = Math.Max(1, Math.Max(Math.Abs(dx), Math.Abs(dy)));
        for (int step = 0; step <= steps; step++)
        {
            float progress = (float)step / steps;
            var point = new Point(start.X + (int)MathF.Round(dx * progress), start.Y + (int)MathF.Round(dy * progress));
            if (key.Bounds.Contains(point) && key.Region?.IsVisible(point.X - key.Left, point.Y - key.Top) != false)
                return true;
        }
        return false;
    }
}
