namespace G600Studio;

internal sealed class TrackballFirmwareForm : Form
{
    private readonly Label instructions = new() { Dock = DockStyle.Fill };
    private readonly Label result = new() { Dock = DockStyle.Fill };
    private readonly Button update = Widgets.ButtonFor("右側の更新を開始", 170, true);
    private readonly Button close = Widgets.ButtonFor("閉じる", 96);
    private CancellationTokenSource? waiting;
    private bool busy;
    private int completed;

    internal TrackballFirmwareForm()
    {
        Text = "Trackball 61 V3.1 のファームウェア更新";
        AutoScaleMode = AutoScaleMode.Dpi;
        BackColor = Widgets.Surface;
        ForeColor = Widgets.Ink;
        Font = new Font("Yu Gothic UI", 10);
        ClientSize = new Size(620, 286);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = MaximizeBox = ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(14), RowCount = 3, ColumnCount = 1 };
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 58));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 42));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.RightToLeft };
        buttons.Controls.Add(close);
        buttons.Controls.Add(update);
        layout.Controls.Add(instructions, 0, 0);
        layout.Controls.Add(result, 0, 1);
        layout.Controls.Add(buttons, 0, 2);
        Controls.Add(layout);

        update.Click += async (_, _) => await UpdateHalf();
        close.Click += (_, _) => { if (busy) waiting?.Cancel(); else Close(); };
        FormClosing += (_, e) => { if (busy) { waiting?.Cancel(); e.Cancel = true; } };
        ShowStep();
    }

    internal string Summary => completed switch
    {
        2 => "左右の書き込みを確認しました。左右をつなぎ、PC への USB を右側に接続してから「本体を読み込む」を押してください。",
        1 => "右側の書き込みを確認しました。左右を揃えるには、この画面でもう一度右側から更新してください。",
        _ => "ファームウェア更新画面を閉じました。"
    };

    private void ShowStep()
    {
        if (completed == 0)
        {
            instructions.Text = "対象は USB-C で左右をつなぐ MCK Trackball 61 V3.1（RP2040・PMW3389）です。\r\n" +
                "PC への USB を外してから左右間ケーブルを外し、右側だけを PC に接続してください。\r\n" +
                "更新前にキーマップとタップダンスを自動保存します。マクロなどの Vial 設定は事前に Vial で保存し、Vial を閉じてください。";
            update.Text = "右側の更新を開始";
        }
        else if (completed == 1)
        {
            instructions.Text = "PC への USB ケーブルを右側から外し、左側だけを PC に接続してください。\r\n" +
                "左右間ケーブルは外した状態で続けます。";
            update.Text = "左側の更新を開始";
        }
        else
        {
            instructions.Text = "左右の書き込みが完了しました。\r\nPC への USB を外してから左右間ケーブルをつなぎ、右側を PC に接続してください。";
        }
    }

    private async Task UpdateHalf()
    {
        string side = completed == 0 ? "右側" : "左側";
        string backupSide = completed == 0 ? "right" : "left";
        using var cancellation = new CancellationTokenSource();
        waiting = cancellation;
        busy = true;
        update.Enabled = false;
        close.Text = "中止";
        try
        {
            result.Text = $"{side}のキーマップをバックアップ中…";
            var image = TrackballFirmware.ReadBundledImage();
            var target = await Task.Run(() => TrackballFirmware.BackUp(backupSide, cancellation.Token));
            ShowBackup("バックアップを保存しました。", target);
            instructions.Text = $"{side}を BOOTSEL ボタンまたは設定済みのブートローダーキーで RPI-RP2 モードにしてください。\r\n" +
                "PC 側の USB ポートはそのまま使います。RPI-RP2 が見つかると自動で書き込みます。";
            var drive = await Task.Run(() => TrackballFirmware.WaitForBootloader(target.Port, cancellation.Token));
            cancellation.Token.ThrowIfCancellationRequested();

            waiting = null;
            close.Enabled = false;
            instructions.Text = $"{side}に書き込んでいます。再接続を確認するまで USB ケーブルをつないだままにしてください。";
            try
            {
                var message = await Task.Run(() => TrackballFirmware.Flash(target, drive, image));
                completed++;
                ShowBackup($"{side}の書き込みを確認しました。{message}", target);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
            {
                ShowBackup($"{side}の更新を確認できませんでした。{error.Message}", target);
            }
        }
        catch (OperationCanceledException) { result.Text = $"{side}の書き込み開始前に中止しました。"; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            result.Text = error.Message;
        }
        finally
        {
            waiting = null;
            busy = false;
            close.Enabled = true;
            close.Text = "閉じる";
            update.Visible = update.Enabled = completed < 2;
            ShowStep();
        }
    }

    private void ShowBackup(string message, TrackballFirmwareTarget target) =>
        result.Text = $"{message}\r\n{target.BackupFile}";
}
