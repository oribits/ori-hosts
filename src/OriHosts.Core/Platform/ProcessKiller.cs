using System.ComponentModel;
using System.Diagnostics;

namespace OriHosts.Platform;

/// <summary>Ends a process with everything it started. Works the same on every system .NET runs on.</summary>
public sealed class ProcessKiller : IProcessKiller
{
    public bool IsRunning(int pid)
    {
        try {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (ArgumentException) {
            return false;
        }
        catch (InvalidOperationException) {
            return false;
        }
        catch (Win32Exception) {
            return true;   // it is there, but we may not look at it
        }
    }

    public bool KillTree(int pid, TimeSpan wait) => KillTree(pid, wait, null);

    public bool KillTree(int pid, TimeSpan wait, DateTime? started)
    {
        try {
            using var process = Process.GetProcessById(pid);
            if (started is { } expected && (process.StartTime - expected).Duration() > TimeSpan.FromSeconds(2)) {
                return true;   // the process that was meant has ended; this pid now belongs to another
            }

            process.Kill(entireProcessTree: true);
            process.WaitForExit(wait);
        }
        catch (ArgumentException) {
            return true;   // already gone
        }
        catch (InvalidOperationException) {
            return true;
        }
        catch (Win32Exception) {
            return !IsRunning(pid);
        }
        catch (AggregateException) {
            // Some of the tree could not be ended; what matters is whether the process itself is gone.
        }

        return !IsRunning(pid);
    }
}
