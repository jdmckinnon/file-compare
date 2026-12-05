using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FileCompare.Core.Models;
using FileCompare.Core.Services;
using Microsoft.Win32;

namespace FileCompare.UI.ViewModels;

public sealed partial class DuplicateFileItemViewModel : ObservableObject
{
    public DuplicateFileItem Model { get; }

    public DuplicateFileItemViewModel(DuplicateFileItem model)
    {
        Model = model;
        _isSelected = model.IsSelected;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusBadgeText))]
    [NotifyPropertyChangedFor(nameof(StatusBadgeColor))]
    private bool _isSelected;

    [ObservableProperty]
    private bool _isInspected;

    public string StatusBadgeText => IsSelected ? "Will delete" : "Will keep";
    public string StatusBadgeColor => IsSelected ? "#C93C37" : "#238636";

    public event Action? SelectionChanged;

    partial void OnIsSelectedChanged(bool value)
    {
        Model.IsSelected = value;
        SelectionChanged?.Invoke();
    }

    public string FileName => Model.FileName;
    public string DirectoryPath => Model.DirectoryPath;
    public string FullPath => Model.FullPath;
    public string SizeFormatted => FormatBytes(Model.SizeBytes);
    public string ModifiedFormatted => Model.LastWriteTimeUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
    public string MetadataSummary => Model.Metadata?.Summary ?? "—";
    public string HashPreview => string.IsNullOrEmpty(Model.FullHashHex) ? "—" : Model.FullHashHex[..Math.Min(16, Model.FullHashHex.Length)] + "…";

    public static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double size = bytes;
        int unit = 0;
        while (size >= 1024 && unit < units.Length - 1)
        {
            size /= 1024;
            unit++;
        }
        return $"{size:0.##} {units[unit]}";
    }
}

public sealed partial class DuplicateGroupViewModel : ObservableObject
{
    public DuplicateGroup Model { get; }
    public ObservableCollection<DuplicateFileItemViewModel> Items { get; }

    public DuplicateGroupViewModel(DuplicateGroup model, Action? onItemSelectionChanged = null)
    {
        Model = model;
        Items = new ObservableCollection<DuplicateFileItemViewModel>(
            model.Items.Select(i =>
            {
                var vm = new DuplicateFileItemViewModel(i);
                if (onItemSelectionChanged is not null)
                {
                    vm.SelectionChanged += onItemSelectionChanged;
                }
                return vm;
            }));
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(InspectGroupButtonText))]
    private bool _isGroupInspected;

    public string InspectGroupButtonText => IsGroupInspected ? "Remove from Inspector" : "Inspect Group";
    public bool IsMediaMetadataMatch => Model.MatchType == DuplicateMatchType.MediaMetadataMatch;

    public string HeaderTitle => $"Group #{Model.GroupId} — {Items.Count} files ({DuplicateFileItemViewModel.FormatBytes(Model.FileSizeBytes)} each)";
    public string MatchBadge => Model.MatchType switch
    {
        DuplicateMatchType.ExactContentAndName => "EXACT + NAME",
        DuplicateMatchType.ExactContentDifferentName => "EXACT (RENAMED)",
        DuplicateMatchType.MediaMetadataMatch => "MEDIA METADATA",
        _ => "MATCH"
    };
    public string MatchBadgeColor => Model.MatchType switch
    {
        DuplicateMatchType.ExactContentAndName => "#238636",
        DuplicateMatchType.ExactContentDifferentName => "#1F6FEB",
        DuplicateMatchType.MediaMetadataMatch => "#8957E5",
        _ => "#2B4C7E"
    };
    public string MatchReason => Model.MatchReason;
    public string WastedFormatted => $"Reclaimable: {DuplicateFileItemViewModel.FormatBytes(Model.WastedBytes)}";
}

public sealed partial class InspectedItemViewModel : ObservableObject
{
    public DuplicateFileItemViewModel Item { get; }
    public BitmapImage? PreviewImage { get; }

    public InspectedItemViewModel(DuplicateFileItemViewModel item, BitmapImage? previewImage)
    {
        Item = item;
        PreviewImage = previewImage;
        CreatedFormatted = item.Model.CreationTimeUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
        ModifiedFormatted = item.Model.LastWriteTimeUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
        AccessedFormatted = ReadAccessedTime(item.FullPath);
    }

    [ObservableProperty]
    private bool _hasMetadataDifference;

    [ObservableProperty]
    private bool _hasSizeDifference;

    public string FileName => Item.FileName;
    public string FullPath => Item.FullPath;
    public string SizeFormatted => Item.SizeFormatted;
    public string MetadataSummary => Item.MetadataSummary;
    public string HashPreview => Item.HashPreview;
    public string CreatedFormatted { get; }
    public string ModifiedFormatted { get; }
    public string AccessedFormatted { get; }
    public bool HasPreviewImage => PreviewImage is not null;

    private static string ReadAccessedTime(string path)
    {
        try
        {
            return File.Exists(path)
                ? File.GetLastAccessTime(path).ToString("yyyy-MM-dd HH:mm:ss")
                : "—";
        }
        catch
        {
            return "—";
        }
    }
}

public sealed record FileAttributeEntry(string Name, string Value);

public sealed record ComparisonModeOption(ComparisonMode Mode, string DisplayName, string Description);

public sealed partial class MainViewModel : ObservableObject
{
    private const int MaxInspectedItems = 3;
    private CancellationTokenSource? _cts;
    private DuplicateGroupViewModel? _activeInspectedGroup;

    public ObservableCollection<DuplicateGroupViewModel> DuplicateGroups { get; } = [];
    public ICollectionView FilteredGroupsView { get; }
    public ObservableCollection<InspectedItemViewModel> InspectedItems { get; } = [];
    public ObservableCollection<FileAttributeEntry> InspectedAttributes { get; } = [];

    public event Action<DuplicateGroupViewModel>? ScrollToGroupRequested;

    [ObservableProperty]
    private DuplicateGroupViewModel? _selectedGroup;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ClearSelectedButtonText))]
    [NotifyPropertyChangedFor(nameof(HasSelectedFiles))]
    private int _selectedFileCount;

    public bool HasSelectedFiles => SelectedFileCount > 0;
    public string ClearSelectedButtonText => $"Clear Selected ({SelectedFileCount})";

    public IReadOnlyList<string> MatchFilterOptions { get; } =
    [
        "All Matches",
        "Exact",
        "Exact + Name",
        "Exact (Renamed)",
        "Media Metadata"
    ];

    public MainViewModel()
    {
        _selectedModeOption = AvailableModes[0];
        FilteredGroupsView = CollectionViewSource.GetDefaultView(DuplicateGroups);
        FilteredGroupsView.Filter = FilterGroup;
    }

    public bool HasInspectedItems => InspectedItems.Count > 0;
    public int InspectedColumns => Math.Max(1, InspectedItems.Count);
    public string InspectorHeaderText => $"File Inspector ({InspectedItems.Count}/{MaxInspectedItems})";

    public IReadOnlyList<ComparisonModeOption> AvailableModes { get; } =
    [
        new(ComparisonMode.MetadataAndMedia, "Metadata & Media",
            "Finds exact duplicates (even if renamed) plus image/video near-duplicates sharing embedded metadata."),
        new(ComparisonMode.ExactContent, "Exact Content",
            "Finds byte-for-byte identical files regardless of file name."),
        new(ComparisonMode.ExactContentAndName, "Exact Content & Name",
            "Finds byte-for-byte identical files that also share the same file name.")
    ];

    [ObservableProperty]
    private string _selectedFolder = string.Empty;

    [ObservableProperty]
    private ComparisonModeOption _selectedModeOption;

    [ObservableProperty]
    private bool _useCache = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ThemeToggleText))]
    [NotifyPropertyChangedFor(nameof(ThemeToggleIcon))]
    private bool _isDarkTheme = true;

    public string ThemeToggleText => IsDarkTheme ? "Light" : "Dark";
    public Wpf.Ui.Controls.SymbolRegular ThemeToggleIcon => IsDarkTheme
        ? Wpf.Ui.Controls.SymbolRegular.WeatherSunny24
        : Wpf.Ui.Controls.SymbolRegular.WeatherMoon24;

    [ObservableProperty]
    private string _filterText = string.Empty;

    partial void OnFilterTextChanged(string value) => FilteredGroupsView.Refresh();

    [ObservableProperty]
    private string _selectedMatchFilter = "All Matches";

    partial void OnSelectedMatchFilterChanged(string value) => FilteredGroupsView.Refresh();

    [ObservableProperty]
    private bool _isLightboxOpen;

    [ObservableProperty]
    private bool _isHelpOpen;

    [ObservableProperty]
    private bool _isAttributesOpen;

    [ObservableProperty]
    private string _attributesTitle = string.Empty;

    [ObservableProperty]
    private BitmapImage? _lightboxImage;

    [ObservableProperty]
    private string _lightboxTitle = string.Empty;

    [ObservableProperty]
    private double _lightboxZoom = 1.0;

    [RelayCommand]
    private void ToggleTheme()
    {
        IsDarkTheme = !IsDarkTheme;
        Wpf.Ui.Appearance.ApplicationThemeManager.Apply(
            IsDarkTheme
                ? Wpf.Ui.Appearance.ApplicationTheme.Dark
                : Wpf.Ui.Appearance.ApplicationTheme.Light);
    }

    [ObservableProperty]
    private bool _isScanning;

    [ObservableProperty]
    private string _statusText = "Select a folder to scan for duplicate files.";

    [ObservableProperty]
    private string _filesScannedText = "0";

    [ObservableProperty]
    private string _foldersScannedText = "0";

    [ObservableProperty]
    private string _groupsFoundText = "0";

    [ObservableProperty]
    private string _potentialSavingsText = "0 B";

    [ObservableProperty]
    private string _elapsedText = "00:00";

    [RelayCommand]
    private void BrowseFolder()
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Select Folder to Scan for Duplicates",
            Multiselect = false
        };
        if (dialog.ShowDialog() == true)
        {
            SelectedFolder = dialog.FolderName;
        }
    }

    [RelayCommand]
    private async Task StartScanAsync()
    {
        if (IsScanning)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(SelectedFolder) || !Directory.Exists(SelectedFolder))
        {
            MessageBox.Show("Please select an existing folder to scan.", "Invalid Folder",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        _cts = new CancellationTokenSource();
        IsScanning = true;
        DuplicateGroups.Clear();
        ClearInspector();
        StatusText = "Starting scan...";

        var options = new ScanOptions
        {
            RootPaths = [SelectedFolder],
            Mode = SelectedModeOption.Mode,
            UseCache = UseCache
        };

        var progress = new Progress<ScanProgress>(p =>
        {
            FilesScannedText = $"{p.FilesScanned:N0}";
            FoldersScannedText = $"{p.FoldersScanned:N0}";
            GroupsFoundText = $"{p.DuplicateGroupsFound:N0}";
            PotentialSavingsText = DuplicateFileItemViewModel.FormatBytes(p.PotentialSavingsBytes);
            ElapsedText = p.Elapsed.ToString(@"mm\:ss");
            StatusText = $"[{p.Stage}] {p.CurrentStatus}";
        });

        try
        {
            var scanner = new DuplicateScanner();
            var result = await scanner.ScanAsync(options, progress, _cts.Token);

            foreach (var group in result.Groups)
            {
                DuplicateGroups.Add(new DuplicateGroupViewModel(group, UpdateSelectedCount));
            }
            UpdateSelectedCount();

            FilesScannedText = $"{result.TotalFilesScanned:N0}";
            FoldersScannedText = $"{result.TotalFoldersScanned:N0}";
            GroupsFoundText = $"{result.Groups.Count:N0}";
            PotentialSavingsText = DuplicateFileItemViewModel.FormatBytes(result.PotentialSavingsBytes);
            ElapsedText = result.Elapsed.ToString(@"mm\:ss\.ff");
            StatusText = $"Completed: {result.Groups.Count:N0} duplicate groups found ({result.ErrorsSkipped} skipped).";
        }
        catch (OperationCanceledException)
        {
            StatusText = "Scan cancelled.";
        }
        catch (Exception ex)
        {
            StatusText = $"Error: {ex.Message}";
            MessageBox.Show(ex.Message, "Scan Error", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            IsScanning = false;
            _cts?.Dispose();
            _cts = null;
        }
    }

    [RelayCommand]
    private void CancelScan()
    {
        _cts?.Cancel();
        StatusText = "Cancelling...";
    }

    [RelayCommand]
    private void ApplyKeepRule(KeepRule rule)
    {
        var models = DuplicateGroups.Select(g => g.Model).ToList();
        FileActionService.ApplyKeepRule(models, rule);
        foreach (var groupVm in DuplicateGroups)
        {
            foreach (var itemVm in groupVm.Items)
            {
                itemVm.IsSelected = itemVm.Model.IsSelected;
            }
        }
        UpdateSelectedCount();
    }

    [RelayCommand]
    private void ClearSelected()
    {
        foreach (var groupVm in DuplicateGroups)
        {
            foreach (var itemVm in groupVm.Items)
            {
                itemVm.IsSelected = false;
            }
        }
        UpdateSelectedCount();
    }

    private void UpdateSelectedCount()
    {
        SelectedFileCount = DuplicateGroups.Sum(g => g.Items.Count(i => i.IsSelected));
    }

    [RelayCommand]
    private void MoveSelectedToRecycleBin()
    {
        var selected = DuplicateGroups
            .SelectMany(g => g.Items)
            .Where(i => i.IsSelected)
            .ToList();

        if (selected.Count == 0)
        {
            MessageBox.Show("No files are selected for removal.", "Nothing Selected",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        long totalBytes = selected.Sum(i => i.Model.SizeBytes);
        var confirm = MessageBox.Show(
            $"Move {selected.Count:N0} selected file(s) ({DuplicateFileItemViewModel.FormatBytes(totalBytes)}) to the Windows Recycle Bin?",
            "Confirm Recycle Bin",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (confirm != MessageBoxResult.Yes)
        {
            return;
        }

        var (deleted, failed, reclaimed) = FileActionService.MoveSelectedToRecycleBin(selected.Select(s => s.Model));
        foreach (var slot in InspectedItems.ToList())
        {
            if (!File.Exists(slot.FullPath))
            {
                RemoveInspectedItem(slot);
            }
        }
        foreach (var groupVm in DuplicateGroups.ToList())
        {
            for (int i = groupVm.Items.Count - 1; i >= 0; i--)
            {
                if (groupVm.Items[i].IsSelected && !File.Exists(groupVm.Items[i].FullPath))
                {
                    groupVm.Items.RemoveAt(i);
                }
            }
            if (groupVm.Items.Count <= 1)
            {
                DuplicateGroups.Remove(groupVm);
            }
        }

        StatusText = $"Moved {deleted:N0} file(s) to Recycle Bin ({DuplicateFileItemViewModel.FormatBytes(reclaimed)} reclaimed, {failed} failed).";
        UpdateSelectedCount();
    }

    [RelayCommand]
    private void OpenContainingFolder(DuplicateFileItemViewModel? item)
    {
        if (item is null || !File.Exists(item.FullPath))
        {
            return;
        }

        Process.Start(new ProcessStartInfo
        {
            FileName = "explorer.exe",
            Arguments = $"/select,\"{item.FullPath}\"",
            UseShellExecute = true
        });
    }

    public void ToggleInspectFile(DuplicateFileItemViewModel item)
    {
        var existing = InspectedItems.FirstOrDefault(s => ReferenceEquals(s.Item, item));
        if (existing is not null)
        {
            RemoveInspectedItem(existing);
            return;
        }

        if (InspectedItems.Count >= MaxInspectedItems)
        {
            var oldest = InspectedItems[0];
            oldest.Item.IsInspected = false;
            InspectedItems.RemoveAt(0);
        }

        item.IsInspected = true;
        InspectedItems.Add(new InspectedItemViewModel(item, LoadPreview(item)));
        RefreshInspectorDiffs();
        RefreshGroupInspectedStates();
        SelectedGroup = targetGroup;
        ScrollToGroupRequested?.Invoke(targetGroup);
        OnPropertyChanged(nameof(HasInspectedItems));
        OnPropertyChanged(nameof(InspectedColumns));
        OnPropertyChanged(nameof(InspectorHeaderText));
    }

    [RelayCommand]
    private void OpenAttributes(InspectedItemViewModel? slot)
    {
        if (slot is null)
        {
            return;
        }

        InspectedAttributes.Clear();
        AttributesTitle = $"File Attributes — {slot.FileName}";
        var model = slot.Item.Model;

        InspectedAttributes.Add(new("File Name", model.FileName));
        InspectedAttributes.Add(new("Full Path", model.FullPath));
        InspectedAttributes.Add(new("Directory", model.DirectoryPath));
        InspectedAttributes.Add(new("Extension", Path.GetExtension(model.FileName)));
        InspectedAttributes.Add(new("Size", $"{slot.SizeFormatted} ({model.SizeBytes:N0} bytes)"));
        InspectedAttributes.Add(new("Created", slot.CreatedFormatted));
        InspectedAttributes.Add(new("Modified", slot.ModifiedFormatted));
        InspectedAttributes.Add(new("Accessed", slot.AccessedFormatted));
        InspectedAttributes.Add(new("BLAKE3 Hash", model.FullHashHex ?? "—"));

        try
        {
            if (File.Exists(model.FullPath))
            {
                var info = new FileInfo(model.FullPath);
                InspectedAttributes.Add(new("File Attributes", info.Attributes.ToString()));
                InspectedAttributes.Add(new("Read-Only", info.IsReadOnly ? "Yes" : "No"));
            }
        }
        catch
        {
            // Ignore attribute read errors
        }

        if (model.Metadata is { } meta)
        {
            InspectedAttributes.Add(new("Media Kind", meta.Kind.ToString()));
            if (meta.Width.HasValue && meta.Height.HasValue)
                InspectedAttributes.Add(new("Dimensions", $"{meta.Width} × {meta.Height}"));
            if (meta.DateTakenUtc.HasValue)
                InspectedAttributes.Add(new("Date Taken (UTC)", meta.DateTakenUtc.Value.ToString("yyyy-MM-dd HH:mm:ss")));
            if (!string.IsNullOrWhiteSpace(meta.CameraModel))
                InspectedAttributes.Add(new("Camera Model", meta.CameraModel));
            if (meta.Duration.HasValue)
                InspectedAttributes.Add(new("Duration", meta.Duration.Value.ToString(@"hh\:mm\:ss\.fff")));
            if (!string.IsNullOrWhiteSpace(meta.Codec))
                InspectedAttributes.Add(new("Codec", meta.Codec));
        }

        IsAttributesOpen = true;
    }

    [RelayCommand]
    private void CloseAttributes() => IsAttributesOpen = false;

    [RelayCommand]
    private void ToggleInspectGroup(DuplicateGroupViewModel? group)
    {
        if (group is null || group.Items.Count == 0)
        {
            return;
        }

        if (group.IsGroupInspected)
        {
            var groupItemSet = new HashSet<DuplicateFileItemViewModel>(group.Items);
            foreach (var slot in InspectedItems.Where(s => groupItemSet.Contains(s.Item)).ToList())
            {
                slot.Item.IsInspected = false;
                InspectedItems.Remove(slot);
            }
            if (ReferenceEquals(_activeInspectedGroup, group))
            {
                _activeInspectedGroup = null;
            }
        }
        else
        {
            ClearInspector();
            _activeInspectedGroup = group;
            foreach (var item in group.Items.Take(MaxInspectedItems))
            {
                item.IsInspected = true;
                InspectedItems.Add(new InspectedItemViewModel(item, LoadPreview(item)));
            }
        }

        RefreshInspectorDiffs();
        RefreshGroupInspectedStates();
        SelectedGroup = targetGroup;
        ScrollToGroupRequested?.Invoke(targetGroup);
        OnPropertyChanged(nameof(HasInspectedItems));
        OnPropertyChanged(nameof(InspectedColumns));
        OnPropertyChanged(nameof(InspectorHeaderText));
    }

    [RelayCommand]
    private void OpenAttributes(InspectedItemViewModel? slot)
    {
        if (slot is null)
        {
            return;
        }

        InspectedAttributes.Clear();
        AttributesTitle = $"File Attributes — {slot.FileName}";
        var model = slot.Item.Model;

        InspectedAttributes.Add(new("File Name", model.FileName));
        InspectedAttributes.Add(new("Full Path", model.FullPath));
        InspectedAttributes.Add(new("Directory", model.DirectoryPath));
        InspectedAttributes.Add(new("Extension", Path.GetExtension(model.FileName)));
        InspectedAttributes.Add(new("Size", $"{slot.SizeFormatted} ({model.SizeBytes:N0} bytes)"));
        InspectedAttributes.Add(new("Created", slot.CreatedFormatted));
        InspectedAttributes.Add(new("Modified", slot.ModifiedFormatted));
        InspectedAttributes.Add(new("Accessed", slot.AccessedFormatted));
        InspectedAttributes.Add(new("BLAKE3 Hash", model.FullHashHex ?? "—"));

        try
        {
            if (File.Exists(model.FullPath))
            {
                var info = new FileInfo(model.FullPath);
                InspectedAttributes.Add(new("File Attributes", info.Attributes.ToString()));
                InspectedAttributes.Add(new("Read-Only", info.IsReadOnly ? "Yes" : "No"));
            }
        }
        catch
        {
            // Ignore attribute read errors
        }

        if (model.Metadata is { } meta)
        {
            InspectedAttributes.Add(new("Media Kind", meta.Kind.ToString()));
            if (meta.Width.HasValue && meta.Height.HasValue)
                InspectedAttributes.Add(new("Dimensions", $"{meta.Width} × {meta.Height}"));
            if (meta.DateTakenUtc.HasValue)
                InspectedAttributes.Add(new("Date Taken (UTC)", meta.DateTakenUtc.Value.ToString("yyyy-MM-dd HH:mm:ss")));
            if (!string.IsNullOrWhiteSpace(meta.CameraModel))
                InspectedAttributes.Add(new("Camera Model", meta.CameraModel));
            if (meta.Duration.HasValue)
                InspectedAttributes.Add(new("Duration", meta.Duration.Value.ToString(@"hh\:mm\:ss\.fff")));
            if (!string.IsNullOrWhiteSpace(meta.Codec))
                InspectedAttributes.Add(new("Codec", meta.Codec));
        }

        IsAttributesOpen = true;
    }

    [RelayCommand]
    private void CloseAttributes() => IsAttributesOpen = false;

    [RelayCommand]
    private void InspectPreviousGroup()
    {
        StepInspectedGroup(-1);
    }

    [RelayCommand]
    private void InspectNextGroup()
    {
        StepInspectedGroup(1);
    }

    private void StepInspectedGroup(int delta)
    {
        var visibleGroups = FilteredGroupsView.Cast<DuplicateGroupViewModel>().ToList();
        if (visibleGroups.Count == 0)
        {
            return;
        }

        var current = _activeInspectedGroup;
        if (current is null && InspectedItems.Count > 0)
        {
            var firstItem = InspectedItems[0].Item;
            current = visibleGroups.FirstOrDefault(g => g.Items.Contains(firstItem));
        }

        int currentIndex = current is not null ? visibleGroups.IndexOf(current) : (delta > 0 ? -1 : 0);
        int targetIndex = (currentIndex + delta + visibleGroups.Count) % visibleGroups.Count;

        var targetGroup = visibleGroups[targetIndex];
        ClearInspector();
        _activeInspectedGroup = targetGroup;
        foreach (var item in targetGroup.Items.Take(MaxInspectedItems))
        {
            item.IsInspected = true;
            InspectedItems.Add(new InspectedItemViewModel(item, LoadPreview(item)));
        }

        RefreshInspectorDiffs();
        RefreshGroupInspectedStates();
        SelectedGroup = targetGroup;
        ScrollToGroupRequested?.Invoke(targetGroup);
        OnPropertyChanged(nameof(HasInspectedItems));
        OnPropertyChanged(nameof(InspectedColumns));
        OnPropertyChanged(nameof(InspectorHeaderText));
    }

    [RelayCommand]
    private void OpenAttributes(InspectedItemViewModel? slot)
    {
        if (slot is null)
        {
            return;
        }

        InspectedAttributes.Clear();
        AttributesTitle = $"File Attributes — {slot.FileName}";
        var model = slot.Item.Model;

        InspectedAttributes.Add(new("File Name", model.FileName));
        InspectedAttributes.Add(new("Full Path", model.FullPath));
        InspectedAttributes.Add(new("Directory", model.DirectoryPath));
        InspectedAttributes.Add(new("Extension", Path.GetExtension(model.FileName)));
        InspectedAttributes.Add(new("Size", $"{slot.SizeFormatted} ({model.SizeBytes:N0} bytes)"));
        InspectedAttributes.Add(new("Created", slot.CreatedFormatted));
        InspectedAttributes.Add(new("Modified", slot.ModifiedFormatted));
        InspectedAttributes.Add(new("Accessed", slot.AccessedFormatted));
        InspectedAttributes.Add(new("BLAKE3 Hash", model.FullHashHex ?? "—"));

        try
        {
            if (File.Exists(model.FullPath))
            {
                var info = new FileInfo(model.FullPath);
                InspectedAttributes.Add(new("File Attributes", info.Attributes.ToString()));
                InspectedAttributes.Add(new("Read-Only", info.IsReadOnly ? "Yes" : "No"));
            }
        }
        catch
        {
            // Ignore attribute read errors
        }

        if (model.Metadata is { } meta)
        {
            InspectedAttributes.Add(new("Media Kind", meta.Kind.ToString()));
            if (meta.Width.HasValue && meta.Height.HasValue)
                InspectedAttributes.Add(new("Dimensions", $"{meta.Width} × {meta.Height}"));
            if (meta.DateTakenUtc.HasValue)
                InspectedAttributes.Add(new("Date Taken (UTC)", meta.DateTakenUtc.Value.ToString("yyyy-MM-dd HH:mm:ss")));
            if (!string.IsNullOrWhiteSpace(meta.CameraModel))
                InspectedAttributes.Add(new("Camera Model", meta.CameraModel));
            if (meta.Duration.HasValue)
                InspectedAttributes.Add(new("Duration", meta.Duration.Value.ToString(@"hh\:mm\:ss\.fff")));
            if (!string.IsNullOrWhiteSpace(meta.Codec))
                InspectedAttributes.Add(new("Codec", meta.Codec));
        }

        IsAttributesOpen = true;
    }

    [RelayCommand]
    private void CloseAttributes() => IsAttributesOpen = false;

    [RelayCommand]
    private void OpenHelp() => IsHelpOpen = true;

    [RelayCommand]
    private void CloseHelp() => IsHelpOpen = false;

    [RelayCommand]
    private void RemoveInspectedItem(InspectedItemViewModel? slot)
    {
        if (slot is null)
        {
            return;
        }

        slot.Item.IsInspected = false;
        InspectedItems.Remove(slot);
        RefreshInspectorDiffs();
        RefreshGroupInspectedStates();
        SelectedGroup = targetGroup;
        ScrollToGroupRequested?.Invoke(targetGroup);
        OnPropertyChanged(nameof(HasInspectedItems));
        OnPropertyChanged(nameof(InspectedColumns));
        OnPropertyChanged(nameof(InspectorHeaderText));
    }

    [RelayCommand]
    private void OpenAttributes(InspectedItemViewModel? slot)
    {
        if (slot is null)
        {
            return;
        }

        InspectedAttributes.Clear();
        AttributesTitle = $"File Attributes — {slot.FileName}";
        var model = slot.Item.Model;

        InspectedAttributes.Add(new("File Name", model.FileName));
        InspectedAttributes.Add(new("Full Path", model.FullPath));
        InspectedAttributes.Add(new("Directory", model.DirectoryPath));
        InspectedAttributes.Add(new("Extension", Path.GetExtension(model.FileName)));
        InspectedAttributes.Add(new("Size", $"{slot.SizeFormatted} ({model.SizeBytes:N0} bytes)"));
        InspectedAttributes.Add(new("Created", slot.CreatedFormatted));
        InspectedAttributes.Add(new("Modified", slot.ModifiedFormatted));
        InspectedAttributes.Add(new("Accessed", slot.AccessedFormatted));
        InspectedAttributes.Add(new("BLAKE3 Hash", model.FullHashHex ?? "—"));

        try
        {
            if (File.Exists(model.FullPath))
            {
                var info = new FileInfo(model.FullPath);
                InspectedAttributes.Add(new("File Attributes", info.Attributes.ToString()));
                InspectedAttributes.Add(new("Read-Only", info.IsReadOnly ? "Yes" : "No"));
            }
        }
        catch
        {
            // Ignore attribute read errors
        }

        if (model.Metadata is { } meta)
        {
            InspectedAttributes.Add(new("Media Kind", meta.Kind.ToString()));
            if (meta.Width.HasValue && meta.Height.HasValue)
                InspectedAttributes.Add(new("Dimensions", $"{meta.Width} × {meta.Height}"));
            if (meta.DateTakenUtc.HasValue)
                InspectedAttributes.Add(new("Date Taken (UTC)", meta.DateTakenUtc.Value.ToString("yyyy-MM-dd HH:mm:ss")));
            if (!string.IsNullOrWhiteSpace(meta.CameraModel))
                InspectedAttributes.Add(new("Camera Model", meta.CameraModel));
            if (meta.Duration.HasValue)
                InspectedAttributes.Add(new("Duration", meta.Duration.Value.ToString(@"hh\:mm\:ss\.fff")));
            if (!string.IsNullOrWhiteSpace(meta.Codec))
                InspectedAttributes.Add(new("Codec", meta.Codec));
        }

        IsAttributesOpen = true;
    }

    [RelayCommand]
    private void CloseAttributes() => IsAttributesOpen = false;

    [RelayCommand]
    private void ClearInspector()
    {
        foreach (var slot in InspectedItems)
        {
            slot.Item.IsInspected = false;
        }
        InspectedItems.Clear();
        RefreshGroupInspectedStates();
        OnPropertyChanged(nameof(HasInspectedItems));
        OnPropertyChanged(nameof(InspectedColumns));
        OnPropertyChanged(nameof(InspectorHeaderText));
    }

    private void RefreshGroupInspectedStates()
    {
        foreach (var group in DuplicateGroups)
        {
            group.IsGroupInspected = group.Items.Count > 0 &&
                group.Items.Take(MaxInspectedItems).All(i => i.IsInspected);
        }
    }

    [RelayCommand]
    private void OpenLightbox(InspectedItemViewModel? slot)
    {
        if (slot is null || !File.Exists(slot.FullPath))
        {
            return;
        }

        var fullImg = LoadPreview(slot.Item, decodeWidth: 1600);
        if (fullImg is null)
        {
            return;
        }

        LightboxImage = fullImg;
        LightboxTitle = $"{slot.FileName} — {slot.SizeFormatted} • {slot.MetadataSummary}";
        LightboxZoom = 1.0;
        IsLightboxOpen = true;
    }

    [RelayCommand]
    private void CloseLightbox()
    {
        IsLightboxOpen = false;
        LightboxImage = null;
    }

    private void RefreshInspectorDiffs()
    {
        if (InspectedItems.Count <= 1)
        {
            foreach (var slot in InspectedItems)
            {
                slot.HasMetadataDifference = false;
                slot.HasSizeDifference = false;
            }
            return;
        }

        bool metaDiffers = InspectedItems.Select(s => s.MetadataSummary).Distinct(StringComparer.Ordinal).Count() > 1;
        bool sizeDiffers = InspectedItems.Select(s => s.Item.Model.SizeBytes).Distinct().Count() > 1;

        foreach (var slot in InspectedItems)
        {
            slot.HasMetadataDifference = metaDiffers;
            slot.HasSizeDifference = sizeDiffers;
        }
    }

    private bool FilterGroup(object obj)
    {
        if (obj is not DuplicateGroupViewModel group)
        {
            return false;
        }

        bool matchFilterOk = SelectedMatchFilter switch
        {
            "Exact" => group.Model.MatchType is DuplicateMatchType.ExactContentAndName or DuplicateMatchType.ExactContentDifferentName,
            "Exact + Name" => group.Model.MatchType == DuplicateMatchType.ExactContentAndName,
            "Exact (Renamed)" => group.Model.MatchType == DuplicateMatchType.ExactContentDifferentName,
            "Media Metadata" => group.Model.MatchType == DuplicateMatchType.MediaMetadataMatch,
            _ => true
        };
        if (!matchFilterOk)
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(FilterText))
        {
            return true;
        }

        return group.MatchBadge.Contains(FilterText, StringComparison.OrdinalIgnoreCase) ||
               group.MatchReason.Contains(FilterText, StringComparison.OrdinalIgnoreCase) ||
               group.Items.Any(i =>
                   i.FileName.Contains(FilterText, StringComparison.OrdinalIgnoreCase) ||
                   i.DirectoryPath.Contains(FilterText, StringComparison.OrdinalIgnoreCase));
    }

    private static BitmapImage? LoadPreview(DuplicateFileItemViewModel? item, int decodeWidth = 400)
    {
        if (item is null || !File.Exists(item.FullPath))
        {
            return null;
        }

        if (MediaMetadataExtractor.ClassifyExtension(item.FileName) != MediaKind.Image)
        {
            return null;
        }

        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.UriSource = new Uri(item.FullPath);
            bmp.DecodePixelWidth = decodeWidth;
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }
}
