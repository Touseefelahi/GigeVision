using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using GigeVisionLibrary.Avalonia.ViewModels;
using GigeVisionLibrary.Avalonia.Views;

namespace GigeVisionLibrary.Avalonia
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
                var viewModel = new MainWindowViewModel();
                desktop.MainWindow = new MainWindow { DataContext = viewModel };
                desktop.ShutdownRequested += async (_, _) => await viewModel.ShutdownAsync();
            }
            base.OnFrameworkInitializationCompleted();
        }
    }
}
