using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using GesDelta.App.Hosting;
using GesDelta.App.ViewModels;

namespace GesDelta.App;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var session = new MonitoringSession(desktop.Args ?? []);
            desktop.MainWindow = new MainWindow
            {
                DataContext = new MainWindowViewModel(session, action => Dispatcher.UIThread.Post(action))
            };
        }
        base.OnFrameworkInitializationCompleted();
    }
}
