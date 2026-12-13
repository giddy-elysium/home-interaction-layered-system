using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using PCHealth.Core;
using PCHealth.Core.Cleanup;
using PCHealth.Platform.Actions;
using PCHealth.Platform.Cleanup;
using PCHealth.Platform.Storage;

namespace PCHealth.Helper;

/// <summary>
/// PC Health's elevated helper. Started by PCHealth.exe through a UAC prompt, it connects back
/// over a named pipe and runs allow-listed requests one at a time until the app says "exit",
/// the app goes away, or nothing has been asked for 10 minutes.
/// Usage: PCHealth.Helper.exe session --pipe PCHealth-&lt;guid&gt;
/// </summary>
internal static class Program
{
    private const int ExitOk = 0;
    private const int ExitBadArguments = 2;
    private const int ExitUntrustedCaller = 3;
    private const int ExitPipeFailed = 4;

    private static async Task<int> Main(string[] args)
    {
        if (args.Length != 3
            || args[0] != HelperProtocol.SessionArgument
            || args[1] != "--pipe"
            || !HelperProtocol.IsValidPipeName(args[2]))
        {
            return ExitBadArguments;
        }

        await using var pipe = new NamedPipeClientStream(".", args[2], PipeDirection.InOut, PipeOptions.Asynchronous);
        try
        {
            await pipe.ConnectAsync(TimeSpan.FromSeconds(15), CancellationToken.None);
        }
        catch (Exception ex) when (ex is TimeoutException or IOException)
        {
            return ExitPipeFailed;
        }

        // Only talk to the real PC Health app sitting next to this helper.
        if (!ServerIsPcHealth(pipe)) return ExitUntrustedCaller;

        var session = new Session(pipe);
        try
        {
            await session.RunAsync();
        }
        catch (IOException)
        {
            return ExitPipeFailed;
        }
        return ExitOk;
    }

    private sealed class Session
    {
        private readonly StreamReader _reader;
        private readonly StreamWriter _writer;
        private readonly SemaphoreSlim _writeLock = new(1, 1);
        private readonly Channel<HelperRequest> _queue = Channel.CreateUnbounded<HelperRequest>();
        private readonly CleanupEngine _cleanup;
        private CancellationTokenSource? _current;

        public Session(Stream pipe)
        {
            var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            _reader = new StreamReader(pipe, utf8, false, leaveOpen: true);
            _writer = new StreamWriter(pipe, utf8, leaveOpen: true) { AutoFlush = true, NewLine = "\n" };
            var paths = KnownPaths.Current;
            _cleanup = new CleanupEngine(paths, PathGuard.Default(paths), CleanupScope.Machine);
        }

        public async Task RunAsync()
        {
            var reading = ReadLoopAsync();
            while (true)
            {
                HelperRequest request;
                using (var idle = new CancellationTokenSource(HelperProtocol.IdleTimeout))
                {
                    try
                    {
                        if (!await _queue.Reader.WaitToReadAsync(idle.Token)) break; // app said exit or went away
                        request = await _queue.Reader.ReadAsync(CancellationToken.None);
                    }
                    catch (OperationCanceledException)
                    {
                        break; // idle too long
                    }
                }

                using var cts = new CancellationTokenSource();
                Volatile.Write(ref _current, cts);
                HelperResult result;
                try
                {
                    result = await HandleAsync(request, cts.Token);
                }
                catch (OperationCanceledException)
                {
                    result = new HelperResult(false, "Cancelled. Anything already finished stays done.");
                }
                catch (Exception ex)
                {
                    result = new HelperResult(false, ex.Message);
                }
                Volatile.Write(ref _current, null);
                await SendAsync(HelperMessage.Done(result));
            }
            _queue.Writer.TryComplete();
            await Task.WhenAny(reading, Task.Delay(100));
        }

        private async Task ReadLoopAsync()
        {
            try
            {
                while (await _reader.ReadLineAsync() is { } line)
                {
                    HelperRequest? req;
                    try { req = JsonSerializer.Deserialize<HelperRequest>(line, HelperProtocol.Json); }
                    catch (JsonException) { continue; }
                    if (req is null || !HelperProtocol.AllowedCommands.Contains(req.Command)) continue;

                    if (req.Command == HelperProtocol.Cancel) { try { Volatile.Read(ref _current)?.Cancel(); } catch (ObjectDisposedException) { } }
                    else if (req.Command == HelperProtocol.Exit) break;
                    else _queue.Writer.TryWrite(req);
                }
            }
            catch (IOException) { }
            finally
            {
                try { Volatile.Read(ref _current)?.Cancel(); } catch (ObjectDisposedException) { }
                _queue.Writer.TryComplete();
            }
        }

        private Task SendAsync(HelperMessage message) => WriteAsync(JsonSerializer.Serialize(message, HelperProtocol.Json));

        private void Progress(string text) => _ = WriteAsync(JsonSerializer.Serialize(HelperMessage.Progress(text), HelperProtocol.Json));

        private async Task WriteAsync(string line)
        {
            await _writeLock.WaitAsync();
            try { await _writer.WriteLineAsync(line); }
            catch (IOException) { }
            finally { _writeLock.Release(); }
        }

        private async Task<HelperResult> HandleAsync(HelperRequest req, CancellationToken ct)
        {
            switch (req.Command)
            {
                case HelperProtocol.ReadHealth:
                    return new HelperResult(true, Snapshots: await Task.Run(ElevatedSmartReader.ReadAll, ct));

                case HelperProtocol.PreviewSystemCleanup:
                {
                    var previews = new List<CleanupPreview>();
                    foreach (var id in RequestedCategories(req))
                    {
                        Progress($"Measuring {Name(id)}…");
                        previews.Add(await _cleanup.PreviewAsync(id, ct));
                    }
                    return new HelperResult(true, Previews: previews);
                }

                case HelperProtocol.ApplySystemCleanup:
                {
                    var ids = RequestedCategories(req);
                    bool needsRp = req.RestorePointFirst || _cleanup.Categories.Any(c => ids.Contains(c.Id) && c.NeedsRestorePoint);
                    var (rp, stop) = RestorePointGate(needsRp, req, "PC Health cleanup");
                    if (stop is not null) return stop;

                    var outcomes = new List<CleanupOutcome>();
                    foreach (var id in ids)
                    {
                        ct.ThrowIfCancellationRequested();
                        Progress($"Cleaning {Name(id)}…");
                        outcomes.Add(await _cleanup.ApplyAsync(id, Progress, ct));
                    }
                    return new HelperResult(outcomes.All(o => o.Ok), Cleanup: outcomes, RestorePoint: rp, BytesFreed: outcomes.Sum(o => o.BytesFreed));
                }

                case HelperProtocol.CreateRestorePoint:
                {
                    Progress("Creating a restore point…");
                    var rp = RestorePoints.Create("PC Health checkpoint");
                    return new HelperResult(rp.Status != RestorePointStatus.Failed, rp.Status == RestorePointStatus.Failed ? rp.Message : null, RestorePoint: rp);
                }

                case HelperProtocol.Retrim or HelperProtocol.AnalyzeFragmentation or HelperProtocol.OptimizeHdd
                    or HelperProtocol.ChkdskScan or HelperProtocol.ScheduleBootCheck:
                    return await MaintenanceTools.RunAsync(req, Progress, ct);

                case HelperProtocol.SetHibernation:
                {
                    var (rp, stop) = RestorePointGate(true, req, "PC Health: hibernation " + req.Option);
                    if (stop is not null) return stop;
                    return await SystemFileActions.SetHibernationAsync(req.Option, Progress, ct) with { RestorePoint = rp };
                }

                case HelperProtocol.MovePagefile:
                {
                    var (rp, stop) = RestorePointGate(true, req, "PC Health: move pagefile");
                    if (stop is not null) return stop;
                    return await SystemFileActions.MovePagefileAsync(req.Volume, ct) with { RestorePoint = rp };
                }

                case HelperProtocol.ResetPagefile:
                {
                    var (rp, stop) = RestorePointGate(true, req, "PC Health: reset pagefile");
                    if (stop is not null) return stop;
                    return SystemFileActions.ResetPagefile() with { RestorePoint = rp };
                }

                default:
                    return new HelperResult(false, "Unknown command.");
            }
        }

        /// <summary>
        /// Makes a restore point when one is needed (always for configuration changes). If that
        /// fails, stops unless the user already agreed to go ahead without one.
        /// </summary>
        private (RestorePointOutcome? Outcome, HelperResult? Stop) RestorePointGate(bool needed, HelperRequest req, string description)
        {
            if (!needed && !HelperProtocol.AlwaysNeedsRestorePoint(req.Command)) return (null, null);
            Progress("Creating a restore point first…");
            var rp = RestorePoints.Create(description);
            if (rp.Status == RestorePointStatus.Failed && !req.AllowWithoutRestorePoint)
                return (rp, new HelperResult(false, "No restore point could be made, so nothing was changed. " + rp.Message, RestorePoint: rp));
            return (rp, null);
        }

        private List<string> RequestedCategories(HelperRequest req)
        {
            var allowed = _cleanup.Categories.Select(c => c.Id).ToHashSet();
            return (req.Categories ?? []).Where(allowed.Contains).Distinct().ToList();
        }

        private string Name(string id) => _cleanup.Categories.FirstOrDefault(c => c.Id == id)?.Name ?? id;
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
