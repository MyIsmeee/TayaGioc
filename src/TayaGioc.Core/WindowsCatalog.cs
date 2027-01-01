using System.Xml.Linq;

namespace TayaGioc.Core;

public enum RuleStatus { Matched, Unset, Inapplicable, Unknown, Reference, Offline, Template, PlanOnly, Mixed }
public sealed record RuleState(RuleStatus Status, string? Value = null)
{
    public string Label => Status switch
    {
        RuleStatus.Matched => Value!, RuleStatus.Unset => "未配置", RuleStatus.Inapplicable => "条件不符",
        RuleStatus.Unknown => "待核对", RuleStatus.Offline => "离线", RuleStatus.Template => "模板",
        RuleStatus.Mixed => "混合状态", RuleStatus.PlanOnly => "未接入", _ => "仅说明"
    };
}

public sealed record RuleSection(string Id, string Name, string About, CatalogRule[] Rules);

public sealed class CatalogRule
{
    internal XElement Definition { get; }
    public string Id { get; }
    public string Title { get; }
    public string Section { get; }
    public string? Note { get; }
    public string? Alias { get; }
    public string? Topic { get; }
    public Guid? Plan { get; }
    public bool Restricted { get; }
    public bool TopicOnly { get; }
    public bool Intro { get; }
    public bool PlanOnly { get; }
    public bool LegacyDraft { get; }
    public bool TaskGroup { get; }
    public bool SupportsMixed { get; }
    public bool Unverified { get; }
    public string[] TaskNames { get; }
    public string[] Scopes { get; }
    public string[] Fields { get; }

    internal CatalogRule(string section, XElement definition)
    {
        Section = section;
        Definition = definition;
        Id = (string)definition.Attribute("id")!;
        Title = (string)definition.Attribute("title")!;
        Note = (string?)definition.Attribute("note");
        Alias = (string?)definition.Attribute("alias");
        Topic = (string?)definition.Attribute("topic");
        Plan = (Guid?)definition.Attribute("plan");
        Restricted = (string?)definition.Attribute("mode") == "review";
        TopicOnly = (string?)definition.Attribute("mode") == "topic";
        Intro = (string?)definition.Attribute("mode") == "intro";
        PlanOnly = (string?)definition.Attribute("mode") == "draft";
        LegacyDraft = (bool?)definition.Attribute("legacyDraft") == true;
        TaskGroup = (string?)definition.Attribute("mode") == "tasks";
        Unverified = (string?)definition.Attribute("mode") == "unverified";
        SupportsMixed = definition.Descendants("test").Any(t => (bool?)t.Attribute("consensus") == true);
        TaskNames = definition.Descendants("ScheduledTask").Select(t => (string)t.Attribute("path")!).ToArray();
        Scopes = ((string)definition.Attribute("scope")!).Split(' ');
        Fields = definition.Descendants("StickyKeys").Any() ? ["SPI_GETSTICKYKEYS"] :
            Unverified ? ((string)definition.Attribute("fields")!).Split(' ') :
            definition.Descendants("RegExist").Attributes("Value").Select(a => a.Value)
            .Where(s => s.Length > 0 && !s.StartsWith('{')).Distinct().ToArray();
    }

    // A build alone identifies Windows 10/11 version gates, never component presence.
    // Older and unspecified environments retain the original offline vocabulary.
    public bool AppliesToBuild(int build) => build is < 10240 or int.MaxValue ||
        Definition.Element("when") is not { } when ||
        WindowsCatalog.Condition(when, e => e.Name == "OSVersion"
            ? WindowsCatalog.VersionMatches(e, new Version(10, 0, build)) : null) != false;

    public string[] Options(string scope, int build = int.MaxValue)
    {
        if (Restricted || Intro || Alias != null || !Scopes.Contains(scope)) return [];
        if (PlanOnly || Unverified) return ((string)Definition.Attribute("choices")!).Split('|');
        if (TopicOnly || TaskGroup) return ["加入核对"];
        var data = Definition.Element(scope == "Default" ? "Current" : scope);
        if (data?.Element("test") is { } test) return [(string)test.Attribute("yes")!, (string)test.Attribute("no")!];
        return data?.Elements("case").Where(e => ((int?)e.Attribute("minBuild") ?? 0) <= build)
            .Select(e => (string)e.Attribute("label")!).ToArray() ?? [];
    }
}

// Only the embedded, reviewed predicates are traversed. Imported plans carry IDs
// and enumerated choices, never registry paths, conditions or executable actions.
public static class WindowsCatalog
{
    public static readonly IReadOnlyList<RuleSection> Sections = Load();
    public static readonly IReadOnlyDictionary<string, CatalogRule> Rules =
        Sections.SelectMany(s => s.Rules).ToDictionary(r => r.Id);

    private static RuleSection[] Load()
    {
        using var stream = typeof(WindowsCatalog).Assembly.GetManifestResourceStream("TayaGioc.WindowsCatalog")
            ?? throw new InvalidDataException("缺少优化规则。");
        var catalog = XElement.Load(stream);
        // A new predicate needs a corresponding reader. Never silently treat
        // malformed operators or untranslated source predicates as missing data.
        foreach (var rule in catalog.Descendants("rule"))
        foreach (var node in rule.Descendants())
        {
            bool valid = node.Name.LocalName switch
            {
                "Not" => node.Elements().Count() == 1,
                "test" => (bool?)node.Attribute("consensus") == true
                    ? node.Elements().Count() > 1 : node.Elements().Count() == 1,
                "Current" or "System" or "case" or "And" or "Or" => node.HasElements,
                "when" => true,
                "RegExist" or "StickyKeys" or "ScheduledTask" or "OSVersion" or "Arch" or "FileExist" or "QueryServiceStart" => !node.HasElements,
                _ => false
            };
            if (!valid) throw new InvalidDataException($"规则 {(string?)rule.Attribute("id")} 的条件 {node.Name} 未接入或结构无效。");
        }
        return catalog.Elements("section").Select(s =>
        {
            string id = (string)s.Attribute("id")!;
            return new RuleSection(id, (string)s.Attribute("name")!, (string)s.Attribute("about")!,
                s.Elements("rule").Select(r => new CatalogRule(id, r)).ToArray());
        }).ToArray();
    }

    public static string ScopeName(string scope) => scope switch
    {
        "Current" => "当前用户", "Default" => "新用户", "System" => "系统", _ => "条目"
    };

    public static string Key(string id, string scope) => id + "/" + scope;

    public static bool? VersionMatches(XElement gate, Version os)
    {
        var min = Version.Parse(gate.Value);
        int order = os.Major.CompareTo(min.Major);
        if (order == 0) order = os.Minor.CompareTo(min.Minor);
        if (order == 0 && min.Build >= 0) order = os.Build.CompareTo(min.Build);
        if (order == 0 && min.Revision > 0) return null;
        return (string?)gate.Attribute("Compare") switch
        {
            ">=" => order >= 0, "<=" => order <= 0, "<" => order < 0,
            null => order == 0, _ => null
        };
    }

    public static Dictionary<string, RuleState> Evaluate(Func<XElement, bool?>? read,
        CancellationToken token = default, ISet<XElement>? absent = null, int build = int.MaxValue)
    {
        Dictionary<string, RuleState> values = [];
        foreach (var rule in Rules.Values.Where(r => r.Alias == null))
        {
            token.ThrowIfCancellationRequested();
            bool? applies = rule.AppliesToBuild(build);
            if (applies == true && read != null && rule.Definition.Element("when") is { } when)
                applies = Condition(when, read);
            foreach (var scope in rule.Scopes)
            {
                var node = rule.Definition.Element(scope);
                RuleState state = applies == false ? new(RuleStatus.Inapplicable) :
                    scope == "Default" ? new(RuleStatus.Template) :
                    rule.PlanOnly ? new(RuleStatus.PlanOnly) :
                    rule.Unverified ? new(read == null ? RuleStatus.Offline : RuleStatus.Unknown) :
                    node == null ? new(RuleStatus.Reference) :
                    read == null ? new(RuleStatus.Offline) :
                    applies == null ? new(RuleStatus.Unknown) :
                    Read(node, read, absent, build);
                values.Add(Key(rule.Id, scope), state);
            }
        }
        return values;
    }

    private static RuleState Read(XElement node, Func<XElement, bool?> read, ISet<XElement>? absent, int build)
    {
        RuleState Unknown()
        {
            var probes = node.Descendants("RegExist").ToArray();
            return new(probes.Length > 0 && absent != null && probes.All(absent.Contains) ?
                RuleStatus.Unset : RuleStatus.Unknown);
        }
        if (node.Element("ScheduledTask") != null)
        {
            var flags = node.Elements("ScheduledTask").Select(read).ToArray();
            if (flags.Any(v => !v.HasValue)) return new(RuleStatus.Unknown);
            return new(RuleStatus.Matched, flags.All(v => v == true) ? "已启用" :
                flags.All(v => v == false) ? "已停用" : "部分启用");
        }
        if (node.Element("test") is { } test)
        {
            if ((bool?)test.Attribute("consensus") == true)
            {
                var members = test.Elements().Select(e => Condition(e, read)).ToArray();
                if (members.Any(m => !m.HasValue)) return Unknown();
                if (members.Any(m => m != members[0])) return new(RuleStatus.Mixed);
                return new(RuleStatus.Matched, (string)test.Attribute(members[0] == true ? "yes" : "no")!);
            }
            if (Condition(test, read) is not bool result) return Unknown();
            return new(RuleStatus.Matched, (string)test.Attribute(result ? "yes" : "no")!);
        }
        var results = node.Elements("case").Where(c => ((int?)c.Attribute("minBuild") ?? 0) <= build)
            .Select(c => (Label: (string)c.Attribute("label")!,
            Match: Condition(c, read), Missing: (bool?)c.Attribute("missing") == true)).ToArray();
        var hits = results.Where(c => c.Match == true).ToArray();
        if (hits.Length == 1 && results.All(c => c.Match != null)) return new(RuleStatus.Matched, hits[0].Label);
        // Only a fallback explicitly defined for a missing field can match here.
        // Denied access or an unsupported type must stay unknown.
        if (hits is [{ Missing: true }] && absent != null)
        {
            var values = node.Descendants("RegExist").ToArray();
            // A missing-value OR branch may short-circuit its own data probe.
            // All competing cases must independently confirm absence.
            var competing = node.Elements("case").Where(c => (bool?)c.Attribute("missing") != true &&
                ((int?)c.Attribute("minBuild") ?? 0) <= build).Descendants("RegExist").ToArray();
            if (competing.Length > 0 && competing.All(absent.Contains) &&
                values.Select(x => ((string?)x.Attribute("Key"),
                (string?)x.Attribute("Value"), (string?)x.Attribute("Wow64"))).Distinct().Count() == 1)
                return hits[0].Label == "跟随系统" ? new(RuleStatus.Matched, hits[0].Label) : new(RuleStatus.Unset);
        }
        return Unknown();
    }

    // Three-valued logic: an inaccessible field must not become a positive
    // result through a NOT node. A decisive sibling can still settle AND/OR.
    internal static bool? Condition(XElement node, Func<XElement, bool?> read)
    {
        string op = node.Name.LocalName;
        if (op == "Not") return node.Elements().Count() == 1 ? !Condition(node.Elements().Single(), read) : null;
        if (op is not ("when" or "test" or "case" or "And" or "Or")) return read(node);
        bool any = op == "Or", unknown = false;
        foreach (var child in node.Elements())
        {
            var match = Condition(child, read);
            if (match == any) return any;
            unknown |= match == null;
        }
        return unknown ? null : !any;
    }
}
