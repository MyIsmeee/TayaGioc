using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using TayaGioc.Core;

namespace TayaGioc.Desktop;

public partial class MainWindow
{
    internal void VerifySensorTable()
    {
        var table = Body.Children.OfType<DockPanel>().SelectMany(panel => panel.Children.OfType<SensorTableView>()).Single();
        table.VerifyViewport();
    }

    private sealed class SensorTableView : Grid
    {
        private readonly MainWindow _host;
        private readonly MetricHistory _history;
        private readonly SensorList _list;
        private readonly SensorDetails _details;
        private readonly TextBlock _empty = Text("—", 13, Muted);
        private readonly TextBlock _count = Caption("—");
        private readonly GridSplitter _splitter;
        private bool _filtering;

        public SensorTableView(MainWindow host, MetricHistory history)
        {
            _host = host;
            _history = history;
            ColumnDefinitions.Add(new ColumnDefinition());
            ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0) });
            RowDefinitions.Add(new RowDefinition());
            RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            _list = new SensorList(this);
            _details = new SensorDetails(host, history, CloseDetails);
            _splitter = new GridSplitter
            {
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Stretch,
                Background = Divider, Width = 4, Margin = new Thickness(4, 8, 4, 8),
                ResizeDirection = GridResizeDirection.Columns, ResizeBehavior = GridResizeBehavior.PreviousAndNext,
                ToolTip = "拖动调整详情宽度", Cursor = Cursors.SizeWE
            };
            _splitter.DragCompleted += (_, _) => RememberWidth();
            _splitter.KeyUp += (_, e) => { if (e.Key is Key.Left or Key.Right) RememberWidth(); };
            SetColumn(_splitter, 1);
            Children.Add(Table());
            Children.Add(_splitter);
            Children.Add(_details);
            SizeChanged += (_, _) => LayoutDetails();

            _list.SelectionChanged += (_, _) =>
            {
                if (_filtering) return;
                if (_list.SelectedItem is not int index)
                {
                    if (_host._sensorDetailsOpen) CloseDetails();
                    return;
                }
                _host._sensorKey = _history.Statistics()[index].Key;
                if (!_host._sensorDetailsOpen)
                {
                    _host._sensorDetailsOpen = true;
                    _host.SavePreferences();
                }
                LayoutDetails();
                RefreshDetails();
            };
            _list.PreviewKeyDown += (_, e) =>
            {
                if (_list.SelectedItem is not int index || e.OriginalSource is Button) return;
                if (e.Key == Key.Enter) _host.ShowGraph(_history.Statistics()[index].Key);
                else if (e.Key == Key.Escape) CloseDetails();
                else return;
                e.Handled = true;
            };
            Filter();
        }

        private FrameworkElement Table()
        {
            var box = new DockPanel();
            var header = Cells(new Border(), Caption("传感器"), Caption("来源"), Caption("当前值"),
                Caption("最小值"), Caption("最大值"), Caption("平均值"), Caption("样本"));
            header.Height = _host.Compact ? 28 : 34;
            // Reserve the same width as the themed vertical scrollbar in the ListBox.
            header.Margin = new Thickness(0, 0, 18, 0);
            DockPanel.SetDock(header, Dock.Top);
            box.Children.Add(header);
            var hint = Caption(_host._statGroup == 1
                ? "PDH 按 Windows 索引统计，LHM 使用独立编号。"
                : "仅统计有效样本。悬停查看来源与缺测原因。");
            var footer = new Border
            {
                BorderBrush = Divider, BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(8, 0, 12, 0), Height = _host.Compact ? 26 : 32,
                Child = Line((hint, 1), (_count, 0))
            };
            DockPanel.SetDock(footer, Dock.Bottom);
            box.Children.Add(footer);
            _empty.HorizontalAlignment = HorizontalAlignment.Center;
            _empty.IsHitTestVisible = false;
            box.Children.Add(new Grid { Children = { _list, _empty } });
            var card = _host.Card(box);
            card.Padding = new Thickness(8, 3, 4, 2);
            return card;
        }

        private static Grid Cells(UIElement star, TextBlock name, TextBlock source, params TextBlock[] values)
        {
            foreach (var value in values)
            {
                value.TextAlignment = TextAlignment.Right;
                value.Margin = new Thickness(3, 0, 0, 0);
            }
            var cells = Line((star, -31), (name, 2.45), (source, 1.05), (values[0], 1.45), (values[1], 1.3),
                (values[2], 1.3), (values[3], 1.3), (values[4], -40));
            cells.Margin = new Thickness(0, 0, 6, 0);
            cells.SizeChanged += (_, e) =>
            {
                if (!e.WidthChanged) return;
                cells.ColumnDefinitions[2].Width = e.NewSize.Width < 690 ? new GridLength(0) :
                    new GridLength(1.05, GridUnitType.Star);
            };
            return cells;
        }

        private void RememberWidth()
        {
            _host._sensorDetailsWidth = Math.Clamp(ColumnDefinitions[2].ActualWidth, 250, 430);
            _host.SavePreferences();
        }

        private void CloseDetails()
        {
            _host._sensorDetailsOpen = false;
            _list.SelectedIndex = -1;
            LayoutDetails();
            _host.SavePreferences();
        }

        private void LayoutDetails()
        {
            bool open = _host._sensorDetailsOpen && _list.SelectedIndex >= 0;
            bool side = open && ActualWidth >= 870;
            // Let the outer page scroll only if the toolbars and the bottom inspector
            // would otherwise consume the entire list on a short window.
            if (Parent is DockPanel viewport)
                viewport.MinHeight = open && !side ? (_host.Compact ? 370 : 410) + (_host._replay == null ? 0 : 45) : 270;
            _details.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            _splitter.Visibility = side ? Visibility.Visible : Visibility.Collapsed;
            var width = ColumnDefinitions[2];
            width.MinWidth = side ? 250 : 0;
            width.MaxWidth = side ? Math.Min(430, ActualWidth - 610) : 0;
            width.Width = new GridLength(side ? Math.Min(_host._sensorDetailsWidth, width.MaxWidth) : 0);
            SetColumn(_details, side ? 2 : 0);
            SetRow(_details, side ? 0 : 1);
            _details.ArrangePanel(side);
        }

        public void Filter()
        {
            var stats = _history.Statistics();
            var matches = Enumerable.Range(0, stats.Count).Where(i => _host.IncludeMetric(stats[i]))
                .OrderBy(i => stats[i].Info.Group).ToArray();
            _filtering = true;
            try
            {
                _list.ItemsSource = matches;
                if (matches.Length > 0 && _host._sensorDetailsOpen)
                {
                    int position = Math.Max(0, Array.FindIndex(matches, i => stats[i].Key == _host._sensorKey));
                    _list.SelectedIndex = position;
                    _host._sensorKey = stats[matches[position]].Key;
                    _list.ScrollIntoView(matches[position]);
                }
                else if (_host._statOffset > 0 && _host._statOffset < matches.Length)
                    _list.ScrollIntoView(matches[_host._statOffset]);
            }
            finally { _filtering = false; }
            _empty.Text = _host._statGroup == 4 && _host._favorites.Count == 0
                ? "点击传感器左侧的星标即可收藏。" : "没有匹配项，试试「全部」或清空搜索。";
            _empty.Visibility = matches.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            _count.Text = $"{matches.Length} / {stats.Count} 项";
            LayoutDetails();
            Refresh();
        }

        private void ToggleFavorite(string key)
        {
            if (!_host._favorites.Add(key)) _host._favorites.Remove(key);
            _host.SavePreferences();
            if (_host._statGroup == 4) Filter();
            else Refresh();
        }

        private void RefreshDetails()
        {
            if (_host._sensorDetailsOpen && _list.SelectedItem is int index)
                _details.Update(_history.Statistics()[index]);
        }

        public void Refresh()
        {
            _list.Refresh();
            RefreshDetails();
        }

        // Run against the actual off-screen list, including its recycling and scroll behavior.
        public void VerifyViewport()
        {
            int count = _list.Items.Count;
            if (count != _history.Statistics().Count || _list.ActualHeight < 27 || _list.ActualHeight > _host.Scroll.ActualHeight)
                throw new InvalidOperationException("Expected the full sensor list inside a bounded viewport.");
            var generator = _list.ItemContainerGenerator;
            var cells = Enumerable.Range(0, count).Select(generator.ContainerFromIndex).OfType<SensorItem>().ToArray();
            if (cells.Length == 0 || VisualTreeHelper.GetParent(cells[0]) is not VirtualizingStackPanel panel ||
                count > 2 * Math.Ceiling(_list.ActualHeight / 27) + 2 && cells.Length == count)
                throw new InvalidOperationException("Sensor row virtualization is inactive.");
            double offset = panel.VerticalOffset;
            panel.SetVerticalOffset(count - 1);
            _host.FrameRoot.UpdateLayout();
            int last = (int)_list.Items[count - 1];
            if (generator.ContainerFromIndex(count - 1) is not SensorItem row ||
                row.MetricKey != _history.Statistics()[last].Key)
                throw new InvalidOperationException("Last sensor row was not realized with the expected metric.");
            panel.SetVerticalOffset(offset);
            _host.FrameRoot.UpdateLayout();
        }

        // The item source contains only indices into this history's stable column order.
        // Recycled containers are populated on realization. Off-screen cells are never
        // formatted on sampling ticks, and replacing the source is limited to filtering.
        private sealed class SensorList : ListBox
        {
            private readonly SensorTableView _view;
            private readonly HashSet<SensorItem> _realized = [];

            public SensorList(SensorTableView view)
            {
                _view = view;
                Background = Brushes.Transparent;
                BorderThickness = Padding = new Thickness(0);
                ScrollViewer.SetCanContentScroll(this, true);
                ScrollViewer.SetHorizontalScrollBarVisibility(this, ScrollBarVisibility.Disabled);
                ScrollViewer.SetVerticalScrollBarVisibility(this, ScrollBarVisibility.Visible);
                VirtualizingPanel.SetIsVirtualizing(this, true);
                VirtualizingPanel.SetVirtualizationMode(this, VirtualizationMode.Recycling);
                VirtualizingPanel.SetCacheLength(this, new VirtualizationCacheLength(.25));
                VirtualizingPanel.SetCacheLengthUnit(this, VirtualizationCacheLengthUnit.Page);
                VirtualizingPanel.SetScrollUnit(this, ScrollUnit.Item);
                AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, e) =>
                {
                    if (e.VerticalChange != 0 && !_view._filtering && _view.IsLoaded)
                        _view._host._statOffset = (int)e.VerticalOffset;
                }));
            }

            protected override DependencyObject GetContainerForItemOverride() => new SensorItem(_view);

            protected override void PrepareContainerForItemOverride(DependencyObject element, object item)
            {
                base.PrepareContainerForItemOverride(element, item);
                var row = (SensorItem)element;
                _realized.Add(row);
                row.Bind((int)item);
            }

            protected override void ClearContainerForItemOverride(DependencyObject element, object item)
            {
                _realized.Remove((SensorItem)element);
                base.ClearContainerForItemOverride(element, item);
            }

            public void Refresh()
            {
                foreach (var row in _realized) row.Refresh();
            }
        }

        private sealed class SensorItem : ListBoxItem
        {
            private readonly SensorTableView _view;
            private readonly Button _star = SmallButton("");
            private readonly TextBlock _name = Text("—", 13);
            private readonly TextBlock _source = Caption("—");
            private readonly TextBlock _current = Text("—", 13, Mint, true);
            private readonly TextBlock _min = Text("—", 13, Muted), _max = Text("—", 13, Muted);
            private readonly TextBlock _mean = Text("—", 13, Blue), _samples = Text("—", 13, Muted);
            private readonly Border _row;
            private int _index;
            private string _key = "";
            public string MetricKey => _key;

            public SensorItem(SensorTableView view)
            {
                _view = view;
                Cursor = Cursors.Hand;
                Padding = BorderThickness = new Thickness(0);
                HorizontalContentAlignment = HorizontalAlignment.Stretch;
                VerticalContentAlignment = VerticalAlignment.Stretch;
                _star.FontFamily = new FontFamily("Segoe UI Symbol");
                _star.FontSize = 16;
                _star.Width = _star.Height = 24;
                _star.Padding = new Thickness(0);
                _star.Background = _star.BorderBrush = Brushes.Transparent;
                _star.Click += (_, _) => view.ToggleFavorite(_key);
                _row = Row(Cells(_star, _name, _source, _current, _min, _max, _mean, _samples),
                    view._host.Compact ? 27 : 32);
                MouseEnter += (_, _) => Highlight();
                MouseLeave += (_, _) => Highlight();
                Selected += (_, _) => Highlight();
                Unselected += (_, _) => Highlight();
                MouseDoubleClick += (_, e) =>
                {
                    if (_star.IsMouseOver || e.ChangedButton != MouseButton.Left) return;
                    view._host.ShowGraph(_key);
                    e.Handled = true;
                };
            }

            private void Highlight() => _row.Background = IsSelected ? MainWindow.Selected : IsMouseOver ? Hover : Surface;

            public void Bind(int index)
            {
                _index = index;
                Content = _row;
                var metric = _view._history.Statistics()[index];
                _key = metric.Key;
                _name.Text = metric.Name;
                _source.Text = metric.Info.Source;
                _current.Foreground = MetricTint(_key);
                Refresh();
                Highlight();
            }

            public void Refresh()
            {
                var metric = _view._history.Statistics()[_index];
                string Format(double? value) => Units(value, metric.Unit, metric.Decimals);
                bool favorite = _view._host._favorites.Contains(_key);
                _star.Content = favorite ? "★" : "☆";
                _star.Foreground = favorite ? Thermal : Muted;
                _star.ToolTip = favorite ? "取消收藏" : "收藏传感器";
                _current.Text = Format(metric.Current);
                _min.Text = Format(metric.Minimum);
                _max.Text = Format(metric.Maximum);
                _mean.Text = Format(metric.Average);
                _samples.Text = metric.Samples.ToString();
                var info = metric.Info;
                ToolTip = $"{metric.Name}    ·    {info.Source}    /    {_key}\n{info.Detail}" +
                    (metric.Current == null ? "\n" + _view._host.MissingReason(metric) : "");
            }
        }
    }
}
