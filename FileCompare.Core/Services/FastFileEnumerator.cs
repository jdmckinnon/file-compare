using System.IO.Enumeration;
using FileCompare.Core.Models;

namespace FileCompare.Core.Services;

public sealed record EnumerationResult(
    IReadOnlyList<string> Directories,
    IReadOnlyList<FileEntry> Files,
    long TotalBytes,
    int ErrorsSkipped);

/// <summary>
/// High-speed, low-allocation directory enumerator using Win32 FindFirstFileEx via FileSystemEnumerable.
/// Uses an explicit stack to avoid recursion limits and stores directory paths in a deduplicated table.
/// </summary>
public sealed class FastFileEnumerator
{
    public EnumerationResult Enumerate(
        ScanOptions options,
        Action<long, long, string>? onProgress,
        CancellationToken cancellationToken,
        ScanPauseController? pauseController = null)
    {
        var directories = new List<string>(8192);
        var files = new List<FileEntry>(65536);
        long totalBytes = 0;
        int errorsSkipped = 0;

        var pendingDirs = new Stack<string>();
        foreach (var root in options.RootPaths.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            pendingDirs.Push(Path.GetFullPath(root));
        }

        var visitedDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var enumOptions = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            ReturnSpecialDirectories = false,
            RecurseSubdirectories = false,
            AttributesToSkip = options.FollowReparsePoints
                ? FileAttributes.System
                : FileAttributes.System | FileAttributes.ReparsePoint
        };

        long lastReportTicks = Environment.TickCount64;

        while (pendingDirs.Count > 0)
        {
            pauseController?.WaitIfPaused(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            var currentDir = pendingDirs.Pop();

            if (!visitedDirs.Add(currentDir))
            {
                continue;
            }

            int dirId = directories.Count;
            directories.Add(currentDir);

            try
            {
                var enumerable = new FileSystemEnumerable<(bool IsDirectory, string Name, long Size, long LastWriteTicks, long CreationTicks)>(
                    currentDir,
                    (ref FileSystemEntry entry) => (
                        entry.IsDirectory,
                        entry.FileName.ToString(),
                        entry.IsDirectory ? 0L : entry.Length,
                        entry.LastWriteTimeUtc.UtcTicks,
                        entry.CreationTimeUtc.UtcTicks
                    ),
                    enumOptions)
                {
                    ShouldIncludePredicate = (ref FileSystemEntry entry) =>
                    {
                        if (!options.FollowReparsePoints && entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
                        {
                            return false;
                        }
                        if (entry.IsDirectory)
                        {
                            return !options.ExcludedFolderNames.Contains(entry.FileName.ToString());
                        }
                        return true;
                    }
                };

                foreach (var item in enumerable)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    if (item.IsDirectory)
                    {
                        pendingDirs.Push(Path.Combine(currentDir, item.Name));
                    }
                    else
                    {
                        if (!options.IncludeZeroByteFiles && item.Size == 0)
                        {
                            continue;
                        }
                        if (item.Size < options.MinimumFileSizeBytes)
                        {
                            continue;
                        }

                        files.Add(new FileEntry(dirId, item.Name, item.Size, item.LastWriteTicks, item.CreationTicks));
                        totalBytes += item.Size;
                    }
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                errorsSkipped++;
            }

            long now = Environment.TickCount64;
            if (onProgress is not null && now - lastReportTicks >= 100)
            {
                lastReportTicks = now;
                onProgress(files.Count, directories.Count, currentDir);
            }
        }

        onProgress?.Invoke(files.Count, directories.Count, string.Empty);
        return new EnumerationResult(directories, files, totalBytes, errorsSkipped);
    }
}
