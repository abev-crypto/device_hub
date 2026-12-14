using Microsoft.Win32;

namespace G600Studio.Audio;

// Owned by the tray application. All commands and persistence are coordinated on its UI thread.
internal sealed class MixerService : IDisposable
{
    private readonly MixerStore store = new(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
    private readonly System.Windows.Forms.Timer timer = new() { Interval = 600 };
    private Mutex? instance;
    private MixerEngine? engine;
    private MixerSettings? saved;
    private long revision;
    private string? loadError, saveError;

    public MixerService()
    {
        timer.Tick += (_, _) =>
        {
            if (engine == null) Start();
            else if (Snapshot is { } snapshot) Save(snapshot.Settings);
        };
        if (store.Exists) Start();
    }

    public bool Running => engine != null;
    public string? Error => !Running ? "単体版の Priority Mixer を終了すると、ここで音量を操作できます。" : loadError ?? saveError;
    public MixerSnapshot? Snapshot => engine?.Snapshot is { } current && current.Revision >= revision ? current : null;

    public void Start()
    {
        if (Running) return;
        timer.Start();
        // The standalone mixer uses the existence of this named mutex for its single-instance check.
        var mutex = new Mutex(false, @"Local\PriorityMixer", out bool created);
        if (!created)
        {
            mutex.Dispose();
            return;
        }
        instance = mutex;
        var loaded = store.Load();
        loadError = loaded.Error;
        engine = new MixerEngine(loaded.Settings);
    }

    public void Update(Func<MixerSettings, MixerSettings> change) => engine?.Update(++revision, change);
    public void UpdateApp(AppIdentity app, Func<AppRule, AppRule> change) => engine?.UpdateApp(++revision, app, change);
    public void SetMaster(string id, float? volume) => engine?.SetMaster(++revision, id, volume);
    public void SelectOutput(string id) => engine?.SelectOutput(++revision, id);

    private void Save(MixerSettings settings)
    {
        if (loadError != null || ReferenceEquals(saved, settings)) return;
        try
        {
            store.Save(settings);
            saved = settings;
            saveError = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            saveError = "ミキサーの設定を保存できませんでした。設定フォルダーの書き込み権限を確認してください。";
        }
    }

    public void Dispose()
    {
        timer.Dispose();
        try
        {
            if (engine != null) Save(engine.StopAsync().GetAwaiter().GetResult());
        }
        finally
        {
            engine = null;
            instance?.Dispose();
        }
    }
}

internal static class StandaloneStartup
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static bool Registered
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKey);
                return IsStandalone(key);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                return false;
            }
        }
    }

    private static bool IsStandalone(RegistryKey? key) => key?.GetValue("PriorityMixer") is string command &&
        command.EndsWith("\\PriorityMixer.exe\" --startup", StringComparison.OrdinalIgnoreCase);

    public static void Unregister()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
        if (IsStandalone(key)) key!.DeleteValue("PriorityMixer", throwOnMissingValue: false);
    }
}
