using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;

namespace GigeVision.Core.Models
{
    /// <summary>
    /// A vendor pixel format that is not in the standard PFNC list, for example a compressed format.
    /// Register it once with <see cref="PixelFormatRegistry.Register"/> before streaming.
    /// </summary>
    /// <remarks>Based on PR #135 by onitgroup.</remarks>
    public sealed class CustomPixelFormat
    {
        /// <summary>
        /// Creates a custom pixel format description.
        /// </summary>
        /// <param name="name">Readable name, for example "QOI_BayerRG8".</param>
        /// <param name="bitsPerPixel">Bits per pixel used to size buffers. For a compressed format use the uncompressed size (worst case).</param>
        /// <param name="isBayer">True when the data is a Bayer pattern (raw color).</param>
        /// <param name="isCompressed">True when the frame size changes from frame to frame. The receiver then takes the size from the trailer, not from width x height.</param>
        public CustomPixelFormat(string name, int bitsPerPixel, bool isBayer = false, bool isCompressed = false)
        {
            Name = name;
            BitsPerPixel = bitsPerPixel;
            IsBayer = isBayer;
            IsCompressed = isCompressed;
        }

        /// <summary>Readable name</summary>
        public string Name { get; }

        /// <summary>Bits per pixel for buffer sizes</summary>
        public int BitsPerPixel { get; }

        /// <summary>Bayer pattern data</summary>
        public bool IsBayer { get; }

        /// <summary>Frame size is not fixed (compressed data)</summary>
        public bool IsCompressed { get; }
    }

    /// <summary>
    /// Application wide list of vendor pixel formats. <see cref="PixelFormatInfo"/> checks it before the PFNC rules.
    /// <code>
    /// // Lucid QOI compressed Bayer RG 8 bit
    /// PixelFormatRegistry.Register(0x81080B99, new CustomPixelFormat("QOI_BayerRG8", 8, isBayer: true, isCompressed: true));
    /// </code>
    /// </summary>
    /// <remarks>Based on PR #135 by onitgroup.</remarks>
    public static class PixelFormatRegistry
    {
        private static readonly ConcurrentDictionary<uint, CustomPixelFormat> formats = new();

        /// <summary>
        /// Adds or replaces a custom pixel format.
        /// </summary>
        /// <param name="value">The 32 bit pixel format code the camera reports.</param>
        /// <param name="format">The description.</param>
        public static void Register(uint value, CustomPixelFormat format)
        {
            formats[value] = format;
        }

        /// <summary>
        /// Removes a custom pixel format.
        /// </summary>
        /// <returns>True when it was registered.</returns>
        public static bool Unregister(uint value) => formats.TryRemove(value, out _);

        /// <summary>
        /// Looks up a custom pixel format.
        /// </summary>
        public static bool TryGet(uint value, [NotNullWhen(true)] out CustomPixelFormat? format)
        {
            return formats.TryGetValue(value, out format);
        }

        /// <summary>
        /// All registered formats.
        /// </summary>
        public static IReadOnlyDictionary<uint, CustomPixelFormat> All => formats;
    }
}
