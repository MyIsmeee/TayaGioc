namespace TayaGioc.Core;

/// <summary>AMD firmware Current fields, not a continuous UMC measurement.</summary>
public sealed record DdrFirmware(int? MclkMHz, int? FclkMHz, int? UclkDiv1Code,
    IReadOnlyDictionary<string, int> Timings, IReadOnlyDictionary<string, int> RttCodes,
    IReadOnlyList<DdrExpo> Expo, string Note)
{
    public int? DataRateMTs => MclkMHz * 2;

    public static DdrFirmware Missing(string reason) =>
        new(null, null, null, new Dictionary<string, int>(), new Dictionary<string, int>(), [], reason);

    public static int? Discrete(int expected, int id, int value, int length, int[] choices)
    {
        if (id != expected || length is < 1 or > 100 || length > choices.Length ||
            !choices.AsSpan(0, length).Contains(value)) return null;
        return id switch
        {
            131073 or 131125 when value is > 0 and <= 20000 => value,
            131140 when value is 0 or 1 => value,
            _ => null
        };
    }

    public static int? Linear(int expected, int id, int current, int min, int max, int step, bool rawCode)
    {
        if (expected != id || min < 0 || current < min || current > max || current > 65534 ||
            step <= 0 || (current - min) % step != 0 || (!rawCode && current == 0)) return null;
        return current;
    }
}

/// <summary>RMP metadata is separate from the CRC-covered EXPO block. Check they agree.</summary>
public sealed record DdrExpo(int ClockMHz, int Cas, Ddr5Profile Profile)
{
    public static DdrExpo? Read(ReadOnlySpan<byte> block, int index, int clockMHz, int cas)
    {
        if (clockMHz is < 1 or > 20000 || cas is < 1 or > 255 ||
            Ddr5Spd.ReadExpo(block, index) is not { AaNs: decimal aa } profile) return null;
        // The stored clock period is quantized to whole picoseconds. A tAA may fall
        // just below the selected CAS interval, but not an entire cycle away.
        if (Math.Abs(1_000_000m / clockMHz - profile.ClockPeriodPs) > 1m ||
            Math.Abs(aa * clockMHz / 1000m - cas) >= 1m) return null;
        return new(clockMHz, cas, profile);
    }
}
