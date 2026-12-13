using System.IO;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using PCHealth.App.Services;
using PCHealth.Core.Formatting;
using PCHealth.Core.Models;
using PCHealth.Core.Space;
using PCHealth.Platform.Space;

namespace PCHealth.App.ViewModels;

public sealed record DriveChoice(VolumeInfo Volume)
{
    public override string ToString() =>
        $"{Volume.DriveLetter}:  {Volume.Label}  ({ByteSize.Format(Volume.CapacityBytes - Volume.FreeBytes)} used of {ByteSize.Format(Volume.CapacityBytes)})";
}

public sealed record FolderRow(FolderNode Node, string Name, string SizeText, double Percent, string FilesText, bool CanOpen);

public sealed record FileRow(string Path, string SizeText, string ModifiedText);

/// <summary>"What's using space": a read-only, cancellable scan of one drive, largest folders first.</summary>
public sealed partial class SpaceScanViewModel : ObservableObject
{
    private readonly MonitorService _monitor;
    private readonly Stack<FolderNode> _trail = new();
    private CancellationTokenSource? _cts;

    public SpaceScanViewModel(MonitorService monitor)
    {
        _monitor = monitor;
        _monitor.Updated += (_, _) => LoadDrives();
        LoadDrives();
    }

    public ObservableCollection<DriveChoice> Drives { get; } = [];
    public ObservableCollection<FolderRow> Folders { get; } = [];
    public ObservableCollection<FileRow> LargestFiles { get; } = [];
    public ObservableCollection<string> Breadcrumb { get; } = [];

    [ObservableProperty] private DriveChoice? _selectedDrive;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowHint))]
    private bool _scanning;
    [ObservableProperty] private bool _hasResult;
    [ObservableProperty] private string? _progressText;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowHint))]
    private string? _summaryText;

    /// <summary>Shown only before the first scan.</summary>
    public bool ShowHint => !Scanning && SummaryText is null;
    [ObservableProperty] private string? _noteText;
    [ObservableProperty] private string _currentPath = "";
    [ObservableProperty] private bool _canGoUp;

    private void LoadDrives()
    {
        if (_monitor.State is not { } s) return;
        char? keep = SelectedDrive?.Volume.DriveLetter;
        var fresh = s.Volumes.OrderBy(v => v.DriveLetter).Select(v => new DriveChoice(v)).ToList();
        if (Drives.Select(d => d.Volume.DriveLetter).SequenceEqual(fresh.Select(d => d.Volume.DriveLetter))) return;
        Drives.Clear();
        foreach (var d in fresh) Drives.Add(d);
        SelectedDrive = Drives.FirstOrDefault(d => d.Volume.DriveLetter == keep) ?? Drives.FirstOrDefault(d => d.Volume.IsBoot) ?? Drives.FirstOrDefault();
    }

    [RelayCommand]
    private async Task ScanAsync()
    {
        if (Scanning || SelectedDrive is null) return;
        var volume = SelectedDrive.Volume;
        Scanning = true;
        using var cts = new CancellationTokenSource();
        _cts = cts;
        ProgressText = "Starting…";
        var c = CultureInfo.CurrentCulture;
        try
        {
            // Several threads speed up SSDs; a hard drive is fastest read one folder at a time.
            bool parallel = volume.Disk?.MediaKind != MediaKind.Hdd;
            var progress = new Progress<ScanProgress>(p =>
                ProgressText = string.Format(c, "{0:N0} folders, {1} so far · {2}", p.FoldersScanned, ByteSize.Format(p.BytesCounted), p.CurrentFolder));
            var result = await FolderScanner.ScanAsync(volume.DriveLetter, parallel, progress, cts.Token);
            Show(result, volume);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SummaryText = "Couldn't scan this drive: " + ex.Message;
        }
        finally
        {
            Scanning = false;
            ProgressText = null;
            _cts = null;
        }
    }

    [RelayCommand]
    private void CancelScan() => _cts?.Cancel();

    private void Show(SpaceScanResult r, VolumeInfo volume)
    {
        var c = CultureInfo.CurrentCulture;
        HasResult = true;
        _trail.Clear();
        _trail.Push(r.Root);
        SummaryText = (r.Cancelled ? "Scan stopped early — sizes below are partial. " : "")
            + string.Format(c, "Found {0} in {1:N0} files on {2}: in {3:N1} s.", ByteSize.Format(r.Root.Bytes), r.Root.FileCount, r.DriveLetter, r.Duration.TotalSeconds);

        var notes = new List<string>();
        if (r.InaccessibleFolders > 0)
            notes.Add(string.Format(c, "{0:N0} folders are private to Windows or other users and weren't counted, so the total is a bit lower than \"used space\".", r.InaccessibleFolders));
        if (FolderScanner.NotScannedFolders(r.DriveLetter).Count > 0)
            notes.Add(@"Windows\WinSxS (Windows' component store) isn't scanned: most of its files are the same files as in System32, so they'd be counted twice, and listing it can take many minutes. Never delete anything there by hand — use ""Old Windows Update files"" on the Cleanup tab instead.");
        notes.Add("This view only reads. To free space, use the Cleanup tab, or move or delete your own files in File Explorer.");
        NoteText = string.Join("\n", notes);

        LargestFiles.Clear();
        foreach (var f in r.LargestFiles.Take(50))
            LargestFiles.Add(new FileRow(f.Path, ByteSize.Format(f.Bytes), f.LastWrite.ToString("d", c)));
        ShowCurrent();
    }

    private void ShowCurrent()
    {
        var node = _trail.Peek();
        CurrentPath = node.Path;
        CanGoUp = _trail.Count > 1;
        Breadcrumb.Clear();
        foreach (var n in _trail.Reverse()) Breadcrumb.Add(n.Name);

        var c = CultureInfo.CurrentCulture;
        Folders.Clear();
        long parent = Math.Max(1, node.Bytes);
        foreach (var child in node.Children.Take(200))
        {
            if (child.NotScanned)
            {
                Folders.Add(new FolderRow(child, child.Name + "  (not scanned — see note above)", "—", 0, "", false));
                continue;
            }
            Folders.Add(new FolderRow(child, child.Name + (child.Inaccessible ? "  (no access)" : ""),
                ByteSize.Format(child.Bytes), 100.0 * child.Bytes / parent,
                string.Format(c, "{0:N0} files", child.FileCount), child.Children.Count > 0));
        }
        if (node.OwnFileBytes > 0)
            Folders.Add(new FolderRow(node, "(files directly in this folder)", ByteSize.Format(node.OwnFileBytes),
                100.0 * node.OwnFileBytes / parent, "", false));
    }

    [RelayCommand]
    private void Open(FolderRow? row)
    {
        if (row is null || !row.CanOpen || row.Node == _trail.Peek()) return;
        _trail.Push(row.Node);
        ShowCurrent();
    }

    [RelayCommand]
    private void Up()
    {
        if (_trail.Count <= 1) return;
        _trail.Pop();
        ShowCurrent();
    }

    /// <summary>Opens File Explorer at the folder (or with the file selected). Local only.</summary>
    [RelayCommand]
    private void ShowInExplorer(string? path)
    {
        if (string.IsNullOrEmpty(path) || !Path.IsPathFullyQualified(path)) return;
        string args = File.Exists(path) ? $"/select,\"{path}\"" : Directory.Exists(path) ? $"\"{path}\"" : "";
        if (args.Length == 0) return;
        Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), args) { UseShellExecute = false });
    }
}
