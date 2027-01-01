using System.IO;
using System.Windows;
using System.Windows.Controls;
using TayaGioc.Core;

namespace TayaGioc.Desktop;

public partial class MainWindow
{
    internal async Task VerifyWindowsAsync(bool live, string? folder, Action<string, bool> draw)
    {
        if (!_verifying || IsLive != live) throw new InvalidOperationException();
        Navigate(7);
        var page = _windows ?? throw new InvalidOperationException("未进入 Windows 工作区。");
        await page.Ready;
        await page.VerifyAsync(live, folder, draw);
        PreviewAppearance("light", false);
        draw(live ? "windows-light" : "windows-sample-light", false);
        PreviewAppearance("light", true, hide: true);
        draw(live ? "windows-collapsed" : "windows-sample-collapsed", true);
        page.VerifyCompactMenu();
        draw(live ? "windows-menu" : "windows-sample-menu", true);
        page.VerifyCompactChoice();
        PreviewAppearance("dark", false);
        if (!live)
        {
            var stale = page.VerifyCancellationAsync();
            LoadSample();
            await stale;
            if (page == _windows || !NoLiveData) throw new InvalidOperationException("切换来源后复用了设置。");
        }
    }
}

public partial class WindowsPage
{
    internal async Task VerifyAsync(bool live, string? folder, Action<string, bool> draw)
    {
        if (_draft == null || live == (Data.Context == PreferenceContext.Sample) || Data.Readings.Length != 12)
            throw new InvalidDataException("设置来源或采集失败。" + Message.Text);
        var report = Draft.Backup();
        report.Validate();
        await VerifyCatalogAsync(live, folder, draw);
        _search.Text = "Input-";
        if (_view != View.Search || Matches().Length != 4) throw new InvalidDataException("规则编号查找失败。");
        if (live) draw("windows-search", false);
        _search.Text = "HideFileExt";
        Locate(Matches().Single());
        if (_page.Editor != PreferenceGroup.Explorer || _selected != "SHELL-01" || _search.Text.Length != 0)
            throw new InvalidDataException("按字段定位失败。");
        if (live && folder != null)
        {
            string output = Path.Combine(folder, "windows.json");
            await File.WriteAllBytesAsync(output, report.Encode());
            var saved = PreferenceBackup.Open(output, CancellationToken.None);
            if (saved.Targets.Length != 0 || !saved.Original.Readings.All(r => r.SameAs(Data.Get(r.Id))))
                throw new InvalidDataException("实机备份往返不一致。");
        }
        string prefix = live ? "windows-" : "windows-sample-";
        void ShowEditor(PreferenceGroup editor) =>
            SelectView(View.Browse, WindowsMenu.Pages.Single(p => p.Editor == editor));
        for (int i = 0; i < 4; i++)
        {
            ShowEditor((PreferenceGroup)i);
            if (_page.Editor != (PreferenceGroup)i || _titles.Count != WindowsPreferences.Rules.Count(r => (int)r.Group == i))
                throw new InvalidDataException("Windows 设置分组错误。");
            draw(prefix + i, false);
            draw(prefix + i + "-compact", true);
        }
        ShowEditor(PreferenceGroup.Explorer);
        if (live) { SelectView(View.Browse, WindowsMenu.Pages[0]); return; }
        var scratch = Directory.CreateTempSubdirectory("TayaGioc-Windows-");
        var path = Path.Combine(scratch.FullName, "模拟方案.winplan.json");
        try
        {
            Grid GridAt(int row) => (Grid)((Border)Rows.Children[row]).Child;
            StackPanel EditAt(int row) => (StackPanel)GridAt(row).Children[3];
            static void Click(UIElement element) => element.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Click(EditAt(1).Children[1]);
            ShowEditor(PreferenceGroup.Input);
            var mouse = EditAt(1).Children.OfType<TextBox>().ToArray();
            mouse[0].Text = "3";
            if (!_invalid || Save.IsEnabled || Groups.IsEnabled) throw new InvalidDataException("无效加速级别未阻止导出。");
            foreach (var field in mouse) field.Text = "0";
            ((Slider)EditAt(2).Children[1]).Value = 12;
            ShowEditor(PreferenceGroup.Visual);
            Click(EditAt(2).Children[2]);
            ShowEditor(PreferenceGroup.Power);
            Click(GridAt(2).Children[3]);
            if (Draft.Count != 5 || Draft.Target("INPUT-01") != new PreferenceValue(0, 0, 0) ||
                Draft.Target("INPUT-02")?.Number != 12 || Data.Get("INPUT-02").Current?.Number != 10 ||
                Draft.Target("POWER-01")?.Scheme != Data.Schemes[1].Id)
                throw new InvalidDataException("编辑控件与目标不符。");
            SelectView(View.Preview);
            draw("windows-preview", false);
            draw("windows-preview-compact", true);
            _search.Text = "键盘";
            Reset.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (_view != View.Preview || Draft.Count != 5) throw new InvalidDataException("退出查找改变了目标。");
            await SaveAsync(path);
            if (Draft.Dirty || !File.Exists(path)) throw new InvalidDataException(Message.Text);
            await OpenAsync(path);
            if (_view != View.Restore || _archive?.Targets.Length != 5 || Draft.Count != 5)
                throw new InvalidDataException("备份往返失败。" + Message.Text);
            draw("windows-restore", false);
            draw("windows-restore-compact", true);
            Click(ShowAll);
            if (_titles.Count != 12) throw new InvalidDataException("未保留所有原值。");
            Click(ShowAll);
            var first = Data;
            var changed = first with
            {
                Schemes = [first.Schemes[0]],
                Readings = first.Readings.Select(r => r.Id switch
                {
                    "SHELL-01" => r with { Current = new(1), Stored = [new("HideFileExt", StoredState.Dword, "0")] },
                    "INPUT-02" => r with { Current = new(8) },
                    "UI-02" => r with { Current = null, Reason = "模拟读取失败" },
                    _ => r
                }).ToArray()
            };
            Draft.Refresh(changed);
            Render();
            if (Save.IsEnabled || !Draft.HasConflict) throw new InvalidDataException("原值变化未阻止保存。");
            draw("windows-conflicts", false);
            Draft.Refresh(first);
            Render();
            var original = _archive;
            await SaveAsync(path);
            if (Message.Text.Contains("已保存")) throw new InvalidDataException("覆盖已有备份。");
            await File.WriteAllTextAsync(path, "{}");
            await OpenAsync(path);
            if (_archive != original || Draft.Count != 5 || !Message.Text.Contains("未完成"))
                throw new InvalidDataException("错误文件破坏了当前状态。");
            draw("windows-rejected", true);
            SelectView(View.Preview);
            Reset.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (Draft.Count != 0) throw new InvalidDataException("目标清除失败。");
            ShowEditor(PreferenceGroup.Input);
            Notice("");
        }
        finally { File.Delete(path); scratch.Delete(); }
    }

    private async Task VerifyCatalogAsync(bool live, string? folder, Action<string, bool> draw)
    {
        var prefix = live ? "catalog-" : "catalog-demo-";
        static void Tap(UIElement button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        foreach (var (index, group) in WindowsMenu.Pages.GroupBy(p => p.Area).Index())
        {
            Tap(_links[index + 2].Rail);
            if (_page != group.First() || _tabs.Count(t => t.Value.Visibility == Visibility.Visible) != group.Count())
                throw new InvalidDataException("一级分类与二级分组不符。");
            foreach (var page in group)
            {
                Tap(_tabs[page]);
                if (_view != View.Browse || _page != page || SectionName.Text != page.Path)
                    throw new InvalidDataException("分类定位错误。" + page.Path);
                if (page.Editor != null) continue;
                if (Rows.Children.Count != page.Count || FixedHeader.Children.Count != 1)
                    throw new InvalidDataException("分类项目数量不符。" + page.Path);
                if (page.Name is "任务栏" or "导航窗格" or "文件操作" or "系统更新" or "计划任务" or "个人资料")
                    draw(prefix + page.Rules[0].Id, false);
                if (live && page.Name is "任务栏" or "计划任务")
                {
                    var header = (Grid)((Border)FixedHeader.Children[0]).Child;
                    Tap(((DockPanel)header.Children[0]).Children.OfType<Button>().Single());
                    int count = page.Rules.Count(HasValue);
                    if (!_onlyValues || Rows.Children.Count != Math.Max(1, count))
                        throw new InvalidDataException("读数筛选不符。");
                    draw(prefix + page.Rules[0].Id + "-filtered", true);
                }
            }
            Tap(_links[0].Rail);
            Tap(_links[index + 2].Compact);
            if (_page != group.Last() || _view != View.Browse || _onlyValues)
                throw new InvalidDataException("返回分类时未定位上次子组。");
        }
        LocateRule(WindowsCatalog.Rules["D006"]);
        draw(prefix + "choices", true);
        LocateRule(WindowsCatalog.Rules["D001"]);
        draw(prefix + "search-style", false);
        LocateRule(WindowsCatalog.Rules["D036"]);
        draw(prefix + "explorer", true);
        LocateRule(WindowsCatalog.Rules["B006"]);
        draw(prefix + "game", false);
        _search.Text = "秒";
        if (Matches().Count(r => r.Id == "D011") != 1 || Matches().Any(r => r.Id == "B106"))
            throw new InvalidDataException("时钟的关联入口应合为一项。");
        draw(prefix + "search", true);
        _search.Text = "B106";
        Tap(((Grid)((Border)Rows.Children[1]).Child).Children[0]);
        if (_expanded != "D011" || _page.Name != "托盘与通知") throw new InvalidDataException("关联项定位错误。");
        _search.Text = "B034";
        if (ReviewTitle.Text != "分类说明") throw new InvalidDataException("说明条目不应计入设置。");
        _search.Clear();
        if (_expanded != "D011" || _view != View.Browse) throw new InvalidDataException("清除查找丢失了定位。");
        _search.Text = "B002";
        Locate(Matches().Single());
        if (_selected != "INPUT-01" || _page.Editor != PreferenceGroup.Input)
            throw new InvalidDataException("未打开鼠标参数编辑器。");
        if (live)
        {
            if (folder != null)
                await File.WriteAllTextAsync(Path.Combine(folder, "catalog.json"),
                    System.Text.Json.JsonSerializer.Serialize(Draft.Catalog.Values,
                        new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        }
        else
        {
            LocateRule(WindowsCatalog.Rules["D006"]);
            var detail = Rows.Children.OfType<Border>().Single(b => b.Child is StackPanel);
            var choices = ((StackPanel)detail.Child).Children.OfType<WrapPanel>().First();
            choices.Children.OfType<Button>().Last().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Draft.Catalog.Select("B006", "Current", "开启");
            Draft.Catalog.Select("B147", "Current", "加入核对");
            if (Draft.Count != 3 || Draft.Catalog.Target("D006", "Current") != "从不合并") throw new InvalidDataException();
            SelectView(View.Preview);
            draw(prefix + "preview", false);
            var previewRow = (Grid)((Border)Rows.Children[1]).Child;
            Tap(previewRow.Children[0]);
            if (_page != WindowsMenu.ForRule("D006") || _expanded != "D006" || Draft.Count != 3)
                throw new InvalidDataException("预览未返回原设置。");
            _archive = PreferenceBackup.Decode(Draft.Backup().Encode());
            SelectView(View.Restore);
            draw(prefix + "restore", true);
            Draft.Clear();
            Render();
            var pick = Rows.Children.OfType<Border>().Select(b => b.Child).OfType<Grid>()
                .SelectMany(g => g.Children.OfType<Button>()).First(b => b.Content as string == "选用");
            pick.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (Draft.Count != 1 || !Draft.Dirty) throw new InvalidDataException("选用应仅影响一项。");
            draw(prefix + "reuse", false);
            Draft.Clear();
            _archive = null;
        }
        SelectView(View.Browse, WindowsMenu.Pages[0]);
    }

    internal void VerifyCompactMenu()
    {
        ((Button)CompactNav.Children[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (CompactNav.Visibility != Visibility.Visible || AreaPicker.Visibility != Visibility.Visible ||
            AreaPicker.Children.Count != WindowsMenu.Pages.Select(p => p.Area).Distinct().Count())
            throw new InvalidDataException("收起侧栏后分类菜单不可用。");
    }

    internal void VerifyCompactChoice()
    {
        ((Button)AreaPicker.Children[1]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (_page.Area != "资源管理器" || AreaPicker.Visibility != Visibility.Collapsed)
            throw new InvalidDataException("收起侧栏后分类定位错误。");
    }

    internal async Task VerifyCancellationAsync()
    {
        bool delivered = false;
        await RunAsync("取消检查", async token =>
        {
            await Task.Yield();
            token.ThrowIfCancellationRequested();
            delivered = true;
        });
        if (delivered || !_ended) throw new InvalidOperationException("旧会话收到迟到结果。");
    }
}
