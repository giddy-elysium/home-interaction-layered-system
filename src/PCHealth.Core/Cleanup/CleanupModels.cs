namespace PCHealth.Core.Cleanup;

public sealed record CleanupItem(string Path, long Bytes);

/// <summary>What a category would remove. <see cref="Items"/> may be a sample for huge categories; totals are exact.</summary>
public sealed record CleanupPreview(
    string CategoryId,
    long TotalBytes,
    int ItemCount,
    IReadOnlyList<CleanupItem> Items,
    /// <summary>False when the size can't be known in advance (e.g. Windows Update cleanup).</summary>
    bool SizeKnown = true,
    string? Note = null)
{
    public const int MaxListedItems = 200;
    public bool IsEmpty => SizeKnown && ItemCount == 0 && TotalBytes == 0;
}

public sealed record CleanupOutcome(
    string CategoryId,
    bool Ok,
    long BytesFreed,
    int Deleted,
    /// <summary>Files that were in use or vanished; not an error.</summary>
    int Skipped,
    string? Message = null);

public static class CleanupPreviewBuilder
{
    /// <summary>Builds a preview, keeping only the largest items in the list.</summary>
    public static CleanupPreview From(string categoryId, IReadOnlyCollection<CleanupItem> all, string? note = null) =>
        new(categoryId,
            all.Sum(i => i.Bytes),
            all.Count,
            all.OrderByDescending(i => i.Bytes).Take(CleanupPreview.MaxListedItems).ToList(),
            Note: note);
}
