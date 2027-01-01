namespace TayaGioc.Core;

public sealed record CatalogSelection(string Id, string Scope, RuleState Before, string Target)
{
    public void Validate() => Validate(int.MaxValue);

    internal void Validate(int build)
    {
        if (string.IsNullOrWhiteSpace(Id) || !WindowsCatalog.Rules.TryGetValue(Id, out var rule) ||
            Before == null || !Enum.IsDefined(Before.Status) || Before.Status == RuleStatus.Inapplicable)
            throw new InvalidDataException("规则或原值不可用。");
        var choices = rule.Options(Scope, build);
        if ((Before.Status == RuleStatus.Mixed && !rule.SupportsMixed) ||
            !choices.Contains(Target) || Target == Before.Value ||
            (Before.Status == RuleStatus.Matched ? (rule.TaskGroup ?
                Before.Value is not ("已启用" or "已停用" or "部分启用") : !choices.Contains(Before.Value)) : Before.Value != null) ||
            rule.TopicOnly != (Before.Status == RuleStatus.Reference) ||
            // Older v2 backups stored these preferences as draft-only.
            // They remain comparable, but cannot match newly observed evidence.
            (rule.PlanOnly != (Before.Status == RuleStatus.PlanOnly) &&
                !(rule.LegacyDraft && Scope == "Current" && Before.Status == RuleStatus.PlanOnly &&
                    Target is "开启" or "关闭")) ||
            (Scope == "Default") != (Before.Status == RuleStatus.Template))
            throw new InvalidDataException("扩展规则的编号、范围、原值或目标不匹配。");
    }
}

public sealed class CatalogPlan(int build = int.MaxValue)
{
    private IReadOnlyDictionary<string, RuleState> _values = WindowsCatalog.Evaluate(null, build: build);
    private readonly Dictionary<string, CatalogSelection> _targets = [];
    private Dictionary<string, CatalogSelection> _saved = [];
    public IEnumerable<CatalogSelection> Items => _targets.Values;
    public int Count => _targets.Count;
    public bool Modified => Count != _saved.Count ||
        _targets.Any(pair => _saved.GetValueOrDefault(pair.Key) != pair.Value);
    public IReadOnlyDictionary<string, RuleState> Values => _values;

    public void Refresh(IReadOnlyDictionary<string, RuleState> values) => _values = values;
    public RuleState Get(string id, string scope) => _values[WindowsCatalog.Key(id, scope)];
    public CatalogSelection? Selection(string id, string scope) => _targets.GetValueOrDefault(WindowsCatalog.Key(id, scope));
    public string? Target(string id, string scope) => Selection(id, scope)?.Target;
    public bool Conflict(string id, string scope) =>
        _targets.TryGetValue(WindowsCatalog.Key(id, scope), out var item) && Conflict(item);
    public bool Conflict(CatalogSelection item) => item.Before != Get(item.Id, item.Scope);
    public bool HasConflict => DependencyConflict != null || Items.Any(Conflict);

    // Compare explicit goals only. A missing readout does not establish the
    // machine's hibernation file type or the state of the Hibernate menu.
    internal static string? CheckPower(string? fastStartup, string? hibernate) =>
        fastStartup == "开启" && hibernate == "关闭"
            ? "快速启动需要休眠文件。请移除「开启快速启动」或「关闭休眠」目标，再核对电源配置。"
            : null;

    public string? DependencyConflict => CheckPower(Target("D153", "System"), Target("D154", "System"));

    internal bool WouldConflict(CatalogSelection item) => item.Id switch
    {
        "D153" => CheckPower(item.Target, Target("D154", "System")) != null,
        "D154" => CheckPower(Target("D153", "System"), item.Target) != null,
        _ => false
    };

    public void Select(string id, string scope, string? value)
    {
        var key = WindowsCatalog.Key(id, scope);
        if (!_values.TryGetValue(key, out var before)) throw new InvalidDataException("未识别的规则。");
        if (value == null || value == before.Value)
        {
            _targets.Remove(key);
            return;
        }
        if (!WindowsCatalog.Rules[id].AppliesToBuild(build))
            throw new InvalidDataException("目标不适用于当前系统版本。");
        var next = new CatalogSelection(id, scope, before, value);
        next.Validate(build);
        if (_targets.TryGetValue(key, out var old) && Conflict(old))
            throw new InvalidDataException("规则读数已经变化，请先移除旧目标。");
        _targets[key] = next;
    }

    public void MarkSaved() => _saved = new(_targets);
    public void Clear() => _targets.Clear();
}
