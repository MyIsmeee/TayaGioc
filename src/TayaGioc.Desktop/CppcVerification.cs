using System.IO;
using System.Text.Json;
using System.Windows;
using TayaGioc.Core;

namespace TayaGioc.Desktop;

public partial class MainWindow
{
    // Exercise the worker's serialization format and the narrow layout without
    // starting a live session or assigning synthetic values to _platform.
    internal void VerifyCppcCards(Action<FrameworkElement, string> draw)
    {
        if (!_verifying || !NoLiveData) throw new InvalidOperationException();
        const string name = "AMD Ryzen 5 9600X";
        var map = Enumerable.Range(0, 6).Select(i => new CpuCoreMap(0, i * 2, [i * 2, i * 2 + 1],
            [(uint)(256 + 2 * i), (uint)(257 + 2 * i)], i, 0)).ToArray();
        var details = new CpuDetails(new("AuthenticAMD", 0x1a, 0x44, 0), [], [], map);
        var cap1 = map.SelectMany(c => c.Apic).ToDictionary(id => id, _ => 0xBC804010UL);
        var cap2 = cap1.Keys.ToDictionary(id => id, id => (ulong?)(id % 2 == 0 ? 188 : 166));
        cap2[257] = null;
        var fixture = new PlatformSnapshot(DateTimeOffset.UnixEpoch, null, null, null, cap1, cap2, [], "", "");
        void Check(string label, int valid)
        {
            var wire = JsonSerializer.Serialize(CpuSensors.Missing("") with { Platform = fixture });
            var snapshot = JsonSerializer.Deserialize<CpuSensors>(wire)?.Platform ?? throw new InvalidDataException();
            var caps = CppcCapabilities.Map(details, name, snapshot.ByApic);
            var maxima = CppcLimits.Map(details, name, snapshot.ByApic, snapshot.Cap2ByApic);
            if (caps.Count != 6 || maxima.Count != 6 || maxima.Values.SelectMany(v => v).Count(t => t.Maximum.HasValue) != valid)
                throw new InvalidDataException("CAP2 fixture changed during worker serialization.");
            var card = PlatformCard(details, snapshot, Caption("模拟数据    ·    离线布局检查"), [], caps, maxima);
            draw(card, label);
        }
        Check("sample-cap2-mixed", 11);
        foreach (var apic in cap1.Keys) cap2[apic] = 0;
        Check("sample-cap2-empty", 0);
    }
}
