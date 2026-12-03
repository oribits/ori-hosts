using System.CommandLine;
using OriHosts.Config;
using Spectre.Console;

namespace OriHosts.Cli;

/// <summary>The commands that set the tool up: migrate.</summary>
public static class SetupCommands
{
    public static void AddTo(RootCommand root, CliContext context)
    {
        root.Subcommands.Add(Migrate(context));
    }

    private static Command Migrate(CliContext context)
    {
        var from = new Option<FileInfo>("--from") { Description = "The PowerShell module's hosts.json.", Required = true };
        var dryRun = new Option<bool>("--dry-run") { Description = "Show the result without writing it." };
        var force = new Option<bool>("--force") { Description = "Replace an existing config file." };
        var command = new Command(
            "migrate",
            "Import the PowerShell module's hosts.json as this tool's user config.") { from, dryRun, force };
        command.SetAction((parse, _) => context.RunAsync(() => {
            FileInfo source = parse.GetValue(from)!;
            if (!source.Exists) {
                throw new CliException($"{source.FullName} does not exist.", ExitCodes.Usage);
            }

            UserConfig config = HostsJsonImporter.Import(File.ReadAllText(source.FullName), source.FullName);
            string target = context.Workspace.Paths.UserConfigFile;
            if (parse.GetValue(dryRun)) {
                context.Console.MarkupLineInterpolated($"[grey]Would write {target}:[/]");
                context.Output.WriteLine(UserConfigLoader.Serialize(config));
                return Task.FromResult(ExitCodes.Ok);
            }

            if (File.Exists(target) && !parse.GetValue(force)) {
                throw new CliException(
                    $"{target} already exists. Add --force to replace it, or --dry-run to see what would be written.",
                    ExitCodes.Refused);
            }

            UserConfigLoader.Save(config, target);
            int roots = config.Roots.Count;
            int guarded = config.Protected.Count;
            int instances = config.Instances.Count;
            context.Console.MarkupLineInterpolated(
                $"[green]Wrote {target}[/]: {roots} roots, {guarded} protected, {instances} instances. Run 'orihosts scan' next.");
            return Task.FromResult(ExitCodes.Ok);
        }));
        return command;
    }
}
