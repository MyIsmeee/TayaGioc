using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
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
