using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using TayaGioc.Core;

internal static class WindowsProfileTests
{
    public static void Run(Action<bool, string> check, Action<Action, string> reject)
    {
        var sample = PreferenceSample.Create();
        var draft = new PreferenceDraft(sample);
        var empty = WindowsProfile.Capture("空方案", draft);
        check(WindowsProfile.Decode(empty.Encode()).Count == 0 && empty.Matches(draft), "Empty named profile");
        draft.Set("INPUT-02", new(5));
        draft.Set("INPUT-01", new(0, 0, 10));
        draft.Set("POWER-01", PreferenceValue.Power(sample.Schemes[1].Id));
        draft.Catalog.Select("D001", "Current", "图标和标签");
        draft.Catalog.Select("D001", "Default", "隐藏");
        draft.Catalog.Select("B077", "System", "加入核对");
        draft.Catalog.Select("D153", "System", "开启");
        var profile = WindowsProfile.Capture("工作站", draft);
        var bytes = profile.Encode();
        var file = WindowsProfile.Decode([.. Encoding.UTF8.Preamble, .. bytes]);
        check(file.Name == profile.Name && file.Build == sample.Build && file.Count == 7 && file.Matches(draft),
            "Native values, scope-specific goals and topics survive UTF-8 round trip");
        var raw = Encoding.UTF8.GetString(bytes);
        check(!new[] { "readings", "schemes", "stored", "before", "session", "captured", "context" }.Any(raw.Contains),
            "No original readings or device evidence in a target file");
        reject(() => PreferenceBackup.Decode(bytes), "Profile is not evidence");
        reject(() => WindowsProfile.Decode(draft.Backup().Encode()), "Backup is not a profile");
        foreach (string invalid in new[] { "", "  ", " a", "a ", "a\rb", "a\u202eb", "b\uFFFD", "a\ud800", new string('a', 65) })
            reject(() => WindowsProfile.Capture(invalid, draft), "Invalid profile name");
        reject(() => WindowsProfile.Decode(new byte[WindowsProfile.MaxBytes + 1]), "Bound profile input");
        reject(() => WindowsProfile.Decode(Encoding.UTF8.GetBytes(raw.Replace("{", "{\"kind\":\"extra\","))), "Duplicate JSON property");
        reject(() => WindowsProfile.Decode("{"u8), "Truncated file");
        void Invalid(Action<JsonNode> edit)
        {
            var root = JsonNode.Parse(bytes)!;
            edit(root);
            reject(() => WindowsProfile.Decode(JsonSerializer.SerializeToUtf8Bytes(root)), "Invalid file rejected before staging");
        }
        Invalid(o => o["kind"] = PreferenceBackup.Format);
        Invalid(o => o["schemaVersion"] = 2);
        Invalid(o => o["name"] = null);
        Invalid(o => o["build"] = 19045);
        Invalid(o => o["targets"] = null);
        Invalid(o => o["targets"]![1] = null);
        Invalid(o => o["targets"]![1]!["value"]!["number"] = 21);
        Invalid(o => o["targets"]![1]!["value"]!["number"] = "5");
        Invalid(o => o["targets"]![0]!["value"]!["threshold1"] = -1);
        Invalid(o => o["targets"]![2]!["value"]!["scheme"] = Guid.Empty);
        Invalid(o => o["targets"]![2]!["scope"] = "Current");
        Invalid(o => o["targets"]![0]!["choice"] = "隐藏");
        Invalid(o => o["targets"]![3]!["path"] = "unrecognized");
        Invalid(o => o["targets"]![3]!["choice"] = "任意内容");
        Invalid(o => o["targets"]![4]!["scope"] = "Current");
        Invalid(o => o["targets"]![4]!["scope"] = "System");
        Invalid(o => o["targets"]![5]!["id"] = "D017");
        Invalid(o => o["targets"]![5]!["id"] = "D999");
        Invalid(o => o["targets"]!.AsArray().Add(new JsonObject { ["id"] = "D154", ["scope"] = "System", ["choice"] = "关闭" }));
        check(file.Matches(draft) && draft.Dirty, "Rejected imports left all edited goals intact");
        draft.Catalog.Select("D154", "System", "关闭");
        reject(() => WindowsProfile.Capture("冲突", draft), "Cannot export conflicting goals");
        draft.Clear();
        var loaded = file.Replace(draft);
        check(draft.Count == 0 && !loaded.Dirty && file.Matches(loaded), "Open into a new clean draft");
        loaded.Catalog.Select("D001", "Current", null);
        check(!file.Matches(loaded), "Removing one scope changes the profile");
        loaded.Catalog.Select("D001", "Current", "图标和标签");
        check(file.Matches(loaded) && !loaded.Dirty, "Restoring goals out of order clears dirty state");
        CheckReview(file, check, reject);
        CheckFiles(file, empty, check, reject);
        var full = new PreferenceDraft(sample);
        foreach (var rule in WindowsCatalog.Rules.Values.Where(r => r.Alias == null))
        foreach (string scope in rule.Scopes)
            if (full.Catalog.Get(rule.Id, scope).Status != RuleStatus.Inapplicable &&
                rule.Options(scope, sample.Build) is [var target, ..]) full.Catalog.Select(rule.Id, scope, target);
        var large = WindowsProfile.Decode(WindowsProfile.Capture("全目录", full).Encode());
        check(large.Count > 250 && large.Matches(large.Replace(draft)), "Every allowed sample target fits a single file");
    }

    private static void CheckReview(WindowsProfile file, Action<bool, string> check, Action<Action, string> reject)
    {
        var sample = PreferenceSample.Create();
        var a = new PreferenceDraft(sample);
        var states = WindowsCatalog.Evaluate(null, build: sample.Build);
        states["D001/Current"] = new(RuleStatus.Matched, "仅图标");
        states["B077/System"] = new(RuleStatus.Matched, "部分启用");
        a.Catalog.Refresh(states);
        a.Set("INPUT-02", new(19));
        a.Catalog.Select("D154", "System", "关闭");
        a.Catalog.Select("D001", "Default", "隐藏");
        a.MarkSaved();
        var review = file.Compare(a);
        WindowsProfileRow Row(string id, string scope = "Current") => review.Rows.Single(r => r.Id == id && r.Scope == scope);
        check(review.Rows.Length == 8 && review.Rows.Count(r => r.Different) == 7 &&
            review.Rows.Count(r => r.ObservedDifferent == true) == 4 && review.Rows.Count(r => r.CanUse) == 4,
            "Independent A/B and observed comparisons by scope");
        check(review.Details.Contains("输入与设备") && review.Details.Contains("当前用户") && review.Details.Contains("新用户") &&
            review.Details.Contains("系统"), "Categorized difference breakdown");
        check(Row("D001").ObservedDifferent == true && Row("D001", "Default").ObservedDifferent == null &&
            Row("B077", "System").ObservedDifferent == null && Row("D154", "System").ObservedDifferent == null,
            "Template, checklist and A-only rows cannot establish B differences");
        check(review.CanReplace && review.CanMerge && Row("D153", "System").Verdict == "依赖冲突" &&
            !Row("D153", "System").CanUse && !Row("INPUT-02").CanUse && !a.Dirty, "Compare is read-only");
        WindowsProfileRow[] Filter(WindowsProfileFilter mode) => review.Rows.Where(r => r.Matches(mode)).ToArray();
        check(Filter(WindowsProfileFilter.All).Length == 8 && Filter(WindowsProfileFilter.Different).Length == 7 &&
            Filter(WindowsProfileFilter.ObservedDifferent).Length == 4 && Filter(WindowsProfileFilter.CanUse).Length == 4,
            "Filter A/B intentions independently of observations and merge eligibility");
        check(Filter(WindowsProfileFilter.Conflict) is [{ Id: "D153", CanUse: false }] &&
            Filter(WindowsProfileFilter.Inapplicable).Length == 0, "Only conflicting B goals enter the dependency filter");
        var subset = new PreferenceDraft(sample);
        subset.Catalog.Refresh(states);
        check(file.Merge(subset, filter: WindowsProfileFilter.ObservedDifferent) == 4 &&
            subset.Catalog.Target("D001", "Current") != null && subset.Catalog.Target("D001", "Default") == null &&
            subset.Catalog.Target("B077", "System") == null, "Filtered merge excludes hidden scopes and checklist rows");
        check(file.Merge(subset, filter: WindowsProfileFilter.ObservedDifferent) == 0 &&
            file.Merge(subset, filter: WindowsProfileFilter.CanUse) == 3, "Re-evaluate filtered merge on the latest draft");
        check(file.Merge(a, Row("INPUT-02") with { CanUse = true }) == 0 &&
            file.Merge(a, Row("D001")) == 1 && file.Merge(a, Row("D001")) == 0, "Re-check stale or fabricated row choices");
        check(file.Merge(a) == 3 && file.Merge(a) == 0 && a.Dirty && !a.HasConflict && a.Target("INPUT-02") == new PreferenceValue(19)
            && a.Catalog.Target("D154", "System") == "关闭" && a.Catalog.Target("D153", "System") == null,
            "Batch merge preserves A and skips incompatible power goals");
        var old = new PreferenceDraft(sample with { Build = 19045 });
        var prior = file.Compare(old);
        check(!prior.CanReplace && prior.Rows.Single(r => r.Id == "D001" && r.Scope == "Current").Verdict == "不适用",
            "Build-specific choice compared on an earlier version");
        check(prior.Rows.Where(r => r.Matches(WindowsProfileFilter.Inapplicable)).ToArray() is
            [{ Id: "D001", Scope: "Current" }], "Incompatible scope does not disqualify a compatible template");
        reject(() => file.Replace(old), "Never silently drop an inapplicable target");
        check(old.Count == 0 && file.Merge(old) == 6 && old.Catalog.Target("D001", "Default") == "隐藏",
            "User can still explicitly merge independent compatible goals");
        var changed = new PreferenceDraft(sample with
        {
            Schemes = [sample.Schemes[0] with { Name = sample.Schemes[1].Name }],
            Readings = sample.Readings.Select(r => r.Id == "INPUT-02" ? r with { Current = new(5) } :
                r.Id == "INPUT-01" ? r with { Current = null, Reason = "未能读取" } : r).ToArray()
        });
        var blocked = file.Compare(changed);
        check(!blocked.CanReplace && blocked.Rows.Single(r => r.Id == "POWER-01").Verdict == "计划缺失" &&
            blocked.Rows.Single(r => r.Id == "INPUT-02").ObservedDifferent == false &&
            blocked.Rows.Single(r => r.Id == "INPUT-01").ObservedDifferent == null,
            "Missing GUID, satisfied goal and missing evidence are distinct");
        check(blocked.Rows.Where(r => r.Matches(WindowsProfileFilter.Inapplicable)).ToArray() is
            [{ Id: "POWER-01" }], "A missing plan is inapplicable, unlike an unknown or satisfied reading");
        reject(() => file.Replace(changed), "Replace cannot lose satisfied goals");
        check(changed.Count == 0 && file.Merge(changed) == 4 && changed.Target("POWER-01") == null, "No matching by plan name");

        var twin = new PowerChoice(new Guid("10000000-0000-0000-0000-000000000002"), sample.Schemes[0].Name);
        var longName = sample.Schemes[1] with { Name = new string('测', 256) };
        var plans = new PreferenceDraft(sample with { Schemes = [sample.Schemes[0], twin, longName] });
        plans.Set("POWER-01", PreferenceValue.Power(twin.Id));
        var power = file.Compare(plans).Rows.Single(r => r.Id == "POWER-01");
        check(power.Current != power.Candidate && power.Current.Replace("\n", "") == sample.Schemes[0].Id.ToString("N") &&
            power.Candidate.Replace("\n", "") == twin.Id.ToString("N"), "Same-name plans with matching prefixes show complete IDs");
        check(power.Target.Length <= 16 && power.Detail.Contains(longName.Name) && power.Detail.Contains(longName.Id.ToString()),
            "Long plan names stay in the tooltip with the complete GUID");
        plans.Refresh(sample with { Schemes = [sample.Schemes[0] with { Name = new string('测', 128) }] });
        var missing = file.Compare(plans).Rows.Single(r => r.Id == "POWER-01");
        check(missing.Current != missing.Candidate && missing.Detail.Contains(twin.Id.ToString()),
            "Missing plans still participate in prefix collision checks");
    }

    private static void CheckFiles(WindowsProfile file, WindowsProfile empty, Action<bool, string> check, Action<Action, string> reject)
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            string path = Path.Combine(folder.FullName, "sample.winprofile.json");
            file.Write(path, false);
            try { empty.Write(path, false); throw new InvalidOperationException("Overwrote profile"); }
            catch (IOException) { check(WindowsProfile.Read(path).Count == file.Count, "No implicit overwrite"); }
            reject(() => file.Write(Path.Combine(folder.FullName, "sample.winplan.json"), true), "Cannot overwrite backups");
            try { empty.Write(path, true, new(true)); throw new InvalidOperationException("Ignored cancellation"); }
            catch (OperationCanceledException) { check(WindowsProfile.Read(path).Name == file.Name, "Cancelled save preserved original"); }
            empty.Write(path, true);
            check(WindowsProfile.Read(path).Count == 0 && folder.GetFiles().Length == 1, "Explicit replacement leaves no temp file");
        }
        finally { folder.Delete(true); }
    }
}
