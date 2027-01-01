namespace TayaGioc.Core;

public sealed record SettingsPage(string Area, string Name, PreferenceGroup? Editor, CatalogRule[] Rules)
{
    public string Path => $"{Area}  ›  {Name}";
    public PreferenceRule[] Preferences { get; } = WindowsPreferences.Rules.Where(r => r.Group == Editor).ToArray();
    public int Count => Preferences.Length + Rules.Length;
}

// Navigation is independent of definition order, scopes and persisted target IDs.
public static class WindowsMenu
{
    private static SettingsPage Page(string area, string name, params string[] ids) =>
        new(area, name, null, ids.Select(id => WindowsCatalog.Rules[id]).ToArray());

    public static IReadOnlyList<SettingsPage> Pages { get; } = Array.AsReadOnly<SettingsPage>(
    [
        Page("桌面与任务栏", "任务栏", "D001", "D002", "B108", "D006", "D007", "D008", "B118", "B115", "B121", "B113",
            "D009", "D014"),
        Page("桌面与任务栏", "托盘与通知", "D011", "D005", "B003", "D003", "D004", "D010", "B102", "D061"),
        Page("桌面与任务栏", "开始与搜索", "D023", "D024", "D029", "B112", "B119", "B114", "D034", "D140"),
        Page("桌面与任务栏", "桌面图标", "D063", "D064", "D065", "D066", "D067", "D068", "D047"),
        Page("桌面与任务栏", "主题与壁纸", "D012", "D013", "D015", "D016", "B116", "D059", "D060", "B132", "B137", "B138"),
        new("桌面与任务栏", "窗口效果", PreferenceGroup.Visual, []),

        new("资源管理器", "文件显示", PreferenceGroup.Explorer, []),
        Page("资源管理器", "文件夹选项", "D036", "D038", "D048", "D050", "D051", "D052", "D053", "D054", "D049"),
        Page("资源管理器", "导航窗格", "D075", "D074", "D069", "D070", "D071", "D072", "D073", "D055", "D056", "B110"),
        Page("资源管理器", "此电脑", "D044", "D045", "D046"),
        Page("资源管理器", "图标与快捷方式", "D039", "D040", "D041", "D043"),

        Page("右键菜单", "样式与新建", "B103", "D062", "B100", "D082", "D083", "D084", "B122"),
        Page("右键菜单", "文件操作", "D042", "D077", "D078", "D079", "D080", "D081", "D085", "D088", "D093", "D098"),
        Page("右键菜单", "系统工具", "B124", "B125", "B126", "B127", "B128"),
        Page("右键菜单", "共享与同步", "D087", "D089", "D090", "D091", "D092", "D094", "D095"),
        Page("右键菜单", "应用入口", "D076", "D099", "D096", "D097", "D086", "D147"),

        new("输入与设备", "鼠标与键盘", PreferenceGroup.Input, []),
        Page("输入与设备", "输入法", "D117", "D118", "D119", "D120", "D057", "D058", "B134", "B136"),
        Page("输入与设备", "辅助与兼容", "B135", "B033", "B163", "B165"),
        Page("输入与设备", "硬件与音频", "B144", "B146", "B129", "B160", "B094"),

        Page("游戏与性能", "游戏与录制", "B006", "B005", "D031", "B004"),
        Page("游戏与性能", "显卡", "B007", "B147", "B158", "B049"),
        Page("游戏与性能", "调度与缓存", "B022", "B011", "B164", "B162", "B166", "B167"),

        new("电源与启动", "电源计划", PreferenceGroup.Power, []),
        Page("电源与启动", "休眠与启动", "D154", "D153", "B151", "B123", "D151"),
        Page("电源与启动", "登录启动", "B099", "B142"),
        Page("电源与启动", "外部计划", "B159", "B156", "B157"),

        Page("账户与隐私", "登录与锁屏", "B101", "D027", "D032", "D035", "D160"),
        Page("账户与隐私", "同步与活动", "B095", "B055", "B024", "B093", "B097", "D033"),
        Page("账户与隐私", "广告与建议", "B054", "D028", "D026", "D030", "B120", "B072"),
        Page("账户与隐私", "定位与传感器", "B052", "B053", "B075", "B056"),
        Page("账户与隐私", "诊断数据", "B062", "B063", "B064", "B065", "B066", "B067", "B068", "B069", "D143", "B073",
            "B074", "B057", "B058", "B059", "B060"),

        Page("应用权限", "个人资料", "B176", "B178", "B177", "B175", "B174", "B171"),
        Page("应用权限", "通信", "B185", "B186", "B188"),
        Page("应用权限", "文件与媒体", "B173", "B181", "B182", "B180"),
        Page("应用权限", "设备与位置", "B179", "B170", "B172", "B183", "B184", "B187", "B189"),

        Page("网络与安全", "连接与共享", "B145", "B098", "D132", "D134", "D135", "D139", "D142", "B050"),
        Page("网络与安全", "防火墙与防护", "D133", "B190", "D022", "B039", "B041", "B042", "B035"),
        Page("网络与安全", "权限与信誉", "D017", "D018", "D021", "D019", "D020", "B038", "B032"),
        Page("网络与安全", "硬件安全", "B043", "B044", "B045", "B046", "B047", "B048", "B191", "B168", "B169"),

        Page("更新与维护", "系统更新", "D121", "D122", "D123", "D124", "D125", "D126", "B016", "B019", "B020", "D150"),
        Page("更新与维护", "服务与后台", "D136", "D137", "D138", "D141", "D144", "B012", "B025", "B140", "B141", "B143"),
        Page("更新与维护", "计划任务", "D145", "B070", "B071", "B077", "B078", "B079", "B080", "B081", "B082", "B083", "B084",
            "B085", "B086", "B087", "B088", "B089", "B090", "B091"),
        Page("更新与维护", "存储与清理", "B026", "B027", "B028", "B149"),
        Page("更新与维护", "日志与故障", "D152", "D159", "D155", "D156", "D157", "D158", "D161", "B023", "B029", "B096", "B013"),

        Page("应用与组件", "商店与组件", "B009", "B018", "D025", "B017", "B139", "B148"),
        Page("应用与组件", "记事本与压缩", "D130", "D131", "D146"),
        Page("应用与组件", "照片与媒体", "D149", "D148"),
        Page("应用与组件", "Edge", "B008", "D100", "D101"),
        Page("应用与组件", "IE 浏览选项", "D102", "D103", "D104", "D105", "D106", "D107", "D108", "D112", "D113", "D114", "D116"),
        Page("应用与组件", "IE 保护与更新", "D109", "D110", "D111", "D115", "D127", "D128", "D129"),
    ]);

    public sealed record Entry(string Id, string Name, SettingsPage Page, CatalogRule? MatchedAlias = null)
    {
        public string DisplayName(PreferenceSnapshot data)
        {
            if (MatchedAlias?.Plan is not Guid plan) return Name;
            var active = data.Get(Id).Current?.Scheme;
            string status = active == null ? "列表不可用" : active == plan ? "活动" :
                data.Schemes.Any(p => p.Id == plan) ? "已列出" : "未列出";
            return $"{Name}\n{MatchedAlias.Title} · {status}";
        }
    }

    private sealed record Indexed(Entry Item, string[] Fields, CatalogRule[] Aliases);
    private static readonly Indexed[] Entries = Index().ToArray();
    public static IReadOnlyList<Entry> All { get; } = Array.AsReadOnly(Entries.Select(e => e.Item).ToArray());
    private static readonly Dictionary<string, SettingsPage> Locations = Entries.ToDictionary(e => e.Item.Id, e => e.Item.Page);

    private static IEnumerable<Indexed> Index()
    {
        var aliases = WindowsCatalog.Rules.Values.Where(r => r.Alias != null).ToLookup(r => r.Alias);
        var evidence = FieldInventory.Latest.Where(f => f.Source == FieldSource.Registry64)
            .ToLookup(f => f.Rule, f => f.Name);
        var services = FieldInventory.Services.ToLookup(f => f.Rule, f => f.Path);
        foreach (var page in Pages)
        {
            Indexed Item(string id, string name, string[] fields) =>
                new(new(id, name, page), fields, aliases[id].ToArray());

            foreach (var rule in page.Preferences)
                yield return Item(rule.Id, rule.Name, [rule.Source, rule.Scope, rule.Impact, .. rule.Fields]);
            foreach (var rule in page.Rules)
                yield return Item(rule.Id, rule.Title, [.. rule.Fields, .. rule.TaskNames, .. services[rule.Id],
                    .. evidence[rule.Id].Except(rule.Fields),
                    rule.Id switch
                    {
                        "D004" => "操作中心图标 · 组件策略", "D036" => "快速访问",
                        "B057" => ".NET 使用情况数据", "B141" => "服务一览", _ => ""
                    }]);
        }
    }

    public static SettingsPage ForRule(string id) => Locations[id];

    // A partial parent name alone must not pull in unrelated sibling pages.
    // Match all terms against a single destination and at most one of its aliases.
    private static int Rank(Indexed index, CatalogRule? alias, string[] words)
    {
        const StringComparison comparison = StringComparison.OrdinalIgnoreCase;
        static bool HasField(string[] fields, string word)
        {
            foreach (string field in fields)
                if (field.Contains(word, comparison)) return true;
            return false;
        }

        var entry = index.Item;
        int score = 0;
        foreach (var word in words)
        {
            if (entry.Id.Equals(word, comparison) || alias?.Id.Equals(word, comparison) == true) continue;
            if (entry.Name.Equals(word, comparison)) score += 1;
            else if (entry.Name.Contains(word, comparison)) score += 2;
            else if (alias?.Title.Contains(word, comparison) == true) score += 3;
            else if (entry.Id.Contains(word, comparison) || alias?.Id.Contains(word, comparison) == true ||
                HasField(index.Fields, word)) score += 4;
            else if (entry.Page.Name.Contains(word, comparison)) score += 5;
            else if (entry.Page.Area.Equals(word, comparison)) score += 6;
            else return int.MaxValue;
        }
        return score;
    }

    public static Entry[] Search(string query)
    {
        string[] words = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return [];
        List<(int Rank, Entry Item)> matches = [];
        foreach (var index in Entries)
        {
            int best = Rank(index, null, words);
            CatalogRule? matched = null;
            foreach (var alias in index.Aliases)
            {
                int rank = Rank(index, alias, words);
                if (rank < best) (best, matched) = (rank, alias);
                else if (rank == best) matched = null; // A broad term may match several plans.
            }
            if (best != int.MaxValue)
                matches.Add((best, matched == null ? index.Item : index.Item with { MatchedAlias = matched }));
        }
        return matches.OrderBy(m => m.Rank).Select(m => m.Item).ToArray();
    }
}
