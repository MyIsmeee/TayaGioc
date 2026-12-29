using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using TayaGioc.Core;

namespace TayaGioc.Desktop;

public partial class MainWindow
{
    private static PlatformSnapshot PowerFixture(bool empty)
    {
        const uint single = 1u << 22, mask = 0x81;
        var current = new long[SmuLayout.PrefixBytes / sizeof(long)];
        var table = MemoryMarshal.Cast<long, float>(current.AsSpan());
        table.Slice(326, 6).Fill(4.2f);
        table[79] = 2600;
        if (!empty)
        {
            table[2] = 92;
            table[3] = 45.25f;
            table[7] = 0;
            table[8] = 76;
            table[9] = 23;
            table[63] = 148;
            table[64] = 65.5f;
            table[48] = 1.24f;
            table[49] = BitConverter.UInt32BitsToSingle(0xFFC12345);
            table[50] = 20;
            table[52] = 44;
            table[53] = 1.05f;
            table[54] = 1.02f;
            table[55] = 6;
            table[57] = 41;
            // Leave the last rail entirely empty, including its current.
        }
        long[] prior = [.. current];
        var previous = MemoryMarshal.Cast<long, float>(prior.AsSpan());
        previous[326] = 4.1f;
        previous[7] = 17;
        var layout = SmuLayout.DecodeCopy(SmuLayout.TableVersion, single, mask, prior, current)
            ?? throw new InvalidDataException("Synthetic PM table copy was rejected.");
        return new(DateTimeOffset.UnixEpoch, null, SmuLayout.TableVersion, layout, [], [], [], "", "");
    }

    internal void VerifyPowerCards(Action<FrameworkElement, string> draw)
    {
        if (!_verifying || !NoLiveData) throw new InvalidOperationException();
        static IEnumerable<Grid> Readings(FrameworkElement root)
        {
            foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<FrameworkElement>())
            {
                if (child is Grid { Tag: SmuPowerCell } grid) yield return grid;
                else foreach (var nested in Readings(child)) yield return nested;
            }
        }

        // In display order, SMUDebugTool precedes Argus. Only TDC shares a current index.
        int[] order = [2, 7, 3, 8, 9, 9, 63, 64, 48, 49, 50, 52, 53, 54, 55, 57, 58, 59, 60, 62];
        foreach (bool empty in new[] { false, true })
        {
            var fixture = PowerFixture(empty);
            if (PowerFor(fixture, 0, 6) is not { } power || PowerFor(null, 0, 6) != null ||
                PowerFor(fixture, 1, 6) != null || PowerFor(fixture, 0, 5) != null ||
                PowerFor(fixture with { TableVersion = 0x620205 }, 0, 6) != null ||
                PowerFor(fixture with { Layout = null }, 0, 6) != null)
                throw new InvalidDataException("Invalid power card availability.");
            var card = PowerCard(power, "模拟数据    ·    离线布局检查");
            draw(card, empty ? "sample-power-empty" : "sample-power-mixed");
            var grids = Readings(card).ToArray();
            if (grids.Length != order.Length || !NoLiveData)
                throw new InvalidDataException("Incomplete PM card or unexpected monitoring session.");
            for (int i = 0; i < grids.Length; i++)
            {
                var grid = grids[i];
                var cell = power.Cells.Single(c => c.Index == order[i]);
                string index = $"d[{cell.Index}]";
                if (grid.Tag is not SmuPowerCell tag || tag != cell || grid.ToolTip is not string tip ||
                    !tip.Contains(index) || !tip.Contains($"0x{cell.RawBits:X8}") ||
                    !tip.Contains(cell.Candidate) || !tip.Contains(cell.Mapping) ||
                    (cell.Reason is { } reason && !tip.Contains(reason)))
                    throw new InvalidDataException($"Incorrect source or raw data for PM card {index}.");
                var labels = grid.Children.OfType<TextBlock>().Select(t => t.Text).ToArray();
                if (labels.Length != 2 || labels[0] != index ||
                    (cell.Value is float value ? !float.TryParse(labels[1], out var shown) || shown != value : labels[1] != "—"))
                    throw new InvalidDataException($"Incorrect value or missing marker for PM card {index}.");
            }
        }
    }

    // Inspect the wire as well as the computed getters on the receiving side.
    internal void VerifyPowerSerialization()
    {
        if (!_verifying || !NoLiveData) throw new InvalidOperationException();
        var ordinary = CpuSensors.Missing("");
        var delayed = ordinary with { Watts = 60, Observed = 100 };
        if (!ReferenceEquals(delayed.At(3600, 1000), delayed) ||
            delayed.At(3601, 1000) is not { Watts: null, Note.Length: > 0 } ||
            !ReferenceEquals(delayed.At(6600, 3000), delayed) || delayed.At(6601, 3000).Watts != null)
            throw new InvalidDataException("Delayed query made a stale CPU frame appear fresh.");
        foreach (bool empty in new[] { false, true })
        {
            var fixture = PowerFixture(empty);
            var wire = JsonSerializer.Serialize(ordinary with { Platform = fixture });
            using var json = JsonDocument.Parse(wire);
            var cells = json.RootElement.GetProperty("Platform").GetProperty("Layout")
                .GetProperty("PowerCandidates").GetProperty("Cells");
            var frame = JsonSerializer.Deserialize<CpuSensors>(wire) ?? throw new InvalidDataException();
            if (fixture.Layout?.PowerCandidates is not { } source ||
                frame.Platform?.Layout?.PowerCandidates is not { } power || !power.IsComplete() ||
                cells.GetArrayLength() != 19 || power.Cells.Count != 19 || !power.Cells.SequenceEqual(source.Cells))
                throw new InvalidDataException("Incomplete or changed PM candidates in the CPU worker response.");
            for (int i = 0; i < power.Cells.Count; i++)
            {
                var cell = power.Cells[i];
                var item = cells[i];
                var value = item.GetProperty("Value");
                bool missing = empty || cell.Index is 49 or 58 or 59 or 60 or 62;
                bool matches = missing
                    ? cell.Value == null && value.ValueKind == JsonValueKind.Null && !string.IsNullOrWhiteSpace(cell.Reason)
                    : cell.Value == value.GetSingle() && cell.Reason == null;
                if (!matches || item.GetProperty("Index").GetInt32() != cell.Index ||
                    item.GetProperty("RawBits").GetUInt32() != cell.RawBits ||
                    item.GetProperty("Candidate").GetString() != cell.Candidate ||
                    item.GetProperty("Mapping").GetString() != cell.Mapping ||
                    item.GetProperty("Reason").GetString() != cell.Reason ||
                    (empty && cell.RawBits != 0) || (!empty && cell.Index == 7 && cell.Value != 0) ||
                    (!empty && cell.Index == 49 && cell.RawBits != 0xFFC12345))
                    throw new InvalidDataException($"Invalid PM candidate d[{cell.Index}] on the worker pipe.");
            }
            if (JsonSerializer.Serialize(frame with { Platform = null }) != JsonSerializer.Serialize(ordinary))
                throw new InvalidDataException("Platform data leaked into an ordinary CPU frame.");
        }
        var legacy = JsonSerializer.Deserialize<SmuLayout>(
            """{"DisabledMask":129,"ActiveSlots":[1,2,3,4,5,6],"MemoryMHz":2600}""");
        if (legacy is not { PowerCandidates: null, MemoryMHz: 2600, ActiveSlots: [1, 2, 3, 4, 5, 6] } || !NoLiveData)
            throw new InvalidDataException("PM verification affected a legacy layout or the offline session.");
    }
}
