using System.Buffers.Binary;
using TayaGioc.Core;

static class CpuDetailsTests
{
    public static void Run(Action<bool, string> check)
    {
        const string sku = "AMD Ryzen 5 9600X 6-Core Processor";
        var signature = CpuSignature.Decode("AuthenticAMD", 0x00b40f40);
        check(signature is { Family: 26, Model: 68, Stepping: 0 } && signature.Matches9600X(sku),
            "Extended family and model decoded");
        check(!signature.Matches9600X("AMD Ryzen 5 9600X3D") &&
              !(signature with { Model = 0x45 }).Matches9600X(sku), "SKU and signature both required");

        check(CpuDetails.TotalCoreWatts(2, [(2, 1.5), (1, 0)]) == 1.5, "Full power sum includes zero");
        check(CpuDetails.TotalCoreWatts(2, [(1, 1), (1, 2)]) is null &&
              CpuDetails.TotalCoreWatts(2, [(1, 1)]) is null &&
              CpuDetails.TotalCoreWatts(2, [(1, 1), (3, 2)]) is null, "No incomplete or ambiguous sum");
        check(CpuDetails.TotalCoreWatts(1, [(1, double.NaN)]) is null &&
              CpuDetails.TotalCoreWatts(1, [(1, null)]) is null, "No invalid power sum");
        var temps = CpuDetails.CcdReadings([("CCD1 (Tdie)", 45), ("CCD3 (Tdie)", 52.5),
            ("CCDs Max (Tdie)", 52.5), ("CCD2 (Tdie)", double.NaN), ("CCD4 (Tdie)", null)]);
        check(temps.Count == 2 && temps[1] == 45 && temps[3] == 52.5, "Sparse CCDs keep their own IDs");
        check(CpuDetails.CcdReadings([("CCD1 (Tdie)", 1), ("CCD1 (Tdie)", 2), ("CCD1 (Tdie)", 3)]).Count == 0,
            "Conflicting CCD labels omitted");

        static byte[] Cache(int groups, byte level, uint size, int type)
        {
            var data = new byte[40 + groups * 16];
            data[0] = 2;
            data[4] = (byte)data.Length;
            data[8] = level;
            data[10] = 64;
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(12), size);
            BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(16), type);
            data[38] = (byte)groups;
            return data;
        }
        byte[] cacheData = [.. Cache(2, 3, 32 << 20, 0), .. Cache(1, 1, 48 << 10, 2)];
        check(CpuDetails.ParseCaches(cacheData) is [{ Level: 3, Bytes: 33554432 }, { Type: 2, Bytes: 49152, LineBytes: 64 }],
            "Cache records advance by size, not group count");
        check(CpuDetails.ParseCaches(cacheData.AsSpan(0, cacheData.Length - 1)).Length == 0,
            "Truncated cache results discarded");
        cacheData[38] = 3;
        check(CpuDetails.ParseCaches(cacheData).Length == 0, "Invalid cache affinity count");

        CoreRow[] cores = [new(0, 4, [1, 0], 0), new(1, 4, [0], 0)];
        CpuThreadId[] threads = [new(0, 0, 510, 7, 3), new(0, 1, 511, 7, 3), new(1, 0, 12, 1, 0)];
        var mapped = CpuDetails.MapThreads(cores, threads);
        check(mapped is [{ Apic: [511, 510], Die: 3 }, { Apic: [12] }], "Thread order, group and full APIC ID");
        check(CpuDetails.MapThreads(cores, threads[..2]).Length == 0, "Incomplete APIC collection");
        check(CpuDetails.MapThreads(cores, [.. threads[..2], threads[2] with { Apic = 510 }]).Length == 0,
            "APIC collision");
        check(CpuDetails.MapThreads(cores, [threads[0] with { AmdCore = 0 }, .. threads[1..]]).Length == 0,
            "SMT identity conflict");

        int[] ids = [7, 2, 4, 3, 0, 6];
        var rows = ids.Select((id, i) => new CpuCoreMap(0, i * 2, [i], [(uint)id], id, 0)).ToArray();
        var details = new CpuDetails(signature, [], [], rows);
        int[] complete = [2, 1, 3, 4, 5, 6];
        var order = details.SensorOrder(sku, complete);
        check(order[8] == 1 && order[0] == 6 && order[2] == 2, "Sparse AMD IDs map by rank, not row");
        check(details.SensorOrder(sku, complete[..5]).Count == 0 &&
              details.SensorOrder(sku, [1, 1, 2, 3, 4, 5]).Count == 0 &&
              details.SensorOrder("Unknown", complete).Count == 0, "Inferred association requires exact provider coverage");
        rows[0] = rows[0] with { AmdCore = rows[1].AmdCore };
        check(details.SensorOrder(sku, complete).Count == 0, "Duplicate AMD IDs suppress inference");
    }
}
