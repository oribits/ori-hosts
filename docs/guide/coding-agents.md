# Coding agents

A coding agent such as Claude Code, or any agent that reads `AGENTS.md`, can run your hosts with `orihosts` the
way you do. It starts a host, waits until it answers, reads its log after a change, and stops it again, and the
commands it needs answer with JSON and exit codes it can act on.

## Why not `dotnet run`

Left to itself, an agent runs `dotnet run` or `dotnet watch` in its own shell. That works badly:

- The process is tied to the shell call that started it. The call blocks, or the agent runs it in the background,
  where it can end with the call or with the agent's session.
- Nothing keeps a record of it. `orihosts list` finds the app once it runs, as it finds any .NET app, but while it
  builds, or after its build failed, there is nothing to list.
- It keeps no log. What the build and the app printed is gone once the call ends, so the agent cannot look back
  at why a change failed.

A host the agent starts with `orihosts` runs hidden under a supervisor of its own, like one you start. It outlives
the agent's shell call, it is listed with its health, and its output goes to a log with the time of each line. You
and the agent see the same hosts, and either of you can stop them.

## Set up a repository

Run this once in the repository, from any folder inside it:

```text
orihosts init --agent
```

It adds a short section to the files a coding agent loads at the start of every session, in the repository's
root (the nearest folder above with `.git`):

- It updates `CLAUDE.md` (Claude Code) and `AGENTS.md` (other agents) where they exist, and creates both when
  neither does.
- When `CLAUDE.md` has a line `@AGENTS.md`, Claude Code reads `AGENTS.md` too, so only `AGENTS.md` gets the
  section.
- The section is added at the end of the file, after one blank line. The rest of the file, its line endings and
  its byte order mark are kept.

The section says where the guide is, and little else:

```markdown
<!-- orihosts:begin sha=… -->
## Running the .NET apps

This repository's .NET apps are run with orihosts, which starts, stops and checks them in the background and
keeps each one's log. Run `orihosts agent` once before you start, stop or check an app here, and use orihosts
in place of `dotnet run` and `dotnet watch`. Most used:

- `orihosts start <name> --json --healthy` starts an app and waits until it answers.
- `orihosts logs <name> --since start` shows its output since it started.
- `orihosts stop <name> --json` stops it.
<!-- orihosts:end -->
```

Commit it with the repository, so that every clone and every agent gets it. Running the command again is safe: a
section that says the same is left alone, and one written by an older `orihosts` is replaced. If you edit the text
between the markers, the next run refuses the file with exit code `3` and writes nothing; `--force` replaces the
section, and only the section. Add a note of your own outside the markers instead. `--dry-run` says what it would
do to each file and prints the section, and `--dry-run --force` what it would replace an edited section with. A
file saved neither as UTF-8 nor as UTF-16 with a byte order mark is refused too, and nothing is written. See
[`init`](commands.md#init).

## The guide the agent reads

```text
orihosts agent
```

prints the guide the section points to: how to find, start, wait for, check and stop hosts, with the command lines
to use and what comes back, how to work in a worktree, which commands never end or ask a question, the exit codes,
and the environment a host gets. It is plain Markdown on standard output and fits in 150 lines.

The guide comes from the installed `orihosts`. Its first line names the version, and its list of commands and table
of exit codes are taken from the tool itself, so the agent always reads what the version on your machine does.
That is why the section in `CLAUDE.md` holds a pointer and not the guide: after `dotnet tool update` the agent
reads the new guide without a change to the repository. Run `orihosts agent` yourself to see what the agent is
told. See [`agent`](commands.md#agent).

## An edit, as an agent runs it

Say the repository's `orihosts.json` has a host `api` and the agent is to fix a bug in it. It starts the host under
watch, so that each saved change is built and run again:

```text
orihosts start api --watch --json --healthy
```

The command waits until `api` answers below 500 and writes one document to standard output; what it prints as it
goes moves to standard error. The agent reads the `outcome` and the `url`, then makes its change, saves it, and
waits at once:

```text
orihosts wait api --healthy --json
```

`dotnet watch` may not have seen the save yet when the wait begins, and it takes a moment to hot-reload the change
or restart the app with it. The wait holds until it has: `ready` means the host runs the change.

When the change does not build, the wait ends at once instead of running to its timeout, with exit code `1` and
the build errors (trimmed):

```json
{
  "exitCode": 1,
  "results": [
    {
      "name": "shop/api",
      "action": "wait",
      "outcome": "build-failed",
      "dryRun": false,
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
      "logTail": [ "…the last lines of its output, masked…" ]
    }
  ]
}
```

The agent fixes the file and saves again, and waits as before until the outcome is `ready`. To see everything the
last rebuild printed, it runs `orihosts logs api --since rebuild`. When the task is done it stops what it started:

```text
orihosts stop api --json
```

The outcomes, their exit codes and the fields of a result are in [JSON output](commands.md#json-output); the
options are under [`start`](commands.md#start), [`wait`](commands.md#wait) and [`logs`](commands.md#logs).

## Worktrees

An agent often works in a copy of the repository at `<repository>\.claude\worktrees\<tree>`. A project run from
there is a host of its own, named after the main checkout's host plus `@<tree>`: `shop/api@fix-cart`. It has its
own record and log, and is listed with the kind `worktree`, so the copy and the main checkout's host can run side
by side. Inside the worktree, `orihosts up` and the short names of its `orihosts.json` mean the copy; see
[Names](commands.md#names).

The copy has the same launch settings as the main checkout, so while one runs, the other's ports are taken and its
start is refused with exit code `3` and a `hint`. The guide tells the agent to give the copy its own ports with
`orihosts newport`, in a second launch profile in the copy's `launchSettings.json`, and to start it with
`--launch-profile`. See
[The port is taken by the main checkout](troubleshooting.md#the-port-is-taken-by-the-main-checkout).

A host with exactly the name given wins over its copies, so `orihosts stop shop/api` stops the main checkout's
host and leaves `shop/api@fix-cart` running, and `orihosts stop shop/api@fix-cart` stops only the copy. The guide
asks the agent to stop its `@<tree>` hosts when it is done; `orihosts doctor` warns about any that are left.

## What stays your job

The guide tells the agent to leave alone what it did not start, and some things it cannot do without you:

- **Protected hosts.** A start, stop or restart of a [protected host](protected-hosts.md) is refused with exit code
  `3`. The guide tells the agent to add `--force` only when you asked for it. Protection is set in your user
  config, which a repository cannot change.
- **Stopping everything.** `orihosts killall` stops your hosts too, and asks first unless given `--yes`; the guide
  tells the agent it is rarely right. `orihosts down` with no name stops every host in `orihosts.json`.
- **The environment.** A host starts with the signed-in user's environment, not the agent's shell's, so a variable
  the agent sets in its shell does not reach the host. Pass it through the host's `env` in `orihosts.json`, where
  a value such as `"${SHOP_TOKEN}"` is read from the environment `orihosts` runs in, or set
  `"start": { "environment": "inherit" }` in the [user config](user-config.md#start). See
  [Repository config](repository-config.md#hosts).
