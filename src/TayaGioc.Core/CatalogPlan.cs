namespace TayaGioc.Core;

public sealed record CatalogSelection(string Id, string Scope, RuleState Before, string Target)
{
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Id) || !WindowsCatalog.Rules.TryGetValue(Id, out var rule) ||
            Before == null || !Enum.IsDefined(Before.Status) || Before.Status == RuleStatus.Inapplicable ||
            !rule.Options(Scope).Contains(Target) || Target == Before.Value ||
            (Before.Status == RuleStatus.Matched ? (rule.TaskGroup ?
                Before.Value is not ("已启用" or "已停用" or "部分启用") : !rule.Options(Scope).Contains(Before.Value)) : Before.Value != null) ||
            rule.TopicOnly != (Before.Status == RuleStatus.Reference) ||
            rule.PlanOnly != (Before.Status == RuleStatus.PlanOnly) ||
            (Scope == "Default") != (Before.Status == RuleStatus.Template))
            throw new InvalidDataException("扩展规则的编号、范围、原值或目标不匹配。");
    }
}

public sealed class CatalogPlan
{
    private IReadOnlyDictionary<string, RuleState> _values = WindowsCatalog.Evaluate(null);
    private readonly Dictionary<string, CatalogSelection> _targets = [];
    public IEnumerable<CatalogSelection> Items => _targets.Values;
    public int Count => _targets.Count;
    public bool Modified { get; private set; }
    public IReadOnlyDictionary<string, RuleState> Values => _values;

    public void Refresh(IReadOnlyDictionary<string, RuleState> values) => _values = values;
    public RuleState Get(string id, string scope) => _values[WindowsCatalog.Key(id, scope)];
    public string? Target(string id, string scope) => _targets.GetValueOrDefault(WindowsCatalog.Key(id, scope))?.Target;
    public bool Conflict(CatalogSelection item) => item.Before != Get(item.Id, item.Scope);
    public bool HasConflict => Items.Any(Conflict);

    public void Select(string id, string scope, string? value)
    {
        var key = WindowsCatalog.Key(id, scope);
        if (!_values.TryGetValue(key, out var before)) throw new InvalidDataException("未识别的规则。");
        if (value == null || value == before.Value)
        {
            if (_targets.Remove(key)) Modified = Count != 0;
            return;
        }
        var next = new CatalogSelection(id, scope, before, value);
        next.Validate();
        if (_targets.TryGetValue(key, out var old) && Conflict(old))
            throw new InvalidDataException("规则读数已经变化，请先移除旧目标。");
        _targets[key] = next;
        Modified = true;
    }

    public void MarkSaved() => Modified = false;
    public void Clear() { _targets.Clear(); Modified = false; }
}
