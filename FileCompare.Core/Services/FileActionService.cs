using Microsoft.VisualBasic.FileIO;
using FileCompare.Core.Models;

namespace FileCompare.Core.Services;

public enum KeepRule
{
    OldestCreationDate = 0,
    NewestModifiedDate = 1,
    ShortestPath = 2
}

public static class FileActionService
{
    public static void ApplyKeepRule(IEnumerable<DuplicateGroup> groups, KeepRule rule)
    {
        foreach (var group in groups)
        {
            if (group.Items.Count <= 1)
            {
                continue;
            }

            DuplicateFileItem keep = rule switch
            {
                KeepRule.OldestCreationDate => group.Items
                    .OrderBy(i => i.LastWriteTimeUtc)
                    .ThenBy(i => i.CreationTimeUtc)
                    .ThenBy(i => i.FullPath.Length)
                    .First(),
                KeepRule.NewestModifiedDate => group.Items
                    .OrderByDescending(i => i.LastWriteTimeUtc)
                    .ThenByDescending(i => i.CreationTimeUtc)
                    .ThenBy(i => i.FullPath.Length)
                    .First(),
                KeepRule.ShortestPath => group.Items
                    .OrderBy(i => i.DirectoryPath.Length)
                    .ThenBy(i => i.FileName.Length)
                    .ThenBy(i => i.FileName, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(i => i.CreationTimeUtc)
                    .First(),
                _ => group.Items[0]
            };

            foreach (var item in group.Items)
            {
                item.IsSelected = !ReferenceEquals(item, keep);
            }
        }
    }

    public static (int DeletedCount, int FailedCount, long BytesReclaimed) MoveSelectedToRecycleBin(IEnumerable<DuplicateFileItem> selectedItems)
    {
        int deleted = 0;
        int failed = 0;
        long reclaimed = 0;

        foreach (var item in selectedItems)
        {
            try
            {
                if (File.Exists(item.FullPath))
                {
                    FileSystem.DeleteFile(item.FullPath, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
                    deleted++;
                    reclaimed += item.SizeBytes;
                }
            }
            catch
            {
                failed++;
            }
        }

        return (deleted, failed, reclaimed);
    }
}
