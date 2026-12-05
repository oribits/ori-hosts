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
| [`wait`](#wait) | | Wait until hosts that are already started answer: after `--no-wait`, or after a change under watch. |
| [`killall`](#killall) | `kill-all`, `stopall` | Stop every running host, but the protected ones unless `--force`. |
| [`logs`](#logs) | `log` | Show a host's output: what start captured, or else the app's own newest log. |
| [`doctor`](#doctor) | | Check the machine's hosts, ports and tooling. |
| [`tidy`](#tidy) | | Shut down build servers and remove records of hosts that are gone. |
| [`clean`](#clean) | | Delete the bin and obj folders of the .NET projects under a folder. |
| [`watch`](#watch) | | A live table of the running hosts, with what started and stopped. |
| [`completion`](#completion) | | Print a script that completes commands and host names. |
| [`up`](#up) | | Start this repository's hosts in dependency order, waiting for each to be healthy. |
| [`down`](#down) | | Stop this repository's hosts, each before what it depends on. |
| [`build`](#build) | | Build the projects behind hosts with `dotnet build`. |
| [`init`](#init) | | Write `orihosts.json` for this repository from its solution; or, with `--global`, the user config. |
| [`config`](#config) | | Show, check and describe the config files. |
| [`dashboard`](#dashboard) | `serve` | Open the local web dashboard. Ctrl+C ends it. |
| [`ef`](#ef) | | Run `dotnet ef` for a host, guarded. |
| [`agent`](#agent) | | Print a guide for an AI coding agent: how to start, check and stop hosts with `orihosts`. |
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
- A worktree copy of a project (a coding agent's copy in `<repository>\.claude\worktrees\<tree>\`) is a host of
  its own, named after the same project in the main checkout plus `@tree`: `shop@fix-cart`, `shop/api@fix-cart`.
  It has its own record and log. Inside a worktree, its copies are in the catalog too, so
  `orihosts start shop@fix-cart` works there; elsewhere, start it by its path. Inside a worktree with its own
  `orihosts.json`, a short name means the copy: `orihosts up` there starts `shop/api@fix-cart`, not `shop/api`.
- A host that `orihosts` started keeps the name it was started under, as its record and logs do, also when the
  catalog names its project otherwise since (a root added or taken away): `Shop.Web`, started by its path, stays
  `Shop.Web` when the catalog now says `shop/Shop.Web`. Both names find it, and `restart` keeps the name.
- A name is matched without regard to case: first exactly, then as the start of a name, then anywhere in a name.
  A name that is exactly a known host's picks only that host and its worktree copies, so `shop` never reaches
  `shop-prod`. Where a command acts on one host (`stop` without `--all`, `down` with one name, `restart`, `logs`,
  `info`), a host with exactly that name wins over its copies: `stop shop` leaves `shop@fix-cart` running.
- A protected host is picked for `start` by its full name only. Part of its name never picks it.
- Where a command acts on one host or project and the name matches several, it stops and lists them. Be more
  specific, or type the full name. The exit code is `2`.

`start`, `build` and `ef` also accept the path of a project file, or of a folder that holds one. That project does
not have to be in the catalog.

### JSON output

`list`, `info`, `catalog`, `scan`, `port`, `newport`, `doctor` and `logs` take `--json`, and so do the commands that
change what runs: `start`, `stop`, `restart`, `up`, `down` and `build`, and `wait`. The JSON goes to standard output
with camel-case property names. Command lines in it are already masked (see [How it works](how-it-works.md#masking-secrets)).
Warnings and errors go to standard error, so standard output holds the JSON and nothing else.

With `--json`, `start`, `stop`, `restart`, `up`, `down`, `build` and `wait` write one document when they end, and what
they would otherwise print as they go ("Starting…", the phases) goes to standard error:

```json
{
  "exitCode": 1,
  "results": [
    {
      "name": "shop/api",
      "action": "start",
      "outcome": "build-failed",
      "dryRun": false,
      "profile": "https",
      "log": "C:\\Users\\you\\AppData\\Local\\orihosts\\logs\\shop_api.log",
      "elapsedMs": 6120,
      "message": "shop/api stopped after 6s without starting. The whole output is in …",
      "errors": [
        {
          "file": "D:\\x\\shop\\src\\Shop.Api\\Program.cs",
          "line": 12,
          "column": 5,
          "severity": "error",
          "code": "CS1002",
          "message": "; expected",
          "project": "D:\\x\\shop\\src\\Shop.Api\\Shop.Api.csproj"
        }
      ],
      "logTail": [ "…the last 15 lines of its output, masked…" ]
    },
    { "name": "shop/web", "action": "start", "outcome": "skipped", "dryRun": false, "message": "Not started, because api is not up." }
  ]
}
```

- `exitCode` is the command's exit code: the highest that any result stands for.
- `results` holds one entry per host, in the order they were acted on. Besides `name`, `action` (`start`,
  `restart`, `stop`, `build` or `wait`), `outcome` and `dryRun`, an entry has what is known of `pid`, `url`, `urls`,
  `status`, `healthCode`, `profile`, `log`, `elapsedMs` and `message`. A start that failed adds `errors` (the build
  errors found in its log: `file`, `line`, `column`, `severity`, `code`, `message`, `project`) and `logTail`, and so
  does a `wait` that failed; a `build` that failed adds `errors`. A start refused for a taken port adds `port` (`port`, `holderPid`,
  `holderName`, and `holderKind` when the holder is a host) and, when the holder is the same project in the main
  checkout or another worktree, `hint`. A wait under `dotnet watch` that ended while watch had not reacted to a
  saved file adds `unseenChange` (the file) and `hint` (see [`wait`](#wait)).
- `error` is there only when the command ended on a failure of its own, such as a name that matches nothing or a
  broken config: `kind` is `not-found`, `usage`, `config`, `refused`, `failed` or `interrupted`, and `message` says
  what happened. The results gathered before it are still listed.

| Outcome | Action | Exit code |
|---|---|---|
| `started` | start, restart | `0` |
| `ready` | wait: it answers, or runs when it listens on no port | `0` |
| `already-running` | start, restart | `0` |
| `launched` | start, restart: with `--no-wait`, started without waiting for it | `0` |
| `skipped` | start: `up` did not try it, because a host before it did not come up | `0` |
| `stopped` | stop | `0` |
| `not-running` | stop: nothing to stop | `0` |
| `built` | build | `0` |
| `failed` | start, restart, build, wait | `1` |
| `build-failed` | start, restart, wait: it ended without starting and its log holds build errors, or under watch its build failed and `dotnet watch` waits for a fix | `1` |
| `unhealthy` | start, restart, wait with `--healthy`: it answered with server errors (500 or above) until the time ran out; it keeps running | `1` |
| `not-running` | wait: nothing to wait for | `1` |
| `still-running` | stop, restart: it was still running afterwards; a restart then does not start it again | `1` |
| `refused` | start, restart, stop: a protected host without `--force`, a port already taken, a guard said no | `3` |
| `timed-out` | start, restart, wait: still starting when the wait ended; it keeps going | `4` |

With `--dry-run` the results carry `"dryRun": true` and the outcome the command would aim for, and nothing is done.
A command line that cannot be read is reported before any command runs, as plain text on standard error with exit
code `2`, and standard output stays empty. So is a number out of range: `--timeout` takes 0 to 86400 seconds,
`logs --for` 1 to 86400, `logs --tail` 0 to 1000000.

Ctrl+C ends a command where it is: a wait stops waiting, a build that runs is ended, and the document says
`interrupted` with exit code `1`; hosts that were started keep running. A command that does not end within ten
seconds of the Ctrl+C (a stop in the middle of ending a process tree) is ended with the process, and the document
is written all the same, unless the command had written it already. Either way standard output holds one
document.

### Exit codes

| Code | Meaning |
|---|---|
| `0` | Done. Also when there was nothing to do, such as stopping a host that is not running. |
| `1` | Failed: a host did not start or stop, a build failed, a name matched nothing, `doctor` found a problem. |
| `2` | Usage or config error: a command line that cannot be read (an unknown option, a missing argument), no host named, a name that matches several hosts or projects where one was wanted, an `ef` command it does not have, an invalid config file, a `${NAME}` that is not set. |
| `3` | Refused: a protected host without `--force`, a port already taken, a guard said no, a file that already exists, a section edited by hand (`init --agent`). |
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

`orihosts` itself, a running dashboard included, is never listed. Without `--all`, the list holds the .NET apps that run from under your roots, from a repository that has an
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
| `building` | `orihosts` started it and its app is not there yet: the `dotnet run` or `dotnet watch` still builds. |
| `build failed` | Started with watch, its build failed, and `dotnet watch` waits for a fix. |
| `waiting for a change` | Started with watch, its app ended, and `dotnet watch` waits for a file to change. |

A host `orihosts` started is listed before its app is there, so that it can be stopped or restarted while it builds:
its pid is then the `dotnet run` or `dotnet watch`, it has no address, and it is asked nothing. A host under watch
whose last change did not build keeps running the code from before it; the list adds "last change did not build".
With `--json` such a host has `"pending": true` and a `status` of `building`, `build failed` or `waiting`, a host
under watch has `watch` (`building`, `running`, `build-failed` or `waiting`: what `dotnet watch` last said), and a
host whose last change did not build has `"lastBuildFailed": true`. Each is left out when it does not apply.

Kind is one of `dev` (runs from a catalog project), `worktree` (runs from a worktree copy of a repository in
`.claude\worktrees\<tree>`, named `name@tree`, with its own project and log), `instance` (a named copy from the user
config), `protected`, or `published` (any other .NET app).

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
no block is found, with `--json` too. `--count` must be 1 or more.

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
| `--tail <tail>` | How many lines from the end. Default: `40`. With `--since`, the most lines to show, the newest kept. Default: `1000`. |
| `-f`, `--follow` | Keep reading as it grows; Ctrl+C ends. |
| `--since <when>` | The lines from a time on: `90s`, `5m` or `2h` ago, `HH:mm` or `HH:mm:ss` today, a date and time such as `2026-12-05T14:30` (local unless it names a zone), or `start` or `rebuild`: from the last start of the host, or the last rebuild `dotnet watch` made. |
| `--until-match <regex>` | Follow until a line matches this regular expression, then end. At most `start.timeoutSec` unless `--for` says otherwise. |
| `--for <sec>` | Follow for this many seconds, then end. |
| `--timestamps` | Put the local time each line was written (`HH:mm:ss.fff`) before it. |
| `--app` | The app's own newest log file, not the captured output. |
| `--errors` | Only what the host wrote to its error stream. |
| `--raw` | Show lines as written, without masking what looks like a secret. |
| `--json` | Write one JSON document. A follow then needs an end: `--for` or `--until-match`. |

The captured output is the log `start` writes. The app's own log is the newest `*.log` file in the project's
`App_Data\logs` folder. Without `--app` or `--errors`, the command shows the captured output, or the app's log when
nothing was captured. The path of the file shown goes to standard error, so standard output holds the log lines
alone. Lines that look like they hold a secret are masked unless you add `--raw`. Exit code `1` when there is no
log.

The supervisor puts the time before every line it captures (see [How it works](how-it-works.md#logs)); the
command leaves it out unless you add `--timestamps`. `--since start` begins at the line `orihosts: start <name>`,
`--since rebuild` at the last `orihosts: rebuild` (or at the start, with a warning, when there was no rebuild yet).
A log without times, such as the app's own log or one an older `orihosts` captured, cannot be read by time:
`--since` then warns and shows the last `--tail` lines.

`--until-match` and `--for` follow the log without `-f`. The pattern is tried on each line as written, before
masking and without its time. With `--since`, every line from that point on counts, so a line that is there
already ends the command at once: `orihosts logs shop --since rebuild --until-match "Now listening"`. Without
`--since`, the last lines are shown as usual but only new lines count. A bounded follow ends with:

| Exit code | When |
|---|---|
| `0` | A line matched; or `--for` ran out and no `--until-match` was given. |
| `1` | The run `orihosts` started ended before a line matched, or had ended already: then the command ends at once, after trying the lines from the `--since` point. Not checked for `--app`, or for a log of no run of `orihosts`, which is followed for the whole time. |
| `2` | The pattern is not a regular expression the tool can use, `--since` cannot be read, or `--json` was given with a `-f` that has no end. |
| `4` | The time ran out before a line matched. |

With `--json` the command writes one document when it ends; with a bounded follow it holds every line shown:

```json
{
  "path": "C:\\Users\\you\\AppData\\Local\\orihosts\\logs\\shop.log",
  "source": "output",
  "lines": [ "orihosts: rebuild", "…", "Now listening on: https://localhost:7412" ],
  "truncated": false,
  "timed": true,
  "from": "2026-12-05T13:57:39.296+00:00",
  "to": "2026-12-05T13:57:41.020+00:00",
  "matched": true
}
```

`source` is `output`, `errors` or `app`. `lines` are what the text output would print. `truncated` says that more
lines qualified than were kept. `timed` says whether the log has times; `false` means `--since` was not honoured.
`from` and `to` are the times of the first and last line, and `matched` is there only with `--until-match`. A
failure (no such host, no log yet, a bad option) is plain text on standard error with its exit code, and standard
output stays empty.

Ctrl+C ends `-f` with exit code `0`, wherever the follow was. It interrupts a follow that was to end by itself
(`--for`, `--until-match`): exit code `1`, and with `--json` no document.

Only a captured log has times of the supervisor's. The app's own log (`--app`) is shown as the app wrote it, a time
at the start of its lines included, and is never read by time.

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
| `--healthy` | Ready means an answer below 500; answering with server errors (5xx) until the time runs out is a failure. |
| `--force` | Also act on protected hosts. |
| `--dry-run` | Say what would happen and change nothing. |
| `--json` | Write JSON for another program to read. See [JSON output](#json-output). |

`--healthy` with `--no-wait` stops with exit code `2`: there is no wait for it to change.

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
- A host that `orihosts` started and that is still building or running is not started a second time, on another
  profile or by another name either (exit code `3`): its record and logs go by its name. Stop or restart it instead.
- A project inside a protected folder, or a protected host by name, needs `--force` (exit code `3`).
- A port of the launch profile that something already listens on stops the start (exit code `3`).

Then it waits. The phases it prints are `building`, `starting` and `answering`. The host counts as up when it
answers an HTTP request with any status code; with `--healthy`, with a status code below 500. A host that listens on
no port and whose `orihosts.json` says `"health": { "type": "process" }`, or that `orihosts` expects no port of,
counts as running once its process has run for two seconds.

| Outcome | Exit code |
|---|---|
| Up, or running | `0` |
| It ended before it started. The last 15 lines of its output are printed, masked. With `--json` they are in `logTail`, and the build errors among its output in `errors`. | `1` |
| With watch, its build failed. `dotnet watch` keeps running and waits for a fix, so the start ends at once instead of waiting out the timeout. The output and errors are given as above. | `1` |
| With `--healthy`, it answered 500 or above until the timeout ran out. It keeps running. | `1` |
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
| `--json` | Write JSON for another program to read. See [JSON output](#json-output). |

Give a name, a pid, `--id` or `--port`; with none of them the exit code is `2`. A host with exactly the name given
wins over its worktree copies, so `stop shop` stops `shop` and `stop shop@fix-cart` only that copy. When the name
matches hosts with different names otherwise, the command stops with exit code `2` unless you add `--all`, which
takes the copies too. When nothing matches, it warns and exits with `0`. A pid, `--id` and `--port` find the host
wherever it runs, also beyond the roots.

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
| `--timeout <timeout>` | Seconds to wait for it to answer (default: `start.timeoutSec` in the config). |
| `--healthy` | Ready means an answer below 500; answering with server errors (5xx) until the time runs out is a failure. |
| `--force` | Also act on protected hosts. |
| `--dry-run` | Say what would happen and change nothing. |
| `--json` | Write JSON for another program to read. See [JSON output](#json-output). |

Stops the host and starts it again with the launch profile it was running with, under `dotnet watch` if it was. A
host that is not running is started. Only a host of kind `dev` or `worktree`, or a protected host with `--force`,
can be restarted; a `worktree` host is started again from its own copy of the project. For any other kind the tool
does not know how it was started, and the command fails with exit code `1`. It waits as `start` does. A host that
is still building is restarted too: its `dotnet run` or `dotnet watch` is stopped and started again.

### wait

```text
orihosts wait [<host|group>...] [options]
```

| Argument or option | Description |
|---|---|
| `<host\|group>` | Hosts or groups from this repository's `orihosts.json` (default: every host of it that is started), or one host by any name. |
| `--timeout <timeout>` | Seconds to wait for each host (default: `start.timeoutSec` in the config). |
| `--healthy` | Ready means an answer below 500; answering with server errors (5xx) until the time runs out is a failure. |
| `--json` | Write JSON for another program to read. See [JSON output](#json-output). |

Waits for hosts that are already started, the way `start` waits: after a `start --no-wait`, or after a change to a
host under watch. It starts nothing. Each host is waited for in turn, each with the whole timeout. With no name
inside a repository it waits for the repository's hosts that are started; outside a repository it needs exactly one
name (exit code `2` otherwise). A host started a moment ago is looked for during ten seconds before it counts as
not running; its name is read then as for a running host, as `stop` reads it: the name it was started under, the
catalog's name for its project, or the start or a part of either.

```json
{
  "exitCode": 0,
  "results": [
    {
      "name": "shop/api",
      "action": "wait",
      "outcome": "ready",
      "dryRun": false,
      "pid": 18304,
      "url": "http://localhost:7401",
      "urls": [ "http://localhost:7401" ],
      "status": "up",
      "healthCode": 200,
      "profile": "http",
      "log": "C:\\Users\\you\\AppData\\Local\\orihosts\\logs\\shop_api.log",
      "elapsedMs": 3223,
      "message": "shop/api is up at http://localhost:7401 (200) after 3s."
    }
  ]
}
```

| Outcome | Exit code |
|---|---|
| `ready`: it answers, or runs when it listens on no port. | `0` |
| `build-failed`: under watch, its build failed. When an app still runs, its last change did not build and it runs the code from before it. The errors are those since the last rebuild began. | `1` |
| `failed`: it ended, or under watch its app ended and `dotnet watch` waits for a file to change. | `1` |
| `unhealthy`: with `--healthy`, it answered 500 or above until the timeout ran out. | `1` |
| `not-running`: nothing of that name runs. | `1` |
| `timed-out`: still starting when the timeout ran out. It keeps going. | `4` |

Under `dotnet watch`, `wait` is meant to run right after you save a file. The host is not ready while watch builds
or hot-reloads a change, even though its app still answers with the code from before it; and a host that runs, or
whose build failed, counts only once watch has taken in every source file saved since its last rebuild began.

The rule for a source file: it is in the project's folder or in that of a project it references, and its
extension is one the app's code is built or hot-reloaded from: `.cs`, `.vb`, `.fs`, `.fsi`, `.razor`, `.cshtml`,
`.vbhtml`, `.css`, `.scss`, `.sass`, `.less`, `.js`, `.mjs`, `.cjs`, `.ts`, `.tsx`, `.jsx`, `.html`, `.htm`,
`.resx`, `.xaml`, and the project and MSBuild files (`.csproj`, `.vbproj`, `.fsproj`, `.props`, `.targets`). Files
in `bin`, `obj`, `App_Data`, `node_modules`, `bower_components`, `jspm_packages` and folders whose name begins with
a dot never count, nor do files whose name begins with a dot, nor a file whose time is more than 2 seconds ahead of
the clock. So the files an app writes as it runs (its logs, a SQLite or LocalDB database, uploads, caches) never
hold a wait, and neither does a save of `appsettings.json`, a `.json` data file, a `.txt` or a `.md`, which the
app reads by itself without a rebuild. A look through the folders stops at the first newer file, and after 50,000
files and folders.

Watch reacts to a save within a fraction of a second, so when it has not reacted after 3 seconds (a file it does
not watch, or a save it missed, such as one made while it restarted the app), the wait ends as things are. The
result then names the file in `unseenChange` and its `message` and `hint` say so: the host may run the code from
before that file. Save it again, or restart the host. `orihosts logs <name> --since rebuild` shows what the last
rebuild printed.

A host started by orihosts 0.1.0, whose record keeps no watch phase, is waited for as before: its files are not
looked at.

Watch says how a change ended in English messages this tool knows (checked against SDK 11.0.100). Should a change
end with a message it does not know (an older SDK pinned by a repository's `global.json`, or watch in another
language), the host would look as if it were still building: so a change applied to the running app is taken as
done once watch has said nothing of it for 20 seconds, and the host's record says so in `phaseAssumed`. Work that is
visibly going on holds that off: a line of the build's counts as watch saying something (a line of the app's does
not), and while watch loads the projects again after a project file was saved (from `Loading projects` to `Loaded`),
however long a restore takes, the change is never taken as done.

```json
{
  "name": "shop/api",
  "action": "wait",
  "outcome": "ready",
  "url": "http://localhost:7401",
  "message": "shop/api is up at http://localhost:7401 (200) after 3s. dotnet watch has not reacted to D:\\x\\shop\\src\\Shop.Api\\Pages\\About.cshtml, saved after its last build, so this may be the code from before it.",
  "hint": "If that file matters to the app, save it again so that dotnet watch takes it in, or 'orihosts restart shop/api'; 'orihosts logs shop/api --since rebuild' shows what watch did.",
  "unseenChange": "D:\\x\\shop\\src\\Shop.Api\\Pages\\About.cshtml"
}
```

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
| `--healthy` | Ready means an answer below 500; answering with server errors (5xx) until the time runs out is a failure. |
| `--force` | Also act on protected hosts. |
| `--dry-run` | Say what would happen and change nothing. |
| `--json` | Write JSON for another program to read. See [JSON output](#json-output). |

Starts the named hosts and groups, or every host, each after the hosts it depends on. A dependency is started even
when you did not name it. Each host is started as [`start`](#start) does, and the next starts only once it is up.
When one does not come up, or is refused, `up` stops there, names the hosts it did not start, and returns that
host's exit code. With `--json` those hosts are listed with the outcome `skipped`.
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
| `--json` | Write JSON for another program to read. See [JSON output](#json-output). |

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
| `--json` | Write JSON for another program to read. See [JSON output](#json-output). |

Runs `dotnet build <project> -nologo` for each host, dependencies first, in the terminal. It stops at the first
build that fails, with exit code `1`. With `--json` the build's output is captured instead of shown (each build may
take up to 10 minutes), and a failed build's result lists the errors it found in it. Ctrl+C ends the build that
runs, and the command with exit code `1` (`interrupted`).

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
| `--agent` | Add a section for coding agents to this repository's `CLAUDE.md` and `AGENTS.md`, not `orihosts.json`. |
| `--force` | Replace an existing file, or with `--agent` a section edited by hand. |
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

With `--global`, `init` writes the [user config](user-config.md) to its default path,
`%APPDATA%\orihosts\config.json` (or under `ORIHOSTS_HOME` when that is set), with the given roots and every other
setting at its default. Each root must be an existing folder. Without `--root`, in an interactive terminal, it asks
for them. It also writes `orihosts.user.schema.json` beside the config, unless `--no-schema`.

With `--agent`, `init` writes no `orihosts.json`. It adds a short section to the repository's `CLAUDE.md`
and `AGENTS.md` that tells a coding agent to run [`orihosts agent`](#agent) before it starts, stops or checks a
host, and to use `orihosts` in place of `dotnet run` and `dotnet watch`. The files are in the repository's root
(the nearest folder above with `.git`), or in the current folder outside a repository:

- It updates `CLAUDE.md` and `AGENTS.md` where they exist, and creates both when neither does. When `CLAUDE.md`
  has a line `@AGENTS.md`, which makes Claude Code read `AGENTS.md`, it writes `AGENTS.md` only.
- The section sits between `<!-- orihosts:begin sha=… -->` and `<!-- orihosts:end -->`, and is added at the end
  of a file that has none, after one blank line. The rest of the file, its line endings and its byte order mark
  are kept.
- Run again, it leaves a section that says the same, and replaces one that an older `orihosts` wrote. A section
  edited by hand (its text no longer matches the `sha` in its first marker) or with damaged markers is refused
  with exit code `3`, and no file is written; `--force` replaces it, and only what lies between the markers.
- A file is read as UTF-8, with or without a byte order mark, or as UTF-16 with one, and written back the same
  way. A file in any other encoding (such as one saved in a Windows code page with an accented letter) is refused
  with exit code `3`, and no file is written: save it as UTF-8 and run again.
- Each file is opened for writing before any is written: a file that is read-only or locked stops the command
  with exit code `1`, and no file is written.
- `--dry-run` says what it would do to each file, a refusal included, and prints the section; it ends with the
  exit code the run would have. With `--force` it shows what a section edited by hand would be replaced with.

`--agent` with `--global`, `--solution`, `--root` or `--no-schema` stops with exit code `2`.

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
compiler server and the Razor server) with `dotnet build-server shutdown`, and ends any MSBuild node of the .NET
SDK that stays. Visual Studio's own MSBuild processes are left alone.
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

Deletes the `bin` and `obj` folders that sit beside a .NET project file (`.csproj`, `.fsproj` or `.vbproj`), under
the folder. A `bin` or `obj` folder anywhere else is not touched. It does not enter `.git`,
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

Starts the local web dashboard and opens it in the browser with a link that works once, for this run only. It runs until
Ctrl+C; hosts keep running after it ends. When the port is taken, it is refused with exit code `3`. See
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

### agent

```text
orihosts agent
```

Prints a guide for an AI coding agent to standard output, as plain Markdown and nothing else: what `orihosts` is
for, how to find, start, wait for, check and stop hosts with the command lines to use and what comes back, how
to work in a worktree, which commands never end or ask a question, the exit codes, and the environment a host
gets. Its first line names the version it describes, and its list of commands and table of exit codes come from
the tool itself, so they match the version installed. An agent reads it once, before it runs or checks a .NET
app; `orihosts init --agent` points a repository's `CLAUDE.md` and `AGENTS.md` to it.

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
