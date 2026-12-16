using GigeVision.Core.Enums;
using System;

namespace GigeVision.Core.Models
{
    /// <summary>
    /// PFNC (Pixel Format Naming Convention) helpers. Bits 16..23 of a GigE Vision pixel format hold the
    /// number of bits per pixel, bits 24..31 tell mono (0x01) or color (0x02). Bit 31 marks a vendor format.
    /// Formats added to <see cref="PixelFormatRegistry"/> are checked first.
    /// </summary>
    public static class PixelFormatInfo
    {
        /// <summary>
        /// Effective bits per pixel (8, 10, 12, 16, 24...)
        /// </summary>
        public static int BitsPerPixel(PixelFormat pixelFormat) => BitsPerPixel((uint)pixelFormat);

        /// <summary>
        /// Effective bits per pixel from a raw PFNC value
        /// </summary>
        public static int BitsPerPixel(uint pixelFormat)
        {
            if (PixelFormatRegistry.TryGet(pixelFormat, out var custom) && custom.BitsPerPixel > 0)
            {
                return custom.BitsPerPixel;
            }
            return (int)((pixelFormat >> 16) & 0xFF);
        }

        /// <summary>
        /// Readable name: the registered name for a custom format, the enum name for a standard one,
        /// otherwise the hex code (for example "0x81080B99").
        /// </summary>
        public static string GetName(PixelFormat pixelFormat) => GetName((uint)pixelFormat);

        /// <inheritdoc cref="GetName(PixelFormat)"/>
        public static string GetName(uint pixelFormat)
        {
            if (PixelFormatRegistry.TryGet(pixelFormat, out var custom))
            {
                return custom.Name;
            }
            if (Enum.IsDefined(typeof(PixelFormat), pixelFormat))
            {
                return ((PixelFormat)pixelFormat).ToString();
            }
            return $"0x{pixelFormat:X8}";
        }

        /// <summary>
        /// Vendor specific format (bit 31 set)
        /// </summary>
        public static bool IsCustom(PixelFormat pixelFormat) => ((uint)pixelFormat & 0x80000000) != 0;

        /// <summary>
        /// Frame size changes per frame (a registered compressed format). The receiver then uses the trailer to know the size.
        /// </summary>
        public static bool IsCompressed(PixelFormat pixelFormat) => PixelFormatRegistry.TryGet((uint)pixelFormat, out var custom) && custom.IsCompressed;

        /// <summary>
        /// Bytes needed for one frame (packed formats are rounded up to whole bytes)
        /// </summary>
        public static long FrameSize(PixelFormat pixelFormat, long width, long height)
        {
            long bits = width * height * BitsPerPixel(pixelFormat);
            return (bits + 7) / 8;
        }

        /// <summary>
        /// Whole bytes per pixel, rounded up (1 for 8 bit, 2 for 10/12/16 bit, 3 for RGB8...). Use
        /// <see cref="FrameSize"/> for buffer sizes, packed formats are smaller than this suggests.
        /// </summary>
        public static int BytesPerPixel(PixelFormat pixelFormat) => Math.Max(1, (BitsPerPixel(pixelFormat) + 7) / 8);

        /// <summary>
        /// Monochrome format (Mono or Bayer raw)
        /// </summary>
        public static bool IsMonochrome(PixelFormat pixelFormat) => ((((uint)pixelFormat) >> 24) & 0x7F) == 0x01;

        /// <summary>
        /// Bayer raw formats
        /// </summary>
        public static bool IsBayer(PixelFormat pixelFormat)
        {
            if (PixelFormatRegistry.TryGet((uint)pixelFormat, out var custom))
            {
                return custom.IsBayer;
            }
            return pixelFormat.ToString().StartsWith("Bayer", StringComparison.Ordinal);
        }

        /// <summary>
        /// Packed formats: pixels are not byte aligned
        /// </summary>
        public static bool IsPacked(PixelFormat pixelFormat) => BitsPerPixel(pixelFormat) % 8 != 0;
    }
}
