using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using OriHosts.Logs;
using OriHosts.Platform.Windows;
using OriHosts.State;

namespace OriHosts.Launch;

/// <summary>
/// Owns one host for as long as it runs: starts it, writes its output to the log, records its state, and when
/// asked to stop gives it Ctrl+C and time to finish before ending it.
/// </summary>
public sealed class Supervisor
{
    public const string StopRequest = "stop";
    public const string PingRequest = "ping";
    private const long MaxLogBytes = 20 * 1024 * 1024;

    private readonly LaunchPlan _plan;
    private readonly RunStateStore _states;
    private readonly TaskCompletionSource _stopRequested = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly DateTimeOffset _started = DateTimeOffset.Now;

    // What the record says, kept here so that a change of phase (from the output's thread) and the start and end of
    // the run (from this one) each write the whole record.
    private readonly Lock _record = new();
    private int _childPid;
    private string? _pipe;
    private bool _recorded;
    private bool _exited;
    private int? _exitCode;
    private string? _phase;
    private DateTimeOffset? _phaseAt;
    private bool _lastBuildFailed;
    private DateTimeOffset? _rebuildAt;
    private bool _phaseAssumed;
    private bool _behind;   // the last write of the record failed

    public Supervisor(LaunchPlan plan)
    {
        _plan = plan;
        _states = new RunStateStore(plan.StateDirectory);
        if (plan.Watch) {
            _phase = WatchPhase.Building;
            _phaseAt = _started;
        }
    }

    public static string PipeNameFor(string id, int supervisorPid) => $"orihosts-{id}-{supervisorPid}";

    public async Task<int> RunAsync()
    {
        // The Ctrl+C sent to the host arrives here too: this process must outlive it to record how the host ended.
        Console.CancelKeyPress += (_, e) => e.Cancel = true;

        using var log = new LogSink(_plan.Log, _plan.ErrorLog, MaxLogBytes, _plan.Watch ? OnWatch : null);

        // Under watch, every second: a change whose end watch did not say in words this tool knows is taken as done once
        // it falls quiet (WatchPhaseTracker.QuietTime), and a record that could not be written is tried again.
        using Timer? settle = _plan.Watch ? new Timer(_ => Tick(log), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1)) : null;
        var start = new ProcessStartInfo(_plan.File) {
            WorkingDirectory = _plan.WorkingDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (string argument in _plan.Arguments) {
            start.ArgumentList.Add(argument);
        }

        foreach ((string? name, string? value) in _plan.Environment) {
            start.Environment[name] = value;
        }

        using var child = new Process { StartInfo = start, EnableRaisingEvents = true };
        var exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        child.Exited += (_, _) => exited.TrySetResult();
        child.OutputDataReceived += (_, e) => log.Write(e.Data, error: false);
        child.ErrorDataReceived += (_, e) => log.Write(e.Data, error: true);

        // Where this run begins in the log, for 'orihosts logs --since start'.
        log.Mark(LogMarker.Start, _plan.Name);

        // A record at once, before the host's process: from the moment the plan file is taken, 'wait' and 'start' can
        // tell that this run is on its way.
        Save(0, exited: false, exitCode: null);
        try {
            child.Start();
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) {
            log.Write($"orihosts: could not start {_plan.File}: {e.Message}", error: true);
            Save(0, exited: true, exitCode: -1);
            return 1;
        }

        using KillOnCloseJob? job = OperatingSystem.IsWindows() ? KillOnCloseJob.TryAttach(child) : null;
        child.BeginOutputReadLine();
        child.BeginErrorReadLine();

        string pipe = PipeNameFor(_plan.Id, Environment.ProcessId);
        Save(child.Id, exited: false, exitCode: null, pipe);
        using var listening = new CancellationTokenSource();
        Task listener = ListenAsync(pipe, listening.Token);

        await Task.WhenAny(exited.Task, _stopRequested.Task).ConfigureAwait(false);
        if (!exited.Task.IsCompleted) {
            await StopChildAsync(child, exited.Task).ConfigureAwait(false);
        }

        // Build servers started under the host may hold its output open for ever: wait a moment, not for the end.
        await Task.Delay(300).ConfigureAwait(false);
        int exitCode = child.HasExited ? child.ExitCode : -1;
        // The last record says how the host ended: worth a few more tries than a change of phase.
        Save(child.Id, exited: true, exitCode, tries: 8);
        await listening.CancelAsync().ConfigureAwait(false);
        await listener.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        return exitCode;
    }

    private async Task StopChildAsync(Process child, Task exited)
    {
        var grace = TimeSpan.FromSeconds(Math.Max(0, _plan.GraceSeconds));
        if (OperatingSystem.IsWindows() && grace > TimeSpan.Zero) {
            // Everything on this hidden console gets what a terminal's Ctrl+C would give it.
            NativeMethods.GenerateConsoleCtrlEvent(NativeMethods.CtrlCEvent, 0);
            await exited.WaitAsync(grace).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }

        if (!exited.IsCompleted) {
            try {
                child.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException) {
                // Ended between the check and the kill.
            }

            await exited.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    private async Task ListenAsync(string pipeName, CancellationToken cancellation)
    {
        while (!cancellation.IsCancellationRequested) {
            try {
                var server = new NamedPipeServerStream(
                    pipeName,
                    PipeDirection.InOut,
                    1,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await using (server.ConfigureAwait(false)) {
                    await server.WaitForConnectionAsync(cancellation).ConfigureAwait(false);
                    using var reader = new StreamReader(server, Encoding.UTF8, false, 256, leaveOpen: true);
                    var writer = new StreamWriter(server, new UTF8Encoding(false), 256, leaveOpen: true) { AutoFlush = true };
                    await using (writer.ConfigureAwait(false)) {
                        string? request = await reader.ReadLineAsync(cancellation).ConfigureAwait(false);
                        if (request == StopRequest) {
                            await writer.WriteLineAsync("stopping").ConfigureAwait(false);
                            _stopRequested.TrySetResult();
                        }
                        else {
                            await writer.WriteLineAsync(request == PingRequest ? "pong" : "unknown").ConfigureAwait(false);
                        }
                    }
                }
            }
            catch (OperationCanceledException) {
                return;
            }
            catch (IOException) {
                // A caller that hung up early; listen for the next.
            }
        }
    }

    private void Save(int childPid, bool exited, int? exitCode, string? pipe = null, int tries = 1)
    {
        lock (_record) {
            _childPid = childPid;
            _exited = exited;
            _exitCode = exitCode;
            _pipe = pipe;
            _recorded = true;
            Write(tries);
        }
    }

    /// <summary>
    /// Under dotnet watch: the output says the phase changed, or a rebuild began (at its <see cref="WatchChange.RebuildAt"/>,
    /// the time of its mark). The record is written again only then, not for every line, and not before the run's first
    /// record or after its last. Runs on the output's threads: it never throws.
    /// </summary>
    private void OnWatch(WatchChange change)
    {
        lock (_record) {
            // A rebuild is a new building phase, even when the one before was building too: after the first start,
            // which watch does not report, the record still says building.
            if (change.Phase != _phase || change.LastBuildFailed != _lastBuildFailed || change.RebuildAt is not null) {
                _phase = change.Phase;
                _phaseAt = DateTimeOffset.Now;
                _lastBuildFailed = change.LastBuildFailed;
            }

            _phaseAssumed = change.Assumed;
            _rebuildAt = change.RebuildAt ?? _rebuildAt;
            if (_recorded && !_exited) {
                Write();
            }
        }
    }

    private void Tick(LogSink log)
    {
        log.Settle();
        lock (_record) {
            if (_behind && _recorded && !_exited) {
                Write();
            }
        }
    }

    /// <summary>
    /// Writes the record as this supervisor knows it now. A record that cannot be written (a reader, an indexer or a
    /// virus scanner holds the file past the store's tries) costs this one update, never the host: the next change of
    /// phase, the next second under watch, and the end of the run write the whole record again. Called under
    /// <see cref="_record"/>.
    /// </summary>
    private bool Write(int tries = 1)
    {
        for (int attempt = 1; ; attempt++) {
            try {
                _states.Save(Current());
                _behind = false;
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
                if (attempt >= tries) {
                    _behind = true;
                    return false;
                }

                Thread.Sleep(250);
            }
        }
    }

    private RunState Current() =>
        new() {
            Id = _plan.Id,
            Name = _plan.Name,
            Project = _plan.Project,
            WorkingDirectory = _plan.WorkingDirectory,
            Profile = _plan.Profile,
            Watch = _plan.Watch,
            Log = _plan.Log,
            ErrorLog = _plan.ErrorLog,
            Started = _started,
            SupervisorPid = Environment.ProcessId,
            ChildPid = _childPid,
            Pipe = _pipe,
            Exited = _exited,
            ExitCode = _exitCode,
            Phase = _phase,
            PhaseAt = _phaseAt,
            LastBuildFailed = _lastBuildFailed,
            RebuildAt = _rebuildAt,
            PhaseAssumed = _phaseAssumed,
        };

    /// <summary>Asks a running supervisor to stop its host. True when it answered.</summary>
    public static async Task<bool> RequestStopAsync(string pipeName, TimeSpan timeout)
    {
        try {
            var client = new NamedPipeClientStream(
                ".",
                pipeName,
                PipeDirection.InOut,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await using (client.ConfigureAwait(false)) {
                using var limit = new CancellationTokenSource(timeout);
                await client.ConnectAsync(limit.Token).ConfigureAwait(false);
                var writer = new StreamWriter(client, new UTF8Encoding(false), 256, leaveOpen: true) { AutoFlush = true };
                await using (writer.ConfigureAwait(false)) {
                    using var reader = new StreamReader(client, Encoding.UTF8, false, 256, leaveOpen: true);
                    await writer.WriteLineAsync(StopRequest).ConfigureAwait(false);
                    return await reader.ReadLineAsync(limit.Token).ConfigureAwait(false) == "stopping";
                }
            }
        }
        catch (Exception e) when (e is OperationCanceledException or IOException or TimeoutException or UnauthorizedAccessException) {
            return false;
        }
    }

    /// <summary>
    /// Writes the host's output: everything to the log, errors also to the error log, both capped in size. Every line
    /// gets the time it came (see <see cref="LogLine"/>); under <c>dotnet watch</c> a mark goes before each rebuild, and
    /// a change of phase or a rebuild is passed on for the record. It is called on the output's threads, where an
    /// exception would end the supervisor and the host with it: a line that cannot be written is lost, nothing more.
    /// </summary>
    internal sealed class LogSink : IDisposable
    {
        private readonly Lock _gate = new();
        private readonly string _logPath;
        private readonly string _errorPath;
        private readonly long _maxBytes;
        private readonly LineStamper _logStamper = new();
        private readonly LineStamper _errorStamper = new();
        private readonly RebuildDetector? _rebuilds;
        private readonly WatchPhaseTracker? _phases;
        private readonly Action<WatchChange>? _onWatch;

        // Null while a log cannot be opened (again, after it was moved aside): every line tries to open it.
        private StreamWriter? _log;
        private StreamWriter? _errors;

        // onWatch: under dotnet watch, what to tell when the phase changes or a rebuild begins; null without watch.
        public LogSink(string logPath, string errorPath, long maxBytes, Action<WatchChange>? onWatch)
        {
            _logPath = logPath;
            _errorPath = errorPath;
            _maxBytes = maxBytes;
            _onWatch = onWatch;
            _rebuilds = onWatch is null ? null : new RebuildDetector();
            _phases = onWatch is null ? null : new WatchPhaseTracker();
            Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
            _log = Open(logPath);
            _errors = Open(errorPath);
        }

        /// <summary>One line of the host's output, as it came, from either stream.</summary>
        public void Write(string? line, bool error)
        {
            if (line is null) {
                return;
            }

            lock (_gate) {
                DateTimeOffset now = DateTimeOffset.UtcNow;
                bool rebuild = _rebuilds?.BeginsRebuild(line) == true;
                if (rebuild) {
                    _log = Append(_log, _logPath, _logStamper, LogLine.MarkerText(LogMarker.Rebuild), now);
                }

                _log = Append(_log, _logPath, _logStamper, line, now);
                if (error) {
                    _errors = Append(_errors, _errorPath, _errorStamper, line, now);
                }

                if (_phases?.Read(line, now) == true || rebuild) {
                    _onWatch!(new WatchChange(_phases!.Phase, _phases.LastBuildFailed, rebuild ? now : null, _phases.Assumed));
                }
            }
        }

        /// <summary>Under watch, gives up a change that watch has fallen quiet about (<see cref="WatchPhaseTracker.Settle"/>).</summary>
        public void Settle()
        {
            lock (_gate) {
                if (_phases?.Settle(DateTimeOffset.UtcNow) == true) {
                    _onWatch!(new WatchChange(_phases.Phase, _phases.LastBuildFailed, null, _phases.Assumed));
                }
            }
        }

        /// <summary>A line of the supervisor's own in the log: a mark a reader can find (orihosts: start shop).</summary>
        public void Mark(LogMarker marker, string? name = null)
        {
            lock (_gate) {
                _log = Append(_log, _logPath, _logStamper, LogLine.MarkerText(marker, name), DateTimeOffset.UtcNow);
            }
        }

        private StreamWriter? Append(StreamWriter? writer, string path, LineStamper stamper, string line, DateTimeOffset now)
        {
            try {
                if (writer is not null && writer.BaseStream.Length > _maxBytes) {
                    writer.Dispose();
                    writer = null;
                    try {
                        File.Move(path, LogNames.Previous(path), overwrite: true);
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
                        // A reader holds the log: keep appending to it and try again later.
                    }
                }

                writer ??= Open(path);
                writer.Write(stamper.Apply(line + writer.NewLine, now));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ObjectDisposedException) {
                // A line that cannot be written is lost; the host it came from is not. A log that could not be opened
                // is tried again with the next line.
            }

            return writer;
        }

        private static StreamWriter Open(string path) =>
            new(
                new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete),
                new UTF8Encoding(false)) { AutoFlush = true };

        public void Dispose()
        {
            lock (_gate) {
                _log?.Dispose();
                _errors?.Dispose();
            }
        }
    }

    /// <summary>What the output under watch says now: the phase, whether the last change built, when a rebuild began.</summary>
    internal readonly record struct WatchChange(string Phase, bool LastBuildFailed, DateTimeOffset? RebuildAt, bool Assumed);

    /// <summary>A job that ends every process in it when this supervisor ends, however it ends: no orphans.</summary>
    [SupportedOSPlatform("windows")]
    private sealed unsafe class KillOnCloseJob : IDisposable
    {
        private readonly nint _handle;

        private KillOnCloseJob(nint handle) => _handle = handle;

        public static KillOnCloseJob? TryAttach(Process process)
        {
            nint handle = NativeMethods.CreateJobObject(0, 0);
            if (handle == 0) {
                return null;
            }

            var limits = new NativeMethods.JobExtendedLimitInformation();
            limits.BasicLimitInformation.LimitFlags = NativeMethods.JobObjectLimitKillOnJobClose;
            uint size = (uint)sizeof(NativeMethods.JobExtendedLimitInformation);
            if (!NativeMethods.SetInformationJobObject(handle, NativeMethods.JobObjectExtendedLimitInformation, &limits, size) ||
                !NativeMethods.AssignProcessToJobObject(handle, process.Handle)) {
                _ = Marshal.GetLastPInvokeError();
                NativeMethods.CloseHandle(handle);
                return null;
            }

            return new KillOnCloseJob(handle);
        }

        public void Dispose() => NativeMethods.CloseHandle(_handle);
    }
}

public static class LogNames
{
    /// <summary>Where a log goes when a newer one takes its place: name.log becomes name.previous.log.</summary>
    public static string Previous(string logPath) =>
        logPath.EndsWith(".log", StringComparison.OrdinalIgnoreCase) ? logPath[..^4] + ".previous.log" : logPath + ".previous";
}
