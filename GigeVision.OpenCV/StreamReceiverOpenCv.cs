using Emgu.CV;
using GigeVision.Core.Models;
using GigeVision.Core.Services;

namespace GigeVision.OpenCV
{
    /// <summary>
    /// Frame delivered as an OpenCV Mat. The Mat belongs to the receiver ring: clone it to keep it after the handler returns.
    /// </summary>
    public sealed class MatFrameEventArgs : EventArgs
    {
        internal MatFrameEventArgs(Mat mat, GvspFrame frame, int bufferIndex)
        {
            Mat = mat;
            Frame = frame;
            BufferIndex = bufferIndex;
        }

        /// <summary>Frame content</summary>
        public Mat Mat { get; }

        /// <summary>Frame information (block id, timestamp, pixel format, missing packets...)</summary>
        public GvspFrame Frame { get; }

        /// <summary>Index of <see cref="Mat"/> in <see cref="StreamReceiverOpenCv.Images"/></summary>
        public int BufferIndex { get; }
    }

    /// <summary>
    /// Stream receiver that fills a ring of OpenCV Mats. Packets are assembled by the core receiver (resend, extended ids,
    /// several receive threads); the conversion to Mat runs on the delivery thread so receiving never waits for it.
    /// </summary>
    public class StreamReceiverOpenCv : StreamReceiverBase
    {
        private readonly SemaphoreSlim frameSignal = new(0);
        private long frameCount;

        /// <param name="totalBuffers">Mats in the ring (at least 2: one written while the consumer reads the other)</param>
        public StreamReceiverOpenCv(int totalBuffers = 3)
        {
            if (totalBuffers < 2)
            {
                throw new ArgumentException("Use at least 2 buffers", nameof(totalBuffers));
            }
            TotalBuffers = totalBuffers;
            Images = Enumerable.Range(0, totalBuffers).Select(_ => new Mat()).ToArray();
            MissingPacketTolerance = 0;
        }

        /// <summary>Mats in the ring</summary>
        public int TotalBuffers { get; }

        /// <summary>Ring of Mats; frame n is written to Images[n % TotalBuffers]</summary>
        public Mat[] Images { get; }

        /// <summary>True to convert Bayer frames to BGR (OpenCV demosaic) instead of keeping the raw mosaic</summary>
        public bool Demosaic { get; set; }

        /// <summary>Index of the last written Mat (-1 before the first frame)</summary>
        public int LatestIndex { get; private set; } = -1;

        /// <summary>Frames written to the ring since the start</summary>
        public long FrameCount => Interlocked.Read(ref frameCount);

        /// <summary>Frames lost: dropped by the assembler or not taken by a slow consumer</summary>
        public long LossCount => Interlocked.Read(ref Assembler.FramesDropped) + FramesDroppedByConsumer;

        /// <summary>Released once per frame written to the ring</summary>
        public SemaphoreSlim FrameSignal => frameSignal;

        /// <summary>Raised on the delivery thread for every frame</summary>
        public event EventHandler<MatFrameEventArgs>? MatReady;

        /// <inheritdoc/>
        protected override void OnFrameReceived(GvspFrame frame)
        {
            base.OnFrameReceived(frame);
            int index = (int)(FrameCount % TotalBuffers);
            var mat = Images[index];
            if (!MatConverter.ToMat(frame.Data, frame.PixelFormat, frame.Width, frame.Height, mat, Demosaic))
            {
                Updates?.Invoke(GigeVision.Core.Enums.UpdateType.ConnectionIssue, $"Pixel format {frame.PixelFormat} is not supported by the OpenCV receiver");
                return;
            }
            LatestIndex = index;
            OnMatWritten(index);
            Interlocked.Increment(ref frameCount);
            frameSignal.Release();
            MatReady?.Invoke(this, new MatFrameEventArgs(mat, frame, index));
        }

        /// <summary>Called after a Mat is written, before the frame is announced</summary>
        protected virtual void OnMatWritten(int index)
        {
        }
    }

    /// <summary>
    /// Version 1 API kept for existing code: public fields image, frameInCounter, imageIndex, lossCount and waitHandleFrame.
    /// New code should use <see cref="StreamReceiverOpenCv"/>.
    /// </summary>
    public class StreamReceiverParallelOpencv : StreamReceiverOpenCv
    {
        /// <summary>Frames written to the ring</summary>
        public uint frameInCounter;

        /// <summary>Ring of Mats (same as <see cref="StreamReceiverOpenCv.Images"/>)</summary>
        public Mat[] image;

        /// <summary>Frames completed or lost (version 1 meaning: trailers seen)</summary>
        public long imageIndex;

        /// <summary>Frames lost</summary>
        public long lossCount;

        /// <summary>Released once per frame (same as <see cref="StreamReceiverOpenCv.FrameSignal"/>)</summary>
        public SemaphoreSlim waitHandleFrame;

        public StreamReceiverParallelOpencv(int totalBuffers = 3) : base(Math.Max(2, totalBuffers))
        {
            image = Images;
            waitHandleFrame = FrameSignal;
        }

        protected override void OnMatWritten(int index)
        {
            frameInCounter++;
            lossCount = LossCount;
            imageIndex = frameInCounter + lossCount;
        }
    }
}
