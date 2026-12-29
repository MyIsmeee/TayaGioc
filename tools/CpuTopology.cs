// Read-only x64 Windows prototype. Compatible with Add-Type in Windows
// PowerShell 5.1 and PowerShell 7. No driver, affinity or firmware access.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace TayaGioc.Probes
{
    public sealed class PhysicalCore
    {
        public int Group;
        public int WindowsCore;
        public int[] LogicalProcessors = new int[0];
        public int CacheIndex;
    }

    public static class CpuTopology
    {
        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetSystemCpuSetInformation([Out] byte[] buffer,
            uint capacity, out uint used, IntPtr process, uint flags);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GetLogicalProcessorInformationEx(int relation,
            [Out] byte[] buffer, ref uint used);

        // Win32 returns a sequence of variable-length records. Never infer
        // the record size from the first item or SMT width from the CPU model.
        static byte[] ReadRecords(bool cpuSets)
        {
            byte[] bytes = new byte[0];
            for (int attempt = 0; attempt < 4; attempt++)
            {
                uint capacity = (uint)bytes.Length;
                uint length = capacity;
                bool ok = cpuSets
                    ? GetSystemCpuSetInformation(bytes, capacity, out length, IntPtr.Zero, 0)
                    : GetLogicalProcessorInformationEx(0, bytes, ref length); // RelationProcessorCore
                int error = Marshal.GetLastWin32Error();
                if (ok && length <= capacity && length > 0)
                {
                    Array.Resize(ref bytes, (int)length);
                    return bytes;
                }
                if (ok || error != 122 || length <= capacity || length > 16 * 1024 * 1024)
                    throw new InvalidOperationException("Invalid or unavailable CPU data.", new Win32Exception(error));
                bytes = new byte[length];
            }
            throw new InvalidOperationException("CPU layout kept changing. Retry discovery.");
        }

        static int RecordSize(byte[] data, int offset, int sizeOffset)
        {
            if (data.Length - offset < 8) throw new FormatException("Incomplete header.");
            int size = BitConverter.ToInt32(data, offset + sizeOffset);
            if (size < 8 || size > data.Length - offset) throw new FormatException("Invalid record size.");
            return size;
        }

        public static PhysicalCore[] Read()
        {
            if (IntPtr.Size != 8) throw new PlatformNotSupportedException("Use x64 PowerShell.");
            byte[] sets = ReadRecords(true);
            byte[] relations = ReadRecords(false);
            var coreByThread = new Dictionary<int, int>();
            var cacheByThread = new Dictionary<int, int>();
            var cores = new List<PhysicalCore>();
            var matchedCores = new HashSet<int>();
            for (int p = 0, size; p < sets.Length; p += size)
            {
                size = RecordSize(sets, p, 0);
                if (BitConverter.ToInt32(sets, p + 4) != 0) continue;
                if (size < 17 || sets[p + 14] >= 64) throw new FormatException("Invalid CPU set.");
                int group = BitConverter.ToUInt16(sets, p + 12);
                int key = group * 64 + sets[p + 14];
                coreByThread.Add(key, sets[p + 15]);
                cacheByThread.Add(key, sets[p + 16]);
            }

            for (int p = 0, size; p < relations.Length; p += size)
            {
                size = RecordSize(relations, p, 4);
                // x64: 8-byte header + 24-byte PROCESSOR_RELATIONSHIP prefix
                // followed by one 16-byte GROUP_AFFINITY for RelationProcessorCore.
                if (size < 48 || BitConverter.ToInt32(relations, p) != 0 ||
                    BitConverter.ToUInt16(relations, p + 30) != 1)
                    throw new FormatException("Unexpected core relationship.");
                ulong mask = BitConverter.ToUInt64(relations, p + 32);
                int group = BitConverter.ToUInt16(relations, p + 40);
                int core = -1, cache = -1;
                var logical = new List<int>();
                for (int bit = 0; bit < 64; bit++)
                {
                    if ((mask & (1UL << bit)) == 0) continue;
                    int key = group * 64 + bit;
                    int index;
                    if (!coreByThread.TryGetValue(key, out index) ||
                        (core != -1 && (core != index || cache != cacheByThread[key])))
                        throw new InvalidOperationException("Windows CPU topology sources disagree.");
                    core = index;
                    cache = cacheByThread[key];
                    coreByThread.Remove(key);
                    logical.Add(bit);
                }
                if (core < 0 || !matchedCores.Add(group * 256 + core))
                    throw new InvalidOperationException("Empty or duplicate physical core.");
                cores.Add(new PhysicalCore { Group = group, WindowsCore = core,
                    CacheIndex = cache, LogicalProcessors = logical.ToArray() });
            }
            if (coreByThread.Count != 0 || cores.Count == 0)
                throw new InvalidOperationException("Incomplete topology. Disable per-core operations.");
            return cores.ToArray();
        }
    }
}
