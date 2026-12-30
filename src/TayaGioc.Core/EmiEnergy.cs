using System.Globalization;

namespace TayaGioc.Core;

/// <summary>Device and Channel identify one slot on one open handle within SessionId only.</summary>
public sealed record EmiReading(int Device, int Channel, int Version, string Oem, string Model, int Revision,
    string Name, long StartQpc, long EndQpc, ulong? EnergyPWh, ulong? Time100ns, string? Reason = null);

public sealed record EmiFrame(Guid SessionId, long Sequence, long Frequency, EmiReading[] Readings, string? Reason = null);

/// <summary>Package and Core are labels reported by EMI, with no assumed link to topology or PM slots.</summary>
public sealed record EmiPower(EmiReading Reading, int? Package, int? Core, double? Watts, ulong? DeltaPWh,
    ulong? Delta100ns, string? Reason);

public static class EmiEnergy
{
    public const int MaxDevices = 512;

    /// <summary>Validate a raw frame independently of whether an interval can be computed.</summary>
    public static void Validate(EmiFrame frame)
    {
        static bool Invalid(string? value, int max) =>
            value == null || value.Length > max || value.Any(char.IsControl);

        if (frame == null || frame.SessionId == Guid.Empty || frame.Sequence <= 0 || frame.Frequency <= 0 ||
            frame.Readings == null || frame.Readings.Length > MaxDevices * EmiMeter.MaxChannels ||
            (frame.Readings.Length == 0 ? string.IsNullOrWhiteSpace(frame.Reason) : frame.Reason != null) ||
            frame.Reason != null && Invalid(frame.Reason, 512))
            throw new InvalidDataException("EMI 会话、序号、频率或设备状态无效");

        HashSet<(int, int)> slots = [];
        Dictionary<int, EmiReading> devices = [];
        foreach (var r in frame.Readings)
        {
            if (r == null || r.Device is < 0 or >= MaxDevices || r.Channel is < 0 or >= EmiMeter.MaxChannels ||
                !slots.Add((r.Device, r.Channel)) || r.Version is < 0 or > ushort.MaxValue ||
                r.Revision is < 0 or > ushort.MaxValue || Invalid(r.Oem, 15) || Invalid(r.Model, 15) ||
                Invalid(r.Name, EmiMeter.MaxMetadataBytes / 2) || r.StartQpc < 0 || r.EndQpc < r.StartQpc ||
                r.EnergyPWh.HasValue != r.Time100ns.HasValue || r.EnergyPWh.HasValue != (r.Reason == null) ||
                r.Reason != null && (Invalid(r.Reason, 512) || string.IsNullOrWhiteSpace(r.Reason)))
                throw new InvalidDataException("EMI 设备、通道、读取时标或计数状态无效");

            // Failure before metadata is available has no measurement request or channel name.
            if (r.Name.Length == 0)
            {
                if (r.Reason == null || r.Channel != 0 || r.Oem != "" || r.Model != "" ||
                    r.Revision != 0 || r.StartQpc != 0 || r.EndQpc != 0)
                    throw new InvalidDataException("EMI 设备初始化失败记录无效");
            }
            else if (string.IsNullOrWhiteSpace(r.Name) || r.EndQpc == 0 || r.Version is not (1 or 2) ||
                r.Version == 1 && r.Channel != 0)
                throw new InvalidDataException("EMI 版本或通道名称无效");

            if (devices.TryGetValue(r.Device, out var first))
            {
                if (first.Version != r.Version || first.Oem != r.Oem || first.Model != r.Model ||
                    first.Revision != r.Revision || first.StartQpc != r.StartQpc || first.EndQpc != r.EndQpc ||
                    first.Reason != r.Reason || first.Name.Length == 0 || r.Name.Length == 0)
                    throw new InvalidDataException("同一 EMI 设备的来源或读取窗口不一致");
            }
            else devices.Add(r.Device, r);
        }
    }

    private static (int? Package, int? Core) Identify(string name)
    {
        static bool Index(string field, string prefix, out int index)
        {
            index = 0;
            return field.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(field.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out index);
        }

        var fields = name.Split('_', 5);
        if (fields.Length is not (3 or 4) || !fields[0].Equals("RAPL", StringComparison.OrdinalIgnoreCase) ||
            !Index(fields[1], "Package", out var package)) return default;
        if (fields.Length == 3 && fields[2].Equals("PKG", StringComparison.OrdinalIgnoreCase))
            return (package, null);
        if (fields.Length == 4 && fields[3].Equals("CORE", StringComparison.OrdinalIgnoreCase) &&
            Index(fields[2], "Core", out var core)) return (package, core);
        return default;
    }

    public static EmiPower[] Difference(EmiFrame? previous, EmiFrame current)
    {
        Validate(current);
        if (previous != null) Validate(previous);
        var before = previous?.Readings.ToDictionary(r => (r.Device, r.Channel));
        var domains = current.Readings.Select(r => Identify(r.Name)).ToArray();
        var counts = domains.CountBy(d => d).ToDictionary();
        var priorCounts = previous?.Readings.CountBy(r => Identify(r.Name)).ToDictionary();
        var result = new EmiPower[current.Readings.Length];
        for (int i = 0; i < result.Length; i++)
        {
            var r = current.Readings[i];
            var domain = domains[i];
            EmiPower Missing(string reason) => new(r, domain.Package, domain.Core, null, null, null, reason);

            if (r.Reason != null) result[i] = Missing(r.Reason);
            else if (!domain.Package.HasValue) result[i] = Missing("未识别为 EMI 封装或单核通道");
            else if (counts[domain] > 1) result[i] = Missing("EMI 同一计量域存在多个通道");
            else if (previous == null) result[i] = Missing("等待下一次 EMI 读数");
            else if (previous.SessionId != current.SessionId || previous.Frequency != current.Frequency ||
                current.Sequence - 1 != previous.Sequence) result[i] = Missing("EMI 会话、频率或读取序号不连续");
            else if (priorCounts!.GetValueOrDefault(domain) > 1) result[i] = Missing("上次 EMI 计量域有歧义");
            else if (!before!.TryGetValue((r.Device, r.Channel), out var a) || a.Reason != null)
                result[i] = Missing("缺少上次 EMI 读数");
            else if (a.Name != r.Name || a.Oem != r.Oem || a.Model != r.Model ||
                a.Version != r.Version || a.Revision != r.Revision) result[i] = Missing("EMI 通道来源改变");
            else if (r.StartQpc < a.EndQpc || r.EndQpc <= a.EndQpc) result[i] = Missing("EMI 读取窗口不连续");
            else if (r.Time100ns <= a.Time100ns) result[i] = Missing("EMI 设备时间未前进");
            else if (r.EnergyPWh < a.EnergyPWh) result[i] = Missing("EMI 能量计数回退");
            else
            {
                // 1 pWh = 3.6e-9 J. Keep full-width deltas. QPC brackets the call, not the metering period.
                ulong energy = r.EnergyPWh!.Value - a.EnergyPWh!.Value;
                ulong time = r.Time100ns!.Value - a.Time100ns!.Value;
                result[i] = new(r, domain.Package, domain.Core, 0.036 * energy / time, energy, time, null);
            }
        }
        return result;
    }
}
