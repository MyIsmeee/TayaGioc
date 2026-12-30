using TayaGioc.Core;

internal static class CurveTests
{
    public static void Run(Snapshot sample, Action<bool, string> check, Action<Action, string> reject)
    {
        var draft = new CurveDraft(sample with { Cores = sample.Cores.Reverse().ToArray() });
        check(draft.Edited == 0 && draft.Invalid == 0, "No implicit baseline");
        check(draft.Targets[1].Key == new CurveKey(0, 2, 12), "SMT mask, not list position");
        reject(() => new CurveDraft(sample with { Cores = [] }), "Missing topology");
        check(draft.Fill("-50") && draft.Edited == 6, "Fill negative offsets");
        foreach (var text in new[] { "1", "-51", "-5.5", "-1e1", "−3", " 0", "-0", "１", "-", "00", "0\0" })
            check(!draft.Fill(text) && draft.Targets.All(t => t.Steps == -50), "Reject malformed input atomically");
        var core = draft.Targets[0];
        core.Text = "0";
        check(core.Difference(-8) == 8 && core.Difference(0) == 0 && core.Difference(null) == null, "Zero versus unknown");
        core.Text = "-17";
        check(core.Difference(-8) == -9 && draft.Targets[1].Steps == -50, "Per-core signed difference");
        core.Text = "x";
        check(draft.Invalid == 1 && draft.Edited == 5 && core.Difference(0) == null, "Bad target excluded");
        check(draft.Fill("") && draft.Edited == 0 && draft.Invalid == 0, "Clear all");
        Dictionary<int, CppcCapabilities> caps = new() { [0] = new(180, 115, 19, 19), [4] = new(180, 115, 19, 19) };
        check(!CurveDraft.Preferred(0, caps) && !CurveDraft.Preferred(2, caps), "No ranking without distinction");
        caps.Add(2, new(170, 115, 19, 19));
        check(CurveDraft.Preferred(0, caps) && CurveDraft.Preferred(4, caps) && !CurveDraft.Preferred(2, caps), "Tied leaders");
    }
}
