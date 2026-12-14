using GesDelta.Core.Models;

namespace GesDelta.App.ViewModels;

public sealed record ChatSourceLink(string Title, Uri Uri);

public sealed record ChatMessage(string Author, string Time, string Text,
    bool IsUser, string Details, IReadOnlyList<ChatSourceLink> Sources)
{
    public bool HasSources => Sources.Count > 0;

    public static ChatMessage Question(string text) =>
        new("Вы", Now(), text, true, "", Array.Empty<ChatSourceLink>());

    public static ChatMessage Answer(QaAnswer answer, bool shortcut)
    {
        // The text is the existing QA formatter's result, not reinterpreted by the UI.
        // Only structured source records may become clickable links; never arbitrary answer text.
        var sources = new List<ChatSourceLink>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (answer.Changes is { } changes)
            foreach (var item in changes.Items)
                Add(item.Title, item.Url);
        if (answer.FirstOccurrence is { } first)
            Add(first.Title, first.Url);

        return new ChatMessage("GesDelta", Now(), answer.Text, false,
            shortcut ? $"Без LLM · {answer.TokensUsed:N0} ток." : $"{answer.TokensUsed:N0} ток.",
            sources.AsReadOnly());

        void Add(string title, string url)
        {
            if (System.Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
                (uri.Scheme == System.Uri.UriSchemeHttp || uri.Scheme == System.Uri.UriSchemeHttps) &&
                seen.Add(uri.AbsoluteUri))
                sources.Add(new ChatSourceLink(string.IsNullOrWhiteSpace(title) ? uri.Host : title, uri));
        }
    }

    public static ChatMessage Error() => new("GesDelta", Now(),
        "Не удалось получить ответ. Проверьте подключение к хранилищу и журнал приложения.",
        false, "Ошибка", Array.Empty<ChatSourceLink>());

    private static string Now() => DateTime.Now.ToString("HH:mm");
}
