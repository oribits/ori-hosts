# Troubleshooting

## doctor

Start with:

```text
orihosts doctor
```

It looks at every .NET app that listens, with its health, and reports in three sections. A problem makes the exit
code `1`; warnings do not.

| Section | Finding | Level | What to do |
|---|---|---|---|
| Hosts | How many hosts run, counted as `list` counts them, and how many projects are in the catalog. .NET apps that listen outside the roots are counted apart. | ok | |
| Hosts | A protected host is not running. | problem | Start it: `orihosts start <name> --force`. |
| Hosts | A protected host runs but does not answer as up. | warning | `orihosts logs <name>`. |
| Hosts | A host answers with an error, slowly, or not at all. | warning | `orihosts logs <name>`. |
| Hosts | A host listens on every network interface, not only `localhost`. | warning | Check its `applicationUrl`: other machines can reach it. |
| Hosts | A host runs from a worktree. | warning | Stop it if you forgot it. |
| Hosts | A host has been up for `doctor.longRunningDays` days (3) or more. | warning | Restart or stop it. |
| Hosts | A `dotnet run` or `dotnet watch` has no running app under it. | warning | It is building, or was left behind. If left behind, end that process. |
| Hosts | A host under watch did not build, its last change did not build, or its app ended and `dotnet watch` waits for a file to change. | warning | `orihosts logs <name> --since rebuild`. |
| Hosts | Records of hosts that are no longer running. | warning | `orihosts tidy`. |
| Ports | Two projects claim the same port in their launch settings. | warning | Give one a new block: `orihosts newport`. |
| Ports | A port a project claims is held by another process. | warning | `orihosts port <port>`. |
| Tooling | Build servers hold more than `doctor.buildServerMemoryMb` MB (1500). | warning | `orihosts tidy`. |
| Tooling | The HTTPS development certificate is missing, expired or not trusted. | problem | `dotnet dev-certs https --trust`. |
| Tooling | The certificate could not be checked: `dotnet` did not start or did not finish. | warning | Check that the .NET SDK is on the `PATH`. |
| Tooling | Catalog projects no longer exist. | warning | `orihosts scan`. |
| Tooling | The catalog is older than `doctor.catalogMaxAgeDays` days (7). | warning | `orihosts scan`. |
| Tooling | An `orihosts.json` has a problem. | warning | `orihosts config validate` in that repository. |

The certificate check runs `dotnet dev-certs https --check --trust`.

## `dotnet tool update` fails because files are in use

Each host `orihosts` started runs under a supervisor, and the supervisor is `orihosts` itself. Stop them, and close
any running dashboard, before you update:

```text
orihosts killall
dotnet tool update --global orihosts
```

`killall` leaves protected hosts running. Stop one that `orihosts` started with `orihosts stop <name> --force`.

For a local tool, use `dotnet tool update orihosts` in the repository instead.

## A host does not appear in the catalog

- Run `orihosts scan`. The catalog is saved and is not refreshed by itself.
- Check that the project's folder is under one of your `roots` (`orihosts config show --user`).
- The project's folder must hold `Properties\launchSettings.json` with at least one profile with
  `"commandName": "Project"`.
- The scan does not enter folders named in `skipDirs`, folders whose name starts with a dot, or protected paths.
- A project without launch settings, such as a worker, can be added through the repository's `orihosts.json`.
- You can always start a project by its path: `orihosts start C:\Code\shop\src\Shop.Api`.

## A host does not appear in `orihosts list`

Without `--all`, only apps under your roots, in a repository with an `orihosts.json`, started by `orihosts`, or
protected are listed. `orihosts list --all` also shows every other .NET app that listens on a port. Check the
`ignore` patterns in the user config too.

## "Port ... is taken by ..."

Something already listens on a port of the launch profile, so the start was refused (exit code `3`). Find out what:

```text
orihosts port 7401
```

Stop it, or give the project a new block of ports: `orihosts newport` prints one with the `applicationUrl` value to
paste into `launchSettings.json`.

When the holder is a host, the message names it: "Port 7401 is taken by shop (pid 41, dev)".

### The port is taken by the main checkout

A worktree copy (`shop@fix-cart`) starts with the same launch settings as the main checkout, so while `shop` runs,
the copy's ports are taken, and the other way round. The message then says so and how to fix it. Give the copy its
own ports: `orihosts newport` proposes free ones; put them in the copy's `Properties\launchSettings.json` (in the
worktree, not in the main checkout), or add a second profile there and start the copy with
`--launch-profile <profile>`. The same holds for two worktrees of one project. With `--json`, the refused result
holds `port` (the port, `holderPid`, `holderName`, `holderKind`) and `hint`.

## A start ends with exit code `4`

The host was still starting when the wait ended (240 seconds by default). It keeps going. Follow its output:

```text
orihosts logs shop/api -f
```

A first build of a large solution can take longer than the wait: raise `start.timeoutSec` in the user config, or
pass `--timeout`.

## A watch build failed

With `--watch`, a build that fails does not end the host: `dotnet watch` waits for a fix. `start` and `wait` end at
once with exit code `1` and the outcome `build-failed`, and list the build errors (with `--json`, in `errors`).
`orihosts list` shows the host as `build failed`, or, when a later change did not build while the app runs, adds
"last change did not build": the app then runs the code from before that change.

Fix the error and save: `dotnet watch` builds again by itself. Wait for the host right after the save; the wait
holds until `dotnet watch` has taken the fix in, so it does not report the old errors again. To see what the last
rebuild printed:

```text
orihosts wait shop/api
orihosts logs shop/api --since rebuild
```

`orihosts stop <name>` ends the watch.

## A wait says `dotnet watch` has not reacted to a file

A source file of the project was saved after the last rebuild, and `dotnet watch` did not react to it within 3
seconds: it may not watch that file (one the project leaves out), or it missed the save, as it can when the file is
saved while it restarts the app. The wait ends as things are and names the file (with `--json`, in
`unseenChange`); the host may still run the code from before it. Save the file again to have `dotnet watch` take it
in, or restart the host with `orihosts restart <name>`.

Only source files count: code, Razor, styles and scripts, resources, project and MSBuild files, by their extension.
The files an app writes as it runs (logs, databases, uploads, anything under `App_Data`) never do, nor a `.json`,
`.txt` or `.md`, nor a file whose time is ahead of the clock. The [`wait`](commands.md#wait) section has the whole
rule.

## "... stopped ... without starting"

The host ended before it answered. `start` prints the last 15 lines of its output and the path of the whole log.
`orihosts logs <name> --errors` shows what it wrote to its error stream.

## "... cannot start: ... needs ${NAME} ..., which is not set"

An `env` value in `orihosts.json` refers to a variable that is not set in the environment you run `orihosts` from.
Set it there and start again.

## A variable reaches the terminal but not the host

By default, hosts start with the signed-in user's environment, as a new terminal would get it, not with the
environment of the terminal you started them from. Pass the variable through `env` in `orihosts.json` with
`${NAME}`, or set `"start": { "environment": "inherit" }` in the user config.

## "matches several hosts" or "matches several projects"

A name is matched exactly, then as the start of a name, then anywhere in a name. Type more of it, or the full
catalog name from `orihosts catalog`. `stop` and `down` take `--all` to act on every match.

## `killall` in a script stops with "Nobody to ask"

`killall` asks before it stops anything. In a script, add `--yes`.

## `clean` could not delete a folder

A build server may hold files in `bin` or `obj`. Run `orihosts tidy`, or `orihosts clean --shutdown-build-servers`.

## The dashboard says the link was already used, or is from an earlier run

Each run of `orihosts dashboard` makes a new link, and the link opens the dashboard once, in one browser. The
browser that used it stays signed in until the command ends. For another browser, or after clearing cookies, run
the command again and use the link it prints.

## The dashboard says it answers only as localhost

Open it as `http://127.0.0.1:<port>` or `http://localhost:<port>`, as the printed link does. A name that points
elsewhere is refused.

## The dashboard does not start

Its port (7390 by default) is taken. `orihosts port 7390` says by what. Pick another with `--port`, or set
`dashboard.port` in the user config.

## A config file is refused

The message gives the file, the line and the column. A key the file does not know is an error. In `orihosts.json`,
machine-wide keys such as `roots` or `protected` are errors: they belong in the user config. Check both files with:

```text
orihosts config validate
```

## Trying the tool apart from your own settings

Set `ORIHOSTS_HOME` to an empty folder. The user config, records, logs and catalog cache then live there, and your
own files are not touched.
