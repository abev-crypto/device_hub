namespace G600Studio;

internal sealed partial class ErgoPage
{
    private async Task EditOledAnimation()
    {
        if (busy) return;
        TrackballOledStatus? deviceStatus = null;
        if (Online && original.HasTrackballSettings)
        {
            await RunIo("OLED の状態を読み込み中…", async () =>
            {
                using var device = ErgoDevice.Open(model);
                deviceStatus = await device.ReadOledAnimation(original);
                status.Text = "";
            });
        }
        using var dialog = new OledAnimationForm(deviceStatus, ActionButton, Surface, Ink, Font);
        if (dialog.ShowDialog(this) != DialogResult.OK || deviceStatus == null) return;
        await RunIo("OLED の設定を保存中…", async () =>
        {
            using var device = ErgoDevice.Open(model);
            if (dialog.FrameData is { } data)
            {
                await device.SaveOledAnimation(original, data, new Progress<int>(percent => status.Text =
                    percent < 100 ? $"OLED アニメーションを転送中… {percent}%" : "OLED アニメーションを書き込み中…"));
                status.Text = "右側 OLED にアニメーションを保存しました。";
            }
            else if (dialog.DisplayEnabled is { } enabled)
            {
                await device.SetOledAnimationEnabled(original, enabled);
                status.Text = enabled ? "右側 OLED に保存済みアニメーションを表示します。" : "右側 OLED を標準表示に戻しました。";
            }
        });
    }
}
