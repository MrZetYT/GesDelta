using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using GesDelta.Core.Models;
using Microsoft.Extensions.Logging;

namespace GesDelta.Tools;

public sealed class DescriptionFileStore
{
    private readonly string _rootDirectory;

    public DescriptionFileStore(string rootDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootDirectory);

        _rootDirectory = Path.GetFullPath(rootDirectory);
    }

    public async Task<DescriptionFileInfo> WriteAsync(
        long topicId,
        int versionNo,
        DescriptionDocument document,
        CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(topicId);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(versionNo);
        ArgumentNullException.ThrowIfNull(document);

        ct.ThrowIfCancellationRequested();

        var relativePath =
            $"documents/{topicId.ToString(CultureInfo.InvariantCulture)}" +
            $"/description/v{versionNo.ToString("D4", CultureInfo.InvariantCulture)}.md";

        var fullPath = Path.Combine(
            _rootDirectory, relativePath);

        var markdown = DescriptionMarkdown.Render(document);
        var bytes = Encoding.UTF8.GetBytes(markdown);

        var hash = Convert.ToHexStringLower(
            SHA256.HashData(bytes));

        Directory.CreateDirectory(
            Path.GetDirectoryName(fullPath)!);

        var temporaryPath =
            fullPath + "." + Guid.NewGuid().ToString("N") + ".tmp";

        try
        {
            await File.WriteAllBytesAsync(
                temporaryPath, bytes, ct);

            ct.ThrowIfCancellationRequested();

            File.Move(
                temporaryPath,
                fullPath,
                overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }

        return new DescriptionFileInfo(
            relativePath, hash);
    }
    
    public async Task<DescriptionDocument> ReadAsync(
        string relativePath,
        string expectedHash,
        CancellationToken ct,
        ILogger? logger = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(relativePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedHash);

        if (Path.IsPathRooted(relativePath))
        {
            throw new ArgumentException(
                "Description path must be relative.",
                nameof(relativePath));
        }

        var fullPath = Path.GetFullPath(
            Path.Combine(_rootDirectory, relativePath));

        var relative = Path.GetRelativePath(
            _rootDirectory, fullPath);

        if (relative == ".." ||
            relative.StartsWith(
                ".." + Path.DirectorySeparatorChar,
                StringComparison.Ordinal) ||
            Path.IsPathRooted(relative))
        {
            throw new InvalidOperationException(
                "Description path is outside the storage directory.");
        }

        var bytes = await File.ReadAllBytesAsync(fullPath, ct);

        var actualHash = Convert.ToHexStringLower(
            SHA256.HashData(bytes));

        if (!string.Equals(
                actualHash,
                expectedHash,
                StringComparison.OrdinalIgnoreCase))
        {
            logger?.LogWarning(
                "Description hash mismatch: {FilePath}, " +
                "expected={ExpectedHash}, actual={ActualHash}",
                relativePath,
                expectedHash,
                actualHash);
        }

        var markdown = Encoding.UTF8.GetString(bytes);

        return DescriptionMarkdown.Parse(markdown);
    }
}

public sealed record DescriptionFileInfo(
    string FilePath,
    string FileHash);