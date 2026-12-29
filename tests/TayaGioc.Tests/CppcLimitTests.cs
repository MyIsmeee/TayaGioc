using TayaGioc.Core;

static class CppcLimitTests
{
    public static void Run(Action<bool, string> check)
    {
        const string sku = "AMD Ryzen 5 9600X 6-Core Processor";
        var signature = CpuSignature.Decode("AuthenticAMD", 0x00b40f40);
        // Reverse the Windows indices and sibling order. The APIC IDs of
        // different cores deliberately share their low byte.
        var rows = Enumerable.Range(0, 6).Select(i => new CpuCoreMap(0, 10 - 2 * i, [2 * i, 2 * i + 1],
            [(uint)(257 + i * 256), (uint)(256 + i * 256)], i, 0)).ToArray();
        var details = new CpuDetails(signature, [], [], rows);
        Dictionary<uint, ulong> cap1 = [];
        Dictionary<uint, ulong?> cap2 = [];
        for (int i = 0; i < rows.Length; i++)
        foreach (uint apic in rows[i].Apic)
        {
            cap1.Add(apic, 0xBE804010UL + (ulong)i * 0x01000001UL);
            cap2.Add(apic, 100UL);
        }

        Dictionary<int, CppcThreadLimit[]> Map() => CppcLimits.Map(details, sku, cap1, cap2);
        static ulong Mirror(ulong value) => value | value << 32;
        uint a = rows[0].Apic[0], b = rows[0].Apic[1];
        cap1[a] = Mirror(cap1[b]);
        cap2[a] = Mirror(190);
        cap2[b] = 16;
        var valid = Map();
        check(valid.Count == 6 && valid[10].SequenceEqual([new CppcThreadLimit(a, 190, null), new(b, 16, null)]),
            "CAP2 accepts independent SMT endpoints, including a mirrored upper dword and a level below nonlinear");
        check(rows.All(row => valid[row.WindowsCore].Select(t => t.Apic).SequenceEqual(row.Apic)) &&
            valid[0].All(t => t is { Maximum: 100, Reason: null }), "Keep full APIC IDs in topology order");
        cap2[rows[1].Apic[0]] = 191;
        cap2[rows[1].Apic[1]] = 16;
        var next = Map()[8];
        check(next[0].Maximum == 191 && next[1].Maximum is null && !string.IsNullOrWhiteSpace(next[1].Reason),
            "Each thread uses the limits of its own Windows core");
        cap2[rows[1].Apic[1]] = 17;
        foreach (ulong? raw in new ulong?[]
        {
            null, 0, 15, 191, 256 + 100, Mirror(256 + 100), (101UL << 32) | 100, (1UL << 63) | 100, ulong.MaxValue
        })
        {
            cap2[a] = raw;
            var invalid = Map();
            check(invalid.Count == 6 && invalid[10][0] is { Maximum: null } missing && missing.Apic == a &&
                !string.IsNullOrWhiteSpace(missing.Reason) && invalid[10][1] == new CppcThreadLimit(b, 16, null) &&
                invalid.Values.SelectMany(t => t).Count(t => t.Maximum.HasValue && t.Reason is null) == 11,
                $"Isolate a missing or invalid CAP2 reading ({raw:X}) to its APIC ID");
        }
        var failed = cap2.Keys.ToDictionary(id => id, _ => (ulong?)null);
        var missingAll = CppcLimits.Map(details, sku, cap1, failed);
        check(missingAll.Count == 6 && rows.All(row => missingAll[row.WindowsCore].Select(t => t.Apic)
            .SequenceEqual(row.Apic)) && missingAll.Values.SelectMany(t => t)
            .All(t => t.Maximum is null && !string.IsNullOrWhiteSpace(t.Reason)),
            "Twelve failed reads retain all thread identities and reasons");

        cap2.Remove(a);
        check(Map().Count == 0, "A missing key is distinct from a failed CAP2 read");
        cap2[a & 255] = 100;
        check(Map().Count == 0, "A foreign APIC ID with the same low byte cannot replace a missing thread");
        cap2[a] = 100;
        check(Map().Count == 0 && CppcCapabilities.Map(details, sku, cap1).Count == 6,
            "Extra CAP2 keys invalidate only CAP2");
        cap2.Remove(a & 255);

        bool Reject(CpuDetails changed, string name = sku) => CppcLimits.Map(changed, name, cap1, cap2).Count == 0;
        var later = details with { Signature = signature with { Stepping = 1 } };
        var otherDie = details with { Map = rows.Select(c => c with { Die = 1 }).ToArray() };
        check(Reject(later) && Reject(otherDie) && CppcCapabilities.Map(later, sku, cap1).Count == 6 &&
            CppcCapabilities.Map(otherDie, sku, cap1).Count == 6, "Stepping zero and die zero apply only to CAP2");
        check(Reject(details, "AMD Ryzen 5 9600X3D") && Reject(details with { Signature = null }) &&
            Reject(details with { Signature = signature with { Model = 0x45 } }) &&
            Reject(details with { Signature = signature with { Family = 0x19 } }), "Require the exact CAP2 processor");
        check(Reject(details with { Map = rows[..5] }) &&
            Reject(details with { Map = [rows[0] with { Apic = [a, a] }, .. rows[1..]] }) &&
            Reject(details with { Map = [rows[0] with { Group = 1 }, .. rows[1..]] }),
            "CAP2 inherits CAP1 topology checks");
        cap1[a] = cap1[b] = 0xFF804001;
        cap2[a] = 255;
        cap2[b] = Mirror(1);
        check(Map()[10].SequenceEqual([new CppcThreadLimit(a, 255, null), new(b, 1, null)]),
            "Allow the full nonzero byte range when CAP1 permits it");
        cap1[a] = cap1[b] + 1;
        check(Map().Count == 0, "A CAP1 sibling disagreement invalidates CAP2 association");
        cap1.Remove(a);
        check(Map().Count == 0, "Missing CAP1 prevents interpretation of otherwise complete CAP2");
    }
}
