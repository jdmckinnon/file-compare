using FileCompare.Core.Models;
using FileCompare.Core.Services;
using Xunit;

namespace FileCompare.Tests;

public sealed class DuplicateScannerTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly string _cachePath;

    public DuplicateScannerTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "FileCompareTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
        _cachePath = Path.Combine(_tempRoot, "test_cache.db");
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch
        {
            // Best-effort cleanup
        }
    }

    [Fact]
    public async Task ScanAsync_DetectsRenamedExactDuplicates()
    {
        var scanDir = Path.Combine(_tempRoot, "renamed");
        Directory.CreateDirectory(scanDir);
        var subDir = Path.Combine(scanDir, "Nested");
        Directory.CreateDirectory(subDir);

        byte[] content = new byte[64 * 1024];
        new Random(42).NextBytes(content);

        var file1 = Path.Combine(scanDir, "IMG_1001.bin");
        var file2 = Path.Combine(subDir, "Vacation_Photo_Renamed.bin");
        await File.WriteAllBytesAsync(file1, content);
        await File.WriteAllBytesAsync(file2, content);

        var scanner = new DuplicateScanner(_cachePath);
        var result = await scanner.ScanAsync(new ScanOptions
        {
            RootPaths = [scanDir],
            Mode = ComparisonMode.ExactContent,
            UseCache = true
        });

        Assert.Single(result.Groups);
        Assert.Equal(DuplicateMatchType.ExactContentDifferentName, result.Groups[0].MatchType);
        Assert.Equal(2, result.Groups[0].Items.Count);
        Assert.Equal(content.Length, result.PotentialSavingsBytes);
    }

    [Fact]
    public async Task ScanAsync_ExactContentAndName_IgnoresDifferentNames()
    {
        var scanDir = Path.Combine(_tempRoot, "name_strict");
        Directory.CreateDirectory(scanDir);

        byte[] content = "hello duplicate world"u8.ToArray();
        await File.WriteAllBytesAsync(Path.Combine(scanDir, "alpha.txt"), content);
        await File.WriteAllBytesAsync(Path.Combine(scanDir, "beta.txt"), content);

        var scanner = new DuplicateScanner(_cachePath);
        var result = await scanner.ScanAsync(new ScanOptions
        {
            RootPaths = [scanDir],
            Mode = ComparisonMode.ExactContentAndName,
            UseCache = false
        });

        Assert.Empty(result.Groups);
    }

    [Fact]
    public async Task ScanAsync_SameSizeDifferentMiddleBytes_NotReportedAsDuplicate()
    {
        var scanDir = Path.Combine(_tempRoot, "same_size");
        Directory.CreateDirectory(scanDir);

        byte[] a = new byte[128 * 1024];
        byte[] b = new byte[128 * 1024];
        new Random(7).NextBytes(a);
        Array.Copy(a, b, a.Length);
        b[64 * 1024] ^= 0xFF; // Flip 1 byte in the middle

        await File.WriteAllBytesAsync(Path.Combine(scanDir, "a.dat"), a);
        await File.WriteAllBytesAsync(Path.Combine(scanDir, "b.dat"), b);

        var scanner = new DuplicateScanner(_cachePath);
        var result = await scanner.ScanAsync(new ScanOptions
        {
            RootPaths = [scanDir],
            Mode = ComparisonMode.ExactContent,
            UseCache = false
        });

        Assert.Empty(result.Groups);
    }

    [Fact]
    public async Task ScanAsync_Handles6000FoldersScale()
    {
        var scaleDir = Path.Combine(_tempRoot, "scale_6000");
        Directory.CreateDirectory(scaleDir);

        // Create 6,000 folders (60 parent folders x 100 subfolders) with files + 1 duplicate pair
        for (int p = 0; p < 60; p++)
        {
            var parent = Path.Combine(scaleDir, $"P_{p:D2}");
            Directory.CreateDirectory(parent);
            for (int c = 0; c < 100; c++)
            {
                Directory.CreateDirectory(Path.Combine(parent, $"C_{c:D2}"));
            }
        }

        await File.WriteAllTextAsync(Path.Combine(scaleDir, "P_00", "C_00", "dup1.txt"), "duplicate-payload-6000");
        await File.WriteAllTextAsync(Path.Combine(scaleDir, "P_59", "C_99", "dup2.txt"), "duplicate-payload-6000");
        await File.WriteAllTextAsync(Path.Combine(scaleDir, "P_30", "C_50", "unique.txt"), "unique-payload");

        var scanner = new DuplicateScanner(_cachePath);
        var result = await scanner.ScanAsync(new ScanOptions
        {
            RootPaths = [scaleDir],
            Mode = ComparisonMode.ExactContent,
            UseCache = true
        });

        Assert.True(result.TotalFoldersScanned >= 6061);
        Assert.Equal(3, result.TotalFilesScanned);
        Assert.Single(result.Groups);
    }

    [Fact]
    public void ApplyKeepRule_SelectsAllExceptKeptItem()
    {
        var items = new List<DuplicateFileItem>
        {
            new()
            {
                FullPath = @"C:\A\LongerFolderName\file.jpg",
                FileName = "file.jpg",
                DirectoryPath = @"C:\A\LongerFolderName",
                SizeBytes = 1000,
                CreationTimeUtc = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                LastWriteTimeUtc = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc)
            },
            new()
            {
                FullPath = @"C:\B\file.jpg",
                FileName = "file.jpg",
                DirectoryPath = @"C:\B",
                SizeBytes = 1000,
                CreationTimeUtc = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                LastWriteTimeUtc = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc)
            }
        };

        var group = new DuplicateGroup
        {
            GroupId = 1,
            MatchType = DuplicateMatchType.ExactContentAndName,
            MatchReason = "Test",
            Items = items
        };

        FileActionService.ApplyKeepRule([group], KeepRule.ShortestPath);

        Assert.True(items[0].IsSelected);
        Assert.False(items[1].IsSelected);
    }

    [Fact]
    public void ApplyKeepRule_ShortestPath_SameFolder_KeepsShortestFileName()
    {
        var items = new List<DuplicateFileItem>
        {
            new()
            {
                FullPath = @"C:\Photos\IMG_1234_copy_long_name.jpg",
                FileName = "IMG_1234_copy_long_name.jpg",
                DirectoryPath = @"C:\Photos",
                SizeBytes = 1000,
                CreationTimeUtc = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                LastWriteTimeUtc = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc)
            },
            new()
            {
                FullPath = @"C:\Photos\IMG.jpg",
                FileName = "IMG.jpg",
                DirectoryPath = @"C:\Photos",
                SizeBytes = 1000,
                CreationTimeUtc = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                LastWriteTimeUtc = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc)
            }
        };

        var group = new DuplicateGroup
        {
            GroupId = 1,
            MatchType = DuplicateMatchType.ExactContentDifferentName,
            MatchReason = "Test",
            Items = items
        };

        FileActionService.ApplyKeepRule([group], KeepRule.ShortestPath);

        Assert.True(items[0].IsSelected);
        Assert.False(items[1].IsSelected);
    }

    [Fact]
    public void ApplyKeepRule_OldestAndNewest_SelectOppositeFiles()
    {
        var older = new DuplicateFileItem
        {
            FullPath = @"C:\Photos\older.jpg",
            FileName = "older.jpg",
            DirectoryPath = @"C:\Photos",
            SizeBytes = 1000,
            CreationTimeUtc = new DateTime(2022, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            LastWriteTimeUtc = new DateTime(2022, 1, 1, 0, 0, 0, DateTimeKind.Utc)
        };
        var newer = new DuplicateFileItem
        {
            FullPath = @"C:\Photos\newer.jpg",
            FileName = "newer.jpg",
            DirectoryPath = @"C:\Photos",
            SizeBytes = 1000,
            CreationTimeUtc = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            LastWriteTimeUtc = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc)
        };

        var group = new DuplicateGroup
        {
            GroupId = 1,
            MatchType = DuplicateMatchType.ExactContentDifferentName,
            MatchReason = "Test",
            Items = [older, newer]
        };

        FileActionService.ApplyKeepRule([group], KeepRule.OldestCreationDate);
        Assert.False(older.IsSelected); // kept
        Assert.True(newer.IsSelected);  // marked for removal

        FileActionService.ApplyKeepRule([group], KeepRule.NewestModifiedDate);
        Assert.True(older.IsSelected);  // marked for removal
        Assert.False(newer.IsSelected); // kept
    }

    [Fact]
    public async Task ScanAsync_PauseAndResume_CompletesCleanly()
    {
        var scanDir = Path.Combine(_tempRoot, "pause_resume");
        Directory.CreateDirectory(scanDir);
        await File.WriteAllTextAsync(Path.Combine(scanDir, "a.txt"), "pause-test");
        await File.WriteAllTextAsync(Path.Combine(scanDir, "b.txt"), "pause-test");

        using var pause = new ScanPauseController();
        pause.Pause();

        var scanner = new DuplicateScanner(_cachePath);
        var scanTask = scanner.ScanAsync(
            new ScanOptions { RootPaths = [scanDir], Mode = ComparisonMode.ExactContent, UseCache = false },
            pauseController: pause);

        await Task.Delay(100);
        Assert.False(scanTask.IsCompleted);

        pause.Resume();
        var result = await scanTask;
        Assert.Single(result.Groups);
    }
}
