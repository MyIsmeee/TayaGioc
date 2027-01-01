using System.Text;
using System.Text.Json;
using System.Security.Cryptography;
using TayaGioc.Core;

internal static class FieldReviewTests
{
    public static void Run(Action<bool, string> check, Action<Action, string> reject)
    {
        var fields = FieldInventory.All;
        var initial = fields.Select(field => field.Source switch
        {
            FieldSource.ActiveScheme => new FieldReading(field.Id, FieldKind.Scheme, "10000000-0000-0000-0000-000000000001"),
            FieldSource.TaskEnabled or FieldSource.SessionFlag => new FieldReading(field.Id, FieldKind.Flag, "1"),
            _ => new FieldReading(field.Id, FieldKind.MissingKey)
        }).ToArray();
        var original = new FieldSnapshot(FieldSnapshot.Format, 1, DateTimeOffset.UtcNow, 26100, 1, initial);
        var current = FieldSnapshot.Decode([.. Encoding.UTF8.Preamble, .. original.Encode()]);
        Array.Reverse(current.Fields);
        var first = FieldReview.Inspect(original);
        check(first.Length == fields.Count && first.Select(row => row.FieldId).Distinct().Count() == fields.Count &&
            first.SequenceEqual(FieldReview.Inspect(current)), "Inspect in stable order independent of file order");
        check(first.Select(r => r.Id).Distinct().SequenceEqual(WindowsMenu.All.Select(item => item.Id)
            .Where(id => fields.Any(field => field.Rule == id))), "Field review follows the feature directory");
        check(first.DistinctBy(r => (r.Id, r.Scope, r.Field)).Count() == fields.Count &&
            first.Count(r => r.Id == "D045") == 12 && first.Count(r => r.Id == "D046") == 14,
            "Disambiguate same-name members without removing shared fields");
        check(first.Where(r => r.Id == "D069").All(r => r.Merged && r.RequiresReview && r.Detail.Contains("合并视图")) &&
            first.Where(r => r.Id == "B060").All(r => r.Policy && r.Missing && !r.RequiresReview),
            "Merged source requires review even if absent, policy requires a value");
        check(first.Single(r => r.Id == "B135").Now == "已启用" &&
            first.First(r => r.Id == "B077").Detail.Contains(@"\Microsoft\Windows\Device Information\") &&
            first.Single(r => r.Id == "B011").Detail.Contains(@"\Services\SysMain\Start"),
            "Task, session, service evidence has explicit provenance");

        void Set(string id, FieldKind kind, string? data = null, FieldIssue? issue = null,
            string scope = "Current", int member = 0)
        {
            var field = fields.Where(f => f.Rule == id && f.Scope == scope).ElementAt(member);
            int index = Array.FindIndex(current.Fields, row => row.Id == field.Id);
            current.Fields[index] = new(field.Id, kind, data, issue);
        }
        Set("B060", FieldKind.String, "all");
        Set("B060", FieldKind.String, "error", scope: "System");
        Set("D031", FieldKind.MissingValue);
        Set("D031", FieldKind.Dword, "0", member: 1);
        Set("B077", FieldKind.Unavailable, issue: FieldIssue.AccessDenied, scope: "System");
        Set("B077", FieldKind.Flag, "0", scope: "System", member: 1);
        Set("POWER-01", FieldKind.Scheme, "10000000-0000-0000-0000-000000000002", scope: "System");
        Set("SHELL-01", FieldKind.String, "");
        Set("SHELL-02", FieldKind.Binary, "");
        Set("SHELL-03", FieldKind.Qword, "18446744073709551615");

        var second = FieldReview.Inspect(current);
        check(second.Single(r => r.Id == "SHELL-01").Now == "空字符串" &&
            second.Single(r => r.Id == "SHELL-02").Now == "空二进制" &&
            second.Single(r => r.Id == "SHELL-03").Now == "QWORD 18446744073709551615",
            "Empty values and full QWORD range survive presentation");
        check(second.Where(r => r.Id == "B060").All(r => r.Verdict == "策略值" && r.RequiresReview) &&
            second.Single(r => r.Id == "B060" && r.Scope == "System").Now !=
            second.Single(r => r.Id == "B060" && r.Scope == "Current").Now, "Both policy scopes retained");
        var review = new FieldReview(original, current);
        var game = review.Rows.Where(r => r.Id == "D031").ToArray();
        check(game[0].Missing && game[0].Before == "键不存在" && game[0].Now == "值不存在" &&
            game[0].Difference == FieldDifference.Changed && game[1].Now == "DWORD 0",
            "Distinguish missing keys, missing values and zero");
        var task = review.Rows.Where(r => r.Id == "B077").ToArray();
        check(task[0].Unavailable && !task[0].Missing && task[0].Now == "无读取权限" &&
            task[0].Difference == FieldDifference.Unknown && task[1].Difference == FieldDifference.Changed &&
            task[1].Now == "已停用", "Unreadable member does not hide known changes in other members");
        var plan = review.Rows.Single(r => r.Id == "POWER-01");
        check(plan.Before != plan.Now && plan.Detail.Contains("10000000-0000-0000-0000-000000000002"),
            "Inspect complete GUID in details");
        check(new FieldReview(current, current).Rows.Where(r => r.Id == "B060").All(r =>
            r.RequiresReview && r.Difference == FieldDifference.Same), "Equal policy reads still need review");
        check(new FieldReview(original, current with { Session = 2 }).Rows.All(r =>
            r.RequiresReview && r.Difference == FieldDifference.OtherContext), "Unknown context blocks field conclusions");
        using var report = JsonDocument.Parse(original.DifferenceReport(current));
        static bool NamedDifferences(JsonDocument document, FieldReview expected)
        {
            var named = expected.Rows.ToDictionary(row => row.FieldId, row => row.Difference.ToString());
            var fields = document.RootElement.GetProperty("fields");
            return fields.GetArrayLength() == named.Count && fields.EnumerateArray().All(item =>
                item.GetProperty("difference") is { ValueKind: JsonValueKind.String } value &&
                value.GetString() == named[item.GetProperty("id").GetString()!]);
        }
        check(NamedDifferences(report, review), "v1 difference report preserves Same, Changed and Unknown names");
        var another = current with { Session = 2 };
        using var contextReport = JsonDocument.Parse(original.DifferenceReport(another));
        check(NamedDifferences(contextReport, new FieldReview(original, another)), "v1 preserves OtherContext name");
        var groups = review.Rows.GroupBy(r => WindowsCatalog.Key(r.Id, r.Scope)).ToDictionary(g => g.Key);
        var exported = report.RootElement.GetProperty("groups");
        check(exported.GetArrayLength() == groups.Count && exported.EnumerateArray().All(item =>
        {
            var group = groups[item.GetProperty("ruleScope").GetString()!];
            return group.Any(r => r.RequiresReview) == item.GetProperty("requiresReview").GetBoolean() &&
                group.Count(r => r.Difference == FieldDifference.Changed) == item.GetProperty("changed").GetInt32() &&
                group.Count(r => r.Difference == FieldDifference.Unknown) == item.GetProperty("unknown").GetInt32();
        }), "Rendered group counts and review gates match the offline report");

        Set("B057", FieldKind.String, "\n\t\u202E\u2028" + new string('测', 480));
        Set("SHELL-01", FieldKind.Binary, new string('F', FieldSnapshot.MaxFieldBytes * 2));
        var escaped = FieldReview.Inspect(FieldSnapshot.Decode(current.Encode()));
        var text = escaped.Single(r => r.Id == "B057");
        check(!text.Now.Any(char.IsControl) && !text.Detail.Contains('\u202E') && !text.Detail.Contains('\u2028') &&
            text.Now.Contains('…') && text.Detail.Length < 450, "Untrusted text cannot inject lines or directional overrides");
        var binary = escaped.Single(r => r.Id == "SHELL-01");
        check(binary.Now.Length < 45 && binary.Detail.Length < 450 && binary.Now.Contains("1024 字节"),
            "Bound binary data in cells and tooltips");
        var collision = FieldSnapshot.Decode(current.Encode());
        Set("POWER-01", FieldKind.Scheme, "10000000-0000-0010-0000-000000000002", scope: "System");
        Set("SHELL-01", FieldKind.Binary, new string('F', FieldSnapshot.MaxFieldBytes * 2 - 2) + "00");
        var hidden = new FieldReview(collision, current);
        var guid = hidden.Rows.Single(r => r.Id == "POWER-01");
        check(guid.Before != guid.Now && hidden.Rows.Single(r => r.Id == "SHELL-01").Detail.Contains("第 1024 字节"),
            "Colliding GUID labels and truncated binary differences remain distinguishable");
        var raw = Encoding.UTF8.GetString(current.Encode());
        foreach (string invalid in new[] { "\"MissingKey, MissingValue\"", "\"0\"", "0", "\"Unknown\"", "null" })
            reject(() => FieldSnapshot.Decode(Encoding.UTF8.GetBytes(raw.Replace("\"MissingKey\"", invalid))),
                "Reject non-canonical field kinds");
        reject(() => FieldSnapshot.Decode(Encoding.UTF8.GetBytes(raw.Replace("\"AccessDenied\"", "\"AccessDenied, NotFound\""))),
            "Reject combined issue names");
        reject(() => FieldReview.Inspect(original with { Fields = [.. initial.Skip(1)] }), "Never inspect partial manifests");
        reject(() => new FieldReview(original, current with { Kind = "tayagioc.windows-field-diff" }),
            "Never compare a report as a reading");
        Versions(original, check, reject);
    }

    private static void Versions(FieldSnapshot legacy, Action<bool, string> check, Action<Action, string> reject)
    {
        // Pin the public manifest of field IDs, without persisting any readings.
        void Manifest(int version, string expected)
        {
            var ids = string.Join('\n', FieldInventory.ForVersion(version).Select(f => f.Id).Order(StringComparer.Ordinal));
            check(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(ids))) == expected,
                $"Preserve v{version} field identities");
        }
        Manifest(1, "477FBD9B447D8EC65E9D7B834D7C1BD2F2478BD9A4892A869DE3A0FDE1B12146");
        Manifest(2, "E05570F8112F1DE3DB5932395542B33A2315DAC930172FED931B1D550337D6BA");
        Manifest(3, "7E20BF645BD01DB8ABBB4624CBBE308FA8F823B7E9F4838E5A4252A0A2C7370C");
        var fields = FieldInventory.ForVersion(2);
        var additions = fields.Skip(legacy.Fields.Length).ToArray();
        check(fields.Take(118).SequenceEqual(FieldInventory.All) &&
            additions.Length == 16 && additions.All(f => f.Source == FieldSource.Registry64 &&
                f.Scope == (f.Rule == "D016" ? "Current" : "System")), "v2 fixed registry scope");
        var expanded = legacy with
        {
            Version = 2,
            Fields = [.. legacy.Fields, .. additions.Select(f => new FieldReading(f.Id, FieldKind.Dword, "0"))]
        };
        var copy = FieldSnapshot.Decode(expanded.Encode());
        Array.Reverse(copy.Fields);
        var rows = FieldReview.Inspect(copy);
        check(rows.Length == fields.Count && rows.DistinctBy(r => (r.Id, r.Scope, r.Field)).Count() == rows.Length &&
            rows.SequenceEqual(FieldReview.Inspect(expanded)), "Both fast startup fields are distinct and reachable");
        var equal = new FieldReview(expanded, copy);
        check(equal.Rows.All(r => r.Difference == FieldDifference.Same && !r.NotCollected) &&
            equal.Rows.Count(r => r.Id == "D153" && r.Policy && r.RequiresReview) == 1 &&
            equal.Rows.Single(r => r.Id == "B167") is { Policy: true, RequiresReview: true } &&
            equal.Rows.Single(r => r.Id == "B162") is { Policy: false, RequiresReview: false },
            "Distinguish nonstandard policy paths from machine preferences");
        var before = new FieldReview(legacy, copy);
        var after = new FieldReview(copy, legacy);
        check(before.Rows.Count(r => r.NotCollected) == additions.Length &&
            before.Rows.Where(r => r.NotCollected).All(r => r.Difference == FieldDifference.Unknown &&
                !r.Missing && !r.Unavailable && r.RequiresReview && r.Before == "该版本未采集" && r.Now == "DWORD 0") &&
            before.Rows.Where(r => !r.NotCollected).All(r => r.Difference == FieldDifference.Same),
            "Only shared fields can establish changes");
        check(after.Rows.Select(r => (r.FieldId, r.Before, r.Now, r.Difference, r.NotCollected)).SequenceEqual(
            before.Rows.Select(r => (r.FieldId, r.Now, r.Before, r.Difference, r.NotCollected))),
            "Version gaps are symmetric");
        check(legacy.Compare(copy with { Build = legacy.Build + 1 }).All(c => c.Difference == FieldDifference.OtherContext),
            "Different environments still block comparisons across versions");
        using var v1 = JsonDocument.Parse(legacy.DifferenceReport(legacy));
        check(v1.RootElement.GetProperty("version").GetInt32() == 1 &&
            !v1.RootElement.GetProperty("original").TryGetProperty("version", out _) &&
            v1.RootElement.GetProperty("fields").GetArrayLength() == 118, "Preserve v1 report shape");
        using var v2 = JsonDocument.Parse(copy.DifferenceReport(legacy));
        var report = v2.RootElement;
        check(report.GetProperty("version").GetInt32() == 2 &&
            report.GetProperty("original").GetProperty("version").GetInt32() == 2 &&
            report.GetProperty("current").GetProperty("version").GetInt32() == 1 &&
            report.GetProperty("fields").EnumerateArray().Count(f =>
                f.GetProperty("current").GetProperty("issue").GetString() == "NotCollected") == additions.Length &&
            report.GetProperty("groups").EnumerateArray().Sum(g => g.GetProperty("unknown").GetInt32()) == additions.Length,
            "Report identifies both manifests, counts only version gaps as unknown here");

        ServiceAndPolicyFields(legacy, expanded, check, reject);
        reject(() => (expanded with { Version = 4 }).Encode(), "Unknown manifest version");
        reject(() => (expanded with { Version = 1 }).Encode(), "Reject extra v1 rows");
        reject(() => (legacy with { Version = 2 }).Encode(), "Reject missing v2 rows");
        var field = additions[0];
        int index = Array.FindIndex(copy.Fields, row => row.Id == field.Id);
        copy.Fields[index] = new(field.Id, FieldKind.Unavailable, Issue: FieldIssue.AccessDenied);
        check(new FieldReview(legacy, copy).Rows.Single(r => r.FieldId == field.Id) is
            { NotCollected: true, Unavailable: true, Missing: false }, "Report actual failure alongside a version gap");
        var forged = Encoding.UTF8.GetString(copy.Encode()).Replace("AccessDenied", "NotCollected");
        reject(() => FieldSnapshot.Decode(Encoding.UTF8.GetBytes(forged)), "A version gap cannot be supplied as a reading");
        copy.Fields[index] = new("unknown", FieldKind.MissingKey);
        reject(() => legacy.Compare(copy), "Cannot hide a missing v2 identity through cross-version comparison");
    }

    private static void ServiceAndPolicyFields(FieldSnapshot v1, FieldSnapshot v2, Action<bool, string> check,
        Action<Action, string> reject)
    {
        var fields = FieldInventory.ForVersion(3);
        var additions = fields.Skip(v2.Fields.Length).ToArray();
        check(fields == FieldInventory.Latest && fields.Take(134).SequenceEqual(FieldInventory.ForVersion(2)) &&
            additions.Length == 14 && additions.Single(f => f.Source == FieldSource.ServiceStart) is
                { Rule: "B062", Path: "DiagTrack", Scope: "System", Name: "Start" }, "v3 extends the v2 manifest");
        check(FieldInventory.Services.Count == 10 && FieldInventory.Delayed.Count == 10 &&
            FieldInventory.Services.All(service => FieldInventory.Delayed.Any(field =>
                field.Rule == service.Rule && field.Scope == "System" && field.Name == "DelayedAutoStart" &&
                field.Path == @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Services\" + service.Path &&
                field.Source == FieldSource.Registry64 && !field.Policy)), "One delay flag per service, no runtime state");
        check(FieldInventory.AdditionalPolicies.Count == 3 && FieldInventory.AdditionalPolicies.All(f => f.Policy &&
            f.Source == FieldSource.Registry64 && (f.Rule, f.Scope) is ("D004", "Current" or "System") or ("B064", "Current")),
            "Current and machine policy fields do not sample a default profile");

        var v3 = v2 with
        {
            Version = 3, Fields = [.. v2.Fields, .. additions.Select(f => new FieldReading(f.Id, FieldKind.Dword, "1"))]
        };
        var copy = FieldSnapshot.Decode(v3.Encode());
        Array.Reverse(copy.Fields);
        var rows = FieldReview.Inspect(copy);
        check(rows.Length == 148 && rows.SequenceEqual(FieldReview.Inspect(v3)) &&
            rows.DistinctBy(r => (r.Id, r.Scope, r.Field)).Count() == 148 &&
            rows.Single(r => r.Id == "B062" && r.Field == "DelayedAutoStart").Detail.Contains(@"Services\DiagTrack\") &&
            rows.Count(r => r.Id is "B064" or "D004" && r.Policy && r.RequiresReview) == 4,
            "Stable v3 field navigation, policy scopes and service names");
        foreach (var older in new[] { v1, v2 })
        foreach (var (left, right) in new[] { (older, copy), (copy, older) })
        {
            int gap = 148 - older.Fields.Length;
            var review = new FieldReview(left, right);
            check(review.Rows.Count(r => r.NotCollected && r.RequiresReview && r.Difference == FieldDifference.Unknown) == gap &&
                review.Rows.Count(r => r.Difference == FieldDifference.Same) == older.Fields.Length,
                $"Only shared fields determine v{left.Version}/v{right.Version} differences");
            using var report = JsonDocument.Parse(left.DifferenceReport(right));
            var root = report.RootElement;
            check(root.GetProperty("version").GetInt32() == 3 &&
                root.GetProperty("original").GetProperty("version").GetInt32() == left.Version &&
                root.GetProperty("current").GetProperty("version").GetInt32() == right.Version &&
                root.GetProperty("groups").EnumerateArray().Sum(g => g.GetProperty("unknown").GetInt32()) == gap,
                $"v{left.Version}/v{right.Version} exports retain both versions and all groups");
        }
        reject(() => (v3 with { Version = 2 }).Encode(), "Reject extra v2 readings");
        reject(() => (v2 with { Version = 3 }).Encode(), "Reject missing v3 readings");
        int index = Array.FindIndex(copy.Fields, r => r.Id == FieldInventory.Delayed[0].Id);
        copy.Fields[index] = copy.Fields[index] with { Data = "0" };
        check(new FieldReview(v3, copy).Rows.Single(r => r.Difference == FieldDifference.Changed).Field == "DelayedAutoStart",
            "A delay flag may change independently of the startup mode");
        copy.Fields[index] = copy.Fields[index] with { Kind = FieldKind.Flag };
        reject(() => v1.Compare(copy), "A runtime flag cannot replace a stored registry value");
    }
}
