using GesDelta.App.Hosting;
using GesDelta.App.ViewModels;
using GesDelta.Core.Enums;
using GesDelta.Core.Models;

namespace GesDelta.Tests;

[TestFixture]
public sealed class DesktopMonitoringViewModelTests
{
    [Test]
    public async Task Start_LoadsRealStatusModel_AndEnablesManualRun()
    {
        var session = new FakeSession();
        var vm = Create(session);
        try
        {
            Assert.That(vm.RunNowCommand.CanExecute(null), Is.False);
            await vm.StartAsync();
            Assert.Multiple(() =>
            {
                Assert.That(vm.TopicName, Is.EqualTo("Гибридные системы"));
                Assert.That(vm.TopicIdText, Is.EqualTo("Тема #11"));
                Assert.That(vm.LastRunText, Is.EqualTo("Нет изменений"));
                Assert.That(vm.TokensText, Is.EqualTo("0"));
                Assert.That(vm.VersionText, Is.EqualTo("v0001"));
                Assert.That(vm.TriggerText, Is.EqualTo("По расписанию"));
                Assert.That(vm.RunNowCommand.CanExecute(null), Is.True);
            });
        }
        finally { await vm.ShutdownAsync(); }
    }

    [Test]
    public async Task ManualRun_DisablesCommand_RejectsDuplicate_RefreshesStatus()
    {
        var completion = new TaskCompletionSource<RunResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var session = new FakeSession { RunHandler = _ => completion.Task };
        var vm = Create(session);
        try
        {
            await vm.StartAsync();
            var run = vm.RunNowAsync();
            Assert.That(vm.IsBusy, Is.True);
            Assert.That(vm.RunNowCommand.CanExecute(null), Is.False);
            vm.RunNowCommand.Execute(null);
            await vm.RunNowAsync();
            Assert.That(session.RunCalls, Is.EqualTo(1));

            session.Status = session.Status with
            {
                LastRun = Summary(24, RunTrigger.Manual, RunStatus.NoChanges)
            };
            completion.SetResult(new RunResult(24, RunStatus.NoChanges, new RunStats(), 0));
            await run;
            Assert.Multiple(() =>
            {
                Assert.That(vm.RunNowCommand.CanExecute(null), Is.True);
                Assert.That(vm.LastRunNumber, Is.EqualTo("Run #24"));
                Assert.That(vm.TriggerText, Is.EqualTo("Ручной"));
                Assert.That(vm.Notice, Does.Contain("Нет изменений"));
            });
        }
        finally
        {
            completion.TrySetCanceled();
            await vm.ShutdownAsync();
        }
    }

    [Test]
    public async Task SchedulerProgress_DispatchesEvents_AndBlocksManualRun()
    {
        var pending = new Queue<Action>();
        var session = new FakeSession();
        var vm = new MainWindowViewModel(session, pending.Enqueue, TimeSpan.FromHours(1));
        try
        {
            await vm.StartAsync();
            session.Emit(new RunProgress(24, 11, RunStage.Started, "Scheduled"));
            Assert.That(vm.Activity, Is.Empty, "Progress must go through the UI dispatcher.");
            pending.Dequeue()();
            Assert.That(vm.IsBusy, Is.True);
            Assert.That(vm.RunNowCommand.CanExecute(null), Is.False);
            session.Emit(new RunProgress(25, 12, RunStage.Started, "Other topic"));
            pending.Dequeue()();
            Assert.That(vm.Activity, Has.Count.EqualTo(1));
            session.Emit(new RunProgress(24, 11, RunStage.Finished, "NoChanges"));
            pending.Dequeue()();
            Assert.Multiple(() =>
            {
                Assert.That(vm.Activity, Has.Count.EqualTo(2));
                Assert.That(vm.Activity[0].Stage, Is.EqualTo("Завершение"));
                Assert.That(vm.RunNowCommand.CanExecute(null), Is.True);
            });
        }
        finally { await vm.ShutdownAsync(); }
    }

    [Test]
    public async Task DatabaseAlreadyRunning_DisablesManualRun()
    {
        var session = new FakeSession();
        session.Status = session.Status with { ActiveRunId = 24 };
        var vm = Create(session);
        try
        {
            await vm.StartAsync();
            Assert.That(vm.IsBusy, Is.True);
            await vm.RunNowAsync();
            Assert.That(session.RunCalls, Is.Zero);
        }
        finally { await vm.ShutdownAsync(); }
    }

    [Test]
    public async Task DisabledTopic_DisablesManualRun()
    {
        var session = new FakeSession();
        session.Status = session.Status with { Enabled = false };
        var vm = Create(session);
        try
        {
            await vm.StartAsync();
            Assert.That(vm.StatusText, Is.EqualTo("Тема отключена"));
            Assert.That(vm.RunNowCommand.CanExecute(null), Is.False);
        }
        finally { await vm.ShutdownAsync(); }
    }

    [Test]
    public async Task StatusReadFailure_DisablesRun_AndShowsActionableNotice()
    {
        var session = new FakeSession
        {
            ReadHandler = _ => Task.FromException<MonitoringStatus>(new InvalidOperationException("secret"))
        };
        var vm = Create(session);
        try
        {
            await vm.StartAsync();
            Assert.Multiple(() =>
            {
                Assert.That(vm.RunNowCommand.CanExecute(null), Is.False);
                Assert.That(vm.StatusText, Is.EqualTo("Нет связи с БД"));
                Assert.That(vm.Notice, Does.Contain("Статус не обновлён"));
                Assert.That(vm.Notice, Does.Not.Contain("secret"));
            });
        }
        finally { await vm.ShutdownAsync(); }
    }

    [Test]
    public async Task StartupFailure_DoesNotEnableRun_StopsHost()
    {
        var session = new FakeSession
        {
            StartHandler = _ => Task.FromException(new InvalidOperationException("bad configuration"))
        };
        var vm = Create(session);
        try
        {
            await vm.StartAsync();
            Assert.Multiple(() =>
            {
                Assert.That(vm.RunNowCommand.CanExecute(null), Is.False);
                Assert.That(vm.Notice, Does.Contain("Monitoring:TopicId"));
                Assert.That(session.StopCalls, Is.EqualTo(1));
            });
        }
        finally { await vm.ShutdownAsync(); }
    }

    [Test]
    public async Task Shutdown_CancelsManualRun_BeforeStoppingHost_AndIsIdempotent()
    {
        var cancelled = false;
        var session = new FakeSession
        {
            RunHandler = async ct =>
            {
                try
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                    throw new InvalidOperationException("Unexpected completion");
                }
                finally { cancelled = ct.IsCancellationRequested; }
            },
            StopHandler = () => Assert.That(cancelled, Is.True)
        };
        var vm = Create(session);
        await vm.StartAsync();
        var run = vm.RunNowAsync();
        var shutdown = vm.ShutdownAsync();
        await shutdown;
        await run;
        await vm.ShutdownAsync();
        Assert.Multiple(() =>
        {
            Assert.That(cancelled, Is.True);
            Assert.That(session.StopCalls, Is.EqualTo(1));
            Assert.That(vm.RunNowCommand.CanExecute(null), Is.False);
        });
        session.Emit(new RunProgress(30, 11, RunStage.Started, "After shutdown"));
        Assert.That(vm.Activity, Is.Empty);
    }

    [Test]
    public async Task Activity_IsBounded_AndOlderRunCannotOverrideNewerRunState()
    {
        var session = new FakeSession();
        var vm = Create(session);
        try
        {
            await vm.StartAsync();
            for (var i = 0; i < 110; i++)
                session.Emit(new RunProgress(25, 11, RunStage.Collecting, i.ToString()));
            session.Emit(new RunProgress(24, 11, RunStage.Finished, "Older Run"));
            Assert.Multiple(() =>
            {
                Assert.That(vm.Activity, Has.Count.EqualTo(100));
                Assert.That(vm.IsBusy, Is.True);
                Assert.That(vm.ActivityText, Does.Contain("Run #25"));
                Assert.That(vm.RunNowCommand.CanExecute(null), Is.False);
            });
        }
        finally { await vm.ShutdownAsync(); }
    }

    private static MainWindowViewModel Create(FakeSession session) =>
        new(session, action => action(), TimeSpan.FromHours(1));

    private static RunSummary Summary(long id, RunTrigger trigger, RunStatus status) =>
        new(id, trigger, status, DateTime.UtcNow.AddMinutes(-1), DateTime.UtcNow, 0, "{}", null);

    private sealed class FakeSession : IMonitoringSession
    {
        public long TopicId => 11;
        public MonitoringStatus Status { get; set; } = new(11, "Гибридные системы", true,
            TimeSpan.FromMinutes(10), null, Summary(23, RunTrigger.Scheduled, RunStatus.NoChanges), 1, 0);
        public event Action<RunProgress>? Progress;
        public Func<CancellationToken, Task>? StartHandler { get; init; }
        public Func<CancellationToken, Task<MonitoringStatus>>? ReadHandler { get; init; }
        public Func<CancellationToken, Task<RunResult>>? RunHandler { get; init; }
        public Action? StopHandler { get; init; }
        public int RunCalls { get; private set; }
        public int StopCalls { get; private set; }
        public Task StartAsync(CancellationToken ct) => StartHandler?.Invoke(ct) ?? Task.CompletedTask;
        public Task<MonitoringStatus> GetStatusAsync(CancellationToken ct) =>
            ReadHandler?.Invoke(ct) ?? Task.FromResult(Status);
        public Task<RunResult> RunNowAsync(CancellationToken ct)
        {
            RunCalls++;
            return RunHandler?.Invoke(ct) ?? Task.FromResult(new RunResult(24, RunStatus.NoChanges, new RunStats(), 0));
        }
        public Task StopAsync()
        {
            StopCalls++;
            StopHandler?.Invoke();
            return Task.CompletedTask;
        }
        public void Emit(RunProgress progress) => Progress?.Invoke(progress);
    }
}
