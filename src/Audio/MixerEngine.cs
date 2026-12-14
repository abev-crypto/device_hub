using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace G600Studio.Audio;

internal sealed record AppMonitor(float Peak, float? NormalVolume, bool? NormalMuted, bool Online,
    bool Interrupted, bool Fading, bool Paused);
internal sealed record MixerSnapshot(MixerSettings Settings, long Revision, PlaybackDevice[] Devices, string? DefaultId, float MasterVolume,
    bool MasterMuted, string[] Leaders, Dictionary<string, AppMonitor> Monitor, string? Error, float MasterPeak = 0);

internal sealed class MixerEngine
{
    private const int SilenceHold = 850;
    private const float AudiblePeak = 0.002f;
    private readonly ConcurrentQueue<Action> commands = new();
    private readonly CancellationTokenSource stopping = new();
    private readonly CancellationTokenSource mediaStopping = new();
    private readonly MediaController media = new();
    private readonly Task worker;
    private readonly Task mediaWorker;
    private MixerSettings settings;
    private MixerSnapshot? snapshot;
    private long revision;
    private string? requestedOutput, masterId, outputError;
    private double errorUntil;
    private float? requestedMaster;
    private bool masterToggleRequested;

    public MixerEngine(MixerSettings initial)
    {
        settings = initial;
        worker = Task.Run(RunAsync);
        mediaWorker = Task.Run(() => media.RunAsync(mediaStopping.Token));
    }

    public MixerSnapshot? Snapshot => Volatile.Read(ref snapshot);

    public void Update(long number, Func<MixerSettings, MixerSettings> change) => commands.Enqueue(() =>
    {
        settings = change(settings);
        revision = number;
    });

    public void UpdateApp(long number, AppIdentity identity, Func<AppRule, AppRule> change) => Update(number, current =>
    {
        var rule = current.Apps.GetValueOrDefault(identity.Key) ?? new AppRule(identity);
        return WithRule(current, change(rule));
    });

    public void SelectOutput(long number, string id) => commands.Enqueue(() =>
    {
        requestedOutput = id;
        revision = number;
    });

    public void SetMaster(long number, string id, float? volume) => commands.Enqueue(() =>
    {
        if (masterId != id)
        {
            requestedMaster = null;
            masterToggleRequested = false;
        }
        masterId = id;
        if (volume is null) masterToggleRequested = !masterToggleRequested;
        else requestedMaster = volume;
        revision = number;
    });

    public async Task<MixerSettings> StopAsync()
    {
        stopping.Cancel();
        try
        {
            await worker.ConfigureAwait(false);
            while (commands.TryDequeue(out var execute)) execute();
            return settings;
        }
        finally
        {
            media.Update(new(), settings.ResumePlayback);
            mediaStopping.Cancel();
            await mediaWorker.ConfigureAwait(false);
            stopping.Dispose();
            mediaStopping.Dispose();
        }
    }

    private async Task RunAsync()
    {
        var timer = Stopwatch.StartNew();
        while (!stopping.IsCancellationRequested)
        {
            AudioDevices? devices = null;
            try
            {
                devices = new AudioDevices();
                double nextRefresh = 0;
                while (!stopping.IsCancellationRequested)
                {
                    double now = timer.Elapsed.TotalMilliseconds;
                    while (commands.TryDequeue(out var execute)) execute();
                    if (requestedOutput is { } id)
                    {
                        requestedOutput = null;
                        outputError = devices.SwitchDefault(id);
                        errorUntil = now + 6000;
                    }
                    else if (now >= nextRefresh)
                    {
                        devices.Refresh();
                        nextRefresh = now + 900;
                    }
                    ProcessAudio(devices, now);
                    await Task.Delay(50, stopping.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (stopping.IsCancellationRequested) { }
            catch (Exception ex) when (ex is COMException or InvalidCastException or UnauthorizedAccessException
                or IOException or InvalidOperationException or ArgumentException)
            {
                requestedMaster = null;
                masterToggleRequested = false;
                media.Update(new(), settings.ResumePlayback);
                Publish([], null, 0, false, [], new(), "Windows オーディオに再接続しています");
            }
            finally { devices?.Dispose(); }

            if (!stopping.IsCancellationRequested)
            {
                try { await Task.Delay(1000, stopping.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) when (stopping.IsCancellationRequested) { }
            }
        }
    }

    private void ProcessAudio(AudioDevices devices, double now)
    {
        devices.CollectSessions();
        var groups = devices.Streams.Where(stream => stream.Read())
            .GroupBy(stream => stream.Identity.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.OrdinalIgnoreCase);

        int highest = 0;
        var leaders = new List<string>();
        foreach (var (key, streams) in groups)
        {
            AppRule rule = ReadRule(key, streams);
            bool audible = false;
            foreach (var stream in streams)
            {
                if ((rule.Muted ?? stream.Muted) || (rule.Volume ?? stream.NativeVolume) == 0 || stream.Gain < 0.05)
                    stream.LastAudible = double.NegativeInfinity;
                else if (stream.Peak >= AudiblePeak)
                    stream.LastAudible = now;

                audible |= now - stream.LastAudible < SilenceHold;
            }

            if (!settings.Enabled || !audible || rule.Priority == 0 || rule.Priority < highest) continue;
            if (rule.Priority > highest) leaders.Clear();
            highest = rule.Priority;
            leaders.Add(rule.Identity.Name);
        }

        var output = devices.Default;
        var monitor = new Dictionary<string, AppMonitor>(StringComparer.OrdinalIgnoreCase);
        var pauseTargets = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, rule) in settings.Apps)
        {
            bool suppress = rule.Priority < highest && rule.Action != Interruption.None;
            bool pause = rule.Action is Interruption.Pause or Interruption.FadeThenPause;
            if (suppress && pause) pauseTargets[key] = false;
            if (!groups.TryGetValue(key, out var streams))
            {
                if (media.IsPaused(key)) monitor[key] = new(0, null, null, false, suppress, false, true);
                continue;
            }

            bool fade = rule.Action is Interruption.FadeToSilence or Interruption.FadeThenPause;
            foreach (var stream in streams)
                stream.Apply(rule, suppress, fade ? settings.FadeMilliseconds : 0, now);

            bool active = streams.Any(stream => stream.Active);
            if (suppress && pause && active) pauseTargets[key] = streams.All(stream => stream.Gain == 0);
            var primary = streams.FirstOrDefault(stream => stream.Active && stream.EndpointId == output?.Id)
                ?? streams.FirstOrDefault(stream => stream.Active)
                ?? streams.FirstOrDefault(stream => stream.EndpointId == output?.Id) ?? streams[0];
            monitor[key] = new(streams.Max(stream => stream.Muted || stream.Gain == 0 ? 0 : stream.Peak),
                primary.NativeVolume, primary.Muted, true, suppress,
                streams.Any(stream => stream.Gain is > 0 and < 1), media.IsPaused(key));
        }
        media.Update(pauseTargets, settings.ResumePlayback);

        float master = 0;
        float peak = 0;
        bool muted = false;
        try
        {
            if (output is not null)
            {
                if (masterId == output.Id)
                {
                    if (requestedMaster is { } volume) output.Volume.MasterVolumeLevelScalar = volume;
                    if (masterToggleRequested) output.Volume.Mute = !output.Volume.Mute;
                }
                master = output.Volume.MasterVolumeLevelScalar;
                muted = output.Volume.Mute;
                if (!muted) peak = output.Peak;
            }
        }
        catch (COMException)
        {
            outputError = "既定の出力の音量を取得または変更できませんでした。";
            errorUntil = now + 3000;
        }
        finally
        {
            requestedMaster = null;
            masterToggleRequested = false;
        }

        Publish(devices.Choices, output?.Id, master, muted, leaders.ToArray(), monitor,
            now < errorUntil && outputError != null ? outputError :
            devices.Choices.Length == 0 ? "有効な出力デバイスが見つかりません" :
            output == null ? "既定の出力を選んでください" : null, peak);
    }

    private AppRule ReadRule(string key, AudioStream[] streams)
    {
        var initial = streams[0];
        bool known = settings.Apps.TryGetValue(key, out var saved);
        var rule = saved ?? new AppRule(initial.Identity);
        foreach (var stream in streams) stream.ObserveNativeVolume(rule);
        var volumeChange = rule.Volume is null ? null : streams.FirstOrDefault(stream => stream.DidVolumeChange(rule));
        var muteChange = rule.Muted is null ? null : streams.FirstOrDefault(stream => stream.DidMuteChange(rule));
        var updated = rule with
        {
            Identity = rule.Identity.Path is null ? initial.Identity : rule.Identity,
            Volume = volumeChange?.Volume ?? rule.Volume,
            Muted = muteChange?.Muted ?? rule.Muted
        };
        if (!known || rule != updated) settings = WithRule(settings, updated);
        return updated;
    }

    private static MixerSettings WithRule(MixerSettings current, AppRule rule) => current with
    {
        Apps = new Dictionary<string, AppRule>(current.Apps, StringComparer.OrdinalIgnoreCase) { [rule.Identity.Key] = rule }
    };

    private void Publish(PlaybackDevice[] devices, string? defaultId, float master, bool muted, string[] leaders,
        Dictionary<string, AppMonitor> monitor, string? error, float peak = 0) => Volatile.Write(ref snapshot,
            new MixerSnapshot(settings, revision, devices, defaultId, master, muted, leaders, monitor, error, peak));
}
