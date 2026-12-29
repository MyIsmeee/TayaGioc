using System.Text.Json;
using TayaGioc.Core;

static class SmuPowerTests
{
    public static void Run(Action<bool, string> check)
    {
        const uint version = 0x00620105;
        float[] prefix = new float[1336 / sizeof(float)];
        check(SmuPower.Decode(0x00620205, prefix) is null && SmuPower.Decode(version + 1, prefix) is null &&
            SmuPower.Decode(version, prefix.AsSpan(1)) is null && SmuPower.Decode(version, [.. prefix, 0]) is null,
            "Require the single-CCD PM table version and exact prefix size");

        // Distinct synthetic values in each documented cell. Poison all unused offsets.
        int[] indices = [2, 3, 7, 8, 9, 63, 64, 48, 49, 50, 52, 53, 54, 55, 57, 58, 59, 60, 62];
        float[] values = [91.5f, 44.25f, 0, 74, 22, 145, 67.125f,
            1.26f, 1.23f, 20.5f, 43, 1.05f, 1.03f, 6.5f, 41, 1.12f, 1.09f, 5.25f, 39];
        Array.Fill(prefix, float.NaN);
        for (int i = 0; i < indices.Length; i++) prefix[indices[i]] = values[i];
        var sample = SmuPower.Decode(version, prefix)!;
        var cells = sample.Cells.ToArray();
        check(sample.IsComplete() && cells.Select(c => c.Index).SequenceEqual(indices) &&
            cells.All(c => c.RawBits == BitConverter.SingleToUInt32Bits(prefix[c.Index]) &&
                c.Value == prefix[c.Index] && c.Reason is null),
            "Keep both PPT candidates, independent current readings and all three SVI3 rails in order");
        check(cells[1].Mapping == "Argus" && cells[2].Mapping == "SMUDebugTool" &&
            cells[1].Candidate == cells[2].Candidate && cells[6].Mapping == "SMUDebugTool" &&
            cells.Skip(7).All(c => c.Mapping == "ZenStates-Core") &&
            cells.Select(c => (c.Candidate, c.Mapping)).Distinct().Count() == 19,
            "Keep the mapping source distinct from each candidate measurement");

        prefix[3] = BitConverter.UInt32BitsToSingle(0xFFC12345);
        prefix[7] = 53.25f;
        prefix[49] = float.PositiveInfinity;
        prefix[55] = float.Epsilon;
        prefix[62] = float.NegativeInfinity;
        var mixed = SmuPower.Decode(version, prefix)!;
        var copy = JsonSerializer.Deserialize<SmuPower>(JsonSerializer.Serialize(mixed))!;
        static bool Missing(SmuPowerCell cell) => cell.Value is null && !string.IsNullOrWhiteSpace(cell.Reason);
        check(copy.IsComplete() && copy.Cells.All(c => c.RawBits == BitConverter.SingleToUInt32Bits(prefix[c.Index]) &&
            (c.Index is 3 or 49 or 55 or 62 ? Missing(c) : c.Value == prefix[c.Index] && c.Reason is null)),
            "JSON preserves non-finite payloads and isolates invalid fields without substituting another candidate");
        check(cells[1].Value == 44.25f && cells[2].Value == 0 && cells[8].Value == 1.23f,
            "Decoding another prefix cannot change an earlier sample");
        Array.Fill(prefix, float.NaN);
        var empty = SmuPower.Decode(version, prefix)!;
        check(empty.IsComplete() && empty.Cells.All(Missing), "A complete set of offsets can lack all readings");

        var payload = JsonSerializer.SerializeToNode(sample)!;
        payload["Cells"]![2]!.AsObject().Remove("RawBits");
        bool rejected = false;
        try { payload.Deserialize<SmuPower>(); }
        catch (JsonException) { rejected = true; }
        check(rejected, "A missing raw word cannot deserialize as a valid zero even with a cached value");

        int[][] groups = [[2, 3, 7], [8, 9], [63, 64], [48, 49, 50, 52], [53, 54, 55, 57], [58, 59, 60, 62]];
        foreach (var group in groups)
        {
            for (int i = 0; i < indices.Length; i++) prefix[indices[i]] = values[i];
            foreach (int index in new[] { 3, 7, 9, 64, 50, 55, 60 }) prefix[index] = 0;
            foreach (int index in group) prefix[index] = 0;
            prefix[group[0]] = BitConverter.UInt32BitsToSingle(0x80000000);
            var sparse = SmuPower.Decode(version, prefix)!;
            bool Matches(SmuPower power) => power.IsComplete() && power.Cells.All(c =>
                c.RawBits == BitConverter.SingleToUInt32Bits(prefix[c.Index]) &&
                (group.Contains(c.Index) ? Missing(c) : c.Value == prefix[c.Index] && c.Reason is null));
            check(Matches(sparse), $"Isolate an all-zero group including negative zero at d[{group[0]}]");
            var restored = JsonSerializer.Deserialize<SmuPower>(JsonSerializer.Serialize(sparse))!;
            check(Matches(restored), $"Recompute zero-group gaps from raw JSON words at d[{group[0]}]");
        }
        Array.Clear(prefix);
        var zeros = SmuPower.Decode(version, prefix)!;
        var recovered = new SmuPower([cells[0], .. zeros.Cells.Skip(1)]);
        check(zeros.Cells.All(Missing) && recovered.Cells[1].Value == 0 && recovered.Cells[2].Value == 0 &&
            recovered.Cells.Skip(3).All(Missing), "Recompute prior missing flags without modifying the source cells");

        void CheckRange(int[] group, float min, float max)
        {
            foreach (int index in group)
            {
                SmuPowerCell Cell(float value) => new(index, BitConverter.SingleToUInt32Bits(value));
                check(Cell(min).Value == min && Cell(max).Value == max && Missing(Cell(float.BitDecrement(min))) &&
                    Missing(Cell(float.BitIncrement(max))) && Missing(Cell(float.Epsilon)) && Missing(Cell(-float.Epsilon)),
                    $"Check inclusive bounds and reject subnormals at d[{index}]");
                check(min == 0 ? Cell(0).Value == 0 && Missing(Cell(-1)) : Missing(Cell(0)),
                    $"Keep zero only for power and current readings at d[{index}]");
            }
        }
        CheckRange([2, 8, 63], 1, 2000);
        CheckRange([3, 7, 9, 64, 50, 55, 60], 0, 2000);
        CheckRange([48, 49, 53, 54, 58, 59], 0.1f, 2.5f);
        CheckRange([52, 57, 62], -50, 200);

        static bool Invalid(SmuPowerCell[] items) => !new SmuPower(items).IsComplete();
        check(Invalid(null!) && Invalid([]) && Invalid(cells[..^1]) && Invalid([.. cells, cells[0]]) &&
            Invalid([null!, .. cells[1..]]), "Reject missing, extra and null PM table cells");
        check(Invalid([cells[1], .. cells[1..]]) && Invalid([cells[1], cells[0], .. cells[2..]]) &&
            Invalid([new(4, cells[0].RawBits), .. cells[1..]]), "Reject duplicate, swapped and unknown offsets");
        check(Missing(new(51, cells[0].RawBits)), "An unmapped SVI3 offset has no inferred value");
        var frozen = new SmuPower(cells);
        cells[1] = new(3, 0);
        check(frozen.Cells[1].Value == 44.25f, "Caller mutations cannot invalidate a captured group");
    }
}
