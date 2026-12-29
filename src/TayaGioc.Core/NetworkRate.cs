namespace TayaGioc.Core;

public readonly record struct NetworkCounter(long Received, long Sent, long TimestampMs)
{
    public (double? Receive, double? Send) RateSince(NetworkCounter? previous)
    {
        if (previous is not { } last || last.Received < 0 || last.Sent < 0 ||
            TimestampMs <= last.TimestampMs || TimestampMs - last.TimestampMs > 10000 ||
            Received < last.Received || Sent < last.Sent)
            return default;
        double scale = 1000.0 / (TimestampMs - last.TimestampMs) / 1024;
        return ((Received - last.Received) * scale, (Sent - last.Sent) * scale);
    }
}
