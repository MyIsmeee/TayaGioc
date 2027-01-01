using TayaGioc.Core;

int checks = 0;
void Check(bool success, string description)
{
    if (!success) throw new InvalidOperationException(description);
    checks++;
}

void Reject(Action read, string description)
{
    try { read(); }
    catch (InvalidDataException) { checks++; return; }
    throw new InvalidOperationException($"Accepted invalid input: {description}");
}

var path = Path.Combine(AppContext.BaseDirectory, "demo.json");
var json = File.ReadAllText(path);
var sample = SnapshotCodec.Parse(json);
CurveTests.Run(sample, Check, Reject);
ConfigurationTests.Run(Check);
CurvePlanTests.Run(sample, Check, Reject);
Check(sample.CpuName.Contains("7600X") && sample.Socket == "AM5", "Processor identification");
Check(sample.PhysicalCores == 6 && sample.LogicalCount == 12, "SMT");
Check(sample.Cores.Select(c => c.WindowsCore).SequenceEqual([0, 2, 4, 6, 8, 10]), "Non-contiguous OS indices");
Check(sample.Cores[3].LogicalProcessors.SequenceEqual([6, 7]), "Core membership");
Check(sample.Dimms.Count == 2 && sample.Dimms.Sum(d => d.CapacityBytes) == 16L << 30, "DIMM capacity");
Check(sample.Dimms[0].Bank != sample.Dimms[1].Bank && sample.Dimms[0].Locator == sample.Dimms[1].Locator, "Same locator, different banks");
Check(sample.Dimms.All(d => d.ConfiguredSpeed == 5200 && d.ConfiguredVoltageMv == 1100), "Reported values, not model number");
Check(sample.PowerPlans == 2 && sample.AmdAcpiActive == true && sample.WheaAvailable == true, "Optional observations");
Check(sample.Gpu == "" && sample.ActivePowerPlan == "", "No invented hardware or power labels");

var saved = SnapshotCodec.Serialize(sample with { Gpu = "示例显卡", Warnings = ["缺少温度"] });
Check(SnapshotCodec.Serialize(SnapshotCodec.Parse(saved)) == saved, "Round trip");
var partial = SnapshotCodec.Parse("""
    {"schemaVersion":1, "cpu":{"status":"observed","data":[{"Name":"Test","NumberOfCores":6,"NumberOfLogicalProcessors":12}]},
     "memory":{"status":"observed","data":[{"Capacity":8589934592}]}, "whea":{"status":"error","data":[]}}
    """);
Check(partial.Cores.Count == 0 && partial.LogicalCount == 12 && partial.WheaAvailable is null &&
      partial.Dimms[0].Bank == "" && partial.Dimms[0].ConfiguredSpeed is null && partial.AmdAcpiActive is null,
    "Partial inventory");
var groups = sample with { PhysicalCores = 2, LogicalCount = 2, Cores = [new(0, 0, [0], 0), new(1, 0, [0], 0)] };
Check(SnapshotCodec.Parse(SnapshotCodec.Serialize(groups)).Cores.Count == 2, "Group-local indices");

Reject(() => SnapshotCodec.Parse("{"), "Malformed JSON");
Reject(() => SnapshotCodec.Parse("{}"), "Not a snapshot");
Reject(() => SnapshotCodec.Parse(json.Replace("7600X", "\uFFFD")), "Decoding error");
Reject(() => SnapshotCodec.Parse(saved.Replace("\"schemaVersion\": 1", "\"schemaVersion\": 2")), "Unsupported version");
Reject(() => SnapshotCodec.Parse(json.Replace("\"physicalCores\": 6", "\"physicalCores\": 4")), "Conflicting inventory counts");
Reject(() => SnapshotCodec.Parse(json.Replace("\"WindowsCore\": 2", "\"WindowsCore\": 0")), "Repeated physical core");
Reject(() => SnapshotCodec.Parse(json.Replace("\"Group\": 0", "\"Group\": 0, \"Group\": 1")), "Duplicate property");
Reject(() => SnapshotCodec.Validate(sample with { LogicalCount = 11 }), "Missing thread");
Reject(() => SnapshotCodec.Validate(groups with { Cores = [new(0, 0, [0], 0), new(0, 2, [0], 0)] }), "Repeated logical processor");
Reject(() => SnapshotCodec.Validate(groups with { Cores = [new(0, 0, [64], 0), new(1, 0, [0], 0)] }), "Thread out of range");
Reject(() => SnapshotCodec.Serialize(sample with { Dimms = [sample.Dimms[0] with { CapacityBytes = -1 }] }), "Negative capacity");
Console.WriteLine($"Snapshot checks passed: {checks}");
var beforePreferences = checks;
WindowsPreferenceTests.Run(Check, Reject);
WindowsCatalogTests.Run(Check, Reject);
WindowsRuleEvaluationTests.Run(Check);
WindowsSearchTests.Run(Check);
WindowsFilterTests.Run(Check);
WindowsProfileTests.Run(Check, Reject);
FieldSnapshotTests.Run(Check, Reject);
FieldReviewTests.Run(Check, Reject);
FieldSessionTests.Run(Check, Reject);
WindowsEvidenceTests.Run(Check);
ServiceEvidenceTests.Run(Check);
PolicyEvidenceTests.Run(Check);
Console.WriteLine($"Windows preference checks passed: {checks - beforePreferences}");

var beforeWhea = checks;
var until = new DateTimeOffset(2026, 12, 29, 14, 0, 0, TimeSpan.FromHours(8));
var since = until.AddDays(-7);
var noEvents = WheaReport.FromNewest(7, until, since, []);
Check(noEvents.Available && !noEvents.Truncated && noEvents.Entries.Count == 0 &&
      noEvents.Note.Contains("未发现") && !noEvents.Note.Contains("未覆盖"), "Readable empty WHEA window");
Check(WheaReport.FromNewest(7, until, since.AddHours(1), []).Note.Contains("未覆盖"), "Partial System log");
Check(WheaReport.FromNewest(7, until, null, []).Note.Contains("无法确认"), "Unknown System log coverage");
Check(WheaReport.FromNewest(7, until, since, [], false).Note.Contains("停用"), "Disabled System log");
var window = WheaReport.FromNewest(7, until, since, [
    new(until.AddTicks(1), 1, 1, ""),
    new(since.ToUniversalTime(), 19, 3, "0"),
    new(until, 18, 2, "5"),
    new(until.AddHours(-1), 17, null, ""),
    new(since.AddTicks(-1), 2, 1, "")
]);
Check(window.Entries.Select(e => e.EventId).SequenceEqual([18, 17, 19]), "Inclusive time range and descending timestamps");
Check(window.Entries[0].Level == 2 && window.Entries[1].Level is null && window.Entries[2].ApicId == "0",
    "Original event levels and APIC zero");
var burst = Enumerable.Range(0, 510).Select(i => new WheaEntry(until.AddSeconds(-i), 19, 3, ""));
Check(!WheaReport.FromNewest(7, until, since, burst.Take(500)).Truncated, "Exactly 500 events");
var overflow = WheaReport.FromNewest(7, until, since, burst);
Check(overflow.Truncated && overflow.Entries.Count == 500 && overflow.Entries[^1].Timestamp == until.AddSeconds(-499),
    "Truncate without dropping newest events");
Check(WheaEntry.NormalizeApicId(" 0x1A ") == "26" && WheaEntry.NormalizeApicId("0") == "0",
    "Only explicit numeric IDs");
Check(new string?[] { null, "", "not-an-id", @"C:\test", "7 extra", "-1", "4294967296" }
    .All(s => WheaEntry.NormalizeApicId(s) == ""), "No raw string fallback");
Console.WriteLine($"WHEA checks passed: {checks - beforeWhea}");

var beforeMetrics = checks;
var history = new MetricHistory([new(1, 4, [7, 9], 0), new(0, 4, [8, 10], 0)]);
var heading = history.ToCsv();
Check(history.Count == 0 && heading.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length == 1 &&
    heading.EndsWith(",G1_Core4_LoadPercent,G0_Core4_LoadPercent\r\n", StringComparison.Ordinal),
    "Header only, preserving group-local sparse core indices in collector order");
var frame = new MetricFrame(until, 23.75, null, 49.5, 0, 4500, null, null, 20, 64, [1.25, 72.5]);
history.Add(frame);
frame.CoreLoads[0] = 90;
var oldCulture = System.Globalization.CultureInfo.CurrentCulture;
try
{
    System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo("de-DE");
    Check(history.ToCsv() == heading + "2026-12-29T14:00:00.0000000+08:00,23.75,,49.5,0,4500,,,20,64,1.25,72.5\r\n",
        "Invariant decimals, timestamp offset, missing sensors and mutable array isolation");
}
finally { System.Globalization.CultureInfo.CurrentCulture = oldCulture; }

for (int i = 1; i <= 65; i++) history.Add(frame with { Time = until.AddSeconds(i), CpuPercent = i });
var rows = history.ToCsv().Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
Check(history.Count == 60 && rows.Length == 61 && rows[1].Split(',')[1] == "6" && rows[^1].Split(',')[1] == "65",
    "Newest sixty samples in time order");
history.Add(frame with { Time = until.AddSeconds(125) });
Check(history.Count == 1, "Drop all frames at least 60 seconds old after a gap");
history.Add(frame with { Time = until, CoreLoads = [1] });
Check(history.Count == 1 && history.ToCsv().EndsWith(",64,,\r\n", StringComparison.Ordinal),
    "Reset on clock rewind and suppress ambiguous per-core data");
for (int i = 1; i <= 65; i++) history.Add(frame with { Time = until.AddMilliseconds(i) });
Check(history.Count == 60, "Bound memory even when oversampling");
var missing = new MetricHistory([]);
missing.Add(new(until, 101, double.NaN, double.PositiveInfinity, -1, -500, -300, null, -5, double.NegativeInfinity, []));
Check(missing.ToCsv().Split("\r\n")[1].Split(',').Skip(1).All(string.IsNullOrEmpty), "Suppress invalid sensor readings");
Reject(() => new MetricHistory([sample.Cores[0], sample.Cores[0]]), "Repeated metric column");
Console.WriteLine($"Metric history checks passed: {checks - beforeMetrics}");

var beforeStatistics = checks;
static bool IsEmptyMetric(MetricStatistic s) =>
    s is { Current: null, Minimum: null, Maximum: null, Average: null, Samples: 0 };
Check(missing.Statistics().Count == 9 && missing.Statistics().All(IsEmptyMetric), "Invalid input leaves all readings empty");
history.Reset();
var emptyStats = history.Statistics();
Check(history.Count == 0 && history.ToCsv() == heading && emptyStats.All(IsEmptyMetric), "Reset keeps the schema only");
Check(emptyStats.Select(s => s.Key).SequenceEqual([
    "CpuPercent", "CpuTempC", "PackageWatts", "EffectiveMHz", "G1_Core4_LoadPercent", "G0_Core4_LoadPercent",
    "MemoryPercent", "GpuTempC", "GpuWatts", "GpuPercent", "GpuMemoryPercent"
]), "Sensor order with group-aware core keys");
Check(emptyStats.Select(s => s.Unit).SequenceEqual(["%", "°C", "W", "MHz", "%", "%", "%", "°C", "W", "%", "%"]),
    "Sensor unit mapping");
history.Add(frame with { CpuPercent = 0, CoreLoads = [1.25, 72.5] });
history.Add(frame with { Time = until.AddSeconds(1), CpuPercent = 100, CoreLoads = [101, 22.5], GpuTempC = 31.75 });
history.Add(frame with { Time = until.AddSeconds(2), CpuPercent = double.NaN, CoreLoads = [null, 55], GpuTempC = null });
var stats = history.Statistics();
Check(stats[0] is { Current: null, Minimum: 0, Maximum: 100, Average: 50, Samples: 2 }, "Newest invalid reading is a gap, zero remains valid");
Check(stats[4] is { Current: null, Minimum: 1.25, Maximum: 1.25, Average: 1.25, Samples: 1 } &&
      stats[5] is { Current: 55, Minimum: 22.5, Maximum: 72.5, Average: 50, Samples: 3 },
    "Independent per-core aggregates exclude invalid and null samples");
Check(IsEmptyMetric(stats[6]) && stats[7] is { Current: null, Minimum: 31.75, Maximum: 31.75, Average: 31.75, Samples: 1 },
    "Partial data never implies zero or a stale current value");
history.Add(frame with { Time = until.AddSeconds(60), CpuPercent = 20 });
Check(history.Statistics()[0] is { Current: 20, Minimum: 20, Maximum: 100, Average: 60, Samples: 2 },
    "Statistics and CSV expire at the same boundary");
history.Add(frame with { Time = until.AddSeconds(-5), CpuPercent = 12.375 });
Check(history.Statistics()[0] is { Current: 12.375, Minimum: 12.375, Maximum: 12.375, Average: 12.375, Samples: 1 },
    "Clock reset drops old aggregates and retains fractional readings");
Console.WriteLine($"Metric statistics checks passed: {checks - beforeStatistics}");

var beforeSensors = checks;
var extended = new MetricHistory([new(1, 4, [7, 9], 0), new(0, 4, [8, 10], 0)], extended: true);
string[] extraKeys = [
    "Ccd1TempC", "GraphicsMHz", "VramMHz", "FanPercent", "EncoderPercent", "DecoderPercent", "VramUsedMiB",
    "Sensor1ClockMHz", "Sensor1EffectiveMHz", "Sensor1PowerW", "Sensor2ClockMHz", "Sensor2EffectiveMHz", "Sensor2PowerW"
];
string[] newKeys = ["BusMHz", "CorePowerW", "MemoryActivityPercent", "Fan0Rpm", "Fan1Rpm", "TachometerRpm",
    "PcieTxKBps", "PcieRxKBps", "EnforcedPowerLimitW", "ReceiveKiBps", "SendKiBps"];
Check(extended.ToCsv() == heading.TrimEnd() + "," + string.Join(',', extraKeys.Concat(newKeys)) + "\r\n", "Append-only CSV extension");
Check(extended.Statistics().Select(s => s.Key).SequenceEqual(emptyStats.Select(s => s.Key).Concat(extraKeys.Take(7)).Concat(newKeys).Concat(extraKeys.Skip(7))) &&
      extended.Statistics().All(IsEmptyMetric), "Stable extended display order before samples");
var fullFrame = frame with
{
    Ccd1TempC = 51.5, GraphicsMHz = 2200, VramMHz = 7600, FanPercent = 35, EncoderPercent = 0,
    DecoderPercent = 3.5, VramUsedMiB = 1224.75,
    Sensors = [new(2, 4900, 4000, 5), new(1, 5100, 4410, 6.75)]
};
extended.Add(fullFrame);
fullFrame.Sensors[0] = new(2, 5, 5, 5);
Check(extended.ToCsv().EndsWith(",51.5,2200,7600,35,0,3.5,1224.75,5100,4410,6.75,4900,4000,5" + new string(',', newKeys.Length) + "\r\n", StringComparison.Ordinal),
    "Unsorted sensor IDs, immutable sample and valid zero");
var firstSensors = extended.Statistics().ToDictionary(s => s.Key);
Check(firstSensors["Sensor1EffectiveMHz"] is { Current: 4410, Unit: "MHz", Name: "传感器 #1 · 有效频率" } &&
      firstSensors["VramUsedMiB"] is { Current: 1224.75, Unit: "MiB" }, "Sensor names and units");
extended.Add(frame with
{
    Time = until.AddSeconds(1), FanPercent = 101, EncoderPercent = -1, VramUsedMiB = double.NaN,
    Sensors = [new(1, 1, 1, 1), new(1, 2, 2, 2), new(1, 3, 3, 3), new(2, null, 4200, -5),
        new(0, 1, 1, 1), new(int.MaxValue, 1, 1, 1)]
});
var nextSensors = extended.Statistics().ToDictionary(s => s.Key);
Check(nextSensors["Sensor1ClockMHz"] is { Current: null, Samples: 1, Average: 5100 } &&
      nextSensors["Sensor2EffectiveMHz"] is { Current: 4200, Samples: 2, Average: 4100 } &&
      nextSensors["Sensor2PowerW"] is { Current: null, Samples: 1 }, "Duplicates do not invalidate a different sensor");
Check(extended.ToCsv().EndsWith(",,,,,,,,,,,,4200," + new string(',', newKeys.Length) + "\r\n", StringComparison.Ordinal), "Ignore invalid values and unexpected IDs");
extended.Reset();
extended.Add(frame with { Sensors = [new(2, 4820, 2000, 2)] });
Check(extended.Statistics().Single(s => s.Key == "Sensor2ClockMHz").Current == 4820 &&
      extended.Statistics().Where(s => s.Key.StartsWith("Sensor1", StringComparison.Ordinal)).All(IsEmptyMetric),
    "Sparse sensor input is never renumbered");
extended.Add(frame with { Time = until.AddSeconds(1) });
Check(extended.Statistics().Skip(emptyStats.Count).All(s => s.Current is null), "Absent sensors do not reuse old current readings");
history.Reset();
history.Add(fullFrame);
Check(history.Statistics().Count == emptyStats.Count && history.ToCsv().StartsWith(heading, StringComparison.Ordinal),
    "Default history excludes extended fields");
Console.WriteLine($"Extended sensor checks passed: {checks - beforeSensors}");
var reversed = sample with { Cores = sample.Cores.Reverse().ToArray(), Dimms = sample.Dimms.Reverse().ToArray(),
    Warnings = ["Other query"], CapturedOn = "" };
Check(SnapshotComparison.Compare(sample, reversed).Count == 0, "Inventory order and timestamp are not changes");
var updated = sample.Dimms[1] with { ConfiguredSpeed = 5600 };
var changes = SnapshotComparison.Compare(sample, reversed with { Bios = "test", Dimms = [updated, sample.Dimms[0]] });
Check(changes.Count == 2 && changes[0].Field == "BIOS" && changes[1].Field.Contains(updated.Bank) &&
    changes[1].Other.Contains("5600"), "Configuration comparison uses bank and locator");
var ambiguous = sample with { Dimms = [sample.Dimms[1], updated] };
Check(SnapshotComparison.Compare(ambiguous, ambiguous with { Dimms = [updated, sample.Dimms[1]] }).Count == 0,
    "Ambiguous slots compare as multisets");
DisplayTests.Run(Check);
ReplayTests.Run(Check);
ReplayBaselineTests.Run(Check);
WorkloadResultTests.Run(Check);
WorkloadRunTests.Run(Check);
WorkloadSeriesTests.Run(Check);
await WorkloadReportTests.Run(Check);
StorageTests.Run(Check);
await WorkbenchTests.Run(Check);
CpuDetailsTests.Run(Check);
CppcTests.Run(Check);
CppcLimitTests.Run(Check);
SmuLayoutTests.Run(Check);
SmuPowerTests.Run(Check);
SmuPowerEvidenceTests.Run(Check);
SmuDumpTests.Run(Check);
PowerReferenceTests.Run(Check);
PowerComparisonTests.Run(Check);
CcxEnergyTests.Run(Check);
PowerProbeSeriesTests.Run(Check);
PowerProbeFileTests.Run(Check);
PowerRelationsTests.Run(Check);
PowerWindowAnalysisTests.Run(Check);
PowerJointAnalysisTests.Run(Check);
PowerPeakAnalysisTests.Run(Check);
PowerResponseTests.Run(Check);
PowerExceptionsTests.Run(Check);
PowerExperimentTests.Run(Check);
EmiEnergyTests.Run(Check, Reject);
PowerTimelineTests.Run(Check, Reject);
EdcFileTests.Run(Check);
EdcPeakTests.Run(Check);
EdcAnalysisTests.Run(Check, Reject);
CoreTrialTests.Run(Check, Reject);
IdleSurveyTests.Run(Check, Reject);
CoreSyncTests.Run(Check, Reject);
AdaptiveTrialTests.Run(Check, Reject);
CoreMappingTests.Run(Check);
SingleCoreBaselineTests.Run(Check);
CoreCounterTests.Run(Check);
CoreSlotTests.Run(Check);
CoreQualityTests.Run(Check);
PowerPhaseFileTests.Run(Check);
PowerPhasePeakTests.Run(Check);
PowerPhasesTests.Run(Check);
PowerReadEffectTests.Run(Check);
PowerControlsTests.Run(Check);
PowerRequestIntervalsTests.Run(Check);
PowerProbeReferenceTests.Run(Check);
DdrChannelTests.Run(Check);
NvidiaTests.Run(Check);
DdrTests.Run(Check);
Console.WriteLine($"Total C# checks passed: {checks}");
