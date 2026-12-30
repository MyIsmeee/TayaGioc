namespace TayaGioc.Core;

/// <summary>One offline probe in source order. The joint comparison never filters the timeline.</summary>
public sealed class PowerExperiment
{
    public PowerProbeFile Probe { get; }
    public int SchemaVersion => Frames[0].Source.Split == null ? 1 : 2;
    public IReadOnlyList<PowerExperimentFrame> Frames { get; }
    public int CommonFrames => Frames.Count - Excluded;
    public int Excluded => Frames.Count(f => f.IsExcluded);
    public int Exceptions => Frames.Count(f => f.IsException);
    public int OppositeSigns => Frames.Count(f => f.OppositeSigns);
    public int ZeroCloser => Frames.Count(f => f.ZeroCloser);
    public int Ties => Frames.Count(f => f.Tie);
    public int ResidualExceedsBound => Frames.Count(f => f.ResidualExceedsBound);

    public static PowerExperiment Open(string path) => Analyze(PowerProbeFile.Open(path));

    /// <summary>Project a decoded PowerProbeFile. Open and Parse perform the raw input validation.</summary>
    public static PowerExperiment Analyze(PowerProbeFile probe) => new(probe);

    private PowerExperiment(PowerProbeFile probe)
    {
        Probe = probe;
        if (probe.Frames.Count != PowerProbeSeries.Limit || probe.TickFrequency <= 0)
            throw new InvalidDataException("需要完整的 16 帧供电实验和有效的计时频率。");
        var rows = new PowerExperimentFrame[probe.Frames.Count];
        foreach (var (index, frame) in probe.Frames.Index())
        {
            if (frame.Index != index || frame.Evidence == null || frame.Reason != null ||
                (frame.Split == null) != (probe.Frames[0].Split == null))
                throw new InvalidDataException($"第 {index + 1} 帧不完整、索引或分窗版本不符。");
            rows[index] = new(probe, frame);
        }
        Frames = Array.AsReadOnly(rows);
    }
}

public sealed class PowerExperimentFrame
{
    private readonly PowerJointAnalysis.Row _joint;
    private readonly PowerExceptions.Verdict? _verdict;
    public PowerProbeFrame Source { get; }
    public int Index => Source.Index;
    public DateTimeOffset PmStart => Source.PmStart;
    public double RequestMs { get; }
    public double? BracketWatts => Source.Energy.AverageWatts;
    public double? BeforeWatts => Source.Split?.BeforeRequest.AverageWatts;
    public double? AfterWatts => Source.Split?.AfterRequest.AverageWatts;
    public double? IntervalMs { get; }
    public double? IntervalWatts { get; }
    public string? IntervalReason { get; }
    public double? D3 { get; }
    public double? D26 { get; }
    public double? D277 { get; }
    public double? D64 { get; }
    public string? D64Reason { get; }

    public double? D3Minus26 => _joint.D3Minus26;
    public double? D277Minus26 => _joint.D277Minus26;
    public double? D9Minus50 => _joint.D9Minus50;
    public double? Estimate49 => _joint.Estimate49;
    public double? Estimate48 => _joint.Estimate48;
    public double? D3Residual49 => _joint.D3Residual49;
    public double? D3Residual48 => _joint.D3Residual48;
    public double? D277Residual49 => _joint.D277Residual49;
    public double? D277Residual48 => _joint.D277Residual48;

    public IReadOnlyList<string> ExcludedReasons { get; }
    public bool IsExcluded => _verdict == null;
    public bool IsException => OppositeSigns || ZeroCloser;
    public bool OppositeSigns => _verdict?.OppositeSigns == true;
    public double? ExcessAbsoluteError => _verdict?.ExcessAbsoluteError;
    public bool ZeroCloser => ExcessAbsoluteError > 0;
    public bool Tie => ExcessAbsoluteError == 0;
    public double? ResidualRoundingBound => _verdict?.ResidualRoundingBound;
    public double? ExcessErrorRoundingBound => _verdict?.ExcessErrorRoundingBound;
    public bool ResidualExceedsBound => _verdict?.ResidualExceedsBound == true;
    public bool ComparisonExceedsBound => _verdict?.ComparisonExceedsBound == true;

    internal PowerExperimentFrame(PowerProbeFile probe, PowerProbeFrame frame)
    {
        Source = frame;
        RequestMs = (frame.PmEndTick - frame.PmStartTick) * 1000d / probe.TickFrequency;
        if (frame.Split == null) IntervalReason = "版本 1 没有分窗计数";
        else if (Index == 0) IntervalReason = "首帧没有上一请求";
        else
        {
            var (ms, energy) = PowerRequestIntervals.Measure(probe, Index);
            IntervalMs = ms;
            IntervalWatts = energy.AverageWatts;
            IntervalReason = energy.Reason;
        }

        var evidence = frame.Evidence!;
        D3 = evidence.Power.Cells.Single(c => c.Index == 3).Value;
        D26 = evidence.Cells.Single(c => c.Index == 26).Value;
        D277 = evidence.Cells.Single(c => c.Index == 277).Value;
        var peak = evidence.Power.Cells.Single(c => c.Index == 64);
        D64 = peak.Value;
        D64Reason = peak.Reason;
        _joint = PowerJointAnalysis.Read(evidence, Index);
        ExcludedReasons = Array.AsReadOnly(_joint.ExcludedReasons);
        _verdict = PowerExceptions.Classify(evidence, _joint);
    }
}
