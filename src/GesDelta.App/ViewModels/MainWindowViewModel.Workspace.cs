using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Input;
using GesDelta.Core.Models;

namespace GesDelta.App.ViewModels;

public sealed partial class MainWindowViewModel
{
    private enum WorkspacePage { Overview, Knowledge, Chat }
    private WorkspacePage _page;
    private readonly ActionCommand _showOverviewCommand;
    private readonly ActionCommand _showKnowledgeCommand;
    private readonly ActionCommand _showChatCommand;
    private readonly ActionCommand _refreshDescriptionCommand;
    private readonly ActionCommand _sendQuestionCommand;
    private readonly ActionCommand _changesCommand;

    public bool IsOverviewPage => _page == WorkspacePage.Overview;
    public bool IsKnowledgePage => _page == WorkspacePage.Knowledge;
    public bool IsChatPage => _page == WorkspacePage.Chat;
    public ICommand ShowOverviewCommand => _showOverviewCommand;
    public ICommand ShowKnowledgeCommand => _showKnowledgeCommand;
    public ICommand ShowChatCommand => _showChatCommand;

    private void Navigate(WorkspacePage page)
    {
        if (_closing || page == _page) return;
        _page = page;
        Raise(nameof(IsOverviewPage), nameof(IsKnowledgePage), nameof(IsChatPage));
    }

    private DescriptionSnapshot? _description;
    private bool _descriptionAttempted;
    private int? _descriptionAttemptedVersion;
    private bool _descriptionLoading;
    private bool _descriptionLoadFailed;
    private bool _descriptionRefreshRunning;
    private Task? _descriptionRefreshTask;

    public IReadOnlyList<DescriptionSection> DescriptionSections =>
        _description?.Document.Sections ?? Array.Empty<DescriptionSection>();
    public bool HasDescription => DescriptionSections.Count > 0;
    public bool DescriptionLoading => _descriptionLoading;
    public string DescriptionVersionText => _description?.VersionNo is { } version ? $"v{version:0000}" : "Нет версии";
    public string DescriptionStatus => _descriptionLoading ? "Чтение актуального описания…" :
        _descriptionLoadFailed ? (_description is null
            ? "Не удалось прочитать описание. Проверьте журнал и нажмите «Обновить»."
            : "Обновление не удалось. Показана последняя успешно загруженная версия.") :
        _description is null ? "Описание ещё не загружено." :
        !_statusHealthy ? "Связь с хранилищем потеряна. Показана последняя загруженная версия." :
        _description.VersionNo is null ? "Описание появится после первого успешного анализа материалов." :
        _description.Document.IsEmpty ? "В этой версии пока нет разделов." :
        $"Разделов: {DescriptionSections.Count} · последняя загруженная версия";
    public bool CanRefreshDescription => _ready && !_closing && !_descriptionLoading && !_descriptionRefreshRunning;
    public ICommand RefreshDescriptionCommand => _refreshDescriptionCommand;

    // Called under the existing status refresh gate. No parallel file reads from poll/manual refresh.
    private async Task RefreshDescriptionForVersionAsync(int? version, bool force, CancellationToken ct)
    {
        if (_closing) return;
        // Failed reads are retried on an explicit refresh or when a new version is committed,
        // not every two-second status tick. Retain the old snapshot if a new file is unavailable.
        if (!force && _descriptionAttempted && _descriptionAttemptedVersion == version) return;
        _descriptionAttempted = true;
        _descriptionAttemptedVersion = version;
        _descriptionLoading = true;
        NotifyDescriptionState();
        try
        {
            var snapshot = await _session.GetDescriptionAsync(ct);
            if (_closing) return;
            _description = snapshot;
            // The commit may have advanced since the status query; cache the actual version read.
            _descriptionAttemptedVersion = snapshot.VersionNo;
            _descriptionLoadFailed = false;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception)
        {
            if (!_closing) _descriptionLoadFailed = true;
        }
        finally
        {
            _descriptionLoading = false;
            NotifyDescriptionState();
        }
    }

    public Task RefreshDescriptionAsync()
    {
        if (!CanRefreshDescription) return Task.CompletedTask;
        _descriptionRefreshRunning = true;
        NotifyWorkspaceAvailability();
        return _descriptionRefreshTask = RefreshDescriptionCoreAsync();
    }

    private async Task RefreshDescriptionCoreAsync()
    {
        try { await RefreshStatusAsync(_lifetime.Token, forceDescription: true); }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        finally
        {
            _descriptionRefreshRunning = false;
            NotifyDescriptionState();
        }
    }

    private void NotifyDescriptionState()
    {
        Raise(nameof(DescriptionSections), nameof(HasDescription), nameof(DescriptionVersionText),
            nameof(DescriptionStatus), nameof(DescriptionLoading), nameof(CanRefreshDescription));
        _refreshDescriptionCommand.RaiseCanExecuteChanged();
    }

    private string _question = "";
    private bool _chatBusy;
    private Task? _chatTask;
    public ObservableCollection<ChatMessage> Messages { get; } = new();
    public bool HasMessages => Messages.Count > 0;
    public bool HasNoMessages => !HasMessages;
    public bool ChatBusy => _chatBusy;
    // Disabled topics remain readable; QA uses a separate scope and may overlap with a Run.
    public bool CanUseChat => _ready && !_closing && _statusHealthy && !_chatBusy;
    public bool CanSendQuestion => CanUseChat && !string.IsNullOrWhiteSpace(Question);
    public string ChatStatus => _chatBusy ? "Агент готовит ответ…" :
        !_ready || _closing ? "Чат недоступен до подключения" :
        !_statusHealthy ? "Нет связи с хранилищем" : "Готов к вопросам";
    public ICommand SendQuestionCommand => _sendQuestionCommand;
    public ICommand ChangesCommand => _changesCommand;

    public string Question
    {
        get => _question;
        set
        {
            var text = value ?? "";
            if (_question == text) return;
            _question = text;
            Raise(nameof(Question), nameof(CanSendQuestion));
            _sendQuestionCommand.RaiseCanExecuteChanged();
        }
    }

    public Task SendQuestionAsync()
    {
        if (!CanSendQuestion) return Task.CompletedTask;
        return BeginChat(Question.Trim(), shortcut: false);
    }

    public Task RequestChangesAsync()
    {
        if (!CanUseChat) return Task.CompletedTask;
        return BeginChat("Что изменилось с прошлого запуска?", shortcut: true);
    }

    private Task BeginChat(string question, bool shortcut)
    {
        _chatBusy = true;
        if (!shortcut) Question = ""; // A shortcut must not destroy an unsent draft.
        Messages.Add(ChatMessage.Question(question));
        NotifyChatState();
        return _chatTask = ChatCoreAsync(question, shortcut);
    }

    private async Task ChatCoreAsync(string question, bool shortcut)
    {
        try
        {
            var answer = shortcut
                ? await _session.GetChangesSinceLastRunAsync(_lifetime.Token)
                : await _session.AskAsync(question, _lifetime.Token);
            if (!_closing) Messages.Add(ChatMessage.Answer(answer, shortcut));
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception)
        {
            if (!_closing) Messages.Add(ChatMessage.Error());
        }
        finally
        {
            _chatBusy = false;
            NotifyChatState();
        }
    }

    private void NotifyChatState()
    {
        Raise(nameof(HasMessages), nameof(HasNoMessages), nameof(ChatBusy), nameof(ChatStatus),
            nameof(CanUseChat), nameof(CanSendQuestion));
        _sendQuestionCommand.RaiseCanExecuteChanged();
        _changesCommand.RaiseCanExecuteChanged();
    }

    private void NotifyWorkspaceAvailability()
    {
        Raise(nameof(DescriptionStatus), nameof(CanRefreshDescription), nameof(ChatStatus),
            nameof(CanUseChat), nameof(CanSendQuestion));
        _showOverviewCommand.RaiseCanExecuteChanged();
        _showKnowledgeCommand.RaiseCanExecuteChanged();
        _showChatCommand.RaiseCanExecuteChanged();
        _refreshDescriptionCommand.RaiseCanExecuteChanged();
        _sendQuestionCommand.RaiseCanExecuteChanged();
        _changesCommand.RaiseCanExecuteChanged();
    }

    private void Raise(params string[] names)
    {
        foreach (var name in names)
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
