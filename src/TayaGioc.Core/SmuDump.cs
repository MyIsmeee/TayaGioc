using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace TayaGioc.Core;

/// <summary>External gnr-smu snapshots. Clock activity does not establish a fuse mask or core IDs.</summary>
public sealed record SmuDump(string Firmware, string MetadataSha256, string IdleSha256, string LoadSha256,
    int[] ClockSlots, SmuPowerEvidence Idle, SmuPowerEvidence Load)
{
    private const int TableBytes = 1828;
    private const string IdleName = "pm_table_idle.bin", LoadName = "pm_table_load.bin";
    public string Source => "外部 gnr-smu 文件，槽位仅按两帧时钟推断";

    public static SmuDump Open(string metadataPath, string idlePath, string loadPath)
    {
        // Never resolve filenames from the manifest. Only open the three explicitly selected files.
        if (Path.GetFileName(idlePath) != IdleName || Path.GetFileName(loadPath) != LoadName)
            throw new InvalidDataException($"请依次选择 {IdleName} 和 {LoadName}。");
        var metadata = Read(metadataPath, metadata: true);
        var firmware = ValidateMetadata(metadata);
        var idle = Read(idlePath);
        var load = Read(loadPath);
        if (idle.AsSpan().SequenceEqual(load))
            throw new InvalidDataException("外部空闲与负载样本内容相同。");

        var first = Prefix(idle);
        var second = Prefix(load);
        int[] slots = ActiveClocks(first);
        if (!slots.SequenceEqual(ActiveClocks(second)))
            throw new InvalidDataException("外部样本的活动时钟槽位不一致。");
        return new(firmware, Hash(metadata), Hash(idle), Hash(load), slots, Evidence(first), Evidence(second));
    }

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    private static byte[] Read(string path, bool metadata = false)
    {
        try
        {
            using var file = File.OpenRead(path);
            long size = file.Length;
            if (metadata ? size is <= 0 or > 32 * 1024 : size != TableBytes)
                throw new InvalidDataException(metadata ? "外部元数据为空或超过 32 KiB。" : "外部 PM 表应为 1828 字节。");
            var bytes = new byte[(int)size];
            file.ReadExactly(bytes);
            return bytes;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            throw new InvalidDataException("无法完整读取外部 SMU 文件。", ex);
        }
    }

    private static string ValidateMetadata(byte[] bytes)
    {
        try
        {
            string json = new UTF8Encoding(false, true).GetString(bytes);
            using var doc = JsonDocument.Parse(json.AsMemory(json[0] == '\uFEFF' ? 1 : 0),
                new JsonDocumentOptions { AllowDuplicateProperties = false, MaxDepth = 4 });
            var root = doc.RootElement;
            if (root.GetProperty("tool").GetString() != "gnr-smu submit_dump.py" ||
                root.GetProperty("cpu_model").GetString() is not ("AMD Ryzen 5 9600X 6-Core Processor" or "AMD Ryzen 5 9600X") ||
                root.GetProperty("physical_cores").GetInt32() != 6 || root.GetProperty("threads").GetInt32() != 12 ||
                root.GetProperty("codename_raw").GetString() != "23" ||
                root.GetProperty("pm_table_version").GetString() is not ("0x620105" or "0x00620105") ||
                root.GetProperty("pm_table_size").GetInt32() != TableBytes ||
                root.GetProperty("pm_floats").GetInt32() != TableBytes / sizeof(float))
                throw new InvalidDataException("外部元数据与 9600X 的单 CCD PM 表不符。");

            var names = root.GetProperty("snapshots");
            if (names.GetArrayLength() != 2 || names[0].GetString() != IdleName || names[1].GetString() != LoadName)
                throw new InvalidDataException("外部样本清单的文件名或顺序不符。");
            string firmware = root.GetProperty("smu_fw_version").GetString() ?? "";
            if (!Version.TryParse(firmware, out var version) || version.Major != 98 || version.Minor > 255 ||
                version.Build is < 0 or > 255 || version.Revision != -1 || firmware != version.ToString())
                throw new InvalidDataException("外部 SMU 固件版本应为 98.x.y，各段为十进制字节。");
            return firmware;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException
            or FormatException or ArgumentException)
        {
            throw new InvalidDataException("外部元数据格式错误，请检查 UTF-8 编码、字段类型及重复项。", ex);
        }
    }

    private static ReadOnlySpan<float> Prefix(byte[] table) =>
        MemoryMarshal.Cast<byte, float>(table.AsSpan(0, SmuLayout.PrefixBytes));

    private static int[] ActiveClocks(ReadOnlySpan<float> prefix)
    {
        List<int> slots = [];
        for (int i = 0; i < 8; i++)
        {
            float ghz = prefix[325 + i];
            if (ghz == 0) continue;
            if (ghz is not (>= 0.1f and <= 8)) throw new InvalidDataException("外部时钟槽位读数无效。");
            slots.Add(i);
        }
        if (slots.Count != 6) throw new InvalidDataException("外部样本中应有六个活动时钟槽位。");
        return [.. slots];
    }

    private static SmuPowerEvidence Evidence(ReadOnlySpan<float> prefix) =>
        SmuPowerEvidence.FromPrefix(SmuLayout.TableVersion, prefix)
            ?? throw new InvalidDataException("外部 PM 表前缀无法解析。");
}
