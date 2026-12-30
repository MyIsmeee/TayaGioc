using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using LibreHardwareMonitor.PawnIo;
using TayaGioc.Core;

namespace TayaGioc.Desktop;

// Only called by PlatformReader under the worker lease and Access_PCI.
// LHM 0.9.6 embeds PawnIO.Modules 0.2.2 but does not wrap its RSMU getters.
// Borrow the already-loaded module. Never open a second driver or load a file.
internal static class ConfigurationReader
{
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_pawnIO")]
    private static extern ref PawnIo Module(RyzenSmu smu);

    private const string ModuleHash = "0CF0FE1296C5C38F4BEE0F96352B35F14D32AB97CB58FD17600646D98507D8AA";

    internal static (SmuConfiguration? Data, string Note) Read(RyzenSmu smu, string name, CpuDetails details,
        uint? firmware, uint table, SmuLayout layout)
    {
        if (!SmuConfiguration.Supports(name, details, firmware, table, layout))
            return (null, "处理器步进、固件版本或核心拓扑未核对，跳过 CO 与 PBO 查询。");
        try
        {
            using var resource = typeof(RyzenSmu).Assembly.GetManifestResourceStream(
                "LibreHardwareMonitor.Resources.PawnIo.RyzenSMU.bin");
            if (resource == null || Convert.ToHexString(SHA256.HashData(resource)) != ModuleHash)
                return (null, "未识别的 RyzenSMU 模块，已跳过配置查询。");
            var module = Module(smu);
            if (!module.IsLoaded || smu.GetCodeName() != 17)
                return (null, "PawnIO 未确认 Granite Ridge，已跳过配置查询。");

            // Fixed RSMU getters only. The CPU worker accepts no operands.
            // ZenStates-Core 66af5ae, Zen5Settings / Zen4Settings. CCD0 only.
            SmuReply Query(Getter getter, int slot = 0)
            {
                long[] output = new long[6];
                int hr = module.ExecuteHr("ioctl_send_smu_command", [(byte)getter, slot << 20, 0, 0, 0, 0, 0],
                    7, output, 6, out uint count);
                return SmuReply.From(hr, count, output[0]);
            }

            var offsets = layout.ActiveSlots.Select(slot => new SlotMargin(slot, Query(Getter.Margin, slot))).ToArray();
            return (new(offsets, Query(Getter.FusedPpt), Query(Getter.FusedTdc), Query(Getter.FusedEdc),
                Query(Getter.Scalar), Query(Getter.Boost)), "");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return (null, "无法通过已加载的 RyzenSMU 模块读取配置。");
        }
    }

    private enum Getter : byte
    {
        Margin = 0xD5, FusedPpt = 0xD9, FusedTdc = 0xDB, FusedEdc = 0xDC, Scalar = 0x6D, Boost = 0x6E
    }
}
