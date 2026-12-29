using System.Runtime.InteropServices;
using System.Text.Json.Serialization;

namespace TayaGioc.Core;

/// <summary>One candidate PM field. Range checks only screen for invalid data.</summary>
public sealed record SmuPowerCell(int Index, [property: JsonRequired] uint RawBits)
{
    internal bool EmptyGroup { get; init; }
    public float? Value => Reason == null ? BitConverter.UInt32BitsToSingle(RawBits) : null;

    // References describe competing interpretations of the same PM copy.
    public string Mapping => Index switch
    {
        2 or 8 or 9 or 63 => "SMUDebugTool / Argus",
        3 => "Argus",
        7 or 64 => "SMUDebugTool",
        48 or 49 or 50 or 52 or 53 or 54 or 55 or 57 or 58 or 59 or 60 or 62 => "ZenStates-Core",
        _ => ""
    };

    public string Candidate => Index switch
    {
        2 => "PPT 上限 (W)", 3 or 7 => "PPT 当前 (W)",
        8 => "TDC 上限 (A)", 9 => "TDC 当前 (A)",
        63 => "EDC 上限 (A)", 64 => "EDC 当前 (A)",
        48 or 53 or 58 => $"{Rail} 请求电压 (V)",
        49 or 54 or 59 => $"{Rail} 测量电压 (V)",
        50 or 55 or 60 => $"{Rail} 电流 (A)",
        52 or 57 or 62 => $"{Rail} VRM 温度 (°C)",
        _ => ""
    };

    private string Rail => Index < 53 ? "VDD" : Index < 58 ? "SOC" : "MISC";

    public string? Reason
    {
        get
        {
            if (EmptyGroup) return "同组字段全为零，无法确认";
            float value = BitConverter.UInt32BitsToSingle(RawBits);
            if (!float.IsFinite(value)) return "非有限值";
            if (float.IsSubnormal(value)) return "非正规浮点数";
            return Index switch
            {
                2 or 8 or 63 => value is >= 1 and <= 2000 ? null : "上限超出范围",
                3 or 7 => value is >= 0 and <= 2000 ? null : "功耗超出范围",
                9 or 64 or 50 or 55 or 60 => value is >= 0 and <= 2000 ? null : "电流超出范围",
                48 or 49 or 53 or 54 or 58 or 59 => value is >= 0.1f and <= 2.5f ? null : "电压超出范围",
                52 or 57 or 62 when value == 0 => "温度为零，无法确认",
                52 or 57 or 62 => value is >= -50 and <= 200 ? null : "温度超出范围",
                _ => "未知 PM 字段"
            };
        }
    }
}

/// <summary>Selected raw words from a single, previously validated SMU layout.</summary>
public sealed record SmuPower
{
    public IReadOnlyList<SmuPowerCell> Cells { get; }

    // Keep both competing PPT candidates. Each rail has request, measurement,
    // current and VRM temperature, in VDD, SOC, MISC order.
    private static ReadOnlySpan<int> Indices =>
        [2, 3, 7, 8, 9, 63, 64, 48, 49, 50, 52, 53, 54, 55, 57, 58, 59, 60, 62];

    public SmuPower(IReadOnlyList<SmuPowerCell> cells)
    {
        SmuPowerCell[] copy = cells is null ? [] : [.. cells];
        Cells = Array.AsReadOnly(copy);
        if (!IsComplete()) return;

        // Recompute on receipt as well. A zero current can be meaningful,
        // but a wholly empty limit group or rail supplies no such evidence.
        ReadOnlySpan<int> sizes = [3, 2, 2, 4, 4, 4];
        int start = 0;
        foreach (int count in sizes)
        {
            var group = copy.AsSpan(start, count);
            bool empty = true;
            foreach (var cell in group) empty &= (cell.RawBits & 0x7FFF_FFFFu) == 0;
            foreach (ref var cell in group)
                if (cell.EmptyGroup != empty) cell = cell with { EmptyGroup = empty };
            start += count;
        }
    }

    public static SmuPower? Decode(uint tableVersion, ReadOnlySpan<float> prefix)
    {
        if (tableVersion != SmuLayout.TableVersion || prefix.Length != SmuLayout.PrefixBytes / sizeof(float))
            return null;
        var raw = MemoryMarshal.Cast<float, uint>(prefix);
        var cells = new SmuPowerCell[Indices.Length];
        for (int i = 0; i < cells.Length; i++)
            cells[i] = new(Indices[i], raw[Indices[i]]);
        return new(cells);
    }

    // Structural check only. Every candidate may still be missing.
    public bool IsComplete()
    {
        if (Cells.Count != Indices.Length) return false;
        for (int i = 0; i < Cells.Count; i++)
            if (Cells[i]?.Index != Indices[i]) return false;
        return true;
    }
}
