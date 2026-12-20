using System;

namespace Wino.Core.Domain.Models.Accounts;

/// <summary>
/// An export destined for a file. <see cref="Content"/> is the encrypted snapshot.
/// </summary>
public sealed class BackupFileExportResult
{
    private const string FileNamePrefix = "wino-backup-";

    public byte[] Content { get; init; } = [];
    public string FileName { get; init; } = string.Empty;
    public BackupExportResult ExportResult { get; init; } = new();

    /// <summary>
    /// The suggested name for a local backup file. Callers ask for the save location with this name
    /// before exporting, then write to exactly the path the platform returns. A sandboxed save panel
    /// grants access to that path only, not to sibling names in the same folder.
    /// </summary>
    public static string CreateFileName(DateTime timestamp)
        => $"{FileNamePrefix}{timestamp:yyyyMMdd-HHmm}{BackupFormat.FileExtension}";
}
