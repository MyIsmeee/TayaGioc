using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;
using System.Xml.Linq;

namespace TayaGioc.Core;

public sealed record DwordEvidence(uint? Value, string? Reason)
{
    public string Label => Value is uint value ? $"{value} (0x{value:X8})" : Reason ?? "未能读取";

    // A disabled requirement leaves the local setting in control.
    [JsonIgnore]
    public string FastStartupPolicyLabel => Value switch
    {
        1 => "要求快速启动", 0 => "使用本机偏好", null => Label, _ => $"未识别 · {Label}"
    };

    [JsonIgnore]
    public string FastStartupLabel => Value switch
    {
        1 => "开启", 0 => "关闭", null => Label, _ => $"未识别 · {Label}"
    };

    public string MachinePolicyLabel(string rule) => (rule, Value) switch
    {
        ("B052" or "B096", 1) => "禁止",
        ("B052" or "B096", 0) => "未禁止",
        ("B059", 1) => "参与可选诊断",
        ("B059", 0) => "退出可选诊断",
        (_, null) => Label,
        _ => $"未识别 · {Label}"
    };
}

public static class CatalogEvidence
{
    // Presence, type, size and value are separate checks. The catalog's
    // DWORD literals are hexadecimal, including values written without 0x.
    public static bool? Matches(XElement item, uint type, ReadOnlySpan<byte> bytes)
    {
        string? expected = (string?)item.Attribute("Data");
        string? kind = (string?)item.Attribute("Type");
        bool binaryChoice = item.Ancestors("test").Any();
        if (kind == null) return expected == null ? true : null;
        if (kind == "REG_DWORD" && type == 4 && bytes.Length == 4)
        {
            if (expected == null) return true;
            uint actual = BinaryPrimitives.ReadUInt32LittleEndian(bytes);
            uint code = uint.Parse(expected, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            if (item.Attribute("Compare") is { } comparison)
                return comparison.Value == "&" ? (actual & code) == code : null;
            if (actual == code) return true;
            // A nonmatching numeric setting (e.g. 8 connections instead of
            // 10) is not a known opposite. Cases enumerate their own codes.
            return !binaryChoice || code <= 1 && actual <= 1 ? false : null;
        }
        if (kind == "REG_BINARY" && type == 3)
            return expected == null || Convert.ToHexString(bytes).Equals(expected, StringComparison.OrdinalIgnoreCase)
                ? true : binaryChoice ? null : false;
        if ((kind == "REG_SZ" && type == 1 || kind == "REG_EXPAND_SZ" && type == 2) &&
            bytes.Length >= 2 && bytes.Length % 2 == 0 && bytes[^1] == 0 && bytes[^2] == 0)
        {
            string text = Encoding.Unicode.GetString(bytes[..^2]);
            if (text.Contains('\0') || text.Contains('\uFFFD')) return null;
            string? field = (string?)item.Attribute("Value");
            var comparison = field == "TelemetryLevel" ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            if (expected == null || text.Equals(expected, comparison)) return true;
            if (!binaryChoice) return false;
            string? opposite = field switch
            {
                "ThisPCPolicy" => "Show",
                "Use FormSuggest" => "no",
                "DelegateExecute" => "{556FF0D6-A1EE-49E5-9FA4-90AE116AD744}",
                _ => null
            };
            return text.Equals(opposite, comparison) ? false : null;
        }
        return null;
    }
}
