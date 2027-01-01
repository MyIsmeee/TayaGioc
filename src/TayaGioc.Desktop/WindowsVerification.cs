using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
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
        await page.VerifyAsync(live, folder, (name, compact) =>
        {
            draw(name, compact);
            page.VerifyVisibleRows(name);
            if (name is "windows-fields-compare" or "windows-services-live")
            {
                PreviewAppearance("light", true, hide: true);
                string light = name == "windows-fields-compare" ? "windows-fields-light" : "windows-services-light";
                draw(light, true);
                page.VerifyVisibleRows(light);
                PreviewAppearance("dark", false);
            }
            if (name == "windows-profile-compare")
            {
                PreviewAppearance("light", true, hide: true);
                draw("windows-profile-light", true);
                page.VerifyVisibleRows("windows-profile-light");
                PreviewAppearance("dark", false);
            }
        });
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
        await VerifyFieldsAsync(live, folder, draw);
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
            if (ReviewList.Items.Count != 12) throw new InvalidDataException("未保留所有原值。");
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
            await VerifyProfilesAsync(scratch.FullName, draw);
            await VerifyReviewListsAsync(scratch.FullName, draw);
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
                    Tap(_filterButton);
                    Tap(FilterScope.Children[2]);
                    Tap(_filters[SettingFilter.Observed]);
                    int count = page.Rules.Count(r => r.Scopes.Any(s => Draft.Catalog.Get(r.Id, s).Status == RuleStatus.Matched));
                    if (_filterPage != page || Matches().Length != count)
                        throw new InvalidDataException("读数筛选不符。");
                    draw(prefix + page.Rules[0].Id + "-filtered", true);
                    Tap(Reset);
                }
            }
            Tap(_links[0].Rail);
            Tap(_links[index + 2].Compact);
            if (_page != group.Last() || _view != View.Browse || _filter != SettingFilter.All)
                throw new InvalidDataException("返回分类时未定位上次子组。");
        }
        if (!live) VerifyFilters(draw);
        VerifyServices(live, draw);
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
        Tap(ReviewRow(0).Children[0]);
        if (_expanded != "D011" || _page.Name != "托盘与通知") throw new InvalidDataException("关联项定位错误。");
        _search.Text = "B034";
        if (ReviewTitle.Text != "分类说明") throw new InvalidDataException("说明条目不应计入设置。");
        _search.Clear();
        if (_expanded != "D011" || _view != View.Browse) throw new InvalidDataException("清除查找丢失了定位。");
        _search.Text = "B002";
        Locate(Matches().Single());
        if (_selected != "INPUT-01" || _page.Editor != PreferenceGroup.Input)
            throw new InvalidDataException("未打开鼠标参数编辑器。");
        foreach (var field in MachineEvidence.Fields)
        {
            _search.Text = field.Name;
            Locate(Matches().Single());
            if (_expanded != field.Rule || (MachineLabel(field.Rule) == "离线") == live ||
                Draft.Catalog.Get(field.Rule, "Current").Status != RuleStatus.Reference)
                throw new InvalidDataException("系统证据来源或定位错误。" + field.Rule);
            if (live || field.Rule == "B162") draw(prefix + field.Rule, field.Rule != "B019");
            if (!live && field.Rule == "B162")
            {
                Button Bookmark() => Rows.Children.OfType<Border>().Select(r => r.Child).OfType<StackPanel>()
                    .Single().Children.OfType<WrapPanel>().Single().Children.OfType<Button>().Single();
                if (Bookmark().Content as string != "加入核对") throw new InvalidDataException("核对清单初始状态错误。");
                Tap(Bookmark());
                if (Bookmark().Content as string != "移除关注" || Draft.Catalog.Target(field.Rule, "Current") != "加入核对")
                    throw new InvalidDataException("关注标记未保存。");
                Tap(Bookmark());
                if (Draft.Count != 0) throw new InvalidDataException("关注标记未清除。");
            }
        }
        if (live)
        {
            LocateRule(WindowsCatalog.Rules["B135"]);
            draw("windows-live-sticky-keys", true);
            LocateRule(WindowsCatalog.Rules["B057"]);
            draw("windows-live-cli-preference", true);
            foreach (var id in new[] { "B053", "B060", "B052", "B096", "B059", "D016", "D154", "B077", "D031", "D004" })
            {
                LocateRule(WindowsCatalog.Rules[id]);
                draw("windows-live-" + id, true);
            }
            LocateRule(WindowsCatalog.Rules["D153"]);
            draw("windows-live-power-evidence", false);
            if (folder != null)
            {
                await File.WriteAllTextAsync(Path.Combine(folder, "windows-power.json"),
                    System.Text.Json.JsonSerializer.Serialize(_powerSupport));
                await File.WriteAllTextAsync(Path.Combine(folder, "windows-evidence.json"),
                    System.Text.Json.JsonSerializer.Serialize(new
                    {
                        Supplement = _supplement, Observations = _observations, Services = _services
                    }));
                await File.WriteAllTextAsync(Path.Combine(folder, "catalog.json"),
                    System.Text.Json.JsonSerializer.Serialize(Draft.Catalog.Values,
                        new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
            }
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
            var previewRow = ReviewRow(0);
            Tap(previewRow.Children[0]);
            if (_page != WindowsMenu.ForRule("D006") || _expanded != "D006" || Draft.Count != 3)
                throw new InvalidDataException("预览未返回原设置。");
            _archive = PreferenceBackup.Decode(Draft.Backup().Encode());
            SelectView(View.Restore);
            draw(prefix + "restore", true);
            Draft.Clear();
            Render();
            var pick = ReviewRow(0).Children.OfType<Button>().Single(b => b.Content as string == "选用");
            pick.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (Draft.Count != 1 || !Draft.Dirty) throw new InvalidDataException("选用应仅影响一项。");
            draw(prefix + "reuse", false);
            Draft.Clear();
            _archive = null;
        }
        SelectView(View.Browse, WindowsMenu.Pages[0]);
    }

    private void VerifyServices(bool live, Action<string, bool> draw)
    {
        static void Tap(UIElement button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var inventory = FieldInventory.Services;
        if (live ? !_services.Select(s => (s.Rule, s.Name)).SequenceEqual(inventory.Select(f => (f.Rule, f.Path)))
            : _services.Length != 0)
            throw new InvalidDataException("服务核对清单或数据源错误。");
        int targets = Draft.Count;
        SelectView(View.Browse, WindowsMenu.ForRule("B141"));
        PageScroll.UpdateLayout();
        PageScroll.ScrollToBottom();
        draw(live ? "windows-services-entry" : "windows-services-entry-offline", true);
        var shortcut = Rows.Children.OfType<Border>().Select(r => r.Child).OfType<Grid>()
            .SelectMany(g => g.Children.OfType<StackPanel>()).SelectMany(p => p.Children.OfType<Button>())
            .Single(b => b.Content as string == "服务一览");
        Tap(shortcut);
        if (_view != View.Services) throw new InvalidDataException("服务一览入口未打开清单。");
        Tap(Reset);
        _search.Text = "服务一览";
        Locate(Matches().Single());
        var buttons = Rows.Children.OfType<Border>().Select(b => b.Child).OfType<StackPanel>()
            .Single().Children.OfType<DockPanel>().Single().Children.OfType<Button>();
        Tap(buttons.Single(b => b.Content as string == "服务一览"));
        if (_view != View.Services || ReviewList.Items.Count != inventory.Count)
            throw new InvalidDataException("没有显示完整服务清单。");
        draw(live ? "windows-services-live" : "windows-services-offline", false);
        if (live)
        {
            foreach (var (kind, _, match) in ServiceFilters.Reverse())
            {
                var button = ComparisonFilters.Children.OfType<Button>().Single(b => Equals(b.Tag, kind));
                int count = _services.Count(match);
                if (button.IsEnabled != (count > 0)) throw new InvalidDataException("服务筛选可用性错误。");
                if (!button.IsEnabled) continue;
                Tap(button);
                if (ReviewList.Items.Count != count) throw new InvalidDataException("服务筛选数量错误。");
                if (kind == ServiceFilter.Running) draw("windows-services-running", true);
            }
        }
        draw(live ? "windows-services-compact" : "windows-services-offline-compact", true);
        ReviewScroll!.SetVerticalOffset(inventory.Count - 1);
        ReviewList.UpdateLayout();
        double offset = ReviewScroll.VerticalOffset;
        Tap(ReviewRow(inventory.Count - 1).Children[0]);
        if (_expanded != "B062") throw new InvalidDataException("服务清单末行定位错误。");
        draw(live ? "windows-service-diagtrack" : "windows-service-offline", true);
        Tap(BackToReview);
        ReviewList.UpdateLayout();
        if (_view != View.Services || ReviewScroll!.VerticalOffset != offset)
            throw new InvalidDataException("服务清单未恢复位置。");
        Tap(Reset);
        if (_view != View.Browse || _expanded != "B141" || Draft.Count != targets)
            throw new InvalidDataException("返回服务管理时改变了目标或导航位置。");
    }

    private void VerifyFilters(Action<string, bool> draw)
    {
        static void Tap(UIElement button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var page = WindowsMenu.ForRule("B006");
        SelectView(View.Browse, page);
        var first = (Grid)((Border)Rows.Children[0]).Child;
        var editor = (StackPanel)first.Children[first.Children.Count - 1];
        Tap(editor.Children.OfType<Button>().Single(b => b.Content as string == "开启"));
        if (Draft.Catalog.Target("B006", "Current") != "开启" || Draft.Count != 1)
            throw new InvalidDataException("行内编辑未保存候选。");
        draw("windows-inline-editor", false);
        Tap(_filterButton);
        draw("windows-filter-menu", false);
        draw("windows-filter-menu-compact", true);
        Tap(FilterScope.Children[2]);
        Tap(_filters[SettingFilter.Selected]);
        if (Matches() is not [{ Id: "B006" }] || _filterPage != page) throw new InvalidDataException("本组目标筛选失败。");
        _search.Text = "模式";
        draw("windows-filter-selected", true);
        Tap(ReviewRow(0).Children[0]);
        Tap(BackToReview);
        if (_view != View.Search || _filterPage != page || _search.Text != "模式" || Matches().Length != 1)
            throw new InvalidDataException("未恢复筛选及查找词。");
        _search.Text = "电源";
        if (ReviewList.Items.Count != 0 || Matches().Length != 0) throw new InvalidDataException("空筛选结果残留。");
        Tap(Reset);
        if (_view != View.Browse || _page != page || _filter != SettingFilter.All || Draft.Count != 1)
            throw new InvalidDataException("清除筛选改变了候选或分类。");
        Tap(_filterButton);
        Tap(_filters[SettingFilter.All]);
        draw("windows-filter-all", true);
        if (ReviewList.Items.Count != WindowsMenu.All.Count) throw new InvalidDataException("完整目录不可用。");
        VerifyListEnd();
        double offset = ReviewScroll!.VerticalOffset;
        Tap(ReviewRow(ReviewList.Items.Count - 1).Children[0]);
        Tap(BackToReview);
        ReviewList.UpdateLayout();
        if (_view != View.Search || ReviewScroll!.VerticalOffset != offset) throw new InvalidDataException("返回查找丢失列表位置。");
        Tap(Reset);
        Tap(_filterButton);
        Tap(_filters[SettingFilter.DraftOnly]);
        draw("windows-filter-drafts", true);
        if (Matches().Length != 17) throw new InvalidDataException("草案数量错误。");
        Tap(Reset);
        Draft.Clear();
        SelectView(View.Browse, WindowsMenu.ForRule("B135"));
        LocateRule(WindowsCatalog.Rules["B135"]);
        draw("windows-sticky-keys", true);
        LocateRule(WindowsCatalog.Rules["B057"]);
        draw("windows-cli-preference", true);
        _powerSupport = new(true, false, null);
        LocateRule(WindowsCatalog.Rules["D153"]);
        draw("windows-power-evidence", false);
        if (StateFor(WindowsCatalog.Rules["D153"], "System") != "离线")
            throw new InvalidDataException("能力信息不能代替配置读数。");
        _powerSupport = null;
    }

    internal void VerifyVisibleRows(string name)
    {
        if (ReviewList.Items.Count == 0) return;
        var panel = ReviewScroll;
        if (panel == null || panel.ActualHeight < 29 || ReviewList.ActualHeight < 29 ||
            ReviewList.ItemContainerGenerator.ContainerFromIndex((int)panel.VerticalOffset) is not ListBoxItem { ActualHeight: >= 29 })
            throw new InvalidDataException($"列表未显示首个可见项目。{name} · {ReviewList.Items.Count} 项 · {ReviewList.ActualHeight} / {panel?.ActualHeight} · {panel?.VerticalOffset}");
    }

    private Grid ReviewRow(int index)
    {
        ReviewList.UpdateLayout();
        static Grid? FindRow(DependencyObject parent)
        {
            if (parent is Grid { Tag: false } row) return row;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
                if (FindRow(VisualTreeHelper.GetChild(parent, i)) is { } grid) return grid;
            return null;
        }
        return ReviewList.ItemContainerGenerator.ContainerFromIndex(index) is ListBoxItem item && FindRow(item) is { } grid
            ? grid : throw new InvalidDataException($"缺少第 {index + 1} 行。");
    }

    private async Task VerifyReviewListsAsync(string folder, Action<string, bool> draw)
    {
        static void Tap(UIElement button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var path = Path.Combine(folder, "混合目标.winplan.json");
        var original = Data;
        try
        {
            _draft = new(original);
            Draft.Set("SHELL-01", new(1));
            Draft.Catalog.Select("D006", "Default", "从不合并");
            SelectView(View.Preview);
            await SaveAsync(path);
            Tap(ReviewRow(1).Children[4]);
            if (!Draft.Dirty || Message.Text.Contains("已保存") || Draft.Count != 1)
                throw new InvalidDataException("移除目标后仍标为已保存。");
            Draft.Catalog.Select("D006", "Default", "从不合并");
            if (Draft.Dirty) throw new InvalidDataException("还原已保存目标后仍标为未保存。");
            _search.Text = "D006";
            draw("windows-scope", true);
            if (!((TextBlock)ReviewRow(0).Children[3]).Text.Contains("新用户"))
                throw new InvalidDataException("查找结果丢失目标范围。");
            _search.Text = "高性能计划";
            draw("windows-plan-alias", true);
            _search.Text = "任务栏";
            draw("windows-taskbar-results", false);
            _search.Text = "0";
            draw("windows-search-many", true);
            VerifyListEnd();
            var last = Matches()[^1];
            Tap(ReviewRow(ReviewList.Items.Count - 1).Children[0]);
            if (_page != last.Page || (_expanded ?? _selected) != last.Id)
                throw new InvalidDataException("复用行未指向末项。");

            Draft.Clear();
            Draft.Catalog.Select("D153", "System", "开启");
            Draft.Catalog.Select("D154", "System", "关闭");
            SelectView(View.Preview);
            draw("windows-dependency", true);
            Tap(_filterButton);
            Tap(_filters[SettingFilter.Conflict]);
            if (Matches().Length != 2) throw new InvalidDataException("筛选未显示双方冲突。");
            draw("windows-filter-conflicts", true);
            Tap(Reset);
            if (Save.IsEnabled || PlanWarning.Visibility != Visibility.Visible)
                throw new InvalidDataException("缺少电源依赖提示。");
            Draft.Clear();
            foreach (var rule in WindowsCatalog.Rules.Values)
                foreach (var scope in rule.Scopes)
                    if (rule.Options(scope, Data.Build) is [var first, ..] &&
                        Draft.Catalog.Get(rule.Id, scope).Status != RuleStatus.Inapplicable)
                        Draft.Catalog.Select(rule.Id, scope, first);
            SelectView(View.Preview);
            draw("windows-preview-many", true);
            VerifyListEnd();
            var tail = Draft.Catalog.Items.Last();
            Tap(ReviewRow(Draft.Count - 1).Children[0]);
            if (_expanded != tail.Id) throw new InvalidDataException("调整列表末项定位错误。");
            Tap(BackToReview);
            ReviewList.UpdateLayout();
            if (_view != View.Preview || ReviewScroll!.VerticalOffset < 1)
                throw new InvalidDataException("返回列表时丢失位置。");
            _search.Text = "秒";
            ReviewList.UpdateLayout();
            _search.Clear();
            ReviewList.UpdateLayout();
            if (ReviewScroll!.VerticalOffset < 1) throw new InvalidDataException("退出查找丢失了调整列表位置。");
            _comparison = WindowsProfile.Capture("全部目标", Draft);
            SelectView(View.Preview);
            draw("windows-profile-many", true);
            VerifyListEnd();
            double lastOffset = ReviewScroll!.VerticalOffset;
            Tap(ShowAll);
            ReviewList.UpdateLayout();
            Tap(ShowAll);
            ReviewList.UpdateLayout();
            if (ReviewScroll!.VerticalOffset != lastOffset)
                throw new InvalidDataException("差异汇总返回后丢失比较位置。");
            Tap(ReviewRow(Draft.Count - 1).Children[0]);
            if (_expanded != tail.Id) throw new InvalidDataException("方案比较复用行定位错误。");
            Tap(BackToReview);
            ReviewList.UpdateLayout();
            if (_view != View.Preview || ReviewScroll!.VerticalOffset < 1)
                throw new InvalidDataException("返回方案比较丢失位置。");
            Tap(Reset);
            _archive = Draft.Backup();
            SelectView(View.Restore);
            draw("windows-restore-many", true);
            VerifyListEnd();
            var failed = _archive;
            await OpenAsync(Path.Combine(folder, "不存在.winplan.json"));
            ReviewList.UpdateLayout();
            if (_archive != failed || ReviewScroll!.VerticalOffset < 1)
                throw new InvalidDataException("错误备份改变了文件或列表位置。");
            await OpenAsync(path);
            draw("windows-restore-reopened", true);
            if (ReviewScroll!.VerticalOffset != 0 || ReviewList.Items.Count != 2)
                throw new InvalidDataException("切换备份后未回到顶部。");
            Tap(ReviewRow(1).Children[0]);
            if (_selected != "SHELL-01" || _view != View.Browse) throw new InvalidDataException("偏好定位错误。");
            draw("windows-back-to-restore", true);
            Tap(BackToReview);
            if (_view != View.Restore) throw new InvalidDataException("未返回备份核对。");

            _archiveName = null;
            var names = original.Schemes.Select(p => p with { Name = "同名电源计划测试" }).ToArray();
            _draft = new(original with { Schemes = names });
            Draft.Set("POWER-01", PreferenceValue.Power(names[1].Id));
            _archive = Draft.Backup();
            SelectView(View.Restore);
            draw("windows-plans-distinct", true);
            var cells = ReviewRow(0).Children;
            if (((TextBlock)cells[1]).Text.Split('\n')[0] == ((TextBlock)cells[2]).Text.Split('\n')[0])
                throw new InvalidDataException("同名电源计划未区分。");
            _archive = null;
            var ids = names.Select((plan, i) => plan with { Id = new Guid($"12345678-0000-000{i}-0000-000000000001") }).ToArray();
            var collision = original with { Schemes = ids };
            var labels = ids.Select(p => DisplayValue(collision, WindowsPreferences.Rule("POWER-01"), PreferenceValue.Power(p.Id)).Text).ToArray();
            if (labels[0] == labels[1]) throw new InvalidDataException("计划 GUID 前缀相同时未区分。");
            _draft = new(original);
            var mixed = WindowsCatalog.Evaluate(null, build: Data.Build);
            mixed["D046/System"] = new(RuleStatus.Mixed);
            Draft.Catalog.Refresh(mixed);
            LocateRule(WindowsCatalog.Rules["D046"]);
            draw("windows-mixed", true);
            LocateRule(WindowsCatalog.Rules["D003"]);
            draw("windows-inapplicable", true);
            if (Rows.Children.OfType<Border>().Select(b => b.Child).OfType<StackPanel>()
                .SelectMany(panel => panel.Children.OfType<WrapPanel>()).Any())
                throw new InvalidDataException("不适用的模板仍可编辑。");
        }
        finally
        {
            _draft = new(original);
            _archive = null;
            _archiveName = null;
            File.Delete(path);
        }
    }

    private void VerifyListEnd()
    {
        ReviewList.UpdateLayout();
        var scroll = ReviewScroll ?? throw new InvalidDataException("缺少列表视口。");
        var rows = ReviewList.ItemContainerGenerator;
        int count = ReviewList.Items.Count;
        if (count < 100 || scroll.VerticalOffset != 0 || rows.ContainerFromIndex(0) == null ||
            Enumerable.Range(0, count).Count(i => rows.ContainerFromIndex(i) != null) > 45)
            throw new InvalidDataException($"长列表未按视口生成。{_view} / {count} / {scroll.VerticalOffset}");
        scroll.SetVerticalOffset(count - 1);
        ReviewList.UpdateLayout();
        if (scroll.VerticalOffset < 1 || rows.ContainerFromIndex(count - 1) == null ||
            !ReviewHeader.IsEnabled || FixedHeader.Children.Count != 1)
            throw new InvalidDataException("无法到达长列表末行。");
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
