using System.IO;
using System.Windows;
using System.Windows.Controls;
using TayaGioc.Core;

namespace TayaGioc.Desktop;

public partial class WindowsPage
{
    private static FieldSnapshot ExampleFields(bool changed, int version = 1)
    {
        FieldReading Read(FieldLocator field)
        {
            string key = field.Id;
            if (field.Source == FieldSource.ActiveScheme)
                return new(key, FieldKind.Scheme, changed ? "20000000-0000-0000-0000-000000000002" :
                    "10000000-0000-0000-0000-000000000001");
            if (field.Source is FieldSource.TaskEnabled or FieldSource.SessionFlag)
                return new(key, FieldKind.Flag, changed && field.Rule == "B135" ? "1" : "0");
            if (field.Rule == "B060" && field.Scope == "System") return new(key, FieldKind.String, changed ? "error" : "off");
            if (field.Rule == "D031" && field.Name == "AppCaptureEnabled") return new(key, FieldKind.MissingValue);
            if (field.Rule == "D031" || field.Rule == "D012" && field.Path.EndsWith("DWM"))
                return new(key, FieldKind.Dword, changed ? "1" : "0");
            if (field.Rule == "D035" && field.Policy) return new(key, FieldKind.Unavailable, Issue: FieldIssue.AccessDenied);
            if (field.Rule == "B162") return new(key, FieldKind.Dword, "20");
            if (field.Rule == "B019") return new(key, FieldKind.Dword, "0");
            return new(key, FieldKind.MissingKey);
        }
        return new(FieldSnapshot.Format, version, DateTimeOffset.UnixEpoch.AddHours(changed ? 1 : 0),
            26100, 1, FieldInventory.ForVersion(version).Select(Read).ToArray());
    }

    private void CheckFieldSources(FieldSnapshot snapshot)
    {
        if (snapshot.Build != Data.Build || snapshot.Session != Data.Session || snapshot.Captured != Data.Captured)
            throw new InvalidDataException("逐字段记录和偏好不在同一批次。");
        var map = snapshot.Fields.ToDictionary(r => r.Id);
        if (snapshot.Version != FieldInventory.LatestVersion || _supplement == null)
            throw new InvalidDataException("本次记录缺少系统配置。");
        foreach (var field in FieldInventory.Latest)
        {
            var reading = map[field.Id];
            var service = _services.FirstOrDefault(s => s.Rule == field.Rule);
            var evidence = (field.Rule, field.Scope) switch
            {
                ("B064", "Current") => _supplement.DiagnosticUser,
                ("D004", "System") => _supplement.NotificationSystem,
                _ when service != null => field.Source == FieldSource.ServiceStart ? service.Start : service.Delayed,
                _ => _supplement.Machine.GetValueOrDefault(field.Rule)
            };
            if (evidence != null)
            {
                if (evidence.Value?.ToString(System.Globalization.CultureInfo.InvariantCulture) !=
                    (reading.Kind == FieldKind.Dword ? reading.Data : null) ||
                    reading.Kind == FieldKind.MissingKey && evidence.Reason != "键不存在" ||
                    reading.Kind == FieldKind.MissingValue && evidence.Reason != "值不存在")
                    throw new InvalidDataException($"{field.Rule} 的配置与字段记录不一致。");
            }
            if (field.Source == FieldSource.ActiveScheme && reading.Data != Data.Get(field.Rule).Current?.Scheme?.ToString("D"))
                throw new InvalidDataException("活动计划证据不一致。");
            if (field.Source == FieldSource.SessionFlag &&
                Draft.Catalog.Get(field.Rule, field.Scope).Value != (reading.Data switch { "1" => "开启", "0" => "关闭", _ => null }))
                throw new InvalidDataException("粘滞键会话证据不一致。");
            if (field.Source == FieldSource.TaskEnabled)
            {
                string? label = _observations!.Tasks.GetValueOrDefault(field.Path);
                string? expected = label switch { "已启用" => "1", "已停用" => "0", _ => null };
                if (reading.Data != expected) throw new InvalidDataException("计划任务成员证据不一致。");
            }
            if (Data.Readings.FirstOrDefault(r => r.Id == field.Rule)?.Stored
                .FirstOrDefault(s => s.Name == field.Name) is { State: not StoredState.Unavailable } stored &&
                (stored.Data != reading.Data || stored.State == StoredState.Absent && reading.Kind != FieldKind.MissingValue))
                throw new InvalidDataException("用户配置字段与本次偏好不一致。");
        }
    }

    private async Task VerifyFieldsAsync(bool live, string? folder, Action<string, bool> draw)
    {
        static void Tap(UIElement button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        void Filter(FieldFilter mode)
        {
            var button = ComparisonFilters.Children.OfType<Button>().Single(b => Equals(b.Tag, mode));
            if (!button.IsEnabled) throw new InvalidDataException("核对筛选不可用。" + mode);
            Tap(button);
        }
        var scratch = Directory.CreateTempSubdirectory("TayaGioc-Fields-");
        string a = Path.Combine(scratch.FullName, "原值.winfields.json");
        string b = Path.Combine(scratch.FullName, "对照.winfields.json");
        string result = Path.Combine(scratch.FullName, "对比.windiff.json");
        var previous = _fields;
        var backup = _archive;
        var draft = Draft;
        PreferenceBackup? saved = null;
        try
        {
            if (!live)
            {
                _draft = new(Data);
                Draft.Set("INPUT-02", new(12));
                _archive = Draft.Backup();
                saved = _archive;
            }
            SelectView(View.Restore);
            Tap(FieldsTab);
            if (live)
            {
                var read = _fields.Live ?? throw new InvalidDataException("未采集字段。");
                CheckFieldSources(read);
                draw("windows-fields-live", false);
                VerifyListEnd();
                await SaveFieldAsync(a, false);
                if (!File.ReadAllBytes(a).SequenceEqual(read.Encode())) throw new InvalidDataException("字段原值导出不一致。");
                if (folder != null)
                {
                    string evidence = Path.Combine(folder, "windows.winfields.json");
                    if (!File.Exists(evidence)) File.Copy(a, evidence);
                }
                await OpenFieldAsync(a, false);
                if (_fields.Comparison == null || _fields.Rows.Any(row => row.Difference == FieldDifference.Changed))
                    throw new InvalidDataException("字段原值往返失败。");
                Filter(FieldFilter.Review);
                draw("windows-fields-live-review", true);
                Tap(Reset);
                LocateRule(WindowsCatalog.Rules["D031"]);
                var header = Rows.Children.OfType<Border>().Select(r => r.Child).OfType<StackPanel>().Single();
                Tap(header.Children.OfType<DockPanel>().Single().Children.OfType<Button>().Single());
                draw("windows-fields-live-group", true);
                if (_fieldRule != "D031" || ReviewList.Items.Count != 2) throw new InvalidDataException("规则成员定位错误。");
                LocateRule(WindowsCatalog.Rules["D153"]);
                InspectRule("D153");
                draw("windows-fields-startup", true);
                if (ReviewList.Items.Count != 2 || _fields.Rows.Count(r => r.Id == "D153" && r.Policy) != 1)
                    throw new InvalidDataException("快速启动偏好与策略未分列。");
                foreach (string id in new[] { "B062", "D004", "B064" })
                {
                    LocateRule(WindowsCatalog.Rules[id]);
                    InspectRule(id);
                    if (_fieldRule != id || ReviewList.Items.Count != 2)
                        throw new InvalidDataException($"{id} 字段未完整列出。");
                    draw("windows-fields-" + id, true);
                }
                return;
            }
            if (SaveFields.Visibility != Visibility.Collapsed || CompareFields.IsEnabled || _fields.Live != null)
                throw new InvalidDataException("离线核对启用了本机读取。");
            draw("windows-fields-empty", true);
            await File.WriteAllBytesAsync(a, ExampleFields(false).Encode());
            await File.WriteAllBytesAsync(b, ExampleFields(true).Encode());
            await OpenFieldAsync(a, false);
            draw("windows-fields-original", true);
            if (!CompareFields.IsEnabled || _fields.Comparison != null) throw new InvalidDataException("单份记录错误。");
            await OpenFieldAsync(b, true);
            draw("windows-fields-compare", false);
            VerifyListEnd();
            var last = _fields.Rows[^1];
            var offset = ReviewScroll!.VerticalOffset;
            Tap(ReviewRow(_fields.Rows.Length - 1).Children[0]);
            if ((_expanded ?? _selected) != last.Id) throw new InvalidDataException("字段末行回收定位错误。");
            Tap(BackToReview);
            ReviewList.UpdateLayout();
            if (_view != View.Fields || ReviewScroll!.VerticalOffset != offset)
                throw new InvalidDataException("未恢复字段列表位置。");
            Filter(FieldFilter.Changed);
            draw("windows-fields-changed", true);
            if (ReviewList.Items.Count != 5 || ReviewScroll.VerticalOffset != 0)
                throw new InvalidDataException("字段变化筛选错误。");
            await SaveFieldAsync(result, true);
            var bytes = File.ReadAllBytes(result);
            if (!bytes.SequenceEqual(ExampleFields(false).DifferenceReport(ExampleFields(true))))
                throw new InvalidDataException("筛选影响了完整导出。");
            await SaveFieldAsync(result, true);
            if (!Message.Text.Contains("未完成") || !bytes.SequenceEqual(File.ReadAllBytes(result)))
                throw new InvalidDataException("错误覆盖了差异报告。");
            var comparison = _fields;
            await OpenFieldAsync(result, true);
            if (_fields != comparison || !Message.Text.Contains("未完成") || ReviewList.Items.Count != 5)
                throw new InvalidDataException("无效字段文件破坏了正在核对的结果。");
            draw("windows-fields-rejected", true);
            Filter(FieldFilter.Unavailable);
            if (ReviewList.Items.Count != 1) throw new InvalidDataException("不可读字段分类错误。");
            Filter(FieldFilter.Policy);
            Tap(BackupTab);
            Tap(FieldsTab);
            if (_fieldFilter != FieldFilter.Policy || _fields != comparison || _archive != saved ||
                Draft.Count != 1 || Draft.Target("INPUT-02")?.Number != 12)
                throw new InvalidDataException("核对切换丢失状态。");
            Tap(CloseReference);
            if (_fields.Reference != null || _fields.Original == null || ExportFieldDiff.Visibility == Visibility.Visible)
                throw new InvalidDataException("关闭对照没有恢复单份记录。");
            var latest = ExampleFields(true, FieldInventory.LatestVersion);
            await File.WriteAllBytesAsync(b, latest.Encode());
            await OpenFieldAsync(b, true);
            Filter(FieldFilter.NotCollected);
            draw("windows-fields-versions", true);
            if (ReviewList.Items.Count != latest.Fields.Length - FieldInventory.All.Count ||
                _fields.Rows.Any(r => r.NotCollected && r.Difference != FieldDifference.Unknown) ||
                _fields.Rows.Count(r => r.Difference == FieldDifference.Changed) != 5)
                throw new InvalidDataException("跨版本核对误判缺测或变化。");
            LocateRule(WindowsCatalog.Rules["B162"]);
            InspectRule("B162");
            draw("windows-fields-topic", false);
            if (_fieldRule != "B162" || ReviewList.Items.Count != 1 || _fields.Live != null)
                throw new InvalidDataException("离线对照无法定位机器配置。");
            Tap(Reset);
            if (_fields.Rows.Length != 0) throw new InvalidDataException("关闭原值没有清空记录。");
            var values = WindowsCatalog.Evaluate(null, build: Data.Build);
            values["D031/Current"] = new(RuleStatus.Unknown);
            Draft.Catalog.Refresh(values, ExampleFields(false));
            Draft.Catalog.Select("D031", "Current", "关闭");
            var changed = ExampleFields(true);
            Draft.Catalog.Refresh(values, changed);
            _fields = previous.WithLive(changed);
            LocateRule(WindowsCatalog.Rules["D031"]);
            if (Save.IsEnabled || !Draft.HasConflict || Draft.Count != 2)
                throw new InvalidDataException("成员变化没有阻止冲突方案保存。");
            draw("windows-fields-drift", true);
        }
        finally
        {
            _fields = previous;
            _archive = backup;
            _draft = draft;
            ResetFieldView();
            SelectView(View.Restore);
            SelectView(View.Browse, WindowsMenu.Pages[0]);
            File.Delete(a);
            File.Delete(b);
            File.Delete(result);
            scratch.Delete();
        }
    }
}
