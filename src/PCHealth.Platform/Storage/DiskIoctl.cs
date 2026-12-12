using System.Buffers.Binary;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using PCHealth.Core.Parsing;

namespace PCHealth.Platform.Storage;

/// <summary>
/// Direct storage queries (IOCTL_STORAGE_QUERY_PROPERTY) on \\.\PhysicalDriveN.
/// The disk is opened with zero access rights: Windows allows these property queries
/// without admin, and nothing can be read from or written to the disk through this handle.
/// </summary>
internal static class DiskIoctl
{
    private const uint IoctlStorageQueryProperty = 0x002D1400;

    // STORAGE_PROPERTY_ID values
    private const int StorageDeviceTrimProperty = 8;
    private const int StorageDeviceProtocolSpecificProperty = 50;
    private const int StorageDeviceTemperatureProperty = 52;

    private const int ProtocolTypeNvme = 3;
    private const int NvmeDataTypeLogPage = 2;
    private const int NvmeLogPageHealthInfo = 2;

    public sealed record TemperatureReading(int CurrentC, int? WarnC, int? CritC);

    public static SafeFileHandle? Open(int diskNumber)
    {
        var h = CreateFile($@"\\.\PhysicalDrive{diskNumber}", 0, FileShareReadWrite, IntPtr.Zero, OpenExisting, 0, IntPtr.Zero);
        if (h.IsInvalid)
        {
            h.Dispose();
            return null;
        }
        return h;
    }

    public static TemperatureReading? ReadTemperature(SafeFileHandle disk)
    {
        var query = new byte[12];
        BinaryPrimitives.WriteInt32LittleEndian(query, StorageDeviceTemperatureProperty);
        var output = new byte[512];
        if (!DeviceIoControl(disk, IoctlStorageQueryProperty, query, query.Length, output, output.Length, out int got, IntPtr.Zero) || got < 24)
            return null;

        // STORAGE_TEMPERATURE_DATA_DESCRIPTOR: Version, Size, short Critical, short Warning, ushort InfoCount, ...; info[] at 24, 16 bytes each.
        short crit = BinaryPrimitives.ReadInt16LittleEndian(output.AsSpan(8));
        short warn = BinaryPrimitives.ReadInt16LittleEndian(output.AsSpan(10));
        int count = BinaryPrimitives.ReadUInt16LittleEndian(output.AsSpan(12));
        if (count == 0 || got < 24 + 16) return null;

        short current = BinaryPrimitives.ReadInt16LittleEndian(output.AsSpan(24 + 2)); // info[0].Temperature
        static int? Valid(short v) => v is > 0 and < 200 ? v : null;
        return Valid(current) is int c ? new TemperatureReading(c, Valid(warn), Valid(crit)) : null;
    }

    public static NvmeHealthLog? ReadNvmeHealthLog(SafeFileHandle disk)
    {
        // STORAGE_PROPERTY_QUERY (8) + STORAGE_PROTOCOL_SPECIFIC_DATA (40) + data (512)
        const int header = 8, specific = 40;
        var buf = new byte[header + specific + NvmeHealthLog.Length];
        var s = buf.AsSpan();
        BinaryPrimitives.WriteInt32LittleEndian(s[0..], StorageDeviceProtocolSpecificProperty);
        BinaryPrimitives.WriteInt32LittleEndian(s[4..], 0); // PropertyStandardQuery
        BinaryPrimitives.WriteInt32LittleEndian(s[8..], ProtocolTypeNvme);
        BinaryPrimitives.WriteInt32LittleEndian(s[12..], NvmeDataTypeLogPage);
        BinaryPrimitives.WriteInt32LittleEndian(s[16..], NvmeLogPageHealthInfo);
        BinaryPrimitives.WriteInt32LittleEndian(s[24..], specific);              // ProtocolDataOffset
        BinaryPrimitives.WriteInt32LittleEndian(s[28..], NvmeHealthLog.Length); // ProtocolDataLength

        if (!DeviceIoControl(disk, IoctlStorageQueryProperty, buf, buf.Length, buf, buf.Length, out int got, IntPtr.Zero))
            return null;

        // Output: STORAGE_PROTOCOL_DATA_DESCRIPTOR = Version, Size, then the 40-byte specific-data block;
        // the log starts at 8 + ProtocolDataOffset.
        int offset = 8 + BinaryPrimitives.ReadInt32LittleEndian(s[(8 + 16)..]);
        int length = BinaryPrimitives.ReadInt32LittleEndian(s[(8 + 20)..]);
        if (length < 192 || offset + length > buf.Length || got < offset + 192) return null;
        return NvmeHealthLog.Parse(s.Slice(offset, length));
    }

    public static bool? ReadTrimSupported(SafeFileHandle disk)
    {
        var query = new byte[12];
        BinaryPrimitives.WriteInt32LittleEndian(query, StorageDeviceTrimProperty);
        var output = new byte[12];
        if (!DeviceIoControl(disk, IoctlStorageQueryProperty, query, query.Length, output, output.Length, out int got, IntPtr.Zero) || got < 9)
            return null;
        return output[8] != 0; // DEVICE_TRIM_DESCRIPTOR.TrimEnabled
    }

    private const uint FileShareReadWrite = 0x3;
    private const uint OpenExisting = 3;

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security,
        uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint code, byte[] inBuffer, int inSize,
        byte[] outBuffer, int outSize, out int returned, IntPtr overlapped);
}
