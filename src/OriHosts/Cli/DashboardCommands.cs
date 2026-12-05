using System.CommandLine;
using System.Diagnostics;
using OriHosts.Dashboard;
using OriHosts.Launch;
using OriHosts.Lifecycle;
using Spectre.Console;

namespace OriHosts.Cli;

/// <summary>The dashboard command: the web page over the same services, for as long as the command runs.</summary>
public static class DashboardCommands
{
    public static void AddTo(RootCommand root, CliContext context)
    {
        var port = new Option<int?>("--port") { Description = "The port to listen on (default: dashboard.port in the config, 7390)." };
        var noOpen = new Option<bool>("--no-open") { Description = "Do not open the browser; print the link only." };
        var command = new Command(
            "dashboard",
            "Open the local web dashboard: hosts, health, logs, start and stop. Ctrl+C ends it.") { port, noOpen };
        command.Aliases.Add("serve");
        command.SetAction((parse, cancellation) => context.RunAsync(async () => {
            int chosen = parse.GetValue(port) ?? context.Workspace.Config.Dashboard.Port;
            IDetachedSpawner spawner = DetachedSpawner.Create();
            SelfCommand self = CliContext.Self();
            await using var server = new DashboardServer(
                context.NewWorkspace,
                workspace => new HostLifecycle(workspace, spawner, self),
                chosen);
            try {
                await server.StartAsync(cancellation);
            }
            catch (IOException e) {
                throw new CliException(
                    $"Port {chosen} cannot be used ({e.Message}). " +
                    $"'orihosts port {chosen}' says who holds it; --port picks another.",
                    ExitCodes.Refused);
            }

            context.Console.MarkupLineInterpolated($"Dashboard: [link]{server.EntryLink}[/]");
            context.Console.MarkupLine(
                "[grey]This machine only. The link opens it once, in one browser; Ctrl+C ends it. Hosts keep running.[/]");
            if (!parse.GetValue(noOpen)) {
                Process.Start(new ProcessStartInfo(server.EntryLink) { UseShellExecute = true })?.Dispose();
            }

            await server.WaitForShutdownAsync(cancellation);
            return ExitCodes.Ok;
        }));
        root.Subcommands.Add(command);
    }
}
