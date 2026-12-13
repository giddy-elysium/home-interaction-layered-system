using System.Management;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using PCHealth.Core.Space;

namespace PCHealth.Platform.Space;

/// <summary>Reads hibernation and pagefile facts. Read-only and no admin needed.</summary>
public static class SystemFilesReader
{
    public static Task<SystemFilesInfo> ReadAsync(CancellationToken ct = default) => Task.Run(Read, ct);

    public static SystemFilesInfo Read()
    {
        string sysRoot = Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\";

        // FileInfo works on hiberfil.sys even though Explorer-style listings often hide it.
        var hib = new FileInfo(Path.Combine(sysRoot, "hiberfil.sys"));
        long? hibBytes = hib.Exists ? hib.Length : null;

        bool hibernateOn = ReadDword(@"SYSTEM\CurrentControlSet\Control\Power", "HibernateEnabled") is int h ? h != 0 : hibBytes is not null;
        bool fastStartup = hibernateOn && ReadDword(@"SYSTEM\CurrentControlSet\Control\Session Manager\Power", "HiberbootEnabled") is 1;

        var pagefiles = new List<PagefileInfo>();
        bool automatic = true;
        try
        {
            using (var s = new ManagementObjectSearcher("SELECT Name, AllocatedBaseSize, CurrentUsage, PeakUsage FROM Win32_PageFileUsage"))
                foreach (ManagementObject o in s.Get())
                    using (o)
                    {
                        const long mb = 1024 * 1024;
                        pagefiles.Add(new PagefileInfo(o["Name"] as string ?? "?",
                            Convert.ToInt64(o["AllocatedBaseSize"] ?? 0u) * mb,
                            Convert.ToInt64(o["CurrentUsage"] ?? 0u) * mb,
                            Convert.ToInt64(o["PeakUsage"] ?? 0u) * mb));
                    }
            using (var s = new ManagementObjectSearcher("SELECT AutomaticManagedPagefile FROM Win32_ComputerSystem"))
                foreach (ManagementObject o in s.Get())
                    using (o) automatic = o["AutomaticManagedPagefile"] is true;
        }
        catch (ManagementException)
        {
        }

        var mem = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        long ram = GlobalMemoryStatusEx(ref mem) ? (long)mem.TotalPhys : 0;

        return new SystemFilesInfo(hibBytes, hibernateOn, fastStartup, pagefiles, automatic, ram);
    }

    private static int? ReadDword(string key, string name)
    {
        using var k = Registry.LocalMachine.OpenSubKey(key);
        return k?.GetValue(name) is int v ? v : null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhys;
        public ulong AvailPhys;
        public ulong TotalPageFile;
        public ulong AvailPageFile;
        public ulong TotalVirtual;
        public ulong AvailVirtual;
        public ulong AvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);
}
