namespace PCHealth.Core.Space;

/// <summary>A folder in a space scan, with its total size (all files beneath it).</summary>
public sealed class FolderNode(string path, string name)
{
    public string Path { get; } = path;
    public string Name { get; } = name;
    public long Bytes { get; set; }
    public long FileCount { get; set; }
    /// <summary>Sub-folders, largest first once the scan finishes.</summary>
    public List<FolderNode> Children { get; } = [];
    /// <summary>Bytes in files directly inside this folder (not in sub-folders).</summary>
    public long OwnFileBytes { get; set; }
    public bool Inaccessible { get; set; }
    /// <summary>Deliberately not walked (e.g. the WinSxS component store); size unknown.</summary>
    public bool NotScanned { get; set; }

    /// <summary>Adds up child totals bottom-up and sorts every level largest-first.</summary>
    public void Finish()
    {
        long total = OwnFileBytes;
        long files = FileCount;
        foreach (var c in Children)
        {
            c.Finish();
            total += c.Bytes;
            files += c.FileCount;
        }
        Bytes = total;
        FileCount = files;
        Children.Sort((a, b) => b.Bytes.CompareTo(a.Bytes));
    }
}

public sealed record LargeFile(string Path, long Bytes, DateTime LastWrite);

public sealed record SpaceScanResult(
    char DriveLetter,
    FolderNode Root,
    IReadOnlyList<LargeFile> LargestFiles,
    int InaccessibleFolders,
    TimeSpan Duration,
    bool Cancelled);

public sealed record ScanProgress(long FoldersScanned, long BytesCounted, string CurrentFolder);

/// <summary>Keeps the N largest files seen, cheaply (min-heap).</summary>
public sealed class TopFiles(int capacity)
{
    private readonly PriorityQueue<LargeFile, long> _heap = new();
    private readonly object _lock = new();

    public void Offer(LargeFile f)
    {
        lock (_lock)
        {
            if (_heap.Count < capacity) _heap.Enqueue(f, f.Bytes);
            else if (_heap.TryPeek(out _, out long smallest) && f.Bytes > smallest) _heap.EnqueueDequeue(f, f.Bytes);
        }
    }

    public IReadOnlyList<LargeFile> Result()
    {
        lock (_lock)
            return _heap.UnorderedItems.Select(x => x.Element).OrderByDescending(f => f.Bytes).ToList();
    }
}
