using System.Buffers;
using System.IO.Hashing;
using Blake3;

namespace FileCompare.Core.Services;

/// <summary>
/// Provides multi-stage file hashing:
/// Stage 2: XxHash64 over head, middle, and tail 16 KB slices.
/// Stage 3: Full-file BLAKE3 hash using pooled buffers.
/// </summary>
public static class FileHasher
{
    private const int SliceBytes = 16 * 1024;
    private const int FullBufferBytes = 256 * 1024;

    public static ulong ComputePartialHash(string path, long fileSize)
    {
        var hasher = new XxHash64();
        byte[] buffer = ArrayPool<byte>.Shared.Rent(SliceBytes);

        try
        {
            using var fs = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete,
                SliceBytes,
                FileOptions.RandomAccess);

            if (fileSize <= SliceBytes * 3L)
            {
                int read;
                while ((read = fs.Read(buffer, 0, SliceBytes)) > 0)
                {
                    hasher.Append(buffer.AsSpan(0, read));
                }
            }
            else
            {
                // Head
                ReadExactSlice(fs, buffer, SliceBytes, hasher);

                // Middle
                fs.Seek((fileSize - SliceBytes) / 2, SeekOrigin.Begin);
                ReadExactSlice(fs, buffer, SliceBytes, hasher);

                // Tail
                fs.Seek(fileSize - SliceBytes, SeekOrigin.Begin);
                ReadExactSlice(fs, buffer, SliceBytes, hasher);
            }

            return hasher.GetCurrentHashAsUInt64();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    public static string ComputeFullHashHex(string path, CancellationToken cancellationToken)
    {
        using var hasher = Hasher.New();
        byte[] buffer = ArrayPool<byte>.Shared.Rent(FullBufferBytes);

        try
        {
            using var fs = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete,
                FullBufferBytes,
                FileOptions.SequentialScan);

            int read;
            while ((read = fs.Read(buffer, 0, FullBufferBytes)) > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                hasher.Update(buffer.AsSpan(0, read));
            }

            return hasher.Finalize().ToString();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    public static int SuggestParallelism(IReadOnlyList<string> rootPaths)
    {
        try
        {
            foreach (var root in rootPaths)
            {
                var rootDrive = Path.GetPathRoot(root);
                if (!string.IsNullOrEmpty(rootDrive))
                {
                    var driveInfo = new DriveInfo(rootDrive);
                    if (driveInfo.DriveType == DriveType.Network)
                    {
                        return 2;
                    }
                }
            }
        }
        catch
        {
            // Fall back to CPU-based default
        }

        return Math.Clamp(Environment.ProcessorCount / 2, 2, 8);
    }

    private static void ReadExactSlice(FileStream fs, byte[] buffer, int count, XxHash64 hasher)
    {
        int totalRead = 0;
        while (totalRead < count)
        {
            int read = fs.Read(buffer, totalRead, count - totalRead);
            if (read == 0)
            {
                break;
            }
            totalRead += read;
        }
        if (totalRead > 0)
        {
            hasher.Append(buffer.AsSpan(0, totalRead));
        }
    }
}
