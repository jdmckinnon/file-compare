namespace FileCompare.Core.Models;

public enum ComparisonMode
{
    /// <summary>
    /// Finds byte-for-byte identical files regardless of file name.
    /// </summary>
    ExactContent = 0,

    /// <summary>
    /// Finds byte-for-byte identical files that also share the same file name.
    /// </summary>
    ExactContentAndName = 1,

    /// <summary>
    /// Finds exact duplicates plus image/video near-duplicates via embedded metadata (EXIF, dimensions, duration, codec).
    /// </summary>
    MetadataAndMedia = 2
}

public sealed class ScanOptions
{
    public IReadOnlyList<string> RootPaths { get; init; } = Array.Empty<string>();

    public IReadOnlySet<string> ExcludedFolderNames { get; init; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "$RECYCLE.BIN",
        "System Volume Information",
        ".git",
        "node_modules",
        "__pycache__"
    };

    public ComparisonMode Mode { get; init; } = ComparisonMode.MetadataAndMedia;
    public bool IncludeZeroByteFiles { get; init; } = false;
    public bool FollowReparsePoints { get; init; } = false;
    public bool UseCache { get; init; } = true;
    public int? MaxDegreeOfParallelism { get; init; }
    public long MinimumFileSizeBytes { get; init; } = 1;
}
