using FileCompare.Core.Models;
using MetadataExtractor;
using MetadataExtractor.Formats.Exif;
using MetadataExtractor.Formats.Jpeg;
using MetadataExtractor.Formats.Png;
using MetadataExtractor.Formats.WebP;

namespace FileCompare.Core.Services;

/// <summary>
/// Extracts normalized metadata for image and video files to support display
/// and near-duplicate detection when tags or file names differ.
/// </summary>
public static class MediaMetadataExtractor
{
    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".heic", ".heif", ".webp", ".tif", ".tiff", ".bmp", ".gif", ".raw", ".cr2", ".nef", ".arw", ".dng"
    };

    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mov", ".mp4", ".m4v", ".mpg", ".mpeg", ".avi", ".mkv", ".wmv", ".mts", ".m2ts", ".3gp", ".webm"
    };

    public static MediaKind ClassifyExtension(string fileName)
    {
        var ext = Path.GetExtension(fileName);
        if (string.IsNullOrEmpty(ext))
        {
            return MediaKind.Other;
        }
        if (ImageExtensions.Contains(ext))
        {
            return MediaKind.Image;
        }
        if (VideoExtensions.Contains(ext))
        {
            return MediaKind.Video;
        }
        return MediaKind.Other;
    }

    public static MediaMetadata? TryExtract(string filePath)
    {
        var kind = ClassifyExtension(filePath);
        return kind switch
        {
            MediaKind.Image => TryExtractImage(filePath),
            MediaKind.Video => TryExtractVideo(filePath),
            _ => null
        };
    }

    private static MediaMetadata? TryExtractImage(string filePath)
    {
        try
        {
            var directories = ImageMetadataReader.ReadMetadata(filePath);
            int? width = null;
            int? height = null;
            DateTime? dateTakenUtc = null;
            string? cameraModel = null;

            var exifSubIfd = directories.OfType<ExifSubIfdDirectory>().FirstOrDefault();
            if (exifSubIfd is not null)
            {
                if (exifSubIfd.TryGetDateTime(ExifDirectoryBase.TagDateTimeOriginal, out var dt))
                {
                    dateTakenUtc = DateTime.SpecifyKind(dt, DateTimeKind.Utc);
                }
                if (exifSubIfd.TryGetInt32(ExifDirectoryBase.TagExifImageWidth, out int w) && w > 0)
                {
                    width = w;
                }
                if (exifSubIfd.TryGetInt32(ExifDirectoryBase.TagExifImageHeight, out int h) && h > 0)
                {
                    height = h;
                }
            }

            var exifIfd0 = directories.OfType<ExifIfd0Directory>().FirstOrDefault();
            if (exifIfd0 is not null)
            {
                var make = exifIfd0.GetDescription(ExifDirectoryBase.TagMake)?.Trim();
                var model = exifIfd0.GetDescription(ExifDirectoryBase.TagModel)?.Trim();
                cameraModel = string.Join(" ", new[] { make, model }.Where(s => !string.IsNullOrWhiteSpace(s)));
                if (string.IsNullOrWhiteSpace(cameraModel))
                {
                    cameraModel = null;
                }
            }

            if (!width.HasValue || !height.HasValue)
            {
                var jpeg = directories.OfType<JpegDirectory>().FirstOrDefault();
                if (jpeg is not null)
                {
                    if (jpeg.TryGetInt32(JpegDirectory.TagImageWidth, out int w) && w > 0) width = w;
                    if (jpeg.TryGetInt32(JpegDirectory.TagImageHeight, out int h) && h > 0) height = h;
                }
            }

            if (!width.HasValue || !height.HasValue)
            {
                var png = directories.OfType<PngDirectory>().FirstOrDefault();
                if (png is not null)
                {
                    if (png.TryGetInt32(PngDirectory.TagImageWidth, out int w) && w > 0) width = w;
                    if (png.TryGetInt32(PngDirectory.TagImageHeight, out int h) && h > 0) height = h;
                }
            }

            if (!width.HasValue || !height.HasValue)
            {
                var webp = directories.OfType<WebPDirectory>().FirstOrDefault();
                if (webp is not null)
                {
                    if (webp.TryGetInt32(WebPDirectory.TagImageWidth, out int w) && w > 0) width = w;
                    if (webp.TryGetInt32(WebPDirectory.TagImageHeight, out int h) && h > 0) height = h;
                }
            }

            string? signature = null;
            if (width.HasValue && height.HasValue && dateTakenUtc.HasValue)
            {
                signature = $"IMG|{width}x{height}|{dateTakenUtc.Value:yyyyMMddHHmmss}|{cameraModel ?? string.Empty}";
            }

            return new MediaMetadata
            {
                Kind = MediaKind.Image,
                Width = width,
                Height = height,
                DateTakenUtc = dateTakenUtc,
                CameraModel = cameraModel,
                NormalizedSignature = signature
            };
        }
        catch
        {
            return null;
        }
    }

    private static MediaMetadata? TryExtractVideo(string filePath)
    {
        try
        {
            using var file = TagLib.File.Create(filePath);
            int width = file.Properties.VideoWidth;
            int height = file.Properties.VideoHeight;
            var duration = file.Properties.Duration;
            var codec = file.Properties.Codecs
                .FirstOrDefault(c => c is TagLib.IVideoCodec)?
                .Description;

            int? w = width > 0 ? width : null;
            int? h = height > 0 ? height : null;
            TimeSpan? dur = duration.TotalSeconds >= 1 ? duration : null;

            string? signature = null;
            if (w.HasValue && h.HasValue && dur.HasValue)
            {
                long roundedSeconds = (long)Math.Round(dur.Value.TotalSeconds);
                signature = $"VID|{w}x{h}|{roundedSeconds}s|{codec ?? string.Empty}";
            }

            return new MediaMetadata
            {
                Kind = MediaKind.Video,
                Width = w,
                Height = h,
                Duration = dur,
                Codec = string.IsNullOrWhiteSpace(codec) ? null : codec.Trim(),
                NormalizedSignature = signature
            };
        }
        catch
        {
            return null;
        }
    }
}
