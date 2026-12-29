using System.Text.Json;
using TayaGioc.Core;

static class SmuPowerEvidenceTests
{
    public static void Run(Action<bool, string> check)
    {
        const uint version = 0x00620105;
        float[] prefix = new float[1336 / sizeof(float)];
        SmuPowerEvidence Read() => SmuPowerEvidence.FromPrefix(version, prefix)!;
        check(SmuPowerEvidence.FromPrefix(0x00620205, prefix) == null &&
            SmuPowerEvidence.FromPrefix(version, prefix.AsSpan(1)) == null &&
            SmuPowerEvidence.FromPrefix(version, [.. prefix, 0]) == null,
            "Restrict arithmetic to the exact single-CCD prefix");

        var empty = Read();
        check(empty.Cells.All(c => c.Value == null && c.Reason != null) &&
            empty.D3MinusSum == null && empty.D7MinusSum == null && empty.D26Minus277 == null &&
            empty.D9Minus50 == null && empty.D58Equals59Bits == null &&
            empty.Rails.All(r => r.EqualBits == null && r.EstimatedVI == null),
            "Empty groups cannot imply agreement or a measured zero");

        int[] indices = [20, 21, 22, 23, 24, 25, 26, 51, 56, 61, 277];
        float[] values = [18, 9, 6, 3, 1, 0, 35, 18, 10, 6, 34];
        Array.Fill(prefix, float.NaN);
        for (int i = 0; i < indices.Length; i++) prefix[indices[i]] = values[i];
        prefix[3] = 38;
        prefix[7] = 0;
        prefix[9] = 13;
        prefix[49] = 1.5f;
        prefix[50] = 12;
        prefix[54] = 1;
        prefix[55] = 8;
        prefix[58] = prefix[59] = 1.25f;
        prefix[60] = 5;
        var sample = Read();
        check(sample.Power.IsComplete() && sample.Cells.Select(c => c.Index).SequenceEqual(indices) &&
            sample.Cells.All(c => c.Value == prefix[c.Index] && c.Reason == null &&
                c.RawBits == BitConverter.SingleToUInt32Bits(prefix[c.Index])),
            "Capture just the diagnostic words in addition to the original candidates");
        check(sample.Sum20To25 == 37 && sample.D3MinusSum == 1 && sample.D7MinusSum == -37 &&
            sample.D3Minus26 == 3 && sample.D7Minus26 == -35 && sample.D3Minus277 == 4 &&
            sample.D7Minus277 == -34 && sample.D26Minus277 == 1 && sample.D9Minus50 == 1 &&
            sample.D58Equals59Bits == true, "Compare both candidates with complete sums and individual words");
        check(sample.Rails.SequenceEqual([
            new SmuPowerEvidence.RailComparison("VDD", 20, 51, true, 18, 0, 0),
            new SmuPowerEvidence.RailComparison("SOC", 21, 56, false, 8, 1, 2),
            new SmuPowerEvidence.RailComparison("MISC", 22, 61, true, 6.25, -0.25, -0.25)]),
            "Calculate same-table estimates from measured voltage candidates, keeping both residuals");

        prefix[20] = -0f;
        prefix[51] = 0;
        prefix[58] = float.BitIncrement(prefix[59]);
        prefix[55] = float.NaN;
        prefix[23] = BitConverter.UInt32BitsToSingle(0xFFC12345);
        prefix[26] = float.Epsilon;
        prefix[56] = float.PositiveInfinity;
        prefix[61] = -1;
        prefix[277] = 2001;
        var mixed = Read();
        check(mixed.Rails[0].EqualBits == false && mixed.Rails[0].ComponentMinusVI == -18 &&
            mixed.D58Equals59Bits == false && sample.D58Equals59Bits == true && sample.Sum20To25 == 37,
            "Preserve isolated signed zero and compare exact bits without mutating prior evidence");
        check(mixed.Cells.Where(c => c.Value == null).Select(c => c.Index).SequenceEqual([23, 26, 56, 61, 277]) &&
            mixed.Cells.All(c => (c.Value == null) == (c.Reason != null)) && mixed.Sum20To25 == null &&
            mixed.D3MinusSum == null && mixed.D7MinusSum == null && mixed.D26Minus277 == null &&
            mixed.Rails[1].EstimatedVI == null && mixed.Rails[1].ComponentMinusVI == null &&
            mixed.Rails[2].EqualBits == null && mixed.Rails[2].MirrorMinusVI == null &&
            mixed.Rails[2].ComponentMinusVI == -0.25, "Isolate invalid words without producing partial sums");
        var json = JsonSerializer.SerializeToElement(mixed);
        check(json.GetProperty("Cells")[3].GetProperty("RawBits").GetUInt32() == 0xFFC12345 &&
            json.GetProperty("Scope").GetString()!.Contains("同源推算") &&
            json.GetProperty("Sum20To25").ValueKind == JsonValueKind.Null,
            "Export the same-source qualification, missing result and original NaN payload");

        foreach (int index in indices) prefix[index] = index is 20 or 26 or 51 ? -0f : 0;
        var sparse = Read();
        check(sparse.Cells.All(c => c.Reason != null) && sparse.D3MinusSum == null &&
            sparse.D7Minus26 == null && sparse.Rails[0].EqualBits == null && sparse.Rails[0].EstimatedVI == 18,
            "Detect signed zero groups independently of nonempty primary candidates");
    }
}
