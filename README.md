# orihosts

A .NET tool that lists, starts, stops and inspects the .NET apps running on your machine. It works from the
command line and from a local web dashboard.

It needs no changes to your apps and no orchestrator project. It reads what is already there: solutions, project
files, `launchSettings.json`, the process table and the listening ports. A repository can add an `orihosts.json` to
declare its hosts, their order and their health checks.

A coding agent can drive it too: the commands answer with JSON and exit codes, and the tool carries the guide
the agent reads. See [With a coding agent](#with-a-coding-agent).

```
orihosts                 running hosts, with health
orihosts up              start this repository's hosts, dependencies first
orihosts logs api -f     follow a host's output
orihosts dashboard       the same in a browser
```

![The dashboard's Hosts page: three running hosts with health, one of them protected, and the repository's up and down buttons](https://raw.githubusercontent.com/oribits/ori-hosts/main/docs/images/dashboard-hosts.png)

The dashboard does what the commands do, on this machine only. Three more of its pages:

| A host, with its output as it is written | The catalog of projects to start | The doctor's report |
|---|---|---|
| ![A host's page in the dashboard: its details and its output, streaming](https://raw.githubusercontent.com/oribits/ori-hosts/main/docs/images/dashboard-host.png) | ![The Catalog page: three projects with their framework, ports and launch profiles](https://raw.githubusercontent.com/oribits/ori-hosts/main/docs/images/dashboard-catalog.png) | ![The Doctor page: the checks that passed, and warnings about a dotnet run with no app behind it](https://raw.githubusercontent.com/oribits/ori-hosts/main/docs/images/dashboard-doctor.png) |

More in [Dashboard](#dashboard) below.

Full documentation: <https://oribits.github.io/ori-hosts/>

## Requirements

- .NET SDK 11 or later.
- Windows. Linux and macOS are not supported yet.

## Install

```
dotnet tool install --global orihosts
```

Per repository, as a local tool:

```
dotnet new tool-manifest
dotnet tool install orihosts
dotnet orihosts
```

From source:

```
dotnet pack -c Release
dotnet tool install --global orihosts --add-source ./artifacts
```

Before `dotnet tool update`, run `orihosts killall` and close any running dashboard. Each host the tool started runs
under a supervisor process that keeps the tool's files open, and the update fails while one is alive. `killall`
leaves protected hosts running: stop one the tool started with `orihosts stop <name> --force`.

## First steps

```
orihosts init --global --root C:\Code      # one-time setup: C:\Code holds your repositories
orihosts scan                              # find the projects under the roots
orihosts catalog                           # list what can be started
orihosts start shop                        # start one and wait until it answers
orihosts                                   # see it running
```

> **Setup is one command.** `orihosts init --global` writes the user config to its default path,
> `%APPDATA%\orihosts\config.json`, with your roots and every other setting at its default. There is no path to
> choose and nothing else to edit before `orihosts scan`. Repeat `--root` for several folders; leave it out and the
> command asks. `orihosts config path` shows where the file is, `--dry-run` shows what would be written.

## Try it on the sample apps

`samples/` holds three small apps. Two are tied together by `samples/orihosts.json`:

| App | What it is |
|---|---|
| `worker` | A background worker. It listens on no port, so it counts as healthy while it runs. |
| `web` | An ASP.NET Core app on http://localhost:7811. It depends on `worker`, so it starts after it. |
| `Sample.Protected` | A background job that also answers on http://localhost:7815. It stands in for something that must not be stopped by accident, and is left out of `orihosts.json` on purpose. See [A protected host](#a-protected-host) below. |

From a clone, with only the .NET SDK and without installing the tool or writing any config:

```
cd samples
dotnet run --project ../src/OriHosts -- up          # build, then start worker and web, each once it is healthy
dotnet run --project ../src/OriHosts --             # list what runs, with health
dotnet run --project ../src/OriHosts -- logs web    # show web's output
dotnet run --project ../src/OriHosts -- dashboard   # open the dashboard in your browser; Ctrl+C ends it
dotnet run --project ../src/OriHosts -- down        # stop web, then worker
```

Run them from `samples`: the tool finds the `orihosts.json` in the folder you run it from, so `web` and `worker` are
known by their short names. With the tool installed, type `orihosts up`, `orihosts`, `orihosts dashboard` and so on in
the same folder.

Run `down` before you change and rebuild the tool. Each started host runs under a supervisor that is the tool's own
executable, and the build cannot replace that file while one runs.

### A protected host

Protection is set on your machine, never by a repository, so this one step writes the user config. If you have
none yet, make one with the samples as its root (from `samples`):

```
dotnet run --project ../src/OriHosts -- init --global --root .
```

Then open the file (`dotnet run --project ../src/OriHosts -- config path` prints where it is) and add:

```json
"protected": [
  { "name": "sample-protected", "ports": [ 7815 ], "note": "The sample of a protected host: stop it with --force." }
]
```

A process listening on port 7815 is now `sample-protected`. Start it, and see the tool keep its hands off:

```
dotnet run --project ../src/OriHosts -- start Sample.Protected       # starts it; protection is about stopping
dotnet run --project ../src/OriHosts -- stop sample-protected        # refused, with the note
dotnet run --project ../src/OriHosts -- dashboard                    # marked Protected; its Stop is off
dotnet run --project ../src/OriHosts -- stop sample-protected --force
```

`down` and `killall` leave it running; stop it with `--force` when you are done.

## `orihosts.json`

`orihosts init`, run in a repository, reads the solution with the .NET CLI, keeps the projects that run (no
libraries, no tests) and writes this file at the repository root. It does not guess what it cannot read from the
projects, such as which host depends on which: it prints those as notes and leaves them to you.

```json
{
  "$schema": "./orihosts.schema.json",
  "version": 1,
  "defaults": { "env": { "DOTNET_ENVIRONMENT": "Development" } },
  "hosts": {
    "api": {
      "project": "src/Shop.Api/Shop.Api.csproj",
      "profile": "https",
      "env": { "Shop__ApiKey": "${SHOP_API_KEY}" },
      "health": { "path": "/health", "timeoutMs": 3000 },
      "ef": { "context": "ShopDbContext", "guard": { "database": "ShopDev" } }
    },
    "web": { "project": "src/Shop.Web/Shop.Web.csproj", "watch": true, "dependsOn": [ "api" ] },
    "worker": { "project": "src/Shop.Worker/Shop.Worker.csproj", "health": { "type": "process" } }
  },
  "groups": { "backend": [ "api", "worker" ] }
}
```

- **Names.** Inside the repository a host goes by its key (`orihosts start api`). Elsewhere it is `<repo>/<key>`, or the
  repository's name alone when the repository has one project.
- **`env`.** `${NAME}` is replaced with your environment variable `NAME` when the host starts. If the variable is
  not set, the start fails and names it.
- **`health`.** The default is an HTTP GET on the host's address; any answer below 500 is healthy.
  `"type": "process"` is for a host that listens on no port: it is healthy while its process runs.
- **`dependsOn`.** `up` starts a host after the hosts it depends on are healthy. `down` stops in the reverse order.
- **Strict.** An unknown key is an error. Machine-wide settings (`roots`, `protected`, `ports`, `dashboard`, …) are
  refused in this file, so a cloned repository cannot change what your machine protects.
- **Schema.** `init` writes `orihosts.schema.json` next to the file (`--no-schema` skips it). Visual Studio,
  VS Code and Rider use it for completion and checking. `orihosts config validate` checks the file from the
  command line.

## Commands

| Command | What it does |
|---|---|
| `list` (`ls`, `ps`, `status`) | Running hosts: health, address, pid, uptime, memory. `--all` adds every other .NET app that listens on a port. `--json` for scripts: warnings and errors go to standard error. This is the default command. |
| `info <name>` | One host or project: profiles, processes, build, repository, logs. `orihosts <name>` is the same. |
| `catalog`, `scan` | The projects that can be started; search the roots for them again. |
| `start <name>` | Start a project with no window, write its output to a log, wait until it answers. `--watch`, `--launch-profile`, `--no-build`, `--no-wait`, `--healthy`, `--open`, `--timeout`, `--dry-run`. |
| `stop <name>` (`kill`) | For a host orihosts started: send Ctrl+C, wait `stop.graceSec` (10 s), then end the process tree. Any other host, and any host with `--now`, is ended at once. `--id` and `--port` pick the host by pid or port, wherever it runs. |
| `restart <name>` | Stop, then start with the same profile and watch mode. |
| `wait [host\|group…]` | Wait for hosts that are already started, as `start` waits. Under watch, until a saved change is built and runs. `--healthy`, `--timeout`. |
| `up [host\|group…]` | Start this repository's hosts in dependency order. No argument means all of them. |
| `down [host\|group…]` | Stop them, dependants first. |
| `build [host\|group…]` | `dotnet build` the projects behind them. |
| `logs <name>` (`log`) | The last 40 lines of the captured output. `-f` follows, `--tail <n>`, `--since <when>` for the lines from a time, the last start or the last rebuild on, `--until-match <regex>` and `--for <sec>` for a follow that ends by itself, `--timestamps`, `--errors`, `--app` for the app's own newest log file, `--raw` to show lines unmasked. |
| `killall` | Stop every host except the protected ones. |
| `port <n>` | Who listens on a port, and which projects claim it. |
| `newport` (`free`) | The next free block of ports for a new project. |
| `open <name> [path]` | Open a running host's address in the browser. |
| `doctor` | Report unhealthy or long-running hosts, port clashes, stale state, `orihosts.json` files with a problem, heavy build servers, the HTTPS developer certificate. |
| `tidy` | Shut down the .NET SDK's build servers and remove records of hosts that are gone. Visual Studio's own build processes are left alone. |
| `clean <path>` | Delete the `bin` and `obj` folders of the .NET projects under a folder. A running host's folder is skipped. A protected folder needs `--force`. |
| `watch` | A live table of the running hosts. |
| `dashboard` (`serve`) | The web dashboard. |
| `ef <host> …` | `dotnet ef` for a host, guarded. See below. |
| `init`, `config show\|validate\|schema\|path` | Write and inspect the config files. `init --agent` adds the section for coding agents to `CLAUDE.md` and `AGENTS.md`. |
| `agent` | Print the guide for coding agents. |
| `completion <pwsh\|bash\|zsh>` | Print a tab-completion script for the shell. |

`start`, `stop`, `restart`, `up`, `down`, `build`, `killall`, `tidy`, `clean`, `init` and `ef` take `--dry-run`: they print what they would do and do nothing.

`start`, `stop`, `restart`, `up`, `down`, `build` and `wait` also take `--json`: standard output then holds one document
with each host's outcome (`started`, `ready`, `build-failed`, `skipped`, `stopped`, `built`, …), its address, log
and, for a failed start or build, the build errors with file and line. What they print as they go moves to
standard error.

| Exit code | Meaning |
|---|---|
| 0 | Done. |
| 1 | Failed. |
| 2 | Usage or config error, such as a command line that cannot be read. |
| 3 | Refused: a protected host without `--force`, a guard, a port already taken, a file that already exists. |
| 4 | The host was still starting when the wait ended. |

## With a coding agent

A coding agent such as Claude Code, or any agent that reads `AGENTS.md`, can run a repository's apps with orihosts
instead of `dotnet run`. The hosts it starts outlive its shell call, are listed for you too, and keep a log. Set a
repository up once:

```
orihosts init --agent    # points CLAUDE.md and AGENTS.md to the guide
orihosts agent           # the guide the agent reads, for the version installed
```

What the agent then runs:

```
orihosts start api --watch --json --healthy    # start under watch, wait until it answers below 500
orihosts wait api --healthy --json             # after a saved change: wait until the host runs it
orihosts logs api --since rebuild              # what the last rebuild printed
orihosts stop api --json                       # stop what it started
```

- **Results it can act on.** With `--json` a command writes one document: each host's outcome, address and log,
  and for a build that failed the errors with file, line and code. The exit codes say the same.
- **A wait that knows about your change.** Under watch, `wait` holds until `dotnet watch` has built or
  hot-reloaded every file saved since its last build, and ends at once when the build fails.
- **Logs by time.** Every captured line has its time: `--since 5m`, `--since start`, `--since rebuild`, and a
  follow that ends by itself with `--until-match` or `--for`.
- **Worktrees.** A copy of the repository in `.claude\worktrees\<tree>` gets hosts of its own, named
  `<name>@<tree>`, with their own logs, next to the main checkout's.
- **Your hosts stay yours.** A protected host is refused without `--force`, and the guide tells the agent to
  stop only what it started.

See [Coding agents](https://oribits.github.io/ori-hosts/guide/coding-agents.html) for the outcomes, the
permission rule for Claude Code and what stays your job.

## Dashboard

```
orihosts dashboard [--port 7390] [--no-open]
```

It shows the running hosts with live health, a host's details with its output streaming, the repositories with
*up*, *down* and *build*, the catalog with each project's details, the listening ports with the next free block, the
doctor's report and the config files. From it you can start a project (with a launch profile, or watching for
changes), stop, end, restart and stop all hosts, build, tidy and scan. It runs until you press Ctrl+C; the hosts keep
running.

It has a light and a dark theme. By default it follows your system; the switch at the top right picks one, and the
browser remembers the choice. Press `/` to search the page you are on (hosts by name, PID or port; the catalog;
the ports), and Esc to clear the search.

![The Hosts page in the dark theme](https://raw.githubusercontent.com/oribits/ori-hosts/main/docs/images/dashboard-hosts-dark.png)

What stays on the command line: `clean` and `ef`, which delete files or change databases; `init` and editing the
config; `logs --raw`, which shows secrets unmasked; and what only makes sense in a terminal (`watch`, `--json`,
`completion`, `--dry-run`).

Access is limited to you:

- It listens on `127.0.0.1` only and refuses any request whose `Host` header is not `localhost`, `127.0.0.1` or
  `[::1]` on its own port.
- The command prints a link with a random token, new on every run. The link works once: opening it sets a cookie
  (HttpOnly, SameSite=Strict) that holds a different secret, so a link left in a history opens nothing. Every
  request without that cookie gets 401.
- A change must be a POST with the dashboard's own `Origin` and a custom header, which a page from another site
  cannot send.
- The page loads no file from the internet. The tool has no telemetry and no update check.
- Protected hosts cannot be started or stopped from the dashboard unless the user config has
  `"dashboard": { "allowForce": true }`.

## Protected hosts

A host listed under `protected` in the user config, for example a local copy of production, is not stopped,
started, restarted or cleaned without `--force`. `killall` skips it and `scan` does not search its folder.

A protected host can carry guards that are checked before it starts. `--force` does not lift a guard. The one guard
type today is `orchard-tenants`: every tenant of an Orchard Core site must point at the named database, and a
tenant whose settings cannot be read is refused. Add `"server"` to the guard to check the server as well; without
it only the database's name is compared.

## Entity Framework Core

```
orihosts ef api migrations add AddOrders
orihosts ef api migrations list
orihosts ef api migrations remove
orihosts ef api update
orihosts ef api migrations add AddOrders -- --output-dir Data/Migrations
```

`orihosts ef` runs `dotnet ef` with `--startup-project`, `--project` and `--context` taken from `orihosts.json`.
It needs `dotnet-ef` installed (`dotnet tool install --global dotnet-ef`). Options after `--` go to `dotnet ef`
unchanged, after the three above.

`update` and `migrations remove` can change a database, so they are guarded:

1. A host inside a protected folder is refused.
2. A host without `ef.guard.database` is refused.
3. If `ef.guard.requireFile` is set and that file does not exist, the command is refused. An update then cannot
   create the database.
4. orihosts runs `dotnet ef dbcontext info --json` and compares the database name it reports with
   `ef.guard.database`. A different name, a failed call or an answer without a name is refused.
5. An option after `--` that would point the command somewhere else is refused: `--connection`, `--context`,
   `--project`, `--startup-project`, their short forms, and a second `--`.

Add `"server"` to `ef.guard` to check the server as well. Without it the guard compares the database's name only,
and two servers that each hold a database with that name look the same to it.

orihosts never creates a database. With SQL Server LocalDB, a database created without a file name gets its files
in LocalDB's default folder, your user profile (`%USERPROFILE%`). `requireFile` can name that file, so an update
runs only once the database exists:

```
Server=(localdb)\MSSQLLocalDB;Database=ShopDev;Trusted_Connection=True
```

```json
"ef": { "context": "ShopDbContext", "guard": { "database": "ShopDev", "requireFile": "C:\\Users\\you\\ShopDev.mdf" } }
```

The guard checks which database a command targets. It does not check what a migration does: read it before you
apply it.

## Files

| What | Windows |
|---|---|
| User config | `%APPDATA%\orihosts\config.json` |
| State, logs, catalog cache | `%LOCALAPPDATA%\orihosts\` |
| Repository config | `orihosts.json` at the repository root |

Setting `ORIHOSTS_HOME` puts all user-level files under that folder. `orihosts config path` prints the paths in use.

Command lines and log lines are shown with values that look like secrets masked. `logs --raw` shows them as
written. `${VAR}` values resolved at start are written to a plan file under the state folder, which the host's
supervisor deletes as soon as it has read it.

## How it works

There is no background service. `list` reads the process table and the listening ports and matches them to
projects, so it also sees hosts started from an IDE or a terminal. A host started by orihosts runs under its own
supervisor process (the tool itself, without a window), which writes the log, records the pid and, on `stop`, sends
Ctrl+C before it ends the process tree. A host started any other way is stopped by ending its process tree.

## Developing

```
dotnet build
dotnet test
dotnet run --project src/OriHosts -- list
```

- `src/OriHosts.Core` holds the logic; `src/OriHosts` the command line and the dashboard; `samples/` two small
  apps the end-to-end tests start and stop.
- The build treats warnings as errors, formatting included (`.editorconfig`, Roslynator.Formatting.Analyzers).
  `dotnet format` fixes most of it.
- `schemas/` is generated. After changing the config classes, run
  `orihosts config schema --out schemas/orihosts.schema.json` and
  `orihosts config schema --user --out schemas/orihosts.user.schema.json`. A test fails until you do.
- Fixtures, samples and docs use made-up names only. To check them against words that must never be committed,
  list those words one per line in `tests/fixture-denylist.local.txt` (git-ignored).
- The documentation site is in `docs/` (DocFX).
- The dashboard screenshots in `docs/images/` are taken by `dotnet run --project tools/Screenshots`. It copies the
  samples to a folder with a made-up name, starts them with a config of its own, takes the images with Microsoft
  Edge and stops everything again. Run it after a change to the dashboard's look.

See [CONTRIBUTING.md](https://github.com/oribits/ori-hosts/blob/main/CONTRIBUTING.md) for how to report a bug, send a change and write commit messages.

## License

[MIT](https://github.com/oribits/ori-hosts/blob/main/LICENSE). Copyright (c) 2026 Ori Bits LLC. You may use, copy, change and share it, commercially too, as long as
the license and copyright notice go with it. Contributions are welcome and are taken under the same license.
