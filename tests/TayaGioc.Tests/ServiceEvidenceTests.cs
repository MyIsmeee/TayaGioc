using System.Buffers.Binary;
using TayaGioc.Core;

internal static class ServiceEvidenceTests
{
    public static void Run(Action<bool, string> check)
    {
        static DwordEvidence Code(uint value) => new(value, null);
        var sample = new ServiceEvidence("B062", "DiagTrack", Code(2), Code(1), Code(4), Code(0), Code(1));
        check(FieldInventory.Services.Count == 10 && FieldInventory.Services.All(service =>
        {
            var delayed = FieldInventory.Delayed.Single(d => d.Rule == service.Rule);
            return service.Source == FieldSource.ServiceStart && service.Scope == "System" &&
                service.Name == "Start" && delayed.Source == FieldSource.Registry64 &&
                delayed.Path == @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Services\" + service.Path &&
                delayed.Name == "DelayedAutoStart";
        }), "Each fixed service uses the same registry key for Start and DelayedAutoStart");
        check(FieldInventory.Services.Single(s => s.Rule == sample.Rule).Path == sample.Name &&
            sample.StartLabel == "自动" && sample.DelayedLabel == "延迟自动启动" &&
            sample.TriggerLabel == "0 个" && !sample.Pending, "Explicit automatic delay and zero trigger count");

        string[] states = ["未识别", "已停止", "正在启动", "正在停止", "运行中", "正在继续", "正在暂停", "已暂停", "未识别"];
        for (uint i = 0; i < states.Length; i++)
        {
            var current = sample with { State = Code(i) };
            check(current.StateLabel == states[i] && current.Transitional == (i is 2 or 3 or 5 or 6) &&
                current.Pending == (i is not (1 or 4 or 7)), $"SCM state {i} is distinct from the start type");
        }
        var missing = new DwordEvidence(null, "值不存在");
        var manual = sample with { Start = Code(3), Delayed = missing };
        check(manual.StartLabel == "手动" && manual.DelayedLabel == "值不存在" && !manual.Pending &&
            !(manual with { Start = Code(4), State = Code(1) }).Pending && !(sample with { Delayed = missing }).Pending,
            "A missing registry value does not invalidate the SCM delay response");
        check((sample with { ManagerDelay = Code(0) }) is { Pending: true, DelayMismatch: true } &&
            (sample with { ManagerDelay = ServiceEvidence.QueryError(5) }) is
                { Pending: true, DelayMismatch: false, ManagerDelayLabel: "无读取权限" } &&
            (sample with { Delayed = missing, ManagerDelay = Code(0) }) is
                { DelayedLabel: "值不存在", ManagerDelayLabel: "未设延迟", Pending: false } &&
            manual.ManagerDelayLabel == "不适用" && (sample with { Start = Code(4) }).Pending,
            "Compare only explicit flags and keep configuration independent from running state");
        check((manual with { Delayed = Code(1) }).DelayedLabel == "标志不适用" &&
            (manual with { Delayed = Code(9) }).Pending &&
            (manual with { Delayed = new(null, "键不存在") }).Pending &&
            (sample with { Delayed = Code(0) }).DelayedLabel == "未设置延迟",
            "Do not infer actual scheduling from a saved delay flag");
        check((sample with { Start = Code(4) }) is { StateLabel: "运行中", StartLabel: "禁用" } &&
            (sample with { Start = Code(0) }).Pending && (sample with { Start = Code(1) }).Pending &&
            (sample with { Start = Code(8) }).Pending, "Driver start codes are not ordinary service modes");
        var absent = sample with { State = ServiceEvidence.QueryError(1060) };
        var denied = sample with { Triggers = ServiceEvidence.QueryError(5) };
        check(absent.Pending && absent.StateLabel == "未安装" && absent.State.Value == null &&
            denied.Pending && denied.TriggerLabel == "无读取权限" && denied.StateLabel == "运行中" &&
            denied.Triggers.Value == null && ServiceEvidence.QueryError(1722).Label.Contains("1722"),
            "Absence, access denial and other failures retain independent evidence");
        check(denied.Describe() is [var configuration, var live] && configuration.Contains("DiagTrack") &&
            configuration.Contains("DelayedAutoStart") && live.Contains("运行中") && live.Contains("无读取权限"),
            "The service details preserve per-query errors");

        var buffer = new byte[24 + 2 * 32];
        check(ServiceEvidence.TriggerCount(buffer.AsSpan(0, 23)).Value == null &&
            ServiceEvidence.TriggerCount(buffer.AsSpan(0, 24)).Value == 0, "Reject a truncated trigger header");
        BinaryPrimitives.WriteUInt32LittleEndian(buffer, 2);
        check(ServiceEvidence.TriggerCount(buffer).Value == null, "Nonzero count requires an array");
        BinaryPrimitives.WriteUInt64LittleEndian(buffer.AsSpan(8), 1);
        check(ServiceEvidence.TriggerCount(buffer).Value == 2 &&
            ServiceEvidence.TriggerCount(buffer.AsSpan(0, buffer.Length - 1)).Value == null,
            "Trigger count must fit the buffer without following any pointers");
        BinaryPrimitives.WriteUInt32LittleEndian(buffer, uint.MaxValue);
        check(ServiceEvidence.TriggerCount(buffer).Value == null, "Reject impossible counts without overflow");
    }
}
