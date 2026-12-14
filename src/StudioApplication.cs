namespace G600Studio;

internal sealed class StudioApplication : ApplicationContext
{
    private readonly DeviceBridge bridge = new();
    private readonly GamepadService gamepad;
    private readonly DesktopService desktop;
    private readonly Audio.MixerService mixer = new();
    private readonly TrackballHud trackballHud = new();
    private readonly Icon appIcon = new(typeof(StudioApplication), "DeviceHub.ico");
    private readonly Icon trayIcon;
    private readonly NotifyIcon tray;
    private readonly ContextMenuStrip menu = new();
    private readonly Control dispatcher = new();
    private readonly RegisteredWaitHandle openMouse, openKeyboard, openTrackball;
    private readonly bool startup;
    private StudioForm? window;

    public StudioApplication(bool startup, StudioPage? firstPage, EventWaitHandle showMouse,
        EventWaitHandle showKeyboard, EventWaitHandle showTrackball)
    {
        this.startup = startup;
        gamepad = new(bridge);
        desktop = new(bridge, gamepad);
        _ = dispatcher.Handle;
        openMouse = Listen(showMouse, () => Open(StudioPage.G600));
        openKeyboard = Listen(showKeyboard, () => Open(StudioPage.Ergo68));
        openTrackball = Listen(showTrackball, () => Open(StudioPage.Trackball61));
        menu.Items.Add("Device Hub を開く", null, (_, _) => Open());
        menu.Items.Add("Ergo68 キーマップ", null, (_, _) => Open(StudioPage.Ergo68));
        menu.Items.Add("Trackball 61 キーマップ", null, (_, _) => Open(StudioPage.Trackball61));
        menu.Items.Add("ゲームパッド", null, (_, _) => Open(StudioPage.Gamepad));
        menu.Items.Add("オーディオミキサー", null, (_, _) => Open(StudioPage.Mixer));
        menu.Items.Add("統合プロファイル", null, (_, _) => Open(StudioPage.Desktop));
        var profiles = new ToolStripMenuItem("一時固定");
        menu.Items.Add(profiles);
        menu.Opening += (_, _) =>
        {
            profiles.Enabled = desktop.Settings.Enabled;
            profiles.Text = "プロファイル　" + desktop.Status;
            foreach (var old in profiles.DropDownItems.Cast<ToolStripItem>().ToArray()) old.Dispose();
            profiles.DropDownItems.Add("自動切り替えに戻す", null, (_, _) => desktop.Pin(null));
            for (int i = 0; i < desktop.Settings.Items.Length; i++)
            {
                int index = i;
                var item = new ToolStripMenuItem(desktop.Settings.Items[i].Name) { Checked = desktop.Pinned == index };
                item.Click += (_, _) => desktop.Pin(index);
                profiles.DropDownItems.Add(item);
            }
        };
        var outputs = new ToolStripMenuItem("既定の出力");
        menu.Items.Add(outputs);
        var priority = new ToolStripMenuItem("音声の優先度制御");
        priority.Click += (_, _) => mixer.Update(s => s with { Enabled = !s.Enabled });
        menu.Items.Add(priority);
        menu.Opening += (_, _) =>
        {
            var snapshot = mixer.Snapshot;
            outputs.Visible = snapshot?.Devices.Length > 0;
            foreach (var old in outputs.DropDownItems.Cast<ToolStripItem>().ToArray()) old.Dispose();
            if (snapshot != null)
            {
                foreach (var device in snapshot.Devices)
                {
                    var item = new ToolStripMenuItem(device.Name.Replace("&", "&&")) { Checked = device.Id == snapshot.DefaultId };
                    item.Click += (_, _) => mixer.SelectOutput(device.Id);
                    outputs.DropDownItems.Add(item);
                }
            }
            priority.Enabled = snapshot != null;
            priority.Checked = snapshot?.Settings.Enabled == true;
        };
        var hud = new ToolStripMenuItem("Trackball 61 の画面通知") { Checked = true, CheckOnClick = true };
        hud.CheckedChanged += (_, _) => trackballHud.SetEnabled(hud.Checked);
        menu.Items.Add(hud);
        var status = menu.Items.Add("");
        status.Enabled = false;
        menu.Opening += (_, _) => status.Text = gamepad.Status.Length > 0 ? gamepad.Status : bridge.Status;
        menu.Items.Add("終了", null, (_, _) => Quit());
        trayIcon = new Icon(appIcon, SystemInformation.SmallIconSize);
        tray = new NotifyIcon { Text = "Device Hub", Icon = trayIcon, ContextMenuStrip = menu, Visible = true };
        tray.MouseDoubleClick += (_, _) => Open();
        if (firstPage != null) dispatcher.BeginInvoke(() => Open(firstPage));
    }

    private RegisteredWaitHandle Listen(EventWaitHandle request, Action action) =>
        ThreadPool.RegisterWaitForSingleObject(request, (_, _) =>
        {
            try { dispatcher.BeginInvoke(action); } catch (InvalidOperationException) { }
        }, null, Timeout.Infinite, false);

    private void Open(StudioPage? destination = null)
    {
        if (window == null)
        {
            window = new StudioForm(bridge, gamepad, mixer, desktop) { Icon = appIcon };
            window.FormClosed += (_, _) =>
            {
                window = null;
                if (!startup && !desktop.Settings.Enabled && !bridge.Settings.Enabled && !gamepad.Enabled && !trackballHud.HasDevice && !mixer.Running) ExitThread();
            };
            window.ShowPage(destination ?? StudioPage.G600);
            window.Show();
        }
        else if (destination is { } page && window.Enabled)
            window.ShowPage(page);

        if (window.WindowState == FormWindowState.Minimized) window.WindowState = FormWindowState.Normal;
        window.Activate();
    }

    private bool Quit()
    {
        if (Application.OpenForms.Cast<Form>().Any(f => f.Modal)) return false;
        window?.Close();
        if (window != null) return false;
        ExitThread();
        return true;
    }

    internal UpdateResult QuitForUpdate()
    {
        if (window is { Enabled: false } or { HasUnsavedEdits: true })
            return UpdateResult.Blocked;
        var result = window == null ? UpdateResult.Tray : UpdateResult.Show;
        return Quit() ? result : UpdateResult.Blocked;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            openMouse.Unregister(null);
            openKeyboard.Unregister(null);
            openTrackball.Unregister(null);
            tray.Visible = false;
            tray.Dispose();
            trayIcon.Dispose();
            menu.Dispose();
            dispatcher.Dispose();
            window?.Dispose();
            mixer.Dispose();
            appIcon.Dispose();
            trackballHud.Dispose();
            desktop.Dispose();
            gamepad.Dispose();
            bridge.Dispose();
        }
        base.Dispose(disposing);
    }
}
