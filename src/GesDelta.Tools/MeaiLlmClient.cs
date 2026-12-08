using System.Diagnostics;
using System.ClientModel;
using System.Text.Json;
using GesDelta.Core.Interfaces;
using GesDelta.Core.Models;
using GesDelta.Core.Options;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;

namespace GesDelta.Tools;

public sealed class MeaiLlmClient : ILlmClient, IDisposable
{
    private readonly IChatClient? _chatClient;
    private readonly string _model;
    private readonly bool _structuredOutput;
    private readonly bool? _reasoningEnabled;
    private readonly int[] _networkPausesSec;
    private readonly int[] _rateLimitPausesSec;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<MeaiLlmClient> _logger;

    public MeaiLlmClient(
        IChatClient? chatClient,
        LlmModelOptions modelOptions,
        LlmOrchestrationOptions orchestrationOptions,
        TimeProvider timeProvider,
        ILogger<MeaiLlmClient> logger)
    {
        ValidateRetrySettings(
            orchestrationOptions.NetworkRetries,
            orchestrationOptions.NetworkPausesSec,
            nameof(orchestrationOptions.NetworkPausesSec));

        ValidateRetrySettings(
            orchestrationOptions.RateLimitRetries,
            orchestrationOptions.RateLimitPausesSec,
            nameof(orchestrationOptions.RateLimitPausesSec));

        _chatClient = chatClient;
        _model = modelOptions.Model;
        _structuredOutput = modelOptions.StructuredOutput;
        _reasoningEnabled = modelOptions.ReasoningEnabled;

        _networkPausesSec =
            orchestrationOptions.NetworkPausesSec.ToArray();

        _rateLimitPausesSec =
            orchestrationOptions.RateLimitPausesSec.ToArray();

        _timeProvider = timeProvider;
        _logger = logger;
    }

    public async Task<LlmResult> CompleteAsync(
        LlmRequest request,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        if (_chatClient is null)
            return Failure("all_models_unavailable");

        ValidateProfile(request.Profile);
        var networkPauses = request.Profile.NetworkPausesSec?.ToArray() ?? _networkPausesSec;
        var rateLimitPauses = request.Profile.RateLimitPausesSec?.ToArray() ?? _rateLimitPausesSec;
        ValidateRetrySettings(networkPauses.Length, networkPauses, nameof(networkPauses));
        ValidateRetrySettings(rateLimitPauses.Length, rateLimitPauses, nameof(rateLimitPauses));

        var networkRetries = 0;
        var rateLimitRetries = 0;
        var attempt = 0;

        while (true)
        {
            ct.ThrowIfCancellationRequested();

            attempt++;

            var result = await CompleteOnceAsync(
                request,
                attempt,
                ct);

            ct.ThrowIfCancellationRequested();

            if (result.Ok)
                return result;

            int pauseSec;

            switch (result.Reason)
            {
                case "network":
                case "server":
                    if (networkRetries >=
                        networkPauses.Length)
                    {
                        return result;
                    }

                    pauseSec =
                        networkPauses[networkRetries++];

                    break;

                case "rate_limit":
                    if (rateLimitRetries >=
                        rateLimitPauses.Length)
                    {
                        return result;
                    }

                    pauseSec =
                        rateLimitPauses[rateLimitRetries++];

                    break;

                default:
                    return result;
            }

            _logger.LogWarning(
                "LLM retry: model={Model}, " +
                "reason={Reason}, attempt={Attempt}, " +
                "pauseSec={PauseSec}",
                _model,
                result.Reason,
                attempt,
                pauseSec);

            await Task.Delay(
                TimeSpan.FromSeconds(pauseSec),
                _timeProvider,
                ct);
        }
    }

    private async Task<LlmResult> CompleteOnceAsync(
        LlmRequest request,
        int attempt,
        CancellationToken ct)
    {
        var (messages, options) = BuildChatRequest(request);

        using var timeoutCts = new CancellationTokenSource(
            TimeSpan.FromSeconds(
                request.Profile.CallTimeoutSec),
            _timeProvider);

        using var linkedCts =
            CancellationTokenSource.CreateLinkedTokenSource(
                ct,
                timeoutCts.Token);

        var stopwatch = Stopwatch.StartNew();

        try
        {
            var response = await _chatClient!
                .GetResponseAsync(
                    messages,
                    options,
                    linkedCts.Token);

            ct.ThrowIfCancellationRequested();
            timeoutCts.Token.ThrowIfCancellationRequested();
            
            _logger.LogInformation(
                "LLM usage: input={InputTokens}, " +
                "output={OutputTokens}, reasoning={ReasoningTokens}",
                response.Usage?.InputTokenCount,
                response.Usage?.OutputTokenCount,
                response.Usage?.ReasoningTokenCount);

            var result = ConvertResponse(response);

            LogAttempt(result, attempt, stopwatch.ElapsedMilliseconds);

            return result;
        }
        catch (OperationCanceledException)
            when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
            when (timeoutCts.IsCancellationRequested)
        {
            return LogFailure(
                "timeout",
                attempt,
                stopwatch.ElapsedMilliseconds);
        }
        catch (OperationCanceledException)
        {
            return LogFailure(
                "network",
                attempt,
                stopwatch.ElapsedMilliseconds);
        }
        catch (TimeoutException)
        {
            ct.ThrowIfCancellationRequested();

            return LogFailure(
                "timeout",
                attempt,
                stopwatch.ElapsedMilliseconds);
        }
        catch (ClientResultException ex)
        {
            ct.ThrowIfCancellationRequested();

            var reason = timeoutCts.IsCancellationRequested
                ? "timeout"
                : ClassifyHttpStatus(ex.Status);

            return LogFailure(
                reason,
                attempt,
                stopwatch.ElapsedMilliseconds,
                ex.Status);
        }
        catch (HttpRequestException ex)
        {
            ct.ThrowIfCancellationRequested();

            var reason = timeoutCts.IsCancellationRequested
                ? "timeout"
                : ClassifyHttpStatus(
                    (int?)ex.StatusCode ?? 0);

            return LogFailure(
                reason,
                attempt,
                stopwatch.ElapsedMilliseconds,
                (int?)ex.StatusCode);
        }
        catch (IOException)
        {
            ct.ThrowIfCancellationRequested();

            var reason = timeoutCts.IsCancellationRequested
                ? "timeout"
                : "network";

            return LogFailure(
                reason,
                attempt,
                stopwatch.ElapsedMilliseconds);
        }
    }

    private (ChatMessage[] Messages, ChatOptions Options)
        BuildChatRequest(LlmRequest request)
    {
        var system = request.System;

        var options = new ChatOptions
        {
            Temperature =
                (float)request.Profile.Temperature,

            MaxOutputTokens =
                request.Profile.MaxOutputTokens
        };
        
        if (_reasoningEnabled is bool reasoningEnabled)
        {
            options.RawRepresentationFactory = _ =>
            {
                var rawOptions = new OpenAI.Chat.ChatCompletionOptions();

#pragma warning disable SCME0001
                rawOptions.Patch.Set(
                    "$.reasoning"u8,
                    BinaryData.FromString(
                        reasoningEnabled
                            ? """{"enabled":true}"""
                            : """{"enabled":false}"""));
#pragma warning restore SCME0001

                return rawOptions;
            };
        }

        if (!string.IsNullOrWhiteSpace(request.JsonSchema))
        {
            if (_structuredOutput)
            {
                using var schemaDocument =
                    JsonDocument.Parse(request.JsonSchema);

                options.ResponseFormat =
                    ChatResponseFormat.ForJsonSchema(
                        schemaDocument.RootElement.Clone(),
                        schemaName: "gesdelta_response");
            }
            else
            {
                system +=
                    "\n\nOutput format:\n" +
                    "Return only a JSON object matching " +
                    "the following JSON Schema:\n" +
                    request.JsonSchema;
            }
        }

        ChatMessage[] messages =
        [
            new(ChatRole.System, system),
            new(ChatRole.User, request.User)
        ];

        return (messages, options);
    }

    private LlmResult ConvertResponse(ChatResponse response)
    {
        var modelUsed =
            string.IsNullOrWhiteSpace(response.ModelId)
                ? _model
                : response.ModelId;

        var tokens = GetTokensUsed(response);

        var rawResponse = response.Text;
        var finishReason = response.FinishReason?.ToString();

        var text = string.IsNullOrWhiteSpace(rawResponse)
            ? rawResponse
            : LlmResponseCleaner.CleanJson(rawResponse);

        if (response.FinishReason == ChatFinishReason.Length)
        {
            return new LlmResult(
                Ok: false,
                Text: text,
                Reason: "length",
                TokensUsed: tokens,
                ModelUsed: modelUsed,
                RawResponse: rawResponse,
                FinishReason: finishReason);
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            return new LlmResult(
                Ok: false,
                Text: text,
                Reason: "empty",
                TokensUsed: tokens,
                ModelUsed: modelUsed,
                RawResponse: rawResponse,
                FinishReason: finishReason);
        }

        return new LlmResult(
            Ok: true,
            Text: text,
            Reason: null,
            TokensUsed: tokens,
            ModelUsed: modelUsed,
            RawResponse: rawResponse,
            FinishReason: finishReason);
    }

    private static int GetTokensUsed(ChatResponse response)
    {
        var usage = response.Usage;

        if (usage is null)
            return 0;

        var total = usage.TotalTokenCount ??
                    ((usage.InputTokenCount ?? 0) +
                     (usage.OutputTokenCount ?? 0));

        return (int)Math.Clamp(
            total,
            0L,
            int.MaxValue);
    }

    private static string ClassifyHttpStatus(int status) =>
        status switch
        {
            0 => "network",
            408 => "timeout",
            429 => "rate_limit",
            >= 500 and <= 599 => "server",
            _ => "all_models_unavailable"
        };

    private LlmResult Failure(string reason) =>
        new(
            Ok: false,
            Text: null,
            Reason: reason,
            TokensUsed: 0,
            ModelUsed: _model);

    private LlmResult LogFailure(
        string reason,
        int attempt,
        long durationMs,
        int? httpStatus = null)
    {
        _logger.LogWarning(
            "LLM call failed: model={Model}, " +
            "reason={Reason}, status={HttpStatus}, " +
            "attempt={Attempt}, durationMs={DurationMs}",
            _model,
            reason,
            httpStatus,
            attempt,
            durationMs);

        return Failure(reason);
    }

    private void LogAttempt(
        LlmResult result,
        int attempt,
        long durationMs)
    {
        _logger.LogInformation(
            "LLM call completed: model={Model}, " +
            "ok={Ok}, reason={Reason}, attempt={Attempt}, " +
            "tokens={Tokens}, durationMs={DurationMs}, " +
            "responseChars={ResponseChars}",
            result.ModelUsed,
            result.Ok,
            result.Reason,
            attempt,
            result.TokensUsed,
            durationMs,
            result.Text?.Length ?? 0);
    }

    private static void ValidateRetrySettings(
        int retries,
        int[] pauses,
        string parameterName)
    {
        if (retries < 0 ||
            pauses is null ||
            retries != pauses.Length ||
            pauses.Any(pause => pause < 0))
        {
            throw new ArgumentException(
                "Retry count must match the number of " +
                "non-negative retry pauses.",
                parameterName);
        }
    }

    private static void ValidateProfile(LlmProfile profile)
    {
        if (!double.IsFinite(profile.Temperature) ||
            profile.Temperature is < 0 or > 2)
        {
            throw new ArgumentOutOfRangeException(
                nameof(profile.Temperature));
        }

        if (profile.MaxOutputTokens <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(profile.MaxOutputTokens));
        }

        if (profile.CallTimeoutSec <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(profile.CallTimeoutSec));
        }
    }

    public void Dispose()
    {
        _chatClient?.Dispose();
    }
}
