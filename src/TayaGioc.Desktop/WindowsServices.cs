using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using TayaGioc.Core;

namespace TayaGioc.Desktop;

public partial class WindowsPage
{
    private ServiceEvidence[] _services = [];
    private enum ServiceFilter { All, Running, Stopped, Triggered, Pending }
    private ServiceFilter _serviceFilter;
    private static readonly (ServiceFilter Kind, string Title, Func<ServiceEvidence, bool> Match)[] ServiceFilters =
    [
        (ServiceFilter.All, "全部", _ => true),
        (ServiceFilter.Running, "运行中", s => s.State.Value == 4),
        (ServiceFilter.Stopped, "已停止", s => s.State.Value == 1),
        (ServiceFilter.Triggered, "有触发器", s => s.Triggers.Value > 0),
        (ServiceFilter.Pending, "待核对", s => s.Pending)
    ];

    private static bool IsServiceTopic(string id) => id is "B062" or "B141";

    private string ServiceTopicLabel(string id)
    {
        if (id == "B141") return $"收录 {FieldInventory.Services.Count} 项";
        return _services.FirstOrDefault(s => s.Rule == id) is { } service
            ? $"{service.StartLabel} · {service.StateLabel}" : "离线";
    }

    private void OpenServices()
    {
        _serviceFilter = ServiceFilter.All;
        SelectView(View.Services, WindowsMenu.ForRule("B141"));
    }

    private void RenderServices()
    {
        Reset.Content = "返回服务管理";
        Reset.IsEnabled = true;
        ReviewTitle.Text = _live ? "服务启动与运行状态" : "服务清单 · 离线";
        ReviewInfo.Text = _live
            ? "启动类型取自注册表，其他列由服务控制管理器报告。延迟仅适用于自动启动。悬停可核对原值。"
            : "仅列出内置服务。检测本机后可核对启动配置、运行状态和触发器。";
        ReviewInfo.Visibility = Visibility.Visible;
        var entries = FieldInventory.Services;
        if (_live)
        {
            ComparisonFilters.Visibility = Visibility.Visible;
            foreach (var (kind, title, match) in ServiceFilters)
            {
                int count = _services.Count(match);
                var filter = ActionButton($"{title}  {count}", () =>
                {
                    _serviceFilter = kind;
                    _listOffset = 0;
                    Render();
                });
                filter.Tag = kind;
                filter.IsEnabled = count > 0;
                filter.Margin = new Thickness(0, 0, 6, 3);
                filter.Height = 26;
                AutomationProperties.SetName(filter, title);
                SelectButton(filter, _serviceFilter == kind);
                ComparisonFilters.Children.Add(filter);
                if (_serviceFilter == kind && kind != ServiceFilter.All)
                {
                    var ids = _services.Where(match).Select(s => s.Rule).ToHashSet();
                    entries = entries.Where(entry => ids.Contains(entry.Rule)).ToArray();
                }
            }
        }
        if (entries.Count == 0)
        {
            Rows.Children.Add(Text("本次没有符合条件的服务。请选择「全部」。", "Quiet"));
            return;
        }

        static (FrameworkElement, double)[] Columns(FrameworkElement name, FrameworkElement start,
            FrameworkElement delayed, FrameworkElement state, FrameworkElement triggers) =>
            [(name, 2.3), (start, 1.1), (delayed, 1.5), (state, 1.25), (triggers, 1)];
        Row(true, Columns(Text("  服务与名称", "Quiet"), Text("启动类型", "Quiet"),
            Text("延迟标志", "Quiet"), Text("运行状态", "Quiet"), Text("触发器", "Quiet")));
        VirtualRows(entries, entry =>
        {
            var service = _services.SingleOrDefault(s => s.Rule == entry.Rule);
            var link = ReviewLink(entry.Rule, WindowsCatalog.Rules[entry.Rule].Title + "\n" + entry.Path);
            string tooltip = service == null ? "离线未读取" : string.Join('\n', service.Describe());
            TextBlock Cell(string? value, string role = "Ink")
            {
                var cell = Text(value ?? "—", value == null ? "Quiet" : role);
                cell.TextWrapping = TextWrapping.Wrap;
                cell.Margin = new Thickness(0, 3, 5, 3);
                cell.ToolTip = new TextBlock { Text = tooltip, MaxWidth = 520, TextWrapping = TextWrapping.Wrap };
                return cell;
            }
            var status = service?.State.Value switch
            {
                4 => "Accent", 1 or 7 => "Quiet", _ => "Thermal"
            };
            return TableRow(false, Columns(link, Cell(service?.StartLabel),
                Cell(service?.ManagerDelayLabel, service?.DelayMismatch == true ? "Thermal" : "Quiet"),
                Cell(service?.StateLabel, status), Cell(service?.TriggerLabel, "Blue")));
        });
    }
}
