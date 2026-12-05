namespace FileCompare.Core.Models;

/// <summary>
/// Compact representation of a scanned file.
/// Stores a directory index into a shared folder table rather than duplicating
/// full directory paths across up to 1,000,000 files.
/// </summary>
public sealed class FileEntry
{
    public FileEntry(int directoryId, string fileName, long size, long lastWriteTimeUtcTicks, long creationTimeUtcTicks)
    {
        DirectoryId = directoryId;
        FileName = fileName;
        Size = size;
        LastWriteTimeUtcTicks = lastWriteTimeUtcTicks;
        CreationTimeUtcTicks = creationTimeUtcTicks;
    }

    public int DirectoryId { get; }
    public string FileName { get; }
    public long Size { get; }
    public long LastWriteTimeUtcTicks { get; }
    public long CreationTimeUtcTicks { get; }

    public ulong? QuickHash { get; set; }
    public string? FullHashHex { get; set; }
    public MediaMetadata? Metadata { get; set; }

    public string GetFullPath(IReadOnlyList<string> directories)
    {
        return Path.Combine(directories[DirectoryId], FileName);
    }
}
