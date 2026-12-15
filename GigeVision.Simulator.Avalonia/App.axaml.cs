using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using GigeVision.Simulator.Avalonia.ViewModels;
using GigeVision.Simulator.Avalonia.Views;

namespace GigeVision.Simulator.Avalonia
{
    public partial class App : Application
    {
        public override void Initialize()
        {
            AvaloniaXamlLoader.Load(this);
        }

        public override void OnFrameworkInitializationCompleted()
        {
            if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            {
                var viewModel = new SimulatorViewModel();
                desktop.MainWindow = new MainWindow { DataContext = viewModel };
                desktop.ShutdownRequested += (_, _) => viewModel.Dispose();
            }
            base.OnFrameworkInitializationCompleted();
        }
    }
}
