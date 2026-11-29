using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;
using GesDelta.Core.Interfaces;
using GesDelta.Core.Models;

namespace GesDelta.Agents;

public sealed class Analyzer : IAnalyzer
{
    private static readonly JsonSerializerOptions JsonOptions =
        new(JsonSerializerDefaults.Web)
        {
            Encoder = JavaScriptEncoder.Create(
                UnicodeRanges.All)
        };

    private readonly ILlmClient _llmClient;
    private readonly IAnalyzerOutputContract _outputContract;
    private readonly LlmProfile _profile;
    private readonly int _maxTextChars;
    private readonly int _descriptionMaxChars;

    public Analyzer(
        ILlmClient llmClient,
        IAnalyzerOutputContract outputContract,
        LlmProfile profile,
        int maxTextChars,
        int descriptionMaxChars)
    {
        ArgumentNullException.ThrowIfNull(llmClient);
        ArgumentNullException.ThrowIfNull(outputContract);
        ArgumentNullException.ThrowIfNull(profile);

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(
            maxTextChars);

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(
            descriptionMaxChars);

        _llmClient = llmClient;
        _outputContract = outputContract;
        _profile = profile;
        _maxTextChars = maxTextChars;
        _descriptionMaxChars = descriptionMaxChars;
    }

    public async Task<AnalyzerAttemptResult> AnalyzeAsync(
        AnalyzerRequest request,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);

        ct.ThrowIfCancellationRequested();

        var effectiveText = Truncate(
            request.Text,
            _maxTextChars);

        var textTruncated =
            effectiveText.Length < request.Text.Length;

        var effectiveRequest = request with
        {
            Text = effectiveText
        };

        var descriptionLength = request.Description.Sections
            .Sum(section =>
                (long)section.Title.Length +
                section.Text.Length);

        var descriptionOverLimit =
            descriptionLength > _descriptionMaxChars;

        var user = BuildUserMessage(
            effectiveRequest,
            textTruncated);

        var llmRequest = new LlmRequest(
            System: AnalyzerPrompt.Text,
            User: user,
            JsonSchema: _outputContract.JsonSchema,
            Profile: _profile);

        var completion = await _llmClient.CompleteAsync(
            llmRequest,
            ct);

        var parsed = completion.Ok
            ? _outputContract.Parse(completion.Text)
            : null;

        return new AnalyzerAttemptResult(
            EffectiveRequest: effectiveRequest,
            Request: llmRequest,
            Completion: completion,
            Parsed: parsed,
            PromptVersion: AnalyzerPrompt.Version,
            TextTruncated: textTruncated,
            DescriptionOverLimit: descriptionOverLimit);
    }

    private static string BuildUserMessage(
        AnalyzerRequest request,
        bool textTruncated)
    {
        var json = JsonSerializer.Serialize(
            request,
            JsonOptions);

        var prefix = textTruncated
            ? "Analyze the input below. Material text truncated.\n"
            : "Analyze the input below.\n";

        return prefix + json;
    }

    private static string Truncate(
        string text,
        int maxChars)
    {
        if (text.Length <= maxChars)
        {
            return text;
        }

        var length = maxChars;

        if (char.IsHighSurrogate(text[length - 1]) &&
            char.IsLowSurrogate(text[length]))
        {
            length--;
        }

        return text[..length];
    }
}