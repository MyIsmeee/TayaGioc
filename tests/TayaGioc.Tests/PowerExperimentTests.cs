using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using TayaGioc.Core;

internal static class PowerExperimentTests
{
    public static void Run(Action<bool, string> check)
    {
        string path = Path.GetTempFileName();
        try
        {
            var legacy = PowerProbeFileTests.Sample();
            File.WriteAllText(path, legacy.ToJsonString(), Encoding.UTF8);
            var v1 = PowerExperiment.Open(path);
            check(v1.SchemaVersion == 1 && v1.Frames.Count == 16 && v1.CommonFrames == 16 &&
                v1.Exceptions == 0 && v1.Ties == 16 && v1.Frames.All(f => f is
                { BracketWatts: > 0, BeforeWatts: null, AfterWatts: null, IntervalWatts: null, IntervalMs: null,
                    IntervalReason: not null, D64: null, D64Reason: not null, Tie: true }),
                "Version 1 preserves valid differences and missing peak reasons without inferring split counters");

            var report = PowerProbeFileTests.Sample(true);
            var frames = report["Frames"]!.AsArray();
            void Cell(int index, int word, float value)
            {
                var e = frames[index]!["Evidence"]!;
                var cells = word is 26 or 277 ? e["Cells"]! : e["Power"]!["Cells"]!;
                var cell = cells.AsArray().Single(c => c!["Index"]!.GetValue<int>() == word)!;
                cell["RawBits"] = BitConverter.SingleToUInt32Bits(value);
                cell["Value"] = 999;
            }

            Cell(0, 277, float.NaN);
            Cell(0, 48, 0);
            Cell(1, 9, 2.25f);
            Cell(1, 48, 1);
            Cell(1, 64, 0);
            Cell(2, 9, 0.25f);
            Cell(3, 3, 40.75f);
            Cell(3, 9, 0.25f);
            Cell(4, 3, 0);
            byte[] bytes = [.. Encoding.UTF8.GetPreamble(), .. JsonSerializer.SerializeToUtf8Bytes(report)];
            File.WriteAllBytes(path, bytes);
            var experiment = PowerExperiment.Open(path);
            var probe = PowerProbeFile.Parse(bytes);
            check(experiment.Probe.Sha256 == Convert.ToHexString(SHA256.HashData(bytes)) &&
                probe.Sha256 == experiment.Probe.Sha256 && experiment.SchemaVersion == 2 &&
                experiment.Frames.Select(f => f.Index).SequenceEqual(Enumerable.Range(0, 16)) &&
                experiment.Frames.All(f => f.Source == experiment.Probe.Frames[f.Index]),
                "Memory and file inputs bind the exact bytes including BOM and keep source order");
            var rows = experiment.Frames;
            check(rows[0] is { IsExcluded: true, IsException: false, Tie: false, ExcludedReasons.Count: 2,
                    D277: null, D277Minus26: null, D3Minus26: -1, D3Residual49: -1, Estimate48: null,
                    ExcessAbsoluteError: null, ResidualRoundingBound: null, IntervalReason: not null, IntervalMs: null } &&
                rows[4] is { IsExcluded: true, D3: 0, D3Minus26: -41, Tie: false } &&
                rows[4].ExcludedReasons.Single().Contains("d[3]"),
                "Rejected operands do not suppress independent arithmetic or become ties and anomalies");
            check(rows[1] is { D3: 40, D26: 41, D277: 42, D64: 0, D64Reason: null, D3Minus26: -1,
                    D277Minus26: 1, D9Minus50: 1, Estimate48: 1, Estimate49: 1.25, D3Residual49: -2.25,
                    D3Residual48: -2, D277Residual49: -0.25, D277Residual48: 0, ExcessAbsoluteError: 1.25,
                    ResidualExceedsBound: true, ComparisonExceedsBound: true, IsException: true,
                    OppositeSigns: true, ZeroCloser: true } &&
                rows[2] is { IsException: false, Tie: false, ZeroCloser: false } &&
                rows[3] is { IsException: true, OppositeSigns: false, ZeroCloser: true },
                "Compare signed differences against both estimates, separating opposite sign from overshoot");
            check(rows[1] is { RequestMs: 10, BeforeWatts: 2.5, AfterWatts: 2.5, IntervalMs: 1990, IntervalReason: null } &&
                rows[1].IntervalWatts == 2000d / 1990 && rows[1].BracketWatts == 1000d / 410,
                "A missing PM operand in the previous frame does not break two valid CCX readings");

            var cli = JsonSerializer.SerializeToElement(PowerWindowAnalysis.Analyze(probe)).GetProperty("Exceptions");
            var exceptions = cli.GetProperty("Frames");
            check(experiment is { CommonFrames: 14, Excluded: 2, Exceptions: 2, OppositeSigns: 1, ZeroCloser: 2, Ties: 11 } &&
                experiment.ResidualExceedsBound == cli.GetProperty("ResidualExceedsBound").GetInt32() &&
                exceptions.EnumerateArray().Select(r => r.GetProperty("Index").GetInt32())
                    .SequenceEqual(rows.Where(r => r.IsException).Select(r => r.Index)) &&
                rows[1].ResidualRoundingBound == exceptions[0].GetProperty("ResidualRoundingBound").GetDouble() &&
                rows[3].ExcessErrorRoundingBound == exceptions[1].GetProperty("ExcessErrorRoundingBound").GetDouble(),
                "Desktop and CLI agree on common rows, counterexample indices and binary32 bounds");

            foreach (var field in new[] { "BeforeTick", "PmStartTick", "PmEndTick", "AfterTick" })
                frames[15]![field] = frames[15]![field]!.GetValue<long>() + 4000;
            foreach (var field in new[] { "PreEndTick", "PostStartTick" })
                frames[15]!["Split"]![field] = frames[15]!["Split"]![field]!.GetValue<long>() + 4000;
            var gap = PowerExperiment.Analyze(PowerProbeFile.Parse(JsonSerializer.SerializeToUtf8Bytes(report)));
            check(gap.Frames[^1] is { IntervalMs: 5990, IntervalWatts: null, IntervalReason: not null,
                    IsExcluded: false, BeforeWatts: 2.5 },
                "An overlong interval keeps its timing and reason without discarding same-frame results");

            report["Complete"] = false;
            File.WriteAllText(path, report.ToJsonString());
            static bool Rejected(Action action)
            {
                try { action(); }
                catch (InvalidDataException) { return true; }
                return false;
            }
            check(Rejected(() => PowerExperiment.Open(path)) &&
                Rejected(() => PowerProbeFile.Parse(File.ReadAllBytes(path))) &&
                Rejected(() => PowerProbeFile.Parse(new byte[1024 * 1024 + 1])) &&
                Rejected(() => PowerProbeFile.Parse([0xFF])),
                "Both ingestion paths reject incomplete probes and the in-memory reader enforces size and UTF-8");
        }
        finally { File.Delete(path); }
    }
}
