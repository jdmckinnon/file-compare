namespace FileCompare.Core.Models;

public enum DuplicateMatchType
{
    ExactContentAndName = 0,
    ExactContentDifferentName = 1,
    MediaMetadataMatch = 2
}

public sealed class DuplicateFileItem
{
    public required string FullPath { get; init; }
    public required string FileName { get; init; }
    public required string DirectoryPath { get; init; }
    public required long SizeBytes { get; init; }
    public required DateTime LastWriteTimeUtc { get; init; }
    public required DateTime CreationTimeUtc { get; init; }
    public string? FullHashHex { get; init; }
    public MediaMetadata? Metadata { get; init; }
    public bool IsSelected { get; set; }
}

public sealed class DuplicateGroup
{
    public required int GroupId { get; init; }
    public required DuplicateMatchType MatchType { get; init; }
    public required string MatchReason { get; init; }
    public required IReadOnlyList<DuplicateFileItem> Items { get; init; }

    public long FileSizeBytes => Items.Count > 0 ? Items[0].SizeBytes : 0;
    public long WastedBytes => Items.Count > 1 ? Items.Skip(1).Sum(i => i.SizeBytes) : 0;
}
