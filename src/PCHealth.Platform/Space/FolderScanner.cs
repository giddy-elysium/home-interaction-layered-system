using System.Collections.Concurrent;
using System.Diagnostics;
using PCHealth.Core.Space;

namespace PCHealth.Platform.Space;

/// <summary>
/// Measures every folder on a drive. Read-only. Never follows junctions or symbolic links, skips
/// folders Windows won't let a normal user read (and counts them), and can be stopped at any
/// time, returning what it had so far — even if Windows is slow to answer for one folder.
/// </summary>
public static class FolderScanner
{
    private static readonly EnumerationOptions Options = new()
    {
        IgnoreInaccessible = false, // we want to know, so we can count them
        AttributesToSkip = FileAttributes.ReparsePoint,
        RecurseSubdirectories = false,
        ReturnSpecialDirectories = false,
    };

    /// <summary>
    /// Folders that are not walked. WinSxS is Windows' component store: most of its files are hard
    /// links to files already counted under System32, and its Temp\InFlight staging area can hold
    /// millions of tiny folders that take many minutes to list.
    /// </summary>
    public static IReadOnlyList<string> NotScannedFolders(char drive)
    {
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        return char.ToUpperInvariant(windows[0]) == char.ToUpperInvariant(drive)
            ? [Path.Combine(windows, "WinSxS")]
            : [];
    }

    /// <param name="parallel">Use several threads (good for SSDs; hard drives are faster with one).</param>
    public static Task<SpaceScanResult> ScanAsync(char drive, bool parallel, IProgress<ScanProgress>? progress, CancellationToken ct) =>
        Task.Run(() => Scan(drive, parallel, progress, ct), CancellationToken.None);

    private sealed class State(IProgress<ScanProgress>? progress, IReadOnlyList<string> skip)
    {
        public long Folders;
        public long Bytes;
        public int Inaccessible;
        private long _lastReport;
        public readonly TopFiles Top = new(100);
        public readonly Stopwatch Clock = Stopwatch.StartNew();
        public readonly IReadOnlyList<string> Skip = skip;

        /// <summary>Guards the folder tree. Once <see cref="Stopped"/> is set, workers no longer touch it.</summary>
        public readonly object TreeLock = new();
        public bool Stopped;

        public void Report(string current)
        {
            long now = Clock.ElapsedMilliseconds;
            long last = Interlocked.Read(ref _lastReport);
            if (now - last < 200 || Interlocked.CompareExchange(ref _lastReport, now, last) != last) return;
            progress?.Report(new ScanProgress(Interlocked.Read(ref Folders), Interlocked.Read(ref Bytes), current));
        }
    }

    private static SpaceScanResult Scan(char drive, bool parallel, IProgress<ScanProgress>? progress, CancellationToken ct)
    {
        string rootPath = $"{char.ToUpperInvariant(drive)}:\\";
        var root = new FolderNode(rootPath, rootPath);
        var state = new State(progress, NotScannedFolders(drive));
        bool cancelled = false;

        try
        {
            var first = ScanOneFolder(new DirectoryInfo(rootPath), root, state);
            int threads = parallel ? Math.Clamp(Environment.ProcessorCount / 2, 2, 8) : 1;
            RunWorkers(first, threads, state, ct);
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
        }

        lock (state.TreeLock) state.Stopped = true; // a worker stuck in a slow read can't change the tree after this
        root.Finish();
        progress?.Report(new ScanProgress(state.Folders, state.Bytes, ""));
        return new SpaceScanResult(char.ToUpperInvariant(drive), root, state.Top.Result(), state.Inaccessible, state.Clock.Elapsed, cancelled);
    }

    /// <summary>
    /// Worker threads share one stack of folders still to read, so they all stay busy even when
    /// most of the drive is inside one folder. One thread for hard drives, where parallel reads
    /// just make the heads jump around. Returns as soon as <paramref name="ct"/> is cancelled.
    /// </summary>
    private static void RunWorkers(List<(DirectoryInfo Dir, FolderNode Node)> first, int threads, State state, CancellationToken ct)
    {
        var work = new ConcurrentStack<(DirectoryInfo Dir, FolderNode Node)>(first);
        long outstanding = first.Count;
        if (outstanding == 0) return;
        using var done = new ManualResetEventSlim(false);

        for (int i = 0; i < threads; i++)
        {
            new Thread(() =>
            {
                while (!ct.IsCancellationRequested && Interlocked.Read(ref outstanding) > 0)
                {
                    if (!work.TryPop(out var item))
                    {
                        Thread.Sleep(1);
                        continue;
                    }
                    var children = ScanOneFolder(item.Dir, item.Node, state);
                    if (children.Count > 0)
                    {
                        Interlocked.Add(ref outstanding, children.Count);
                        work.PushRange(children.ToArray());
                    }
                    if (Interlocked.Decrement(ref outstanding) == 0)
                    {
                        try { done.Set(); } catch (ObjectDisposedException) { }
                    }
                }
            })
            { IsBackground = true, Name = "PC Health folder scan", Priority = ThreadPriority.BelowNormal }.Start();
        }

        done.Wait(ct); // throws OperationCanceledException on Stop, without waiting for a blocked read
    }

    private static void Walk(DirectoryInfo dir, FolderNode node, State state, CancellationToken ct)
    {
        var stack = new Stack<(DirectoryInfo Dir, FolderNode Node)>();
        stack.Push((dir, node));
        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var (d, n) = stack.Pop();
            foreach (var child in ScanOneFolder(d, n, state)) stack.Push(child);
        }
    }

    /// <summary>Reads one folder's direct contents, adds its files, and returns its sub-folders to visit.</summary>
    private static List<(DirectoryInfo Dir, FolderNode Node)> ScanOneFolder(DirectoryInfo dir, FolderNode node, State state)
    {
        var next = new List<(DirectoryInfo, FolderNode)>();
        var children = new List<FolderNode>();
        Interlocked.Increment(ref state.Folders);
        state.Report(dir.FullName);
        long own = 0, files = 0;
        bool inaccessible = false;
        try
        {
            foreach (var e in dir.EnumerateFileSystemInfos("*", Options))
            {
                if (e is FileInfo f)
                {
                    long len = f.Length;
                    own += len;
                    files++;
                    if (len >= 50L * 1024 * 1024) state.Top.Offer(new LargeFile(f.FullName, len, f.LastWriteTime));
                }
                else if (e is DirectoryInfo sub)
                {
                    var child = new FolderNode(sub.FullName, sub.Name);
                    children.Add(child);
                    if (state.Skip.Any(s => string.Equals(s, sub.FullName, StringComparison.OrdinalIgnoreCase)))
                        child.NotScanned = true;
                    else
                        next.Add((sub, child));
                }
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            inaccessible = true;
            Interlocked.Increment(ref state.Inaccessible);
        }

        lock (state.TreeLock)
        {
            if (state.Stopped) return [];
            node.Children.AddRange(children);
            node.OwnFileBytes = own;
            node.FileCount = files;
            node.Inaccessible = inaccessible;
        }
        Interlocked.Add(ref state.Bytes, own);
        return next;
    }

    /// <summary>Total size of one folder tree (no links followed). For measuring candidates quickly.</summary>
    public static long Measure(string folder, CancellationToken ct = default)
    {
        if (!Directory.Exists(folder)) return 0;
        var state = new State(null, []);
        var node = new FolderNode(folder, Path.GetFileName(folder));
        try
        {
            Walk(new DirectoryInfo(folder), node, state, ct);
        }
        catch (OperationCanceledException)
        {
            return 0;
        }
        return Interlocked.Read(ref state.Bytes);
    }
}
