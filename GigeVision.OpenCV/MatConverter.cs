using Emgu.CV;
using Emgu.CV.CvEnum;
using GigeVision.Core.Enums;
using GigeVision.Core.Imaging;
using GigeVision.Core.Models;
using System.Runtime.InteropServices;

namespace GigeVision.OpenCV
{
    /// <summary>
    /// Converts GigE Vision frames to OpenCV Mats
    /// </summary>
    public static class MatConverter
    {
        /// <summary>
        /// Copies a frame into <paramref name="destination"/> (reallocated only when size or type change).
        /// Mono and raw Bayer: 8UC1, or 16UC1 for more than 8 bits (packed formats are unpacked, values keep their range).
        /// RGB/BGR/YUV: 8UC3 BGR (the OpenCV order). With <paramref name="demosaic"/> Bayer frames become 8UC3/16UC3 BGR.
        /// </summary>
        /// <returns>False when the pixel format is not supported</returns>
        public static bool ToMat(ReadOnlySpan<byte> data, PixelFormat format, int width, int height, Mat destination, bool demosaic = false)
        {
            if (width <= 0 || height <= 0) return false;
            if (PixelConverter.IsGrayOrBayer(format))
            {
                return GrayOrBayer(data, format, width, height, destination, demosaic);
            }
            switch (format)
            {
                case PixelFormat.BGR8Packed:
                    Ensure(destination, height, width, DepthType.Cv8U, 3);
                    return Copy(data, destination, width * height * 3);

                case PixelFormat.RGB8Packed:
                    return Convert(data, width, height, DepthType.Cv8U, 3, destination, ColorConversion.Rgb2Bgr, 3);

                case PixelFormat.BGRA8Packed:
                    return Convert(data, width, height, DepthType.Cv8U, 4, destination, ColorConversion.Bgra2Bgr, 3);

                case PixelFormat.RGBA8Packed:
                    return Convert(data, width, height, DepthType.Cv8U, 4, destination, ColorConversion.Rgba2Bgr, 3);

                case PixelFormat.YUV422Packed:
                    return Convert(data, width, height, DepthType.Cv8U, 2, destination, ColorConversion.Yuv2BgrUyvy, 3);

                case PixelFormat.YUYVPacked:
                    return Convert(data, width, height, DepthType.Cv8U, 2, destination, ColorConversion.Yuv2BgrYuy2, 3);

                default:
                    return false;
            }
        }

        /// <summary>
        /// New Mat with the frame content (see <see cref="ToMat(ReadOnlySpan{byte}, PixelFormat, int, int, Mat, bool)"/>)
        /// </summary>
        public static Mat? ToMat(GvspFrame frame, bool demosaic = false)
        {
            var mat = new Mat();
            if (ToMat(frame.Data, frame.PixelFormat, frame.Width, frame.Height, mat, demosaic))
            {
                return mat;
            }
            mat.Dispose();
            return null;
        }

        /// <summary>
        /// OpenCV conversion that demosaics a GigE Vision (PFNC) Bayer format.
        /// OpenCV names Bayer codes after the second row, so PFNC BayerRG is OpenCV BayerBG.
        /// </summary>
        public static ColorConversion BayerToBgr(PixelFormat format)
        {
            string name = format.ToString();
            if (!name.StartsWith("Bayer", StringComparison.Ordinal)) throw new ArgumentException($"{format} is not a Bayer format", nameof(format));
            return name.Substring(5, 2) switch
            {
                "RG" => ColorConversion.BayerBg2Bgr,
                "GR" => ColorConversion.BayerGb2Bgr,
                "GB" => ColorConversion.BayerGr2Bgr,
                _ => ColorConversion.BayerRg2Bgr,
            };
        }

        /// <summary>
        /// 8 bit BGR copy for display: scales 10..16 bit images down and converts gray to BGR
        /// </summary>
        public static void ToDisplayBgr(Mat source, Mat destination, int significantBits = 8)
        {
            using var scaled = new Mat();
            var input = source;
            if (source.Depth == DepthType.Cv16U)
            {
                double scale = 1.0 / (1 << Math.Clamp(significantBits - 8, 0, 8));
                source.ConvertTo(scaled, DepthType.Cv8U, scale);
                input = scaled;
            }
            switch (input.NumberOfChannels)
            {
                case 1:
                    CvInvoke.CvtColor(input, destination, ColorConversion.Gray2Bgr);
                    break;
                case 4:
                    CvInvoke.CvtColor(input, destination, ColorConversion.Bgra2Bgr);
                    break;
                default:
                    input.CopyTo(destination);
                    break;
            }
        }

        private static bool GrayOrBayer(ReadOnlySpan<byte> data, PixelFormat format, int width, int height, Mat destination, bool demosaic)
        {
            int bits = PixelFormatInfo.BitsPerPixel(format);
            bool wide = PixelConverter.SignificantBits(format) > 8;
            bool bayer = format.ToString().StartsWith("Bayer", StringComparison.Ordinal);
            var target = demosaic && bayer ? new Mat() : destination;
            try
            {
                if (!wide)
                {
                    Ensure(target, height, width, DepthType.Cv8U, 1);
                    if (!Copy(data, target, width * height)) return false;
                }
                else
                {
                    Ensure(target, height, width, DepthType.Cv16U, 1);
                    var span = SpanOf<ushort>(target, width * height);
                    if (bits == 16)
                    {
                        if (data.Length < width * height * 2) return false;
                        MemoryMarshal.Cast<byte, ushort>(data.Slice(0, width * height * 2)).CopyTo(span);
                    }
                    else
                    {
                        PixelConverter.Unpack(data, format, span);
                    }
                }
                if (demosaic && bayer)
                {
                    CvInvoke.CvtColor(target, destination, BayerToBgr(format));
                }
                return true;
            }
            finally
            {
                if (!ReferenceEquals(target, destination)) target.Dispose();
            }
        }

        private static bool Convert(ReadOnlySpan<byte> data, int width, int height, DepthType depth, int channels, Mat destination, ColorConversion code, int outChannels)
        {
            int size = width * height * channels;
            if (data.Length < size) return false;
            unsafe
            {
                fixed (byte* pointer = data)
                {
                    using var source = new Mat(height, width, depth, channels, (IntPtr)pointer, width * channels);
                    CvInvoke.CvtColor(source, destination, code, outChannels);
                }
            }
            return true;
        }

        private static void Ensure(Mat mat, int rows, int cols, DepthType depth, int channels)
        {
            if (mat.Rows != rows || mat.Cols != cols || mat.Depth != depth || mat.NumberOfChannels != channels || !mat.IsContinuous)
            {
                mat.Create(rows, cols, depth, channels);
            }
        }

        private static bool Copy(ReadOnlySpan<byte> data, Mat mat, int size)
        {
            if (data.Length < size) return false;
            data.Slice(0, size).CopyTo(SpanOf<byte>(mat, size));
            return true;
        }

        private static unsafe Span<T> SpanOf<T>(Mat mat, int count) where T : unmanaged
        {
            return new Span<T>(mat.DataPointer.ToPointer(), count);
        }
    }
}
