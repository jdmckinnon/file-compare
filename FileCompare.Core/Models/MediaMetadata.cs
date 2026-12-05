namespace FileCompare.Core.Models;

public enum MediaKind
{
    Other = 0,
    Image = 1,
    Video = 2
}

public sealed class MediaMetadata
{
    public MediaKind Kind { get; init; }
    public int? Width { get; init; }
    public int? Height { get; init; }
    public DateTime? DateTakenUtc { get; init; }
    public string? CameraModel { get; init; }
    public TimeSpan? Duration { get; init; }
    public string? Codec { get; init; }

    /// <summary>
    /// Normalized signature used to group media files that may have different file names
    /// or slightly modified container/tag headers.
    /// </summary>
    public string? NormalizedSignature { get; init; }

    public string Summary
    {
        get
        {
            var parts = new List<string>();
            if (Width.HasValue && Height.HasValue)
            {
                parts.Add($"{Width}×{Height}");
            }
            if (DateTakenUtc.HasValue)
            {
                parts.Add(DateTakenUtc.Value.ToString("yyyy-MM-dd HH:mm:ss"));
            }
            if (!string.IsNullOrWhiteSpace(CameraModel))
            {
                parts.Add(CameraModel);
            }
            if (Duration.HasValue)
            {
                parts.Add(Duration.Value.ToString(@"hh\:mm\:ss"));
            }
            if (!string.IsNullOrWhiteSpace(Codec))
            {
                parts.Add(Codec);
            }
            return parts.Count > 0 ? string.Join(" • ", parts) : "—";
        }
    }
}
