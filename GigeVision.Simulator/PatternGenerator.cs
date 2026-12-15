using System.Buffers.Binary;

namespace GigeVision.Simulator;

/// <summary>
/// Draws test images
/// </summary>
public static class PatternGenerator
{
    private static readonly (byte, byte, byte)[] Bars = { (255, 255, 255), (255, 255, 0), (0, 255, 255), (0, 255, 0), (255, 0, 255), (255, 0, 0), (0, 0, 255), (0, 0, 0) };

    /// <summary>Bits per pixel of a PFNC format</summary>
    public static int BitsPerPixel(SimPixelFormat format) => (int)(((uint)format >> 16) & 0xFF);

    /// <summary>Bytes of one frame</summary>
    public static int FrameSize(SimPixelFormat format, int width, int height) => (int)(((long)width * height * BitsPerPixel(format) + 7) / 8);

    /// <summary>
    /// Value of the Diagonal pattern, the tests compute it to check every received byte
    /// </summary>
    public static byte DiagonalValue(int x, int y, long frame) => (byte)(x + y + frame);

    /// <summary>
    /// Fills <paramref name="buffer"/> with one frame
    /// </summary>
    public static void Draw(Span<byte> buffer, SimPixelFormat format, int width, int height, TestPattern pattern, long frame, int offsetX = 0, int offsetY = 0, bool reverseX = false)
    {
        switch (pattern)
        {
            case TestPattern.Diagonal:
                DrawDiagonal(buffer, format, width, height, frame);
                break;

            case TestPattern.Noise:
                Random.Shared.NextBytes(buffer);
                break;

            default:
                {
                    Func<int, int, (byte r, byte g, byte b)> sample = (x, y) => Sample(pattern, x + offsetX, y + offsetY, frame, reverseX ? width : 0);
                    long rowBits = (long)width * BitsPerPixel(format);
                    if ((pattern == TestPattern.Checkerboard || pattern == TestPattern.ColorBars) && rowBits % 8 == 0)
                    {
                        // Rows repeat: draw each kind of row once and copy it (fast enough for hundreds of fps)
                        int rowBytes = (int)(rowBits / 8);
                        bool bayer = format == SimPixelFormat.BayerRG8 || format == SimPixelFormat.BayerGR8;
                        var drawn = new Dictionary<int, int>();
                        for (int y = 0; y < height; y++)
                        {
                            int key = (pattern == TestPattern.Checkerboard ? (((y + offsetY) / 32) % 2) * 2 : 0) + (bayer ? (y & 1) : 0);
                            if (drawn.TryGetValue(key, out int source))
                            {
                                buffer.Slice(source * rowBytes, rowBytes).CopyTo(buffer.Slice(y * rowBytes, rowBytes));
                            }
                            else
                            {
                                DrawPerPixel(buffer, format, width, height, sample, y, y + 1);
                                drawn[key] = y;
                            }
                        }
                    }
                    else
                    {
                        DrawPerPixel(buffer, format, width, height, sample);
                    }
                    break;
                }
        }
    }

    private static void DrawDiagonal(Span<byte> buffer, SimPixelFormat format, int width, int height, long frame)
    {
        // Byte level pattern: byte i of row y = i + y + frame, whatever the pixel format, so it is easy to verify
        int rowBytes = (int)(((long)width * BitsPerPixel(format) + 7) / 8);
        for (int y = 0; y < height; y++)
        {
            var row = buffer.Slice(y * rowBytes, Math.Min(rowBytes, buffer.Length - (y * rowBytes)));
            byte start = (byte)(y + frame);
            for (int i = 0; i < row.Length; i++)
            {
                row[i] = (byte)(start + i);
            }
        }
    }

    private static (byte r, byte g, byte b) Sample(TestPattern pattern, int x, int y, long frame, int mirror)
    {
        if (mirror > 0) x = mirror - 1 - x;
        switch (pattern)
        {
            case TestPattern.ColorBars:
                {
                    int index = ((x + (int)(frame * 4)) / 80) % Bars.Length;
                    return Bars[index];
                }
            case TestPattern.Checkerboard:
                {
                    bool white = (((x + frame) / 32) + (y / 32)) % 2 == 0;
                    byte v = white ? (byte)230 : (byte)25;
                    return (v, v, v);
                }
            case TestPattern.MovingBox:
                {
                    int bx = (int)(frame * 7 % 600), by = (int)(frame * 5 % 400);
                    bool inside = x >= bx && x < bx + 120 && y >= by && y < by + 90;
                    byte background = (byte)((x ^ y) & 0x3F);
                    return inside ? ((byte)255, (byte)140, (byte)0) : (background, background, (byte)(background + 40));
                }
            default:
                return (0, 0, 0);
        }
    }

    private static void DrawPerPixel(Span<byte> buffer, SimPixelFormat format, int width, int height, Func<int, int, (byte r, byte g, byte b)> sample, int yFrom = 0, int yTo = -1)
    {
        int bpp = BitsPerPixel(format);
        if (yTo < 0) yTo = height;
        for (int y = yFrom; y < yTo; y++)
        {
            for (int x = 0; x < width; x++)
            {
                var (r, g, b) = sample(x, y);
                byte gray = (byte)((r * 77 + g * 150 + b * 29) >> 8);
                long pixel = (long)y * width + x;
                switch (format)
                {
                    case SimPixelFormat.Mono8:
                        buffer[(int)pixel] = gray;
                        break;

                    case SimPixelFormat.Mono16:
                        BinaryPrimitives.WriteUInt16LittleEndian(buffer.Slice((int)pixel * 2), (ushort)(gray << 8));
                        break;

                    case SimPixelFormat.BayerRG8:
                    case SimPixelFormat.BayerGR8:
                        {
                            bool evenRow = (y & 1) == 0, evenCol = (x & 1) == 0;
                            byte value;
                            if (format == SimPixelFormat.BayerRG8)
                            {
                                value = evenRow ? (evenCol ? r : g) : (evenCol ? g : b);
                            }
                            else
                            {
                                value = evenRow ? (evenCol ? g : r) : (evenCol ? b : g);
                            }
                            buffer[(int)pixel] = value;
                            break;
                        }

                    case SimPixelFormat.RGB8:
                        buffer[(int)pixel * 3] = r;
                        buffer[((int)pixel * 3) + 1] = g;
                        buffer[((int)pixel * 3) + 2] = b;
                        break;

                    case SimPixelFormat.BGR8:
                        buffer[(int)pixel * 3] = b;
                        buffer[((int)pixel * 3) + 1] = g;
                        buffer[((int)pixel * 3) + 2] = r;
                        break;

                    case SimPixelFormat.Mono12p:
                        {
                            // Two 12 bit pixels in three bytes, LSB first
                            ushort value = (ushort)(gray << 4);
                            long bit = pixel * bpp;
                            int byteIndex = (int)(bit / 8);
                            if ((bit & 7) == 0)
                            {
                                buffer[byteIndex] = (byte)value;
                                buffer[byteIndex + 1] = (byte)((buffer[byteIndex + 1] & 0xF0) | (value >> 8));
                            }
                            else
                            {
                                buffer[byteIndex] = (byte)((buffer[byteIndex] & 0x0F) | ((value & 0x0F) << 4));
                                buffer[byteIndex + 1] = (byte)(value >> 4);
                            }
                            break;
                        }
                }
            }
        }
    }
}
