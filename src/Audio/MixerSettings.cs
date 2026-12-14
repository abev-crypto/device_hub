using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace G600Studio.Audio;

internal enum Interruption { None, Silence, FadeToSilence, Pause, FadeThenPause }

internal sealed record AppIdentity(string Key, string Name, string? Path)
{
    public const string SystemKey = "@system-sounds";

    public static AppIdentity SystemSounds { get; } = new(SystemKey, "システム サウンド", null);

    public static AppIdentity FromExecutable(string executable, string? path)
    {
        string key = executable.ToLowerInvariant();
        string? name = key switch
        {
            "chrome.exe" => "Google Chrome",
            "msedge.exe" => "Microsoft Edge",
            "firefox.exe" => "Firefox",
            "spotify.exe" => "Spotify",
            "discord.exe" => "Discord",
            "sptdesktop.exe" => "Spotify",
            _ => null
        };

        if (name is null && path is not null)
        {
            try { name = FileVersionInfo.GetVersionInfo(path).FileDescription; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { }
        }

        return new(key, string.IsNullOrWhiteSpace(name) ? System.IO.Path.GetFileNameWithoutExtension(executable) : name, path);
    }
}

internal sealed record AppRule(AppIdentity Identity, int Priority = 0,
    Interruption Action = Interruption.None, float? Volume = null, bool? Muted = null);

internal sealed record MixerSettings(bool Enabled, int FadeMilliseconds, bool ResumePlayback,
    Dictionary<string, AppRule> Apps)
{
    public static MixerSettings Defaults() => new(true, 650, true, new(StringComparer.OrdinalIgnoreCase));
}

internal sealed class MixerStore(string localAppData)
{
    private readonly string file = Path.Combine(localAppData, "G600Studio", "mixer.json");
    private readonly string legacy = Path.Combine(localAppData, "PriorityMixer", "settings.json");
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public bool Exists => File.Exists(file) || File.Exists(legacy);

    public (MixerSettings Settings, string? Error) Load()
    {
        try
        {
            if (!Exists) return (MixerSettings.Defaults(), null);
            var settings = JsonSerializer.Deserialize<MixerSettings>(File.ReadAllText(File.Exists(file) ? file : legacy), JsonOptions);
            if (settings?.Apps is null) throw new JsonException();
            var apps = new Dictionary<string, AppRule>(StringComparer.OrdinalIgnoreCase);
            foreach (var (key, rule) in settings.Apps)
            {
                if (rule?.Identity is null || string.IsNullOrWhiteSpace(key)) continue;
                apps[key] = rule with
                {
                    Identity = rule.Identity with { Key = key },
                    Priority = Math.Clamp(rule.Priority, 0, 4),
                    Action = Enum.IsDefined(rule.Action) ? rule.Action : Interruption.FadeToSilence,
                    Volume = rule.Volume is { } volume ? Math.Clamp(volume, 0, 1) : null
                };
            }
            return (settings with { FadeMilliseconds = Math.Clamp(settings.FadeMilliseconds, 200, 2000), Apps = apps }, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return (MixerSettings.Defaults(), "ミキサー設定の読み込みに失敗しました。元の設定を保護するため保存を停止しています。");
        }
    }

    public void Save(MixerSettings settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        string temporary = file + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(settings, JsonOptions));
        File.Move(temporary, file, overwrite: true);
    }
}
