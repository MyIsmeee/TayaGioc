using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using TayaGioc.Core;

namespace TayaGioc.Desktop;

public partial class MainWindow
{
    private IReadOnlyList<SnapshotChange>? _changes;
    private string _comparedName = "";

    internal void CompareSnapshot(Snapshot other, string name)
    {
        _changes = SnapshotComparison.Compare(Current!, other);
        _comparedName = name;
        Navigate(6);
    }

    private async void ChooseComparison(object sender, RoutedEventArgs args)
    {
        var dialog = new OpenFileDialog { Filter = "硬件快照 (*.json)|*.json", CheckFileExists = true };
        if (dialog.ShowDialog(this) != true) return;
        int generation = _generation;
        try
        {
            string path = dialog.FileName;
            var other = await Task.Run(() => ReadSnapshot(path));
            if (_generation == generation && _page == 6) CompareSnapshot(other, dialog.SafeFileName);
        }
        catch (Exception ex) { if (_generation == generation) Warn("对照文件未载入 · " + ex.Message); }
    }

    private static Snapshot ReadSnapshot(string path)
    {
        using var file = File.OpenRead(path);
        if (file.Length > 2 * 1024 * 1024) throw new InvalidDataException("快照文件超过 2 MiB。");
        using var reader = new StreamReader(file);
        return SnapshotCodec.Parse(reader.ReadToEnd());
    }

    private void ComparisonPage()
    {
        var compare = SmallButton(_changes == null ? "对照快照" : "更换文件");
        compare.Click += ChooseComparison;
        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        actions.Children.Add(compare);
        if (_changes != null)
        {
            var close = SmallButton("关闭对照");
            close.Margin = new Thickness(8, 0, 0, 0);
            close.Click += (_, _) => { _changes = null; _comparedName = ""; Navigate(6); };
            actions.Children.Add(close);
        }
        Section(Line((Text(_changes == null ? "硬件配置" : $"配置差异    ·    {_changes.Count} 项", 16, Ink, true), 1), (actions, 0)));
        if (_changes == null) return;
        var table = Column(Heading("配置快照", "仅比较已记录字段"));
        Grid Cells(TextBlock label, TextBlock current, TextBlock other) => Line((label, 1.25), (current, 2), (other, 2));
        var header = Cells(Caption("字段"), Caption("当前视图"), Caption(_comparedName));
        header.Height = 30;
        table.Children.Add(header);
        foreach (var change in _changes)
        {
            var current = Text(change.Current, 13, Mint);
            var other = Text(change.Other, 13, Blue);
            foreach (var value in new[] { current, other })
            {
                value.TextWrapping = TextWrapping.Wrap;
                value.MaxHeight = 74;
                value.Margin = new Thickness(0, 8, 12, 8);
            }
            table.Children.Add(new Border { BorderThickness = new Thickness(0, 1, 0, 0), BorderBrush = Divider,
                Child = Cells(Text(change.Field, 13), current, other) });
        }
        if (_changes.Count == 0) table.Children.Add(Note("两个快照的可比较字段一致。"));
        table.Children.Add(Note("未读取表示源文件缺少该项。清单差异可能来自采集权限或设备命名变化。实时读数与 DDR5 固件时序不包含在配置快照内。"));
        Section(Card(table));
    }
}
