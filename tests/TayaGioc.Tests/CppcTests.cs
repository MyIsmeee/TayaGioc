using TayaGioc.Core;

static class CppcTests
{
    public static void Run(Action<bool, string> check)
    {
        const string sku = "AMD Ryzen 5 9600X 6-Core Processor";
        var signature = CpuSignature.Decode("AuthenticAMD", 0x00b40f40);
        int[] ids = [7, 2, 4, 3, 0, 6];
        var rows = ids.Select((id, i) => new CpuCoreMap(0, 10 - 2 * i, [2 * i, 2 * i + 1],
            [(uint)(2 * id + 257), (uint)(2 * id + 256)], id, 0)).ToArray();
        var details = new CpuDetails(signature, [], [], rows);
        Dictionary<uint, ulong> readings = [];
        foreach (var row in rows)
        foreach (uint apic in row.Apic)
            readings.Add(apic, 0xC0804010UL + ((ulong)row.WindowsCore << 24));

        var result = CppcCapabilities.Map(details, sku, readings);
        check(result.Count == 6 && result[10] == new CppcCapabilities(202, 128, 64, 16) &&
            result[0].Highest == 192, "CAP1 byte order and full APIC lookup by Windows core");
        check(CppcCapabilities.Map(details, "AMD Ryzen 5 9600X3D", readings).Count == 0 &&
            CppcCapabilities.Map(details with { Signature = signature with { Model = 0x45 } }, sku, readings).Count == 0 &&
            CppcCapabilities.Map(details with { Signature = null }, sku, readings).Count == 0,
            "CAP1 requires both processor name and CPUID signature");
        var first = rows[0];
        bool Reject(CpuCoreMap changed) =>
            CppcCapabilities.Map(details with { Map = [changed, .. rows[1..]] }, sku, readings).Count == 0;
        check(Reject(first with { WindowsCore = rows[1].WindowsCore }) &&
            Reject(first with { AmdCore = rows[1].AmdCore }) && Reject(first with { AmdCore = null }) &&
            Reject(first with { Die = 1 }) && Reject(first with { Die = null }) && Reject(first with { Group = 1 }),
            "CAP1 requires unique core identities in one group and die");
        check(Reject(first with { Logical = [0] }) && Reject(first with { Logical = [0, 2] }) &&
            Reject(first with { Logical = [0, 64] }) && Reject(first with { Apic = first.Apic[..1] }) &&
            Reject(first with { Apic = rows[1].Apic }) && Reject(first with { Apic = [first.Apic[0], first.Apic[0]] }),
            "CAP1 requires two unique logical processors and APIC IDs per core");
        check(CppcCapabilities.Map(details with { Map = rows[..5] }, sku, readings).Count == 0,
            "CAP1 rejects incomplete topology");

        uint a = first.Apic[0], b = first.Apic[1];
        readings.Remove(a);
        check(CppcCapabilities.Map(details, sku, readings).Count == 0, "Missing SMT sibling");
        readings.Add(a & 255, readings[b]);
        check(CppcCapabilities.Map(details, sku, readings).Count == 0, "Foreign APIC cannot replace missing sibling");
        readings.Add(a, readings[b]);
        check(CppcCapabilities.Map(details, sku, readings).Count == 0, "Foreign APIC outside topology");
        readings.Remove(a & 255);
        readings[a]++;
        check(CppcCapabilities.Map(details, sku, readings).Count == 0, "Both SMT siblings must agree on every level");
        readings[a] = readings[b] | (readings[b] << 32);
        check(CppcCapabilities.Map(details, sku, readings).Count == 6, "Mirrored CAP1 upper half on one sibling");
        readings[a] ^= 1UL << 48;
        check(CppcCapabilities.Map(details, sku, readings).Count == 0, "Unexpected CAP1 upper half on one sibling");

        bool Accept(ulong raw)
        {
            readings[a] = readings[b] = raw;
            return CppcCapabilities.Map(details, sku, readings).Count == 6;
        }
        check(Accept(0x80804010) && Accept(0xFF804001), "Equal highest and nominal and unsigned range");
        check(Accept(0xC0804040), "CAP1 may report the same minimum and lowest nonlinear level");
        check(!Accept(0x7F804010) && !Accept(0xC0808010) && !Accept(0xC0804041) && !Accept(0xC0804000),
            "CAP1 rejects invalid ordering or zero minimum");
        check(!Accept(0) && !Accept(ulong.MaxValue) && !Accept(0x1_C0804010),
            "CAP1 rejects placeholder values and unexpected upper bits");
    }
}
