# orihosts {{version}}: guide for coding agents

orihosts starts, stops and checks the .NET apps ("hosts") of this machine's repositories: each runs hidden under
a supervisor of its own, with its output in a log. Use it in place of `dotnet run` and `dotnet watch`: a process
you start yourself is tied to your shell call, is not listed for you or the user, and keeps no log.

## Find what can be started and what runs

```shell
orihosts catalog --json   # what can be started: name, projectFile, profiles (name, urls)
orihosts list --json      # what runs: name, pid, kind, status, url, profile, project
```

Inside a repository with an `orihosts.json`, its short names work (`api`); elsewhere the catalog name does
(`shop/api`). `start` also takes the path of a project file or its folder.

`status` is `up` (answers below 500), `error` (500 or above), `slow`, `no answer`, `no port`, `running` (nothing
to ask), `building`, `build failed` or `waiting` (for a file to change). `pending: true`: no app yet; `pid` is
the `dotnet run` or `dotnet watch`. `watch`: what `dotnet watch` last said. `lastBuildFailed: true`: the last
change did not build and the app runs the code from before it. Each is left out when it does not apply.

## Start a host and wait until it answers

```shell
orihosts start <name> --json --healthy             # waits up to 240 s by default; --timeout <sec> to change
orihosts start <name> --json --healthy --watch     # rebuilds and restarts on each saved change
orihosts up --json --healthy                       # every host in this repository's orihosts.json, in order
orihosts up <group> --json --healthy               # a host or group from orihosts.json, and what it depends on
```

`--healthy` makes an answer of 500 or above count as not ready. The output is one JSON document,
`{ "exitCode": 0, "results": [...] }`, a result per host with `name`, `outcome`, `url`, `pid`, `log`, `message`:

- `started`, `already-running` (0): use `url`.
- `refused` (3): `port` names what holds the port (`holderName`, `holderPid`); `hint` says what to do when that
  is the same project from another checkout. A protected host is refused on purpose.
- `build-failed`, `failed` (1): fix what `errors` lists (`file`, `line`, `column`, `code`, `message`); `logTail`
  has the last lines of output. Without watch, start it again; under watch, save the fix and wait as below.
- `unhealthy` (1): it answers with server errors and keeps running. Read its log.
- `timed-out` (4): still starting, and it keeps going. Wait again, or read its log.
- `skipped` (0): `up` did not try it, because a host before it did not come up.

## After you edit code

Under watch, `dotnet watch` rebuilds or hot-reloads when a file is saved. Save, then wait at once: `wait` holds
until watch has taken in every file saved since its last build, so `ready` means the host runs your change.

```shell
orihosts wait <name> --healthy --json      # outcomes as for start, plus ready (0) and not-running (1)
orihosts logs <name> --since rebuild       # when needed: what the last rebuild printed
```

When watch does not react to a saved file within a few seconds, `wait` ends as things are and names the file
in `unseenChange`, with a `hint`: the host may run the code from before it. Save it again, or restart the host.

Without watch, the host runs the old code until you restart it, with the same profile:
`orihosts restart <name> --json --healthy`.

## Read what went wrong

A failed start or wait already carries `errors` and `logTail`; read those first. Then:

```shell
orihosts logs <name> --since start --json      # every line since the last start: path, lines, truncated
orihosts logs <name> --errors                  # only what it wrote to its error stream
orihosts logs <name> --until-match "Now listening" --for 60   # wait for a line
```

A follow with `--until-match` or `--for` ends with 0 when a line matched (or `--for` alone ran out), 1 when the
host ended first, 4 when the time ran out before a match. Lines that look like secrets are masked. When the
machine itself looks wrong, `orihosts doctor --json` checks hosts, ports and tooling (exit 1 on a problem), and
`orihosts port <port> --json` says what listens on a port.

## Stop what you started

```shell
orihosts stop <name> --json      # stopped, or not-running when it already was (both 0)
orihosts down <host> --json      # a host or group from orihosts.json, or one host by any name
```

Stop the hosts you started when your task is done, unless the user wants them running. Leave the others alone:
the user or another agent may be using them, and `orihosts down` with no name stops every host in the file. A
protected host is refused (3) on purpose; add `--force` only when the user asked for it.

## Work in a worktree

A copy of a repository in `<repository>\.claude\worktrees\<tree>` has hosts of its own, named `<name>@<tree>`
(`shop/api@fix-cart`), with their own logs. Inside the tree, `orihosts start <name>@<tree>` and `orihosts up`
start the copy, not the main checkout's host; from elsewhere, start it by its project path. When the main
checkout's host holds the port, the start is refused with a `hint`: `orihosts newport` gives free ports; add a
launch profile with them to the copy's `launchSettings.json` and start with `--launch-profile <profile>`. Stop
your `@<tree>` hosts when you are done; `orihosts stop <name>@<tree>` leaves the main host running.

## Commands that never end or that ask

- `orihosts watch` and `orihosts dashboard` run until Ctrl+C: use `orihosts list --json`.
- `orihosts logs <name> -f` runs until Ctrl+C: add `--for <sec>` or `--until-match <regex>`.
- `orihosts killall` stops every host, the user's too, so it is rarely right; it asks unless given `--yes`.
- `orihosts init --global` asks for folders unless given `--root <folder>`.

## Exit codes and output

{{exit-codes}}

With `--json`, standard output holds one JSON document and nothing else; progress and warnings go to standard
error. A command line that does not parse exits 2 with plain text on standard error.

## The environment a host gets

A host starts with the signed-in user's environment, not your shell's (`start.environment` is `"user"` in the
user config), so a variable you export in your shell does not reach it. Set it in the host's `env` in
`orihosts.json`; a value such as `"${SHOP_TOKEN}"` is read from the shell orihosts runs in.

## Commands (each takes `--help`)

{{commands}}
