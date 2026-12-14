using System.Text.Json;
using G600Studio.Audio;
using System.Reflection;

internal static class Checks
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        CheckStorage();
        CheckPage(args.FirstOrDefault());
        using var devices = new AudioDevices();
        devices.Refresh();
        var before = devices.Default?.Id;
        Require(devices.Choices.Select(d => d.Id).Distinct().Count() == devices.Choices.Length);
        Require(before == null || devices.Choices.Any(d => d.Id == before));
        Require(devices.SwitchDefault("missing-device") != null && devices.Default?.Id == before);
        CheckWorker();
        Console.WriteLine($"Audio checks passed. {devices.Choices.Length} playback devices. Default detected: {before != null}.");
    }

    private static void CheckWorker()
    {
        var engine = new MixerEngine(MixerSettings.Defaults());
        var newApp = AppIdentity.FromExecutable("mixer-default-check.exe", null);
        try
        {
            Require(SpinWait.SpinUntil(() => engine.Snapshot != null, 5000));
            engine.SelectOutput(1, "missing-device");
            Require(SpinWait.SpinUntil(() => engine.Snapshot?.Revision == 1, 5000));
            Require(engine.Snapshot?.Error?.Contains("切断") == true);
            engine.Update(2, s => s with { Enabled = false });
            engine.UpdateApp(3, newApp, rule => rule with { Priority = 2 });
        }
        finally
        {
            var settings = engine.StopAsync().GetAwaiter().GetResult();
            Require(!settings.Enabled);
            Require(settings.Apps[newApp.Key] is { Priority: 2, Action: Interruption.None });
        }
    }

    private static void Require(bool ok, [System.Runtime.CompilerServices.CallerArgumentExpression("ok")] string? check = null)
    {
        if (!ok) throw new Exception(check);
    }

    private static void CheckStorage()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var store = new MixerStore(folder.FullName);
            Require(!store.Exists);
            var original = store.Load().Settings;
            var identity = AppIdentity.FromExecutable("Spotify.exe", null);
            original.Apps.Add(identity.Key, new(identity, 3, Interruption.FadeThenPause, 0.4f, false));
            var legacy = Path.Combine(folder.CreateSubdirectory("PriorityMixer").FullName, "settings.json");
            var json = JsonSerializer.Serialize(original);
            File.WriteAllText(legacy, json);
            var imported = store.Load();
            Require(imported.Error == null && imported.Settings.Apps["SPOTIFY.EXE"] == original.Apps[identity.Key]);
            store.Save(imported.Settings with { Enabled = false, FadeMilliseconds = 900 });
            Require(store.Load().Settings is { Enabled: false, FadeMilliseconds: 900 });
            Require(File.ReadAllText(legacy) == json);
            File.WriteAllText(Path.Combine(folder.FullName, "G600Studio", "mixer.json"), "{");
            Require(store.Load().Error != null);
        }
        finally { folder.Delete(true); }
    }

    private static void CheckPage(string? render)
    {
        using var form = new Form { ClientSize = new(850, 640), Font = new Font("Yu Gothic UI", 10), ShowInTaskbar = false, Opacity = 0 };
        var service = new MixerService();
        var page = new MixerPage(service) { Dock = DockStyle.Fill };
        form.Controls.Add(page);
        form.Show();
        Application.DoEvents();
        var controls = Descendants(page).ToArray();
        var output = controls.OfType<ComboBox>().Single(c => c.AccessibleName == "Windows の既定の出力");
        Require(output.Items.Count == 2 && output.SelectedItem is PlaybackDevice { Id: "b" });
        Require(service.Requested == null);
        Require(controls.OfType<TrackBar>().Count() == 11);
        Require(controls.OfType<ComboBox>().All(c => c.Width >= 75));
        if (render != null)
        {
            using var bitmap = new Bitmap(page.Width, page.Height);
            page.DrawToBitmap(bitmap, page.ClientRectangle);
            bitmap.Save(render);
        }
        var search = controls.OfType<TextBox>().Single(c => c.AccessibleName == "アプリを検索");
        search.Text = "  GOOGLE  ";
        Require(VisibleApps().SequenceEqual(["Google Chrome の優先度"]));
        search.Text = "MSEDGE.EXE";
        Require(VisibleApps().SequenceEqual(["Microsoft Edge の優先度"]));
        search.Text = "new-player";
        Require(!VisibleApps().Any());
        Require(controls.OfType<Label>().Any(label => label.Visible && label.Text == "一致するアプリがありません。"));
        var newApp = AppIdentity.FromExecutable("new-player.exe", null);
        service.Snapshot.Settings.Apps.Add(newApp.Key, new(newApp));
        page.Hide();
        page.Show();
        Require(VisibleApps().SequenceEqual(["new-player の優先度"]));
        search.Clear();
        Require(VisibleApps().Count() == 11);

        output.SelectedIndex = 0;
        typeof(ComboBox).GetMethod("OnSelectionChangeCommitted", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(output, [EventArgs.Empty]);
        Require(service.Requested == "a");
        service.Snapshot = service.Snapshot with { DefaultId = "a" };
        page.Hide();
        page.Show();
        Require(output.SelectedItem is PlaybackDevice { Id: "a" });
        service.Snapshot = service.Snapshot with { Devices = [], DefaultId = null };
        page.Hide();
        page.Show();
        Require(output.Items.Count == 0 && !output.Enabled);
        form.Close();

        IEnumerable<string?> VisibleApps() => Descendants(page).OfType<ComboBox>()
            .Where(combo => combo.Visible && combo.AccessibleName?.EndsWith(" の優先度", StringComparison.Ordinal) == true)
            .Select(combo => combo.AccessibleName);
    }

    private static IEnumerable<Control> Descendants(Control parent) =>
        parent.Controls.Cast<Control>().SelectMany(c => Descendants(c).Prepend(c));
}

namespace G600Studio.Audio
{
    // No real audio writes, startup changes or user settings during page tests.
    internal static class StandaloneStartup
    {
        public static bool Registered => true;
        public static void Unregister() => throw new Exception();
    }

    internal sealed class MixerService
    {
        public MixerSnapshot Snapshot { get; set; } = new(MixerSettings.Defaults(), 0,
            [new("a", "スピーカー"), new("b", "ヘッドホン")], "b", 0.65f, false, ["Discord"], new(), null);
        public bool Running => true;
        public string? Error => null;

        public void Start()
        {
            foreach (var name in new[] { "chrome", "discord", "firefox", "spotify", "msedge", "Player", "Music", "Audio", "Studio", "Test" })
            {
                var app = AppIdentity.FromExecutable($"{name}.exe", null);
                var leader = name == "discord";
                Snapshot.Settings.Apps.Add(app.Key, new(app, leader ? 4 : 0, Interruption.FadeThenPause));
                Snapshot.Monitor.Add(app.Key, new(leader ? 0.7f : 0, 0.8f, false, true, !leader, false, false));
            }
        }

        public void Update(Func<MixerSettings, MixerSettings> change) => throw new Exception();
        public void UpdateApp(AppIdentity app, Func<AppRule, AppRule> change) => throw new Exception();
        public void SetMaster(string id, float? volume) => throw new Exception();
        public string? Requested { get; private set; }
        public void SelectOutput(string id) => Requested = id;
    }
}
