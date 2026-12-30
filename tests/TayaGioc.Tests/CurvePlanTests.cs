using System.Text;
using TayaGioc.Core;

internal static class CurvePlanTests
{
    public static void Run(Snapshot sample, Action<bool, string> check, Action<Action, string> reject)
    {
        var draft = new CurveDraft(sample);
        var session = new CurveSession(draft);
        check(!session.Modified && session.Comparison == null && draft.Edited == 0, "Clean new plan");
        draft.Targets[0].Text = "0";
        draft.Targets[1].Text = "-12";
        check(session.Modified, "Track edits");
        var plan = CurvePlan.Capture(draft, "测试 1");
        var bytes = plan.Encode();
        var json = Encoding.UTF8.GetString(bytes);
        check(!json.Contains("CapturedOn", StringComparison.OrdinalIgnoreCase) &&
            !json.Contains("Current", StringComparison.OrdinalIgnoreCase) && !json.Contains(sample.Board),
            "Only plan data exported");
        var roundtrip = CurvePlan.Decode(bytes, draft);
        session.Open(roundtrip with { Targets = roundtrip.Targets.Reverse().ToArray() });
        check(draft.Targets[0].Steps == 0 && draft.Targets[1].Steps == -12 && draft.Targets[2].Steps == null &&
            !session.Modified && session.Name == plan.Name, "Reopen by identity, preserve null and zero");
        session.Copy();
        check(session.Name == "测试 1 副本" && session.ComparedName == plan.Name && session.Modified &&
            session.Changed == 0, "Copy does not replace original");
        draft.Targets[0].Text = "";
        draft.Targets[2].Text = "0";
        check(session.Changed == 2 && session.Comparison![draft.Targets[0].Key] == 0, "Compare absent targets");
        session.Compare(null);
        check(session.Comparison == null && session.Modified && draft.Targets[2].Steps == 0, "Stop comparison");
        var t = plan.Targets[0];
        CurvePlan First(CurvePoint point) => plan with { Targets = [point, .. plan.Targets[1..]] };
        foreach (var invalid in new[] { plan with { Kind = "other" }, plan with { SchemaVersion = 2 },
            plan with { Name = "" }, plan with { Name = new string('a', 49) }, plan with { Name = "a\nb" },
            plan with { Processor = "other" }, plan with { Socket = "" }, plan with { Targets = [] },
            First(null!), First(plan.Targets[1]), First(t with { Group = 1 }), First(t with { WindowsCore = 3 }),
            First(t with { LogicalProcessors = [1, 2] }), First(t with { LogicalProcessors = [0, 1, 1] }),
            First(t with { LogicalProcessors = null! }), First(t with { CoSteps = -51 }), First(t with { CoSteps = 1 }) })
        {
            reject(() => session.Open(invalid), "Reject malformed or mismatched profile");
            reject(() => session.Compare(invalid), "Do not compare mismatched profile");
        }
        check(session.Comparison == null && session.Name.EndsWith("副本") && draft.Targets[2].Steps == 0,
            "Failed imports preserve edits and comparison");
        foreach (var text in new[] { "null", "{", "[]", "{}", json.Insert(1, "\"command\":1,"),
            json.Insert(1, "\"name\":\"duplicate\","), json.Replace("\"coSteps\": 0", "\"coSteps\": 0.5"),
            json.Replace("\"coSteps\": null", "\"unknown\": null"), json.Replace("\"coSteps\": null", "\"coSteps\": 99") })
            reject(() => CurvePlan.Decode(Encoding.UTF8.GetBytes(text), draft), "Reject invalid JSON or steps");
        reject(() => CurvePlan.Decode(new byte[65537], draft), "Bound input");
        draft.Targets[0].Text = "-100";
        reject(session.Copy, "Copy invalid input");
        reject(() => CurvePlan.Capture(draft, "x"), "No invalid target silently saved as null");
        var grouped = new CurveDraft(sample with { PhysicalCores = 2, LogicalCount = 2,
            Cores = [new(0, 0, [0], 0), new(1, 0, [63], 0)] });
        grouped.Targets[1].Text = "-9";
        var high = CurvePlan.Capture(grouped, "grouped");
        check(CurvePlan.Decode(high.Encode(), grouped).Align(grouped)[new(1, 0, 1UL << 63)] == -9,
            "64-bit SMT membership and group-local IDs");
        var scratch = Directory.CreateTempSubdirectory();
        string path = Path.Combine(scratch.FullName, "test.co.json");
        try
        {
            plan.Save(path, false);
            try { high.Save(path, false); throw new InvalidOperationException("Overwrote without confirmation"); }
            catch (IOException) { }
            check(CurvePlan.Open(path, draft).Name == plan.Name, "No overwrite by default");
            try { high.Save(path, true, new CancellationToken(true)); throw new InvalidOperationException(); }
            catch (OperationCanceledException) { }
            check(File.ReadAllBytes(path).SequenceEqual(bytes), "Canceled save preserves original");
            high.Save(path, true);
            check(CurvePlan.Open(path, grouped).Name == high.Name && scratch.GetFiles().Length == 1,
                "Explicit replacement, no temporary files left");
        }
        finally { File.Delete(path); scratch.Delete(); }
    }
}
