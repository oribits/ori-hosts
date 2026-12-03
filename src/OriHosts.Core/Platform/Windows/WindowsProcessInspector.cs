using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace OriHosts.Platform.Windows;

/// <summary>Reads the process table with one snapshot and one short-lived handle per process. Needs no admin rights.</summary>
[SupportedOSPlatform("windows")]
public sealed unsafe class WindowsProcessInspector : IProcessInspector
{
    public IReadOnlyDictionary<int, ProcessInfo> Snapshot()
    {
        var table = new Dictionary<int, ProcessInfo>();
        nint snapshot = NativeMethods.CreateToolhelp32Snapshot(NativeMethods.SnapProcess, 0);
        if (snapshot == NativeMethods.InvalidHandle) {
            throw new InvalidOperationException($"Could not read the process table (error {Marshal.GetLastPInvokeError()}).");
        }

        try {
            var entry = new NativeMethods.ProcessEntry32 { Size = (uint)sizeof(NativeMethods.ProcessEntry32) };
            if (!NativeMethods.Process32First(snapshot, &entry)) {
                return table;
            }

            do {
                int pid = (int)entry.ProcessId;
                if (pid == 0) {
                    continue;
                }

                var info = new ProcessInfo {
                    Pid = pid,
                    ParentPid = (int)entry.ParentProcessId,
                    Name = new string(entry.ExeFile),
                    Threads = (int)entry.Threads,
                };
                table[pid] = Describe(info);
            }
            while (NativeMethods.Process32Next(snapshot, &entry));
        }
        finally {
            NativeMethods.CloseHandle(snapshot);
        }

        return table;
    }

    /// <summary>Adds what only the process itself can tell; a process that refuses keeps the basics.</summary>
    private static ProcessInfo Describe(ProcessInfo info)
    {
        nint handle = NativeMethods.OpenProcess(NativeMethods.ProcessQueryLimitedInformation, false, (uint)info.Pid);
        if (handle == 0) {
            return info;
        }

        try {
            DateTime? started = null;
            TimeSpan? cpu = null;
            if (NativeMethods.GetProcessTimes(handle, out long creation, out _, out long kernel, out long user)) {
                started = DateTime.FromFileTime(creation);
                cpu = TimeSpan.FromTicks(kernel + user);
            }

            var counters = new NativeMethods.ProcessMemoryCounters { Size = (uint)sizeof(NativeMethods.ProcessMemoryCounters) };
            long workingSet = NativeMethods.GetProcessMemoryInfo(handle, &counters, counters.Size) ? (long)counters.WorkingSetSize : 0;
            NativeMethods.GetProcessHandleCount(handle, out uint handles);

            return info with {
                ExecutablePath = ImagePath(handle),
                RawCommandLine = CommandLine(handle),
                Started = started,
                CpuTime = cpu,
                WorkingSetBytes = workingSet,
                Handles = (int)handles,
            };
        }
        finally {
            NativeMethods.CloseHandle(handle);
        }
    }

    private static string? ImagePath(nint handle)
    {
        const int Capacity = 32768;
        char[] buffer = new char[Capacity];
        uint size = (uint)Capacity;
        fixed (char* p = buffer) {
            return NativeMethods.QueryFullProcessImageName(handle, 0, p, ref size) ? new string(p, 0, (int)size) : null;
        }
    }

    private static string? CommandLine(nint handle)
    {
        // The first call reports the size needed; the buffer then holds a UNICODE_STRING followed by its text.
        NativeMethods.NtQueryInformationProcess(handle, NativeMethods.ProcessCommandLineInformation, null, 0, out uint needed);
        if (needed == 0 || needed > 1 << 20) {
            return null;
        }

        byte[] buffer = new byte[needed];
        fixed (byte* p = buffer) {
            int status = NativeMethods.NtQueryInformationProcess(handle, NativeMethods.ProcessCommandLineInformation, p, needed, out _);
            if (status != 0) {
                return null;
            }

            var text = (NativeMethods.UnicodeString*)p;
            return text->Buffer is null ? null : new string(text->Buffer, 0, text->Length / sizeof(char));
        }
    }
}
