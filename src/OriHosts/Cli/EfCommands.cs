using System.CommandLine;
using OriHosts.Catalog;
using OriHosts.Ef;
using OriHosts.Lifecycle;
using Spectre.Console;

namespace OriHosts.Cli;

/// <summary>The ef command: Entity Framework Core's tool, pointed at a host and guarded.</summary>
public static class EfCommands
{
    public static void AddTo(RootCommand root, CliContext context)
    {
        var name = new Argument<string>("name") { Description = "The host whose DbContext to work with." };
        var words = new Argument<string[]>("command") {
            Description = "migrations add <name> | migrations list | migrations remove | update [migration]. " +
                "Options for dotnet ef go after '--'.",
            Arity = ArgumentArity.ZeroOrMore,
        };
        var dryRun = new Option<bool>("--dry-run") { Description = "Show the dotnet ef command and run nothing." };
        var command = new Command(
            "ef",
            "Run 'dotnet ef' for a host. An update runs only against the database the host's orihosts.json names.") { name, words, dryRun };
        command.SetAction((parse, _) => context.RunAsync(() => {
            HostWorkspace workspace = context.Workspace;
            CatalogEntry entry = workspace.ResolveEntry(parse.GetValue(name)!);
            string[] given = parse.GetValue(words) ?? [];
            if (given.Length == 0) {
                throw new CliException(EfPassthrough.Usage, ExitCodes.Usage);
            }

            EfInvocation invocation = EfPassthrough.Plan(entry, given);
            var ef = new EfPassthrough(workspace, DotnetLocator.Find());
            if (parse.GetValue(dryRun)) {
                context.Console.MarkupLineInterpolated($"Would run: [grey]{invocation.Display}[/]");
                if (invocation.TouchesDatabase) {
                    context.Console.MarkupLine(
                        "[grey]First it would ask 'dotnet ef dbcontext info' which database that is, " +
                        "and refuse any but the one orihosts.json names.[/]");
                }

                return Task.FromResult(ExitCodes.Ok);
            }

            if (invocation.TouchesDatabase) {
                ef.EnsureMayTouchDatabase(entry);
                context.Console.MarkupLineInterpolated($"[green]Database checked:[/] {entry.Settings!.Ef!.Guard!.Database}.");
            }

            int code = ef.Run(invocation);
            return Task.FromResult(code == 0 ? ExitCodes.Ok : code == -1 ?
                throw new CliException("dotnet could not be started.") :
                ExitCodes.Failed);
        }));
        root.Subcommands.Add(command);
    }
}
