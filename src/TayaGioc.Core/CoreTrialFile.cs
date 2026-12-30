using System.Text.Json;
using System.Text.Json.Serialization;

namespace TayaGioc.Core;

/// <summary>One complete, offline 9600X single-worker experiment. No executable input or nested paths.</summary>
public sealed record CoreTrialFile(CoreTrial Trial, string Sha256)
{
    private static readonly JsonSerializerOptions Required = new()
    {
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        MaxDepth = 16
    };

    // Each pass visits both hardware threads, with a different starting point and order.
    private static ReadOnlySpan<byte> Order =>
    [
        0, 6, 2, 8, 4, 10, 1, 7, 3, 9, 5, 11,
        9, 3, 11, 5, 7, 1, 8, 2, 10, 4, 6, 0,
        4, 10, 0, 6, 2, 8, 5, 11, 1, 7, 3, 9
    ];

    // Index is a position in the plan, including LPs skipped after qualification.
    public static int LogicalAt(int index) => index is >= 0 and < 60
        ? Order[index % Order.Length] : throw new ArgumentOutOfRangeException(nameof(index));

    public static CoreTrialFile Open(string path)
    {
        var (json, hash) = PowerReference.Read(path, 2 * 1024 * 1024);
        try
        {
            var trial = JsonSerializer.Deserialize<CoreTrial>(json, Required)
                ?? throw new InvalidDataException("缺少单核实验记录。");
            Validate(trial);
            return new(trial, hash);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("请检查单核实验的字段、类型、重复键和必需原码。", ex);
        }
    }

    public static void Validate(CoreTrial trial)
    {
        if (trial is not { SchemaVersion: 1 or 2 or 3 or 4, Workload: "Integer-LCG-v1 1 worker",
            TickFrequency: >= 1000 and <= 10_000_000_000, Pulses.Length: >= 24 and <= 60 } ||
            trial.SchemaVersion < 4 && trial.Pulses.Length != 36)
            throw new InvalidDataException("需要同一会话的完整单线程整数实验记录。");
        CoreMapping.ValidateIdentity(trial);
        long hz = trial.TickFrequency;
        long last = 0, previousRequest = 0, sequence = 0;
        Guid? session = null;
        void Next(long tick)
        {
            if (tick < last) throw new InvalidDataException("单核实验的主机时标逆序或时段重叠。");
            last = tick;
        }
        void CheckSpan(long start, long end, int minMs, int maxMs)
        {
            if (end < start || (Int128)(end - start) * 1000 < minMs * hz ||
                (Int128)(end - start) * 1000 > maxMs * hz)
                throw new InvalidDataException("单核实验的采样或工作时长超出计划。");
        }
        void Frame(EmiFrame frame)
        {
            EmiEnergy.Validate(frame);
            session ??= frame.SessionId;
            if (frame.SessionId != session || frame.Frequency != hz || frame.Sequence != ++sequence ||
                frame.Readings.Length > 32 || frame.Readings.Any(r => r.Name.Length > 128))
                throw new InvalidDataException("EMI 会话、序号、时钟或通道不符合单核实验约定。");
            // A device with no metadata has no host measurement window.
            var timed = frame.Readings.Where(r => r.Name.Length != 0).DistinctBy(r => r.Device)
                .OrderBy(r => r.StartQpc).ThenBy(r => r.EndQpc).ToArray();
            if (timed.Length == 0) return;
            foreach (var r in timed)
            {
                Next(r.StartQpc);
                Next(r.EndQpc);
            }
            CheckSpan(timed[0].StartQpc, last, 0, 100);
        }
        void Copy(CoreCopy copy, bool anchor = false)
        {
            Next(copy.Start);
            Next(copy.End);
            CheckSpan(copy.Start, copy.End, 0, 100);
            if (previousRequest != 0) CheckSpan(previousRequest, copy.Start, 1000, anchor ? 600000 : 5000);
            previousRequest = copy.End;
        }
        void Temperature(CoreThermal value)
        {
            if (value is not { Celsius: >= 10 and < 85 })
                throw new InvalidDataException("单核实验的温度保护记录缺失或越界。");
            Next(value.Tick);
        }
        static bool Counters(ProcessorTime[]? times) => times?.Length == 12 &&
            times.All(t => t is { Idle: >= 0, User: >= 0, Kernel: >= 0 } && t.Kernel >= t.Idle);

        void Boundary(CoreBoundary b)
        {
            if (!Counters(b.Processors) || b.Kernel < 0 || b.User < 0)
                throw new InvalidDataException("需要十二个逻辑处理器和工作线程的完整计时原码。");
            Next(b.Start);
            Next(b.AperfTick);
            Next(b.End);
            CheckSpan(b.Start, b.End, 0, 100);
        }
        bool adaptive = trial.SchemaVersion == 4;
        int[] counts = new int[12];
        int cursor = 0;
        void SkipQualified()
        {
            while (cursor < 60 && counts[LogicalAt(cursor)] == 2) cursor++;
        }
        foreach (var p in trial.Pulses)
        {
            if (adaptive) SkipQualified();
            if (cursor >= 60 || p.Round != cursor / 12 || p.Logical != LogicalAt(cursor) || p.Iterations is <= 0 or > 20_000_000_000 ||
                p.Iterations % 16384 != 0 || PowerPhaseFile.Advance(1, p.Iterations) != p.Checksum)
                throw new InvalidDataException("请核对组序、逻辑处理器、工作量与整数末值。");

            cursor++;
            if ((trial.SchemaVersion >= 2) != (p.IdleWindow != null) ||
                (trial.SchemaVersion >= 3) != (p.Preparation != null) || adaptive != (p.Background != null))
                throw new InvalidDataException("前窗计时或独立 PM 起点与单核实验版本不符。");
            if (p.Preparation is { } prep)
            {
                Next(prep.WaitStart);
                if (prep.SkippedWindows is < 0 or > 10 || adaptive && prep.SkippedWindows > 9)
                    throw new InvalidDataException("空闲候选窗数量超出计划。");
                Copy(prep.Anchor, true);
                CheckSpan(prep.WaitStart, prep.Anchor.Start, (prep.SkippedWindows + 1) * 1000, 600000);
                CheckSpan(prep.Anchor.End, p.IdleWindow!.Start, 0, 150);
                sequence += prep.SkippedWindows;
            }
            if (p.IdleWindow != null) Next(p.IdleWindow.Start);
            Frame(p.Idle);
            if (p.Idle.Readings.Any(r => r.Name.Length != 0)) CheckSpan(last, p.Low.Start, 1000, 1500);
            if (p.IdleWindow is { } idle)
            {
                if (!Counters(idle.Before) || !Counters(idle.After))
                    throw new InvalidDataException("工作前的逐 LP 时间计数不完整。");
                CheckSpan(idle.Start, last, 0, 150);
                Next(idle.End);
                CheckSpan(idle.Start, idle.End, 1000, 1650);
                CheckSpan(idle.End, p.Low.Start, 0, 150);
            }
            if (p.Preparation != null) Temperature(p.Preparation.Before);
            Copy(p.Low);
            Frame(p.Before);
            Boundary(p.Begin);
            Next(p.Start);
            CheckSpan(p.Low.End, p.Start, 0, 150);
            CheckSpan(p.Begin.End, p.Start, 0, 10);
            Copy(p.High);
            CheckSpan(p.Start, p.High.Start, 1000, 1199);
            Next(p.Stop);
            CheckSpan(p.Start, p.Stop, 1200, 1250);
            Boundary(p.Finish);
            CheckSpan(p.Stop, p.Finish.Start, 0, 10);
            Frame(p.After);
            CheckSpan(p.Stop, last, 0, 150);
            if (p.Preparation != null)
            {
                Temperature(p.Preparation.After);
                CheckSpan(p.Stop, last, 0, 250);
                CheckSpan(trial.Pulses[0].Preparation!.WaitStart, last, 0, adaptive ? 900000 : 600000);
            }
            if (adaptive)
            {
                // Up to 12 processors in 100 ns units, with the same 5% accounting tolerance.
                if (p.Background!.Length > 5 || p.Background.Any(x =>
                    x is not { Name.Length: > 0 and <= 256, Observer: false, Before100ns: >= 0 } ||
                    x.Name.Any(char.IsControl) || x.Start < p.IdleWindow!.End || x.Start > p.Start ||
                    x.End < p.Stop || x.End > p.Preparation!.After.Tick || x.After100ns <= x.Before100ns ||
                    (Int128)(x.After100ns - x.Before100ns) * hz * 100 > (Int128)(x.End - x.Start) * 12 * 10_000_000 * 105))
                    throw new InvalidDataException("后台进程记录未包围工作时段或计时无效。");
                int partner = trial.Initial.Single(c => c.Logical.Contains(p.Logical)).Logical.Single(n => n != p.Logical);
                if (CoreQuality.Qualifies(p, partner, hz)) counts[p.Logical]++;
            }
        }
        if (adaptive)
        {
            SkipQualified();
            if (cursor != 60) throw new InvalidDataException("缺少尚未取得两次合格测量的计划段。");
        }
    }
}
