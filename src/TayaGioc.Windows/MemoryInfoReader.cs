using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using TayaGioc.Core;

namespace TayaGioc.Windows;

public sealed record ModuleDetails(
    string Bank, string Locator, string PartNumber, int? Rank, int? DataWidth, int? TotalWidth,
    int? Speed, int? MinVoltageMv, int? MaxVoltageMv, int? FormFactor)
{
    public string? PmicId { get; init; }
    public string? PmicRevision { get; init; }
}

public sealed record MemoryDetails(int? Slots, IReadOnlyList<ModuleDetails> Modules, string Note)
{
    public DdrFirmware? Ddr { get; init; }
}

/// <summary>Run once per inventory refresh, off the UI thread, before starting the CPU worker.</summary>
public static class MemoryInfoReader
{
    public static MemoryDetails Read(Snapshot snapshot)
    {
        var notes = new List<string>();
        ModuleDetails[] modules = [];
        int? slots = null;
        try
        {
            var rows = MachineReader.ReadRows(@"root\cimv2", "Win32_PhysicalMemory",
                ["BankLabel", "DeviceLocator", "PartNumber", "Attributes", "DataWidth",
                 "TotalWidth", "Speed", "MinVoltage", "MaxVoltage", "FormFactor"]);
            modules = Array.ConvertAll(rows, Describe);
            if (modules.Length == 0) notes.Add("系统未报告内存条明细。");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            notes.Add($"内存条明细读取失败（0x{ex.HResult:X8}）。");
        }

        try
        {
            // Type 16 Use=3 identifies system memory. Never count GPU or cache arrays.
            var counts = MachineReader.ReadRows(@"root\cimv2", "Win32_PhysicalMemoryArray",
                    ["Use", "MemoryDevices"])
                .Where(row => row.Number("Use") == 3)
                .Select(row => Word(row, "MemoryDevices")).ToArray();
            if (counts.Length > 0 && counts.All(n => n.HasValue))
            {
                int total = counts.Sum(n => n.GetValueOrDefault());
                if (total >= modules.Length) slots = total;
            }
            if (!slots.HasValue) notes.Add("未能确认系统内存插槽总数。");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            notes.Add($"内存插槽读取失败（0x{ex.HResult:X8}）。");
        }
        DdrFirmware? firmware = null;
        if (snapshot.Dimms.Count > 0 && snapshot.Dimms.All(d => d.MemoryType == 34))
        {
            try { AddPmicInfo(modules); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                notes.Add($"PMIC 标识读取失败（0x{ex.HResult:X8}）。");
            }
            if (modules.Any(m => m.PmicId == null)) notes.Add("部分 PMIC 标识缺失或无法唯一匹配插槽。");
            if (snapshot.AmdAcpiActive == true && snapshot.Socket.Equals("AM5", StringComparison.OrdinalIgnoreCase))
            {
                try { firmware = DdrFirmwareReader.Read(); }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    firmware = DdrFirmware.Missing($"AMD_ACPI 查询失败（0x{ex.HResult:X8}）。");
                }
            }
        }
        return new MemoryDetails(slots, modules, string.Join(" ", notes)) { Ddr = firmware };
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern uint GetSystemFirmwareTable(uint provider, uint id, [Out] byte[]? buffer, uint size);

    private static void AddPmicInfo(ModuleDetails[] modules)
    {
        const uint rsmb = 0x52534D42;
        uint size = GetSystemFirmwareTable(rsmb, 0, null, 0);
        if (size is < 8 or > 4 * 1024 * 1024) return;
        var buffer = new byte[size];
        try
        {
            if (GetSystemFirmwareTable(rsmb, 0, buffer, size) != size) return;
            var chips = DdrPmic.ReadTable(buffer);
            for (int i = 0; i < modules.Length; i++)
            {
                var m = modules[i];
                var matches = chips.Where(c => c.Bank == m.Bank && c.Locator == m.Locator &&
                    c.PartNumber == m.PartNumber).ToArray();
                if (matches is [var p]) modules[i] = m with { PmicId = p.Id, PmicRevision = p.Revision };
            }
        }
        finally { Array.Clear(buffer); }
    }

    private static ModuleDetails Describe(MachineReader.Row row)
    {
        // DMTF DSP0134 §7.18, Type 17, byte 1Bh: low four bits encode rank, zero is unknown.
        int? attributes = row.Number("Attributes");
        int? rank = attributes is > 0 and < byte.MaxValue ? attributes & 0x0F : null;
        int? data = Word(row, "DataWidth");
        int? total = Word(row, "TotalWidth");
        int? min = Word(row, "MinVoltage");
        int? max = Word(row, "MaxVoltage");
        if (data > total) data = total = null;
        if (min > max) min = max = null;

        int? form = row.Number("FormFactor");
        int? speed = row.Number("Speed");
        return new ModuleDetails(row.Text("BankLabel"), row.Text("DeviceLocator"), row.Text("PartNumber"),
            rank is > 0 ? rank : null, data, total, speed == ushort.MaxValue ? null : speed,
            min, max, form is >= 2 and <= 23 ? form : null);
    }

    private static int? Word(MachineReader.Row row, string name) =>
        row.Number(name) is int value && value < ushort.MaxValue ? value : null;
}
