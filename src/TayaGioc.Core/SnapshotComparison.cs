using System.Globalization;

namespace TayaGioc.Core;

public sealed record SnapshotChange(string Field, string Current, string Other);

public static class SnapshotComparison
{
    // Compare reported configuration only. Never treat timestamps, warnings or ordering as hardware changes.
    public static IReadOnlyList<SnapshotChange> Compare(Snapshot current, Snapshot other)
    {
        SnapshotCodec.Validate(current);
        SnapshotCodec.Validate(other);
        var changes = new List<SnapshotChange>();
        static string Display(string? value) => string.IsNullOrWhiteSpace(value) ? "未读取" : value.Trim();
        void Add(string label, string? a, string? b)
        {
            if (!string.Equals(a?.Trim(), b?.Trim(), StringComparison.Ordinal))
                changes.Add(new(label, Display(a), Display(b)));
        }
        static string? Number(int? n) => n?.ToString(CultureInfo.InvariantCulture);
        static string? Availability(bool? flag) => flag switch { true => "可见", false => "未发现", _ => null };
        Add("处理器", current.CpuName, other.CpuName);
        Add("插槽", current.Socket, other.Socket);
        Add("物理核心", Number(current.PhysicalCores), Number(other.PhysicalCores));
        Add("逻辑线程", Number(current.LogicalCount), Number(other.LogicalCount));
        Add("主板", current.Board, other.Board);
        Add("BIOS", current.Bios, other.Bios);
        Add("系统", current.Os, other.Os);
        Add("显卡", current.Gpu, other.Gpu);
        Add("活动电源计划", current.ActivePowerPlan, other.ActivePowerPlan);
        Add("电源计划数", Number(current.PowerPlans), Number(other.PowerPlans));
        Add("AMD_ACPI", Availability(current.AmdAcpiActive), Availability(other.AmdAcpiActive));
        Add("WHEA 提供方", Availability(current.WheaAvailable), Availability(other.WheaAvailable));

        static string Topology(Snapshot data) => string.Join(" · ", data.Cores.OrderBy(c => c.Group).ThenBy(c => c.WindowsCore)
            .Select(c => $"G{c.Group}/C{c.WindowsCore} [{string.Join(",", c.LogicalProcessors.Order())}] LLC {c.CacheIndex}"));
        Add("核心拓扑", Topology(current), Topology(other));

        // A locator alone is often repeated across channels. For ambiguous positions compare multisets.
        static (string Bank, string Locator) Key(DimmRow d) => (d.Bank.Trim(), d.Locator.Trim());
        static IEnumerable<DimmRow> Modules(IEnumerable<DimmRow> rows) => rows.Select(d => d with
        {
            Bank = "", Locator = "", Manufacturer = d.Manufacturer.Trim(), PartNumber = d.PartNumber.Trim()
        });
        static string Describe(IEnumerable<DimmRow> rows) => string.Join("  /  ", rows.Select(d =>
            $"{Display(d.Manufacturer)} · {Display(d.PartNumber)} · {d.CapacityBytes} B · 类型 {Number(d.MemoryType) ?? "—"} · " +
            $"配置速度 {Number(d.ConfiguredSpeed) ?? "—"} · {Number(d.ConfiguredVoltageMv) ?? "—"} mV").Order(StringComparer.Ordinal));
        var left = current.Dimms.ToLookup(Key);
        var right = other.Dimms.ToLookup(Key);
        foreach (var pos in left.Select(g => g.Key).Union(right.Select(g => g.Key)))
        {
            // Display strings can collide, e.g. when a manufacturer contains spaces.
            var a = Modules(left[pos]).CountBy(d => d).ToHashSet();
            if (!a.SetEquals(Modules(right[pos]).CountBy(d => d)))
                changes.Add(new($"内存 {pos.Bank} {pos.Locator}", Display(Describe(left[pos])), Display(Describe(right[pos]))));
        }
        return changes;
    }
}
