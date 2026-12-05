using System.Collections.Concurrent;
using System.Diagnostics;
using FileCompare.Core.Models;

namespace FileCompare.Core.Services;

/// <summary>
/// Orchestrates the multi-stage duplicate detection pipeline:
/// 1. Fast Win32 enumeration &amp; size grouping
/// 2. Partial XxHash64 hashing on size collisions
/// 3. Full BLAKE3 hashing on partial-hash collisions
/// 4. Image/video metadata extraction &amp; confidence-tiered grouping
/// </summary>
public sealed class DuplicateScanner
{
    private readonly FastFileEnumerator _enumerator = new();
    private readonly string? _cacheDbPath;

    public DuplicateScanner(string? cacheDbPath = null)
    {
        _cacheDbPath = cacheDbPath;
    }

    public async Task<ScanResult> ScanAsync(
        ScanOptions options,
        IProgress<ScanProgress>? progress = null,
        CancellationToken cancellationToken = default,
        ScanPauseController? pauseController = null)
    {
        var sw = Stopwatch.StartNew();
        int parallelism = options.MaxDegreeOfParallelism ?? FileHasher.SuggestParallelism(options.RootPaths);

        // Stage 1: Enumerate directories & files
        Report(progress, ScanStage.Enumerating, 0, 0, 0, 0, 0, "Scanning directories...", sw.Elapsed);
        var enumResult = await Task.Run(() => _enumerator.Enumerate(
            options,
            (filesCount, foldersCount, currentDir) =>
                Report(progress, ScanStage.Enumerating, filesCount, foldersCount, 0, 0, 0, currentDir, sw.Elapsed),
            cancellationToken,
            pauseController), cancellationToken);

        var directories = enumResult.Directories;
        var allFiles = enumResult.Files;
        int errorsSkipped = enumResult.ErrorsSkipped;

        // Group by exact byte size; discard unique sizes immediately
        var sizeCandidates = allFiles
            .GroupBy(f => f.Size)
            .Where(g => g.Count() > 1)
            .SelectMany(g => g)
            .ToList();

        using var cache = options.UseCache ? new HashCacheStore(_cacheDbPath) : null;
        var cacheUpdates = new ConcurrentBag<(string Path, long Size, long LastWriteTicks, ulong? QuickHash, string? FullHashHex)>();

        // Stage 2: Partial hashing (XxHash64 over head/mid/tail)
        if (sizeCandidates.Count > 0)
        {
            long processed = 0;
            long lastReport = Environment.TickCount64;

            await Parallel.ForEachAsync(
                sizeCandidates,
                new ParallelOptions { MaxDegreeOfParallelism = parallelism, CancellationToken = cancellationToken },
                (entry, ct) =>
                {
                    pauseController?.WaitIfPaused(ct);
                    var fullPath = entry.GetFullPath(directories);
                    if (cache is not null)
                    {
                        var cached = cache.TryGet(fullPath, entry.Size, entry.LastWriteTimeUtcTicks);
                        if (cached?.QuickHash is not null)
                        {
                            entry.QuickHash = cached.QuickHash;
                            entry.FullHashHex = cached.FullHashHex;
                            goto Done;
                        }
                    }

                    try
                    {
                        entry.QuickHash = FileHasher.ComputePartialHash(fullPath, entry.Size);
                        cacheUpdates.Add((fullPath, entry.Size, entry.LastWriteTimeUtcTicks, entry.QuickHash, null));
                    }
                    catch
                    {
                        Interlocked.Increment(ref errorsSkipped);
                    }

                Done:
                    long count = Interlocked.Increment(ref processed);
                    long now = Environment.TickCount64;
                    if (now - Volatile.Read(ref lastReport) >= 100)
                    {
                        Interlocked.Exchange(ref lastReport, now);
                        Report(progress, ScanStage.PartialHashing, allFiles.Count, directories.Count, sizeCandidates.Count, 0, 0,
                            $"Quick-hashing {count:N0} / {sizeCandidates.Count:N0}...", sw.Elapsed);
                    }
                    return ValueTask.CompletedTask;
                });
        }

        // Filter to files sharing both Size and QuickHash
        var fullHashCandidates = sizeCandidates
            .Where(f => f.QuickHash.HasValue)
            .GroupBy(f => (f.Size, f.QuickHash!.Value))
            .Where(g => g.Count() > 1)
            .SelectMany(g => g)
            .ToList();

        // Stage 3: Full BLAKE3 hashing
        if (fullHashCandidates.Count > 0)
        {
            long processed = 0;
            long lastReport = Environment.TickCount64;

            await Parallel.ForEachAsync(
                fullHashCandidates,
                new ParallelOptions { MaxDegreeOfParallelism = parallelism, CancellationToken = cancellationToken },
                (entry, ct) =>
                {
                    pauseController?.WaitIfPaused(ct);
                    if (!string.IsNullOrEmpty(entry.FullHashHex))
                    {
                        goto Done;
                    }

                    var fullPath = entry.GetFullPath(directories);
                    try
                    {
                        entry.FullHashHex = FileHasher.ComputeFullHashHex(fullPath, ct);
                        cacheUpdates.Add((fullPath, entry.Size, entry.LastWriteTimeUtcTicks, entry.QuickHash, entry.FullHashHex));
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch
                    {
                        Interlocked.Increment(ref errorsSkipped);
                    }

                Done:
                    long count = Interlocked.Increment(ref processed);
                    long now = Environment.TickCount64;
                    if (now - Volatile.Read(ref lastReport) >= 100)
                    {
                        Interlocked.Exchange(ref lastReport, now);
                        Report(progress, ScanStage.FullHashing, allFiles.Count, directories.Count, fullHashCandidates.Count, 0, 0,
                            $"Verifying BLAKE3 {count:N0} / {fullHashCandidates.Count:N0}...", sw.Elapsed);
                    }
                    return ValueTask.CompletedTask;
                });
        }

        if (cache is not null && !cacheUpdates.IsEmpty)
        {
            cache.UpsertBatch(cacheUpdates);
        }

        // Build exact duplicate groups
        var exactGroups = fullHashCandidates
            .Where(f => !string.IsNullOrEmpty(f.FullHashHex))
            .GroupBy(f => f.FullHashHex!, StringComparer.Ordinal)
            .Where(g => g.Count() > 1)
            .ToList();

        var exactFileSet = new HashSet<FileEntry>(exactGroups.SelectMany(g => g));

        // Stage 4: Extract metadata for exact duplicates + (optionally) all remaining media files
        var metadataTargets = new List<FileEntry>(exactFileSet);
        if (options.Mode == ComparisonMode.MetadataAndMedia)
        {
            foreach (var f in allFiles)
            {
                if (!exactFileSet.Contains(f) && MediaMetadataExtractor.ClassifyExtension(f.FileName) != MediaKind.Other)
                {
                    metadataTargets.Add(f);
                }
            }
        }

        if (metadataTargets.Count > 0)
        {
            Report(progress, ScanStage.ExtractingMetadata, allFiles.Count, directories.Count, metadataTargets.Count, exactGroups.Count, 0,
                $"Inspecting image & video metadata ({metadataTargets.Count:N0} files)...", sw.Elapsed);

            await Parallel.ForEachAsync(
                metadataTargets,
                new ParallelOptions { MaxDegreeOfParallelism = parallelism, CancellationToken = cancellationToken },
                (entry, ct) =>
                {
                    pauseController?.WaitIfPaused(ct);
                    if (MediaMetadataExtractor.ClassifyExtension(entry.FileName) != MediaKind.Other)
                    {
                        entry.Metadata = MediaMetadataExtractor.TryExtract(entry.GetFullPath(directories));
                    }
                    return ValueTask.CompletedTask;
                });
        }

        // Stage 5: Assemble DuplicateGroups
        Report(progress, ScanStage.Grouping, allFiles.Count, directories.Count, fullHashCandidates.Count, exactGroups.Count, 0,
            "Grouping duplicate results...", sw.Elapsed);

        var resultGroups = new List<DuplicateGroup>();
        int nextGroupId = 1;

        foreach (var group in exactGroups)
        {
            if (options.Mode == ComparisonMode.ExactContentAndName)
            {
                foreach (var nameSubGroup in group.GroupBy(f => f.FileName, StringComparer.OrdinalIgnoreCase).Where(sg => sg.Count() > 1))
                {
                    resultGroups.Add(CreateGroup(nextGroupId++, DuplicateMatchType.ExactContentAndName,
                        "Identical content & file name", nameSubGroup, directories));
                }
            }
            else
            {
                bool allSameName = group.Select(f => f.FileName).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1;
                var matchType = allSameName
                    ? DuplicateMatchType.ExactContentAndName
                    : DuplicateMatchType.ExactContentDifferentName;
                var reason = allSameName
                    ? "Exact content & file name match (BLAKE3)"
                    : "Exact content match with different file names (BLAKE3)";

                resultGroups.Add(CreateGroup(nextGroupId++, matchType, reason, group, directories));
            }
        }

        if (options.Mode == ComparisonMode.MetadataAndMedia)
        {
            var mediaGroups = allFiles
                .Where(f => !exactFileSet.Contains(f) && !string.IsNullOrEmpty(f.Metadata?.NormalizedSignature))
                .GroupBy(f => f.Metadata!.NormalizedSignature!, StringComparer.Ordinal)
                .Where(g => g.Count() > 1);

            foreach (var mg in mediaGroups)
            {
                var firstMeta = mg.First().Metadata!;
                string reason = firstMeta.Kind == MediaKind.Image
                    ? $"Matching image EXIF & dimensions ({firstMeta.Summary})"
                    : $"Matching video duration, resolution & codec ({firstMeta.Summary})";

                resultGroups.Add(CreateGroup(nextGroupId++, DuplicateMatchType.MediaMetadataMatch, reason, mg, directories));
            }
        }

        var orderedGroups = resultGroups
            .OrderByDescending(g => g.WastedBytes)
            .ThenByDescending(g => g.Items.Count)
            .ToList();

        long totalSavings = orderedGroups.Sum(g => g.WastedBytes);
        sw.Stop();

        Report(progress, ScanStage.Completed, allFiles.Count, directories.Count, fullHashCandidates.Count,
            orderedGroups.Count, totalSavings, "Scan complete.", sw.Elapsed);

        return new ScanResult(
            orderedGroups,
            allFiles.Count,
            directories.Count,
            enumResult.TotalBytes,
            totalSavings,
            sw.Elapsed,
            errorsSkipped);
    }

    private static DuplicateGroup CreateGroup(
        int groupId,
        DuplicateMatchType matchType,
        string reason,
        IEnumerable<FileEntry> entries,
        IReadOnlyList<string> directories)
    {
        var items = entries
            .Select(e => new DuplicateFileItem
            {
                FullPath = e.GetFullPath(directories),
                FileName = e.FileName,
                DirectoryPath = directories[e.DirectoryId],
                SizeBytes = e.Size,
                LastWriteTimeUtc = new DateTime(e.LastWriteTimeUtcTicks, DateTimeKind.Utc),
                CreationTimeUtc = new DateTime(e.CreationTimeUtcTicks, DateTimeKind.Utc),
                FullHashHex = e.FullHashHex,
                Metadata = e.Metadata
            })
            .OrderBy(i => i.CreationTimeUtc)
            .ThenBy(i => i.FullPath.Length)
            .ToList();

        return new DuplicateGroup
        {
            GroupId = groupId,
            MatchType = matchType,
            MatchReason = reason,
            Items = items
        };
    }

    private static void Report(
        IProgress<ScanProgress>? progress,
        ScanStage stage,
        long filesScanned,
        long foldersScanned,
        long candidates,
        int groupsFound,
        long savings,
        string status,
        TimeSpan elapsed)
    {
        progress?.Report(new ScanProgress(stage, filesScanned, foldersScanned, candidates, groupsFound, savings, status, elapsed));
    }
}
