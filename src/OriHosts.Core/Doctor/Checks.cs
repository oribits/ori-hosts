using OriHosts.Config;
using OriHosts.Discovery;
using OriHosts.Housekeeping;
using OriHosts.Io;
using OriHosts.Lifecycle;
using OriHosts.Platform;
using OriHosts.Security;
using OriHosts.State;
using OriHosts.Tools;

namespace OriHosts.Doctor;

internal sealed class SummaryCheck : ICheck
{
    public IEnumerable<Finding> Run(DoctorContext context)
    {
        // The count is the one 'list' shows; the checks below also look at .NET apps outside the roots.
        int managed = context.Hosts.Count(h => context.ManagedPids?.Contains(h.Pid) ?? true);
        int others = context.Hosts.Count - managed;
        int count = context.Catalog.Entries.Count;
        string beyond = others == 0 ? "" : $" {others} more outside the roots (see 'orihosts list --all').";
        yield return new Finding(
            Section.Hosts,
            Severity.Ok,
            $"{managed} running, {count} {(count == 1 ? "project" : "projects")} in the catalog.{beyond}");
    }
}

internal sealed class ProtectedDownCheck : ICheck
{
    public IEnumerable<Finding> Run(DoctorContext context)
    {
        foreach (ProtectedHostConfig guard in context.Config.Protected) {
            RunningHost? host = context.Hosts.FirstOrDefault(h => h.Guard == guard);
            yield return host switch {
                null => new Finding(Section.Hosts, Severity.Problem, $"{guard.Name} is not running. {guard.Note}".TrimEnd()),
                { Status: not HostStatus.Up } => new Finding(
                    Section.Hosts,
                    Severity.Warning,
                    $"{guard.Name} runs (pid {host.Pid}) but answers {DoctorRunner.StatusText(host)}."),
                _ => new Finding(Section.Hosts, Severity.Ok, $"{guard.Name} is up ({host.Health?.Code}, {host.Health?.Ms} ms)."),
            };
        }
    }
}

internal sealed class UnhealthyCheck : ICheck
{
    public IEnumerable<Finding> Run(DoctorContext context) =>
        context.Hosts
            .Where(h => !h.Protected && h.Status is HostStatus.Error or HostStatus.NoAnswer or HostStatus.Slow)
            .Select(h => new Finding(Section.Hosts, Severity.Warning, $"{h.Name} (pid {h.Pid}) answers: {DoctorRunner.StatusText(h)}"));
}

internal sealed class ExposedCheck : ICheck
{
    public IEnumerable<Finding> Run(DoctorContext context) =>
        context.Hosts.Where(h => h.Exposed)
            .Select(h => new Finding(
                Section.Hosts,
                Severity.Warning,
                $"{h.Name} (pid {h.Pid}) listens on every network interface, not only localhost."));
}

internal sealed class WorktreeHostCheck : ICheck
{
    public IEnumerable<Finding> Run(DoctorContext context) =>
        context.Hosts.Where(h => h.Kind == HostKind.Worktree)
            .Select(h => new Finding(
                Section.Hosts,
                Severity.Warning,
                $"{h.Name} (pid {h.Pid}) runs from a worktree: " +
                $"up {DoctorRunner.Span(h.Uptime(context.Now) ?? TimeSpan.Zero)}. Forgotten?"));
}

internal sealed class LongRunningCheck : ICheck
{
    public IEnumerable<Finding> Run(DoctorContext context) =>
        context.Hosts
            .Where(h => !h.Protected && h.Uptime(context.Now) is { } up && up.TotalDays >= context.Config.Doctor.LongRunningDays)
            .Select(h => new Finding(
                Section.Hosts,
                Severity.Warning,
                $"{h.Name} (pid {h.Pid}) has been up {DoctorRunner.Span(h.Uptime(context.Now)!.Value)}."));
}

/// <summary>
/// A host under dotnet watch whose code did not build (with no app, or with an app on the code from before the change),
/// or whose app ended and waits for a change. A pending host is not also an orphan launcher: its pid is a host's.
/// </summary>
internal sealed class WatchBuildCheck : ICheck
{
    public IEnumerable<Finding> Run(DoctorContext context)
    {
        foreach (RunningHost host in context.Hosts) {
            string? said = host switch {
                { Status: HostStatus.BuildFailed } =>
                    "did not build under dotnet watch and no app runs; it waits for a fix.",
                { LastBuildFailed: true } =>
                    "runs, but its last change did not build: the app goes on with the code from before it.",
                { Status: HostStatus.Waiting } =>
                    "has no app: it ended, and dotnet watch waits for a file to change before it starts it again.",
                _ => null,
            };
            if (said is not null) {
                yield return new Finding(
                    Section.Hosts,
                    Severity.Warning,
                    $"{host.Name} (pid {host.Pid}) {said} 'orihosts logs {host.Name}' shows why.");
            }
        }
    }
}

/// <summary>
/// A dotnet run or watch with no running app under it: building, or left behind. dotnet watch starts a chain (dotnet
/// watch, its dotnet-watch.dll, a dotnet run, then the app), so a launcher anywhere above a host, or below the launcher
/// or pending host a host is known by, belongs to that host.
/// </summary>
internal sealed class OrphanLauncherCheck : ICheck
{
    public IEnumerable<Finding> Run(DoctorContext context)
    {
        var owners = context.Hosts.Select(h => h.Pid).Concat(context.Hosts.Select(h => h.Launcher.Pid).OfType<int>()).ToHashSet();
        var aboveHosts = context.Hosts.SelectMany(h => Ancestors(h.Pid, context.Processes)).ToHashSet();
        foreach (ProcessInfo? launcher in context.Processes.Values.Where(p => DotNetAppIdentifier.LauncherKind(p) is not null)) {
            if (aboveHosts.Contains(launcher.Pid) ||
                owners.Contains(launcher.Pid) ||
                Ancestors(launcher.Pid, context.Processes).Any(owners.Contains)) {
                continue;
            }

            string age = launcher.Started is { } started ? DoctorRunner.Span(context.Now - started) : "?";
            string command = Redactor.Redact(launcher.RawCommandLine).Value;
            yield return new Finding(
                Section.Hosts,
                Severity.Warning,
                $"pid {launcher.Pid} ({age}): a 'dotnet run/watch' with no running app — building, or left behind. " +
                $"{command[..Math.Min(110, command.Length)]}");
        }
    }

    /// <summary>The processes above one, nearest first; a parent that started after its child reused the pid and ends it.</summary>
    private static IEnumerable<int> Ancestors(int pid, IReadOnlyDictionary<int, ProcessInfo> processes)
    {
        if (!processes.TryGetValue(pid, out ProcessInfo? current)) {
            yield break;
        }

        for (int depth = 0; depth < 8; depth++) {
            if (!processes.TryGetValue(current.ParentPid, out ProcessInfo? parent) || parent.Started > current.Started) {
                yield break;
            }

            yield return parent.Pid;
            current = parent;
        }
    }
}

/// <summary>A record of a started host whose supervisor is gone: 'tidy' removes it.</summary>
internal sealed class StaleStateCheck : ICheck
{
    public IEnumerable<Finding> Run(DoctorContext context)
    {
        int stale = context.States.Count(s => !RunLiveness.Runs(s, context.Killer.IsRunning, context.Processes));
        if (stale > 0) {
            yield return new Finding(
                Section.Hosts,
                Severity.Warning,
                $"{DoctorRunner.Count(stale, "record", "records")} of hosts that are no longer running: 'orihosts tidy' removes {(stale == 1 ? "it" : "them")}.");
        }
    }
}

internal sealed class PortClashCheck : ICheck
{
    public IEnumerable<Finding> Run(DoctorContext context)
    {
        var clashes = context.Catalog.Entries
            .SelectMany(e => e.Ports.Select(port => (Port: port, e.Name)))
            .GroupBy(c => c.Port)
            .Select(g => (
                Port: g.Key,
                Names: g.Select(c => c.Name)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Order(StringComparer.OrdinalIgnoreCase)
                    .ToList()))
            .Where(c => c.Names.Count > 1)
            .ToList();
        if (clashes.Count == 0) {
            yield return new Finding(Section.Ports, Severity.Ok, "No two projects claim the same port.");
            yield break;
        }

        // Ports claimed by the same projects go on one line: copies of one repository share all theirs.
        foreach (IGrouping<string, (int Port, List<string> Names)>? set in clashes
            .GroupBy(c => string.Join(", ", c.Names))
            .OrderBy(s => s.Min(c => c.Port))) {
            string ports = string.Join(", ", set.Select(c => c.Port).Order());
            yield return new Finding(
                Section.Ports,
                Severity.Warning,
                $"{(set.Count() > 1 ? $"Ports {ports} are" : $"Port {ports} is")} claimed by {set.Key}.");
        }
    }
}

/// <summary>A port a project claims that something else is listening on: the project cannot start there.</summary>
internal sealed class ClaimedPortHeldCheck : ICheck
{
    public IEnumerable<Finding> Run(DoctorContext context)
    {
        var claims = context.Catalog.Entries.SelectMany(e => e.Ports.Select(port => (Port: port, e.Name, e.ProjectDir))).ToList();
        foreach ((int Port, string Name, string ProjectDir) claim in claims.DistinctBy(c => c.Port).OrderBy(c => c.Port)) {
            if (context.Listeners.FirstOrDefault(l => l.Port == claim.Port) is not { } holder) {
                continue;
            }

            RunningHost? host = context.Hosts.FirstOrDefault(h => h.Pid == holder.Pid);
            string? hostDir = host?.Entry?.ProjectDir;
            bool heldByAClaimant = hostDir is not null && claims.Any(c => c.Port == claim.Port && PathUtil.SamePath(c.ProjectDir, hostDir));
            if (!heldByAClaimant) {
                string who = host?.Name ?? (context.Processes.TryGetValue(holder.Pid, out ProcessInfo? process) ? process.Name : "?");
                yield return new Finding(
                    Section.Ports,
                    Severity.Warning,
                    $"Port {claim.Port}, claimed by {claim.Name}, is held by {who} (pid {holder.Pid}): {claim.Name} can't start on it.");
            }
        }
    }
}

internal sealed class BuildServerMemoryCheck : ICheck
{
    public IEnumerable<Finding> Run(DoctorContext context)
    {
        IReadOnlyList<BuildServer> servers = BuildServers.Find(context.Processes);
        if (servers.Count == 0) {
            yield return new Finding(Section.Tooling, Severity.Ok, "No build server running.");
            yield break;
        }

        long mb = servers.Sum(s => s.MemoryMb);
        string kinds = string.Join(", ", servers.GroupBy(s => s.Kind).Select(g => $"{g.Count()} {g.Key}"));
        string line = $"{DoctorRunner.Count(servers.Count, "build server holds", "build servers hold")} {mb} MB ({kinds}).";
        yield return mb > context.Config.Doctor.BuildServerMemoryMb ?
            new Finding(Section.Tooling, Severity.Warning, $"{line} 'orihosts tidy' shuts them down.") :
            new Finding(Section.Tooling, Severity.Ok, line);
    }
}

internal sealed class DevCertCheck : ICheck
{
    public IEnumerable<Finding> Run(DoctorContext context)
    {
        CommandResult result = context.Runner.Run(
            DotnetLocator.Find(),
            ["dev-certs", "https", "--check", "--trust"],
            timeout: TimeSpan.FromSeconds(30));
        if (result.ExitCode == -1) {
            // Not an answer about the certificate: dotnet did not start, or did not finish in time.
            yield return new Finding(
                Section.Tooling,
                Severity.Warning,
                $"The HTTPS developer certificate could not be checked: {result.Error} Is the .NET SDK on the PATH?");
            yield break;
        }

        yield return result.Succeeded ?
            new Finding(Section.Tooling, Severity.Ok, "The HTTPS developer certificate is valid and trusted.") :
            new Finding(
                Section.Tooling,
                Severity.Problem,
                $"The HTTPS developer certificate is missing, expired or untrusted (exit {result.ExitCode}): " +
                "dotnet dev-certs https --trust");
    }
}

internal sealed class CatalogFreshnessCheck : ICheck
{
    public IEnumerable<Finding> Run(DoctorContext context)
    {
        TimeSpan age = context.Now - context.Catalog.ScannedAt.LocalDateTime;
        var gone = context.Catalog.Entries.Where(e => !File.Exists(e.ProjectFile)).Select(e => e.Name).ToList();
        yield return gone.Count > 0 ?
            new Finding(
                Section.Tooling,
                Severity.Warning,
                $"{DoctorRunner.Count(gone.Count, "catalog project is", "catalog projects are")} gone ({string.Join(", ", gone)}): " +
                $"'orihosts scan' forgets {(gone.Count == 1 ? "it" : "them")}.") :
            age.TotalDays > context.Config.Doctor.CatalogMaxAgeDays ?
                new Finding(
                    Section.Tooling,
                    Severity.Warning,
                    $"The catalog was scanned {DoctorRunner.Span(age)} ago: 'orihosts scan' finds new projects.") :
                new Finding(Section.Tooling, Severity.Ok, $"The catalog was scanned {DoctorRunner.Span(age)} ago.");
    }
}

internal sealed class RepoConfigCheck : ICheck
{
    public IEnumerable<Finding> Run(DoctorContext context) =>
        context.Catalog.Repos.SelectMany(r => r.Problems)
            .Select(problem => new Finding(Section.Tooling, Severity.Warning, problem));
}
