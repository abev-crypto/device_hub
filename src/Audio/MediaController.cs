using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.Media.Control;
using MediaSession = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;
using PlaybackStatus = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;

namespace G600Studio.Audio;

internal sealed class MediaController
{
    private sealed record Request(Dictionary<string, bool> Targets, bool Resume);
    private sealed record MediaItem(string Title, string Artist, string Album, string Subtitle,
        int TrackNumber, TimeSpan Duration);
    private sealed record PausedMedia(MediaSession Session, MediaItem? Item);

    private readonly Dictionary<string, PausedMedia> paused = new(StringComparer.OrdinalIgnoreCase);
    private Request request = new(new(), true);
    private HashSet<string> confirmedPaused = new(StringComparer.OrdinalIgnoreCase);
    private GlobalSystemMediaTransportControlsSessionManager? manager;

    public bool IsPaused(string app) => Volatile.Read(ref confirmedPaused).Contains(app);

    public void Update(Dictionary<string, bool> targets, bool resume) => Volatile.Write(ref request, new(targets, resume));

    public async Task RunAsync(CancellationToken stopping)
    {
        try
        {
            while (!stopping.IsCancellationRequested)
            {
                await ReconcileAsync(stopping).ConfigureAwait(false);
                await Task.Delay(300, stopping).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested) { }
        finally
        {
            if (Volatile.Read(ref request).Resume)
            {
                using var timeout = new CancellationTokenSource(2500);
                await Task.WhenAll(paused.Values.Select(item => ResumeAsync(item, timeout.Token))).ConfigureAwait(false);
            }
        }
    }

    private async Task ReconcileAsync(CancellationToken stopping)
    {
        Request current = Volatile.Read(ref request);
        foreach (var (key, item) in paused.ToArray())
        {
            if (current.Targets.ContainsKey(key)) continue;
            paused.Remove(key);
            if (current.Resume) await ResumeAsync(item, stopping).ConfigureAwait(false);
        }

        var active = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, item) in paused)
        {
            try
            {
                if (item.Session.GetPlaybackInfo().PlaybackStatus == PlaybackStatus.Paused) active.Add(key);
            }
            catch (Exception ex) when (IsUnavailable(ex)) { }
        }
        Volatile.Write(ref confirmedPaused, active);
        if (!current.Targets.ContainsValue(true)) return;

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stopping);
            timeout.CancelAfter(1500);
            manager ??= await GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask(timeout.Token).ConfigureAwait(false);
            var sessions = manager.GetSessions();
            foreach (var (key, ready) in current.Targets)
            {
                if (!ready || !StillRequested(key)) continue;
                var matches = sessions.Where(session => Matches(key, session.SourceAppUserModelId)).Take(2).ToArray();
                if (matches.Length == 1) await PauseAsync(key, matches[0], timeout.Token).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (IsUnavailable(ex)) { manager = null; }
    }

    private bool StillRequested(string key) => Volatile.Read(ref request).Targets.GetValueOrDefault(key);

    private async Task PauseAsync(string key, MediaSession session, CancellationToken token)
    {
        var info = session.GetPlaybackInfo();
        if (info.PlaybackStatus != PlaybackStatus.Playing || !info.Controls.IsPauseEnabled) return;

        MediaItem? item = await ReadItemAsync(session, token).ConfigureAwait(false);
        if (!StillRequested(key) || session.GetPlaybackInfo().PlaybackStatus != PlaybackStatus.Playing) return;
        if (await session.TryPauseAsync().AsTask(token).ConfigureAwait(false)) paused[key] = new(session, item);
    }

    private static async Task ResumeAsync(PausedMedia item, CancellationToken stopping)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stopping);
            timeout.CancelAfter(900);
            var info = item.Session.GetPlaybackInfo();
            if (item.Item is null || info.PlaybackStatus != PlaybackStatus.Paused || !info.Controls.IsPlayEnabled) return;
            if (await ReadItemAsync(item.Session, timeout.Token).ConfigureAwait(false) != item.Item) return;
            if (item.Session.GetPlaybackInfo().PlaybackStatus == PlaybackStatus.Paused)
                await item.Session.TryPlayAsync().AsTask(timeout.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsUnavailable(ex)) { }
    }

    private static async Task<MediaItem?> ReadItemAsync(MediaSession session, CancellationToken token)
    {
        var properties = await session.TryGetMediaPropertiesAsync().AsTask(token).ConfigureAwait(false);
        if (properties is null) return null;
        var timeline = session.GetTimelineProperties();
        return new(properties.Title, properties.Artist, properties.AlbumTitle, properties.Subtitle,
            properties.TrackNumber, timeline.EndTime - timeline.StartTime);
    }

    private static bool IsUnavailable(Exception ex) => ex is System.Runtime.InteropServices.COMException
        or UnauthorizedAccessException or InvalidOperationException or OperationCanceledException
        or ArgumentException or System.IO.FileNotFoundException;

    private static bool Matches(string key, string source)
    {
        string id = source.ToLowerInvariant();
        string executable = Path.GetFileName(id);
        if (key == executable || Path.GetFileNameWithoutExtension(key) == executable) return true;
        return key switch
        {
            "chrome.exe" => id.StartsWith("chrome.", StringComparison.Ordinal),
            "msedge.exe" => id.StartsWith("msedge.", StringComparison.Ordinal),
            "spotify.exe" or "sptdesktop.exe" => id.StartsWith("spotifyab.spotifymusic_", StringComparison.Ordinal),
            "firefox.exe" => id is "308046b0af4a39cb" or "e7cf176e110c211b",
            _ => false
        };
    }
}
