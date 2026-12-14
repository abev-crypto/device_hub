using static G600Studio.Widgets;

namespace G600Studio;

internal sealed class MacroForm : Form
{
    private readonly TextBox name = TextInput(270, "マクロ名", 64);
    private readonly ComboBox trigger = Selector(160, "起動操作");
    private readonly ComboBox kind = Selector(176, "手順の種類");
    private readonly Button record = ButtonFor("キーを入力", 170);
    private readonly NumericUpDown duration = Number(92, 1, 60000, 50, "手順の時間 (ms)");
    private readonly ListBox steps = new() { Width = 505, Height = 222, IntegralHeight = false,
        BackColor = Surface, ForeColor = Ink, BorderStyle = BorderStyle.None, AccessibleName = "マクロの実行順" };
    private PadAction? shortcut;
    private bool capturing;
    public DesktopMacro? Result { get; private set; }

    public MacroForm(DesktopMacro? macro)
    {
        Text = macro == null ? "マクロを追加" : "マクロを編集";
        BackColor = Canvas;
        ForeColor = Ink;
        Font = new Font("Yu Gothic UI", 10);
        AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = MinimizeBox = false;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        var main = Stack(new Padding(22));
        Controls.Add(main);
        var title = Row();
        trigger.Items.AddRange(DesktopProfile.Triggers);
        trigger.SelectedItem = macro?.Trigger ?? "↑";
        name.Text = macro?.Name ?? "";
        title.Controls.AddRange([LabelFor("名前", 10, Muted), name, LabelFor("起動操作", 10, Muted), trigger]);
        main.Controls.Add(title);
        main.Controls.Add(LabelFor("矢印はボールの軌跡、タップは転がさずにキーを離す操作です。", 9, Muted));
        Space(main, 12);
        var sequence = Row();
        var buttons = Stack();
        var up = ButtonFor("上へ", 100);
        var down = ButtonFor("下へ", 100);
        var remove = ButtonFor("削除", 100);
        buttons.Controls.AddRange([up, down, remove]);
        sequence.Controls.AddRange([steps, buttons]);
        main.Controls.Add(sequence);
        Space(main, 12);
        var editor = Row();
        kind.Items.AddRange(["キー・ショートカット", "待機", .. PadAction.MouseNames]);
        kind.SelectedIndex = 0;
        editor.Controls.AddRange([kind, record, duration, LabelFor("ms", 10, Muted)]);
        main.Controls.Add(editor);
        var bottom = Row();
        var add = ButtonFor("末尾に追加", 124);
        var replace = ButtonFor("選択行を更新", 135);
        var ok = ButtonFor("決定", 110, true);
        var cancel = ButtonFor("キャンセル", 120);
        cancel.DialogResult = DialogResult.Cancel;
        CancelButton = cancel;
        bottom.Controls.AddRange([add, replace, ok, cancel]);
        main.Controls.Add(bottom);
        kind.SelectedIndexChanged += (_, _) => record.Enabled = kind.SelectedIndex == 0;
        record.Click += (_, _) => { capturing = true; record.Text = "入力待ち…　Esc で中止"; };
        record.LostFocus += (_, _) => StopRecording();
        steps.SelectedIndexChanged += (_, _) =>
        {
            if (steps.SelectedItem is not MacroStep item) return;
            kind.SelectedIndex = item.Input == null ? 1 : item.Input.Type == PadActionType.Mouse ? item.Input.Code + 1 : 0;
            if (kind.SelectedIndex == 0) shortcut = item.Input;
            duration.Value = item.Milliseconds;
            StopRecording();
        };
        up.Click += (_, _) => MoveStep(-1);
        down.Click += (_, _) => MoveStep(1);
        remove.Click += (_, _) =>
        {
            int i = steps.SelectedIndex;
            if (i < 0) return;
            steps.Items.RemoveAt(i);
            steps.SelectedIndex = Math.Min(i, steps.Items.Count - 1);
        };
        add.Click += (_, _) => PutStep(false);
        replace.Click += (_, _) => PutStep(true);
        ok.Click += (_, _) =>
        {
            var result = new DesktopMacro(name.Text.Trim(), trigger.Text, steps.Items.Cast<MacroStep>().ToArray());
            try { (DesktopProfile.Default with { Macros = [result] }).Validate(); }
            catch (InvalidDataException e) { MessageBox.Show(this, e.Message, Text); return; }
            Result = result;
            DialogResult = DialogResult.OK;
        };
        if (macro != null) steps.Items.AddRange(macro.Steps);
    }

    private void MoveStep(int direction)
    {
        int i = steps.SelectedIndex;
        if (i < 0 || i + direction < 0 || i + direction >= steps.Items.Count) return;
        var step = steps.Items[i];
        steps.Items.RemoveAt(i);
        steps.Items.Insert(i + direction, step);
        steps.SelectedIndex = i + direction;
    }

    private void PutStep(bool replace)
    {
        if (kind.SelectedIndex == 0 && shortcut == null) { record.PerformClick(); record.Focus(); return; }
        PadAction? input = kind.SelectedIndex switch
        {
            0 => shortcut, 1 => null, _ => new(PadActionType.Mouse, kind.SelectedIndex - 1)
        };
        var step = new MacroStep(input, (int)duration.Value);
        if (replace)
        {
            if (steps.SelectedIndex >= 0) steps.Items[steps.SelectedIndex] = step;
        }
        else steps.SelectedIndex = steps.Items.Add(step);
    }

    private void StopRecording()
    {
        capturing = false;
        record.Text = shortcut?.Caption ?? "キーを入力";
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (!capturing) return base.ProcessCmdKey(ref msg, keyData);
        var key = keyData & Keys.KeyCode;
        if (key is Keys.ControlKey or Keys.ShiftKey or Keys.Menu) return true;
        if (key != Keys.Escape)
        {
            int mods = (keyData.HasFlag(Keys.Control) ? 1 : 0) | (keyData.HasFlag(Keys.Shift) ? 2 : 0) |
                       (keyData.HasFlag(Keys.Alt) ? 4 : 0);
            shortcut = new(PadActionType.Keyboard, (int)key, mods);
        }
        StopRecording();
        return true;
    }
}
