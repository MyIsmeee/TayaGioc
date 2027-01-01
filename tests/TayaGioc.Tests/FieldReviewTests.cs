using System.Text;
using System.Text.Json;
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
    }
}
