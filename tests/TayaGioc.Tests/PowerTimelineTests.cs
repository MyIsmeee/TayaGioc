using System.Text.Json;
using System.Text.Json.Nodes;
using TayaGioc.Core;

internal static class PowerTimelineTests
{
    public static void Run(Action<bool, string> check, Action<Action, string> reject)
    {
        PowerTimeline Read(JsonNode node) => PowerTimeline.Create(PowerExperiment.Analyze(
            PowerProbeFile.Parse(JsonSerializer.SerializeToUtf8Bytes(node))));
        var legacy = Read(PowerProbeFileTests.Sample());
        check(legacy.Spans.Count(s => s.Kind == "Bracket") == 16 && !legacy.Spans.Any(s => s.Kind == "Interval") &&
            legacy.EmiFrames.Count == 0, "Legacy probe has no invented split, workload or EMI records");
        var source = PowerProbeFileTests.Sample(true);
        var first = new EmiFrame(Guid.NewGuid(), 1, 1000, [
            new(0, 0, 2, "OEM", "PPM", 1, "RAPL_Package0_PKG", 317, 319, 0, 10000000)
        ]);
        var next = first with { Sequence = 2, Readings = [first.Readings[0] with
            { EnergyPWh = 1000000000, Time100ns = 20000000, StartQpc = 2318, EndQpc = 2320 }] };
        PowerTimeline ReadSeries(params EmiFrame[] samples)
        {
            source["EmiFrames"] = JsonSerializer.SerializeToNode(samples);
            return Read(source);
        }
        var t = ReadSeries(first, next);
        check(t.Origin == 100 && t.End == 30510 && t.Frequency == 1000 &&
            t.NearestFrame(1300) == 0 && t.NearestFrame(1301) == 1 && t.NearestFrame(long.MaxValue) == 15,
            "Nearest PM request uses actual QPC distance with earlier tie and bounded search");
        check(t.Spans.Last() is { Kind: "EMI", Start: 319, End: 2320, Frame: null } interval &&
            Math.Abs(interval.Value!.Value - 3.6) < 1e-10 && t.EmiIntervals[0][0].Watts == null,
            "Device timestamps drive power even when QPC geometry differs");
        check(t.Coverage(100, 30510, "Before", "After", "Interval") == 30410 - 160 &&
            t.Coverage(250, 350, "Before", "After", "Interval") == 90 && t.Coverage(500, 400, "Before") == 0,
            "Clip and merge half-open counts without double-counting overlapping split intervals");
        check(ReadSeries(first, next with { Sequence = 3 }).EmiIntervals[1][0] is { Watts: null, Reason: not null },
            "Missing EMI sample breaks continuity");
        reject(() => ReadSeries(first, next with { SessionId = Guid.NewGuid() }), "Mixed EMI sessions");
        reject(() => ReadSeries(first, next with { Frequency = 1001 }), "Unrelated EMI clock");
        reject(() => ReadSeries(first, next with { Sequence = 1 }), "Repeated EMI sequence");
        reject(() => ReadSeries(first with { Readings = [first.Readings[0], first.Readings[0] with { Device = 1 }] }),
            "Sequential meter calls on two devices cannot overlap");
        var absent = ReadSeries(first with { Readings = [], Reason = "没有设备" });
        check(absent.EmiFrames.Single().Reason == "没有设备" && !absent.Spans.Any(s => s.Kind == "EMI"),
            "Missing meter stays missing without fabricated pulses");
        reject(() => ReadSeries(first, next with { Readings = [next.Readings[0] with { StartQpc = 318 }] }),
            "Overlapping EMI rounds");
        reject(() => ReadSeries(first, next with { Readings = [next.Readings[0] with { EndQpc = 30511 }] }),
            "EMI call outside the experimental window");
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var files = PowerPhaseFileTests.Sample(folder.FullName, 0);
            var phase = PowerTimeline.Open(files.Probe, files.Phase);
            check(phase.Spans.Count(x => x.Kind == "Worker") == 12 && phase.Spans.Count(x => x.Kind == "Sham") == 2 &&
                phase.Spans.Count(x => x.Kind == "Request") == 16 && phase.Coverage(0, phase.End, "Worker") == 6806,
                "Two worker lanes use a union, and a sham never inserts a PM frame");
            reject(() => PowerTimeline.Create(PowerExperiment.Open(files.Probe), new("unrelated", "x", [])),
                "Unbound timeline marks");
        }
        finally { folder.Delete(true); }
    }
}
