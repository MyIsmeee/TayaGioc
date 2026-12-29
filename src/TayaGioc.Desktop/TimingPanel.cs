using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace TayaGioc.Desktop;

public partial class MainWindow
{
    private const int TimingLimit = 32 * 1024;
    private static readonly (string Title, string[] Fields)[] TimingGroups =
    [
        ("时钟", ["MCLK", "UCLK", "FCLK"]),
        ("主时序", ["tCL", "tRCD", "tRCDRD", "tRCDWR", "tRP", "tRAS", "tRC", "tCWL"]),
        ("二级时序", ["tRRDS", "tRRDL", "tFAW", "tWR", "tWTRS", "tWTRL", "tRTP", "tCKE", "tXP"]),
        ("三级时序", ["tRDRDSCL", "tRDRDSC", "tRDRDSD", "tRDRDDD", "tWRWRSCL", "tWRWRSC",
            "tWRWRSD", "tWRWRDD", "tRDWR", "tWRRD"]),
        ("刷新时序", ["tRFC", "tRFC2", "tRFC4", "tRFCsb", "tREFI"])
    ];

    private sealed record TimingRecord(string Name, Dictionary<string, decimal> Values, bool Firmware = false)
    {
        public decimal? Value(string field) => Values.TryGetValue(field, out decimal v) ? v : null;
        public decimal? Nanoseconds(string field) => Value(field) * 1000m / Value("MCLK");
    }

    private TimingRecord? _timingA, _timingB;

    private void ClearTimings()
    {
        _timingA = _timingB = null;
        _expoComparison = null;
        _importedSpd = null;
    }

    internal void LoadTimingText(string content) => ApplyTimings(content, "记录 A", false);
    internal void LoadComparisonText(string content) => ApplyTimings(content, "记录 B", true);

    private void ApplyTimings(string content, string name, bool compare)
    {
        if (compare && _timingA == null) throw new InvalidDataException("请先导入第一份记录。");
        var record = new TimingRecord(name, ParseTimings(content));
        if (compare) _timingB = record;
        else { _timingA = record; _timingB = null; }
        RefreshTimingPanel();
    }

    private void RefreshTimingPanel()
    {
        Navigate(2);
    }

    private static Dictionary<string, decimal> ParseTimings(string content)
    {
        if (content.Length > TimingLimit || Encoding.UTF8.GetByteCount(content) > TimingLimit)
            throw new InvalidDataException("时序文件不能超过 32 KiB。");

        var values = new Dictionary<string, decimal>();
        using var input = new StringReader(content.TrimStart('\uFEFF'));
        int lineNumber = 0;
        while (input.ReadLine() is { } raw)
        {
            lineNumber++;
            string line = raw.Trim();
            if (line.Length == 0) continue;
            if (line.Length > 96) throw new InvalidDataException($"第 {lineNumber} 行过长。");
            var match = Regex.Match(line, @"^([a-zA-Z][a-zA-Z0-9_]*)(?:[ \t]*[=:][ \t]*|[ \t]+)([0-9]+(?:\.[0-9]{1,3})?)$");
            if (!match.Success)
                throw new InvalidDataException($"第 {lineNumber} 行格式不符。每行只写一项，例如 tCL=40。");

            string key = match.Groups[1].Value;
            if (key.StartsWith("tRRD_", StringComparison.OrdinalIgnoreCase) ||
                key.StartsWith("tWTR_", StringComparison.OrdinalIgnoreCase))
                key = key.Remove(4, 1);
            string field = TimingGroups.SelectMany(g => g.Fields)
                .FirstOrDefault(f => f.Equals(key, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidDataException($"第 {lineNumber} 行包含不支持的字段 {key}。");

            // Input validation bounds only. These are not hardware or stability limits.
            bool clock = TimingGroups[0].Fields.Contains(field);
            int upper = clock ? 20000 : field == "tREFI" ? 1048575 : field.StartsWith("tRFC", StringComparison.Ordinal) ? 65534 : 1024;
            if (!decimal.TryParse(match.Groups[2].Value, clock ? NumberStyles.AllowDecimalPoint : NumberStyles.None,
                    CultureInfo.InvariantCulture, out decimal value) || value < 1 || value > upper)
                throw new InvalidDataException($"第 {lineNumber} 行 {field} 需为 1 至 {upper} 的{(clock ? "频率值（MHz）" : "整数周期数")}。");
            if (!values.TryAdd(field, value))
                throw new InvalidDataException($"第 {lineNumber} 行重复填写了 {field}。");
        }
        if (values.Count == 0) throw new InvalidDataException("文件中没有时序或时钟记录。");
        return values;
    }

    private void ImportTimings(bool compare)
    {
        var dialog = new OpenFileDialog
        {
            Title = compare ? "导入对比记录 B" : "导入时序记录 A",
            Filter = "时序记录 (*.txt, *.tsv)|*.txt;*.tsv",
            CheckFileExists = true
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            if (Path.GetExtension(dialog.FileName).ToLowerInvariant() is not (".txt" or ".tsv"))
                throw new InvalidDataException("仅支持 .txt 或 .tsv 文件。");
            using var file = File.OpenRead(dialog.FileName);
            if (file.Length > TimingLimit) throw new InvalidDataException("时序文件不能超过 32 KiB。");
            using var reader = new StreamReader(file, new UTF8Encoding(false, true), false);
            ApplyTimings(reader.ReadToEnd(), dialog.SafeFileName, compare);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or DecoderFallbackException)
        {
            string reason = ex is DecoderFallbackException ? "请将文件保存为 UTF-8 编码。" : ex.Message;
            MessageBox.Show(this, reason, "时序导入失败", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void TimingPanel()
    {
        // Detailed firmware / SPD views take priority without discarding either record.
        if (_expoComparison != null || _importedSpd != null) return;
        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        void ActionButton(string label, Action action)
        {
            var button = new Button { Content = label, Margin = new Thickness(8, 0, 0, 0) };
            button.Click += (_, _) => action();
            actions.Children.Add(button);
        }

        var a = _timingA;
        var b = _timingB;
        ActionButton(a == null ? "导入时序" : "重新导入", () => ImportTimings(false));
        if (a != null)
        {
            ActionButton(b == null ? "对比文件" : "替换 B", () => ImportTimings(true));
            ActionButton("清除", () => { _timingA = _timingB = null; RefreshTimingPanel(); });
        }
        var tag = a?.Firmware == true || b?.Firmware == true ? "固件读回" : "外部记录";
        var title = Line((Text("内存时序", 16, Ink, true), 0), (Text("     " + tag, 12, Blue), 1), (actions, 0));
        title.Margin = new Thickness(0, 0, 0, 8);
        var panel = Column(title);
        if (a == null)
        {
            panel.Children.Add(Note("导入一份或两份 UTF-8 文本进行比较。仅展示文件内容，不读取或修改 BIOS。"));
            var example = Text("MCLK=2400\nUCLK 2400\nFCLK: 2000\ntCL=40", 13, Mint);
            example.LineHeight = 20;
            var sample = new Border
            {
                Background = Paint("#101821"), CornerRadius = new CornerRadius(7),
                Padding = new Thickness(14, 9, 14, 9), Margin = new Thickness(0, 10, 0, 0),
                Child = Line((example, 1), (Column(Text("格式示例   ·   非实测", 13, Blue, true),
                    Note(".txt 或 .tsv，最大 32 KiB"),
                    Note("每行一项，用等号、冒号、空格或制表符分隔。"),
                    Note("时钟填 MHz 数值，时序填整数周期数。")), 2.4))
            };
            panel.Children.Add(sample);
            var fields = new Expander
            {
                Header = Text("支持的字段", 13, Muted), Foreground = Muted, Margin = new Thickness(0, 12, 0, 0),
                Content = Column(TimingGroups.Select(g => Note(g.Title + "    " + string.Join("  /  ", g.Fields))).ToArray())
            };
            panel.Children.Add(fields);
        }
        else
        {
            panel.Children.Add(Text($"A    {a.Name}", 13, Mint, true));
            if (b != null) panel.Children.Add(Text($"B    {b.Name}", 13, Blue, true));
            panel.Children.Add(Note("换算时间（ns）= 周期数 × 1000 ÷ 该记录的 MCLK（MHz）。缺少数据时显示横线。"));
            foreach (var (heading, fields) in TimingGroups)
            {
                var rows = fields.Where(k => a.Values.ContainsKey(k) || b?.Values.ContainsKey(k) == true).ToArray();
                if (rows.Length == 0) continue;
                bool clock = fields == TimingGroups[0].Fields;
                Grid Cells(string key, string va, string na, string vb, string nb, string delta, bool header)
                {
                    var cols = new List<(UIElement, double)> { (Text(key, 13, header ? Ink : Muted, header), 1.2) };
                    void Add(string value, System.Windows.Media.Brush color)
                    {
                        var cell = Text(value, header ? 12 : 13, header || value == "—" ? Muted : color);
                        cell.HorizontalAlignment = HorizontalAlignment.Right;
                        cols.Add((cell, 1));
                    }
                    Add(va, Mint);
                    if (!clock) Add(na, Ink);
                    if (b != null)
                    {
                        Add(vb, Blue);
                        if (!clock) Add(nb, Ink);
                        Add(delta, Ink);
                    }
                    return Line(cols.ToArray());
                }
                string unit = clock ? "MHz" : "周期";
                var labels = Cells(heading, "A  " + unit, "A  ns", "B  " + unit, "B  ns",
                    clock ? "B−A  MHz" : "B−A  ns", true);
                labels.Margin = new Thickness(0, 16, 0, 8);
                panel.Children.Add(labels);
                foreach (string key in rows)
                {
                    static string DisplayNumber(decimal? n, string format = "0.###") =>
                        n?.ToString(format, CultureInfo.InvariantCulture) ?? "—";
                    var delta = clock ? b?.Value(key) - a.Value(key) : b?.Nanoseconds(key) - a.Nanoseconds(key);
                    panel.Children.Add(Row(Cells(key, DisplayNumber(a.Value(key)), DisplayNumber(a.Nanoseconds(key), "0.000"),
                        DisplayNumber(b?.Value(key)), DisplayNumber(b?.Nanoseconds(key), "0.000"),
                        DisplayNumber(delta, "+0.###;-0.###;0"), false), 30));
                }
            }
        }
        Section(Card(panel));
    }
}
