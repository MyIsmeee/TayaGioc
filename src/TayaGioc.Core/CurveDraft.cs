using System.Globalization;

namespace TayaGioc.Core;

// Windows indices are group-local. Keep the complete SMT membership in the
// key, including on a snapshot where CPUID and SMU data are unavailable.
public readonly record struct CurveKey(int Group, int WindowsCore, ulong Threads)
{
    public static CurveKey From(CoreRow core) => new(core.Group, core.WindowsCore,
        core.LogicalProcessors.Aggregate(0UL, (mask, lp) => mask | (1UL << lp)));
}

public sealed class CurveTarget(CurveKey key)
{
    public CurveKey Key { get; } = key;
    public string Text { get; set; } = "";
    public bool Invalid => Text.Length != 0 && Steps == null;
    public int? Steps => Parse(Text);

    // Editor scope for negative plans, not a firmware range or a safe voltage.
    public static int? Parse(string text) =>
        text.Length is > 0 and <= 3 && !text.StartsWith('+') &&
        int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int n) &&
        n is >= -50 and <= 0 && text == n.ToString(CultureInfo.InvariantCulture) ? n : null;

    public int? Difference(int? baseline) => Steps - baseline;
}

public sealed class CurveDraft
{
    public string Processor { get; }
    public string Socket { get; }
    public IReadOnlyList<CurveTarget> Targets { get; }
    public int Invalid => Targets.Count(t => t.Invalid);
    public int Edited => Targets.Count(t => t.Steps.HasValue);

    public CurveDraft(Snapshot source)
    {
        SnapshotCodec.Validate(source);
        if (source.Cores.Count is < 1 or > 64 || string.IsNullOrWhiteSpace(source.CpuName))
            throw new InvalidDataException("缺少处理器型号或可编辑的完整拓扑。");
        Processor = source.CpuName.Trim();
        Socket = source.Socket.Trim();
        Targets = source.Cores.OrderBy(c => c.Group).ThenBy(c => c.WindowsCore)
            .Select(c => new CurveTarget(CurveKey.From(c))).ToArray();
    }

    public bool Fill(string value)
    {
        if (value.Length > 0 && CurveTarget.Parse(value) == null) return false;
        foreach (var target in Targets) target.Text = value;
        return true;
    }

    public static bool Preferred(int windowsCore, IReadOnlyDictionary<int, CppcCapabilities> caps) =>
        caps.TryGetValue(windowsCore, out var core) &&
        caps.Values.All(c => c.Highest <= core.Highest) && caps.Values.Any(c => c.Highest < core.Highest);
}
