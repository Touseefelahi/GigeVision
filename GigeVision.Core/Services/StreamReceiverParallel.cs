using GigeVision.Core.Models;
using System;
using System.Threading;

namespace GigeVision.Core.Services
{
    /// <summary>
    /// Receiver that keeps the last <see cref="TotalBuffers"/> frames in a ring of buffers for a consumer thread.
    /// The consumer waits on <see cref="waitHandleFrame"/>, then reads <see cref="image"/>[index] while
    /// index advances in step with <see cref="frameInCounter"/>.
    /// Uses the multi threaded receive engine of <see cref="StreamReceiverBase"/>.
    /// </summary>
    public class StreamReceiverParallel : StreamReceiverBase
    {
        /// <summary>Frames written to the ring</summary>
        public uint frameInCounter = 0;

        /// <summary>Ring of frame buffers</summary>
        public byte[][] image = null!;

        /// <summary>Total frames closed (delivered or lost) and lost frames</summary>
        public long imageIndex, lossCount = 0;

        /// <summary>Released once per frame written to the ring</summary>
        public SemaphoreSlim waitHandleFrame = new(0);

        private int writeIndex;

        public StreamReceiverParallel(int totalBuffers = 3)
        {
            if (totalBuffers < 1)
            {
                throw new ArgumentException("Total Buffers should be greater than 0, Use at least 2 buffers");
            }
            MissingPacketTolerance = 0;
            TotalBuffers = totalBuffers;
            ReceiveThreadCount = Math.Max(2, DefaultReceiveThreadCount());
            Assembler.FrameDropped = null;
        }

        public int TotalBuffers { get; private set; }

        /// <summary>
        /// Index in <see cref="image"/> of the most recent frame
        /// </summary>
        public int LatestBufferIndex => (writeIndex + TotalBuffers - 1) % TotalBuffers;

        protected override void OnFrameReceived(GvspFrame frame)
        {
            imageIndex = Assembler.FramesCompleted + Assembler.FramesDropped;
            lossCount = Assembler.FramesDropped + FramesDroppedByConsumer;
            if (image == null || image.Length != TotalBuffers || image[0].Length != frame.Length)
            {
                var ring = new byte[TotalBuffers][];
                for (int i = 0; i < TotalBuffers; i++)
                {
                    ring[i] = GC.AllocateUninitializedArray<byte>(frame.Length, pinned: true);
                }
                image = ring;
                writeIndex = 0;
            }
            frame.Data.CopyTo(image[writeIndex]);
            writeIndex = (writeIndex + 1) % TotalBuffers;
            frameInCounter++;
            waitHandleFrame.Release();
            base.OnFrameReceived(frame);
        }
    }
}
