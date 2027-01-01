using System.Buffers.Binary;
using System.Runtime.InteropServices;
using TayaGioc.Core;

namespace TayaGioc.Windows;

// These values are useful for inspection, but cannot be mapped to a
// wallpaper preset, a hibernation file type or the last startup method.
public sealed record WindowsSupplement(DwordEvidence WallpaperQuality, DwordEvidence FastStartup,
    DwordEvidence FastStartupPolicy, DwordEvidence Hibernate, DwordEvidence LocationProviderPolicy,
    DwordEvidence StepsRecorderPolicy, DwordEvidence VisualStudioPolicy)
{
    public IReadOnlyDictionary<string, DwordEvidence> Machine { get; init; } =
        new Dictionary<string, DwordEvidence>();
    public DwordEvidence DiagnosticUser { get; init; } = new(null, "未读取");
    public DwordEvidence NotificationSystem { get; init; } = new(null, "未读取");
    public uint? ProductType { get; init; }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern bool GetProductInfo(uint major, uint minor, uint spMajor, uint spMinor, out uint productType);

    public static WindowsSupplement Read()
    {
        using var session = new SettingsReadSession(CancellationToken.None);
        return Read(session);
    }

    internal static WindowsSupplement Read(SettingsReadSession session)
    {
        DwordEvidence Query(FieldLocator field) => Decode(session.Registry(field.Path, field.Name));
        DwordEvidence ReadValue(string id, bool policy = false) =>
            Query(FieldInventory.Supplement.Single(f => f.Rule == id && f.Policy == policy));

        return new(ReadValue("D016"), ReadValue("D153"), ReadValue("D153", true), ReadValue("D154"),
            ReadValue("B052", true), ReadValue("B096", true), ReadValue("B059", true))
        {
            Machine = MachineEvidence.Fields.ToDictionary(field => field.Rule, Query),
            DiagnosticUser = Query(FieldInventory.AdditionalPolicies.Single(f => f.Rule == "B064" && f.Scope == "Current")),
            NotificationSystem = Query(FieldInventory.AdditionalPolicies.Single(f => f.Rule == "D004" && f.Scope == "System")),
            ProductType = GetProductInfo(10, 0, 0, 0, out uint sku) && sku != 0 ? sku : null
        };
    }

    internal static DwordEvidence Decode(RegistryProbe field)
    {
        if (field.OpenError == 2) return new(null, "键不存在");
        if (field.OpenError == 0 && field.ValueError == 2) return new(null, "值不存在");
        int error = field.OpenError != 0 ? field.OpenError : field.ValueError;
        if (error != 0) return new(null, $"读取失败（Win32 {error}）");
        return field.Type == 4 && field.Bytes.Length == 4
            ? new(BinaryPrimitives.ReadUInt32LittleEndian(field.Bytes), null)
            : new(null, "类型或长度不符");
    }

    public string[] Describe(string id, RuleState? current = null) => id switch
    {
        "D004" => PolicyEvidence.Notifications(current, NotificationSystem),
        "B064" => PolicyEvidence.Diagnostics(DiagnosticUser, Machine.GetValueOrDefault(id) ?? new(null, "未读取"), ProductType),
        "D016" => [$"当前用户 · JPEGImportQuality    {WallpaperQuality.Label}"],
        "D153" => [$"快速启动偏好    {FastStartup.FastStartupLabel}    ·    强制策略    {FastStartupPolicy.FastStartupPolicyLabel}"],
        "D154" => [$"系统配置 · HibernateEnabled    {Hibernate.Label}"],
        "B052" => [$"系统策略 · DisableWindowsLocationProvider    {LocationProviderPolicy.MachinePolicyLabel(id)}"],
        "B096" => [$"系统策略 · DisableUAR    {StepsRecorderPolicy.MachinePolicyLabel(id)}"],
        "B059" => [$"系统策略 · OptIn    {VisualStudioPolicy.MachinePolicyLabel(id)}"],
        _ when Machine.TryGetValue(id, out var value) && MachineEvidence.Fields.SingleOrDefault(f => f.Rule == id) is { } field
            => [MachineEvidence.Describe(field, value, ProductType)],
        _ => []
    };
}
