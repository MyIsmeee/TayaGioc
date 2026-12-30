using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using TayaGioc.Core;

namespace TayaGioc.Desktop;

public partial class MainWindow
{
    internal async Task VerifyCoreAsync(string? path, string folder, Action<string, bool> render)
    {
        if (!_verifying) throw new InvalidOperationException();
        static void Require(bool ok, string message)
        {
            if (!ok) throw new InvalidDataException("单核实验验收失败 · " + message);
        }

        static IEnumerable<FrameworkElement> Children(DependencyObject root)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is FrameworkElement element) yield return element;
                foreach (var sub in Children(child)) yield return sub;
            }
        }
        FrameworkElement Element(string id) => Children(Body).Single(e => AutomationProperties.GetAutomationId(e) == id);
        void Click(string id) => ((Button)Element(id)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        void Screenshot(string name, bool compact = false, bool bottom = false)
        {
            FrameRoot.UpdateLayout();
            if (bottom) Scroll.ScrollToBottom();
            render(name, compact);
            Require(NoLiveData && Current == null && _experiment == null && _replay == null &&
                CoreTabs.Visibility == Visibility.Visible && Navigation.Visibility == Visibility.Collapsed,
                "数据源未隔离");
        }

        void Inspect(string id, string name, bool compact = false)
        {
            FrameRoot.UpdateLayout();
            var target = Element(id);
            Scroll.ScrollToVerticalOffset(Math.Max(0, target.TranslatePoint(new Point(), Body).Y - 16));
            Screenshot(name, compact);
            double top = target.TranslatePoint(new Point(), Scroll).Y;
            Require(top >= 0 && top < Scroll.ActualHeight, $"{id} 未定位在可见区域");
        }

        await LoadCoreAsync(path);
        var data = _coreData ?? throw new InvalidDataException(NoticeText.Text);
        Require(ExportCore.IsEnabled == (path != null), "导出状态");
        if (data.Trial.SchemaVersion >= 4)
        {
            Require(_coreView == 4, "自适应记录先显示基线检查");
            SelectCorePulse(0, 0);
        }
        Screenshot("matrix");
        SelectCorePulse(0, 4);
        Screenshot("readiness");
        Inspect("CoreIssues", "interference");
        if (CoreInterference.Leaders(data.Trial, data.Baseline).FirstOrDefault() is { } leader)
        {
            Inspect("CoreLeaders", "sources");
            Click("ProcessExample0");
            Require(_corePulseIndex == leader.Example && _coreView == 1, "后台进程示例定位");
            Screenshot("process");
            SelectCorePulse(0, 4);
            FrameRoot.UpdateLayout();
        }
        if (data.Quality.Interference.WorstTail is int tail)
        {
            Click("InspectTail");
            Require(_corePulseIndex == tail && _coreView == 1, "尾延迟定位");
            Screenshot("tail");
            Inspect("WorkDiagnostics", "background");
        }
        SelectCorePulse(0, 0);
        FrameRoot.UpdateLayout();
        Require(Element("CoreRepeatCount") != null &&
            data.Quality.Processors.Sum(p => p.Synchronized) == data.Quality.Synchronized, "同步覆盖");
        Require(Children(Body).Count(e => AutomationProperties.GetAutomationId(e)
            .StartsWith("CorePulse", StringComparison.Ordinal)) == data.Trial.Pulses.Length, "矩阵数量");
        int last = data.Trial.Pulses.Length - 1;
        Click($"CorePulse{last}");
        Require(_corePulseIndex == last && ((TextBlock)Element("CoreSelection")).Text.Contains($"#{last}"), "联动选择");
        if (data.Baseline.Pulses.Any(CoreConflict))
        {
            Click("CoreNextConflict");
            Require(_corePulseIndex == Array.FindIndex(data.Baseline.Pulses, CoreConflict), "反例循环");
        }
        int cursor = _corePulseIndex;
        Screenshot("topology", bottom: true);
        if (data.Quality.Comparable != 0)
        {
            Click("CoreNextUsable");
            Require(data.Quality.Pulses[_corePulseIndex].Comparable, "双窗合格定位");
            Click("CoreOpenRepeat");
            Screenshot("quiet");
            SelectCorePulse(cursor, 0);
            FrameRoot.UpdateLayout();
        }
        Click("CoreOpenRepeat");
        Screenshot("repeat");
        Inspect("CoreRepeatErrors", "errors");
        Inspect("CoreCoverage", "coverage");
        Require(_coreView == 1 && _corePulseIndex == cursor, "重复统计切换");
        if (data.Quality.Processors.FirstOrDefault(x => x.Synchronized >= 2) is { } repeated)
        {
            Click($"CoreProcessor{repeated.Logical}");
            var match = data.Quality.Pulses.First(x => x.Logical == repeated.Logical && x.Synchronized);
            Click($"CoreRound{match.Round}");
            Require(_corePulseIndex == match.Index && repeated.RepeatError.EffectiveMHz.HasValue, "同步复现定位");
            Screenshot("synchronized");
            Click("CoreOpenRaw");
            Inspect("CoreTiming", "aligned");
            SelectCorePulse(cursor, 1);
            FrameRoot.UpdateLayout();
        }
        int lp = data.Baseline.Pulses[cursor].Logical;
        Click("CoreRound1");
        Require(data.Trial.Pulses[_corePulseIndex] is { Round: 1 } p && p.Logical == lp, "轮次定位");
        Click("CoreProcessor4");
        Require(data.Trial.Pulses[_corePulseIndex].Logical == 4, "覆盖表跳转");
        Click("CoreOpenRaw");
        Screenshot("evidence");
        Inspect("CoreTiming", "timing");
        Require(_coreView == 2 && Element("CoreEmiRaw") != null, "原码追踪");
        Screenshot("counters", bottom: true);
        SelectCorePulse(cursor, 3);
        Screenshot("slots");
        if (data.Slots != null)
        {
            Click("CoreSet2");
            Click("CoreScale");
            Require(_slotPartition == 2 && _slotScaled && _corePulseIndex == cursor, "分区或尺度");
        }
        PreviewAppearance("light", true);
        AppearanceBar.Visibility = Visibility.Collapsed;
        Screenshot("slots-compact", true);
        if (data.Slots?.Check.WorstRegression is { } worst)
        {
            Click("CoreWorst");
            Require(_coreView == 2 && _corePulseIndex == worst.Window / 2, "反例到原码");
            Screenshot("slot-exception", true);
            var cell = Element("CoreFocusedSlot");
            double top = cell.TranslatePoint(new Point(), Scroll).Y;
            Require(_slotFocus == (worst.Window, worst.Core) && top >= 0 && top + cell.ActualHeight <= Scroll.ActualHeight,
                "反例行未定位在可见区域");
        }
        SelectCorePulse(cursor, 0);
        Screenshot("matrix-compact", true);
        SelectCorePulse(cursor, 4);
        Screenshot("readiness-compact", true);
        Click("InspectCore0");
        Require(_coreView == 1, "分核定位");
        SelectCorePulse(cursor, 0);
        FrameRoot.UpdateLayout();
        Click("CoreOpenRepeat");
        Screenshot("repeat-compact", true);
        Inspect("WorkDiagnostics", "background-compact", true);
        Inspect("CoreRepeatErrors", "errors-compact", true);
        Inspect("CoreCoverage", "coverage-compact", true);
        Click("CoreOpenRaw");
        Screenshot("evidence-compact", true);
        Inspect("CoreTiming", "timing-compact", true);
        if (path != null)
        {
            string result = Path.Combine(folder, "review.json");
            await MetricLog.ExportTextAsync(result, () => PowerCommands.CoreJson(data));
            await LoadCoreAsync(result);
            Require(ReferenceEquals(data, _coreData) && Notice.Visibility == Visibility.Visible, "错误文件覆盖会话");
        }
        else
        {
            Require(data.Quality.IdleKnown == data.Trial.Pulses.Length && data.Quality.Comparable is > 0 and <= 24 &&
                data.Baseline.Pulses.Any(CoreConflict), "模拟数据异常");
        }
        var pending = LoadCoreAsync(path);
        LoadSample();
        await pending;
        Require(_coreData == null && Current != null && CoreActions.Visibility == Visibility.Collapsed &&
            Navigation.Visibility == Visibility.Visible && NoLiveData, "迟到结果");
        await LoadCoreAsync(null);
        await LoadExperimentAsync(null);
        Require(_coreData == null && _experiment != null && NoLiveData, "切换供电实验");
    }
}
