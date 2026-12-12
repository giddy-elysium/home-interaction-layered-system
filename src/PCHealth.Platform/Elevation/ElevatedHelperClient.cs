using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text.Json;
using PCHealth.Core;

namespace PCHealth.Platform.Elevation;

/// <summary>
/// Starts PCHealth.Helper.exe through UAC and reads its answer from a one-off named pipe.
/// The main app never runs elevated. The pipe name is random per run, and the connecting
/// process ID is checked against the helper that was started, so no other program can feed
/// in fake data. The helper in turn checks that the pipe belongs to PCHealth.exe.
/// </summary>
public sealed class ElevatedHelperClient : IElevatedHealthReader
{
    private const int ErrorCancelled = 1223; // user clicked "No" on the UAC prompt
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(2);

    private readonly string _helperPath = Path.Combine(AppContext.BaseDirectory, HelperProtocol.HelperExeName);

    public async Task<ElevatedHealthResult> ReadFullAsync(CancellationToken cancellationToken = default)
    {
        var (outcome, response, message) = await RunAsync(HelperProtocol.ReadHealth, cancellationToken);
        if (outcome != ElevatedOutcome.Success || response is null)
            return new ElevatedHealthResult(outcome, [], message);
        return response.Ok
            ? new ElevatedHealthResult(ElevatedOutcome.Success, response.Snapshots)
            : new ElevatedHealthResult(ElevatedOutcome.Failed, [], response.Error);
    }

    private async Task<(ElevatedOutcome, HelperResponse?, string?)> RunAsync(string command, CancellationToken ct)
    {
        if (!File.Exists(_helperPath))
            return (ElevatedOutcome.Failed, null, $"The helper program ({HelperProtocol.HelperExeName}) is missing from the PC Health folder.");

        string pipeName = HelperProtocol.PipePrefix + Guid.NewGuid().ToString("N");
        await using var server = new NamedPipeServerStream(pipeName, PipeDirection.In, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous);

        Process? helper;
        try
        {
            helper = Process.Start(new ProcessStartInfo(_helperPath)
            {
                UseShellExecute = true,   // required for the UAC "runas" prompt
                Verb = "runas",
                Arguments = $"{command} --pipe {pipeName}",
                WindowStyle = ProcessWindowStyle.Hidden,
            });
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
        {
            return (ElevatedOutcome.Declined, null, "Administrator permission wasn't given, so only basic health data is shown.");
        }
        if (helper is null) return (ElevatedOutcome.Failed, null, "The helper didn't start.");

        using (helper)
        using (var cts = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            cts.CancelAfter(Timeout);
            var connected = server.WaitForConnectionAsync(cts.Token);
            var exited = helper.WaitForExitAsync(cts.Token);
            try
            {
                if (await Task.WhenAny(connected, exited) != connected)
                    return (ElevatedOutcome.Failed, null, $"The helper stopped early (code {SafeExitCode(helper)}).");
                await connected;

                if (!GetNamedPipeClientProcessId(server.SafePipeHandle, out uint clientPid) || clientPid != helper.Id)
                    return (ElevatedOutcome.Failed, null, "An unexpected program connected to PC Health; the data was ignored.");

                var response = await JsonSerializer.DeserializeAsync<HelperResponse>(server, cancellationToken: cts.Token);
                return response is null
                    ? (ElevatedOutcome.Failed, null, "The helper sent an empty answer.")
                    : (ElevatedOutcome.Success, response, null);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return (ElevatedOutcome.Failed, null, "The helper took too long to answer.");
            }
            catch (Exception ex) when (ex is IOException or JsonException)
            {
                return (ElevatedOutcome.Failed, null, "Couldn't read the helper's answer: " + ex.Message);
            }
        }
    }

    private static string SafeExitCode(Process p)
    {
        try { return p.ExitCode.ToString(); } catch (InvalidOperationException) { return "unknown"; }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeClientProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint processId);
}
