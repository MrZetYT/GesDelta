using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;
using GesDelta.Core.Models;
using GesDelta.Core.Interfaces;
using GesDelta.Core.Options;

namespace GesDelta.Tools;

public sealed class LlmTraceStore : IQaTraceStore
{
    private static readonly JsonSerializerOptions JsonOptions =
        new(JsonSerializerDefaults.Web)
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
            RespectNullableAnnotations = true,
            RespectRequiredConstructorParameters = true
        };

    private readonly string _directory;
    private readonly bool _enabled;
    private readonly int _retainDays;
    private readonly TimeProvider _time;

    public LlmTraceStore(
        LlmTraceOptions options,
        TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(time);

        ArgumentException.ThrowIfNullOrWhiteSpace(options.Dir);

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(
            options.RetainDays);

        var root = Environment.ExpandEnvironmentVariables(
            options.Dir);

        if (root.Contains("%LOCALAPPDATA%",
                StringComparison.OrdinalIgnoreCase))
        {
            var localData = Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData);

            if (string.IsNullOrWhiteSpace(localData))
            {
                throw new InvalidOperationException(
                    "Local application data directory is unavailable.");
            }

            root = root.Replace(
                "%LOCALAPPDATA%",
                localData,
                StringComparison.OrdinalIgnoreCase);
        }

        _directory = Path.Combine(
            Path.GetFullPath(root), "llm");

        _enabled = options.TraceLlm;
        _retainDays = options.RetainDays;
        _time = time;
    }

    public string GetPath(
        long runId,
        long changeId,
        int attempt)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(runId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(changeId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(attempt);

        var directory = runId.ToString(
            CultureInfo.InvariantCulture);

        var fileName = FormattableString.Invariant(
            $"change-{changeId}-try-{attempt}.json");

        return Path.Combine(_directory, directory, fileName);
    }

    public async Task<string?> WriteAsync(
        LlmTrace trace,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(trace);

        ct.ThrowIfCancellationRequested();

        if (!_enabled)
        {
            return null;
        }

        var path = GetPath(
            trace.RunId,
            trace.ChangeId,
            trace.Attempt);

        Directory.CreateDirectory(
            Path.GetDirectoryName(path)!);

        var temporaryPath =
            path + "." + Guid.NewGuid().ToString("N") + ".tmp";

        try
        {
            await using (var stream = File.Create(temporaryPath))
            {
                await JsonSerializer.SerializeAsync(
                    stream,
                    trace,
                    JsonOptions,
                    ct);
            }

            ct.ThrowIfCancellationRequested();

            File.Move(
                temporaryPath,
                path,
                overwrite: false);

            return path;
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    public async Task<LlmTrace> ReadAsync(
        long runId,
        long changeId,
        int attempt,
        CancellationToken ct)
    {
        var path = GetPath(runId, changeId, attempt);

        await using var stream = File.OpenRead(path);

        var trace = await JsonSerializer
            .DeserializeAsync<LlmTrace>(
                stream,
                JsonOptions,
                ct);

        if (trace is null)
        {
            throw new FormatException(
                "LLM trace is empty.");
        }

        if (trace.RunId != runId ||
            trace.ChangeId != changeId ||
            trace.Attempt != attempt)
        {
            throw new FormatException(
                "LLM trace identifiers do not match its path.");
        }

        return trace;
    }

    public async Task<string?> WriteQaAsync(QaTrace trace, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(trace);
        ct.ThrowIfCancellationRequested();
        if (!_enabled) return null;
        var directory = Path.Combine(_directory, "qa");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, $"{trace.QaId:N}.json");
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var stream = File.Create(temporary))
                await JsonSerializer.SerializeAsync(stream, trace, JsonOptions, ct);
            ct.ThrowIfCancellationRequested();
            File.Move(temporary, path, overwrite: true);
            return path;
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    public int DeleteExpired()
    {
        if (!Directory.Exists(_directory))
        {
            return 0;
        }

        var cutoff = _time.GetUtcNow()
            .UtcDateTime
            .AddDays(-_retainDays);

        var deleted = 0;

        foreach (var directory in
                 Directory.EnumerateDirectories(_directory))
        {
            var name = Path.GetFileName(directory);

            if (name == "qa")
            {
                foreach (var file in Directory.EnumerateFiles(directory, "*.json"))
                {
                    if (Guid.TryParseExact(Path.GetFileNameWithoutExtension(file), "N", out _) &&
                        File.GetLastWriteTimeUtc(file) < cutoff)
                    {
                        File.Delete(file);
                        deleted++;
                    }
                }
                continue;
            }
            if (!long.TryParse(
                    name,
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out var runId) ||
                runId <= 0)
            {
                continue;
            }

            foreach (var file in Directory.EnumerateFiles(
                         directory, "change-*-try-*.json"))
            {
                if (File.GetLastWriteTimeUtc(file) < cutoff)
                {
                    File.Delete(file);
                    deleted++;
                }
            }

            if (!Directory.EnumerateFileSystemEntries(
                    directory).Any())
            {
                Directory.Delete(directory);
            }
        }

        return deleted;
    }
}
