using static G600Studio.Widgets;

namespace G600Studio.Audio;

internal sealed partial class MixerPage : UserControl
{
    private const string NoApps = "音を再生するか、アプリの実行ファイルを追加してください。";
    private readonly MixerService service;
    private readonly System.Windows.Forms.Timer refresh = new() { Interval = 100 };
    private readonly ToolTip tips = new();
    private readonly TableLayoutPanel output = Grid(55, 45);
    private readonly TableLayoutPanel options = Grid(-1, -1, -1, -1, 0);
    private readonly Button add = ButtonFor("＋ アプリを追加", 145, true);
    private readonly Button legacy = ButtonFor("単体版の自動起動を解除", 195);
    private readonly Label status = LabelFor("", 10, Muted);
    private readonly ComboBox devices = Selector(320, "Windows の既定の出力");
    private readonly VolumeControl master = new("既定の出力");
    private readonly CheckBox enabled = new() { Text = "優先度制御", AutoSize = true };
    private readonly CheckBox resume = new() { Text = "一時停止したメディアを再開", AutoSize = true };
    private readonly NumericUpDown fade = Number(76, 0.2m, 2m, label: "フェード時間（秒）", increment: 0.05m, decimals: 2);
    private readonly TextBox search = TextInput(284, "アプリを検索", hint: "アプリ名・実行ファイル名");
    private readonly Panel list = new() { Dock = DockStyle.Fill, AutoScroll = true, Margin = Padding.Empty };
    private readonly Label empty = LabelFor(NoApps, 10, Muted);
    private readonly Dictionary<string, AppRow> rows = new(StringComparer.OrdinalIgnoreCase);
    private PlaybackDevice[] choices = [];
    private string? defaultId;
    private bool syncing;

    public MixerPage(MixerService service)
    {
        this.service = service;
        service.Start();
        AutoScaleMode = AutoScaleMode.Inherit;
        BackColor = Canvas;
        ForeColor = Ink;
        var layout = OpaqueSurface(new TableLayoutPanel
        {
            Dock = DockStyle.Fill, Padding = new Padding(22, 16, 22, 16), ColumnCount = 1, RowCount = 7
        }, Canvas);
        layout.ColumnStyles.Add(new(SizeType.Percent, 100));
        foreach (int height in new[] { 48, 36, 92, 54, 44, 30 }) layout.RowStyles.Add(new(SizeType.Absolute, height));
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        Controls.Add(layout);

        var header = Grid(0, -1, -1);
        header.Controls.Add(LabelFor("オーディオミキサー", 21, Ink, true));
        header.Controls.Add(legacy);
        header.Controls.Add(add);
        layout.Controls.Add(header);
        status.AutoSize = false;
        status.AutoEllipsis = true;
        status.UseMnemonic = false;
        status.Dock = DockStyle.Fill;
        layout.Controls.Add(status);

        output.BackColor = Surface;
        output.Padding = new Padding(14, 10, 14, 10);
        output.RowCount = 2;
        output.RowStyles.Clear();
        output.RowStyles.Add(new(SizeType.AutoSize));
        output.RowStyles.Add(new(SizeType.Percent, 100));
        output.Controls.Add(LabelFor("Windows の既定の出力", 10, Muted, true));
        output.Controls.Add(LabelFor("マスター音量", 10, Muted, true));
        devices.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        devices.Margin = new Padding(0, 0, 24, 0);
        devices.DropDownWidth = 540;
        output.Controls.Add(devices);
        output.Controls.Add(master);
        layout.Controls.Add(output);

        options.BackColor = Surface;
        options.Padding = new Padding(12, 0, 12, 0);
        enabled.Margin = resume.Margin = new Padding(3, 0, 24, 0);
        var caption = LabelFor("フェード時間", 10, Muted);
        var seconds = LabelFor("秒", 10, Muted);
        caption.Margin = seconds.Margin = new Padding(4, 0, 4, 0);
        foreach (Control item in new Control[] { enabled, resume, caption, fade, seconds })
        {
            item.Anchor = AnchorStyles.Left;
            options.Controls.Add(item);
        }
        layout.Controls.Add(options);

        var filter = Grid(-1, -1, 0);
        filter.Padding = new Padding(12, 8, 12, 0);
        var searchLabel = LabelFor("アプリを検索", 10, Muted);
        searchLabel.Anchor = search.Anchor = AnchorStyles.Left;
        searchLabel.Margin = new Padding(0, 0, 12, 0);
        search.Margin = Padding.Empty;
        search.TextChanged += (_, _) =>
        {
            list.AutoScrollPosition = Point.Empty;
            ApplyFilter();
        };
        filter.Controls.Add(searchLabel);
        filter.Controls.Add(search);
        layout.Controls.Add(filter);

        var headings = AppGrid();
        headings.Padding = new Padding(12, 0, 12 + SystemInformation.VerticalScrollBarWidth, 0);
        foreach (var title in new[] { "アプリ", "通常音量", "優先度", "割り込み時の動作" })
        {
            var label = LabelFor(title, 10, Muted, true);
            label.Anchor = AnchorStyles.Left | AnchorStyles.Bottom;
            headings.Controls.Add(label);
        }
        layout.Controls.Add(headings);
        empty.Location = new Point(12, 18);
        list.Controls.Add(empty);
        layout.Controls.Add(list);

        devices.SelectionChangeCommitted += (_, _) =>
        {
            if (devices.SelectedItem is not PlaybackDevice choice || choice.Id == defaultId) return;
            master.Enabled = false;
            service.SelectOutput(choice.Id);
        };
        master.Changed += value => { if (defaultId != null) service.SetMaster(defaultId, value); };
        enabled.Click += (_, _) => SetPriority(enabled.Checked);
        resume.Click += (_, _) => SetResume(resume.Checked);
        fade.ValueChanged += (_, _) => { if (!syncing) SetFade((int)(fade.Value * 1000)); };
        add.Click += (_, _) => AddApp();
        legacy.Click += (_, _) => DisableStandaloneStartup();
        tips.SetToolTip(legacy, "次回のサインインから単体版の Priority Mixer を起動しません。");
        tips.SetToolTip(enabled, "優先度が高いアプリから音が出たとき、低いアプリに割り込み動作を適用します。");
        refresh.Tick += (_, _) => Sync();
        VisibleChanged += (_, _) =>
        {
            refresh.Enabled = Visible;
            if (Visible)
            {
                legacy.Visible = StandaloneStartup.Registered;
                Sync();
            }
        };
        add.Enabled = options.Enabled = output.Enabled = false;
        refresh.Start();
        legacy.Visible = StandaloneStartup.Registered;
        Sync();
    }

    private void Sync()
    {
        if (service.Snapshot is not { } snapshot)
        {
            if (!service.Running || status.Text == "") ShowStatus(service.Error ?? "出力デバイスを確認しています…", !service.Running);
            return;
        }
        options.Enabled = output.Enabled = add.Enabled = true;
        var settings = snapshot.Settings;
        syncing = true;
        enabled.Checked = settings.Enabled;
        resume.Checked = settings.ResumePlayback;
        if (!fade.ContainsFocus) fade.Value = settings.FadeMilliseconds / 1000m;
        syncing = false;
        SyncOutput(snapshot);
        SyncRows(snapshot);
        string? error = service.Error ?? snapshot.Error;
        ShowStatus(error ?? (!settings.Enabled ? "優先度制御はオフです" :
            snapshot.Leaders.Length == 0 ? "アプリの音声を監視中" : $"優先再生中　{string.Join("、", snapshot.Leaders)}"), error != null);
    }

    private void SetPriority(bool value) => service.Update(s => s with { Enabled = value });
    private void SetResume(bool value) => service.Update(s => s with { ResumePlayback = value });
    private void SetFade(int value) => service.Update(s => s with { FadeMilliseconds = value });

    private void ShowStatus(string text, bool error)
    {
        status.Text = text;
        status.ForeColor = error ? Alert : enabled.Checked ? Accent : Muted;
    }

    private void SyncOutput(MixerSnapshot snapshot)
    {
        if (devices.DroppedDown) return;
        if (!choices.SequenceEqual(snapshot.Devices))
        {
            choices = snapshot.Devices;
            devices.BeginUpdate();
            devices.Items.Clear();
            devices.Items.AddRange(choices);
            devices.EndUpdate();
        }
        defaultId = snapshot.DefaultId;
        devices.Enabled = choices.Length != 0;
        devices.SelectedIndex = Array.FindIndex(choices, d => d.Id == defaultId);
        master.Enabled = defaultId != null;
        master.Sync(defaultId == null ? null : snapshot.MasterVolume, snapshot.MasterMuted, snapshot.MasterPeak);
    }

    private void SyncRows(MixerSnapshot snapshot)
    {
        var apps = snapshot.Settings.Apps;
        if (apps.Count != rows.Count)
        {
            list.SuspendLayout();
            foreach (var rule in apps.Values.OrderBy(r => r.Identity.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                if (!rows.TryGetValue(rule.Identity.Key, out var row))
                {
                    row = new AppRow(service, rule.Identity, tips);
                    rows.Add(rule.Identity.Key, row);
                    list.Controls.Add(row.View);
                }
                row.View.BringToFront();
            }
            ApplyFilter();
            list.ResumeLayout();
        }
        foreach (var (key, rule) in apps) rows[key].Sync(rule, snapshot.Monitor.GetValueOrDefault(key));
    }

    private void ApplyFilter()
    {
        string query = search.Text.Trim();
        bool anyMatch = false;
        list.SuspendLayout();
        foreach (var row in rows.Values)
        {
            bool matches = row.Matches(query);
            row.View.Visible = matches;
            anyMatch |= matches;
        }
        empty.Text = query.Length == 0 ? NoApps : "一致するアプリがありません。";
        empty.Visible = !anyMatch;
        list.ResumeLayout();
    }

    private void AddApp()
    {
        using var dialog = new OpenFileDialog { Title = "アプリの実行ファイルを選ぶ", Filter = "アプリケーション (*.exe)|*.exe" };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        var identity = AppIdentity.FromExecutable(Path.GetFileName(dialog.FileName), dialog.FileName);
        service.UpdateApp(identity, rule => rule with { Identity = identity });
    }

    private void DisableStandaloneStartup()
    {
        try
        {
            StandaloneStartup.Unregister();
            legacy.Visible = StandaloneStartup.Registered;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            MessageBox.Show(this, ex.Message, "単体版の自動起動を解除できませんでした");
        }
    }

    private static TableLayoutPanel Grid(params int[] widths)
    {
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = widths.Length, RowCount = 1, Margin = Padding.Empty };
        foreach (int width in widths)
            grid.ColumnStyles.Add(width < 0 ? new ColumnStyle(SizeType.AutoSize) : new ColumnStyle(SizeType.Percent, width == 0 ? 100 : width));
        grid.RowStyles.Add(new(SizeType.Percent, 100));
        return grid;
    }

    private static TableLayoutPanel AppGrid()
    {
        var grid = Grid(26, 34, 16, 24);
        grid.Padding = new Padding(12, 0, 12, 0);
        return grid;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            refresh.Dispose();
            tips.Dispose();
        }
        base.Dispose(disposing);
    }
}
