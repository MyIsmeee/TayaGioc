using System.Security.Cryptography;
using System.Text;
using TayaGioc.Core;

static class SmuDumpTests
{
    public static void Run(Action<bool, string> check)
    {
        const string json = """
            {
              "tool":"gnr-smu submit_dump.py","cpu_model":"AMD Ryzen 5 9600X 6-Core Processor",
              "physical_cores":6,"threads":12,"codename_raw":"23","smu_fw_version":"98.12.7",
              "pm_table_version":"0x620105","pm_table_size":1828,"pm_floats":457,
              "snapshots":["pm_table_idle.bin","pm_table_load.bin"]
            }
            """;
        var directory = Directory.CreateTempSubdirectory("TayaGioc-");
        var meta = Path.Combine(directory.FullName, "meta.json");
        var idle = Path.Combine(directory.FullName, "pm_table_idle.bin");
        var load = Path.Combine(directory.FullName, "pm_table_load.bin");
        int[] slots = [0, 2, 3, 4, 6, 7];
        byte[] Table(float watts, float ghz)
        {
            var bytes = new byte[1828];
            BitConverter.TryWriteBytes(bytes.AsSpan(2 * 4), 100f);
            BitConverter.TryWriteBytes(bytes.AsSpan(3 * 4), watts);
            BitConverter.TryWriteBytes(bytes.AsSpan(277 * 4), watts + 1);
            foreach (int slot in slots) BitConverter.TryWriteBytes(bytes.AsSpan((325 + slot) * 4), ghz);
            bytes[^1] = 0xAC;
            return bytes;
        }
        static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
        void Reject(string reason, bool swap = false)
        {
            try { SmuDump.Open(meta, swap ? load : idle, swap ? idle : load); }
            catch (InvalidDataException) { check(true, reason); return; }
            throw new InvalidOperationException("Invalid SMU dump accepted: " + reason);
        }

        try
        {
            byte[] first = Table(30, 0.1f), second = Table(85, 8);
            string exact = json.PadRight(32 * 1024 - 3);
            File.WriteAllText(meta, exact, Encoding.UTF8);
            File.WriteAllBytes(idle, first);
            File.WriteAllBytes(load, second);
            var dump = SmuDump.Open(meta, idle, load);
            check(dump.Firmware == "98.12.7" && dump.ClockSlots.SequenceEqual(slots) && dump.Source.Contains("外部"),
                "External clock occupancy allows sparse slots and changing frequencies");
            check(dump.MetadataSha256 == Hash(meta) && dump.IdleSha256 == Hash(idle) && dump.LoadSha256 == Hash(load),
                "Hash the complete files, including the UTF-8 BOM and unused table suffix");
            check(dump.Idle.Power.Cells.Single(c => c.Index == 3).Value == 30 &&
                dump.Load.Power.Cells.Single(c => c.Index == 3).Value == 85 &&
                dump.Idle.D3Minus277 == -1 && dump.Load.D3Minus277 == -1,
                "Preserve both external PM prefixes and their comparison cells in capture order");
            Reject("Swapped explicit paths", swap: true);
            File.AppendAllText(meta, " ");
            Reject("Metadata over 32 KiB");
            File.WriteAllBytes(meta, [.. Encoding.UTF8.GetBytes(json), 0xFF]);
            Reject("Invalid UTF-8");
            (string before, string after)[] edits =
            [
                ("{", "{\"threads\":12,"), ("submit_dump.py", "unknown"), ("9600X", "9600XT"),
                ("cores\":6", "cores\":8"), ("threads\":12", "threads\":6"), ("\"23\"", "23"),
                ("\"23\"", "\"22\""), ("0x620105", "0x620205"), ("1828", "1824"), ("457", "458"),
                ("98.12.7", "98.256.0"), ("98.12.7", "98.12"), ("98.12.7", "97.12.7"),
                ("pm_table_idle.bin", "../pm_table_idle.bin"), ("snapshots", "files"),
                ("idle.bin\",\"pm_table_load", "load.bin\",\"pm_table_idle"), ("load.bin\"]", "load.bin\",\"extra\"]")
            ];
            foreach (var (before, after) in edits)
            {
                File.WriteAllText(meta, json.Replace(before, after));
                Reject($"Invalid dump metadata: {before} -> {after}");
            }
            File.WriteAllText(meta, json);
            File.WriteAllBytes(idle, first[..^1]);
            Reject("Truncated idle table");
            File.WriteAllBytes(idle, first);
            File.WriteAllBytes(load, [.. second, 0]);
            Reject("Oversized load table");
            File.WriteAllBytes(load, first);
            Reject("Duplicate raw tables");
            foreach (float bad in new[] { 0, float.NaN, float.PositiveInfinity, -1, 0.09f, 8.01f })
            {
                BitConverter.TryWriteBytes(second.AsSpan(325 * 4), bad);
                File.WriteAllBytes(load, second);
                Reject($"Invalid or missing active clock: {bad}");
            }
            BitConverter.TryWriteBytes(second.AsSpan(325 * 4), 0f);
            BitConverter.TryWriteBytes(second.AsSpan(326 * 4), 3f);
            File.WriteAllBytes(load, second);
            Reject("Six active clocks in different slots");
            BitConverter.TryWriteBytes(second.AsSpan(325 * 4), 3f);
            File.WriteAllBytes(load, second);
            Reject("Seven active clocks");
        }
        finally
        {
            File.Delete(meta);
            File.Delete(idle);
            File.Delete(load);
            directory.Delete();
        }
    }
}
