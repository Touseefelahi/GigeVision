using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GigeVision.Avalonia.DeviceControl;
using GigeVision.Avalonia.Imaging;
using GigeVision.Core.Models;
using GigeVision.Core.Services;
using System.Collections.ObjectModel;
using System.Diagnostics;

namespace GigeVisionLibrary.Avalonia.ViewModels
{
    /// <summary>
    /// Camera viewer: discovery, live stream with zoom/pan/pixel readout, recording and the device control panel
    /// </summary>
    public sealed partial class MainWindowViewModel : ObservableObject
    {
        private readonly FrameBitmapRenderer renderer = new();
        private readonly DispatcherTimer statsTimer;
        private Gvcp gvcp;
        private Camera camera;
        private StreamReceiverBufferswap? receiver;
        private long framesAtLastTick;
        private readonly Stopwatch statsWatch = Stopwatch.StartNew();
        private string? recordFolder;
        private long recordCounter;

        public MainWindowViewModel()
        {
            gvcp = new Gvcp();
            camera = new Camera(gvcp);
            DeviceControl = new DeviceControlViewModel(gvcp);
            renderer.BitmapReady = bitmap => Image = bitmap;
            PixelValueProvider = renderer.DescribePixel;
            statsTimer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => UpdateStatistics());
            statsTimer.Start();
            _ = DiscoverAsync();
        }

        public ObservableCollection<CameraInformation> Cameras { get; } = new();

        [ObservableProperty]
        private DeviceControlViewModel deviceControl;

        [ObservableProperty]
        private CameraInformation? selectedCamera;

        [ObservableProperty]
        private string cameraIp = string.Empty;

        [ObservableProperty]
        private int gvcpPort = 3956;

        [ObservableProperty]
        private uint packetSize;

        [ObservableProperty]
        private bool isPacketResendEnabled = true;

        [ObservableProperty]
        private int receiveThreads = StreamReceiverBase.DefaultReceiveThreadCount();

        [ObservableProperty]
        private bool isStreaming;

        [ObservableProperty]
        private bool isRecording;

        [ObservableProperty]
        private WriteableBitmap? image;

        [ObservableProperty]
        private string status = "Looking for cameras...";

        [ObservableProperty]
        private string statistics = string.Empty;

        [ObservableProperty]
        private bool isDeviceControlVisible = true;

        public Func<int, int, string> PixelValueProvider { get; }

        partial void OnSelectedCameraChanged(CameraInformation? value)
        {
            if (value == null) return;
            CameraIp = value.IP;
            GvcpPort = value.Port > 0 ? value.Port : 3956;
        }

        [RelayCommand]
        private async Task DiscoverAsync()
        {
            Status = "Looking for cameras...";
            try
            {
                var found = await gvcp.GetAllGigeDevicesInNetworkAsnyc().ConfigureAwait(true);
                Cameras.Clear();
                foreach (var info in found ?? new List<CameraInformation>())
                {
                    Cameras.Add(info);
                }
                if (string.IsNullOrEmpty(camera.IP))
                {
                    Status = Cameras.Count == 0 ? "No camera found. Type the IP (and port for the simulator) and press Connect." : $"{Cameras.Count} camera(s) found";
                }
                if (SelectedCamera == null && Cameras.Count > 0)
                {
                    SelectedCamera = Cameras[0];
                }
            }
            catch (Exception ex)
            {
                Status = $"Discovery failed: {ex.Message}";
            }
        }

        [RelayCommand]
        private async Task ConnectAsync()
        {
            if (IsStreaming)
            {
                await StopAsync().ConfigureAwait(true);
            }
            if (string.IsNullOrWhiteSpace(CameraIp))
            {
                Status = "Type the camera IP";
                return;
            }
            var unicast = await gvcp.DiscoverAsync(CameraIp.Trim(), GvcpPort).ConfigureAwait(true);
            if (unicast == null)
            {
                Status = $"No answer from {CameraIp}:{GvcpPort}";
                return;
            }
            gvcp.PortGvcp = GvcpPort;
            camera.IP = unicast.IP;
            Status = $"Connected to {unicast.ManufacturerName} {unicast.Model} ({unicast.SerialNumber}) at {unicast.IP}";
            await DeviceControl.LoadAsync().ConfigureAwait(true);
        }

        [RelayCommand]
        private async Task ToggleStreamAsync()
        {
            if (IsStreaming)
            {
                await StopAsync().ConfigureAwait(true);
                return;
            }
            if (string.IsNullOrEmpty(camera.IP) || camera.IP != CameraIp.Trim())
            {
                await ConnectAsync().ConfigureAwait(true);
                if (string.IsNullOrEmpty(camera.IP)) return;
            }
            receiver = new StreamReceiverBufferswap { ReceiveThreadCount = Math.Clamp(ReceiveThreads, 1, 8) };
            receiver.FrameReceived += OnFrameReceived;
            camera.StreamReceiver = receiver;
            camera.IsPacketResendEnabled = IsPacketResendEnabled;
            camera.Payload = PacketSize;
            camera.Updates = (_, message) => Dispatcher.UIThread.Post(() => Status = message);
            Status = "Starting the stream...";
            if (await camera.StartStreamAsync().ConfigureAwait(true))
            {
                IsStreaming = true;
                PacketSize = camera.Payload;
                Status = $"Streaming {camera.Width} x {camera.Height} {camera.PixelFormat}, packets of {camera.Payload} bytes{(camera.IsPacketResendSupported && IsPacketResendEnabled ? ", resend on" : string.Empty)}";
                framesAtLastTick = 0;
            }
            else if (!Status.StartsWith("Could", StringComparison.Ordinal))
            {
                Status = "The stream could not start";
            }
        }

        [RelayCommand]
        private void ToggleRecording()
        {
            IsRecording = !IsRecording;
            if (IsRecording)
            {
                recordFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "GigeViewer", DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss"));
                Directory.CreateDirectory(recordFolder);
                recordCounter = 0;
                Status = $"Recording raw frames to {recordFolder}";
            }
            else
            {
                Status = $"Recorded {recordCounter} frames to {recordFolder}";
            }
        }

        [RelayCommand]
        private async Task SaveSnapshotAsync()
        {
            var bitmap = Image;
            if (bitmap == null) return;
            string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "GigeViewer");
            Directory.CreateDirectory(folder);
            string path = Path.Combine(folder, $"snapshot {DateTime.Now:yyyy-MM-dd HH-mm-ss-fff}.png");
            await Task.Run(() => bitmap.Save(path)).ConfigureAwait(true);
            Status = $"Saved {path}";
        }

        public async Task ShutdownAsync()
        {
            if (IsStreaming)
            {
                await StopAsync().ConfigureAwait(false);
            }
            else
            {
                await gvcp.LeaveControl().ConfigureAwait(false);
            }
        }

        private async Task StopAsync()
        {
            await camera.StopStream().ConfigureAwait(true);
            if (receiver != null)
            {
                receiver.FrameReceived -= OnFrameReceived;
            }
            IsStreaming = false;
            IsRecording = false;
            Status = "Stopped";
        }

        private void OnFrameReceived(object? sender, GvspFrame frame)
        {
            // Delivery thread of the receiver
            renderer.Render(frame);
            if (IsRecording && recordFolder != null)
            {
                long index = Interlocked.Increment(ref recordCounter);
                string path = Path.Combine(recordFolder, $"{index:D6} {frame.PixelFormat} {frame.Width}x{frame.Height}.raw");
                File.WriteAllBytes(path, frame.ToArray());
            }
        }

        private void UpdateStatistics()
        {
            DeviceControl.RefreshControlState();
            var current = receiver;
            if (current == null || !IsStreaming)
            {
                Statistics = string.Empty;
                return;
            }
            var assembler = current.Assembler;
            long frames = Interlocked.Read(ref assembler.FramesCompleted);
            double seconds = statsWatch.Elapsed.TotalSeconds;
            statsWatch.Restart();
            double fps = (frames - framesAtLastTick) / Math.Max(0.001, seconds);
            framesAtLastTick = frames;
            Statistics = $"{fps:0.0} fps   frames {frames}   lost {Interlocked.Read(ref assembler.FramesDropped)}   " +
                         $"packets resent {Interlocked.Read(ref assembler.PacketsRecovered)}   shown {renderer.FramesDisplayed}   skipped by display {renderer.FramesSkipped}";
        }
    }
}
