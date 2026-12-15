using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GigeVision.Avalonia.Imaging;
using System.Collections.ObjectModel;
using System.Net;

namespace GigeVision.Simulator.Avalonia.ViewModels
{
    /// <summary>
    /// Software GigE Vision camera with its settings, fault injection, statistics, log and a preview of the frames sent
    /// </summary>
    public sealed partial class SimulatorViewModel : ObservableObject, IDisposable
    {
        private readonly FrameBitmapRenderer preview = new();
        private readonly DispatcherTimer timer;
        private SimulatedCamera? camera;
        private long lastFrames;

        public SimulatorViewModel()
        {
            preview.BitmapReady = bitmap => PreviewImage = bitmap;
            PixelValueProvider = preview.DescribePixel;
            timer = new DispatcherTimer(TimeSpan.FromMilliseconds(500), DispatcherPriority.Background, (_, _) => Refresh());
            timer.Start();
        }

        public IReadOnlyList<string> BindAddresses { get; } = new[] { "127.0.0.1", "0.0.0.0" };

        public IReadOnlyList<SimPixelFormat> PixelFormats { get; } = Enum.GetValues<SimPixelFormat>();

        public IReadOnlyList<TestPattern> Patterns { get; } = Enum.GetValues<TestPattern>();

        public ObservableCollection<string> Log { get; } = new();

        public Func<int, int, string> PixelValueProvider { get; }

        [ObservableProperty] private string bindAddress = "127.0.0.1";
        [ObservableProperty] private int port = 3956;
        [ObservableProperty] private string model = "SimCam-1";
        [ObservableProperty] private string serialNumber = "SIM0001";
        [ObservableProperty] private int width = 640;
        [ObservableProperty] private int height = 480;
        [ObservableProperty] private SimPixelFormat pixelFormat = SimPixelFormat.Mono8;
        [ObservableProperty] private TestPattern pattern = TestPattern.MovingBox;
        [ObservableProperty] private double frameRate = 30;
        [ObservableProperty] private bool extendedIds;
        [ObservableProperty] private bool supportPacketResend = true;
        [ObservableProperty] private double streamPacketLossPercent;
        [ObservableProperty] private bool dropLeaderAndTrailer;
        [ObservableProperty] private double commandLossPercent;
        [ObservableProperty] private double staleAckPercent;
        [ObservableProperty] private bool showPreview = true;

        [ObservableProperty] private bool isRunning;
        [ObservableProperty] private string state = "Stopped";
        [ObservableProperty] private string statistics = string.Empty;
        [ObservableProperty] private WriteableBitmap? previewImage;

        partial void OnStreamPacketLossPercentChanged(double value) => ApplyLive();
        partial void OnDropLeaderAndTrailerChanged(bool value) => ApplyLive();
        partial void OnCommandLossPercentChanged(double value) => ApplyLive();
        partial void OnStaleAckPercentChanged(double value) => ApplyLive();
        partial void OnSupportPacketResendChanged(bool value) => ApplyLive();

        partial void OnFrameRateChanged(double value)
        {
            if (camera != null && value >= 1 && value <= 500) camera.FrameRate = value;
        }

        partial void OnPatternChanged(TestPattern value) => camera?.SetRegister(Features.TestPattern, (uint)value);

        [RelayCommand]
        private void ToggleRunning()
        {
            if (camera != null)
            {
                Stop();
                return;
            }
            try
            {
                var options = new SimulatorOptions
                {
                    BindAddress = IPAddress.Parse(BindAddress),
                    GvcpPort = Port,
                    Model = Model,
                    SerialNumber = SerialNumber,
                    Width = Width,
                    Height = Height,
                    SensorWidth = Math.Max(Width, 1280),
                    SensorHeight = Math.Max(Height, 960),
                    PixelFormat = PixelFormat,
                    Pattern = Pattern,
                    FrameRate = FrameRate,
                    ExtendedIds = ExtendedIds,
                };
                camera = new SimulatedCamera(options);
                ApplyLive();
                camera.Log += message => Dispatcher.UIThread.Post(() => AddLog(message));
                camera.StateChanged += (_, _) => Dispatcher.UIThread.Post(Refresh);
                camera.FrameSent += OnFrameSent;
                camera.Start();
                IsRunning = true;
            }
            catch (Exception ex)
            {
                AddLog($"Could not start: {ex.Message}");
                camera?.Dispose();
                camera = null;
            }
            Refresh();
        }

        [RelayCommand]
        private void ReleaseControl() => camera?.ReleaseControl();

        [RelayCommand]
        private void ClearLog() => Log.Clear();

        public void Dispose()
        {
            timer.Stop();
            Stop();
            preview.Dispose();
        }

        private void Stop()
        {
            if (camera == null) return;
            camera.FrameSent -= OnFrameSent;
            camera.Dispose();
            camera = null;
            IsRunning = false;
            Refresh();
        }

        private void ApplyLive()
        {
            if (camera == null) return;
            var o = camera.Options;
            o.StreamPacketLoss = Math.Clamp(StreamPacketLossPercent / 100, 0, 1);
            o.DropLeaderAndTrailer = DropLeaderAndTrailer;
            o.GvcpCommandLoss = Math.Clamp(CommandLossPercent / 100, 0, 1);
            o.GvcpStaleAckRate = Math.Clamp(StaleAckPercent / 100, 0, 1);
            o.SupportPacketResend = SupportPacketResend;
        }

        private void OnFrameSent(ulong blockId, byte[] image)
        {
            // Stream thread of the simulator: the buffer is reused for the next frame, the renderer converts it right away
            if (!ShowPreview || camera == null) return;
            int w = (int)camera.ReadRegister(Features.Width), h = (int)camera.ReadRegister(Features.Height);
            var format = (GigeVision.Core.Enums.PixelFormat)camera.ReadRegister(Features.PixelFormat);
            preview.Render(image, format, w, h);
        }

        private void AddLog(string message)
        {
            Log.Insert(0, message);
            while (Log.Count > 500) Log.RemoveAt(Log.Count - 1);
        }

        private void Refresh()
        {
            var current = camera;
            if (current == null)
            {
                State = "Stopped";
                Statistics = string.Empty;
                return;
            }
            var s = current.Statistics;
            uint destination = current.ReadRegister(Bootstrap.Scda0);
            uint destinationPort = current.ReadRegister(Bootstrap.Scp0) & 0xFFFF;
            string target = destination == 0 ? "none" : $"{new IPAddress(BitConverter.GetBytes(System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(destination)))}:{destinationPort}";
            State = $"Listening on {current.GvcpEndPoint}   reported IP {current.IpAddress}   controller {current.Controller?.ToString() ?? "none"}   " +
                    $"{(current.IsAcquiring ? "acquiring" : "idle")}   stream to {target}   packet size {current.ReadRegister(Bootstrap.Scps0) & 0xFFFF}";
            long frames = Interlocked.Read(ref s.FramesSent);
            double fps = (frames - lastFrames) / timer.Interval.TotalSeconds;
            lastFrames = frames;
            Statistics = $"{fps:0.0} fps   frames {frames}   packets {Interlocked.Read(ref s.PacketsSent)}   dropped {Interlocked.Read(ref s.PacketsDropped)}   " +
                         $"resend requests {Interlocked.Read(ref s.ResendRequests)}   resent {Interlocked.Read(ref s.PacketsResent)}   " +
                         $"commands {Interlocked.Read(ref s.CommandsReceived)}   ignored {Interlocked.Read(ref s.CommandsIgnored)}   pending acks {Interlocked.Read(ref s.PendingAcksSent)}";
        }
    }
}
