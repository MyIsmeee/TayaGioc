using System.Runtime.InteropServices;

namespace TayaGioc.Core;

/// <summary>Offline arithmetic on a single PM prefix. No independent readings or sensor identities.</summary>
public sealed record SmuPowerEvidence
{
    public sealed record Word(int Index, uint RawBits, float? Value, string? Reason);
    public sealed record RailComparison(string Rail, int ComponentIndex, int MirrorIndex, bool? EqualBits,
        double? EstimatedVI, double? ComponentMinusVI, double? MirrorMinusVI);

    public string Scope => "同一 PM 表内的候选对照。测量电压候选 × 电流候选仅为同源推算，不能确认轨道、单位或实际功率。";
    public SmuPower Power { get; }
    public IReadOnlyList<Word> Cells { get; }
    public double? Sum20To25 { get; }
    public double? D3MinusSum { get; }
    public double? D7MinusSum { get; }
    public double? D3Minus26 { get; }
    public double? D7Minus26 { get; }
    public double? D3Minus277 { get; }
    public double? D7Minus277 { get; }
    public double? D26Minus277 { get; }
    public double? D9Minus50 { get; }
    public bool? D58Equals59Bits { get; }
    public IReadOnlyList<RailComparison> Rails { get; }

    public static SmuPowerEvidence? FromPrefix(uint version, ReadOnlySpan<float> prefix) =>
        SmuPower.Decode(version, prefix) is { } power ? new(power, MemoryMarshal.Cast<float, uint>(prefix)) : null;

    // Screen each comparison group separately, keeping a single zero and its sign bit.
    private static readonly int[][] Groups = [[20, 21, 22, 23, 24, 25], [26, 277], [51, 56, 61]];

    private SmuPowerEvidence(SmuPower power, ReadOnlySpan<uint> raw)
    {
        Power = power;
        var values = power.Cells.ToDictionary(c => c.Index, c => (double?)c.Value);
        List<Word> cells = [];
        foreach (var group in Groups)
        {
            bool empty = true;
            foreach (int index in group) empty &= (raw[index] & 0x7FFF_FFFFu) == 0;
            foreach (int index in group)
            {
                float value = BitConverter.UInt32BitsToSingle(raw[index]);
                string? reason = empty ? "同组字段全为零，无法确认" :
                    !float.IsFinite(value) ? "非有限值" :
                    float.IsSubnormal(value) ? "非正规浮点数" :
                    value is < 0 or > 2000 ? "候选值超出范围" : null;
                var word = new Word(index, raw[index], reason == null ? value : null, reason);
                cells.Add(word);
                values.Add(index, word.Value);
            }
        }
        cells.Sort((a, b) => a.Index.CompareTo(b.Index));
        Cells = cells.AsReadOnly();

        // Lifted arithmetic propagates missing operands instead of summing a partial group.
        Sum20To25 = values[20] + values[21] + values[22] + values[23] + values[24] + values[25];
        D3MinusSum = values[3] - Sum20To25;
        D7MinusSum = values[7] - Sum20To25;
        D3Minus26 = values[3] - values[26];
        D7Minus26 = values[7] - values[26];
        D3Minus277 = values[3] - values[277];
        D7Minus277 = values[7] - values[277];
        D26Minus277 = values[26] - values[277];
        D9Minus50 = values[9] - values[50];
        D58Equals59Bits = values[58] != null && values[59] != null ? raw[58] == raw[59] : null;

        string[] names = ["VDD", "SOC", "MISC"];
        List<RailComparison> rails = [];
        for (int i = 0; i < names.Length; i++)
        {
            int component = 20 + i, mirror = 51 + i * 5;
            double? estimate = values[mirror - 2] * values[mirror - 1];
            bool? equal = values[component] != null && values[mirror] != null
                ? raw[component] == raw[mirror] : null;
            rails.Add(new(names[i], component, mirror, equal, estimate,
                values[component] - estimate, values[mirror] - estimate));
        }
        Rails = rails.AsReadOnly();
    }
}
