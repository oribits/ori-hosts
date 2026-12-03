# orihosts

`orihosts` is a .NET tool that finds, starts, stops and inspects the .NET apps running on your machine. It reads
what is already there: solutions, project files, `launchSettings.json` and the process table. Your apps need no
changes and no orchestrator project. When you want more control, a repository can add one `orihosts.json` that
names its hosts, sets their environment, says which host needs which, and how to tell each one is healthy.

It runs on Windows for now. Linux and macOS are planned.

```text
orihosts                 what is running, with health
orihosts up              start this repository's hosts, dependencies first
orihosts logs api -f     follow a host's output
orihosts dashboard       the same in a browser
```

## What it does

- Lists the .NET apps that run from your repositories, with their address, health, uptime, memory and what
  started them (`dotnet run`, `dotnet watch` or something else).
- Starts a project hidden, with its output in a log file, and waits until it answers. The host keeps running when
  you close the terminal.
- Stops a host it started by sending Ctrl+C and giving it time to finish. Anything else it ends at once, together
  with the `dotnet run` or `dotnet watch` above it.
- Starts and stops a repository's hosts in dependency order (`up` and `down`).
- Shows a local web dashboard with the same information and actions.
- Runs `dotnet ef` for a host with the project and context filled in, and refuses a database update unless the
  database is the one the repository names.
- Points out what looks wrong (`doctor`) and cleans up after builds (`tidy`, `clean`).

## What it does not do

- It runs no background service. Each command looks at the machine when you run it.
- It makes no requests outside this machine. Health requests go to `localhost` only, and the tool has no
  telemetry and no update check. The `dotnet` commands it runs for you (`run`, `watch`, `build`, `ef`) behave as
  they always do, package restore included.
- It never creates a database.
- It does not edit your projects or launch settings. `orihosts init` writes only `orihosts.json` and its schema
  file.

## Pages

- [Getting started](guide/getting-started.md): install, first steps, shell completion.
- [Commands](guide/commands.md): every command, alias, option and exit code.
- [Repository config](guide/repository-config.md): the `orihosts.json` file in a repository.
- [User config](guide/user-config.md): the settings for your machine, and where the files are.
- [Dashboard](guide/dashboard.md): the pages and how the dashboard keeps to you alone.
- [Protected hosts](guide/protected-hosts.md): hosts that are not touched without `--force`, and guards.
- [Entity Framework Core](guide/entity-framework.md): `orihosts ef` and its database guard.
- [How it works](guide/how-it-works.md): discovery, supervisors, logs and masking of secrets.
- [Troubleshooting](guide/troubleshooting.md): `doctor` and common problems.
