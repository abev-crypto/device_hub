using System.Buffers.Binary;
using System.Drawing.Drawing2D;

namespace G600Studio;

internal sealed record OledFrame(ushort Delay, byte[] Light);

internal static class OledAnimation
{
    internal static OledFrame[] Render(OledMediaFrames media, RectangleF crop, CancellationToken token)
    {
        const int width = TrackballOledStatus.Width, height = TrackballOledStatus.Height;
        var frames = new OledFrame[media.Images.Length];
        using var pixels = new Bitmap(width, height);
        using var graphics = Graphics.FromImage(pixels);
        graphics.PixelOffsetMode = PixelOffsetMode.Half;
        for (int index = 0; index < frames.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            var image = media.Images[index];
            var source = new RectangleF(crop.X * image.Width, crop.Y * image.Height, crop.Width * image.Width, crop.Height * image.Height);
            float scale = Math.Min(width / source.Width, height / source.Height);
            var fitted = new RectangleF((width - scale * source.Width) / 2, (height - scale * source.Height) / 2,
                scale * source.Width, scale * source.Height);
            graphics.InterpolationMode = scale >= 1 ? InterpolationMode.NearestNeighbor : InterpolationMode.HighQualityBilinear;
            graphics.Clear(Color.Black);
            graphics.DrawImage(image, fitted, source, GraphicsUnit.Pixel);
            var light = new byte[width * height];
            for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                var color = pixels.GetPixel(x, y);
                light[y * width + x] = (byte)((color.R * 299 + color.G * 587 + color.B * 114) / 1000);
            }
            frames[index] = new(media.Delays[index], light);
        }
        return frames;
    }

    internal static byte[] Encode(OledFrame[] frames, int threshold, bool invert)
    {
        const int width = TrackballOledStatus.Width, height = TrackballOledStatus.Height;
        var result = new byte[frames.Length * TrackballOledStatus.FrameBytes];
        for (int index = 0; index < frames.Length; index++)
        {
            int offset = index * TrackballOledStatus.FrameBytes;
            var frame = frames[index];
            BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(offset), frame.Delay);
            for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
                if (Lit(frame.Light[y * width + x], threshold, invert))
                    result[offset + 2 + y / 8 * width + x] |= (byte)(1 << (y % 8));
        }
        return result;
    }

    internal static bool Lit(byte light, int threshold, bool invert) => (light >= threshold) != invert;
}
