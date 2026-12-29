using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using TayaGioc.Core;

namespace TayaGioc.Desktop;

public partial class MainWindow
{
    private void WorkloadPage(MetricHistory.Replay replay, StackPanel tabs)
    {
        Section(tabs);
        var a = _workloadA;
        var b = _workloadB;
        var tools = new StackPanel { Orientation = Orientation.Horizontal };
        void Add(string label, string tip, bool enabled, Action run)
        {
            var button = SmallButton(label);
            button.IsEnabled = enabled && !WorkloadBusy;
            button.ToolTip = tip;
            button.Margin = new Thickness(0, 0, 6, 0);
            button.Click += (_, _) => run();
            tools.Children.Add(button);
        }
        Add("导入 B", $"选择与 {_replayName} 匹配的负载结果 JSON。", true, async () => await PickWorkloadAsync(false));
        Add("固定 B 为 A", "保留当前结果为基线，再导入同一份 CSV 的另一段负载结果。", b != null, PinWorkload);
        Add("载入 A", "选择另一份 CSV 和对应的负载结果 JSON。", true, async () => await PickWorkloadAsync(true));
        Add("清除 A", "移除负载基线，保留 B。", a != null, ClearWorkloadA);

        var template = SmallButton("导出模板");
        template.IsEnabled = !WorkloadBusy && _measuring == null;
        template.ToolTip = "将当前 CSV 的校验值与「区间对照」中 B 的起止时间填入 JSON 模板。未选区间时使用全段。";
        template.Click += async (_, _) => await SaveWorkloadTemplateAsync();
        var source = Caption(WorkloadBusy || _measuring != null ? "处理中…" :
            _selection is { } range ? $"模板范围    第 {range.First + 1}–{range.Last + 1} 帧" : $"模板范围    全段 · {replay.Count} 帧");
        source.TextAlignment = TextAlignment.Right;
        source.Margin = new Thickness(0, 0, 10, 0);
        source.ToolTip = template.ToolTip;
        Section(Line((tools, 0), (source, 1), (template, 0)));
        if (_workloadError.Length > 0) Section(Note(_workloadError));

        if (a == null && b == null)
        {
            static Grid Step(string title, string detail)
            {
                var row = Line((Text(title, 13, Mint, true), -92), (Note(detail), 1));
                row.Margin = new Thickness(0, 4, 0, 4);
                return row;
            }
            Section(Card(Column(Heading("用已有结果对照吞吐率与单位能耗", "外部 JSON  ·  离线分析"),
                Step("准备模板", "在「区间对照」选择时段，导出模板并填入平台、负载、版本、工况、完成量和单位。已有对应的结果文件可直接导入。"),
                Step("导入 B", "选择当前 CSV 对应的结果文件。核对起止时间，再关联本次运行的配置快照。"),
                Step("选择基线", "同一份 CSV 可先「固定 B 为 A」，再导入另一次结果。跨文件时用「载入 A」选择基线 CSV 和结果文件。"),
                Step("核对条件", "两次运行的负载条件和关联快照一致时显示相对变化。功耗完整覆盖才计算单位能耗。"))));
        }
        else
        {
            tools = new StackPanel { Orientation = Orientation.Horizontal };
            Add(a?.Configuration == null ? "关联 A 快照" : "更换 A 快照", "选择基线 A 对应的配置快照 JSON。",
                a != null, async () => await PickWorkloadSnapshotAsync(true));
            Add(b?.Configuration == null ? "关联 B 快照" : "更换 B 快照", "选择当前结果 B 对应的配置快照 JSON。",
                b != null, async () => await PickWorkloadSnapshotAsync(false));
            var difference = _workloadDifference;
            var status = a == null ? "固定当前结果或载入基线 A，并关联两份配置快照。" :
                b == null ? "导入当前 CSV 的结果 B，并关联两份配置快照。" :
                difference == null ? "负载条件与快照配置一致。" : $"{difference}，不计算相对变化。";
            var message = Text(status, 13, difference == null ? Muted : Thermal);
            message.TextWrapping = TextWrapping.Wrap;
            message.Margin = new Thickness(6, 0, 0, 0);
            Section(Line((tools, 0), (message, 1)));
            var hint = Caption(_verifying ? "验证用例    ·    负载与完成量为模拟数据，仅用现场采样核对计算。" :
                "平台与完成量来自外部结果，快照由你手动关联。CSV 校验无法确认实际平台或稳定性。");
            hint.TextWrapping = TextWrapping.Wrap;
            Section(hint);
            Section(WorkloadMetrics(a, b, difference == null));
            Section(WorkloadSources(a, b));
        }
    }

    private static TextBlock WorkloadCell(string value, Brush color, string? detail = null)
    {
        var cell = Text(value, 13, value == "—" ? Muted : color);
        cell.TextAlignment = TextAlignment.Right;
        cell.Margin = new Thickness(8, 0, 0, 0);
        cell.ToolTip = new TextBlock { Style = null, Text = detail ?? value, TextWrapping = TextWrapping.Wrap, MaxWidth = 400 };
        return cell;
    }

    private Border WorkloadMetrics(WorkloadRun? a, WorkloadRun? b, bool comparable)
    {
        static string Number(double value) => value is > 0 and < .001 or >= 1e6 ? value.ToString("G4") : value.ToString("0.###");
        static Grid Cells(string label, string left, string right, string change) =>
            Line((Text(label, 13, Ink, true), -112), (WorkloadCell(left, Blue), 1),
                (WorkloadCell(right, Mint), 1), (WorkloadCell(change, Ink), -116));
        var header = Cells("运行指标", "A    基线", "B    当前", "B 相对 A");
        header.Height = 28;
        var panel = Column(header);
        void Metric(string label, Func<WorkloadRun, string> read, Func<WorkloadRun, double?>? compare = null)
        {
            string change = "—";
            if (comparable && a != null && b != null && compare != null &&
                compare(a) is double prior && prior > 0 && compare(b) is double current)
            {
                double percent = (current - prior) / prior * 100;
                if (double.IsFinite(percent))
                {
                    string value = Math.Abs(percent) is < .01 or >= 1e6 ? percent.ToString("G3") : percent.ToString("0.##");
                    change = (percent > 0 ? "+" : "") + value + "%";
                }
            }
            panel.Children.Add(Row(Cells(label, a == null ? "—" : read(a), b == null ? "—" : read(b), change),
                Compact ? 24 : 28));
        }
        Metric("完成量", r => $"{r.Result.Completed:G29} {r.Result.Unit}");
        Metric("耗时", r => $"{Number(r.Seconds)} s");
        Metric("吞吐率", r => $"{Number(r.Throughput)} {r.Result.Unit}/s", r => r.Throughput);
        Metric("封装功耗覆盖", r => r.CoveredSeconds == 0 ? $"无连续读数  ·  {r.PowerSampleTimes} 点" :
            $"{Number(r.CoveredSeconds)} s  ·  {(r.JoulesPerUnit == null ? "部分" : "完整")}  ·  {r.PowerSampleTimes} 点");
        Metric("估算封装能耗", r => r.EnergyJoules is double energy ? $"{Number(energy)} J" : "—");
        Metric("单位能耗", r => r.JoulesPerUnit is double joules ? $"{Number(joules)} J/{r.Result.Unit}" : "—",
            r => r.JoulesPerUnit);
        var note = Caption("能耗仅计有效时段。完整覆盖才估算单位能耗，基线值为零时不计算相对变化。");
        note.TextWrapping = TextWrapping.Wrap;
        note.Margin = new Thickness(0, 5, 0, 0);
        panel.Children.Add(note);
        if (a?.SparsePower == true || b?.SparsePower == true) panel.Children.Add(SparsePowerNote());
        var card = Card(panel);
        card.Padding = new Thickness(14, 6, 14, 9);
        return card;
    }

    private Border WorkloadSources(WorkloadRun? a, WorkloadRun? b)
    {
        static Grid Cells(string label, TextBlock left, TextBlock right) =>
            Line((Text(label, 13, Muted), -112), (left, 1), (right, 1));
        var panel = Column();
        void Header(string label, string left, string right)
        {
            var header = Cells(label, WorkloadCell("A    " + left, Blue), WorkloadCell("B    " + right, Mint));
            header.Height = 32;
            panel.Children.Add(header);
        }
        void Field(string label, Func<WorkloadRun, string?> read, Func<WorkloadRun, string?>? detail = null)
        {
            TextBlock Cell(WorkloadRun? run)
            {
                if (run == null) return WorkloadCell("—", Muted);
                var value = read(run);
                return string.IsNullOrWhiteSpace(value) ? WorkloadCell("—", Muted, run.Configuration == null ? "未关联快照" : "快照中该字段缺测") :
                    WorkloadCell(value, Ink, detail?.Invoke(run));
            }
            panel.Children.Add(Row(Cells(label, Cell(a), Cell(b)), Compact ? 23 : 26));
        }
        Header("外部结果", a == null ? "未载入" : "CSV 已匹配", b == null ? "未导入" : "CSV 已匹配");
        Field("平台标识", r => r.Result.Platform);
        Field("负载", r => r.Result.Workload);
        Field("版本", r => r.Result.Version);
        Field("工况", r => r.Result.Scenario);
        Field("开始时间", r => $"{r.Result.Start:yyyy-MM-dd HH:mm:ss.fff zzz}", r => $"{r.Result.Start:O}");
        Field("结束时间", r => $"{r.Result.End:yyyy-MM-dd HH:mm:ss.fff zzz}", r => $"{r.Result.End:O}");
        Field("CSV SHA-256", r => r.Result.CsvSha256[..16] + "…", r => r.Result.CsvSha256);
        if (a?.Configuration != null || b?.Configuration != null)
        {
            Header("配置快照", a?.Configuration == null ? "未关联" : "已关联", b?.Configuration == null ? "未关联" : "已关联");
            Field("处理器", r => r.Configuration?.CpuName);
            Field("核心拓扑", r => r.Configuration is { Cores.Count: > 0 } s ? ProcessorInfo(s) : null);
            Field("主板", r => r.Configuration?.Board);
            Field("BIOS", r => r.Configuration?.Bios);
            Field("内存容量", r => r.Configuration is { Dimms.Count: > 0 } s ? Total(s) : null);
            Field("配置速率", r => r.Configuration is { Dimms.Count: > 0 } s ?
                string.Join(" / ", s.Dimms.Select(d => d.ConfiguredSpeed is > 0 ? $"{d.ConfiguredSpeed} MT/s" : "未读取").Distinct()) : null);
            Field("显卡", r => r.Configuration?.Gpu);
            Field("系统", r => r.Configuration?.Os);
            Field("活动电源计划", r => r.Configuration?.ActivePowerPlan);
            Field("快照时间", r => r.Configuration?.CapturedOn);
        }
        var card = Card(panel);
        card.Padding = new Thickness(14, 6, 14, 6);
        return card;
    }
}
