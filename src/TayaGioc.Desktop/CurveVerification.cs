using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using TayaGioc.Core;

namespace TayaGioc.Desktop;

public partial class CurvePage
{
    internal void VerifyEditing()
    {
        if (Query.Visibility != Visibility.Collapsed || _rows.Count != 6)
            throw new InvalidOperationException("离线页面不应提供查询入口。");
        All.Text = "-15";
        Fill.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        _rows[2].Input.Text = "1";
        if (_draft.Invalid != 1 || _rows[2].Delta.Text != "无效") throw new InvalidOperationException();
        Clear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (_draft.Edited != 0 || _draft.Invalid != 0) throw new InvalidOperationException();
        All.Text = "-12";
        Fill.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        _rows[0].Input.Text = "0";
        _rows[3].Input.Text = "-8";
        _rows[5].Input.Text = "";
        VerifyTargets();
    }

    internal void VerifyTargets()
    {
        if (!_rows.Select(r => r.Input.Text).SequenceEqual(["0", "-12", "-12", "-8", "-12", ""]) ||
            _rows.Count(r => r.Delta.Text == "待核对") != 5 || _draft.Edited != 5)
            throw new InvalidOperationException("分核草案或未知基线预览不一致。");
    }

    internal static CurvePage VerifyMixed(Snapshot sample)
    {
        const string processor = "AMD Ryzen 5 9600X";
        var draft = new CurveDraft(sample with { CpuName = processor });
        var page = new CurvePage(draft, () => throw new InvalidOperationException(), () => { });
        var map = sample.Cores.Select((c, i) => new CpuCoreMap(c.Group, c.WindowsCore, c.LogicalProcessors,
            c.LogicalProcessors.Select(t => (uint)t).ToArray(), i, 0)).ToArray();
        var details = new CpuDetails(new("AuthenticAMD", 0x1a, 0x44, 0), [], [], map);
        var layout = new SmuLayout(0x42, [0, 2, 3, 4, 5, 7], null);
        static SmuReply Ok(int n) => SmuReply.From(0, 6, n);
        var fail = SmuReply.From(-1, 6, 0);
        var config = new SmuConfiguration([new(7, Ok(3)), new(2, fail), new(3, Ok(0)),
            new(4, Ok(-12)), new(0, Ok(-7)), new(5, Ok(1 << 20))], Ok(90000), fail, Ok(110000), fail, Ok(5000));
        var fixture = new PlatformSnapshot(DateTimeOffset.UnixEpoch, SmuConfiguration.Firmware,
            SmuLayout.TableVersion, layout, [], [], [], "", "") { Configuration = config };
        page.PlanName.Text = "模拟数据 · 部分缺测";
        page.Populate("-12");
        page.ShowReadings(details, [], layout.SlotOrder(details, processor), fixture, "", false);
        if (!page._rows.Select(r => r.Delta.Text).SequenceEqual(["-5", "待核对", "-12", "相同", "待核对", "-15"]))
            throw new InvalidDataException("混合读回或槽位顺序错误。");
        return page;
    }

    internal async Task VerifyFilesAsync(Action<string, bool> draw)
    {
        // Always use a private scratch directory, even when --verify reuses its output directory.
        var scratch = Directory.CreateTempSubdirectory("TayaGioc-curve-");
        string original = Path.Combine(scratch.FullName, "base.co.json");
        string copy = Path.Combine(scratch.FullName, "copy.co.json");
        try
        {
            PlanName.Text = "方案 A";
            await SavePlanAsync(original, false);
            if (_session.Modified || !File.Exists(original)) throw new InvalidDataException(FileStatus.Text);
            MakeCopy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (!_session.Modified || _session.Changed != 0 || _path != null || _session.ComparedName != "方案 A")
                throw new InvalidDataException("复制丢失对照。");
            PlanName.Text = "方案 B";
            _rows[0].Input.Text = "-3";
            _rows[2].Input.Text = "";
            _rows[5].Input.Text = "0";
            _rows[3].Input.Text = "-5";
            if (_session.Changed != 4 || !_rows.Select(r => r.Delta.Text)
                .SequenceEqual(["-3", "相同", "移除", "+3", "相同", "新增"]))
                throw new InvalidDataException("分核候选差值不符。");
            await SavePlanAsync(copy, false);
            if (_session.Modified) throw new InvalidDataException(FileStatus.Text);
            NewPlan(this, new RoutedEventArgs());
            if (_draft.Edited != 0 || _session.Comparison != null) throw new InvalidDataException();
            await ReadPlanAsync(copy, false);
            await ReadPlanAsync(original, true);
            if (_session.Modified || _session.Name != "方案 B" || _session.Changed != 4)
                throw new InvalidDataException("文件重开或对照失败。");
            draw("curve-plans", false);
            draw("curve-plans-compact", true);
            _rows[1].Input.Text = "-51";
            if (SavePlan.IsEnabled || MakeCopy.IsEnabled) throw new InvalidDataException();
            await File.WriteAllTextAsync(copy, "{}");
            await ReadPlanAsync(copy, false);
            if (!_session.Modified || _rows[1].Input.Text != "-51" || _session.ComparedName != "方案 A" ||
                !FileStatus.Text.StartsWith("未载入")) throw new InvalidDataException("无效文件替换了当前方案。");
            draw("curve-rejected", true);
            StopComparison(this, new RoutedEventArgs());
            await ReadPlanAsync(original, false);
            VerifyTargets();
            if (_session.Modified || _session.Comparison != null) throw new InvalidDataException();
        }
        finally
        {
            File.Delete(original);
            File.Delete(copy);
            scratch.Delete();
        }
    }

    internal async Task VerifyCancellationAsync()
    {
        bool delivered = false;
        await RunFileAsync(false, async token =>
        {
            await Task.Yield();
            token.ThrowIfCancellationRequested();
            delivered = true;
        });
        if (delivered) throw new InvalidOperationException("切换来源后仍接收旧方案。");
    }

    internal void VerifyReadback(SmuConfiguration data, Dictionary<int, int> slots, Action<string, bool> draw)
    {
        PlanName.Text = "界面验证 · 模拟候选";
        Populate("-10");
        _rows[0].Input.Text = "0";
        _rows[2].Input.Text = "-5";
        _rows[5].Input.Text = "";
        foreach (var row in _rows)
        {
            var slot = slots[row.Target.Key.WindowsCore];
            var steps = data.Margins.Single(m => m.Slot == slot).Steps;
            int? change = row.Target.Steps - steps;
            if (row.Current != steps || row.Delta.Text != (row.Target.Steps == null ? "—" :
                change?.ToString("+0;-0;相同", CultureInfo.InvariantCulture) ?? "待核对"))
                throw new InvalidDataException("CO 读回与候选差值不符。");
        }
        draw("curve-preview", false);
        _session.New();
        SyncPlan(null);
    }
}
