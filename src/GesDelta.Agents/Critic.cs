using System.Text.RegularExpressions;
using GesDelta.Core;
using GesDelta.Core.Interfaces;
using GesDelta.Core.Models;
using GesDelta.Core.Options;

namespace GesDelta.Agents;

public sealed partial class Critic : ICritic
{
    private readonly int _quoteMinChars;
    private readonly int _quoteMaxChars;
    private readonly int _summaryMaxChars;
    private readonly int _contentMaxChars;

    public Critic(
        CriticOptions criticOptions,
        DescriptionOptions descriptionOptions)
    {
        ArgumentNullException.ThrowIfNull(criticOptions);
        ArgumentNullException.ThrowIfNull(descriptionOptions);

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(
            criticOptions.QuoteMinChars);

        ArgumentOutOfRangeException.ThrowIfLessThan(
            criticOptions.QuoteMaxChars,
            criticOptions.QuoteMinChars);

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(
            descriptionOptions.SummaryMaxChars);

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(
            descriptionOptions.ContentMaxChars);

        _quoteMinChars = criticOptions.QuoteMinChars;
        _quoteMaxChars = criticOptions.QuoteMaxChars;
        _summaryMaxChars = descriptionOptions.SummaryMaxChars;
        _contentMaxChars = descriptionOptions.ContentMaxChars;
    }

    public CriticResult Validate(AnalyzerAttemptResult attempt)
    {
        ArgumentNullException.ThrowIfNull(attempt);

        if (!attempt.Completion.Ok)
        {
            if (attempt.Completion.Reason == "length")
            {
                return CriticResult.Rejected(
                    "[1] Ответ LLM обрезан.",
                    "Produce a shorter JSON response.");
            }

            if (attempt.Completion.Reason == "empty")
            {
                return CriticResult.Rejected(
                    "[1] Ответ LLM пуст.",
                    "Return a complete JSON response.");
            }

            throw new InvalidOperationException(
                "Transport failures must be handled before Critic.");
        }

        if (attempt.Parsed?.Rejection is { } rejection)
        {
            return CriticResult.Rejected(
                $"[1] Analyzer rejected: {rejection.Reason}",
                rejection.RetryHint);
        }

        if (!attempt.IsSuccess || attempt.Response is null)
        {
            return CriticResult.Rejected(
                $"[1] {attempt.Parsed?.Error ?? "Invalid JSON."}",
                "Return valid JSON matching the output schema.");
        }

        var response = attempt.Response;
        var request = attempt.EffectiveRequest;

        var violations = new List<Violation>();

        ValidateSummary(response, violations);
        ValidateRelevance(response, violations);

        var normalizedText = NormalizeWhitespace(request.Text);

        ValidateClaims(
            response.Claims,
            normalizedText,
            violations);

        ValidateConfirms(
            response.Confirms,
            request.ExistingClaims,
            normalizedText,
            violations);

        ValidateOperations(
            response,
            request.Description,
            violations);

        if (violations.Count == 0)
        {
            return CriticResult.Accepted;
        }

        var reason = string.Join(
            "\n",
            violations
                .OrderBy(v => v.Check)
                .Select(v => $"[{v.Check}] {v.Message}"));

        return CriticResult.Rejected(
            reason,
            "Correct all listed violations and return a complete JSON response.");
    }

    private void ValidateSummary(
        AnalyzerResponse response,
        List<Violation> violations)
    {
        if (string.IsNullOrWhiteSpace(response.Summary))
        {
            Add(violations, 2, "summary пустой.");
        }
        else if (response.Summary.Length > _summaryMaxChars)
        {
            Add(violations, 2,
                $"summary превышает {_summaryMaxChars} символов.");
        }
    }

    private static void ValidateRelevance(
        AnalyzerResponse response,
        List<Violation> violations)
    {
        if (!response.Relevant &&
            (response.Claims.Count > 0 ||
             response.Confirms.Count > 0 ||
             response.Operations.Count > 0))
        {
            Add(violations, 3,
                "При relevant=false все коллекции должны быть пусты.");
        }

        if (response.Relevant &&
            response.Operations.Count == 0 &&
            response.Confirms.Count == 0)
        {
            Add(violations, 9,
                "При relevant=true нечего применять: " +
                "нет операций и подтверждений.");
        }
    }

    private void ValidateClaims(
        IReadOnlyList<AnalyzerClaim> claims,
        string normalizedText,
        List<Violation> violations)
    {
        var refs = new HashSet<string>(
            StringComparer.Ordinal);

        foreach (var claim in claims)
        {
            var reference = claim.Ref;

            if (!LocalRefRegex().IsMatch(reference))
            {
                Add(violations, 6,
                    $"Недопустимый ref: {reference}.");
            }

            if (!refs.Add(reference))
            {
                Add(violations, 6,
                    $"Повторяющийся ref: {reference}.");
            }

            if (!QuoteExists(claim.Quote, normalizedText))
            {
                Add(violations, 4,
                    $"Цитата {reference} не найдена в тексте.");
            }

            if (claim.Quote.Length < _quoteMinChars ||
                claim.Quote.Length > _quoteMaxChars)
            {
                Add(violations, 5,
                    $"Длина цитаты {reference} вне диапазона " +
                    $"[{_quoteMinChars}, {_quoteMaxChars}].");
            }

            if (string.IsNullOrWhiteSpace(claim.QuoteRu))
            {
                Add(violations, 10,
                    $"У цитаты {reference} отсутствует перевод.");
            }

            if (string.IsNullOrWhiteSpace(claim.Text))
            {
                Add(violations, 1,
                    $"Текст Claim {reference} пуст.");
            }
        }
    }

    private static void ValidateConfirms(
        IReadOnlyList<AnalyzerConfirm> confirms,
        IReadOnlyList<AnalyzerExistingClaim> existingClaims,
        string normalizedText,
        List<Violation> violations)
    {
        var knownClaimIds = existingClaims
            .Select(c => c.ClaimId)
            .ToHashSet();

        foreach (var confirm in confirms)
        {
            if (!knownClaimIds.Contains(confirm.ClaimId))
            {
                Add(violations, 8,
                    $"ClaimId {confirm.ClaimId} не передавался.");
            }

            if (!QuoteExists(confirm.Quote, normalizedText))
            {
                Add(violations, 8,
                    $"Цитата подтверждения ClaimId " +
                    $"{confirm.ClaimId} не найдена в тексте.");
            }

            if (string.IsNullOrWhiteSpace(confirm.QuoteRu))
            {
                Add(violations, 10,
                    $"У подтверждения ClaimId " +
                    $"{confirm.ClaimId} отсутствует перевод.");
            }
        }
    }

    private void ValidateOperations(
        AnalyzerResponse response,
        AnalyzerDescription description,
        List<Violation> violations)
    {
        var declaredRefs = response.Claims
            .Select(c => c.Ref)
            .ToHashSet(StringComparer.Ordinal);

        var usedRefs = new HashSet<string>(
            StringComparer.Ordinal);

        var existingSectionIds = description.Sections
            .Select(s => s.SectionId)
            .ToHashSet(StringComparer.Ordinal);

        var occupiedSectionIds = new HashSet<string>(
            existingSectionIds,
            StringComparer.Ordinal);

        for (var i = 0; i < response.Operations.Count; i++)
        {
            var operation = response.Operations[i];
            var number = i + 1;

            switch (operation.Op)
            {
                case AnalyzerOperationKinds.AddSection:

                    ValidateAddSection(
                        operation,
                        number,
                        occupiedSectionIds,
                        violations);

                    break;

                case AnalyzerOperationKinds.AppendToSection:

                    ValidateAppendToSection(
                        operation,
                        number,
                        existingSectionIds,
                        violations);

                    break;

                default:

                    Add(violations, 1,
                        $"Операция {number}: " +
                        $"неизвестный тип {operation.Op}.");

                    break;
            }

            ValidateContent(
                operation.Content,
                number,
                declaredRefs,
                usedRefs,
                violations);
        }

        foreach (var reference in declaredRefs)
        {
            if (!usedRefs.Contains(reference))
            {
                Add(violations, 6,
                    $"Claim {reference} не использован.");
            }
        }
    }

    private static void ValidateAddSection(
        AnalyzerOperation operation,
        int number,
        HashSet<string> occupiedSectionIds,
        List<Violation> violations)
    {
        if (operation.SectionId is not null)
        {
            Add(violations, 1,
                $"Операция {number}: add_section " +
                "не должна содержать sectionId.");
        }

        var title = operation.Title;

        if (string.IsNullOrWhiteSpace(title) ||
            title.Contains('#') ||
            title.Contains('\r') ||
            title.Contains('\n'))
        {
            Add(violations, 13,
                $"Операция {number}: недопустимый заголовок.");

            return;
        }

        string slug;

        try
        {
            slug = SectionSlug.Create(title);
        }
        catch (ArgumentException)
        {
            Add(violations, 13,
                $"Операция {number}: заголовок даёт пустой slug.");

            return;
        }

        if (!occupiedSectionIds.Add(slug))
        {
            Add(violations, 13,
                $"Операция {number}: дубликат раздела {slug}.");
        }
    }

    private static void ValidateAppendToSection(
        AnalyzerOperation operation,
        int number,
        HashSet<string> existingSectionIds,
        List<Violation> violations)
    {
        if (operation.Title is not null)
        {
            Add(violations, 1,
                $"Операция {number}: append_to_section " +
                "не должна содержать title.");
        }

        if (string.IsNullOrWhiteSpace(operation.SectionId) ||
            !existingSectionIds.Contains(operation.SectionId))
        {
            Add(violations, 7,
                $"Операция {number}: раздел " +
                $"{operation.SectionId ?? "(null)"} не существует.");
        }
    }

    private void ValidateContent(
        string content,
        int number,
        HashSet<string> declaredRefs,
        HashSet<string> usedRefs,
        List<Violation> violations)
    {
        if (content.Length > _contentMaxChars)
        {
            Add(violations, 12,
                $"Операция {number}: content превышает " +
                $"{_contentMaxChars} символов.");
        }

        if (ClaimMarkers.ContainsStoredMarker(content))
        {
            Add(violations, 12,
                $"Операция {number}: content содержит " +
                "готовый маркер [c:N].");
        }

        var normalizedContent =
            content.ReplaceLineEndings("\n");

        if (HeadingLineRegex().IsMatch(normalizedContent))
        {
            Add(violations, 12,
                $"Операция {number}: content содержит заголовок.");
        }

        foreach (Match match in LocalMarkerRegex()
                     .Matches(normalizedContent))
        {
            var reference = match.Groups[1].Value;

            usedRefs.Add(reference);

            if (!declaredRefs.Contains(reference))
            {
                Add(violations, 6,
                    $"Операция {number}: маркер " +
                    $"{match.Value} не объявлен.");
            }
        }

        var paragraphs = ParagraphSeparatorRegex()
            .Split(normalizedContent)
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .ToArray();

        if (paragraphs.Length == 0)
        {
            Add(violations, 11,
                $"Операция {number}: content пуст.");

            return;
        }

        for (var i = 0; i < paragraphs.Length; i++)
        {
            if (!LocalMarkerRegex().IsMatch(paragraphs[i]))
            {
                Add(violations, 11,
                    $"Операция {number}: " +
                    $"абзац {i + 1} без маркера.");
            }
        }
    }

    private static bool QuoteExists(
        string quote,
        string normalizedText)
    {
        var normalizedQuote = NormalizeWhitespace(quote);

        return normalizedQuote.Length > 0 &&
               normalizedText.Contains(
                   normalizedQuote,
                   StringComparison.Ordinal);
    }

    private static string NormalizeWhitespace(string text) =>
        WhitespaceRegex().Replace(text, " ").Trim();

    private static void Add(
        List<Violation> violations,
        int check,
        string message) =>
        violations.Add(new Violation(check, message));

    private sealed record Violation(
        int Check,
        string Message);

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();

    [GeneratedRegex(@"\Ac[1-9][0-9]*\z")]
    private static partial Regex LocalRefRegex();

    [GeneratedRegex(@"\[\[(c[1-9][0-9]*)\]\]")]
    private static partial Regex LocalMarkerRegex();

    [GeneratedRegex(@"^[ \t]*#", RegexOptions.Multiline)]
    private static partial Regex HeadingLineRegex();

    [GeneratedRegex(@"\n(?:[ \t]*\n)+")]
    private static partial Regex ParagraphSeparatorRegex();
}