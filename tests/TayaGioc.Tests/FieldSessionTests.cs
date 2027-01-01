using TayaGioc.Core;

internal static class FieldSessionTests
{
    public static void Run(Action<bool, string> check, Action<Action, string> reject)
    {
        var sample = PreferenceSample.Create();
        var catalog = WindowsCatalog.Evaluate(null, build: sample.Build);
        catalog["B077/System"] = new(RuleStatus.Matched, "部分启用");
        catalog["D031/Current"] = new(RuleStatus.Unknown);
        var keys = FieldInventory.All.Where(f => f.Rule == "B077").ToArray();
        FieldSnapshot Record(bool swap)
        {
            var rows = FieldInventory.All.Select(field =>
            {
                if (field.Rule == "B077")
                    return new FieldReading(field.Id, FieldKind.Flag, (field == keys[0]) == swap ? "1" : "0");
                if (field.Rule == "D031" && field.Name == "GameDVR_Enabled")
                    return new FieldReading(field.Id, FieldKind.Dword, swap ? "0" : "1");
                return new FieldReading(field.Id, FieldKind.Unavailable, Issue: FieldIssue.QueryFailed);
            }).ToArray();
            return new(FieldSnapshot.Format, 1, sample.Captured, sample.Build, sample.Session, rows);
        }
        var before = Record(false);
        var after = Record(true);
        var draft = new PreferenceDraft(sample);
        draft.Catalog.Refresh(catalog, before);
        draft.Catalog.Select("B077", "System", "加入核对");
        draft.Catalog.Select("D031", "Current", "关闭");
        draft.Catalog.Select("D031", "Default", "开启");
        var profile = WindowsProfile.Capture("原始目标", draft);
        var restored = profile.Replace(draft);
        Array.Reverse(before.Fields);
        draft.Catalog.Refresh(catalog, before);
        check(!draft.HasConflict, "Stable IDs independent of field order");
        foreach (var state in new[] { draft, restored })
        {
            state.Catalog.Refresh(catalog, after);
            check(state.Catalog.Conflict("B077", "System") && state.Catalog.ChangedOriginals("B077", "System").Count() == 2,
                "Task membership drift under the same partial label");
            check(state.Catalog.Conflict("D031", "Current") && !state.Catalog.Conflict("D031", "Default"),
                "Partial evidence drift does not change template");
            reject(() => state.Backup(), "Member change blocks preview backup");
            reject(() => WindowsProfile.Capture("冲突", state), "Member change blocks target capture");
            reject(() => state.Catalog.Select("D031", "Current", "开启"), "Cannot silently replace the baseline");
            state.Catalog.Refresh(catalog, before);
            check(!state.HasConflict, "Returning to baseline clears conflict");
            state.Catalog.Refresh(catalog, after);
            state.Catalog.Select("D031", "Current", null);
            state.Catalog.Select("D031", "Current", "关闭");
            check(!state.Catalog.Conflict("D031", "Current"), "Remove then reselect captures a fresh baseline");
            state.Clear();
            check(!state.HasConflict && !state.Catalog.FieldsChanged("B077", "System"), "Clear removes member baselines");
        }
        reject(() => draft.Catalog.Refresh(catalog, before with { Build = 19045 }), "Cross-build field association");

        FieldSnapshot Extend(bool updated) => before with
        {
            Version = 2,
            Fields = [.. before.Fields, .. FieldInventory.ForVersion(2).Skip(before.Fields.Length).Select(f =>
                new FieldReading(f.Id, FieldKind.Dword, updated && f.Policy ? "1" : "0"))]
        };
        var expanded = Extend(false);
        var updated = Extend(true);
        draft.Catalog.Refresh(catalog, expanded);
        draft.Catalog.Select("D153", "System", "开启");
        draft.Catalog.Select("B074", "Current", "加入核对");
        draft.Catalog.Refresh(catalog, updated);
        var policy = FieldInventory.Supplement.Single(f => f.Rule == "D153" && f.Policy);
        check(draft.Catalog.Conflict("D153", "System") &&
            draft.Catalog.ChangedOriginals("D153", "System").Single().Id == policy.Id &&
            !draft.Catalog.Conflict("B074", "Current"), "System policy drift never replaces a personal bookmark");
        reject(() => draft.Backup(), "A changed fast startup policy blocks backup");
        draft.Catalog.Refresh(catalog, expanded);
        check(!draft.HasConflict && expanded.Compare(updated).Single(c => c.Id == policy.Id) is
            { Difference: FieldDifference.Changed, Policy: true, RequiresReview: true }, "v2 policy change and return to baseline");

        FieldSnapshot WithServices(bool change) => expanded with
        {
            Version = 3,
            Fields = [.. FieldInventory.ForVersion(3).Select(f => f.Rule switch
            {
                "B011" when f.Name == "Start" => new FieldReading(f.Id, FieldKind.Dword, "2"),
                "B011" or "B064" or "D004" => new FieldReading(f.Id, FieldKind.Dword, change ? "1" : "0"),
                _ => new FieldReading(f.Id, FieldKind.Unavailable, Issue: FieldIssue.QueryFailed)
            })]
        };
        var latest = WithServices(false);
        draft.Clear();
        var services = new Dictionary<string, RuleState>(catalog) { ["B011/System"] = new(RuleStatus.Matched, "自动") };
        draft.Catalog.Refresh(services, latest);
        draft.Catalog.Select("B011", "System", "手动");
        draft.Catalog.Select("B064", "Current", "加入核对");
        draft.Catalog.Select("D004", "Default", "隐藏");
        draft.Catalog.Refresh(services, WithServices(true));
        check(draft.Catalog.Conflict("B011", "System") &&
            draft.Catalog.ChangedOriginals("B011", "System").Single().Id == FieldInventory.Delayed.Single(f => f.Rule == "B011").Id,
            "A changed delay setting blocks the selected service even with the same Start value");
        check(!draft.Catalog.Conflict("B064", "Current") && !draft.Catalog.Conflict("D004", "Default"),
            "User and system policies cannot change a bookmark or a new-user template");
        draft.Catalog.Refresh(services, latest);
        check(!draft.HasConflict, "Restoring service delay clears the conflict");

        var dir = Directory.CreateTempSubdirectory("TayaGioc-FieldSession-");
        string a = Path.Combine(dir.FullName, "a.winfields.json"), b = Path.Combine(dir.FullName, "b.winfields.json");
        try
        {
            File.WriteAllBytes(a, before.Encode());
            File.WriteAllBytes(b, after.Encode());
            var empty = new FieldSession();
            reject(() => empty.Open(b, true, default), "Reference requires a baseline");
            var single = empty.Open(a, false, default);
            check(single.Comparison == null && single.Live == null && single.Rows.Length == 118, "Offline file inspection");
            reject(() => single.Export(false, false), "An external snapshot is not a live capture");
            var pair = single.Open(b, true, default);
            check(pair.Rows.Count(r => r.Difference == FieldDifference.Changed) == 3 &&
                pair.Export(true, true).SequenceEqual(before.DifferenceReport(after)), "Offline comparison uses all fields");
            var session = pair.WithLive(before);
            check(session.Right == session.Reference && session.Export(false, false).SequenceEqual(before.Encode()),
                "Refresh does not silently replace the reference or export its values");
            var live = session.CloseReference();
            check(live.Reference == null && live.Right == before && !live.Rows.Any(r => r.Difference == FieldDifference.Changed),
                "Switch back to the live read");
            reject(() => live.Export(false, true), "No stale original export");
            reject(() => live.Export(true, true), "No stale live comparison export");
            check(session.Open(b, false, default).Reference == null && session.Clear().Live == before,
                "New baseline drops B and clearing never discards the live capture");
            var mixed = pair.WithLive(expanded);
            var switched = mixed.CloseReference();
            check(mixed.Rows.Length == 118 && switched.Rows.Count(r => r.NotCollected) == 16 &&
                switched.Export(true, false).SequenceEqual(before.DifferenceReport(expanded)) &&
                switched.Clear().Rows.Length == 134, "Switch v1 files to v2 live without borrowing unavailable readings");
            File.WriteAllBytes(b, expanded.Encode());
            var servicesSession = pair.WithLive(latest).Open(b, false, default);
            check(servicesSession.Rows.Count(r => r.NotCollected) == 14 &&
                servicesSession.Export(true, false).SequenceEqual(expanded.DifferenceReport(latest)) &&
                servicesSession.Clear().Rows.Length == 148, "Replacing the v1 pair exposes v2 versus v3 live");
            File.WriteAllText(b, "{}");
            reject(() => session.Open(b, true, default), "Invalid reference rejected");
            check(session.Right == pair.Reference && session.Original == pair.Original, "Failed load preserves both files");
            try { session.Open(a, true, new(true)); throw new InvalidOperationException("Cancellation ignored"); }
            catch (OperationCanceledException) { check(true, "Cancelled before reading file"); }
        }
        finally { File.Delete(a); File.Delete(b); dir.Delete(); }
    }
}
