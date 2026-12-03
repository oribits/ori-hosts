# Commands

The options and descriptions on this page are those `orihosts <command> --help` prints. Every command also takes
`-?`, `-h` or `--help`. `orihosts --version` prints the version.

| Command | Aliases | What it does |
|---|---|---|
| [`list`](#list) | `ls`, `ps`, `status` | The .NET hosts running now. |
| [`info`](#info) | | Everything about one host: project, repository, profiles, processes, health, logs. |
| [`catalog`](#catalog) | | The projects that can be started. |
| [`scan`](#scan) | | Look through the roots again for projects that can be started. |
| [`port`](#port) | `ports` | Who listens on a port, and which projects claim it. |
| [`newport`](#newport) | `free` | The next free block of ports for a new project. |
| [`open`](#open) | | Open a running host's address in the browser. |
| [`start`](#start) | | Start a project hidden, with its output in a log, and wait until it answers. |
| [`stop`](#stop) | `kill` | Stop a running host, with the dotnet run or watch that started it. |
| [`restart`](#restart) | | Stop a host and start it again with the same profile (and watch, if it had it). |
| [`killall`](#killall) | `kill-all`, `stopall` | Stop every running host, but the protected ones unless `--force`. |
| [`logs`](#logs) | `log` | Show a host's output: what start captured, or else the app's own newest log. |
| [`doctor`](#doctor) | | Check the machine's hosts, ports and tooling. |
| [`tidy`](#tidy) | | Shut down build servers and remove records of hosts that are gone. |
| [`clean`](#clean) | | Delete the bin and obj folders of the .NET projects under a folder. |
| [`watch`](#watch) | | A live table of the running hosts, with what started and stopped. |
| [`completion`](#completion) | | Print a script that completes commands and host names. |
| [`migrate`](#migrate) | | Import the earlier PowerShell scripts' `hosts.json` as this tool's user config. |
| [`up`](#up) | | Start this repository's hosts in dependency order, waiting for each to be healthy. |
| [`down`](#down) | | Stop this repository's hosts, each before what it depends on. |
| [`build`](#build) | | Build the projects behind hosts with `dotnet build`. |
| [`init`](#init) | | Write `orihosts.json` for this repository from its solution; or, with `--global`, the user config. |
| [`config`](#config) | | Show, check and describe the config files. |
| [`dashboard`](#dashboard) | `serve` | Open the local web dashboard. Ctrl+C ends it. |
| [`ef`](#ef) | | Run `dotnet ef` for a host, guarded. |
| [`help`](#help) | | Show the commands. |

## General rules

### No command, or a host's name

`orihosts` with no arguments runs `orihosts list`.

When the first word is not a command but names a host, `orihosts` runs `info` for it. `orihosts shop/api` is the
same as `orihosts info shop/api`. The word counts as a host's name when it is a catalog project, a protected host
or an instance, or when it matches a project in the catalog or a running .NET app.

### Names

Commands that take a `<name>` accept the name of a catalog project, a protected host or an instance.

- A catalog project is named after its repository folder (the nearest folder above it that holds `.git`). When
  the repository has several projects, the name is `repository/host`, where `host` is the short name from
  `orihosts.json` or else the project's file name. When two names clash, the repository's path under its root
  takes the place of the repository's name.
- Inside a repository that has an `orihosts.json`, a host's short name from that file means that host.
  `orihosts start api` works in `C:\Code\shop`; elsewhere you type `shop/api`.
- A name is matched without regard to case: first exactly, then as the start of a name, then anywhere in a name.
  A name that is exactly a known host's picks only that host and its worktree copies, so `shop` never reaches
  `shop-prod`.
- Where a command acts on one host or project and the name matches several, it stops and lists them. Be more
  specific, or type the full name. The exit code is `2`.

`start`, `build` and `ef` also accept the path of a project file, or of a folder that holds one. That project does
not have to be in the catalog.

### JSON output

`list`, `info`, `catalog`, `scan`, `port`, `newport` and `doctor` take `--json`. The JSON goes to standard output
with camel-case property names. Command lines in it are already masked (see
[How it works](how-it-works.md#masking-secrets)).

### Earlier spellings

Options written the way the earlier PowerShell scripts wrote them are accepted everywhere before `--`:
`-Force` becomes `--force`, `-LaunchProfile dev` becomes `--launch-profile dev`, `-Tail:20` becomes `--tail 20`,
`-WhatIf` becomes `--dry-run` and `-TimeoutSec` becomes `--timeout`. The rule is a dash, a capital letter, then
letters only.

### Exit codes

| Code | Meaning |
|---|---|
| `0` | Done. Also when there was nothing to do, such as stopping a host that is not running. |
| `1` | Failed: a host did not start or stop, a build failed, a name matched nothing, `doctor` found a problem. |
| `2` | Usage or config error: no host named, a name that matches several hosts or projects where one was wanted, an `ef` command it does not have, an invalid config file, a `${NAME}` that is not set. |
| `3` | Refused: a protected host without `--force`, a port already taken, a guard said no, a file that already exists. |
| `4` | Still starting when the wait ended. The host keeps going. |

## Looking

### list

```text
orihosts list [<name>] [options]
```

| Argument or option | Description |
|---|---|
| `<name>` | Only hosts matching this name. |
| `--all` | Also every other .NET app that listens on a port. |
| `--no-health` | Skip the health requests. |
| `--json` | Write JSON for another program to read. |

Without `--all`, the list holds the .NET apps that run from under your roots, from a repository that has an
`orihosts.json`, from a project `orihosts` started, and the protected hosts. Apps matching an `ignore` pattern in
the user config are left out.

The table shows Name, PID, Address, Health, Up, Memory, Started by and Kind. Health is one request per host, all at
once, to `localhost` (see [How it works](how-it-works.md#health)):

| Health | Meaning |
|---|---|
| a status code, green | It answered below 500. |
| a status code, red | It answered 500 or above. |
| `slow` | No answer within the timeout (`health.timeoutMs`, 1500 ms by default). |
| `no answer` | The connection failed. |
| `no port` | It listens on no port, so there is nothing to ask. |
| `running` | Its `orihosts.json` says `"health": { "type": "process" }`: healthy while it runs. |

Kind is one of `dev` (runs from a catalog project), `worktree` (runs from a worktree copy of a repository, named
`name@tree`), `instance` (a named copy from the user config), `protected`, or `published` (any other .NET app).

### info

```text
orihosts info <name> [options]
orihosts <name>
```

| Argument or option | Description |
|---|---|
| `<name>` | A host or project name, or a pid. |
| `--json` | Write JSON for another program to read. |

Shows the project file, target framework, repository, git branch with the count of uncommitted changes and the
last commit, and the launch profiles with their addresses. For each running process: health, kind and profile,
address, whether it listens on every network interface, when it started, what started it, the program it runs,
when that was built, the build configuration (Debug or Release, from the path), memory, threads, handles and CPU
time. Then the log files.

A pid may be the app's own or that of the `dotnet run` or `dotnet watch` above it. With `--json` it writes the
running processes only, in the same form as `list --json`.

### catalog

```text
orihosts catalog [<name>] [options]
```

| Argument or option | Description |
|---|---|
| `<name>` | Only projects matching this name. |
| `--json` | Write JSON for another program to read. |

Lists Name, Framework, Ports, Profiles and Project. When nothing has been scanned yet, it scans first. It warns when
no roots are configured.

### scan

```text
orihosts scan [options]
```

| Option | Description |
|---|---|
| `--json` | Write JSON for another program to read. |

Walks the roots again and saves the result. A folder counts when it holds `Properties\launchSettings.json` and a
`.csproj`, `.fsproj` or `.vbproj` file. Only launch profiles with `"commandName": "Project"` are kept. The scan
does not enter folders named in `skipDirs`, folders whose name starts with a dot, links, or protected paths. It
also records every `orihosts.json` it passes. See [How it works](how-it-works.md#the-catalog).

### port

```text
orihosts port <port> [options]
```

| Argument or option | Description |
|---|---|
| `<port>` | The port number. |
| `--json` | Write JSON for another program to read. |

Says whether the port is free. For each process that listens on it: pid, process name, the host it is (and whether
it is protected), the addresses, the program path and the masked command line. Then each catalog project whose
launch profiles use the port.

### newport

```text
orihosts newport [options]
orihosts free [options]
```

| Option | Description |
|---|---|
| `--from <from>` | Start looking at this port (default: `ports.from` in the config). |
| `--count <count>` | How many blocks to find. Default: `1`. |
| `--json` | Write JSON for another program to read. |

Finds blocks of `ports.blockSize` ports (10 by default), aligned to the block size, where no port is listened on or
claimed by a catalog project, a protected host or an instance. For each block it prints the range, the https and
http addresses (offsets `ports.httpsOffset` and `ports.httpOffset`, 2 and 1 by default) and the value to paste into
a launch profile's `applicationUrl`, such as `https://localhost:7412;http://localhost:7411`. Exit code `1` when
no block is found.

### open

```text
orihosts open <name> [<path>] [options]
```

| Argument | Description |
|---|---|
| `<name>` | The host to open. |
| `<path>` | A path to add to the address. |

Opens the address of the first running host that matches and has one. It opens only addresses on this machine;
anything else is refused with exit code `3`.

### logs

```text
orihosts logs <name> [options]
```

| Argument or option | Description |
|---|---|
| `<name>` | The host whose output to show. |
| `--tail <tail>` | How many lines from the end. Default: `40`. |
| `-f`, `--follow` | Keep reading as it grows; Ctrl+C ends. |
| `--app` | The app's own newest log file, not the captured output. |
| `--errors` | Only what the host wrote to its error stream. |
| `--raw` | Show lines as written, without masking what looks like a secret. |

The captured output is the log `start` writes. The app's own log is the newest `*.log` file in the project's
`App_Data\logs` folder. Without `--app` or `--errors`, the command shows the captured output, or the app's log when
nothing was captured. The first line is the path of the file shown. Lines that look like they hold a secret are
masked unless you add `--raw`. Exit code `1` when there is no log.

### watch

```text
orihosts watch [options]
```

| Option | Description |
|---|---|
| `--seconds <seconds>` | Seconds between looks. Default: `3`. |
| `--all` | Also every other .NET app that listens on a port. |

Redraws the host table every few seconds (at least 1), with the last eight changes below it: a host started, a host
stopped, or its health changed. `q` or Ctrl+C quits.

### doctor

```text
orihosts doctor [options]
```

| Option | Description |
|---|---|
| `--json` | Write JSON for another program to read. |

Looks at every .NET app that listens, with its health, and reports in three sections: Hosts, Ports and Tooling.
Exit code `1` when any finding is a problem. The checks are listed in [Troubleshooting](troubleshooting.md#doctor).

## Starting and stopping

### start

```text
orihosts start <name> [options]
```

| Argument or option | Description |
|---|---|
| `<name>` | A catalog project, a project path, or (with `--force`) a protected host. |
| `--launch-profile <launch-profile>` | The launch profile to use (default: the first). |
| `--watch` | Run with dotnet watch. |
| `--no-build` | Skip the build. |
| `--no-wait` | Return at once, without waiting for it to answer. |
| `--open` | Open it in the browser when it answers. |
| `--timeout <timeout>` | Seconds to wait for it to answer (default: `start.timeoutSec` in the config). |
| `--force` | Also act on protected hosts. |
| `--dry-run` | Say what would happen and change nothing. |

What it runs:

- `dotnet run --project <project> --launch-profile <profile>`, or with watch
  `dotnet watch --non-interactive run --project <project> --launch-profile <profile>`, plus `--no-build` when asked.
- The launch profile is the one on the command line, else `profile` in `orihosts.json`, else the first profile
  with `"commandName": "Project"`. Watch is on with `--watch`, else when `orihosts.json` says `"watch": true`.
- The environment is the one `start.environment` in the user config chooses, plus the host's `env` from
  `orihosts.json` with each `${NAME}` filled in. A `${NAME}` that is not set stops the start with exit code `2`.
- Unless you pass `--open`, the start sets `DOTNET_WATCH_SUPPRESS_LAUNCH_BROWSER=1`, so `dotnet watch` opens no
  browser.

What it refuses:

- When the same project already runs on the profile's ports, it says so and exits with `0`.
- A project inside a protected folder, or a protected host by name, needs `--force` (exit code `3`).
- A port of the launch profile that something already listens on stops the start (exit code `3`).

Then it waits. The phases it prints are `building`, `starting` and `answering`. The host counts as up when it
answers an HTTP request with any status code. A host that listens on no port and whose `orihosts.json` says
`"health": { "type": "process" }` counts as running once its process has run for two seconds.

| Outcome | Exit code |
|---|---|
| Up, or running | `0` |
| It ended before it started. The last 15 lines of its output are printed, masked. | `1` |
| Still starting when the timeout (240 seconds by default) ran out. It keeps going. | `4` |

### stop

```text
orihosts stop [<name>] [options]
orihosts kill [<name>] [options]
```

| Argument or option | Description |
|---|---|
| `<name>` | A host name or a pid. |
| `--id <id>` | The host with this pid. |
| `--port <port>` | The host listening on this port. |
| `--all` | Stop every host the name matches; also look beyond the roots. |
| `--now` | End it at once, without asking it to finish first. |
| `--force` | Also act on protected hosts. |
| `--dry-run` | Say what would happen and change nothing. |

Give a name, a pid, `--id` or `--port`; with none of them the exit code is `2`. When the name matches hosts with
different names, the command stops with exit code `2` unless you add `--all`. When nothing matches, it warns and
exits with `0`.

A host `orihosts` started is asked to stop: it gets Ctrl+C and `stop.graceSec` seconds (10 by default) to finish,
then it is ended. Any other host, or any host with `--now`, is ended at once together with its process tree and
the `dotnet run` or `dotnet watch` above it. A protected host is skipped with a warning unless you add `--force`,
and the exit code is then `3`. A host that is still running afterwards gives exit code `1`.

### restart

```text
orihosts restart <name> [options]
```

| Argument or option | Description |
|---|---|
| `<name>` | The host to restart. |
| `--no-build` | Skip the build. |
| `--open` | Open it in the browser when it answers. |
| `--force` | Also act on protected hosts. |
| `--dry-run` | Say what would happen and change nothing. |

Stops the host and starts it again with the launch profile it was running with, under `dotnet watch` if it was. A
host that is not running is started. Only a host of kind `dev`, or a protected host with `--force`, can be
restarted. For any other kind the tool does not know how it was started, and the command fails with exit code `1`. It waits as `start` does, with the timeout from the config.

### killall

```text
orihosts killall [options]
```

Aliases: `kill-all`, `stopall`.

| Option | Description |
|---|---|
| `--all` | Every .NET app that listens, not only those under the roots. |
| `--yes` | Do not ask first. |
| `--now` | End them at once, without asking them to finish first. |
| `--force` | Also act on protected hosts. |
| `--dry-run` | Say what would happen and change nothing. |

Prints the hosts it would stop and asks for confirmation (the default answer is no). Protected hosts are kept and
named unless you add `--force`. When there is no terminal to ask in, it needs `--yes`, or it stops with exit code
`2`. Each host is stopped as [`stop`](#stop) does.

## Working in a repository

`up`, `down` and `build` work from the `orihosts.json` at or above the current folder. See
[Repository config](repository-config.md).

### up

```text
orihosts up [<host|group>...] [options]
```

| Argument or option | Description |
|---|---|
| `<host\|group>` | Hosts or groups from this repository's `orihosts.json` (default: every host), or one host by any name. |
| `--launch-profile <launch-profile>` | The launch profile to use, for one host. |
| `--watch` | Run with dotnet watch. |
| `--no-build` | Skip the build. |
| `--no-wait` | Do not wait for each host to answer before the next. |
| `--open` | Open each in the browser when it answers. |
| `--timeout <timeout>` | Seconds to wait for each host (default: `start.timeoutSec` in the config). |
| `--force` | Also act on protected hosts. |
| `--dry-run` | Say what would happen and change nothing. |

Starts the named hosts and groups, or every host, each after the hosts it depends on. A dependency is started even
when you did not name it. Each host is started as [`start`](#start) does, and the next starts only once it is up.
When one does not come up, `up` stops there, names the hosts it did not start, and returns that host's exit code.
Hosts already running are left as they are.

With one word that is not a host or group in the file, `up` is the same as `start` for that name. Outside a
repository, `up` with no name or several names stops with exit code `2`. `--launch-profile` with more than one host
stops with exit code `2`: set `profile` in `orihosts.json` for each instead.

### down

```text
orihosts down [<host|group>...] [options]
```

| Argument or option | Description |
|---|---|
| `<host\|group>` | Hosts or groups from this repository's `orihosts.json` (default: every host), or one host by any name or pid. |
| `--now` | End them at once, without asking them to finish first. |
| `--all` | With one name: stop every host it matches. |
| `--force` | Also act on protected hosts. |
| `--dry-run` | Say what would happen and change nothing. |

Stops the named hosts and groups, or every host, each before the hosts it depends on. Unlike `up`, it stops only
what you named. A host that is not running is reported and skipped. With one word that is not a host or group in
the file, `down` is the same as [`stop`](#stop) for that name or pid.

### build

```text
orihosts build [<host|group>...] [options]
```

| Argument or option | Description |
|---|---|
| `<host\|group>` | Hosts or groups from this repository's `orihosts.json` (default: every host), or one project by any name. |
| `-c`, `--configuration <configuration>` | The build configuration (default: the project's own, usually Debug). |
| `--dry-run` | Say what would happen and change nothing. |

Runs `dotnet build <project> -nologo` for each host, dependencies first, in the terminal. It stops at the first
build that fails, with exit code `1`.

### init

```text
orihosts init [options]
```

| Option | Description |
|---|---|
| `--global` | Write the user config for this machine, not a repository's file. |
| `--solution <solution>` | The solution to read, when the folder holds several or none. |
| `--root <root>` | With `--global`: a folder that holds your repositories. Repeat for several. |
| `--no-schema` | Do not write the JSON schema next to the file. |
| `--force` | Replace an existing file. |
| `--dry-run` | Say what would happen and change nothing. |

For a repository, `init`:

1. Finds the solution (`.slnx` or `.sln`) in the current folder, or in the nearest folder above it inside the same
   repository. Several solutions in one folder is an error: name one with `--solution`. With no solution it reads
   every project under the folder.
2. Lists the solution's projects with `dotnet sln list` and evaluates each with `dotnet msbuild -getProperty`,
   without building.
3. Keeps the projects that run and are not test projects. Each gets a short name: the last part of the project
   name in lower case (`Shop.Api` becomes `api`), or more of the name when the last parts clash.
4. Gives `"health": { "type": "process" }` to a project that is not a web project and has no address.
5. Writes `orihosts.json` next to the solution, and `orihosts.schema.json` beside it unless `--no-schema`.

It prints notes for what it leaves to you: a web project with no address (with a free block of ports to use), an
EF Core project's `DbContext` and the `ef.guard` to add, and a host whose `appsettings*.json` mentions another
host's `localhost` port, which may need a `dependsOn`. An existing file is refused with exit code `3` unless you add
`--force`.

With `--global`, `init` writes the [user config](user-config.md) with the given roots, each of which must be an
existing folder. Without `--root`, in an interactive terminal, it asks for them. If the earlier PowerShell scripts
are on `PATH` with their `hosts.json`, it offers to import that file instead. It also writes
`orihosts.user.schema.json` beside the config, unless `--no-schema`.

### config

```text
orihosts config path [--user] [--repo]
orihosts config show [--user] [--repo]
orihosts config validate [<file>]
orihosts config schema [--user] [--out <out>]
```

| Command | Description |
|---|---|
| `path` | Say where the config files are. `--user` or `--repo` prints only that one. |
| `show` | Print the settings in effect, with values that look like secrets masked. `--user` or `--repo` prints only that one. |
| `validate` | Check the config files and say what is wrong with them. `<file>` is a file to check (default: the user config and this repository's `orihosts.json`). |
| `schema` | Print the JSON schema of `orihosts.json`; with `--user`, of the user config. `--out` writes it to a file instead of printing it. |

`config show` prints the user config with its defaults filled in. An `env` value is masked when its name looks like
a secret (it holds `Password`, `Secret`, `Token`, `ApiKey`, `ConnectionString` and the like), unless the value only
refers to a variable with `${NAME}`.

`config validate` exits with `2` when it finds a problem. A file named `orihosts.json` is checked as a repository
file; any other file as a user config.

### migrate

```text
orihosts migrate --from <from> [options]
```

| Option | Description |
|---|---|
| `--from <from>` | The earlier PowerShell scripts' `hosts.json`. Required. |
| `--dry-run` | Show the result without writing it. |
| `--force` | Replace an existing config file. |

Reads the `hosts.json` of the earlier PowerShell scripts and writes its roots, protected hosts and instances as the
user config. An existing user config is refused with exit code `3` unless you add `--force`. A key it does not know
is an error. The earlier spellings of options keep working, see [Earlier spellings](#earlier-spellings).

## Housekeeping

### tidy

```text
orihosts tidy [options]
```

| Option | Description |
|---|---|
| `--force` | Shut the build servers down even while a build runs. |
| `--dry-run` | Say what would happen and change nothing. |

Removes the records of hosts whose supervisor has ended. Then it shuts down the build servers (MSBuild nodes, the
compiler server and the Razor server) with `dotnet build-server shutdown`, and ends any MSBuild node that stays.
While a `dotnet build`, `publish`, `test`, `pack` or `msbuild` runs, it refuses with exit code `3`, because shutting
the servers down would break that build. Add `--force` to do it anyway.

### clean

```text
orihosts clean [<path>] [options]
```

| Argument or option | Description |
|---|---|
| `<path>` | The folder to clean (default: the current one). |
| `--shutdown-build-servers` | Shut the build servers down first: they can hold files in bin and obj. |
| `--force` | Also clean protected folders. |
| `--dry-run` | Say what would happen and change nothing. |

Deletes the `bin` and `obj` folders that sit beside a project file, under the folder. It does not enter `.git`,
`node_modules`, `.vs`, links, or protected folders. A `bin` or `obj` folder that a running .NET app runs from is
kept and named. A folder inside a protected path is refused with exit code `3` unless you add `--force`. It prints
the size of each folder and the total. Exit code `1` when a folder could not be deleted; a build server may hold
it, and `orihosts tidy` shuts them down.

## Other commands

### dashboard

```text
orihosts dashboard [options]
orihosts serve [options]
```

| Option | Description |
|---|---|
| `--port <port>` | The port to listen on (default: `dashboard.port` in the config, 7390). |
| `--no-open` | Do not open the browser; print the link only. |

Starts the local web dashboard and opens it in the browser with a link that works for this run only. It runs until
Ctrl+C; hosts keep running after it ends. When the port is taken, it fails with exit code `1`. See
[Dashboard](dashboard.md).

### ef

```text
orihosts ef <name> [<command>...] [options]
```

| Argument or option | Description |
|---|---|
| `<name>` | The host whose DbContext to work with. |
| `<command>` | `migrations add <name>` \| `migrations list` \| `migrations remove` \| `update [migration]`. Options for dotnet ef go after `--`. |
| `--dry-run` | Show the dotnet ef command and run nothing. |

Runs `dotnet ef` with the project, startup project and context filled in from `orihosts.json`. `update` and
`migrations remove` pass a database guard first. See [Entity Framework Core](entity-framework.md).

### completion

```text
orihosts completion <bash|pwsh|zsh>
```

Prints a script that completes commands and host names. Add it to the shell's profile, see
[Shell completion](getting-started.md#shell-completion).

### help

```text
orihosts help
```

Shows the commands, as `orihosts --help` does.
