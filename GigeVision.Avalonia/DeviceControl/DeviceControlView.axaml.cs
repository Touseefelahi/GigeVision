using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace GigeVision.Avalonia.DeviceControl
{
    /// <summary>
    /// Device control panel: set its DataContext to a <see cref="DeviceControlViewModel"/>
    /// </summary>
    public partial class DeviceControlView : UserControl
    {
        public DeviceControlView()
        {
            InitializeComponent();
        }

        private void InitializeComponent()
        {
            AvaloniaXamlLoader.Load(this);
        }
    }
}
