using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using TayaGioc.Core;

static class EmiEnergyTests
{
    public static void Run(Action<bool, string> check, Action<Action, string> reject)
    {
        const string package = "RAPL_Package2_PKG", core = "RAPL_Package2_Core17_CORE";
        byte[] v1 = Metadata(1, core), v2 = Metadata(2, package, core);
        var single = EmiMeter.Parse(1, v1);
        var dual = EmiMeter.Parse(2, v2);
        check(single is { Version: 1, Oem: "OEM", Model: "Model", Revision: 7, Names: [core] },
            "Read EMI v1 unit and metered hardware name at their own offsets");
        check(dual is { Version: 2, Oem: "OEM", Model: "Model", Revision: 7, Names: [package, core] },
            "Read unaligned consecutive EMI v2 channel headers");
        reject(() => EmiMeter.Parse(3, v2), "Unknown EMI version");
        reject(() => EmiMeter.Parse(1, v1[..71]), "Short v1 metadata");
        reject(() => EmiMeter.Parse(2, v2[..67]), "Short v2 metadata");
        reject(() => EmiMeter.Parse(2, v2[..^1]), "Truncated last EMI channel");
        reject(() => EmiMeter.Parse(2, v2[..(v2.Length - 6 - (core.Length + 1) * 2)]), "Missing EMI channel header");
        reject(() => EmiMeter.Parse(2, Metadata(2)), "No EMI channels");
        reject(() => EmiMeter.Parse(2, Metadata(2, "X\0Y")), "EMI name with hidden suffix");
        reject(() => EmiMeter.Parse(2, Metadata(2, "")), "Empty EMI name");
        reject(() => EmiMeter.Parse(2, new byte[EmiMeter.MaxMetadataBytes + 1]), "Oversize EMI metadata");
        v1[0] = 1;
        reject(() => EmiMeter.Parse(1, v1), "Unknown v1 unit");
        v2[^2] = 65;
        reject(() => EmiMeter.Parse(2, v2), "Unterminated EMI name");
        v2[^2] = 0;
        v2[72]++;
        reject(() => EmiMeter.Parse(2, v2), "Odd UTF-16 byte length");
        v2[72]--;
        v2[74 + (package.Length + 1) * 2] = 2;
        reject(() => EmiMeter.Parse(2, v2), "Unknown unit on second v2 channel");
        reject(() => dual.Decode(0, 1, 2, new byte[16]), "Incomplete multi-channel measurement");

        // Different device clocks and a host QPC rate unrelated to 100 ns.
        const ulong high = ulong.MaxValue - 1_000_000_000;
        var first = dual.Decode(3, 10, 12, Pair(high, 100, high, high));
        var last = dual.Decode(3, 210, 213, Pair(high + 1_000_000_000, 1_000_100, high + 1, high + 4));
        var a = new EmiFrame(Guid.NewGuid(), 1, 1000, first);
        var b = a with { Sequence = 2, Readings = [last[1], last[0]] };
        var restored = JsonSerializer.Deserialize<EmiFrame>(JsonSerializer.Serialize(b))!;
        check(restored.Readings.SequenceEqual(b.Readings), "Round trip exact unsigned EMI counters and source");
        var power = EmiEnergy.Difference(a, restored);
        check(power[1] is { Package: 2, Core: null, DeltaPWh: 1_000_000_000, Delta100ns: 1_000_000,
            Watts: 36, Reason: null }, "Compute watts with device time, independent of QPC and row order");
        check(power[0] is { Package: 2, Core: 17, DeltaPWh: 1, Delta100ns: 4, Watts: 0.009 },
            "Keep per-channel device time and subtract before floating-point conversion");
        static bool Missing(EmiPower p) => p is { Watts: null, DeltaPWh: null, Delta100ns: null, Reason.Length: > 0 };
        check(EmiEnergy.Difference(null, a).All(Missing), "No EMI power at session start");
        check(EmiEnergy.Difference(a, b with { Readings = [], Reason = "无设备" }).Length == 0, "No EMI device");
        foreach (var changed in new[] { b with { SessionId = Guid.NewGuid() }, b with { Sequence = 3 },
            b with { Sequence = 1 }, b with { Frequency = 2000 } })
            check(EmiEnergy.Difference(a, changed).All(Missing), "No EMI delta across a discontinuity");

        var r = last[0];
        EmiPower End(EmiReading row) => EmiEnergy.Difference(a, b with { Readings = [row] }).Single();
        check(End(r with { EnergyPWh = high }) is { Watts: 0, Reason: null }, "Meter may record zero joules");
        check(Missing(End(r with { EnergyPWh = 0 })) && Missing(End(r with { Time100ns = 100 })) &&
            Missing(End(r with { Time100ns = 99 })), "Reject EMI counter rollback and stationary device clock");
        check(Missing(End(r with { StartQpc = 11 })) && Missing(End(r with { Device = 0 })) &&
            Missing(End(r with { Model = "Other" })) && Missing(End(r with { Revision = 6 })) &&
            Missing(End(r with { Oem = "Other" })) && Missing(End(r with { Version = 1 })),
            "Reject overlapping host windows and changed EMI sources");
        check(new[] { "RAPL_Package2_PP0", "Core17_CORE", "RAPL_Package-2_PKG", package + "_extra",
            "RAPL_Package2_Core+17_CORE", "RAPL_Package99999999999_PKG" }
            .All(n => End(r with { Name = n }) is { Package: null, Core: null, Watts: null, Reason: not null }),
            "No guesses from suffixes, PP0, partial or malformed EMI identities");
        var duplicate = b with { Readings = [r, r with { Device = 4, Name = "rapl_package02_pkg" }, last[1]] };
        var ambiguous = EmiEnergy.Difference(a, duplicate);
        check(Missing(ambiguous[0]) && Missing(ambiguous[1]) && ambiguous[2].Watts.HasValue,
            "Reject aliases of one EMI domain only");
        var earlier = a with { Readings = [.. first, first[0] with { Device = 1 }] };
        check(Missing(EmiEnergy.Difference(earlier, b)[1]), "Reject ambiguous earlier EMI identity");
        var failed = dual.Decode(3, 210, 212, [], "读取失败");
        var missing = new EmiReading(0, 0, 0, "", "", 0, "", 0, 0, null, null, "打开失败");
        check(EmiEnergy.Difference(a, b with { Readings = [missing, .. failed] }).All(Missing) &&
            EmiEnergy.Difference(a, b with { Readings = [missing, r] })[1].Watts == 36,
            "Keep initial and per-read EMI failures local to their devices");
        check(EmiEnergy.Difference(a with { Readings = failed }, b).All(Missing),
            "Do not bridge a failed EMI reading");
        reject(() => EmiEnergy.Validate(b with { Readings = [r, r] }), "Repeated EMI device/channel pair");
        reject(() => EmiEnergy.Validate(b with { Readings = [r, last[1] with { EndQpc = 214 }] }),
            "Mismatched windows within one EMI measurement");
        reject(() => EmiEnergy.Validate(b with { Readings = [] }), "Missing EMI device reason");
        foreach (var invalid in new[] { r with { EnergyPWh = null }, r with { Reason = "失败" },
            r with { Device = -1 }, r with { Channel = -1 }, r with { Name = "" }, r with { StartQpc = 214 },
            r with { Version = 3 }, r with { EndQpc = 0, StartQpc = 0 }, missing with { Reason = null } })
            reject(() => EmiEnergy.Validate(b with { Readings = [invalid] }), "Invalid raw EMI reading");
    }

    private static byte[] Metadata(int version, params string[] names)
    {
        using var data = new MemoryStream();
        using var writer = new BinaryWriter(data);
        if (version == 1) writer.Write(0);
        foreach (string field in new[] { "OEM", "Model" }) writer.Write(Encoding.Unicode.GetBytes(field.PadRight(16, '\0')));
        writer.Write((ushort)7);
        if (version == 2) writer.Write((ushort)names.Length);
        foreach (string name in names)
        {
            if (version == 2) writer.Write(0);
            var encoded = Encoding.Unicode.GetBytes(name + '\0');
            writer.Write((ushort)encoded.Length);
            writer.Write(encoded);
        }
        return data.ToArray();
    }

    private static byte[] Pair(params ulong[] words)
    {
        var data = new byte[words.Length * 8];
        for (int i = 0; i < words.Length; i++) BinaryPrimitives.WriteUInt64LittleEndian(data.AsSpan(i * 8), words[i]);
        return data;
    }
}
