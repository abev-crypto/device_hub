using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace G600Studio.Audio;

internal sealed record PlaybackDevice(string Id, string Name)
{
    public override string ToString() => Name;
}

internal sealed class AudioDevices : IDisposable
{
    private readonly MMDeviceEnumerator enumerator = new();
    private readonly Dictionary<string, OutputDevice> outputs = new();
    private string? defaultId;

    public IEnumerable<AudioStream> Streams => outputs.Values.SelectMany(output => output.Streams.Values);
    public OutputDevice? Default => defaultId is not null ? outputs.GetValueOrDefault(defaultId) : null;
    public PlaybackDevice[] Choices { get; private set; } = [];

    public void Refresh()
    {
        var devices = enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active);
        var present = new HashSet<string>();

        foreach (var device in devices)
        {
            try
            {
                string id = device.ID;
                present.Add(id);
                if (!outputs.ContainsKey(id))
                {
                    outputs.Add(id, new OutputDevice(device));
                    continue;
                }
            }
            catch (COMException) { }
            device.Dispose();
        }

        foreach (string id in outputs.Keys.Where(id => !present.Contains(id)).ToArray())
        {
            outputs[id].Dispose();
            outputs.Remove(id);
        }

        Choices = outputs.Values.Select(d => new PlaybackDevice(d.Id, d.Name))
            .OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(d => d.Id).ToArray();
        defaultId = ReadDefault(Role.Multimedia);
    }

    private string? ReadDefault(Role role)
    {
        try
        {
            using var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, role);
            return device.ID;
        }
        catch (Exception ex) when (ex is COMException or FileNotFoundException) { return null; }
    }

    public string? SwitchDefault(string id)
    {
        Refresh();
        if (!outputs.ContainsKey(id)) return "選択した出力デバイスが切断されました。";
        try
        {
            DefaultPlayback.Set(id);
            defaultId = ReadDefault(Role.Multimedia);
            if (defaultId == id && ReadDefault(Role.Console) == id) return null;
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or UnauthorizedAccessException
            or ArgumentException or IOException or NotSupportedException)
        {
            defaultId = ReadDefault(Role.Multimedia);
        }
        return "既定の出力を切り替えられませんでした。Windows のサウンド設定を確認してください。";
    }

    public void CollectSessions()
    {
        foreach (var output in outputs.Values) output.CollectSessions();
    }

    public void Dispose()
    {
        foreach (var output in outputs.Values) output.Dispose();
        enumerator.Dispose();
    }
}

internal sealed class OutputDevice : IDisposable
{
    private readonly MMDevice device;
    private readonly AudioSessionManager manager;
    private readonly ConcurrentQueue<IAudioSessionControl> incoming = new();

    public OutputDevice(MMDevice device)
    {
        this.device = device;
        Id = device.ID;
        Name = device.FriendlyName;
        manager = device.AudioSessionManager;
        manager.OnSessionCreated += QueueSession;

        var sessions = manager.Sessions;
        for (int index = 0; index < sessions.Count; index++)
        {
            try { AddSession(sessions[index]); }
            catch (COMException) { }
        }
    }

    public string Id { get; }
    public string Name { get; }
    public AudioEndpointVolume Volume => device.AudioEndpointVolume;
    public float Peak
    {
        get
        {
            try { return device.AudioMeterInformation?.MasterPeakValue ?? 0; }
            catch (COMException) { return 0; }
        }
    }
    public Dictionary<string, AudioStream> Streams { get; } = new();

    private void QueueSession(object sender, IAudioSessionControl session) => incoming.Enqueue(session);

    public void CollectSessions()
    {
        while (incoming.TryDequeue(out var session)) AddSession(new AudioSessionControl(session));

        foreach (var (id, stream) in Streams.ToArray())
        {
            try
            {
                if (stream.Control.State != AudioSessionState.AudioSessionStateExpired) continue;
            }
            catch (COMException) { }
            stream.Dispose();
            Streams.Remove(id);
        }
    }

    private void AddSession(AudioSessionControl control)
    {
        try
        {
            if (control.SimpleAudioVolume is not null && control.AudioMeterInformation is not null)
            {
                string id = control.GetSessionInstanceIdentifier;
                if (!Streams.ContainsKey(id) && Identify(control) is { } identity)
                {
                    Streams.Add(id, new AudioStream(control, identity, Id));
                    return;
                }
            }
        }
        catch (COMException) { }
        control.Dispose();
    }

    private static AppIdentity? Identify(AudioSessionControl control)
    {
        if (control.IsSystemSoundsSession) return AppIdentity.SystemSounds;
        uint pid = control.GetProcessID;
        if (pid == 0) return null;
        try
        {
            using var process = Process.GetProcessById((int)pid);
            string executable = process.ProcessName + ".exe";
            string? path = null;
            try { path = process.MainModule?.FileName; }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or NotSupportedException) { }
            return AppIdentity.FromExecutable(path is null ? executable : Path.GetFileName(path), path);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception) { return null; }
    }

    public void Dispose()
    {
        manager.OnSessionCreated -= QueueSession;
        foreach (var stream in Streams.Values) stream.Dispose();
        try { device.Dispose(); }
        catch (COMException) { }
    }
}

internal sealed class AudioStream(AudioSessionControl control, AppIdentity identity, string endpointId) : IDisposable
{
    private const float Tolerance = 0.001f;
    private float? lastVolume;
    private bool? lastMute;
    private float? appliedRuleVolume;
    private bool? appliedRuleMute;
    private double startGain = 1;
    private double targetGain = 1;
    private double fadeStarted;
    private float? restoreVolume;

    public AudioSessionControl Control { get; } = control;
    public AppIdentity Identity { get; } = identity;
    public string EndpointId { get; } = endpointId;
    public float Volume { get; private set; }
    public bool Muted { get; private set; }
    public float? NativeVolume { get; private set; }
    public bool Active { get; private set; }
    public float Peak { get; private set; }
    public double Gain { get; private set; } = 1;
    public double LastAudible { get; set; } = double.NegativeInfinity;

    public bool Read()
    {
        try
        {
            var volume = Control.SimpleAudioVolume;
            Volume = volume.Volume;
            Muted = volume.Mute;
            NativeVolume ??= Volume;
            Active = Control.State == AudioSessionState.AudioSessionStateActive;
            Peak = Active ? Control.AudioMeterInformation.MasterPeakValue : 0;
            return true;
        }
        catch (COMException) { return false; }
    }

    public bool DidVolumeChange(AppRule rule) => appliedRuleVolume == rule.Volume &&
        lastVolume is { } previous && Math.Abs(previous - Volume) > Tolerance;

    public bool DidMuteChange(AppRule rule) => appliedRuleMute == rule.Muted &&
        lastMute is { } previous && previous != Muted;

    public void ObserveNativeVolume(AppRule rule)
    {
        if (rule.Volume is null && DidVolumeChange(rule)) NativeVolume = Volume;
    }

    public void Apply(AppRule rule, bool interrupted, int milliseconds, double now)
    {
        double nextTarget = interrupted ? 0 : 1;
        if (targetGain != nextTarget)
        {
            startGain = Gain;
            targetGain = nextTarget;
            fadeStarted = now;
        }
        double progress = milliseconds == 0 ? 1 : Math.Clamp((now - fadeStarted) / milliseconds, 0, 1);
        double smooth = progress * progress * (3 - 2 * progress);
        Gain = startGain + (targetGain - startGain) * smooth;

        try
        {
            restoreVolume = rule.Volume ?? NativeVolume;
            float desired = (restoreVolume ?? Volume) * (float)Gain;
            bool mute = rule.Muted ?? Muted;
            if (Math.Abs(Volume - desired) > Tolerance || (desired == 0 && Volume > 0))
            {
                Control.SimpleAudioVolume.Volume = desired;
                Volume = desired;
            }
            if (Muted != mute)
            {
                Control.SimpleAudioVolume.Mute = mute;
                Muted = mute;
            }
            lastVolume = Volume;
            lastMute = Muted;
            appliedRuleVolume = rule.Volume;
            appliedRuleMute = rule.Muted;
        }
        catch (COMException) { }
    }

    public void Dispose()
    {
        try
        {
            // Leave an external volume adjustment made since the last mixer tick in place.
            if (Gain != 1 && restoreVolume is { } baseline && lastVolume is { } previous &&
                Math.Abs(Control.SimpleAudioVolume.Volume - previous) <= Tolerance)
                Control.SimpleAudioVolume.Volume = baseline;
        }
        catch (COMException) { }
        Control.Dispose();
    }
}
