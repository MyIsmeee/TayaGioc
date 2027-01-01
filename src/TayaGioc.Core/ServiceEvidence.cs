using System.Buffers.Binary;

namespace TayaGioc.Core;

// The registry configuration and the last state reported to the SCM are
// independent observations. Trigger counts include start and stop triggers.
public sealed record ServiceEvidence(string Rule, string Name, DwordEvidence Start, DwordEvidence Delayed,
    DwordEvidence State, DwordEvidence Triggers, DwordEvidence ManagerDelay)
{
    public string StartLabel => Start.Value switch
    {
        0 => "引导驱动", 1 => "系统驱动", 2 => "自动", 3 => "手动", 4 => "禁用",
        null => Start.Label, _ => "未识别"
    };

    public string DelayedLabel => Delayed.Value switch
    {
        null => Delayed.Label,
        0 => "未设置延迟", 1 when Start.Value == 2 => "延迟自动启动",
        1 when Start.Value is 3 or 4 => "标志不适用",
        1 => "标志已设，启动类型待核对", _ => "未识别"
    };

    public string StateLabel => State.Value switch
    {
        1 => "已停止", 2 => "正在启动", 3 => "正在停止", 4 => "运行中",
        5 => "正在继续", 6 => "正在暂停", 7 => "已暂停", null => State.Label, _ => "未识别"
    };

    public bool DelayMismatch => Delayed.Value is 0 or 1 && ManagerDelay.Value is 0 or 1 &&
        Delayed.Value != ManagerDelay.Value;
    public string ManagerDelayLabel => ManagerDelay.Value switch
    {
        null => ManagerDelay.Label,
        _ when DelayMismatch => "两处不一致",
        _ when Start.Value is 3 or 4 => "不适用",
        0 => "未设延迟", 1 => "已设延迟", _ => "未识别"
    };
    public string TriggerLabel => Triggers.Value is uint count ? $"{count} 个" : Triggers.Label;
    public bool Transitional => State.Value is 2 or 3 or 5 or 6;
    public bool Pending => Start.Value is not (2 or 3 or 4) || State.Value is not (1 or 4 or 7) ||
        Triggers.Value == null || ManagerDelay.Value is not (0 or 1) || DelayMismatch ||
        Start.Value == 4 && State.Value != 1 ||
        Delayed.Value is not (0 or 1) && Delayed.Reason != "值不存在";

    public string[] Describe()
    {
        static string WithCode(DwordEvidence evidence, string label) =>
            evidence.Value is uint value ? $"{label}（{value}）" : label;
        return
        [
            $"{Name}    ·    Start  {WithCode(Start, StartLabel)}    ·    DelayedAutoStart  {WithCode(Delayed, DelayedLabel)}",
            $"服务控制管理器    ·    {WithCode(State, StateLabel)}    ·    延迟标志  {WithCode(ManagerDelay, ManagerDelayLabel)}    ·    触发器  {TriggerLabel}" +
                (Triggers.Value > 0 && Start.Value == 4 ? "（禁用配置）" : "")
        ];
    }

    public static DwordEvidence QueryError(int code) => new(null, code switch
    {
        1060 => "未安装", 5 => "无读取权限", 122 => "超过读取上限", _ => $"查询失败（Win32 {code}）"
    });

    // x64 SERVICE_TRIGGER_INFO (24 bytes) followed by room for cTriggers
    // SERVICE_TRIGGER structures (32 bytes each). Never follow native pointers.
    public static DwordEvidence TriggerCount(ReadOnlySpan<byte> buffer)
    {
        if (buffer.Length >= 24)
        {
            uint count = BinaryPrimitives.ReadUInt32LittleEndian(buffer);
            if (count == 0 || count <= (buffer.Length - 24) / 32 &&
                BinaryPrimitives.ReadUInt64LittleEndian(buffer[8..]) != 0)
                return new(count, null);
        }
        return new(null, "触发器数据无效");
    }
}
