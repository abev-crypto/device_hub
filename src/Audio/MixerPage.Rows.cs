using static G600Studio.Widgets;

namespace G600Studio.Audio;

internal sealed partial class MixerPage
{
    private sealed class AppRow
    {
        private readonly AppIdentity identity;
        private readonly ComboBox priority = Selector(100);
        private readonly ComboBox action = Selector(180);
        private readonly Label state = LabelFor("", 9, Muted);
        private readonly VolumeControl volume;
        public TableLayoutPanel View { get; } = AppGrid();

        public AppRow(MixerService service, AppIdentity identity, ToolTip tips)
        {
            this.identity = identity;
            View.Dock = DockStyle.Top;
            View.Height = 68;
            View.BackColor = Surface;
            View.Padding = new Padding(12, 0, 12, 4);
            View.Paint += (_, e) =>
            {
                using var divider = new SolidBrush(Canvas);
                e.Graphics.FillRectangle(divider, 0, View.Height - 4, View.Width, 4);
            };
            var app = Grid(-1, 0);
            var icon = new PictureBox
            {
                Size = new Size(24, 24), SizeMode = PictureBoxSizeMode.Zoom, Margin = new Padding(0, 0, 10, 0),
                Anchor = AnchorStyles.Left, Image = LoadIcon(identity.Path)
            };
            if (icon.Image == null) icon.Image = SystemIcons.Application.ToBitmap();
            icon.Disposed += (_, _) => icon.Image?.Dispose();
            app.Controls.Add(icon);
            var labels = Grid(0);
            labels.RowCount = 2;
            labels.RowStyles.Add(new(SizeType.Percent, 100));
            var name = LabelFor(identity.Name, 10, Ink, true);
            name.AutoSize = state.AutoSize = false;
            name.AutoEllipsis = state.AutoEllipsis = true;
            name.Dock = state.Dock = DockStyle.Fill;
            name.TextAlign = ContentAlignment.BottomLeft;
            name.Margin = state.Margin = new Padding(0, 0, 5, 0);
            name.UseMnemonic = false;
            tips.SetToolTip(name, identity.Path ?? identity.Key);
            labels.Controls.Add(name);
            labels.Controls.Add(state);
            app.Controls.Add(labels);
            View.Controls.Add(app);

            volume = new VolumeControl(identity.Name);
            volume.Margin = new Padding(0, 0, 14, 0);
            View.Controls.Add(volume);
            priority.Items.AddRange(["0 · 通常", "1 · 低", "2 · 中", "3 · 高", "4 · 最優先"]);
            action.Items.AddRange(["そのまま", "消音", "フェードして消音", "一時停止", "フェードして一時停止"]);
            priority.Anchor = action.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            priority.Margin = new Padding(0, 0, 12, 0);
            action.Margin = Padding.Empty;
            priority.AccessibleName = $"{identity.Name} の優先度";
            action.AccessibleName = $"{identity.Name} の割り込み動作";
            View.Controls.Add(priority);
            View.Controls.Add(action);
            priority.SelectionChangeCommitted += (_, _) => ChangePriority(priority.SelectedIndex);
            action.SelectionChangeCommitted += (_, _) => ChangeAction((Interruption)action.SelectedIndex);
            volume.Changed += value =>
            {
                if (value != null) service.UpdateApp(identity, rule => rule with { Volume = value });
                else ChangeMute(volume.Muted);
            };

            void ChangePriority(int value) => service.UpdateApp(identity, rule => rule with { Priority = value });
            void ChangeAction(Interruption value) => service.UpdateApp(identity, rule => rule with { Action = value });
            void ChangeMute(bool muted) => service.UpdateApp(identity, rule => rule with { Muted = muted });
        }

        public bool Matches(string query) => identity.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
            identity.Key.Contains(query, StringComparison.OrdinalIgnoreCase);

        private static Bitmap? LoadIcon(string? path)
        {
            if (path == null || !File.Exists(path)) return null;
            try
            {
                using var icon = Icon.ExtractAssociatedIcon(path);
                return icon?.ToBitmap();
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException
                or System.ComponentModel.Win32Exception) { return null; }
        }

        public void Sync(AppRule rule, AppMonitor? monitor)
        {
            if (!priority.DroppedDown) priority.SelectedIndex = rule.Priority;
            if (!action.DroppedDown) action.SelectedIndex = (int)rule.Action;
            bool muted = rule.Muted ?? monitor?.NormalMuted ?? false;
            volume.Sync(rule.Volume ?? monitor?.NormalVolume ?? 1, muted, monitor?.Peak ?? 0);
            (state.Text, state.ForeColor) = (muted, monitor) switch
            {
                (true, _) => ("ミュート", Muted),
                (_, { Paused: true }) => ("一時停止中", Alert),
                (_, { Fading: true, Interrupted: true }) => ("フェードアウト中", Alert),
                (_, { Interrupted: true }) => ("割り込みで消音中", Alert),
                (_, { Fading: true }) => ("フェードイン中", Accent),
                (_, { Peak: >= 0.002f }) => ("音声出力中", Accent),
                (_, { Online: true }) => ("待機中", Muted),
                _ => ("音声セッションなし", Muted)
            };
        }
    }

    private sealed class VolumeControl : TableLayoutPanel
    {
        private readonly TrackBar slider = new()
        {
            AutoSize = false, Height = 28, TickStyle = TickStyle.None, Maximum = 100, LargeChange = 5,
            Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = Padding.Empty
        };
        private readonly Label value = LabelFor("100%", 10, Ink);
        private readonly Button mute = ButtonFor("", 40);
        private readonly Panel meter = new() { Height = 3, BackColor = ControlColor };
        private readonly Panel level = new() { Dock = DockStyle.Left, Width = 0, BackColor = Accent };
        public event Action<float?>? Changed;
        public bool Muted { get; private set; }

        public VolumeControl(string name)
        {
            Dock = DockStyle.Fill;
            Margin = Padding.Empty;
            BackColor = Surface;
            ColumnCount = 3;
            RowCount = 1;
            ColumnStyles.Add(new(SizeType.Percent, 100));
            ColumnStyles.Add(new(SizeType.Absolute, 54));
            ColumnStyles.Add(new(SizeType.Absolute, 40));
            RowStyles.Add(new(SizeType.Percent, 100));
            var track = new Panel { Height = 34, Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = Padding.Empty };
            slider.Dock = DockStyle.Top;
            slider.AccessibleName = $"{name} の音量";
            meter.Dock = DockStyle.Bottom;
            meter.Controls.Add(level);
            track.Controls.Add(slider);
            track.Controls.Add(meter);
            Controls.Add(track);
            value.Anchor = AnchorStyles.None;
            value.Margin = Padding.Empty;
            Controls.Add(value);
            mute.Anchor = AnchorStyles.None;
            mute.Margin = Padding.Empty;
            mute.Font = new Font("Segoe MDL2 Assets", 13);
            mute.AccessibleName = $"{name} のミュート切り替え";
            Controls.Add(mute);
            slider.Scroll += (_, _) =>
            {
                value.Text = $"{slider.Value}%";
                Changed?.Invoke(slider.Value / 100f);
            };
            mute.Click += (_, _) =>
            {
                SetMuted(!Muted);
                Changed?.Invoke(null);
            };
            SetMuted(false);
        }

        private void SetMuted(bool muted)
        {
            Muted = muted;
            mute.Text = muted ? "\uE74F" : "\uE767";
            Highlight(mute, muted);
        }

        public void Sync(float? volume, bool muted, float peak)
        {
            if (!slider.Capture)
            {
                slider.Value = (int)Math.Round(Math.Clamp(volume ?? 0, 0, 1) * 100);
                value.Text = volume == null ? "—" : $"{slider.Value}%";
            }
            if (Muted != muted) SetMuted(muted);
            level.Width = Math.Max((int)(meter.Width * Math.Clamp(peak, 0, 1)), (int)(level.Width * 0.72));
        }
    }
}
