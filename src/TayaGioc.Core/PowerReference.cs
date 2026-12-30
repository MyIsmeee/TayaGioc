using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TayaGioc.Core;

// File identities and declared provenance make a comparison reproducible.
// Neither establishes that an external reader is independent of the PM table.
public static class PowerReference
{
    internal sealed record Field(string Quantity, string Unit, int Index, bool Physical = false);
    internal static readonly Field[] Fields =
    [
        new("pptLimit", "W", 2), new("pptCurrent", "W", 3), new("pptCurrent", "W", 7),
        new("tdcLimit", "A", 8), new("tdcCurrent", "A", 9),
        new("edcLimit", "A", 63), new("edcCurrent", "A", 64),
        .. Rail("vdd", 48), .. Rail("soc", 53), .. Rail("misc", 58)
    ];

    private static Field[] Rail(string name, int index) =>
    [
        new(name + "RequestVoltage", "V", index),
        new(name + "MeasuredVoltage", "V", index + 1, true),
        new(name + "Current", "A", index + 2, true),
        new(name + "VrmTemperature", "°C", index + 4, true)
    ];

    private sealed record Capture(string VerificationHash, string SnapshotHash, string SnapshotBinding, Snapshot Machine,
        string Smu, string Table, DateTimeOffset Start, DateTimeOffset End, SmuPower Power);
    private static readonly JsonSerializerOptions Required = new()
    {
        RespectRequiredConstructorParameters = true, RespectNullableAnnotations = true
    };
    private static readonly UTF8Encoding Utf8 = new(false, true);

    internal static object Validate(Func<object> read)
    {
        try { return read(); }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException
            or ArgumentException or OverflowException or FormatException)
        {
            throw new InvalidDataException("供电对照文件格式错误，请检查缺失项、重复字段、类型及读回模板。", ex);
        }
    }

    public static object Template(string verificationPath, string snapshotPath) => Validate(() =>
    {
        var c = Load(verificationPath, snapshotPath);
        return new
        {
            schemaVersion = 1, verificationSha256 = c.VerificationHash, snapshotSha256 = c.SnapshotHash,
            snapshotBinding = c.SnapshotBinding, cpuName = c.Machine.CpuName, board = c.Machine.Board, bios = c.Machine.Bios,
            smuVersion = c.Smu, tableVersion = c.Table,
            sourceKind = "", source = "", basis = "", start = "", end = "",
            readings = Fields.DistinctBy(f => f.Quantity).Select(f => new
            {
                quantity = f.Quantity, unit = f.Unit, value = (double?)null, uncertainty = (double?)null
            }).ToArray()
        };
    });

    public static object Compare(string verificationPath, string snapshotPath, string referencePath) => Validate(() =>
    {
        var c = Load(verificationPath, snapshotPath);
        var (json, digest) = Read(referencePath, 32 * 1024);
        using var doc = Parse(json);
        var root = doc.RootElement;
        if (root.EnumerateObject().Count() != 15 || root.GetProperty("schemaVersion").GetInt32() != 1)
            throw new InvalidDataException("请保留读回模板的字段和版本。");
        if (root.GetProperty("snapshotBinding").GetString() != c.SnapshotBinding)
            throw new InvalidDataException("读回模板中的快照核对方式与验收报告不符。");
        if (!c.VerificationHash.Equals(root.GetProperty("verificationSha256").GetString(), StringComparison.OrdinalIgnoreCase) ||
            !c.SnapshotHash.Equals(root.GetProperty("snapshotSha256").GetString(), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("验收报告或配置快照与读回文件的 SHA-256 不符。");
        if (root.GetProperty("cpuName").GetString() != c.Machine.CpuName ||
            root.GetProperty("board").GetString() != c.Machine.Board || root.GetProperty("bios").GetString() != c.Machine.Bios ||
            root.GetProperty("smuVersion").GetString() != c.Smu || root.GetProperty("tableVersion").GetString() != c.Table)
            throw new InvalidDataException("读回声明的处理器、主板、BIOS、SMU 固件或 PM 表版本不一致。");

        string sourceKind = Text(root, "sourceKind"), source = Text(root, "source"), basis = Text(root, "basis");
        if (sourceKind is not ("documentedReadback" or "externalInstrument"))
            throw new InvalidDataException("仅接受声明有依据的独立直接读回或外部仪器测量。");
        var start = Time(root, "start");
        var end = Time(root, "end");
        if (start < c.Start || end > c.End || start >= end)
            throw new InvalidDataException("单次直接读回须有正时长且完整落在 SMU 主机查询时段内。");

        var readings = root.GetProperty("readings");
        if (readings.GetArrayLength() is < 1 or > 18) throw new InvalidDataException("请保留 1–18 项实际读回。");
        HashSet<string> seen = [];
        List<object> rows = [];
        string? pptComparison = null;
        foreach (var reading in readings.EnumerateArray())
        {
            var quantity = Text(reading, "quantity");
            var unit = Text(reading, "unit");
            var matches = Fields.Where(f => f.Quantity == quantity).ToArray();
            if (reading.EnumerateObject().Count() != 4 || !seen.Add(quantity) || matches.Length == 0 ||
                matches[0].Unit != unit || sourceKind == "externalInstrument" && !matches[0].Physical)
                throw new InvalidDataException("请核对物理量、单位、来源类别及重复字段。外部仪器只对照供电轨实测电压、电流与温度。");
            var (value, uncertainty) = Measurement(reading, unit);
            bool? InBand(SmuPowerCell cell) => cell.Value is float candidate
                ? Math.Abs(candidate - value) <= uncertainty : null;
            if (quantity == "pptCurrent")
            {
                // Use exactly the same external reading and uncertainty for both offsets.
                var a = InBand(c.Power.Cells.Single(x => x.Index == 3));
                var b = InBand(c.Power.Cells.Single(x => x.Index == 7));
                pptComparison = (a, b) switch
                {
                    (true, false) => "仅 d[3] 落在声明误差范围内",
                    (false, true) => "仅 d[7] 落在声明误差范围内",
                    (true, true) => "两项均落在声明误差范围内，无法区分",
                    (false, false) => "两项均超出声明误差范围",
                    _ => "候选缺测，无法成对核对"
                };
            }
            foreach (var field in matches)
            {
                var cell = c.Power.Cells.Single(x => x.Index == field.Index);
                rows.Add(new
                {
                    quantity, unit, value, uncertainty, index = cell.Index, rawBits = cell.RawBits,
                    mapping = cell.Mapping, candidate = cell.Value, reason = cell.Reason,
                    candidateMinusReference = cell.Value - value, withinDeclaredUncertainty = InBand(cell)
                });
            }
        }
        return new
        {
            schemaVersion = 1, note = "仅为声明来源下的数值对照。无法证明同机、独立性或字段含义。主机查询时段不能确定固件采样时刻。",
            verificationSha256 = c.VerificationHash, snapshotSha256 = c.SnapshotHash, referenceSha256 = digest,
            snapshotBinding = c.SnapshotBinding, smuVersion = c.Smu, tableVersion = c.Table,
            smuQueryStart = c.Start, smuQueryEnd = c.End,
            smuQueryMs = (c.End - c.Start).TotalMilliseconds,
            sourceKind, source, basis, start, end, referenceMs = (end - start).TotalMilliseconds, pptComparison, rows
        };
    });

    private static Capture Load(string verificationPath, string snapshotPath)
    {
        var (json, reportHash) = Read(verificationPath, 2 * 1024 * 1024);
        var (snapshotJson, snapshotHash) = Read(snapshotPath, 2 * 1024 * 1024);
        var machine = SnapshotCodec.Parse(snapshotJson);
        using var snapshot = Parse(snapshotJson);
        var captured = Time(snapshot.RootElement.GetProperty("snapshot"), "capturedOn");
        using var doc = Parse(json);
        var root = doc.RootElement;
        var monitoring = root.GetProperty("monitoring");
        var platform = monitoring.GetProperty("Platform");
        var details = monitoring.GetProperty("CpuDetails").Deserialize<CpuDetails>(Required);
        var layout = platform.GetProperty("Layout").Deserialize<SmuLayout>(Required);
        if (details?.Signature is not { Stepping: 0 } signature || !signature.Matches9600X(machine.CpuName) ||
            root.GetProperty("CpuName").GetString() != machine.CpuName || machine.PhysicalCores != 6 ||
            machine.LogicalCount != 12 || root.GetProperty("PhysicalCores").GetInt32() != 6 ||
            root.GetProperty("LogicalCount").GetInt32() != 12 || machine.Cores.Count != 6 ||
            root.GetProperty("Dimms").GetInt32() != machine.Dimms.Count ||
            root.GetProperty("PowerPlans").Deserialize<int?>() != machine.PowerPlans ||
            string.IsNullOrWhiteSpace(machine.Board) || string.IsNullOrWhiteSpace(machine.Bios))
            throw new InvalidDataException("需要同一次 9600X B0 验收报告与完整配置快照。");
        if (layout?.PowerCandidates is not { } power || !power.IsComplete() ||
            details.Map.Any(m => m == null) ||
            details.Map.Any(m => !machine.Cores.Any(core => core.Group == m.Group && core.WindowsCore == m.WindowsCore &&
                core.LogicalProcessors.SequenceEqual(m.Logical))))
            throw new InvalidDataException("核心拓扑、SMU 槽位或供电候选不完整或不一致。");
        var derived = layout.SlotOrder(details, machine.CpuName);
        var slots = platform.GetProperty("SmuSlots");
        if (derived.Count != 6 || slots.EnumerateObject().Count() != 6 || derived.Any(pair =>
            slots.GetProperty(pair.Key.ToString(System.Globalization.CultureInfo.InvariantCulture)).GetInt32() != pair.Value))
            throw new InvalidDataException("验收报告的槽位与核心映射不一致。");
        uint smu = platform.GetProperty("SmuVersion").GetUInt32(), table = platform.GetProperty("TableVersion").GetUInt32();
        if (smu is 0 or uint.MaxValue || table != SmuLayout.TableVersion)
            throw new InvalidDataException("未知 SMU 固件或不支持的 PM 表版本。");
        var start = Time(platform, "SmuQueryStart");
        var end = Time(platform, "SmuQueryEnd");
        if (captured > start || start >= end || end > Time(platform, "Time"))
            throw new InvalidDataException("配置快照、SMU 查询时段或平台响应时间无效。");
        // A present null indicates that this run did not save a snapshot. Only older reports
        // lack the property entirely. Screen those by the one-minute capture plus setup time.
        bool hasDigest = root.TryGetProperty("SnapshotSha256", out var digest);
        if (hasDigest && !snapshotHash.Equals(digest.GetString(), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("验收报告未另存快照，或所选快照与报告中的 SHA-256 不符。");
        if (!hasDigest && start - captured > TimeSpan.FromSeconds(120))
            throw new InvalidDataException("旧版报告缺少快照校验值，快照须在 SMU 查询开始前 120 秒内采集。");
        return new(reportHash, snapshotHash, hasDigest ? "reportDigest" : "legacyTimeAndFields",
            machine, $"0x{smu:X8}", $"0x{table:X8}", start, end, power);
    }

    internal static (double Value, double Uncertainty) Measurement(JsonElement reading, string unit)
    {
        double value = reading.GetProperty("value").GetDouble();
        double uncertainty = reading.GetProperty("uncertainty").GetDouble();
        // Screen likely unit mistakes without treating PM missing-value sentinels as instrument rules.
        var (min, max) = unit switch
        {
            "W" or "A" => (0d, 2000d), "V" => (0d, 2.5d), "°C" => (-50d, 200d),
            _ => throw new InvalidDataException("未知读回单位。")
        };
        if (!(value >= min && value <= max && uncertainty > 0 && uncertainty <= max - min))
            throw new InvalidDataException($"读回值须在 {min} 至 {max} {unit} 之间，同单位绝对误差须为正且不超过 {max - min}。");
        return (value, uncertainty);
    }

    internal static (string Json, string Hash) Read(string path, int limit)
    {
        using var file = File.OpenRead(path);
        return Read(file, limit);
    }

    internal static (string Json, string Hash) Read(Stream file, int limit)
    {
        long size = file.Length;
        if (size == 0 || size > limit) throw new InvalidDataException($"文件为空或超过 {limit / 1024} KiB。");
        var bytes = new byte[(int)size];
        file.ReadExactly(bytes);
        string text;
        try { text = Utf8.GetString(bytes); }
        catch (DecoderFallbackException ex) { throw new InvalidDataException("请使用 UTF-8 文件。", ex); }
        return (text[0] == '\uFEFF' ? text[1..] : text, Convert.ToHexString(SHA256.HashData(bytes)));
    }

    internal static JsonDocument Parse(string json) =>
        JsonDocument.Parse(json, new JsonDocumentOptions { AllowDuplicateProperties = false, MaxDepth = 24 });

    internal static string Text(JsonElement root, string name)
    {
        var text = root.GetProperty(name).GetString();
        return text is { Length: > 0 and <= 512 } && text.Trim() == text && WorkloadResult.Visible(text)
            ? text : throw new InvalidDataException($"{name} 需要 1–512 个可见字符。");
    }

    internal static DateTimeOffset Time(JsonElement root, string name)
    {
        var field = root.GetProperty(name);
        if (!Regex.IsMatch(field.GetString() ?? "",
            @"\A[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-5][0-9]:[0-5][0-9](\.[0-9]{1,7})?(Z|[+-][0-9]{2}:[0-5][0-9])\z")
            || !field.TryGetDateTimeOffset(out var time))
            throw new InvalidDataException($"{name} 需要带时区的完整时间，秒后最多 7 位小数。");
        return time;
    }
}
