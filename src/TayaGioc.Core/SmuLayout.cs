using System.Runtime.InteropServices;

namespace TayaGioc.Core;

/// <summary>Validated occupancy of one Granite Ridge CCD. Slot numbers are zero-based.</summary>
public sealed record SmuLayout(byte DisabledMask, int[] ActiveSlots, int? MemoryMHz)
{
    public const uint TableVersion = 0x00620105;
    // The version's documented size is 1828 bytes. The module reads whole
    // 64-bit cells and has no size query. Stop after the eight clock lanes.
    public const int PrefixBytes = 1336;

    public SmuPower? PowerCandidates { get; init; }

    // Compare the original words, including NaN payloads. The older copy is
    // only a freshness check and must never supply a missing measurement.
    public static SmuLayout? DecodeCopy(uint version, uint ccd, uint fuse,
        ReadOnlySpan<long> prior, ReadOnlySpan<long> current)
    {
        const int cells = PrefixBytes / sizeof(long);
        if (prior.Length != cells || current.Length != cells || prior.SequenceEqual(current)) return null;
        var prefix = MemoryMarshal.Cast<long, float>(current);
        var layout = Decode(version, ccd, fuse, prefix);
        return layout == null ? null : layout with { PowerCandidates = SmuPower.Decode(version, prefix) };
    }

    public static SmuLayout? Decode(uint version, uint ccd, uint fuse, ReadOnlySpan<float> prefix)
    {
        if (version != TableVersion || prefix.Length != PrefixBytes / 4 || ccd == uint.MaxValue ||
            ((ccd >> 22) & 3 & ~(ccd >> 30)) != 1 || fuse == uint.MaxValue) return null;
        byte mask = (byte)(fuse & 255);
        List<int> slots = [];
        for (int i = 0; i < 8; i++)
        {
            // Inactive slots can still contain nonzero temperatures.
            float ghz = prefix[325 + i];
            if ((mask & (1 << i)) == 0)
            {
                if (ghz is not (>= 0.1f and <= 8)) return null;
                slots.Add(i);
            }
            else if (ghz != 0) return null;
        }
        if (slots.Count != 6) return null;
        float memory = prefix[79];
        return new(mask, slots.ToArray(), memory is >= 400 and <= 10000 && memory == MathF.Truncate(memory)
            ? (int)memory : null);
    }

    // Dense CPUID numbers refer to enabled cores. Do not renumber an
    // unrelated sparse topology or equate the derived slots to BIOS IDs.
    public Dictionary<int, int> SlotOrder(CpuDetails details, string name)
    {
        if (details.Signature?.Matches9600X(name) != true || details.Map.Length != 6 ||
            details.Map.Any(c => c.Group != 0 || c.Die != 0 || c.Apic.Length != 2 || c.Logical.Length != 2) ||
            details.Map.SelectMany(c => c.Apic).Distinct().Count() != 12 ||
            details.Map.SelectMany(c => c.Logical).Distinct().Count() != 12 ||
            details.Map.DistinctBy(c => c.WindowsCore).Count() != 6 || ActiveSlots.Length != 6 ||
            !ActiveSlots.SequenceEqual(Enumerable.Range(0, 8).Where(i => (DisabledMask & (1 << i)) == 0))) return [];

        var ordered = details.Map.OrderBy(c => c.AmdCore).ToArray();
        var ids = ordered.Select(c => c.AmdCore ?? -1).ToArray();
        if (!ids.SequenceEqual(Enumerable.Range(0, 6)) && !ids.SequenceEqual(ActiveSlots)) return [];
        return ordered.Select((c, i) => (c.WindowsCore, Slot: ActiveSlots[i])).ToDictionary();
    }
}
