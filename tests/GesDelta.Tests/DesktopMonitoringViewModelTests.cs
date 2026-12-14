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

    [Test]
    public async Task Workspace_Navigation_SelectsExactlyOnePage_AndPreservesChatDraft()
    {
        var vm = Create(new FakeSession());
        try
        {
            await vm.StartAsync();
            Assert.That(vm.IsOverviewPage, Is.True);
            vm.ShowKnowledgeCommand.Execute(null);
            Assert.Multiple(() =>
            {
                Assert.That(vm.IsOverviewPage, Is.False);
                Assert.That(vm.IsKnowledgePage, Is.True);
                Assert.That(vm.IsChatPage, Is.False);
            });
            vm.ShowChatCommand.Execute(null);
            vm.Question = "Черновик вопроса";
            Assert.That(vm.IsChatPage, Is.True);
            vm.ShowOverviewCommand.Execute(null);
            vm.ShowChatCommand.Execute(null);
            Assert.Multiple(() =>
            {
                Assert.That(vm.IsChatPage, Is.True);
                Assert.That(vm.IsKnowledgePage || vm.IsOverviewPage, Is.False);
                Assert.That(vm.Question, Is.EqualTo("Черновик вопроса"));
            });
        }
        finally { await vm.ShutdownAsync(); }
    }

    [Test]
    public async Task Workspace_DisabledTopic_NoDescription_ShowsEmptyState_ButAllowsChat()
    {
        var session = new FakeSession();
        session.Status = session.Status with { Enabled = false, DescriptionVersionNo = null };
        var vm = Create(session);
        try
        {
            await vm.StartAsync();
            Assert.Multiple(() =>
            {
                Assert.That(vm.HasDescription, Is.False);
                Assert.That(vm.DescriptionVersionText, Is.EqualTo("Нет версии"));
                Assert.That(vm.DescriptionStatus, Does.Contain("первого успешного анализа"));
                Assert.That(vm.ActivityText, Does.Contain("отключены"));
                Assert.That(vm.EmptyActivityText, Does.Contain("отключён"));
                Assert.That(vm.ChangesCommand.CanExecute(null), Is.True);
                Assert.That(vm.RunNowCommand.CanExecute(null), Is.False);
            });
        }
        finally { await vm.ShutdownAsync(); }
    }

    [Test]
    public async Task Workspace_Description_IsCachedUntilVersionChanges_ThenRefreshed()
    {
        var session = new FakeSession();
        var vm = Create(session);
        try
        {
            await vm.StartAsync();
            Assert.That(vm.DescriptionVersionText, Is.EqualTo("v0001"));
            Assert.That(vm.DescriptionSections.Single().Text, Is.EqualTo("Версия 1. [c:42]"));
            Assert.That(session.DescriptionCalls, Is.EqualTo(1));
            await vm.RunNowAsync(); // NoChanges: committed version has not changed.
            Assert.That(session.DescriptionCalls, Is.EqualTo(1));
            session.Status = session.Status with { DescriptionVersionNo = 2 };
            await vm.RunNowAsync();
            Assert.Multiple(() =>
            {
                Assert.That(session.DescriptionCalls, Is.EqualTo(2));
                Assert.That(vm.DescriptionVersionText, Is.EqualTo("v0002"));
                Assert.That(vm.DescriptionSections.Single().Text, Is.EqualTo("Версия 2. [c:42]"));
            });
        }
        finally { await vm.ShutdownAsync(); }
    }

    [Test]
    public async Task Workspace_ScheduledCommit_IsReflectedByStatusPolling()
    {
        var session = new FakeSession();
        var vm = new MainWindowViewModel(session, action => action(), TimeSpan.FromMilliseconds(25));
        var updated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainWindowViewModel.DescriptionVersionText) &&
                vm.DescriptionVersionText == "v0002") updated.TrySetResult();
        };
        try
        {
            await vm.StartAsync();
            session.Status = session.Status with { DescriptionVersionNo = 2 };
            await updated.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.That(vm.DescriptionSections.Single().Text, Does.Contain("Версия 2"));
        }
        finally { await vm.ShutdownAsync(); }
    }

    [Test]
    public async Task Workspace_DescriptionReadFailure_KeepsOldVersion_AndExplicitRefreshRecovers()
    {
        var session = new FakeSession();
        var vm = Create(session);
        try
        {
            await vm.StartAsync();
            session.Status = session.Status with { DescriptionVersionNo = 2 };
            session.DescriptionHandler = _ => Task.FromException<DescriptionSnapshot>(
                new IOException("private path"));
            await vm.RunNowAsync();
            Assert.Multiple(() =>
            {
                Assert.That(vm.DescriptionVersionText, Is.EqualTo("v0001"));
                Assert.That(vm.DescriptionStatus, Does.Contain("последняя успешно"));
                Assert.That(vm.DescriptionStatus, Does.Not.Contain("private path"));
                Assert.That(vm.RunNowCommand.CanExecute(null), Is.True);
                Assert.That(vm.ChangesCommand.CanExecute(null), Is.True);
            });
            session.DescriptionHandler = null;
            await vm.RefreshDescriptionAsync();
            Assert.Multiple(() =>
            {
                Assert.That(vm.DescriptionVersionText, Is.EqualTo("v0002"));
                Assert.That(vm.DescriptionStatus, Does.Not.Contain("не удалось"));
            });
        }
        finally { await vm.ShutdownAsync(); }
    }

    [Test]
    public async Task Workspace_Chat_TrimmedQuestionsAreIndependent_AndSourceLinksAreStructured()
    {
        var first = new QaFirstOccurrence(42, "Graph paper", "https://example.com/graph",
            DateTime.UtcNow, null);
        var session = new FakeSession
        {
            AskHandler = (_, _) => Task.FromResult(new QaAnswer(QaAnswerStatus.Answered,
                "Ответ со ссылкой из базы. https://example.com/graph", QaQuestionType.WhenFirst,
                Guid.NewGuid(), 123, FirstOccurrence: first))
        };
        var vm = Create(session);
        try
        {
            await vm.StartAsync();
            vm.Question = "   ";
            Assert.That(vm.SendQuestionCommand.CanExecute(null), Is.False);
            vm.Question = "  Когда впервые встретился граф знаний?  ";
            await vm.SendQuestionAsync();
            vm.Question = "Что нового за неделю?";
            await vm.SendQuestionAsync();
            Assert.Multiple(() =>
            {
                Assert.That(session.AskedQuestions, Is.EqualTo(new[]
                    { "Когда впервые встретился граф знаний?", "Что нового за неделю?" }));
                Assert.That(vm.Question, Is.Empty);
                Assert.That(vm.Messages, Has.Count.EqualTo(4));
                Assert.That(vm.Messages[1].Text, Is.EqualTo("Ответ со ссылкой из базы. https://example.com/graph"));
                Assert.That(vm.Messages[1].Details, Does.Contain("123"));
                Assert.That(vm.Messages[1].Sources.Single().Uri.AbsoluteUri, Is.EqualTo("https://example.com/graph"));
                Assert.That(vm.Messages[0].IsUser, Is.True);
                Assert.That(vm.Messages[1].IsUser, Is.False);
            });
        }
        finally { await vm.ShutdownAsync(); }
    }

    [Test]
    public async Task Workspace_Shortcut_DoesNotCallAsk_OrClearDraft_OnDisabledTopic()
    {
        var session = new FakeSession();
        session.Status = session.Status with { Enabled = false };
        var vm = Create(session);
        try
        {
            await vm.StartAsync();
            vm.Question = "Черновик";
            await vm.RequestChangesAsync();
            Assert.Multiple(() =>
            {
                Assert.That(session.AskedQuestions, Is.Empty);
                Assert.That(session.ChangesCalls, Is.EqualTo(1));
                Assert.That(vm.Messages, Has.Count.EqualTo(2));
                Assert.That(vm.Messages[1].Details, Does.Contain("Без LLM · 0"));
                Assert.That(vm.Messages[1].Text, Is.EqualTo("Изменений нет."));
                Assert.That(vm.Question, Is.EqualTo("Черновик"));
            });
        }
        finally { await vm.ShutdownAsync(); }
    }

    [Test]
    public async Task Workspace_ChatDuringRun_IsAllowed_ButDuplicateQuestionsAreBlocked()
    {
        var completion = new TaskCompletionSource<QaAnswer>(TaskCreationOptions.RunContinuationsAsynchronously);
        var session = new FakeSession { AskHandler = (_, _) => completion.Task };
        session.Status = session.Status with { ActiveRunId = 24 };
        var vm = Create(session);
        try
        {
            await vm.StartAsync();
            Assert.That(vm.IsBusy, Is.True);
            vm.Question = "Первый вопрос";
            var request = vm.SendQuestionAsync();
            vm.Question = "Второй вопрос";
            Assert.Multiple(() =>
            {
                Assert.That(vm.ChatBusy, Is.True);
                Assert.That(vm.SendQuestionCommand.CanExecute(null), Is.False);
                Assert.That(vm.ChangesCommand.CanExecute(null), Is.False);
            });
            await vm.SendQuestionAsync();
            await vm.RequestChangesAsync();
            Assert.That(session.AskedQuestions, Has.Count.EqualTo(1));
            Assert.That(session.ChangesCalls, Is.Zero);
            completion.SetResult(new QaAnswer(QaAnswerStatus.Answered, "Ответ", null, Guid.NewGuid(), 5));
            await request;
            Assert.Multiple(() =>
            {
                Assert.That(vm.ChatBusy, Is.False);
                Assert.That(vm.IsBusy, Is.True);
                Assert.That(vm.SendQuestionCommand.CanExecute(null), Is.True);
                Assert.That(vm.Question, Is.EqualTo("Второй вопрос"));
            });
        }
        finally
        {
            completion.TrySetCanceled();
            await vm.ShutdownAsync();
        }
    }

    [Test]
    public async Task Workspace_QaUnavailableAndException_AreNotConfusedWithEmptyData()
    {
        var session = new FakeSession
        {
            AskHandler = (_, _) => Task.FromResult(new QaAnswer(QaAnswerStatus.ModelUnavailable,
                "Модель сейчас недоступна.", null, Guid.NewGuid(), 0))
        };
        var vm = Create(session);
        try
        {
            await vm.StartAsync();
            vm.Question = "Вопрос";
            await vm.SendQuestionAsync();
            Assert.That(vm.Messages[1].Text, Is.EqualTo("Модель сейчас недоступна."));
            session.AskHandler = (_, _) => Task.FromException<QaAnswer>(new IOException("secret"));
            vm.Question = "Следующий вопрос";
            await vm.SendQuestionAsync();
            Assert.Multiple(() =>
            {
                Assert.That(vm.Messages[3].Text, Does.Contain("Не удалось получить ответ"));
                Assert.That(vm.Messages[3].Text, Does.Not.Contain("secret"));
                Assert.That(vm.ChatBusy, Is.False);
                Assert.That(vm.ChangesCommand.CanExecute(null), Is.True);
            });
        }
        finally { await vm.ShutdownAsync(); }
    }

    [Test]
    public async Task Workspace_Shutdown_CancelsQuestionAndDescriptionRead_BeforeStoppingHost()
    {
        var qaCancelled = false;
        var descriptionCancelled = false;
        var descriptionEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var session = new FakeSession
        {
            AskHandler = async (_, ct) =>
            {
                try { await Task.Delay(Timeout.InfiniteTimeSpan, ct); }
                finally { qaCancelled = ct.IsCancellationRequested; }
                throw new InvalidOperationException("Unexpected completion");
            },
            StopHandler = () =>
            {
                Assert.That(qaCancelled, Is.True);
                Assert.That(descriptionCancelled, Is.True);
            }
        };
        var vm = Create(session);
        try
        {
            await vm.StartAsync();
            vm.Question = "Вопрос";
            var request = vm.SendQuestionAsync();
            session.DescriptionHandler = async ct =>
            {
                descriptionEntered.TrySetResult();
                try { await Task.Delay(Timeout.InfiniteTimeSpan, ct); }
                finally { descriptionCancelled = ct.IsCancellationRequested; }
                throw new InvalidOperationException("Unexpected completion");
            };
            var read = vm.RefreshDescriptionAsync();
            await descriptionEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await vm.ShutdownAsync();
            await Task.WhenAll(request, read);
            Assert.Multiple(() =>
            {
                Assert.That(session.StopCalls, Is.EqualTo(1));
                Assert.That(vm.Messages, Has.Count.EqualTo(1), "No response after cancellation.");
                Assert.That(vm.ChangesCommand.CanExecute(null), Is.False);
                Assert.That(vm.RefreshDescriptionCommand.CanExecute(null), Is.False);
            });
        }
        finally { await vm.ShutdownAsync(); }
    }

    [Test]
    public void Workspace_SourceLinks_ExcludeUnsafeSchemesAndDuplicates()
    {
        var items = new[]
        {
            new QaChangeItem(1, DateTime.UtcNow, ChangeKind.New, "a", "Paper A", "https://example.com/a"),
            new QaChangeItem(2, DateTime.UtcNow, ChangeKind.New, "b", "Duplicate", "https://example.com/a"),
            new QaChangeItem(3, DateTime.UtcNow, ChangeKind.New, "c", "Local file", "file:///C:/private.txt"),
            new QaChangeItem(4, DateTime.UtcNow, ChangeKind.New, "d", "Invalid", "not a URL")
        };
        var changes = new QaChangesResult(null, Array.Empty<string>(), null, null, 4, items);
        var answer = new QaAnswer(QaAnswerStatus.Answered, "https://untrusted.example/", QaQuestionType.WhatChanged,
            Guid.NewGuid(), 0, Changes: changes);
        var message = ChatMessage.Answer(answer, shortcut: true);
        Assert.Multiple(() =>
        {
            Assert.That(message.Sources, Has.Count.EqualTo(1));
            Assert.That(message.Sources[0].Title, Is.EqualTo("Paper A"));
            Assert.That(message.Sources[0].Uri.AbsoluteUri, Is.EqualTo("https://example.com/a"));
            Assert.That(message.Text, Is.EqualTo(answer.Text));
        });
    }

    private static MainWindowViewModel Create(FakeSession session) =>
        new(session, action => action(), TimeSpan.FromHours(1));

    private static RunSummary Summary(long id, RunTrigger trigger, RunStatus status) =>
        new(id, trigger, status, DateTime.UtcNow.AddMinutes(-1), DateTime.UtcNow, 0, "{}", null);

    private sealed class FakeSession : IMonitoringSession
    {
        public long TopicId => 11;
        private MonitoringStatus _status = new(11, "Гибридные системы", true,
            TimeSpan.FromMinutes(10), null, Summary(23, RunTrigger.Scheduled, RunStatus.NoChanges), 1, 0);
        public MonitoringStatus Status
        {
            get => Volatile.Read(ref _status);
            set => Volatile.Write(ref _status, value);
        }
        public event Action<RunProgress>? Progress;
        public Func<CancellationToken, Task>? StartHandler { get; init; }
        public Func<CancellationToken, Task<MonitoringStatus>>? ReadHandler { get; init; }
        public Func<CancellationToken, Task<RunResult>>? RunHandler { get; init; }
        public Func<CancellationToken, Task<DescriptionSnapshot>>? DescriptionHandler { get; set; }
        public Func<string, CancellationToken, Task<QaAnswer>>? AskHandler { get; set; }
        public Func<CancellationToken, Task<QaAnswer>>? ChangesHandler { get; set; }
        public List<string> AskedQuestions { get; } = new();
        public int DescriptionCalls { get; private set; }
        public int ChangesCalls { get; private set; }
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
        public Task<DescriptionSnapshot> GetDescriptionAsync(CancellationToken ct)
        {
            DescriptionCalls++;
            if (DescriptionHandler is { } handler) return handler(ct);
            var status = Status;
            var document = status.DescriptionVersionNo is { } version
                ? new DescriptionDocument(status.TopicName,
                    [new DescriptionSection("Раздел", $"Версия {version}. [c:42]")])
                : DescriptionDocument.Empty(status.TopicName);
            return Task.FromResult(new DescriptionSnapshot(document, status.DescriptionVersionNo));
        }
        public Task<QaAnswer> AskAsync(string question, CancellationToken ct)
        {
            AskedQuestions.Add(question);
            return AskHandler?.Invoke(question, ct) ?? Task.FromResult(
                new QaAnswer(QaAnswerStatus.Answered, "Ответ", null, Guid.NewGuid(), 10));
        }
        public Task<QaAnswer> GetChangesSinceLastRunAsync(CancellationToken ct)
        {
            ChangesCalls++;
            return ChangesHandler?.Invoke(ct) ?? Task.FromResult(
                new QaAnswer(QaAnswerStatus.Answered, "Изменений нет.", QaQuestionType.WhatChanged, Guid.NewGuid(), 0));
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
