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
