using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using PCHealth.Core;

namespace PCHealth.Platform.Elevation;

/// <summary>
/// Starts PCHealth.Helper.exe through UAC and keeps a two-way named pipe open to it, so one
/// "Yes" covers a batch of admin actions. The main app never runs elevated. The pipe name is
/// random, and the connecting process ID is checked against the helper that was started, so
/// no other program can answer in its place. The helper in turn checks that the pipe belongs
/// to PCHealth.exe.
/// </summary>
public sealed class ElevatedSessionFactory : IElevatedSessionFactory
{
    private const int ErrorCancelled = 1223; // user clicked "No" on the UAC prompt
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromMinutes(3);

    private readonly string _helperPath = Path.Combine(AppContext.BaseDirectory, HelperProtocol.HelperExeName);

    public async Task<ElevatedStart> StartAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(_helperPath))
            return new(ElevatedOutcome.Failed, null, $"The helper program ({HelperProtocol.HelperExeName}) is missing from the PC Health folder.");

        string pipeName = HelperProtocol.PipePrefix + Guid.NewGuid().ToString("N");
        var server = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous);

        Process? helper;
        try
        {
            helper = Process.Start(new ProcessStartInfo(_helperPath)
            {
                UseShellExecute = true, // required for the UAC "runas" prompt
                Verb = "runas",
                Arguments = $"{HelperProtocol.SessionArgument} --pipe {pipeName}",
                WindowStyle = ProcessWindowStyle.Hidden,
            });
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
        {
            await server.DisposeAsync();
            return new(ElevatedOutcome.Declined, null, "Administrator permission wasn't given, so nothing was changed.");
        }
        if (helper is null)
        {
            await server.DisposeAsync();
            return new(ElevatedOutcome.Failed, null, "The helper didn't start.");
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(ConnectTimeout);
        try
        {
            var connected = server.WaitForConnectionAsync(cts.Token);
            var exited = helper.WaitForExitAsync(cts.Token);
            if (await Task.WhenAny(connected, exited) != connected)
                return await Fail($"The helper stopped early (code {SafeExitCode(helper)}).");
            await connected;

            if (!GetNamedPipeClientProcessId(server.SafePipeHandle, out uint clientPid) || clientPid != helper.Id)
                return await Fail("An unexpected program connected to PC Health, so the connection was closed.");

            return new(ElevatedOutcome.Success, new ElevatedHelperSession(server, helper));
        }
        catch (OperationCanceledException)
        {
            return await Fail(cancellationToken.IsCancellationRequested ? "Cancelled." : "The helper didn't connect in time.");
        }
        catch (IOException ex)
        {
            return await Fail("Couldn't talk to the helper: " + ex.Message);
        }

        async Task<ElevatedStart> Fail(string message)
        {
            await server.DisposeAsync();
            try { if (!helper.HasExited) helper.Kill(); } catch (Exception e) when (e is InvalidOperationException or Win32Exception) { }
            helper.Dispose();
            return new(ElevatedOutcome.Failed, null, message);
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

/// <summary>One open helper session. Requests run one at a time.</summary>
internal sealed class ElevatedHelperSession : IElevatedSession
{
    private readonly NamedPipeServerStream _pipe;
    private readonly Process _helper;
    private readonly StreamReader _reader;
    private readonly StreamWriter _writer;
    private readonly SemaphoreSlim _busy = new(1, 1);
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private bool _broken;

    public ElevatedHelperSession(NamedPipeServerStream pipe, Process helper)
    {
        _pipe = pipe;
        _helper = helper;
        var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        _reader = new StreamReader(pipe, utf8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
        _writer = new StreamWriter(pipe, utf8, leaveOpen: true) { AutoFlush = true, NewLine = "\n" };
    }

    public bool IsAlive
    {
        get
        {
            if (_broken || !_pipe.IsConnected) return false;
            try { return !_helper.HasExited; } catch (InvalidOperationException) { return false; }
        }
    }

    public async Task<HelperResult> RunAsync(HelperRequest request, IProgress<string>? progress = null, CancellationToken cancellationToken = default)
    {
        await _busy.WaitAsync(cancellationToken);
        try
        {
            if (!IsAlive) return new HelperResult(false, "The administrator helper has closed.");
            await WriteAsync(request);

            // Cancelling asks the helper to stop; we still wait for its answer so the pipe stays in step.
            await using var reg = cancellationToken.Register(() => _ = WriteAsync(new HelperRequest(HelperProtocol.Cancel)));
            while (true)
            {
                string? line = await _reader.ReadLineAsync(CancellationToken.None);
                if (line is null)
                {
                    _broken = true;
                    return new HelperResult(false, "The administrator helper closed unexpectedly.");
                }
                var msg = JsonSerializer.Deserialize<HelperMessage>(line, HelperProtocol.Json);
                if (msg is null) continue;
                if (msg.Type == HelperMessage.ProgressType && msg.Text is { } t) progress?.Report(t);
                else if (msg.Type == HelperMessage.ResultType)
                    return msg.Result ?? new HelperResult(false, "The helper sent an empty answer.");
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or ObjectDisposedException)
        {
            _broken = true;
            return new HelperResult(false, "Lost contact with the administrator helper: " + ex.Message);
        }
        finally
        {
            _busy.Release();
        }
    }

    private async Task WriteAsync(HelperRequest request)
    {
        await _writeLock.WaitAsync();
        try
        {
            await _writer.WriteLineAsync(JsonSerializer.Serialize(request, HelperProtocol.Json));
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            _broken = true;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (IsAlive) await WriteAsync(new HelperRequest(HelperProtocol.Exit));
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await _helper.WaitForExitAsync(cts.Token);
        }
        catch (Exception ex) when (ex is OperationCanceledException or InvalidOperationException) { }
        _reader.Dispose();
        await _writer.DisposeAsync();
        await _pipe.DisposeAsync();
        _helper.Dispose();
    }
}
