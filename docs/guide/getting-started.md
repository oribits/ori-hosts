# Getting started

## Requirements

- Windows. Starting and stopping hosts uses Windows APIs. Linux and macOS are planned.
- The .NET SDK, version 11 or later. The tool also runs on newer major versions of the runtime.
- For [`orihosts ef`](entity-framework.md): the EF Core tools, `dotnet tool install --global dotnet-ef`.

## Install as a global tool

```text
dotnet tool install --global orihosts
orihosts --version
```

The command is then `orihosts` in any terminal.

## Install as a local tool

A local tool belongs to one repository and is listed in its tool manifest.

```text
cd C:\Code\shop
dotnet new tool-manifest
dotnet tool install orihosts
dotnet orihosts --version
```

Run it as `dotnet orihosts` from inside that repository. The [shell completion](#shell-completion) scripts call
`orihosts` by name, so they work with the global tool only.

## Install from source

From a clone of the repository:

```text
dotnet pack -c Release
dotnet tool install --global orihosts --add-source ./artifacts
```

`dotnet pack` writes the package to the `artifacts` folder at the root of the clone.

## Update

Stop the hosts `orihosts` started before you update it:

```text
orihosts killall
dotnet tool update --global orihosts
```

Each host started by `orihosts` runs under a small supervisor process, and that process is `orihosts` itself. While
one runs, the tool's files are in use and the update cannot replace them. Close a running `orihosts dashboard` too.
See [How it works](how-it-works.md#starting-a-host).

## First steps

Tell the tool where your repositories are. This writes the [user config](user-config.md) to its default path,
`%APPDATA%\orihosts\config.json`, with every other setting at its default:

```text
orihosts init --global --root C:\Code
```

Repeat `--root` for several folders. Without `--root`, in an interactive terminal, the command asks for them.

Find the projects that can be started, and list them:

```text
orihosts scan
orihosts catalog
```

A project can be started when its folder holds `Properties\launchSettings.json`. Each project gets a name: the
repository's folder name, or `repository/project` when the repository has several. See
[Names](commands.md#names).

Start one, see it running, read its output, stop it:

```text
orihosts start shop/Shop.Api
orihosts
orihosts logs shop/Shop.Api
orihosts stop shop/Shop.Api
```

`start` waits until the host answers an HTTP request, then prints its address. `orihosts` with no command lists the
running hosts.

## See it in the browser

```text
orihosts dashboard
```

This opens the [dashboard](dashboard.md) in your browser: the running hosts with their health, each host's output
as it is written, and buttons for what the commands above do. It runs until you press Ctrl+C. The hosts keep
running.

![The dashboard's Hosts page: three running hosts with health, one of them protected, and the repository's up and down buttons](../images/dashboard-hosts.png)

## Add `orihosts.json` to a repository

```text
cd C:\Code\shop
orihosts init
```

`init` reads the solution with the .NET CLI, keeps the projects that run (not libraries, not test projects) and
writes `orihosts.json` with a short name for each host, plus `orihosts.schema.json` beside it. What it cannot be
sure of, such as which host needs which, it prints as notes. Edit the file, then check it:

```text
orihosts config validate
```

From then on, inside the repository:

```text
orihosts up              start every host, each after the hosts it depends on
orihosts logs api -f     follow one host's output by its short name
orihosts down            stop them, dependants first
```

The file is described in [Repository config](repository-config.md).

## With a coding agent

When a coding agent such as Claude Code works in the repository, run this once:

```text
orihosts init --agent
```

It adds a short section to `CLAUDE.md` and `AGENTS.md` that tells the agent to run the repository's apps with
`orihosts` and to read `orihosts agent`, the guide that comes with the tool. See
[Coding agents](coding-agents.md).

## Shell completion

`orihosts completion <shell>` prints a script that completes commands, options and host names. Add it to your
shell's profile.

PowerShell, in `$PROFILE`:

```powershell
orihosts completion pwsh | Out-String | Invoke-Expression
```

bash, in `~/.bashrc`:

```bash
eval "$(orihosts completion bash)"
```

zsh, in `~/.zshrc`, after `compinit`:

```bash
eval "$(orihosts completion zsh)"
```

Host names come from the last scan. Completion never scans and never looks at running processes, so it stays fast.
