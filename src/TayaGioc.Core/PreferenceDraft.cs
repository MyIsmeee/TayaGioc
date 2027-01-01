namespace TayaGioc.Core;

public sealed record PreferenceEdit(string Id, PreferenceValue Target);

public sealed class PreferenceDraft(PreferenceSnapshot snapshot)
{
    private readonly Dictionary<string, (PreferenceReading Original, PreferenceValue Target)> _edits = [];
    public PreferenceSnapshot Snapshot { get; private set; } = snapshot;
    public CatalogPlan Catalog { get; } = new();
    public int Count => _edits.Count + Catalog.Count;
    private bool _modified;
    public bool Dirty => _modified || Catalog.Modified;
    public PreferenceValue? Target(string id) => _edits.TryGetValue(id, out var edit) ? edit.Target : null;
    public bool Conflict(string id) => _edits.TryGetValue(id, out var edit) &&
        (!Snapshot.Get(id).SameAs(edit.Original) || !WindowsPreferences.Rule(id).Accepts(edit.Target, Snapshot.Schemes));
    public bool HasConflict => _edits.Keys.Any(Conflict) || Catalog.HasConflict;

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
        _modified = _edits.Count != 0;
    }

    public void Clear()
    {
        _edits.Clear();
        _modified = false;
        Catalog.Clear();
    }

    public void MarkSaved() { _modified = false; Catalog.MarkSaved(); }

    public PreferenceBackup Backup()
    {
        if (HasConflict) throw new InvalidDataException("原值或电源计划已变化，请先清除冲突项并重新选择。");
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
