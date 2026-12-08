using System.Globalization;
using GesDelta.Core.Interfaces;
using GesDelta.Core.Models;

namespace GesDelta.Cli;

public sealed record QaCliCommand(long TopicId, string? Question, bool LastOnly, DateTime? BeforeUtc)
{
    public static bool TryParse(string[] args, out QaCliCommand? command)
    {
        command = null;
        if (args.Length < 2 || !long.TryParse(args[1], NumberStyles.None,
            CultureInfo.InvariantCulture, out var topicId) || topicId <= 0)
            return false;
        if (args[0] == "ask" && args.Length == 3 && !string.IsNullOrWhiteSpace(args[2]))
            command = new(topicId, args[2], false, null);
        else if (args[0] == "changes")
        {
            if (args.Length == 2) command = new(topicId, null, false, null);
            else if (args.Length == 3 && args[2] == "--last") command = new(topicId, null, true, null);
            else if (args.Length == 4 && args[2] == "--before" &&
                DateTime.TryParseExact(args[3], "O", CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind, out var cursor) && cursor.Kind == DateTimeKind.Utc)
                command = new(topicId, null, false, cursor);
        }
        return command is not null;
    }

    public async Task<int> ExecuteAsync(IMonitoringService service, TextWriter output, CancellationToken ct)
    {
        if (Question is null && !LastOnly)
        {
            var result = await service.GetChangelogAsync(TopicId, BeforeUtc, ct);
            await output.WriteLineAsync(result.Text);
            if (result.Page.NextBeforeUtc is { } cursor)
                await output.WriteLineAsync(FormattableString.Invariant(
                    $"Следующая страница: changes {TopicId} --before {cursor:O}"));
            return 0;
        }
        var answer = Question is { } question
            ? await service.AskAsync(TopicId, question, ct)
            : await service.GetChangesSinceLastRunAsync(TopicId, ct);
        await output.WriteLineAsync(answer.Text);
        return answer.Status is QaAnswerStatus.ModelUnavailable or QaAnswerStatus.Invalid ? 1 : 0;
    }
}
