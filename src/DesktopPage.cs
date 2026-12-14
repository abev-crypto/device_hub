using System.Diagnostics;
using static G600Studio.Widgets;

namespace G600Studio;

internal sealed class DesktopPage : UserControl
{
    private readonly DesktopService service;
    private readonly List<DesktopProfile> profiles;
    private readonly ComboBox picker = Selector(270, "編集プロファイル");
    private readonly CheckBox enabled = new() { Text = "アプリ別プロファイルを有効にする", AutoSize = true };
    private readonly CheckBox notify = new() { Text = "切り替え時に通知", AutoSize = true };
    private readonly Button delete = ButtonFor("削除", 70);
    private readonly TextBox profileName = TextInput(220, "プロファイル名", 64);
    private readonly Label path = LabelFor("", 9, Muted);
    private readonly Label status = LabelFor("", 9, Muted);
    private readonly ComboBox mouse = Selector(156, "G600"), ergo = Selector(156, "Ergo68");
    private readonly ComboBox ball = Selector(156, "Trackball 61"), pad = Selector(156, "ゲームパッド");
    private readonly ComboBox gesture = Selector(156, "ジェスチャーキー");
    private readonly NumericUpDown distance = Number(80, 4, 400, 40, "反応距離");
    private readonly CheckBox colored = new() { Text = "Ergo68 の点灯色", AutoSize = true };
    private readonly LedColorField color = new("Ergo68 点灯色");
    private readonly ListBox macros = new() { Width = 490, Height = 142, IntegralHeight = false,
        BackColor = ControlColor, ForeColor = Ink, BorderStyle = BorderStyle.None, AccessibleName = "マクロ一覧" };
    private readonly System.Windows.Forms.Timer poll = new() { Interval = 750 };
    private int selected = -1;
    private bool loading;
    public bool HasUnsavedChanges { get; private set; }

    public DesktopPage(DesktopService service)
    {
        this.service = service;
        profiles = [.. service.Settings.Items];
        BackColor = Canvas;
        ForeColor = Ink;
        AutoScaleMode = AutoScaleMode.Inherit;
        enabled.Checked = service.Settings.Enabled;
        notify.Checked = service.Settings.Notify;
        var layout = OpaqueSurface(new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3,
            Padding = new Padding(22, 14, 16, 8), Margin = Padding.Empty }, Canvas);
        layout.ColumnStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        Controls.Add(layout);
        var header = Stack();
        header.Controls.Add(LabelFor("統合プロファイル", 21, Ink, true));
        header.Controls.Add(Line(enabled, notify));
        var add = ButtonFor("アプリを追加", 135);
        var browse = ButtonFor("exe から追加", 130);
        header.Controls.Add(Line(picker, add, browse, delete));
        layout.Controls.Add(header, 0, 0);
        var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Margin = Padding.Empty };
        layout.Controls.Add(scroll, 0, 1);
        var content = Stack();
        scroll.Controls.Add(content);
        var devices = Card();
        path.AutoEllipsis = true;
        path.AutoSize = false;
        path.Size = new(684, 24);
        path.UseMnemonic = false;
        devices.Controls.Add(Line(LabelFor("名前", 10, Muted), profileName, colored, color));
        devices.Controls.Add(path);
        AddOptions(mouse, ["指定なし", "モード 1", "モード 2", "モード 3"]);
        AddOptions(ergo, ["指定なし", .. Enumerable.Range(1, 31).Select(i => $"L{i}")]);
        AddOptions(ball, ["指定なし", .. Enumerable.Range(1, 9).Select(i => $"L{i}")]);
        AddOptions(pad, ["指定なし", "割り当てを停止", "L0", "L1", "L2", "L3"]);
        devices.Controls.Add(Line(Field("G600", mouse), Field("Ergo68", ergo),
            Field("Trackball 61", ball), Field("ゲームパッド", pad)));
        content.Controls.Add(devices);
        Space(content, 10);
        var actions = Card();
        actions.Controls.Add(LabelFor("ボールジェスチャーとマクロ", 14, Ink, true));
        AddOptions(gesture, ["オフ", .. Enumerable.Range(13, 12).Select(i => $"F{i}")]);
        actions.Controls.Add(Line(LabelFor("押しながら転がすキー", 10, Muted), gesture,
            LabelFor("反応距離", 10, Muted), distance, LabelFor("カウント", 10, Muted)));
        actions.Controls.Add(LabelFor("空きの F13～F24 を機器に割り当てて使います。ボールは通常のカーソル移動で操作します。", 9, Muted));
        var buttons = Stack();
        var create = ButtonFor("マクロを追加", 165);
        var edit = ButtonFor("編集", 165);
        var remove = ButtonFor("マクロを削除", 165);
        var browser = ButtonFor("ブラウザ用の例を追加", 165);
        edit.Enabled = remove.Enabled = false;
        macros.SelectedIndexChanged += (_, _) => edit.Enabled = remove.Enabled = macros.SelectedIndex >= 0;
        buttons.Controls.AddRange([create, edit, remove, browser]);
        actions.Controls.Add(Line(macros, buttons));
        content.Controls.Add(actions);
        var footer = Stack(new Padding(0, 10, 0, 0));
        var save = ButtonFor("このPCに保存", 145, true);
        var pin = ButtonFor("保存して一時固定", 172);
        var unpin = ButtonFor("固定を解除", 125);
        status.MaximumSize = new Size(735, 0);
        status.UseMnemonic = false;
        footer.Controls.Add(Line(save, pin, unpin));
        footer.Controls.Add(status);
        layout.Controls.Add(footer, 0, 2);

        picker.SelectionChangeCommitted += (_, _) => { Commit(); LoadItem(picker.SelectedIndex); };
        add.Click += (_, _) => PickApplication();
        browse.Click += (_, _) =>
        {
            using var dialog = new OpenFileDialog { Filter = "アプリケーション (*.exe)|*.exe" };
            if (dialog.ShowDialog(this) == DialogResult.OK) Add(dialog.FileName);
        };
        delete.Click += (_, _) =>
        {
            if (selected <= 0 || MessageBox.Show(this, "このプロファイルとマクロを削除しますか？", "Device Hub",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            profiles.RemoveAt(selected);
            LoadItem(0);
            Changed();
        };
        foreach (var choice in new[] { mouse, ergo, ball, pad, gesture })
            choice.SelectedIndexChanged += (_, _) => Changed();
        foreach (var check in new[] { enabled, notify, colored })
            check.CheckedChanged += (_, _) => Changed();
        profileName.TextChanged += (_, _) => Changed();
        distance.ValueChanged += (_, _) => Changed();
        color.Applied += _ => Changed();
        create.Click += (_, _) => EditMacro(-1);
        browser.Click += (_, _) => AddBrowserExamples();
        edit.Click += (_, _) => { if (macros.SelectedIndex >= 0) EditMacro(macros.SelectedIndex); };
        macros.DoubleClick += (_, _) => { if (macros.SelectedIndex >= 0) EditMacro(macros.SelectedIndex); };
        remove.Click += (_, _) =>
        {
            if (macros.SelectedIndex < 0) return;
            macros.Items.RemoveAt(macros.SelectedIndex);
            Changed();
        };
        save.Click += (_, _) => Save(false);
        pin.Click += (_, _) => Save(true);
        unpin.Click += (_, _) => { service.Pin(null); RefreshStatus(); };
        poll.Tick += (_, _) => RefreshStatus();
        VisibleChanged += (_, _) => poll.Enabled = Visible;
        LoadItem(0);
        RefreshStatus();
    }

    private static FlowLayoutPanel Line(params Control[] controls)
    {
        var row = Row();
        row.Controls.AddRange(controls);
        return row;
    }

    private static FlowLayoutPanel Field(string name, Control control)
    {
        var column = Stack();
        column.Margin = new Padding(0, 0, 16, 0);
        column.Controls.Add(LabelFor(name, 10, Muted));
        column.Controls.Add(control);
        return column;
    }

    private static void AddOptions(ComboBox box, string[] values) => box.Items.AddRange(values);

    private void RefreshStatus() => status.Text = (HasUnsavedChanges ? "未保存　" : "") + service.Status;

    private void Changed()
    {
        colored.Visible = ergo.SelectedIndex > 0;
        color.Visible = ergo.SelectedIndex > 0 && colored.Checked;
        if (loading) return;
        HasUnsavedChanges = true;
        RefreshStatus();
    }

    private void LoadItem(int index)
    {
        loading = true;
        selected = index;
        picker.Items.Clear();
        picker.Items.AddRange(profiles.ToArray());
        picker.SelectedIndex = index;
        var item = profiles[index];
        delete.Enabled = index != 0;
        profileName.Text = item.Name;
        path.Text = index == 0 ? "未登録のアプリに適用します。新規アプリは、この設定をコピーして追加します。" : item.Application;
        mouse.SelectedIndex = item.MouseMode;
        ergo.SelectedIndex = item.ErgoLayer;
        ball.SelectedIndex = item.BallLayer;
        pad.SelectedIndex = item.PadLayer + 2 ?? 0;
        colored.Checked = item.ErgoColor.HasValue;
        color.SetRgb(Color.FromArgb(unchecked((int)0xff000000) | (item.ErgoColor ?? 0x408bff)));
        gesture.SelectedIndex = Math.Max(0, item.GestureKey - 12);
        distance.Value = item.Distance;
        macros.Items.Clear();
        macros.Items.AddRange(item.Macros);
        Changed();
        loading = false;
    }

    private void Commit()
    {
        profiles[selected] = new(profileName.Text.Trim(), profiles[selected].Application, mouse.SelectedIndex,
            ergo.SelectedIndex, colored.Checked ? color.Value.Rgb.ToArgb() & 0xffffff : null, ball.SelectedIndex,
            pad.SelectedIndex == 0 ? null : pad.SelectedIndex - 2,
            gesture.SelectedIndex == 0 ? 0 : 12 + gesture.SelectedIndex, (int)distance.Value,
            macros.Items.Cast<DesktopMacro>().ToArray());
    }

    private void Save(bool pin)
    {
        Commit();
        try
        {
            var settings = new DesktopProfiles(pin || enabled.Checked, notify.Checked, [.. profiles]);
            service.Save(settings, pin ? selected : null);
            enabled.Checked = settings.Enabled;
            LoadItem(selected);
            HasUnsavedChanges = false;
            RefreshStatus();
        }
        catch (Exception e) { MessageBox.Show(this, e.Message, "プロファイルを保存できません"); }
    }

    private void Add(string file)
    {
        Commit();
        int index = profiles.FindIndex(p => string.Equals(p.Application, file, StringComparison.OrdinalIgnoreCase));
        if (index < 0)
        {
            var name = Path.GetFileNameWithoutExtension(file);
            profiles.Add(profiles[0] with { Name = name[..Math.Min(name.Length, 64)], Application = file });
            index = profiles.Count - 1;
            Changed();
        }
        LoadItem(index);
    }

    private void PickApplication()
    {
        using var dialog = new Form { Text = "起動中のアプリ", StartPosition = FormStartPosition.CenterParent,
            BackColor = Canvas, ForeColor = Ink, Font = Font, ClientSize = new Size(720, 390), MinimizeBox = false };
        var list = new ListBox { Dock = DockStyle.Fill, BackColor = Surface, ForeColor = Ink, HorizontalScrollbar = true };
        var choose = ButtonFor("選択", 110, true);
        choose.Dock = DockStyle.Bottom;
        choose.DialogResult = DialogResult.OK;
        dialog.AcceptButton = choose;
        dialog.Controls.AddRange([list, choose]);
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    if (process.Id == Environment.ProcessId || process.MainWindowHandle == 0) continue;
                    var file = DesktopService.Executable((uint)process.Id);
                    if (file.Length > 0) files.Add(file);
                }
                catch (InvalidOperationException) { }
                catch (System.ComponentModel.Win32Exception) { }
            }
        }
        foreach (var file in files.OrderBy(f => Path.GetFileName(f))) list.Items.Add(new AppOption(file));
        list.DoubleClick += (_, _) => dialog.DialogResult = DialogResult.OK;
        if (dialog.ShowDialog(this) == DialogResult.OK && list.SelectedItem is AppOption option) Add(option.File);
    }

    private sealed record AppOption(string File)
    {
        public override string ToString() => $"{Path.GetFileName(File)}　　{File}";
    }

    private void EditMacro(int index)
    {
        var existing = index < 0 ? null : (DesktopMacro)macros.Items[index];
        using var dialog = new MacroForm(existing);
        if (dialog.ShowDialog(this) != DialogResult.OK || dialog.Result == null) return;
        if (index < 0) index = macros.Items.Add(dialog.Result);
        else macros.Items[index] = dialog.Result;
        macros.SelectedIndex = index;
        if (!dialog.Result.Trigger.StartsWith('F')) SelectGestureKey();
        Changed();
    }

    private void AddBrowserExamples()
    {
        int before = macros.Items.Count;
        void Example(string name, string trigger, Keys key, int mods)
        {
            if (macros.Items.Cast<DesktopMacro>().Any(m => m.Trigger == trigger)) return;
            var action = new PadAction(PadActionType.Keyboard, (int)key, mods);
            macros.Items.Add(new DesktopMacro(name, trigger, [new(action, 50)]));
        }
        Example("前のタブ", "↑←", Keys.Tab, 3);
        Example("次のタブ", "↑→", Keys.Tab, 1);
        Example("戻る", "←", Keys.Left, 4);
        Example("進む", "→", Keys.Right, 4);
        if (macros.Items.Count == before) return;
        macros.SelectedIndex = before;
        SelectGestureKey();
        Changed();
    }

    private void SelectGestureKey()
    {
        if (gesture.SelectedIndex != 0) return;
        var taken = macros.Items.Cast<DesktopMacro>().Select(m => m.Trigger).ToHashSet();
        gesture.SelectedIndex = Enumerable.Range(1, 12).FirstOrDefault(i =>
            !taken.Contains($"F{i + 12}") && !service.LinkUses(i + 12));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) poll.Dispose();
        base.Dispose(disposing);
    }
}
