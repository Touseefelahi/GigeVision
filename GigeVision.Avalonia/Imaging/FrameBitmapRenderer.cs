using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using GigeVision.Core.Enums;
using GigeVision.Core.Imaging;
using GigeVision.Core.Models;
using PixelFormat = GigeVision.Core.Enums.PixelFormat;

namespace GigeVision.Avalonia.Imaging
{
    /// <summary>
    /// Turns camera frames into Avalonia bitmaps for <see cref="Controls.ImageViewer"/>.
    /// Call <see cref="Render(GvspFrame)"/> from the receiver thread: the frame is converted there (all cores for big frames)
    /// into a back buffer and shown on the UI thread. When the UI is still busy with the previous frame the new one is skipped,
    /// so a fast camera never slows the application down.
    /// </summary>
    public sealed class FrameBitmapRenderer : IDisposable
    {
        private readonly object sync = new();
        private readonly WriteableBitmap?[] bitmaps = new WriteableBitmap?[2];
        private int back;
        private int pendingUi;
        private byte[] raw = Array.Empty<byte>();
        private int rawLength;
        private PixelFormat rawFormat;
        private int rawWidth, rawHeight;
        private long displayed;
        private long skipped;

        /// <summary>Called on the UI thread with the bitmap to show</summary>
        public Action<WriteableBitmap>? BitmapReady { get; set; }

        /// <summary>Keeps a copy of the last frame bytes for <see cref="DescribePixel"/> (default true)</summary>
        public bool KeepRawFrame { get; set; } = true;

        /// <summary>Frames converted and shown</summary>
        public long FramesDisplayed => Interlocked.Read(ref displayed);

        /// <summary>Frames not shown because the UI was busy</summary>
        public long FramesSkipped => Interlocked.Read(ref skipped);

        /// <summary>Converts and shows a frame (any thread)</summary>
        public bool Render(GvspFrame frame) => Render(frame.Data, frame.PixelFormat, frame.Width, frame.Height);

        /// <summary>Converts and shows raw image bytes (any thread)</summary>
        public bool Render(ReadOnlySpan<byte> data, PixelFormat format, int width, int height)
        {
            if (width <= 0 || height <= 0) return false;
            if (Interlocked.CompareExchange(ref pendingUi, 1, 0) != 0)
            {
                Interlocked.Increment(ref skipped);
                return false;
            }
            WriteableBitmap bitmap;
            lock (sync)
            {
                bitmap = GetBackBuffer(width, height);
                bool converted;
                using (var buffer = bitmap.Lock())
                {
                    unsafe
                    {
                        var span = new Span<byte>(buffer.Address.ToPointer(), buffer.RowBytes * height);
                        converted = PixelConverter.ToBgra32(data, format, width, height, span, buffer.RowBytes);
                    }
                }
                if (!converted)
                {
                    Volatile.Write(ref pendingUi, 0);
                    return false;
                }
                if (KeepRawFrame)
                {
                    if (raw.Length < data.Length) raw = new byte[data.Length];
                    data.CopyTo(raw);
                    rawLength = data.Length;
                    rawFormat = format;
                    rawWidth = width;
                    rawHeight = height;
                }
                back ^= 1;
            }
            Interlocked.Increment(ref displayed);
            Dispatcher.UIThread.Post(() =>
            {
                try
                {
                    BitmapReady?.Invoke(bitmap);
                }
                finally
                {
                    Volatile.Write(ref pendingUi, 0);
                }
            }, DispatcherPriority.Render);
            return true;
        }

        /// <summary>Raw value of a pixel of the last shown frame (for <see cref="Controls.ImageViewer.PixelValueProvider"/>)</summary>
        public string DescribePixel(int x, int y)
        {
            lock (sync)
            {
                if (rawLength == 0) return string.Empty;
                return PixelConverter.DescribePixel(raw.AsSpan(0, rawLength), rawFormat, rawWidth, rawHeight, x, y);
            }
        }

        /// <summary>Copy of the last frame bytes with its format, for saving</summary>
        public (byte[] data, PixelFormat format, int width, int height) GetLastFrame()
        {
            lock (sync)
            {
                return (raw.AsSpan(0, rawLength).ToArray(), rawFormat, rawWidth, rawHeight);
            }
        }

        public void Dispose()
        {
            lock (sync)
            {
                foreach (var bitmap in bitmaps)
                {
                    bitmap?.Dispose();
                }
                Array.Clear(bitmaps);
            }
        }

        private WriteableBitmap GetBackBuffer(int width, int height)
        {
            var bitmap = bitmaps[back];
            if (bitmap == null || bitmap.PixelSize.Width != width || bitmap.PixelSize.Height != height)
            {
                // The old bitmap may still be on screen: let the GC take it instead of disposing it under the renderer
                bitmap = new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96), global::Avalonia.Platform.PixelFormat.Bgra8888, AlphaFormat.Opaque);
                bitmaps[back] = bitmap;
            }
            return bitmap;
        }
    }
}
