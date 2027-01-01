using System.Buffers.Binary;
using TayaGioc.Core;

namespace TayaGioc.Windows;

// These values are useful for inspection, but cannot be mapped to a
// wallpaper preset, a hibernation file type or the last startup method.
public sealed record WindowsSupplement(DwordEvidence WallpaperQuality, DwordEvidence FastStartup,
    DwordEvidence FastStartupPolicy, DwordEvidence Hibernate, DwordEvidence LocationProviderPolicy,
    DwordEvidence StepsRecorderPolicy, DwordEvidence VisualStudioPolicy)
{
    public static WindowsSupplement Read()
    {
        using var session = new SettingsReadSession(CancellationToken.None);
        return Read(session);
    }

    internal static WindowsSupplement Read(SettingsReadSession session)
    {
        DwordEvidence Query(string path, string name) => Decode(session.Registry(path, name));
        return new(
            Query(@"HKEY_CURRENT_USER\Control Panel\Desktop", "JPEGImportQuality"),
            Query(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Session Manager\Power", "HiberbootEnabled"),
            Query(@"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\System", "HiberbootEnabled"),
            Query(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Power", "HibernateEnabled"),
            Query(@"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\LocationAndSensors", "DisableWindowsLocationProvider"),
            Query(@"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows\AppCompat", "DisableUAR"),
            Query(@"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\VisualStudio\SQM", "OptIn"));
    }

    private static DwordEvidence Decode(RegistryProbe field)
    {
        if (field.OpenError == 2) return new(null, "键不存在");
        if (field.OpenError == 0 && field.ValueError == 2) return new(null, "值不存在");
        int error = field.OpenError != 0 ? field.OpenError : field.ValueError;
        if (error != 0) return new(null, $"读取失败（Win32 {error}）");
        return field.Type == 4 && field.Bytes.Length == 4
            ? new(BinaryPrimitives.ReadUInt32LittleEndian(field.Bytes), null)
            : new(null, "类型或长度不符");
    }

    public string[] Describe(string id) => id switch
    {
        "D016" => [$"当前用户 · JPEGImportQuality    {WallpaperQuality.Label}"],
        "D153" => [$"快速启动偏好    {FastStartup.FastStartupLabel}    ·    强制策略    {FastStartupPolicy.FastStartupPolicyLabel}"],
        "D154" => [$"系统配置 · HibernateEnabled    {Hibernate.Label}"],
        "B052" => [$"系统策略 · DisableWindowsLocationProvider    {LocationProviderPolicy.MachinePolicyLabel(id)}"],
        "B096" => [$"系统策略 · DisableUAR    {StepsRecorderPolicy.MachinePolicyLabel(id)}"],
        "B059" => [$"系统策略 · OptIn    {VisualStudioPolicy.MachinePolicyLabel(id)}"],
        _ => []
    };
}
