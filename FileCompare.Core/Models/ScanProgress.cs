namespace FileCompare.Core.Models;

public enum ScanStage
{
    Idle = 0,
    Enumerating = 1,
    PartialHashing = 2,
    FullHashing = 3,
    ExtractingMetadata = 4,
    Grouping = 5,
    Completed = 6,
    Cancelled = 7
}

public sealed record ScanProgress(
    ScanStage Stage,
    long FilesScanned,
    long FoldersScanned,
    long CandidateFiles,
    int DuplicateGroupsFound,
    long PotentialSavingsBytes,
    string CurrentStatus,
    TimeSpan Elapsed);

public sealed record ScanResult(
    IReadOnlyList<DuplicateGroup> Groups,
    long TotalFilesScanned,
    long TotalFoldersScanned,
    long TotalBytesScanned,
    long PotentialSavingsBytes,
    TimeSpan Elapsed,
    int ErrorsSkipped);
