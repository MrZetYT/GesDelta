using System.Diagnostics;
using Avalonia.Controls;
using GesDelta.App.ViewModels;

namespace GesDelta.App;

public partial class MainWindow : Window
{
    private bool _allowClose;
    private bool _shutdownStarted;

    public MainWindow()
    {
        InitializeComponent();
        Opened += OnOpened;
        Closing += OnClosing;
    }

    private async void OnOpened(object? sender, EventArgs e)
    {
        if (DataContext is MainWindowViewModel vm)
            await vm.StartAsync();
    }

    private async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_allowClose || DataContext is not MainWindowViewModel vm) return;
        e.Cancel = true;
        if (_shutdownStarted) return;
        _shutdownStarted = true;
        try
        {
            await vm.ShutdownAsync();
        }
        catch (Exception ex)
        {
            // Session logs host shutdown failures. Never prevent closing indefinitely on error.
            Trace.TraceError("GesDelta shutdown failed: {0}", ex.GetType().Name);
        }
        finally
        {
            _allowClose = true;
            // Queue the second Close to avoid a nested close when shutdown completed synchronously.
            Avalonia.Threading.Dispatcher.UIThread.Post(Close);
        }
    }
}
