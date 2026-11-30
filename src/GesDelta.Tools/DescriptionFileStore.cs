using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using GesDelta.Core.Models;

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
}

public sealed record DescriptionFileInfo(
    string FilePath,
    string FileHash);