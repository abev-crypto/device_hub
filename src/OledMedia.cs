using System.Buffers.Binary;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using Windows.Media.Editing;
using Windows.Storage;

namespace G600Studio;

internal sealed class OledMedia
{
    private const int SampleSize = 768;
    private const long Millisecond = TimeSpan.TicksPerMillisecond;
    private readonly string file;
    private readonly long[]? imageEnds;
    private readonly MediaComposition? video;
    private readonly bool wide;
    internal TimeSpan Duration { get; }
    internal bool IsStill => imageEnds?.Length == 1;

    private OledMedia(string file, TimeSpan duration, long[]? imageEnds, MediaComposition? video = null, bool wide = true)
    {
        this.file = file;
        Duration = duration;
        this.imageEnds = imageEnds;
        this.video = video;
        this.wide = wide;
    }

    internal static async Task<OledMedia> OpenAsync(string file, CancellationToken token)
    {
        if (Path.GetExtension(file).Equals(".mp4", StringComparison.OrdinalIgnoreCase))
        {
            var source = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(file)).AsTask(token).ConfigureAwait(false);
            var clip = await MediaClip.CreateFromFileAsync(source).AsTask(token).ConfigureAwait(false);
            if (clip.OriginalDuration <= TimeSpan.Zero)
                throw new InvalidDataException("MP4 の再生時間を読み込めませんでした。");
            var dimensions = clip.GetVideoEncodingProperties();
            var video = new MediaComposition();
            video.Clips.Add(clip);
            return new(file, clip.OriginalDuration, null, video, dimensions.Width >= dimensions.Height);
        }

        return await Task.Run(() => OpenImage(file), token).ConfigureAwait(false);
    }

    private static OledMedia OpenImage(string file)
    {
        using var stream = OpenImageStream(file);
        using var image = Image.FromStream(stream, useEmbeddedColorManagement: false, validateImageData: true);
        if (image.Width > 2048 || image.Height > 2048) throw new InvalidDataException("画像は縦横 2048 ピクセル以内にしてください。");
        bool gif = image.RawFormat.Guid == ImageFormat.Gif.Guid;
        if (!gif && image.RawFormat.Guid != ImageFormat.Png.Guid) throw new InvalidDataException("MP4・GIF・PNG のいずれかを選んでください。");
        int count = gif ? image.GetFrameCount(FrameDimension.Time) : 1;
        if (count is < 1 or > 1500) throw new InvalidDataException("この GIF のフレーム数は対応範囲外です。");

        byte[]? delays = gif && image.PropertyIdList.Contains(0x5100) ? image.GetPropertyItem(0x5100)?.Value : null;
        var ends = new long[count];
        long end = 0;
        for (int index = 0; index < count; index++)
        {
            long delay = delays?.Length >= (index + 1) * 4
                ? Math.Clamp((long)BinaryPrimitives.ReadUInt32LittleEndian(delays.AsSpan(index * 4)) * 10, 45, 10000)
                : 100;
            ends[index] = end += delay * Millisecond;
        }
        return new(file, TimeSpan.FromTicks(end), ends);
    }

    internal Task<Bitmap> ReadPosterAsync(CancellationToken token) => ReadPreviewFrameAsync(TimeSpan.Zero, token);

    internal async Task<Bitmap> ReadPreviewFrameAsync(TimeSpan time, CancellationToken token)
    {
        long tick = Math.Clamp(time.Ticks, 0, Duration.Ticks - 1);
        var results = await DecodeAsync([tick], token).ConfigureAwait(false);
        return results[0];
    }

    internal async Task<OledMediaFrames> ReadLoopAsync(TimeSpan head, TimeSpan tail, int maximumFrames, CancellationToken token)
    {
        var plan = Plan(head, tail, maximumFrames);
        var images = await DecodeAsync(plan.Timestamps, token).ConfigureAwait(false);
        return new(images, plan.Delays);
    }

    private (long[] Timestamps, ushort[] Delays) Plan(TimeSpan head, TimeSpan tail, int maximum)
    {
        long start = head.Ticks, end = Duration.Ticks - tail.Ticks;
        long span = end - start;
        if (head < TimeSpan.Zero || tail < TimeSpan.Zero || span <= 0)
            throw new InvalidDataException("ループに使う区間が残るようにカット秒数を調整してください。");
        if (span > maximum * 10000L * Millisecond)
            throw new InvalidDataException($"ループに使う区間は {maximum * 10} 秒以内にしてください。");

        long[]? edges = null;
        if (imageEnds != null)
        {
            var boundaries = new List<long> { start };
            foreach (long tick in imageEnds)
                if (tick - boundaries[^1] >= 45 * Millisecond && end - tick >= 45 * Millisecond)
                    boundaries.Add(tick);
            boundaries.Add(end);
            edges = boundaries.ToArray();
        }
        if (edges == null || edges.Length > maximum + 1 ||
            edges.Zip(edges.Skip(1)).Any(pair => pair.Second - pair.First > 10000 * Millisecond))
        {
            int count = (int)Math.Clamp((span + 100 * Millisecond - 1) / (100 * Millisecond), 1, maximum);
            edges = Enumerable.Range(0, count + 1).Select(index => start + span * index / count).ToArray();
        }
        var times = edges[..^1];
        var delays = new ushort[times.Length];
        for (int index = 0; index < times.Length; index++)
        {
            long previous = (edges[index] - start + Millisecond / 2) / Millisecond;
            long next = (edges[index + 1] - start + Millisecond / 2) / Millisecond;
            delays[index] = (ushort)Math.Clamp(next - previous, 45, 10000);
            if (imageEnds != null) times[index] += (edges[index + 1] - edges[index]) / 2;
        }
        return (times, delays);
    }

    private async Task<Bitmap[]> DecodeAsync(long[] ticks, CancellationToken token)
    {
        if (video == null)
            return await Task.Run(() => DecodeImages(ticks, token), token).ConfigureAwait(false);

        int width = wide ? SampleSize : 0, height = wide ? 0 : SampleSize;
        var times = ticks.Select(TimeSpan.FromTicks).ToArray();
        var thumbnails = await video.GetThumbnailsAsync(times, width, height, VideoFramePrecision.NearestFrame)
            .AsTask(token).ConfigureAwait(false);
        var frames = new List<Bitmap>(ticks.Length);
        try
        {
            if (thumbnails.Count != ticks.Length) throw new InvalidDataException("MP4 のプレビューフレームが揃いませんでした。");
            foreach (var thumbnail in thumbnails)
            {
                token.ThrowIfCancellationRequested();
                using var source = thumbnail.AsStreamForRead();
                using var decoded = Image.FromStream(source, useEmbeddedColorManagement: false, validateImageData: true);
                frames.Add(Sample(decoded));
            }
            return frames.ToArray();
        }
        catch
        {
            foreach (var frame in frames) frame.Dispose();
            throw;
        }
        finally
        {
            foreach (var thumbnail in thumbnails) thumbnail.Dispose();
        }
    }

    private Bitmap[] DecodeImages(long[] ticks, CancellationToken token)
    {
        using var stream = OpenImageStream(file);
        using var image = Image.FromStream(stream);
        var ends = imageEnds!;
        bool gif = image.RawFormat.Guid == ImageFormat.Gif.Guid;
        if ((gif ? image.GetFrameCount(FrameDimension.Time) : 1) != ends.Length ||
            image.Width > 2048 || image.Height > 2048 ||
            (!gif && image.RawFormat.Guid != ImageFormat.Png.Guid))
            throw new InvalidDataException("元の画像が変わりました。ファイルを開き直してください。");

        var frames = new List<Bitmap>(ticks.Length);
        try
        {
            foreach (long tick in ticks)
            {
                token.ThrowIfCancellationRequested();
                if (gif)
                {
                    int found = Array.BinarySearch(ends, tick);
                    image.SelectActiveFrame(FrameDimension.Time, found < 0 ? ~found : found + 1);
                }
                frames.Add(Sample(image));
            }
            return frames.ToArray();
        }
        catch
        {
            foreach (var frame in frames) frame.Dispose();
            throw;
        }
    }

    private static FileStream OpenImageStream(string file)
    {
        var stream = File.OpenRead(file);
        if (stream.Length <= 16 * 1024 * 1024) return stream;
        stream.Dispose();
        throw new InvalidDataException("OLED 用の画像は 16 MB 以下にしてください。");
    }

    private static Bitmap Sample(Image source)
    {
        double scale = Math.Min(1, SampleSize / (double)Math.Max(source.Width, source.Height));
        var frame = new Bitmap(Math.Max(1, (int)Math.Round(source.Width * scale)),
            Math.Max(1, (int)Math.Round(source.Height * scale)));
        try
        {
            using var graphics = Graphics.FromImage(frame);
            graphics.Clear(Color.Black);
            graphics.InterpolationMode = scale == 1 ? InterpolationMode.NearestNeighbor : InterpolationMode.HighQualityBilinear;
            graphics.PixelOffsetMode = PixelOffsetMode.Half;
            graphics.DrawImage(source, new Rectangle(0, 0, frame.Width, frame.Height),
                new Rectangle(0, 0, source.Width, source.Height), GraphicsUnit.Pixel);
            return frame;
        }
        catch
        {
            frame.Dispose();
            throw;
        }
    }
}

internal sealed record OledMediaFrames(Bitmap[] Images, ushort[] Delays) : IDisposable
{
    public void Dispose()
    {
        foreach (var image in Images) image.Dispose();
    }
}
