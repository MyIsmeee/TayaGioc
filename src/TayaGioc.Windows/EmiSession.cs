using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using TayaGioc.Core;

namespace TayaGioc.Windows;

/// <summary>Synchronous, read-only Windows energy meters. Create, read and dispose on the collection worker.</summary>
public sealed class EmiSession : IDisposable
{
    // emi.h: FILE_DEVICE_UNKNOWN, METHOD_BUFFERED, FILE_READ_ACCESS.
    private const uint GetVersion = 0x224000, GetSize = 0x224004, GetMetadata = 0x224008, GetMeasurement = 0x22400C;
    private readonly Guid _id = Guid.NewGuid();
    private readonly Lock _gate = new();
    private readonly List<Device> _devices = [];
    private readonly string? _reason;
    private long _sequence;
    private bool _disposed;

    private sealed record Device(SafeFileHandle? File, EmiMeter? Meter, EmiReading? Failure);

    public EmiSession()
    {
        if (!OperatingSystem.IsWindows())
        {
            _reason = "当前系统不支持 Windows EMI";
            return;
        }
        try
        {
            var paths = Enumerate();
            if (paths.Length == 0) _reason = "未发现 Windows EMI 设备";
            foreach (var path in paths) _devices.Add(Open(path, _devices.Count));
        }
        catch (Exception ex) when (IsDeviceFailure(ex))
        {
            CloseDevices();
            _reason = Reason(ex);
        }
        catch
        {
            CloseDevices();
            throw;
        }
    }

    public EmiFrame Read(CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            cancellationToken.ThrowIfCancellationRequested();
            long sequence = ++_sequence; // A partially cancelled pass breaks continuity.
            List<EmiReading> readings = [];
            for (int i = 0; i < _devices.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var device = _devices[i];
                if (device.Failure != null)
                {
                    readings.Add(device.Failure);
                    continue;
                }

                var meter = device.Meter!;
                var bytes = new byte[meter.Names.Length * EmiMeter.BytesPerChannel];
                long start = Stopwatch.GetTimestamp();
                try
                {
                    Query(device.File!, GetMeasurement, bytes);
                    long end = Stopwatch.GetTimestamp();
                    readings.AddRange(meter.Decode(i, start, end, bytes));
                }
                catch (Exception ex) when (IsDeviceFailure(ex))
                {
                    readings.AddRange(meter.Decode(i, start, Stopwatch.GetTimestamp(), [], Reason(ex)));
                }
            }
            cancellationToken.ThrowIfCancellationRequested();
            return new(_id, sequence, Stopwatch.Frequency, readings.ToArray(), _reason);
        }
    }

    private static string[] Enumerate()
    {
        var id = new Guid("45BD8344-7ED6-49CF-A440-C276C933B053");
        // The interface list may grow between the two calls. Retry discovery only, never a measurement.
        for (int attempt = 0; attempt < 3; attempt++)
        {
            int status = CM_Get_Device_Interface_List_SizeW(out uint length, ref id, 0, 0);
            if (status != 0) throw new IOException($"EMI 设备列表长度查询失败（CM {status}）");
            if (length is 0 or > 65536) throw new InvalidDataException("EMI 设备列表长度异常");
            var buffer = new char[length];
            status = CM_Get_Device_Interface_ListW(ref id, 0, buffer, length, 0);
            if (status == 0x1A) continue; // CR_BUFFER_SMALL
            if (status != 0) throw new IOException($"EMI 设备枚举失败（CM {status}）");
            var paths = new string(buffer).Split('\0', StringSplitOptions.RemoveEmptyEntries);
            if (paths.Length > EmiEnergy.MaxDevices) throw new InvalidDataException("EMI 设备数量超出读取范围");
            return paths;
        }
        throw new IOException("EMI 设备列表在枚举时发生变化");
    }

    private static Device Open(string path, int index)
    {
        SafeFileHandle? file = null;
        int version = 0;
        try
        {
            // GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE, OPEN_EXISTING.
            file = CreateFileW(path, 0x80000000, 3, 0, 3, 0, 0);
            if (file.IsInvalid) throw new IOException($"EMI 设备打开失败（Win32 {Marshal.GetLastPInvokeError()}）");
            byte[] header = new byte[2];
            Query(file, GetVersion, header);
            version = BinaryPrimitives.ReadUInt16LittleEndian(header);
            if (version is not (1 or 2)) throw new InvalidDataException($"不支持 EMI 版本 {version}");
            byte[] size = new byte[4];
            Query(file, GetSize, size);
            uint length = BinaryPrimitives.ReadUInt32LittleEndian(size);
            if (length is 0 or > EmiMeter.MaxMetadataBytes) throw new InvalidDataException("EMI 元数据长度异常");
            var data = new byte[length];
            Query(file, GetMetadata, data);
            var device = new Device(file, EmiMeter.Parse(version, data), null);
            file = null; // Ownership transferred to the session.
            return device;
        }
        catch (Exception ex) when (IsDeviceFailure(ex))
        {
            return new(null, null, new(index, 0, version, "", "", 0, "", 0, 0, null, null, Reason(ex)));
        }
        finally { file?.Dispose(); }
    }

    private static void Query(SafeFileHandle file, uint request, byte[] bytes)
    {
        if (!DeviceIoControl(file, request, 0, 0, bytes, bytes.Length, out int returned, 0))
            throw new IOException($"EMI 查询失败（Win32 {Marshal.GetLastPInvokeError()}，0x{request:X}）");
        if (returned != bytes.Length) throw new InvalidDataException($"EMI 返回长度异常（{returned}/{bytes.Length}）");
    }

    private static bool IsDeviceFailure(Exception ex) => ex is InvalidDataException or IOException or
        DllNotFoundException or EntryPointNotFoundException or BadImageFormatException;

    private static string Reason(Exception ex) => ex is InvalidDataException or IOException
        ? ex.Message : "当前系统缺少 Windows EMI 所需接口";

    private void CloseDevices()
    {
        foreach (var device in _devices) device.File?.Dispose();
        _devices.Clear();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            CloseDevices();
        }
    }

    [DllImport("cfgmgr32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int CM_Get_Device_Interface_List_SizeW(out uint length, ref Guid id, nint device, uint flags);

    [DllImport("cfgmgr32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int CM_Get_Device_Interface_ListW(ref Guid id, nint device, [Out] char[] buffer,
        uint length, uint flags);

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, nint security,
        uint disposition, uint flags, nint template);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle file, uint request, nint input, int inputLength,
        [Out] byte[] output, int outputLength, out int returned, nint overlapped);
}
