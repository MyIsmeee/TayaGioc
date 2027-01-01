using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;

namespace TayaGioc.Core;

public enum FieldSource { Registry64, Registry32, ServiceStart, TaskEnabled, ActiveScheme, SessionFlag }

// Only the application constructs locators. The file contains a stable field
// identity and a typed reading. Imported data never selects a query.
public sealed record FieldLocator(string Rule, string Scope, FieldSource Source, string Path, string Name)
{
    public string Id { get; } = $"{Rule}/{Scope}/{Source}/" + Convert.ToHexString(
        SHA256.HashData(Encoding.UTF8.GetBytes(Path + "\0" + Name)))[..24];
    public bool Policy => Rule == "B167" || Path.Contains(@"\Policies\", StringComparison.OrdinalIgnoreCase);
    public bool Merged => Path.StartsWith(@"HKEY_CLASSES_ROOT\", StringComparison.OrdinalIgnoreCase);
    public string Label => Source switch
    {
        FieldSource.TaskEnabled => Path + " · Enabled",
        FieldSource.ServiceStart => Path + " · Start",
        FieldSource.ActiveScheme or FieldSource.SessionFlag => Name,
        _ => $"{(Source == FieldSource.Registry32 ? 32 : 64)} 位 · {Path}\\{Name}"
    };
}

public static class FieldInventory
{
    // Freeze the v1 scope. Do not silently collect arbitrary future catalog values.
    private static readonly string[] CompositeRules =
        ["D009", "D012", "D031", "D035", "D042", "D045", "D046", "D057", "D069", "D070", "D071",
         "D072", "D073", "D074", "D075", "D108", "D113", "D147", "D149", "B057", "B053", "B060"];
    private static readonly string[] ServiceRules =
        ["D136", "D138", "D139", "D140", "D141", "D142", "D144", "B011", "B012"];
    private static readonly string[] TaskRules =
        ["B070", "B071", "B077", "B078", "B080", "B081", "B082", "B085", "B086", "B087", "B088"];

    public static IReadOnlyList<FieldLocator> All { get; } = Array.AsReadOnly(BuildV1().Distinct().ToArray());

    public static IReadOnlyList<FieldLocator> Supplement { get; } = Array.AsReadOnly<FieldLocator>(
    [
        new("D016", "Current", FieldSource.Registry64, @"HKEY_CURRENT_USER\Control Panel\Desktop", "JPEGImportQuality"),
        new("D153", "System", FieldSource.Registry64, @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Session Manager\Power", "HiberbootEnabled"),
        new("D153", "System", FieldSource.Registry64, @"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\System", "HiberbootEnabled"),
        new("D154", "System", FieldSource.Registry64, @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Power", "HibernateEnabled"),
        new("B052", "System", FieldSource.Registry64, @"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\LocationAndSensors", "DisableWindowsLocationProvider"),
        new("B096", "System", FieldSource.Registry64, @"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\AppCompat", "DisableUAR"),
        new("B059", "System", FieldSource.Registry64, @"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\VisualStudio\SQM", "OptIn")
    ]);

    private static readonly IReadOnlyList<FieldLocator> Version2 = Array.AsReadOnly<FieldLocator>(
        [.. All, .. Supplement, .. MachineEvidence.Fields, .. RegistryFields(["D122", "D123", "D126"]).Distinct()]);

    private static readonly FieldLocator DiagTrack = new("B062", "System", FieldSource.ServiceStart, "DiagTrack", "Start");
    public static IReadOnlyList<FieldLocator> Services { get; } = Array.AsReadOnly<FieldLocator>(
        [.. All.Where(f => f.Source == FieldSource.ServiceStart), DiagTrack]);
    public static IReadOnlyList<FieldLocator> Delayed { get; } = Array.AsReadOnly(Services.Select(f =>
        new FieldLocator(f.Rule, f.Scope, FieldSource.Registry64,
            @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Services\" + f.Path, "DelayedAutoStart")).ToArray());
    public static IReadOnlyList<FieldLocator> AdditionalPolicies { get; } = Array.AsReadOnly<FieldLocator>(
    [
        RegistryFields(["D004"]).Single(f => f.Scope == "Current"),
        new("D004", "System", FieldSource.Registry64, @"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\Explorer", "DisableNotificationCenter"),
        new("B064", "Current", FieldSource.Registry64, @"HKEY_CURRENT_USER\SOFTWARE\Policies\Microsoft\Windows\DataCollection", "AllowTelemetry")
    ]);

    public const int LatestVersion = 3;
    public static IReadOnlyList<FieldLocator> Latest { get; } = Array.AsReadOnly<FieldLocator>(
        [.. Version2, DiagTrack, .. Delayed, .. AdditionalPolicies]);

    public static IReadOnlyList<FieldLocator> ForVersion(int version) => version switch
    {
        1 => All,
        2 => Version2,
        3 => Latest,
        _ => throw new InvalidDataException("不支持此字段记录版本。")
    };

    private static IEnumerable<FieldLocator> RegistryFields(string[] rules)
    {
        foreach (var id in rules)
        {
            var rule = WindowsCatalog.Rules[id];
            foreach (string scope in rule.Scopes.Where(s => s != "Default"))
            foreach (var query in rule.Definition.Element(scope)!.Descendants("RegExist"))
            {
                if (query.Attribute("Value") is not { } field) continue;
                var source = (string?)query.Attribute("Wow64") switch
                {
                    "True" => FieldSource.Registry32, null => FieldSource.Registry64,
                    _ => throw new InvalidDataException("字段视图尚未核对。")
                };
                yield return new(id, scope, source, (string)query.Attribute("Key")!, field.Value);
            }
        }
    }

    private static IEnumerable<FieldLocator> BuildV1()
    {
        foreach (var rule in WindowsPreferences.Rules)
        foreach (string name in rule.Fields)
            yield return new(rule.Id, "Current", FieldSource.Registry64,
                @"HKEY_CURRENT_USER\" + rule.ProfileKey, name);
        foreach (var field in RegistryFields(CompositeRules))
            yield return field;
        foreach (var id in ServiceRules)
        {
            var service = WindowsCatalog.Rules[id].Definition.Descendants("QueryServiceStart")
                .Attributes("Name").Select(a => a.Value).Distinct().Single();
            yield return new(id, "System", FieldSource.ServiceStart, service, "Start");
        }
        foreach (var id in TaskRules)
        foreach (string task in WindowsCatalog.Rules[id].TaskNames)
            yield return new(id, "System", FieldSource.TaskEnabled, task, "Enabled");
        yield return new("POWER-01", "System", FieldSource.ActiveScheme, "", "PowerGetActiveScheme");
        yield return new("B135", "Current", FieldSource.SessionFlag, "", "SKF_STICKYKEYSON");
    }
}
