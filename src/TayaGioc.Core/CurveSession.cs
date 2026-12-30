using System.Globalization;

namespace TayaGioc.Core;

public sealed class CurveSession
{
    public CurveDraft Draft { get; }
    public string Name { get; set; } = "";
    public string? ComparedName { get; private set; }
    public IReadOnlyDictionary<CurveKey, int?>? Comparison { get; private set; }
    private string _cleanName = "";
    private int?[] _clean = [];

    public CurveSession(CurveDraft draft)
    {
        Draft = draft;
        New();
    }

    public bool Modified => Name != _cleanName || Draft.Invalid != 0 ||
        !Draft.Targets.Select(t => t.Steps).SequenceEqual(_clean);

    public void MarkSaved()
    {
        _cleanName = Name;
        _clean = Draft.Targets.Select(t => t.Steps).ToArray();
    }

    public void New()
    {
        Name = "未命名方案";
        Draft.Fill("");
        Compare(null);
        MarkSaved();
    }

    public void Open(CurvePlan plan)
    {
        var values = plan.Align(Draft);
        foreach (var target in Draft.Targets)
            target.Text = values[target.Key]?.ToString(CultureInfo.InvariantCulture) ?? "";
        Name = plan.Name;
        Compare(null);
        MarkSaved();
    }

    public void Compare(CurvePlan? plan)
    {
        Comparison = plan?.Align(Draft);
        ComparedName = plan?.Name;
    }

    public void Copy()
    {
        Compare(CurvePlan.Capture(Draft, Name));
        var stem = Name.Length > 45 ? Name[..45] : Name;
        if (char.IsHighSurrogate(stem[^1])) stem = stem[..^1];
        Name = stem.TrimEnd() + " 副本";
        _cleanName = "";
    }

    public int Changed => Comparison == null ? 0 :
        Draft.Targets.Count(t => !t.Invalid && t.Steps != Comparison[t.Key]);
}
