using System;
using System.Collections.Generic;
using System.Linq;

namespace TayaGioc.Windows;

public sealed record ModuleDetails(
    string Bank, string Locator, string PartNumber, int? Rank, int? DataWidth, int? TotalWidth,
    int? Speed, int? MinVoltageMv, int? MaxVoltageMv, int? FormFactor);

public sealed record MemoryDetails(int? Slots, IReadOnlyList<ModuleDetails> Modules, string Note);

/// <summary>Static SMBIOS information from WMI. Run once per inventory refresh, off the UI thread.</summary>
public static class MemoryInfoReader
{
    public static MemoryDetails Read()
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
        return new MemoryDetails(slots, modules, string.Join(" ", notes));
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
