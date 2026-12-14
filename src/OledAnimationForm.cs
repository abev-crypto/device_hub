using System.Drawing.Drawing2D;

namespace G600Studio;

internal sealed class OledAnimationForm : Form
{
    private readonly TrackballOledStatus? device;
    private readonly Label info = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Label loopLength = new() { AutoSize = true, Anchor = AnchorStyles.Left };
    private readonly Label previewTitle = new() { Dock = DockStyle.Fill, Text = "OLED プレビュー" };
    private readonly OledCropView crop = new();
    private readonly OledTrimTimeline timeline = new();
    private readonly PictureBox preview = new() { Dock = DockStyle.Fill, BackColor = Color.FromArgb(13, 18, 24),
        AccessibleName = "右側 OLED のプレビュー" };
    private readonly NumericUpDown threshold = Widgets.Number(57, 1, 255, 128, "白黒のしきい値");
    private readonly CheckBox invert = new() { Text = "白黒反転", AutoSize = true };
    private readonly NumericUpDown head = Cut("先頭カット"), tail = Cut("末尾カット");
    private readonly System.Windows.Forms.Timer timer = new();
    private readonly Button open, refresh, resetCrop, centerCrop, save, toggle;
    private OledMedia? media;
    private OledMediaFrames? samples;
    private (decimal Head, decimal Tail) sampledCuts;
    private RectangleF renderedCrop;
    private OledFrame[] frames = [];
    private int frame;
    private CancellationTokenSource? activeWork;
    private bool closeRequested;
    internal byte[]? FrameData { get; private set; }
    internal bool? DisplayEnabled { get; private set; }

    internal OledAnimationForm(TrackballOledStatus? device, Func<string, Button> button, Color surface, Color ink, Font font)
    {
        this.device = device;
        Text = "右側 OLED アニメーション";
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(840, 472);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = MinimizeBox = MaximizeBox = false;
        BackColor = surface;
        ForeColor = ink;
        Font = font;

        var content = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 2, RowCount = 7 };
        content.ColumnStyles.Add(new(SizeType.Percent, 53));
        content.ColumnStyles.Add(new(SizeType.Percent, 47));
        content.RowStyles.Add(new(SizeType.Absolute, 40));
        content.RowStyles.Add(new(SizeType.Absolute, 24));
        content.RowStyles.Add(new(SizeType.Percent, 100));
        content.RowStyles.Add(new(SizeType.AutoSize));
        content.RowStyles.Add(new(SizeType.Absolute, 48));
        content.RowStyles.Add(new(SizeType.AutoSize));
        content.RowStyles.Add(new(SizeType.AutoSize));
        Controls.Add(content);
        info.Text = device == null ? "本体への保存には同梱ファームウェアの更新が必要です。"
            : device.SavedFrames == 0 ? "MP4・GIF・PNG を開いてください。"
            : device.Enabled ? $"保存済みアニメーション（{device.SavedFrames} フレーム）" : "標準表示";
        content.Controls.Add(info, 0, 0);
        content.SetColumnSpan(info, 2);
        content.Controls.Add(Label("元の映像（ドラッグで囲む・枠内で移動・辺や角で拡縮）"), 0, 1);
        content.Controls.Add(previewTitle, 1, 1);
        content.Controls.Add(crop, 0, 2);
        content.Controls.Add(preview, 1, 2);
        var cropOptions = Row();
        open = button("MP4 / GIF / PNG を開く");
        resetCrop = button("全体");
        centerCrop = button("中央 4:1");
        cropOptions.Controls.AddRange([open, resetCrop, centerCrop]);
        content.Controls.Add(cropOptions, 0, 3);
        var previewOptions = Row();
        previewOptions.Controls.AddRange([Label("しきい値"), threshold, invert]);
        content.Controls.Add(previewOptions, 1, 3);
        var timeOptions = Row();
        refresh = button("ループをプレビュー");
        timeOptions.Controls.AddRange([Label("先頭カット"), head, Label("秒"), Label("末尾カット"), tail, Label("秒"), loopLength, refresh]);
        content.Controls.Add(timeline, 0, 4);
        content.SetColumnSpan(timeline, 2);
        content.Controls.Add(timeOptions, 0, 5);
        content.SetColumnSpan(timeOptions, 2);
        var actions = Row();
        save = button("OLED に保存");
        toggle = button(device?.Enabled == true ? "標準表示に戻す" : "保存済みを表示");
        toggle.Visible = device is { SavedFrames: > 0 };
        var cancel = button("閉じる");
        cancel.DialogResult = DialogResult.Cancel;
        actions.Controls.AddRange([save, toggle, cancel]);
        content.Controls.Add(actions, 0, 6);
        content.SetColumnSpan(actions, 2);
        CancelButton = cancel;
        open.Click += async (_, _) => await ChooseFile();
        refresh.Click += async (_, _) => await RunWork(UpdateLoop);
        resetCrop.Click += (_, _) => crop.ResetCrop();
        centerCrop.Click += (_, _) => crop.CenterCrop();
        head.ValueChanged += (_, _) => RefreshControls();
        tail.ValueChanged += (_, _) => RefreshControls();
        timeline.RangeChanged += (start, end) =>
        {
            head.Value = Math.Round(start, 2);
            tail.Value = Math.Round(DurationSeconds - end, 2);
        };
        timeline.RangeCommitted += async (_, _) =>
        {
            if (refresh.Enabled && (samples == null || sampledCuts != CurrentCuts))
                await RunWork(UpdateLoop);
        };
        timeline.FrameRequested += async seconds => await RunWork(token => PreviewSourceAt(seconds, token));
        crop.CropChanged += async (_, _) =>
        {
            RefreshControls();
            if (activeWork == null && samples != null && CurrentCuts == sampledCuts)
                await RunWork(UpdateLoop);
        };
        save.Click += (_, _) =>
        {
            FrameData = OledAnimation.Encode(frames, (int)threshold.Value, invert.Checked);
            DialogResult = DialogResult.OK;
        };
        toggle.Click += (_, _) =>
        {
            DisplayEnabled = !device!.Enabled;
            DialogResult = DialogResult.OK;
        };
        threshold.ValueChanged += (_, _) => preview.Invalidate();
        invert.CheckedChanged += (_, _) => preview.Invalidate();
        preview.Paint += (_, args) => PaintDisplay(args.Graphics);
        timer.Tick += (_, _) =>
        {
            frame = (frame + 1) % frames.Length;
            timer.Interval = frames[frame].Delay;
            preview.Invalidate();
        };
        FormClosing += (_, args) =>
        {
            if (activeWork == null) return;
            args.Cancel = true;
            closeRequested = true;
            activeWork.Cancel();
        };
        RefreshControls();
    }

    private static FlowLayoutPanel Row() => new()
    {
        Dock = DockStyle.Fill, AutoSize = true, WrapContents = false, Margin = Padding.Empty
    };

    private static Label Label(string text) => new() { Text = text, AutoSize = true, Anchor = AnchorStyles.Left };
    private static NumericUpDown Cut(string name) => Widgets.Number(78, 0, 100, label: name + "の秒数", increment: 0.1m, decimals: 2);

    private (decimal Head, decimal Tail) CurrentCuts => (head.Value, tail.Value);
    private decimal DurationSeconds => (decimal)(media?.Duration.TotalSeconds ?? 0);
    private decimal LoopSeconds => Math.Max(0, DurationSeconds - head.Value - tail.Value);
    private int MaximumFrames => device?.MaxFrames ?? TrackballOledStatus.MaximumFrames;

    private void RefreshControls()
    {
        bool idle = activeWork == null;
        bool ready = frames.Length > 0 && renderedCrop == crop.Crop && sampledCuts == CurrentCuts;
        open.Enabled = idle;
        resetCrop.Enabled = centerCrop.Enabled = crop.Enabled = idle && media != null;
        head.Enabled = tail.Enabled = idle && media is { IsStill: false };
        timeline.Enabled = head.Enabled;
        timeline.SetRange(media is { IsStill: false } ? DurationSeconds : 0, head.Value, DurationSeconds - tail.Value);
        refresh.Enabled = idle && media != null && LoopSeconds > 0 && LoopSeconds <= MaximumFrames * 10;
        save.Enabled = idle && device != null && ready;
        toggle.Enabled = idle;
        timer.Enabled = idle && ready && frames.Length > 1;
        if (media == null || media.IsStill) loopLength.Text = "";
        else loopLength.Text = LoopSeconds > MaximumFrames * 10 ? $"{MaximumFrames * 10} 秒以内に調整"
            : LoopSeconds <= 0 ? "カットが長すぎます" : $"ループ {LoopSeconds:0.##} 秒";
        previewTitle.Text = ready ? $"OLED プレビュー（{frames.Length} / {MaximumFrames} フレーム）"
            : media != null && idle ? $"OLED プレビュー（更新待ち・最大 {MaximumFrames} フレーム）"
            : $"OLED プレビュー（最大 {MaximumFrames} フレーム）";
        preview.Invalidate();
    }

    private async Task ChooseFile()
    {
        using var pick = new OpenFileDialog { Filter = "動画・画像 (*.mp4;*.gif;*.png)|*.mp4;*.gif;*.png", CheckFileExists = true };
        if (pick.ShowDialog(this) != DialogResult.OK) return;
        await RunWork(token => LoadFile(pick.FileName, token));
    }

    private async Task LoadFile(string path, CancellationToken token)
    {
        info.Text = "素材を読み込み中…";
        var selected = await OledMedia.OpenAsync(path, token);
        using (var image = await selected.ReadPosterAsync(token))
            crop.ShowFrame(image);
        samples?.Dispose();
        samples = null;
        frames = [];
        media = selected;
        timeline.SetPlayhead(0);
        crop.ResetCrop();
        decimal duration = (decimal)selected.Duration.TotalSeconds;
        head.Maximum = tail.Maximum = Math.Ceiling(duration * 100) / 100;
        head.Value = tail.Value = 0;
        if (Path.GetExtension(path).Equals(".mp4", StringComparison.OrdinalIgnoreCase))
            tail.Value = Math.Max(0, Math.Round(duration - 4.8m, 2));
        string name = Path.GetFileName(path);
        info.Text = device == null ? $"{name}\r\n本体への保存には同梱ファームウェアの更新が必要です。" : name;
        if (LoopSeconds <= MaximumFrames * 10) await UpdateLoop(token);
    }

    private async Task PreviewSourceAt(decimal seconds, CancellationToken token)
    {
        if (media == null) return;
        using var image = await media.ReadPreviewFrameAsync(TimeSpan.FromSeconds((double)seconds), token);
        crop.ShowFrame(image);
        timeline.SetPlayhead(seconds);
    }

    private async Task UpdateLoop(CancellationToken token)
    {
        if (media == null) return;
        var cuts = CurrentCuts;
        if (samples == null || sampledCuts != cuts)
        {
            previewTitle.Text = "ループを読み込み中…";
            var newSamples = await media.ReadLoopAsync(TimeSpan.FromSeconds((double)cuts.Head),
                TimeSpan.FromSeconds((double)cuts.Tail), MaximumFrames, token);
            try
            {
                crop.ShowFrame(newSamples.Images[0]);
                timeline.SetPlayhead(cuts.Head);
            }
            catch
            {
                newSamples.Dispose();
                throw;
            }
            samples?.Dispose();
            samples = newSamples;
            sampledCuts = cuts;
            frames = [];
        }
        var area = crop.Crop;
        var source = samples;
        frames = await Task.Run(() => OledAnimation.Render(source, area, token), token);
        renderedCrop = area;
        frame = 0;
        timer.Interval = frames[0].Delay;
    }

    private async Task RunWork(Func<CancellationToken, Task> work)
    {
        if (activeWork != null) return;
        using var operation = new CancellationTokenSource();
        activeWork = operation;
        RefreshControls();
        try
        {
            await work(operation.Token);
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or InvalidDataException or ArgumentException or
            UnauthorizedAccessException or OutOfMemoryException or NotSupportedException or System.Runtime.InteropServices.ExternalException)
        {
            info.Text = $"素材を読み込めませんでした。{error.Message}";
        }
        finally
        {
            activeWork = null;
            RefreshControls();
            if (closeRequested) Close();
        }
    }

    private void PaintDisplay(Graphics canvas)
    {
        const int width = TrackballOledStatus.Width, height = TrackballOledStatus.Height;
        int scale = Math.Max(1, Math.Min((preview.Width - 4) / width, (preview.Height - 4) / height));
        var screen = new Rectangle((preview.Width - width * scale) / 2, (preview.Height - height * scale) / 2,
            width * scale, height * scale);
        canvas.FillRectangle(Brushes.Black, screen);
        using var outline = new Pen(Color.FromArgb(79, 96, 115));
        var border = Rectangle.Inflate(screen, 1, 1);
        canvas.DrawRectangle(outline, border);
        if (frames.Length == 0 || renderedCrop != crop.Crop || sampledCuts != CurrentCuts) return;
        using var bitmap = new Bitmap(width, height);
        var light = frames[frame].Light;
        int cutoff = (int)threshold.Value;
        bool inverted = invert.Checked;
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
            bitmap.SetPixel(x, y, OledAnimation.Lit(light[y * width + x], cutoff, inverted) ? Color.White : Color.Black);
        canvas.InterpolationMode = InterpolationMode.NearestNeighbor;
        canvas.PixelOffsetMode = PixelOffsetMode.Half;
        canvas.DrawImage(bitmap, screen);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            timer.Dispose();
            samples?.Dispose();
        }
        base.Dispose(disposing);
    }
}
