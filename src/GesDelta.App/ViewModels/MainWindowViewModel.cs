using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Input;
using GesDelta.App.Hosting;
using GesDelta.Core.Enums;
using GesDelta.Core.Models;

namespace GesDelta.App.ViewModels;

// All state changes belong to the UI context. Only incoming progress needs dispatching.
public sealed class MainWindowViewModel : INotifyPropertyChanged
{
    private readonly IMonitoringSession _session;
    private readonly Action<Action> _dispatch;
    private readonly TimeSpan _pollInterval;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private readonly ActionCommand _runCommand;
    private Task? _startTask;
    private Task? _pollTask;
    private Task? _runTask;
    private Task? _shutdownTask;
    private MonitoringStatus? _status;
    private bool _ready;
    private bool _closing;
    private bool _manualRunning;
    private bool _observedRunning;
    private bool _statusHealthy;
    private long _latestProgressRunId;
    private long _progressRevision;
    private string _activity = "Ожидание подключения";
    private string _startupNotice = "Подключение к хранилищу и запуск планировщика…";
    private string _statusNotice = "";
    private string _operationNotice = "";

    public MainWindowViewModel(IMonitoringSession session, Action<Action> dispatch,
        TimeSpan? pollInterval = null)
    {
        _session = session;
        _dispatch = dispatch;
        _pollInterval = pollInterval ?? TimeSpan.FromSeconds(2);
        if (_pollInterval <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(pollInterval));
        _runCommand = new ActionCommand(() => { _ = RunNowAsync(); }, () => CanRun);
        _session.Progress += OnProgress;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public ObservableCollection<ProgressEntry> Activity { get; } = new();
    public ICommand RunNowCommand => _runCommand;

    public string TopicName => _status?.TopicName ?? "Подключение к предметной области…";
    public string TopicIdText => _status is { } status ? $"Тема #{status.TopicId}" : "Тема не загружена";
    public bool IsBusy => _manualRunning || _observedRunning || _status?.IsRunning == true;
    public bool CanRun => _ready && !_closing && _statusHealthy && _status?.Enabled == true && !IsBusy;
    public string StatusText => _closing ? "Завершение" : !_ready ? "Не подключён" :
        !_statusHealthy ? "Нет связи с БД" : IsBusy ? "Мониторинг идёт" :
        _status?.Enabled == true ? "Ожидание" : "Тема отключена";
    public string SchedulerText => _closing ? "Остановка…" : !_ready ? "Не запущен" :
        _status?.Enabled == false ? "Тема отключена" : "Подключён";
    public string ActivityText => _activity;
    public string Notice => string.Join("  ·  ", new[] { _startupNotice, _statusNotice, _operationNotice }
        .Where(s => !string.IsNullOrWhiteSpace(s)));
    public string LastRunText => _status?.LastRun is { } run ? StatusLabel(run.Status) : "Запусков пока нет";
    public string LastRunNumber => _status?.LastRun is { } run ? $"Run #{run.RunId}" : "—";
    public string LastRunDate => _status?.LastRun is { } run ? LocalDate(run.StartedAt) : "—";
    public string FinishedDate => _status?.LastRun?.FinishedAt is { } time ? LocalDate(time) : "—";
    public string TriggerText => _status?.LastRun?.Trigger switch
    {
        RunTrigger.Manual => "Ручной",
        RunTrigger.Scheduled => "По расписанию",
        RunTrigger.CatchUp => "Догоняющий",
        _ => "—"
    };
    public string TokensText => _status?.LastRun is { Status: RunStatus.Succeeded or RunStatus.NoChanges or RunStatus.Failed } run
        ? run.TokensUsed.ToString("N0") : "—";
    public string VersionText => _status?.DescriptionVersionNo is { } version ? $"v{version:0000}" : "Нет версии";
    public string PendingText => _status?.PendingChanges.ToString("N0") ?? "—";
    public string IntervalText => _status is { } status ? FormatInterval(status.CheckInterval) : "—";
    public string LastRunError => _status?.LastRun?.Error ?? "—";
    public bool HasActivity => Activity.Count > 0;
    public bool HasNoActivity => !HasActivity;

    public Task StartAsync() => _closing ? Task.CompletedTask : _startTask ??= StartCoreAsync();

    private async Task StartCoreAsync()
    {
        try
        {
            await _session.StartAsync(_lifetime.Token);
            if (_closing) return;
            _ready = true;
            _startupNotice = "";
            await RefreshStatusAsync(_lifetime.Token);
            if (!_closing)
                _pollTask = PollAsync(_lifetime.Token);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception)
        {
            _ready = false;
            _startupNotice = "Не удалось запустить GesDelta. Проверьте Monitoring:TopicId, PostgreSQL, конфигурацию и лог.";
            try { await _session.StopAsync(); }
            catch (Exception) { _startupNotice += " Ошибка остановки хоста."; }
        }
        finally { NotifyState(); }
    }

    private async Task PollAsync(CancellationToken ct)
    {
        try
        {
            using var timer = new PeriodicTimer(_pollInterval);
            while (await timer.WaitForNextTickAsync(ct))
                await RefreshStatusAsync(ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    private async Task RefreshStatusAsync(CancellationToken ct)
    {
        // Serialize reads, including the immediate refresh after a manual Run.
        await _refreshGate.WaitAsync(ct);
        try
        {
            var revision = _progressRevision;
            var status = await _session.GetStatusAsync(ct);
            if (_closing) return;
            // A progress event can arrive while the database read is in flight.
            // Do not overwrite that newer UI state with an older snapshot.
            if (revision != _progressRevision)
                return;
            _status = status;
            _statusHealthy = true;
            _observedRunning = status.IsRunning;
            _statusNotice = "";
            if (!IsBusy && Activity.Count == 0)
                _activity = "Ожидание следующей проверки";
            else if (status.IsRunning && Activity.Count == 0)
                _activity = $"Выполняется Run #{status.ActiveRunId}";
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception)
        {
            if (!_closing)
            {
                _statusHealthy = false;
                _statusNotice = "Статус не обновлён. Будет повторная попытка; показаны последние доступные данные.";
            }
        }
        finally
        {
            _refreshGate.Release();
            NotifyState();
        }
    }

    public Task RunNowAsync()
    {
        if (!CanRun) return Task.CompletedTask;
        _manualRunning = true;
        _operationNotice = "";
        _activity = "Подготовка ручного запуска…";
        NotifyState();
        return _runTask = RunCoreAsync();
    }

    private async Task RunCoreAsync()
    {
        try
        {
            var result = await _session.RunNowAsync(_lifetime.Token);
            if (!_closing)
            {
                _operationNotice = $"Run #{result.RunId}: {StatusLabel(result.Status)}.";
                _activity = $"Run #{result.RunId}: {StatusLabel(result.Status)}";
            }
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception)
        {
            if (!_closing)
                _operationNotice = "Не удалось запустить мониторинг. Возможно, запуск уже выполняется. Проверьте статус и лог.";
        }
        finally
        {
            try
            {
                if (!_closing)
                    await RefreshStatusAsync(_lifetime.Token);
            }
            catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
            finally
            {
                _manualRunning = false;
                NotifyState();
            }
        }
    }

    private void OnProgress(RunProgress progress) => _dispatch(() => ApplyProgress(progress));

    private void ApplyProgress(RunProgress progress)
    {
        if (_closing || progress.TopicId != _session.TopicId) return;
        Activity.Insert(0, new ProgressEntry(DateTime.Now.ToString("HH:mm:ss"),
            ProgressEntry.StageName(progress.Stage), $"Run #{progress.RunId} · {progress.Message}"));
        while (Activity.Count > 100) Activity.RemoveAt(Activity.Count - 1);

        if (progress.RunId >= _latestProgressRunId)
        {
            _latestProgressRunId = progress.RunId;
            _progressRevision++;
            _observedRunning = progress.Stage is not (RunStage.Finished or RunStage.Interrupted);
            _activity = $"Run #{progress.RunId} · {ProgressEntry.StageName(progress.Stage)}";
        }
        NotifyState();
    }

    public Task ShutdownAsync() => _shutdownTask ??= ShutdownCoreAsync();

    private async Task ShutdownCoreAsync()
    {
        _closing = true;
        _session.Progress -= OnProgress;
        _startupNotice = "Остановка мониторинга и фоновых служб…";
        NotifyState();
        _lifetime.Cancel();
        try
        {
            // Startup may still be creating the polling task. Wait for it first.
            if (_startTask is not null) await _startTask;
            await Task.WhenAll(_pollTask ?? Task.CompletedTask, _runTask ?? Task.CompletedTask);
        }
        finally
        {
            try { await _session.StopAsync(); }
            finally
            {
                _ready = false;
                _refreshGate.Dispose();
                _lifetime.Dispose();
                NotifyState();
            }
        }
    }

    private void NotifyState()
    {
        foreach (var name in new[] { nameof(TopicName), nameof(TopicIdText), nameof(IsBusy), nameof(CanRun),
                     nameof(StatusText), nameof(SchedulerText), nameof(ActivityText), nameof(Notice),
                     nameof(LastRunText), nameof(LastRunNumber), nameof(LastRunDate), nameof(FinishedDate),
                     nameof(TriggerText), nameof(TokensText), nameof(VersionText), nameof(PendingText),
                     nameof(IntervalText), nameof(LastRunError), nameof(HasActivity), nameof(HasNoActivity) })
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        _runCommand.RaiseCanExecuteChanged();
    }

    private static string LocalDate(DateTime time) => time.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss");
    private static string FormatInterval(TimeSpan interval) => interval.TotalDays >= 1
        ? $"{interval.TotalDays:0.##} д."
        : interval.TotalHours >= 1 ? $"{interval.TotalHours:0.##} ч."
        : interval.TotalMinutes >= 1 ? $"{interval.TotalMinutes:0.##} мин." : $"{interval.TotalSeconds:0.##} с.";
    private static string StatusLabel(RunStatus status) => status switch
    {
        RunStatus.Pending => "В очереди",
        RunStatus.Running => "Выполняется",
        RunStatus.Succeeded => "Завершён",
        RunStatus.NoChanges => "Нет изменений",
        RunStatus.Failed => "Ошибка",
        _ => status.ToString()
    };
}
