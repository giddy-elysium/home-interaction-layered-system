using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text.Json;
using PCHealth.Core;
using PCHealth.Platform.Storage;

namespace PCHealth.Helper;

/// <summary>
/// PC Health's elevated helper. Started by PCHealth.exe through a UAC prompt, it runs exactly
/// one allow-listed command, sends the result back over a named pipe, and exits.
/// Usage: PCHealth.Helper.exe &lt;command&gt; --pipe PCHealth-&lt;guid&gt;
/// </summary>
internal static class Program
{
    private const int ExitOk = 0;
    private const int ExitBadArguments = 2;
    private const int ExitUntrustedCaller = 3;
    private const int ExitPipeFailed = 4;

    private static int Main(string[] args)
    {
        if (args.Length != 3
            || !HelperProtocol.AllowedCommands.Contains(args[0])
            || args[1] != "--pipe"
            || !HelperProtocol.IsValidPipeName(args[2]))
        {
            return ExitBadArguments;
        }

        using var pipe = new NamedPipeClientStream(".", args[2], PipeDirection.Out);
        try
        {
            pipe.Connect(TimeSpan.FromSeconds(15));
        }
        catch (Exception ex) when (ex is TimeoutException or IOException)
        {
            return ExitPipeFailed;
        }

        // Only talk to the real PC Health app sitting next to this helper.
        if (!ServerIsPcHealth(pipe)) return ExitUntrustedCaller;

        HelperResponse response = args[0] switch
        {
            HelperProtocol.ReadHealth => Run(ElevatedSmartReader.ReadAll),
            _ => new HelperResponse(false, "Unknown command.", []),
        };

        try
        {
            JsonSerializer.Serialize(pipe, response);
            pipe.Flush();
            pipe.WaitForPipeDrain();
        }
        catch (IOException)
        {
            return ExitPipeFailed;
        }
        return ExitOk;
    }

    private static HelperResponse Run(Func<IReadOnlyList<PCHealth.Core.Models.DiskHealthSnapshot>> work)
    {
        try
        {
            return new HelperResponse(true, null, work());
        }
        catch (Exception ex)
        {
            return new HelperResponse(false, ex.Message, []);
        }
    }

    private static bool ServerIsPcHealth(NamedPipeClientStream pipe)
    {
        if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle, out uint pid)) return false;
        try
        {
            using var server = Process.GetProcessById((int)pid);
            string? path = server.MainModule?.FileName;
            string expected = Path.Combine(AppContext.BaseDirectory, "PCHealth.exe");
            return path is not null && string.Equals(Path.GetFullPath(path), Path.GetFullPath(expected), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeServerProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint processId);
}
