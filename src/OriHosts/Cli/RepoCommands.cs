using System.CommandLine;
using System.Diagnostics;
using System.Globalization;
using OriHosts.Catalog;
using OriHosts.Config;
using OriHosts.Discovery;
using OriHosts.Groups;
using OriHosts.Init;
using OriHosts.Io;
using OriHosts.Lifecycle;
using OriHosts.Security;
using OriHosts.Tools;
using Spectre.Console;

namespace OriHosts.Cli;

/// <summary>The commands that work from a repository's orihosts.json: up, down, build, init and config.</summary>
public static class RepoCommands
{
    private static readonly Option<bool> DryRun = new("--dry-run") { Description = "Say what would happen and change nothing." };
    private static readonly Option<bool> Force = new("--force") { Description = "Also act on protected hosts." };
    private static readonly Option<bool> Json = new("--json") { Description = "Write JSON for another program to read." };

    public static void AddTo(RootCommand root, CliContext context)
    {
        root.Subcommands.Add(Up(context));
        root.Subcommands.Add(Down(context));
        root.Subcommands.Add(Build(context));
        root.Subcommands.Add(Init(context));
        root.Subcommands.Add(ConfigCommand(context));
    }

    private static Argument<string[]> Targets(CliContext context, string description)
    {
        var targets = new Argument<string[]>("targets") {
            Description = description,
            Arity = ArgumentArity.ZeroOrMore,
            HelpName = "host|group",
        };
        targets.CompletionSources.Add(_ => context.NamesForCompletion());
        return targets;
    }

    /// <summary>
    /// The repository file the words are about, or null when they are one name from outside it (which then means
    /// what it means to start and stop).
    /// </summary>
    private static RepoView? RepoFor(CliContext context, string[] targets, string verb)
    {
        RepoView? repo = context.Workspace.CurrentRepo;
        if (repo?.Config is { } config && (targets.Length != 1 || GroupPlanner.Knows(config, targets[0]))) {
            return repo;
        }

        if (targets.Length == 1) {
            return null;
        }

        throw repo switch {
            null => new CliException(
                $"No {RepoConfig.FileName} at or above this folder, so there is no set of hosts to {verb}. " +
                "'orihosts init' writes one; or name one host.",
                ExitCodes.Usage),
            { Config: null } => new ConfigException(string.Join(" ", repo.Problems)),
            _ => new CliException($"Several names, and not all are hosts or groups in {repo.File}.", ExitCodes.Usage),
        };
    }

    /// <summary>The projects behind a repository file's hosts, in the order given; a host with no project is an error.</summary>
    private static List<CatalogEntry> EntriesOf(CliContext context, RepoView repo, IReadOnlyList<string> keys)
    {
        IReadOnlyList<CatalogEntry> hosts = context.Workspace.HostsOf(repo);
        return [.. keys.Select(key => hosts.FirstOrDefault(e => e.Settings!.Key == key) ??
            throw new ConfigException(
                repo.Problems.FirstOrDefault(p => p.Contains($"'{key}'", StringComparison.Ordinal)) ??
                $"{repo.File}: host '{key}' has no project."))];
    }

    private static Command Up(CliContext context)
    {
        Argument<string[]> targets = Targets(
            context,
            "Hosts or groups from this repository's orihosts.json (default: every host), or one host by any name.");
        var profile = new Option<string?>("--launch-profile") { Description = "The launch profile to use, for one host." };
        var watch = new Option<bool>("--watch") { Description = "Run with dotnet watch." };
        var noBuild = new Option<bool>("--no-build") { Description = "Skip the build." };
        var noWait = new Option<bool>("--no-wait") { Description = "Do not wait for each host to answer before the next." };
        var open = new Option<bool>("--open") { Description = "Open each in the browser when it answers." };
        var timeout = new Option<int?>("--timeout") {
            Description = "Seconds to wait for each host (default: start.timeoutSec in the config).",
        };
        timeout.Within(0, OptionLimits.MaxSeconds, "a number of seconds");
        Option<bool> healthy = LifecycleCommands.HealthyOption();
        var command = new Command("up", "Start this repository's hosts in dependency order, waiting for each to be healthy.")
        {
            targets, profile, watch, noBuild, noWait, open, timeout, healthy, Force, DryRun, Json,
        };
        command.SetAction((parse, cancellation) => {
            context.JsonMode = parse.GetValue(Json);
            return context.RunAsync(async () => {
                string[] wanted = parse.GetValue(targets) ?? [];
                var options = new StartOptions {
                    LaunchProfile = parse.GetValue(profile),
                    Watch = parse.GetValue(watch) ? true : null,
                    NoBuild = parse.GetValue(noBuild),
                    Open = parse.GetValue(open),
                    Force = parse.GetValue(Force),
                };
                bool dryRun = parse.GetValue(DryRun);
                LifecycleCommands.EnsureWaits(parse.GetValue(healthy), parse.GetValue(noWait));
                if (RepoFor(context, wanted, "start") is not { } repo) {
                    await LifecycleCommands.StartAsync(
                        context,
                        wanted[0],
                        options,
                        parse.GetValue(noWait),
                        parse.GetValue(timeout),
                        parse.GetValue(healthy),
                        dryRun,
                        cancellation);
                    return LifecycleCommands.Report(context);
                }

                IReadOnlyList<string> keys = GroupPlanner.Up(repo.Config!, wanted);
                if (options.LaunchProfile is not null && keys.Count > 1) {
                    throw new CliException(
                        "--launch-profile is for one host; set \"profile\" in orihosts.json for each of several.",
                        ExitCodes.Usage);
                }

                List<CatalogEntry> entries = EntriesOf(context, repo, keys);
                for (int i = 0; i < entries.Count; i++) {
                    HostActionJson result = await LifecycleCommands.StartAsync(
                        context,
                        entries[i],
                        options,
                        parse.GetValue(noWait),
                        parse.GetValue(timeout),
                        parse.GetValue(healthy),
                        dryRun,
                        cancellation);
                    if (ActionOutcomes.ExitCodeOf(result.Outcome) == ExitCodes.Ok) {
                        continue;
                    }

                    // What depends on it would not start well, or at all: the rest are left, and said so.
                    if (i + 1 < entries.Count) {
                        context.Warn($"Not started, because {keys[i]} is not up: {string.Join(", ", keys.Skip(i + 1))}.");
                    }

                    foreach (CatalogEntry skipped in entries.Skip(i + 1)) {
                        string message = $"Not started, because {keys[i]} is not up.";
                        context.Record(
                            new HostActionJson(skipped.Name, ActionNames.Start, ActionOutcomes.Skipped, dryRun, Message: message));
                    }

                    break;
                }

                return LifecycleCommands.Report(context);
            });
        });
        return command;
    }

    private static Command Down(CliContext context)
    {
        Argument<string[]> targets = Targets(
            context,
            "Hosts or groups from this repository's orihosts.json (default: every host), or one host by any name or pid.");
        var now = new Option<bool>("--now") { Description = "End them at once, without asking them to finish first." };
        var all = new Option<bool>("--all") { Description = "With one name: stop every host it matches." };
        var command = new Command(
            "down",
            "Stop this repository's hosts, each before what it depends on.") { targets, now, all, Force, DryRun, Json };
        command.SetAction((parse, cancellation) => {
            context.JsonMode = parse.GetValue(Json);
            return context.RunAsync(async () => {
                string[] wanted = parse.GetValue(targets) ?? [];
                HostWorkspace workspace = context.Workspace;
                bool force = parse.GetValue(Force);
                bool dryRun = parse.GetValue(DryRun);
                bool everything = parse.GetValue(all);
                if (RepoFor(context, wanted, "stop") is not { } repo) {
                    string name = wanted[0];
                    IReadOnlyList<RunningHost> running =
                        await workspace.RunningAsync(all: everything, health: false, cancellation: cancellation);
                    IReadOnlyList<RunningHost> found = int.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out int pid) ?
                        [.. running.Where(h => h.Pid == pid)] :
                        everything ? workspace.SelectRunning(running, name) :
                        workspace.SelectOneRunning(running, name);
                    if (found.Count == 0) {
                        string message = $"No running host matches '{name}'.";
                        context.Warn(message);
                        context.Record(new HostActionJson(name, ActionNames.Stop, ActionOutcomes.NotRunning, dryRun, Message: message));
                        return LifecycleCommands.Report(context);
                    }

                    var names = found.Select(h => h.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                    if (names.Count > 1 && !everything) {
                        throw new CliException(
                            $"'{name}' matches several hosts: {string.Join(", ", names)}. " +
                            "Be more specific, or add --all to stop them all.",
                            ExitCodes.Usage);
                    }

                    await LifecycleCommands.StopHostsAsync(context, found, force, parse.GetValue(now), dryRun, cancellation);
                    return LifecycleCommands.Report(context);
                }

                IReadOnlyList<string> keys = GroupPlanner.Down(repo.Config!, wanted);
                IReadOnlyList<RunningHost> hosts = await workspace.RunningAsync(health: false, cancellation: cancellation);
                foreach (CatalogEntry entry in EntriesOf(context, repo, keys)) {
                    var mine = hosts
                        .Where(h => h.Kind is HostKind.Dev or HostKind.Worktree or HostKind.Protected &&
                            h.Entry is not null &&
                            PathUtil.SamePath(h.Entry.ProjectFile, entry.ProjectFile))
                        .ToList();
                    if (mine.Count == 0) {
                        string message = $"{entry.Settings!.Key} is not running.";
                        context.Progress.MarkupLineInterpolated($"[grey]{message}[/]");
                        context.Record(
                            new HostActionJson(entry.Name, ActionNames.Stop, ActionOutcomes.NotRunning, dryRun, Message: message));
                        continue;
                    }

                    await LifecycleCommands.StopHostsAsync(context, mine, force, parse.GetValue(now), dryRun, cancellation);
                }

                return LifecycleCommands.Report(context);
            });
        });
        return command;
    }

    private static Command Build(CliContext context)
    {
        Argument<string[]> targets = Targets(
            context,
            "Hosts or groups from this repository's orihosts.json (default: every host), or one project by any name.");
        var configuration = new Option<string?>("--configuration") {
            Description = "The build configuration (default: the project's own, usually Debug).",
        };
        configuration.Aliases.Add("-c");
        var command = new Command("build", "Build the projects behind hosts with 'dotnet build'.") { targets, configuration, DryRun, Json };
        command.SetAction((parse, cancellation) => {
            context.JsonMode = parse.GetValue(Json);
            return context.RunAsync(() => Task.FromResult(BuildAll(
                context,
                parse.GetValue(targets) ?? [],
                parse.GetValue(configuration),
                parse.GetValue(DryRun),
                cancellation)));
        });
        return command;
    }

    /// <summary>
    /// Builds each project in turn and stops at the first that fails. A person watches the build run in this console;
    /// in JSON mode its output is captured instead, and the errors in it are reported. Ctrl+C ends the build that runs,
    /// and the command with it.
    /// </summary>
    private static int BuildAll(CliContext context, string[] wanted, string? configuration, bool dryRun, CancellationToken cancellation)
    {
        List<CatalogEntry> entries = RepoFor(context, wanted, "build") is { } repo ?
            EntriesOf(context, repo, GroupPlanner.Up(repo.Config!, wanted)) :
            [context.Workspace.ResolveEntry(wanted[0])];
        string dotnet = DotnetLocator.Find();
        foreach (CatalogEntry entry in entries) {
            List<string> arguments = ["build", entry.ProjectFile, "-nologo"];
            if (configuration is { Length: > 0 } chosen) {
                arguments.AddRange(["-c", chosen]);
            }

            if (dryRun) {
                string command = $"dotnet {string.Join(' ', arguments)}";
                context.Progress.MarkupLineInterpolated($"Would run: [grey]{command}[/]");
                string would = $"Would run: {command}";
                context.Record(new HostActionJson(entry.Name, ActionNames.Build, ActionOutcomes.Built, DryRun: true, Message: would));
                continue;
            }

            context.Progress.MarkupLineInterpolated($"[bold]Building {entry.Name}[/]");
            if (!context.JsonMode) {
                int code = context.Workspace.Runner.RunAttached(dotnet, arguments, entry.ProjectDir, cancellation);
                if (code != 0) {
                    throw new CliException($"{entry.Name} did not build (dotnet build ended with {code}).");
                }

                context.Record(new HostActionJson(entry.Name, ActionNames.Build, ActionOutcomes.Built));
                continue;
            }

            // The same limit as the dashboard's build.
            var clock = Stopwatch.StartNew();
            CommandResult result =
                context.Workspace.Runner.Run(dotnet, arguments, entry.ProjectDir, TimeSpan.FromMinutes(10), cancellation);
            long elapsedMs = clock.ElapsedMilliseconds;
            if (result.Succeeded) {
                context.Record(new HostActionJson(entry.Name, ActionNames.Build, ActionOutcomes.Built, ElapsedMs: elapsedMs));
                continue;
            }

            IReadOnlyList<BuildDiagnostic> errors = BuildDiagnostics.Errors(
                (result.Output + "\n" + result.Error).Split('\n').Select(line => Redactor.Redact(line).Value));
            string message = $"{entry.Name} did not build (dotnet build ended with {result.ExitCode}).";
            context.Error(message);
            context.Record(new HostActionJson(
                entry.Name,
                ActionNames.Build,
                ActionOutcomes.Failed,
                ElapsedMs: elapsedMs,
                Message: message,
                Errors: errors.Count > 0 ? errors : null));
            break;
        }

        return LifecycleCommands.Report(context);
    }

    private static Command Init(CliContext context)
    {
        var global = new Option<bool>("--global") { Description = "Write the user config for this machine, not a repository's file." };
        var solution = new Option<FileInfo?>("--solution") { Description = "The solution to read, when the folder holds several or none." };
        var roots = new Option<string[]>("--root") {
            Description = "With --global: a folder that holds your repositories. Repeat for several.",
        };
        var noSchema = new Option<bool>("--no-schema") { Description = "Do not write the JSON schema next to the file." };
        var agent = new Option<bool>("--agent") {
            Description = "Add a section for coding agents to this repository's CLAUDE.md and AGENTS.md, not orihosts.json.",
        };
        var force = new Option<bool>("--force") { Description = "Replace an existing file, or with --agent a section edited by hand." };
        var command = new Command("init", "Write orihosts.json for this repository from its solution; or, with --global, the user config.")
        {
            global, solution, roots, noSchema, agent, force, DryRun,
        };
        command.SetAction((parse, cancellation) => context.RunAsync(() => parse.GetValue(agent) ?
            Task.FromResult(InitAgent(
                context,
                [global, solution, roots, noSchema],
                parse,
                parse.GetValue(force),
                parse.GetValue(DryRun))) :
            parse.GetValue(global) ?
            InitUserAsync(
                context,
                parse.GetValue(roots) ?? [],
                parse.GetValue(noSchema),
                parse.GetValue(force),
                parse.GetValue(DryRun),
                cancellation) :
            Task.FromResult(InitRepo(
                context,
                parse.GetValue(solution),
                parse.GetValue(noSchema),
                parse.GetValue(force),
                parse.GetValue(DryRun)))));
        return command;
    }

    private static int InitRepo(CliContext context, FileInfo? solution, bool noSchema, bool force, bool dryRun)
    {
        HostWorkspace workspace = context.Workspace;
        InitProposal proposal = new RepoInitializer(workspace.Runner, DotnetLocator.Find()).Propose(
            workspace.CurrentDirectory ?? Environment.CurrentDirectory,
            solution?.FullName,
            workspace.Config,
            workspace.Ports.Listeners(),
            workspace.Catalog.Peek(workspace.Config)?.Entries ?? []);
        string json = proposal.ToJson(noSchema ? null : $"./{ConfigSchema.RepoFileName}");
        IAnsiConsole console = context.Console;
        if (dryRun) {
            console.MarkupLineInterpolated($"[grey]Would write {proposal.File}:[/]");
            context.Output.Write(json);
        }
        else {
            if (File.Exists(proposal.File) && !force) {
                throw new CliException(
                    $"{proposal.File} already exists. Add --force to replace it, or --dry-run to see what would be written.",
                    ExitCodes.Refused);
            }

            File.WriteAllText(proposal.File, json);
            if (!noSchema) {
                File.WriteAllText(Path.Combine(Path.GetDirectoryName(proposal.File)!, ConfigSchema.RepoFileName), ConfigSchema.Repo());
            }

            console.MarkupLineInterpolated($"[green]Wrote {proposal.File}[/]: {string.Join(", ", proposal.Config.Hosts.Keys)}.");
        }

        foreach (string note in proposal.Notes) {
            console.MarkupLineInterpolated($"[grey]note:[/] {note}");
        }

        if (!dryRun) {
            console.MarkupLine("Next: 'orihosts up' starts them, 'orihosts config validate' checks your edits.");
            console.MarkupLine("For coding agents: 'orihosts init --agent' points CLAUDE.md and AGENTS.md to 'orihosts agent'.");
        }

        return ExitCodes.Ok;
    }

    /// <summary>
    /// Writes the section that sends a coding agent to 'orihosts agent' into the repository's CLAUDE.md and AGENTS.md:
    /// those that exist, both when neither does, and AGENTS.md alone when CLAUDE.md imports it. No file is written when
    /// one of them is refused: a section edited by hand (unless forced), a file in an encoding this tool does not
    /// write, or a file that cannot be opened for writing. A dry run says what it would do to each file, refusals
    /// included, and ends with the exit code the real run would have.
    /// </summary>
    private static int InitAgent(CliContext context, Option[] notWith, ParseResult parse, bool force, bool dryRun)
    {
        if (notWith.Any(option => parse.GetResult(option) is { Implicit: false })) {
            throw new CliException(
                "--agent writes CLAUDE.md and AGENTS.md; it does not go with --global, --solution, --root or --no-schema.",
                ExitCodes.Usage);
        }

        string folder = PathUtil.FindRepoRoot(context.Workspace.CurrentDirectory ?? Environment.CurrentDirectory);
        string claude = Path.Combine(folder, "CLAUDE.md");
        string agents = Path.Combine(folder, "AGENTS.md");
        string[] files =
            File.Exists(claude) && File.ReadLines(claude).Any(line => line.Trim() == "@AGENTS.md") ? [agents] :
            File.Exists(claude) || File.Exists(agents) ? [.. new[] { claude, agents }.Where(File.Exists)] :
            [claude, agents];

        // Read as bytes and told what they are, so that a byte order mark stays in the text and is written back, and a
        // file that is not UTF-8 (or UTF-16 with a mark) is refused rather than written back with its letters lost.
        var read = files
            .Select(file => (File: file, Read: File.Exists(file) ? AgentFile.Read(File.ReadAllBytes(file)) : AgentFile.New))
            .ToList();
        if (read.FirstOrDefault(r => r.Read.Problem is not null) is { File: { } unreadable, Read.Problem: { } problem }) {
            throw new CliException($"{unreadable} {problem} No file was written.", ExitCodes.Refused);
        }

        string body = AgentCommands.SectionBody;
        var edits = read
            .Select(r => (
                r.File,
                r.Read,
                Edit: AgentSection.Apply(r.Read.Text, body, force),
                HandEdited: AgentSection.Apply(r.Read.Text, body, force: false).Result == AgentSectionResult.Refused))
            .ToList();
        string? refused = edits.FirstOrDefault(e => e.Edit.Result == AgentSectionResult.Refused).File;
        string refusal =
            $"{refused} has an orihosts section that was edited by hand, or whose markers are damaged, so no file was written. " +
            "Add --force to replace the section, and only the section; with --dry-run as well, it says what it would write.";
        if (refused is not null && !dryRun) {
            throw new CliException(refusal, ExitCodes.Refused);
        }

        IAnsiConsole console = context.Console;
        if (!dryRun) {
            EnsureWritable([.. edits.Where(e => e.Edit.Result != AgentSectionResult.Unchanged).Select(e => e.File)]);
        }

        foreach ((string file, AgentFile agentFile, AgentSectionEdit edit, bool handEdited) in edits) {
            if (edit.Result == AgentSectionResult.Unchanged) {
                console.MarkupLineInterpolated($"[grey]{file} already has the orihosts section.[/]");
                continue;
            }

            if (edit.Result == AgentSectionResult.Refused) {
                const string why = "its orihosts section was edited by hand, or its markers are damaged; --force replaces it.";
                console.MarkupLineInterpolated($"[yellow]Would refuse {file}:[/] {why}");
                continue;
            }

            string what = edit.Result switch {
                AgentSectionResult.Created => "a new file with the orihosts section",
                AgentSectionResult.Appended => "the orihosts section added at its end",
                _ when handEdited => "the orihosts section, which was edited by hand, replaced (--force)",
                _ => "the orihosts section brought up to date",
            };
            if (dryRun) {
                console.MarkupLineInterpolated($"[grey]Would write {file}:[/] {what}.");
                continue;
            }

            File.WriteAllBytes(file, agentFile.Encode(edit.Text));
            console.MarkupLineInterpolated($"[green]Wrote {file}[/]: {what}.");
        }

        if (dryRun) {
            context.Output.WriteLine(AgentSection.Section(AgentCommands.SectionBody).ReplaceLineEndings());
            if (refused is not null) {
                // What the real run would end with: the same refusal, after the dry run has shown everything.
                throw new CliException(refusal, ExitCodes.Refused);
            }
        }

        return ExitCodes.Ok;
    }

    /// <summary>
    /// Opens each file for writing, and writes nothing: a file that is read-only or locked, or a folder that takes no
    /// new file, stops the command before any file is changed. A file that was not there is not left behind.
    /// </summary>
    private static void EnsureWritable(IEnumerable<string> files)
    {
        foreach (string file in files) {
            try {
                FileOptions options = File.Exists(file) ? FileOptions.None : FileOptions.DeleteOnClose;
                using var probe = new FileStream(file, FileMode.OpenOrCreate, FileAccess.Write, FileShare.ReadWrite, 1, options);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
                throw new CliException($"{file} cannot be written: {e.Message} No file was written.");
            }
        }
    }

    private static async Task<int> InitUserAsync(
        CliContext context,
        string[] roots,
        bool noSchema,
        bool force,
        bool dryRun,
        CancellationToken cancellation)
    {
        IAnsiConsole console = context.Console;
        string target = context.Workspace.Paths.UserConfigFile;
        if (File.Exists(target) && !force && !dryRun) {
            throw new CliException(
                $"{target} already exists. Add --force to replace it, or --dry-run to see what would be written.",
                ExitCodes.Refused);
        }

        if (roots.Length == 0 && console.Profile.Capabilities.Interactive) {
            string answer = await console.AskAsync<string>(
                "Folders that hold your repositories (several: separate with ';'):", cancellation);
            roots = answer.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        }

        if (roots.Length == 0) {
            throw new CliException("Say where your repositories are: --root <folder> (repeat for several).", ExitCodes.Usage);
        }

        if (roots.FirstOrDefault(r => !Directory.Exists(r)) is { } missing) {
            throw new CliException($"{missing} is not a folder.", ExitCodes.Usage);
        }

        var config = new UserConfig {
            Roots = [.. roots.Select(Path.GetFullPath)],
            Schema = noSchema ? null : $"./{ConfigSchema.UserFileName}",
        };
        if (dryRun) {
            console.MarkupLineInterpolated($"[grey]Would write {target}:[/]");
            context.Output.WriteLine(UserConfigLoader.Serialize(config));
            return ExitCodes.Ok;
        }

        UserConfigLoader.Save(config, target);
        if (!noSchema) {
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(target)!, ConfigSchema.UserFileName), ConfigSchema.User());
        }

        console.MarkupLineInterpolated($"[green]Wrote {target}[/]: {config.Roots.Count} roots. Run 'orihosts scan' next.");
        return ExitCodes.Ok;
    }

    private static Command ConfigCommand(CliContext context)
    {
        var user = new Option<bool>("--user") { Description = "Only the user config." };
        var repo = new Option<bool>("--repo") { Description = "Only this repository's orihosts.json." };

        var path = new Command("path", "Say where the config files are.") { user, repo };
        path.SetAction((parse, _) => context.RunAsync(() => {
            string userFile = context.Workspace.Paths.UserConfigFile;
            string? repoFile = RepoConfigLoader.FindFrom(context.Workspace.CurrentDirectory ?? Environment.CurrentDirectory);
            if (parse.GetValue(user)) {
                context.Output.WriteLine(userFile);
            }
            else if (parse.GetValue(repo)) {
                context.Output.WriteLine(repoFile ?? "");
            }
            else {
                context.Output.WriteLine(
                    $"user  {userFile}{(File.Exists(userFile) ? "" : "  (not written yet: 'orihosts init --global')")}");
                context.Output.WriteLine($"repo  {repoFile ?? "none at or above this folder ('orihosts init')"}");
            }

            return Task.FromResult(ExitCodes.Ok);
        }));

        var show = new Command("show", "Print the settings in effect, with values that look like secrets masked.") { user, repo };
        show.SetAction((parse, _) => context.RunAsync(() => {
            HostWorkspace workspace = context.Workspace;
            string? repoFile = RepoConfigLoader.FindFrom(workspace.CurrentDirectory ?? Environment.CurrentDirectory);
            if (!parse.GetValue(repo)) {
                UserConfig config = UserConfigLoader.Load(workspace.Paths.UserConfigFile);
                foreach (ProtectedHostConfig? guarded in config.Protected.Where(p => p.Start is not null)) {
                    Mask(guarded.Start!.Env);
                }

                context.Console.MarkupLineInterpolated($"[grey]{workspace.Paths.UserConfigFile}[/]");
                context.Output.WriteLine(UserConfigLoader.Serialize(config));
            }

            if (!parse.GetValue(user) && repoFile is not null) {
                RepoConfig config = RepoConfigLoader.Load(repoFile);
                Mask(config.Defaults?.Env);
                foreach (RepoHost host in config.Hosts.Values) {
                    Mask(host.Env);
                }

                context.Console.MarkupLineInterpolated($"[grey]{repoFile}[/]");
                context.Output.WriteLine(RepoConfigLoader.Serialize(config));
            }

            return Task.FromResult(ExitCodes.Ok);
        }));

        var file = new Argument<FileInfo?>("file") {
            Description = "A file to check (default: the user config and this repository's orihosts.json).",
            Arity = ArgumentArity.ZeroOrOne,
        };
        var validate = new Command("validate", "Check the config files and say what is wrong with them.") { file };
        validate.SetAction((parse, _) => context.RunAsync(() => {
            HostWorkspace workspace = context.Workspace;
            int problems = 0;

            void Check(string checkedFile, Func<IEnumerable<string>> read)
            {
                string[] found;
                try {
                    found = [.. read()];
                }
                catch (ConfigException e) {
                    found = [e.Message];
                }

                problems += found.Length;
                foreach (string problem in found) {
                    context.Error(problem);
                }

                if (found.Length == 0) {
                    context.Console.MarkupLineInterpolated($"[green]ok[/]  {checkedFile}");
                }
            }

            IEnumerable<string> ReadRepo(string repoFile) =>
                RepoOverlay.Apply([], [repoFile], workspace.Config.Roots).Repos.SelectMany(r => r.Problems);

            IEnumerable<string> ReadUser(string userFile)
            {
                UserConfigLoader.Load(userFile);
                return [];
            }

            if (parse.GetValue(file) is { } given) {
                if (!given.Exists) {
                    throw new CliException($"{given.FullName} does not exist.", ExitCodes.Usage);
                }

                Check(
                    given.FullName,
                    string.Equals(given.Name, RepoConfig.FileName, StringComparison.OrdinalIgnoreCase) ?
                        () => ReadRepo(given.FullName) :
                        () => ReadUser(given.FullName));
            }
            else {
                string userFile = workspace.Paths.UserConfigFile;
                if (File.Exists(userFile)) {
                    Check(userFile, () => ReadUser(userFile));
                }

                if (RepoConfigLoader.FindFrom(workspace.CurrentDirectory ?? Environment.CurrentDirectory) is { } repoFile) {
                    Check(repoFile, () => ReadRepo(repoFile));
                }
            }

            return Task.FromResult(problems == 0 ? ExitCodes.Ok : ExitCodes.Usage);
        }));

        var output = new Option<FileInfo?>("--out") { Description = "Write the schema to this file instead of printing it." };
        var schema = new Command("schema", "Print the JSON schema of orihosts.json; with --user, of the user config.") { user, output };
        schema.SetAction((parse, _) => context.RunAsync(() => {
            string text = parse.GetValue(user) ? ConfigSchema.User() : ConfigSchema.Repo();
            if (parse.GetValue(output) is { } target) {
                File.WriteAllText(target.FullName, text);
                context.Console.MarkupLineInterpolated($"[green]Wrote {target.FullName}[/]");
            }
            else {
                context.Output.Write(text);
            }

            return Task.FromResult(ExitCodes.Ok);
        }));

        return new Command("config", "Show, check and describe the config files.") { path, show, validate, schema };
    }

    /// <summary>Hides a value whose name says it is a secret, unless it only points at a variable.</summary>
    internal static void Mask(Dictionary<string, string>? environment)
    {
        foreach (string? name in environment?.Keys.ToList() ?? []) {
            string value = environment![name];
            if (Redactor.IsSecretName(name) && EnvironmentInterpolation.ReferencesIn(value).Count == 0) {
                environment[name] = Redactor.Mask;
            }
        }
    }
}
