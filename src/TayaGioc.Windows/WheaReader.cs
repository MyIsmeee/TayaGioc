using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Security;
using TayaGioc.Core;

namespace TayaGioc.Windows;

/// <summary>Read local Windows System events on a worker thread. No writes, remote sessions or rendered messages.</summary>
public static class WheaReader
{
    private const string Log = "System";
    private const string Provider = "Microsoft-Windows-WHEA-Logger";

    public static WheaReport Read(int days)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(days);
        var end = DateTimeOffset.Now;
        var start = end.AddDays(-days);
        try
        {
            using var config = new EventLogConfiguration(Log);
            using var firstReader = new EventLogReader(Log, PathType.LogName) { BatchSize = 1 };
            using var first = firstReader.ReadEvent();
            DateTimeOffset? earliest = first?.TimeCreated;
            return WheaReport.FromNewest(days, end, earliest, ReadNewest(start, end), config.IsEnabled);
        }
        catch (Exception e) when (e is UnauthorizedAccessException or SecurityException)
        {
            return new(days, end, [], false, false, "当前账户无权读取系统日志，无法判断 WHEA 事件数量。");
        }
        catch (EventLogException)
        {
            return new(days, end, [], false, false, "系统日志不可用或读取中断，请稍后重试。");
        }
    }

    private static IEnumerable<WheaEntry> ReadNewest(DateTimeOffset start, DateTimeOffset end)
    {
        string from = start.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);
        string to = end.UtcDateTime.ToString("O", CultureInfo.InvariantCulture);
        var query = new EventLogQuery(Log, PathType.LogName,
            $"*[System[Provider[@Name='{Provider}'] and TimeCreated[@SystemTime >= '{from}' and @SystemTime <= '{to}']]]")
        {
            ReverseDirection = true
        };
        using var reader = new EventLogReader(query);
        using var selector = new EventLogPropertySelector(["Event/EventData/Data[@Name='ApicId']"]);
        while (true)
        {
            using var record = reader.ReadEvent();
            if (record is null) yield break;
            if (record.TimeCreated is not DateTime time) continue;
            string apic = "";
            if (record is EventLogRecord item)
            {
                try
                {
                    var id = item.GetPropertyValues(selector).FirstOrDefault();
                    apic = WheaEntry.NormalizeApicId(Convert.ToString(id, CultureInfo.InvariantCulture));
                }
                catch (EventLogException) { /* The identifier is optional. Keep the event. */ }
            }
            yield return new(time, record.Id, record.Level, apic);
        }
    }
}
