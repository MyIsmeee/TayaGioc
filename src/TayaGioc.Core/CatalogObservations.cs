namespace TayaGioc.Core;

// Additional observations are scoped to a single read. They never participate
// in selecting a goal or substituting a process preference for a user setting.
public sealed class CatalogObservations
{
    public Dictionary<string, string> Tasks { get; } = [];
    public Dictionary<string, HashSet<string>> Missing { get; } = [];
    public string CliProcess { get; }

    public CatalogObservations(string? processValue)
    {
        CliProcess = processValue switch
        {
            null => "未设置",
            "1" => "1",
            "0" => "0",
            _ when processValue.Equals("true", StringComparison.OrdinalIgnoreCase) => "true",
            _ when processValue.Equals("false", StringComparison.OrdinalIgnoreCase) => "false",
            _ => "未识别"
        };
    }

    public void RecordMissing(string key, string reason)
    {
        if (!Missing.TryGetValue(key, out var reasons)) Missing.Add(key, reasons = []);
        reasons.Add(reason);
    }

    public string[] Describe(CatalogRule rule)
    {
        if (rule.TaskGroup)
            return rule.TaskNames.Select(name => $"{Tasks.GetValueOrDefault(name, "未读取")}    {name}").ToArray();
        return rule.Id == "B057" ? [$"本程序进程环境    {CliProcess}    ·    不参与用户配置判定"] : [];
    }
}
