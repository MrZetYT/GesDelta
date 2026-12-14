using System.Diagnostics;
using System.Collections.Specialized;
using System.ComponentModel;
using Avalonia.Controls;
using GesDelta.App.ViewModels;

namespace GesDelta.App;

public partial class MainWindow : Window
{
    private MainWindowViewModel? _subscribedViewModel;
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
        {
            _subscribedViewModel = vm;
            vm.Messages.CollectionChanged += OnChatMessagesChanged;
            vm.PropertyChanged += OnViewModelPropertyChanged;
            await vm.StartAsync();
        }
    }

    private void OnChatMessagesChanged(object? sender, NotifyCollectionChangedEventArgs e) => QueueChatScroll();

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainWindowViewModel.IsChatPage)) QueueChatScroll();
    }

    // View-only behavior. Post after bindings/layout have processed the new item.
    private void QueueChatScroll() => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
    {
        if (!_shutdownStarted && _subscribedViewModel?.IsChatPage == true)
            this.FindControl<ScrollViewer>("ChatScroll")?.ScrollToEnd();
    }, Avalonia.Threading.DispatcherPriority.Background);

    private async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_allowClose || DataContext is not MainWindowViewModel vm) return;
        e.Cancel = true;
        if (_shutdownStarted) return;
        _shutdownStarted = true;
        if (_subscribedViewModel is { } subscribed)
        {
            subscribed.Messages.CollectionChanged -= OnChatMessagesChanged;
            subscribed.PropertyChanged -= OnViewModelPropertyChanged;
            _subscribedViewModel = null;
        }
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
