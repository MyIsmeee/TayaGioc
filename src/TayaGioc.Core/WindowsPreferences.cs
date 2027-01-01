using System.Globalization;

namespace TayaGioc.Core;

public enum PreferenceGroup { Explorer, Input, Visual, Power }
public enum PreferenceKind { Switch, Mouse, Level, Scheme }
public enum PreferenceContext { Sample, Background, Desktop, Remote }
public enum StoredState { Absent, Empty, Dword, Text, Unavailable }

public sealed record PreferenceValue(int? Number, int? Threshold1 = null, int? Threshold2 = null, Guid? Scheme = null)
{
    public static PreferenceValue Power(Guid id) => new(null, Scheme: id);
}

public sealed record PowerChoice(Guid Id, string Name);

// The stored profile and the effective value reported by the calling session
// are independent observations. Never derive one from an absent value.
public sealed record StoredField(string Name, StoredState State, string? Data)
{
    public string Describe() => State switch
    {
        StoredState.Absent => "原先不存在", StoredState.Empty => "空字符串",
        StoredState.Dword => $"DWORD {Data}", StoredState.Text => $"字符串 {Data}", _ => "未能读取"
    };
}

public sealed record PreferenceReading(string Id, PreferenceValue? Current, string? Reason, StoredField[] Stored)
{
    public bool SameAs(PreferenceReading other) => Id == other.Id && Current == other.Current &&
        Reason == other.Reason && Stored.SequenceEqual(other.Stored);

    // Translate only known profile encodings. An absent value can have an
    // effective default but is never evidence that a particular flag is set.
    public PreferenceValue? ProfileValue()
    {
        if (Stored.Length == 0 || Stored.Any(f => f.State is not (StoredState.Dword or StoredState.Text) ||
            !int.TryParse(f.Data, NumberStyles.None, CultureInfo.InvariantCulture, out _))) return null;
        var numbers = Stored.Select(f => int.Parse(f.Data!, CultureInfo.InvariantCulture)).ToArray();
        PreferenceValue? profile = Id switch
        {
            "INPUT-01" when numbers.Length == 3 => new(numbers[0], numbers[1], numbers[2]),
            "SHELL-01" => numbers[0] is 0 or 1 ? new(1 - numbers[0]) : null,
            "SHELL-02" => numbers[0] is 1 or 2 ? new(2 - numbers[0]) : null,
            _ => new(numbers[0])
        };
        return profile != null && WindowsPreferences.Rule(Id).Accepts(profile, []) ? profile : null;
    }

    public bool ProfileDiffers() => Current != null && ProfileValue() is { } value && value != Current;
}

public sealed record PreferenceSnapshot(DateTimeOffset Captured, int Build, int Session, PreferenceContext Context,
    bool? MouseKeys, bool? FilterKeys, PowerChoice[] Schemes, PreferenceReading[] Readings)
{
    public PreferenceReading Get(string id) => Readings.Single(r => r.Id == id);
    public string ContextLabel => Context switch
    {
        PreferenceContext.Sample => "模拟数据",
        PreferenceContext.Background => $"后台会话 {Session}",
        PreferenceContext.Remote => $"远程会话 {Session}",
        _ => $"桌面会话 {Session}"
    };

    public string Describe(PreferenceRule rule, PreferenceValue? value)
    {
        if (value == null) return "未读取";
        if (value.Scheme is Guid id)
        {
            var scheme = Schemes.FirstOrDefault(s => s.Id == id);
            if (scheme == null) return "计划已缺失";
            string suffix = Schemes.Count(s => s.Name == scheme.Name) > 1 ? " · " + id.ToString("N")[..8] : "";
            return scheme.Name + suffix;
        }
        return rule.Kind switch
        {
            PreferenceKind.Switch => value.Number == 1 ? "开启" : "关闭",
            PreferenceKind.Mouse => $"{value.Number}  /  {value.Threshold1}  /  {value.Threshold2}",
            _ => value.Number!.Value.ToString(CultureInfo.InvariantCulture)
        };
    }
}

public sealed record PreferenceRule(string Id, PreferenceGroup Group, string Name, PreferenceKind Kind,
    string Source, string Impact, string Activation, string[] Fields, int Min = 0, int Max = 1)
{
    public bool Accepts(PreferenceValue value, PowerChoice[] schemes)
    {
        if (Kind == PreferenceKind.Scheme)
            return value is { Number: null, Threshold1: null, Threshold2: null, Scheme: Guid id } &&
                id != Guid.Empty && schemes.Any(s => s.Id == id);
        if (value.Scheme != null || value.Number is not int n || n < Min || n > Max) return false;
        return Kind == PreferenceKind.Mouse
            ? value.Threshold1 is >= 0 and <= 32767 && value.Threshold2 is >= 0 and <= 32767
            : value.Threshold1 == null && value.Threshold2 == null;
    }

    public string Scope => Group == PreferenceGroup.Power ? "本机已有计划" : "当前用户";
    public string ProfileKey => Group == PreferenceGroup.Explorer
        ? @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced" : Id switch
        {
            "INPUT-01" or "INPUT-02" => @"Control Panel\Mouse",
            "INPUT-03" or "INPUT-04" => @"Control Panel\Keyboard",
            "UI-02" => @"Control Panel\Desktop",
            _ => throw new InvalidOperationException("此项没有用户配置字段。")
        };
    public string Recovery => Kind switch
    {
        PreferenceKind.Scheme => "按原 GUID 查找已有计划。原计划消失时停止，不按名称猜测。",
        PreferenceKind.Mouse => "加速级别和两项阈值一起核对、一起恢复，保留原有的零值。",
        _ when Group == PreferenceGroup.Explorer => "仅核对本项标志与存储状态。保留原先未设置的状态，随后复查文件夹显示。",
        _ when Id == "UI-01" => "按原会话偏好复核动画状态。没有持久化证据时不得自动恢复。",
        _ => "核对原会话值及用户配置，恢复后分别复查当前会话和重新登录后的值。"
    };
}

public static class WindowsPreferences
{
    public static readonly IReadOnlyList<PreferenceRule> Rules = Array.AsReadOnly<PreferenceRule>(
    [
        new("SHELL-01", PreferenceGroup.Explorer, "显示文件扩展名", PreferenceKind.Switch, "SSF_SHOWEXTENSIONS",
            "显示已知文件类型的后缀，便于辨别同名文件。重命名时需保留扩展名。", "重新打开文件夹核对。", ["HideFileExt"]),
        new("SHELL-02", PreferenceGroup.Explorer, "显示隐藏文件", PreferenceKind.Switch, "SSF_SHOWALLOBJECTS",
            "显示普通隐藏文件和文件夹。受保护的系统文件选项保持原状。", "刷新文件夹后核对隐藏项目。", ["Hidden"]),
        new("SHELL-03", PreferenceGroup.Explorer, "显示悬停信息", PreferenceKind.Switch, "SSF_SHOWINFOTIP",
            "停留在项目上时显示提示。关闭后需从属性或详细信息查看文件资料。", "重新打开文件夹并悬停核对。", ["ShowInfoTip"]),
        new("SHELL-04", PreferenceGroup.Explorer, "使用项目复选框", PreferenceKind.Switch, "SSF_AUTOCHECKSELECT",
            "用复选框连续选择多个项目，会占用部分图标区域。", "在列表和图标视图中分别核对。", ["AutoCheckSelect"]),
        new("SHELL-05", PreferenceGroup.Explorer, "仅显示图标", PreferenceKind.Switch, "SSF_ICONSONLY",
            "开启后用图标替代缩略图，浏览照片时无法直接辨认画面。", "在支持缩略图的文件夹中核对。", ["IconsOnly"]),
        new("INPUT-01", PreferenceGroup.Input, "鼠标加速与阈值", PreferenceKind.Mouse, "SPI_GETMOUSE",
            "影响常规指针移动手感。使用原始输入的程序可能不受影响。三个数依次为加速级别、阈值一、阈值二。",
            "需核对鼠标键和实际指针手感。", ["MouseSpeed", "MouseThreshold1", "MouseThreshold2"], 0, 2),
        new("INPUT-02", PreferenceGroup.Input, "指针速度", PreferenceKind.Level, "SPI_GETMOUSESPEED",
            "数值越大，指针移动越快。此项不会改变鼠标硬件 DPI。", "在相同显示缩放下核对。", ["MouseSensitivity"], 1, 20),
        new("INPUT-03", PreferenceGroup.Input, "键盘重复延迟", PreferenceKind.Level, "SPI_GETKEYBOARDDELAY",
            "数值越大，长按到首次重复的等待越长。0 至 3 约对应 0.25 至 1 秒。", "检查筛选键并测试长按输入。", ["KeyboardDelay"], 0, 3),
        new("INPUT-04", PreferenceGroup.Input, "键盘重复速度", PreferenceKind.Level, "SPI_GETKEYBOARDSPEED",
            "数值越大，长按时重复越快。实际速率受设备与辅助功能影响。", "检查筛选键并测试连续输入。", ["KeyboardSpeed"], 0, 31),
        new("UI-01", PreferenceGroup.Visual, "客户区动画", PreferenceKind.Switch, "SPI_GETCLIENTAREAANIMATION",
            "控制应用客户区的动态效果偏好。对运动敏感的用户需留意开启后的变化。", "应用可能需要重新打开，需核对本地与远程会话。", []),
        new("UI-02", PreferenceGroup.Visual, "拖动时显示窗口内容", PreferenceKind.Switch, "SPI_GETDRAGFULLWINDOWS",
            "开启时拖动可见窗口内容，关闭时可能只显示轮廓。远程会话显示效果可能不同。", "在实际使用的桌面拖动窗口核对。", ["DragFullWindows"]),
        new("POWER-01", PreferenceGroup.Power, "活动电源计划", PreferenceKind.Scheme, "PowerGetActiveScheme",
            "不同计划可能改变响应、耗电、温度和休眠行为。仅列出本机已有计划。", "复核活动 GUID 及电源策略。", [])
    ]);

    public static PreferenceRule Rule(string id) => Rules.Single(r => r.Id == id);
}
