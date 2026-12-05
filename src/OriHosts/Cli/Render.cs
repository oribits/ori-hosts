using System.Globalization;
using OriHosts.Discovery;
using Spectre.Console;

namespace OriHosts.Cli;

/// <summary>How hosts are shown in the terminal.</summary>
public static class Render
{
    public static string Span(TimeSpan? span) => Durations.Format(span);

    public static string KindName(HostKind kind) => kind.ToString().ToLowerInvariant();

    public static string StatusName(HostStatus status) => status switch {
        HostStatus.Up => "up",
        HostStatus.Running => "running",
        HostStatus.Error => "error",
        HostStatus.Slow => "slow",
        HostStatus.NoAnswer => "no answer",
        HostStatus.NoPort => "no port",
        HostStatus.Building => "building",
        HostStatus.BuildFailed => "build failed",
        HostStatus.Waiting => "waiting",
        _ => "unknown",
    };

    /// <summary>The health of a host as console markup.</summary>
    public static string Health(RunningHost host)
    {
        string health = host.Status switch {
            HostStatus.Up => $"[green]● {host.Health?.Code}[/] {host.Health?.Ms} ms",
            HostStatus.Running => "[green]● running[/]",
            HostStatus.Error => $"[red]● {host.Health?.Code}[/] {host.Health?.Ms} ms",
            HostStatus.Slow => "[yellow]● slow[/]",
            HostStatus.NoAnswer => "[yellow]● no answer[/]",
            HostStatus.NoPort => "[grey]○ no port[/]",
            HostStatus.Building => "[grey]○ building[/]",
            HostStatus.BuildFailed => "[red]● build failed[/]",
            HostStatus.Waiting => "[yellow]○ waiting for a change[/]",
            _ => "",
        };

        // Under watch, a change that did not build leaves the app running the code from before it.
        return host.LastBuildFailed ? health + " [red](last change did not build)[/]" : health;
    }

    public static string Address(RunningHost host) =>
        host.Url is { } url ? url.TrimEnd('/') :
        host.Ports.Count > 0 ? "ports " + string.Join(", ", host.Ports) :
        "-";

    public static Table HostTable(IEnumerable<RunningHost> hosts, DateTime now)
    {
        Table table = new Table().Border(TableBorder.Simple);
        table.AddColumn("Name");
        table.AddColumn(new TableColumn("PID").RightAligned());
        table.AddColumn("Address");
        table.AddColumn("Health");
        table.AddColumn(new TableColumn("Up").RightAligned());
        table.AddColumn(new TableColumn("Memory").RightAligned());
        table.AddColumn("Started by");
        table.AddColumn("Kind");

        foreach (RunningHost host in hosts) {
            string name = Markup.Escape(host.Name);
            table.AddRow(
                host.Protected ? $"[magenta]{name}[/]" : !host.Listed && host.Kind != HostKind.Instance ? $"[grey]{name}[/]" : name,
                host.Pid.ToString(CultureInfo.InvariantCulture),
                Markup.Escape(Address(host)),
                Health(host),
                Span(host.Uptime(now)),
                $"{host.MemoryMb:N0} MB",
                Markup.Escape(host.Launcher.Kind),
                host.Protected ? "[magenta]protected[/]" : KindName(host.Kind));
        }

        return table;
    }
}
