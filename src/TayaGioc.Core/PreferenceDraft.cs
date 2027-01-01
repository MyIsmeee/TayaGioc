namespace TayaGioc.Core;

public sealed record PreferenceEdit(string Id, PreferenceValue Target);

public sealed class PreferenceDraft(PreferenceSnapshot snapshot)
{
    private readonly Dictionary<string, (PreferenceReading Original, PreferenceValue Target)> _edits = [];
    private Dictionary<string, (PreferenceReading Original, PreferenceValue Target)> _saved = [];
    public PreferenceSnapshot Snapshot { get; private set; } = snapshot;
    public CatalogPlan Catalog { get; } = new(snapshot.Build);
    public int Count => _edits.Count + Catalog.Count;
    public bool Dirty => _edits.Count != _saved.Count || _edits.Any(pair =>
        !_saved.TryGetValue(pair.Key, out var saved) || pair.Value.Target != saved.Target ||
        !pair.Value.Original.SameAs(saved.Original)) || Catalog.Modified;
    public PreferenceValue? Target(string id) => _edits.TryGetValue(id, out var edit) ? edit.Target : null;
    public bool Conflict(string id) => _edits.TryGetValue(id, out var edit) &&
        (!Snapshot.Get(id).SameAs(edit.Original) || !WindowsPreferences.Rule(id).Accepts(edit.Target, Snapshot.Schemes));
    public bool HasConflict => _edits.Keys.Any(Conflict) || Catalog.HasConflict;
    public string? DependencyConflict => Catalog.DependencyConflict;

    public void Refresh(PreferenceSnapshot latest)
    {
        if (latest.Context != Snapshot.Context || latest.Build != Snapshot.Build || latest.Session != Snapshot.Session)
            throw new InvalidDataException("读取环境已变化，请重新检测本机。");
        Snapshot = latest;
    }

    public void Set(string id, PreferenceValue? target)
    {
        var current = Snapshot.Get(id);
        if (target != null && (!WindowsPreferences.Rule(id).Accepts(target, Snapshot.Schemes) ||
            current.Current == null || Conflict(id)))
            throw new InvalidDataException("当前值未知、目标无效或原值已变化。请先核对。");
        if (target == current.Current) target = null;
        if (Target(id) == target) return;
        if (target == null) _edits.Remove(id);
        else _edits[id] = (current, target);
    }

    public void Clear()
    {
        _edits.Clear();
        Catalog.Clear();
    }

    public void MarkSaved() { _saved = new(_edits); Catalog.MarkSaved(); }

    // Import is comparison-only. An explicit per-row choice can reuse a goal
    // against this session's evidence, without replacing another pending goal.
    public bool CanUse(PreferenceBackup source, RecoveryRow row) =>
        row.Status == RecoveryStatus.Original && row.Target != null && Target(row.Id) == null &&
        row.Now.SameAs(Snapshot.Get(row.Id)) && !row.Now.ProfileDiffers() &&
        source.Original.Build == Snapshot.Build && source.Original.Context == Snapshot.Context &&
        source.Original.Session == Snapshot.Session && WindowsPreferences.Rule(row.Id).Accepts(row.Target, Snapshot.Schemes);

    public bool CanUse(PreferenceBackup source, CatalogSelection item) =>
        source.Original.Build == Snapshot.Build && source.Original.Context == Snapshot.Context &&
        source.Original.Session == Snapshot.Session && Catalog.Target(item.Id, item.Scope) == null &&
        !Catalog.Conflict(item) && !Catalog.WouldConflict(item) && WindowsCatalog.Rules[item.Id].AppliesToBuild(Snapshot.Build) &&
        item.Before.Status is not (RuleStatus.Unknown or RuleStatus.Inapplicable or RuleStatus.Mixed);

    public PreferenceBackup Backup()
    {
        if (HasConflict) throw new InvalidDataException(DependencyConflict ?? "原值或电源计划已变化，请先清除冲突项并重新选择。");
        return new(Catalog.Count == 0 ? 1 : 2, PreferenceBackup.Format, Snapshot, WindowsPreferences.Rules
            .Where(r => _edits.ContainsKey(r.Id)).Select(r => new PreferenceEdit(r.Id, _edits[r.Id].Target)).ToArray())
        {
            Selections = Catalog.Count == 0 ? null : Catalog.Items.ToArray()
        };
    }
}

public enum RecoveryStatus
{
    Original, Different, TargetOnly, Unknown, OtherContext, MissingScheme, StorageChanged, SessionMismatch, AccessibilityChanged
}

public sealed record RecoveryRow(string Id, PreferenceReading Original, PreferenceValue? Target,
    PreferenceReading Now, RecoveryStatus Status)
{
    public string Verdict => Status switch
    {
        RecoveryStatus.Original => "与原值一致",
        RecoveryStatus.Different => "外部差异",
        RecoveryStatus.TargetOnly => "仅目标相同",
        RecoveryStatus.OtherContext => "环境不同",
        RecoveryStatus.MissingScheme => "计划缺失",
        RecoveryStatus.StorageChanged => "存储有差异",
        RecoveryStatus.SessionMismatch => "会话与配置不同",
        RecoveryStatus.AccessibilityChanged => "辅助功能变化",
        _ => "证据不足"
    };
}
