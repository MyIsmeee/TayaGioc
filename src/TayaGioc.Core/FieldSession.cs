namespace TayaGioc.Core;

// The two file slots belong to the review only. They never replace the
// monitor's readout or change a preference or profile candidate.
public sealed class FieldSession
{
    public FieldSnapshot? Live { get; }
    public FieldSnapshot? Original { get; }
    public FieldSnapshot? Reference { get; }
    public string? OriginalName { get; }
    public string? ReferenceName { get; }
    public FieldSnapshot? Right => Reference ?? Live;
    public FieldReview? Comparison { get; }
    public FieldReviewRow[] Rows { get; }
    public FieldReviewRow[] LiveRows { get; }

    public FieldSession() : this(null, null, null, null, null) { }

    private FieldSession(FieldSnapshot? live, FieldSnapshot? original, string? originalName,
        FieldSnapshot? reference, string? referenceName, FieldReviewRow[]? cachedLive = null)
    {
        Live = live;
        Original = original;
        OriginalName = originalName;
        Reference = reference;
        ReferenceName = referenceName;
        LiveRows = cachedLive ?? (live == null ? [] : FieldReview.Inspect(live));
        if (original == null) Rows = LiveRows;
        else if (Right == null) Rows = FieldReview.Inspect(original);
        else
        {
            Comparison = new(original, Right);
            Rows = Comparison.Rows;
        }
    }

    public FieldSession WithLive(FieldSnapshot snapshot) => new(snapshot, Original, OriginalName, Reference, ReferenceName);

    public FieldSession Open(string path, bool asReference, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (asReference && Original == null) throw new InvalidDataException("请先打开字段原值。");
        var snapshot = FieldSnapshot.Open(path);
        token.ThrowIfCancellationRequested();
        // Opening another baseline drops B, so the previous reference cannot
        // silently stand in for this session's readings.
        return asReference
            ? new(Live, Original, OriginalName, snapshot, Path.GetFileName(path), LiveRows)
            : new(Live, snapshot, Path.GetFileName(path), null, null, LiveRows);
    }

    public FieldSession CloseReference() => new(Live, Original, OriginalName, null, null, LiveRows);
    public FieldSession Clear() => new(Live, null, null, null, null, LiveRows);

    public byte[] Export(bool difference, bool stale)
    {
        if (stale && (!difference || Reference == null))
            throw new InvalidDataException("上次读取未完成，请重新读取本机。");
        if (!difference) return Live?.Encode() ?? throw new InvalidDataException("离线模式没有本机字段。");
        if (Original == null || Right == null) throw new InvalidDataException("需要两份有效的字段记录。");
        return Original.DifferenceReport(Right);
    }
}
