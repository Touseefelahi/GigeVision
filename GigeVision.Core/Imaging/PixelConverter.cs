using GigeVision.Core.Enums;
using GigeVision.Core.Models;
using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Threading.Tasks;

namespace GigeVision.Core.Imaging
{
    /// <summary>
    /// Pure C# pixel conversions for display and analysis: unpacking of 10/12 bit packed formats and conversion of
    /// any common GigE Vision pixel format to BGRA 32 bit (the layout of Avalonia/WPF/WinForms bitmaps).
    /// Bayer images use a fast 2x2 demosaic that is fine for preview; use GigeVision.OpenCV for high quality demosaic.
    /// </summary>
    public static class PixelConverter
    {
        private const int ParallelThreshold = 512 * 512;

        /// <summary>
        /// True when <see cref="ToBgra32(ReadOnlySpan{byte}, PixelFormat, int, int, Span{byte}, int)"/> handles the format
        /// </summary>
        public static bool IsSupported(PixelFormat format)
        {
            if (IsGrayOrBayer(format))
            {
                return SampleLayout(format) != Layout.Unknown;
            }
            return format is PixelFormat.RGB8Packed or PixelFormat.BGR8Packed or PixelFormat.RGBA8Packed or PixelFormat.BGRA8Packed
                or PixelFormat.YUV422Packed or PixelFormat.YUYVPacked;
        }

        /// <summary>
        /// Significant bits of one sample (8 for Mono8, 12 for Mono12 and Mono12Packed...)
        /// </summary>
        public static int SignificantBits(PixelFormat format)
        {
            string name = format.ToString();
            if (name.Contains("16", StringComparison.Ordinal)) return 16;
            if (name.Contains("14", StringComparison.Ordinal)) return 14;
            if (name.Contains("12", StringComparison.Ordinal)) return 12;
            if (name.Contains("10", StringComparison.Ordinal)) return 10;
            return 8;
        }

        /// <summary>
        /// True for single channel formats (mono and raw Bayer)
        /// </summary>
        public static bool IsGrayOrBayer(PixelFormat format) => PixelFormatInfo.IsMonochrome(format);

        /// <summary>
        /// Unpacks a mono or Bayer image to one 16 bit value per pixel (values keep their range, 0..4095 for 12 bit).
        /// Handles 8 bit, 16 bit containers, GigE Vision packed (Mono12Packed...) and PFNC packed (Mono10p, Mono12p).
        /// </summary>
        public static void Unpack(ReadOnlySpan<byte> source, PixelFormat format, Span<ushort> destination)
        {
            int count = destination.Length;
            switch (SampleLayout(format))
            {
                case Layout.Byte:
                    for (int i = 0; i < count && i < source.Length; i++) destination[i] = source[i];
                    break;

                case Layout.UInt16:
                    for (int i = 0; i < count && (i * 2) + 1 < source.Length; i++)
                    {
                        destination[i] = BinaryPrimitives.ReadUInt16LittleEndian(source.Slice(i * 2));
                    }
                    break;

                case Layout.GigePacked12:
                    for (int i = 0, b = 0; i < count && b + 2 < source.Length; i += 2, b += 3)
                    {
                        destination[i] = (ushort)((source[b] << 4) | (source[b + 1] & 0x0F));
                        if (i + 1 < count) destination[i + 1] = (ushort)((source[b + 2] << 4) | (source[b + 1] >> 4));
                    }
                    break;

                case Layout.GigePacked10:
                    for (int i = 0, b = 0; i < count && b + 2 < source.Length; i += 2, b += 3)
                    {
                        destination[i] = (ushort)((source[b] << 2) | (source[b + 1] & 0x03));
                        if (i + 1 < count) destination[i + 1] = (ushort)((source[b + 2] << 2) | ((source[b + 1] >> 4) & 0x03));
                    }
                    break;

                case Layout.LsbPacked:
                    {
                        int bits = PixelFormatInfo.BitsPerPixel(format);
                        int mask = (1 << bits) - 1;
                        long bit = 0;
                        for (int i = 0; i < count; i++, bit += bits)
                        {
                            int index = (int)(bit >> 3);
                            if (index + 1 >= source.Length && index >= source.Length) break;
                            int value = source[index];
                            if (index + 1 < source.Length) value |= source[index + 1] << 8;
                            if (index + 2 < source.Length) value |= source[index + 2] << 16;
                            destination[i] = (ushort)((value >> (int)(bit & 7)) & mask);
                        }
                        break;
                    }

                default:
                    throw new NotSupportedException($"{format} is not a mono or Bayer format");
            }
        }

        /// <summary>
        /// Converts one frame to BGRA 32 bit (alpha 255)
        /// </summary>
        /// <param name="source">Frame bytes as sent by the camera</param>
        /// <param name="format">Pixel format of the frame</param>
        /// <param name="width">Width in pixels</param>
        /// <param name="height">Height in pixels</param>
        /// <param name="destination">BGRA buffer, at least stride * height bytes</param>
        /// <param name="destinationStride">Bytes per destination row (0: width * 4)</param>
        /// <returns>False when the format is not supported</returns>
        public static unsafe bool ToBgra32(ReadOnlySpan<byte> source, PixelFormat format, int width, int height, Span<byte> destination, int destinationStride = 0)
        {
            if (width <= 0 || height <= 0) return false;
            if (destinationStride <= 0) destinationStride = width * 4;
            if (destination.Length < (long)destinationStride * (height - 1) + (width * 4)) throw new ArgumentException("Destination is too small", nameof(destination));

            if (IsGrayOrBayer(format))
            {
                var layout = SampleLayout(format);
                if (layout == Layout.Unknown) return false;
                int pixels = width * height;
                byte[] gray = ArrayPool<byte>.Shared.Rent(pixels);
                try
                {
                    ToGray8(source, format, layout, gray.AsSpan(0, pixels));
                    fixed (byte* g = gray)
                    fixed (byte* d = destination)
                    {
                        var bayer = BayerPattern(format);
                        if (bayer == Bayer.None)
                        {
                            GrayToBgra(g, d, width, height, destinationStride);
                        }
                        else
                        {
                            Demosaic(g, d, width, height, destinationStride, bayer);
                        }
                    }
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(gray);
                }
                return true;
            }

            fixed (byte* s = source)
            fixed (byte* d = destination)
            {
                switch (format)
                {
                    case PixelFormat.RGB8Packed:
                        return Swizzle(s, source.Length, d, width, height, destinationStride, 3, 2, 1, 0);
                    case PixelFormat.BGR8Packed:
                        return Swizzle(s, source.Length, d, width, height, destinationStride, 3, 0, 1, 2);
                    case PixelFormat.RGBA8Packed:
                        return Swizzle(s, source.Length, d, width, height, destinationStride, 4, 2, 1, 0);
                    case PixelFormat.BGRA8Packed:
                        return Swizzle(s, source.Length, d, width, height, destinationStride, 4, 0, 1, 2);
                    case PixelFormat.YUV422Packed:
                        return Yuv422(s, source.Length, d, width, height, destinationStride, uyvy: true);
                    case PixelFormat.YUYVPacked:
                        return Yuv422(s, source.Length, d, width, height, destinationStride, uyvy: false);
                    default:
                        return false;
                }
            }
        }

        /// <summary>
        /// Converts a frame to BGRA 32 bit
        /// </summary>
        public static bool ToBgra32(GvspFrame frame, Span<byte> destination, int destinationStride = 0)
        {
            return ToBgra32(frame.Data, frame.PixelFormat, frame.Width, frame.Height, destination, destinationStride);
        }

        /// <summary>
        /// Raw value of one pixel as text, for a mouse position readout (e.g. "812", "R 12 G 40 B 200", "B 34 (Bayer)")
        /// </summary>
        public static string DescribePixel(ReadOnlySpan<byte> source, PixelFormat format, int width, int height, int x, int y)
        {
            if (x < 0 || y < 0 || x >= width || y >= height) return string.Empty;
            long pixel = (long)y * width + x;
            if (IsGrayOrBayer(format))
            {
                var layout = SampleLayout(format);
                if (layout == Layout.Unknown) return string.Empty;
                ushort value = ReadSample(source, format, layout, pixel);
                var bayer = BayerPattern(format);
                if (bayer == Bayer.None) return value.ToString();
                return $"{value} ({BayerColorAt(bayer, x, y)})";
            }
            int bpp = PixelFormatInfo.BitsPerPixel(format) / 8;
            long offset = pixel * bpp;
            switch (format)
            {
                case PixelFormat.RGB8Packed:
                case PixelFormat.RGBA8Packed:
                    if (offset + 2 >= source.Length) return string.Empty;
                    return $"R {source[(int)offset]} G {source[(int)offset + 1]} B {source[(int)offset + 2]}";
                case PixelFormat.BGR8Packed:
                case PixelFormat.BGRA8Packed:
                    if (offset + 2 >= source.Length) return string.Empty;
                    return $"R {source[(int)offset + 2]} G {source[(int)offset + 1]} B {source[(int)offset]}";
                case PixelFormat.YUV422Packed:
                case PixelFormat.YUYVPacked:
                    {
                        long pair = (pixel / 2) * 4;
                        if (pair + 3 >= source.Length) return string.Empty;
                        bool uyvy = format == PixelFormat.YUV422Packed;
                        int yv = uyvy ? source[(int)pair + 1 + ((int)(pixel & 1) * 2)] : source[(int)pair + ((int)(pixel & 1) * 2)];
                        int u = uyvy ? source[(int)pair] : source[(int)pair + 1];
                        int v = uyvy ? source[(int)pair + 2] : source[(int)pair + 3];
                        return $"Y {yv} U {u} V {v}";
                    }
                default:
                    return string.Empty;
            }
        }

        private enum Layout
        {
            Unknown,
            Byte,
            UInt16,
            GigePacked10,
            GigePacked12,
            LsbPacked,
        }

        private enum Bayer
        {
            None,
            RG,
            GR,
            GB,
            BG,
        }

        private static Layout SampleLayout(PixelFormat format)
        {
            int bits = PixelFormatInfo.BitsPerPixel(format);
            string name = format.ToString();
            if (bits == 8) return Layout.Byte;
            if (bits == 16) return Layout.UInt16;
            if (name.EndsWith("Packed", StringComparison.Ordinal) && bits == 12)
            {
                return name.Contains("10", StringComparison.Ordinal) ? Layout.GigePacked10 : Layout.GigePacked12;
            }
            if (name.EndsWith("p", StringComparison.Ordinal) && (bits == 10 || bits == 12)) return Layout.LsbPacked;
            return Layout.Unknown;
        }

        private static Bayer BayerPattern(PixelFormat format)
        {
            string name = format.ToString();
            if (!name.StartsWith("Bayer", StringComparison.Ordinal)) return Bayer.None;
            return name.Substring(5, 2) switch
            {
                "RG" => Bayer.RG,
                "GR" => Bayer.GR,
                "GB" => Bayer.GB,
                "BG" => Bayer.BG,
                _ => Bayer.None,
            };
        }

        private static string BayerColorAt(Bayer bayer, int x, int y)
        {
            int cell = ((y & 1) << 1) | (x & 1);
            string pattern = bayer switch
            {
                Bayer.RG => "RGGB",
                Bayer.GR => "GRBG",
                Bayer.GB => "GBRG",
                _ => "BGGR",
            };
            return pattern[cell].ToString();
        }

        private static ushort ReadSample(ReadOnlySpan<byte> source, PixelFormat format, Layout layout, long pixel)
        {
            switch (layout)
            {
                case Layout.Byte:
                    return pixel < source.Length ? source[(int)pixel] : (ushort)0;
                case Layout.UInt16:
                    return (pixel * 2) + 1 < source.Length ? BinaryPrimitives.ReadUInt16LittleEndian(source.Slice((int)(pixel * 2))) : (ushort)0;
                default:
                    {
                        // Unpack the small group that holds the pixel
                        long first = pixel & ~1L;
                        long bitStart = first * PixelFormatInfo.BitsPerPixel(format);
                        int byteStart = (int)(bitStart / 8);
                        if (byteStart >= source.Length) return 0;
                        Span<ushort> values = stackalloc ushort[2];
                        Unpack(source.Slice(byteStart, Math.Min(4, source.Length - byteStart)), format, values);
                        return values[(int)(pixel - first)];
                    }
            }
        }

        private static void ToGray8(ReadOnlySpan<byte> source, PixelFormat format, Layout layout, Span<byte> gray)
        {
            if (layout == Layout.Byte)
            {
                int count = Math.Min(source.Length, gray.Length);
                source.Slice(0, count).CopyTo(gray);
                gray.Slice(count).Clear();
                return;
            }
            int shift = Math.Max(0, SignificantBits(format) - 8);
            if (layout == Layout.UInt16)
            {
                int count = Math.Min(source.Length / 2, gray.Length);
                for (int i = 0; i < count; i++)
                {
                    gray[i] = (byte)Math.Min(255, BinaryPrimitives.ReadUInt16LittleEndian(source.Slice(i * 2)) >> shift);
                }
                gray.Slice(count).Clear();
                return;
            }
            ushort[] values = ArrayPool<ushort>.Shared.Rent(gray.Length);
            try
            {
                var span = values.AsSpan(0, gray.Length);
                span.Clear();
                Unpack(source, format, span);
                for (int i = 0; i < span.Length; i++)
                {
                    gray[i] = (byte)Math.Min(255, span[i] >> shift);
                }
            }
            finally
            {
                ArrayPool<ushort>.Shared.Return(values);
            }
        }

        private static unsafe void ForRows(int height, int width, Action<int, int> rows)
        {
            if ((long)width * height < ParallelThreshold || Environment.ProcessorCount < 2)
            {
                rows(0, height);
                return;
            }
            int blocks = Math.Min(Environment.ProcessorCount, Math.Max(1, height / 16));
            int perBlock = (height + blocks - 1) / blocks;
            // Keep blocks on even rows so Bayer cells are not split
            if ((perBlock & 1) != 0) perBlock++;
            Parallel.For(0, blocks, block =>
            {
                int from = block * perBlock;
                int to = Math.Min(height, from + perBlock);
                if (from < to) rows(from, to);
            });
        }

        private static unsafe void GrayToBgra(byte* gray, byte* destination, int width, int height, int stride)
        {
            nint g = (nint)gray, d = (nint)destination;
            ForRows(height, width, (from, to) =>
            {
                for (int y = from; y < to; y++)
                {
                    byte* src = (byte*)g + ((long)y * width);
                    uint* dst = (uint*)((byte*)d + ((long)y * stride));
                    for (int x = 0; x < width; x++)
                    {
                        uint v = src[x];
                        dst[x] = 0xFF000000u | (v << 16) | (v << 8) | v;
                    }
                }
            });
        }

        private static unsafe void Demosaic(byte* gray, byte* destination, int width, int height, int stride, Bayer bayer)
        {
            nint g = (nint)gray, d = (nint)destination;
            ForRows(height, width, (from, to) =>
            {
                byte* src = (byte*)g;
                for (int y = from & ~1; y < to; y += 2)
                {
                    int y1 = Math.Min(y + 1, height - 1);
                    byte* row0 = src + ((long)y * width);
                    byte* row1 = src + ((long)y1 * width);
                    uint* out0 = (uint*)((byte*)d + ((long)y * stride));
                    uint* out1 = (uint*)((byte*)d + ((long)y1 * stride));
                    for (int x = 0; x < width; x += 2)
                    {
                        int x1 = Math.Min(x + 1, width - 1);
                        int a = row0[x], b = row0[x1], c = row1[x], e = row1[x1];
                        int r, gr, bl;
                        switch (bayer)
                        {
                            case Bayer.RG: r = a; gr = (b + c) >> 1; bl = e; break;
                            case Bayer.GR: r = b; gr = (a + e) >> 1; bl = c; break;
                            case Bayer.GB: r = c; gr = (a + e) >> 1; bl = b; break;
                            default: r = e; gr = (b + c) >> 1; bl = a; break;
                        }
                        uint color = 0xFF000000u | ((uint)r << 16) | ((uint)gr << 8) | (uint)bl;
                        out0[x] = color;
                        out0[x1] = color;
                        if (y1 < to)
                        {
                            out1[x] = color;
                            out1[x1] = color;
                        }
                    }
                }
            });
        }

        private static unsafe bool Swizzle(byte* source, int length, byte* destination, int width, int height, int stride, int bytesPerPixel, int blue, int green, int red)
        {
            if ((long)width * height * bytesPerPixel > length) return false;
            nint s = (nint)source, d = (nint)destination;
            ForRows(height, width, (from, to) =>
            {
                for (int y = from; y < to; y++)
                {
                    byte* src = (byte*)s + ((long)y * width * bytesPerPixel);
                    byte* dst = (byte*)d + ((long)y * stride);
                    for (int x = 0; x < width; x++, src += bytesPerPixel, dst += 4)
                    {
                        dst[0] = src[blue];
                        dst[1] = src[green];
                        dst[2] = src[red];
                        dst[3] = 255;
                    }
                }
            });
            return true;
        }

        private static unsafe bool Yuv422(byte* source, int length, byte* destination, int width, int height, int stride, bool uyvy)
        {
            if ((long)width * height * 2 > length) return false;
            nint s = (nint)source, d = (nint)destination;
            ForRows(height, width, (from, to) =>
            {
                for (int y = from; y < to; y++)
                {
                    byte* src = (byte*)s + ((long)y * width * 2);
                    byte* dst = (byte*)d + ((long)y * stride);
                    for (int x = 0; x + 1 < width; x += 2, src += 4)
                    {
                        int y0, y1, u, v;
                        if (uyvy)
                        {
                            u = src[0]; y0 = src[1]; v = src[2]; y1 = src[3];
                        }
                        else
                        {
                            y0 = src[0]; u = src[1]; y1 = src[2]; v = src[3];
                        }
                        WriteYuv(dst + (x * 4), y0, u, v);
                        WriteYuv(dst + ((x + 1) * 4), y1, u, v);
                    }
                }
            });
            return true;
        }

        private static unsafe void WriteYuv(byte* destination, int y, int u, int v)
        {
            // BT.601 full range
            int c = y, dd = u - 128, e = v - 128;
            destination[2] = Clamp(c + ((359 * e) >> 8));
            destination[1] = Clamp(c - (((88 * dd) + (183 * e)) >> 8));
            destination[0] = Clamp(c + ((454 * dd) >> 8));
            destination[3] = 255;
        }

        private static byte Clamp(int value) => (byte)Math.Clamp(value, 0, 255);
    }
}
