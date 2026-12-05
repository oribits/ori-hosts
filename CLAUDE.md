# orihosts

orihosts is a Windows-only .NET 10 global tool that lists, starts, stops and inspects the .NET apps on a
machine, from the command line and a local web dashboard. This file is for an agent working on the tool itself.

- `src/OriHosts.Core`: the logic. `src/OriHosts`: the command line (`Cli/`), the dashboard and the agent guide.
- `tests/OriHosts.Core.Tests` tests the logic; `tests/OriHosts.IntegrationTests` the command line, the dashboard
  and the end-to-end runs.
- `samples/`: three small apps to try the tool on. `docs/`: the DocFX site; `docs/guide/commands.md` is the
  command reference. `schemas/`: the JSON schemas of the two config files.

## Build and test

```text
dotnet build OriHosts.slnx
dotnet test OriHosts.slnx
dotnet test OriHosts.slnx --filter Category=EndToEnd
```

- The end-to-end tests run the built `src/OriHosts/bin/Debug/net10.0/orihosts.exe` against the samples: build
  first. They set `ORIHOSTS_HOME` to a temporary folder; do the same for a manual try, so the user's config,
  records and logs are not touched.
- Warnings are errors, code style and formatting included (`Directory.Build.props`, `.editorconfig`,
  Roslynator.Formatting.Analyzers, lines of at most 140 columns). `dotnet format` fixes most of it.
- A host started with this repository's build runs under a supervisor that is the built `orihosts.exe`, and a
  dashboard started from it is that file too; the build cannot replace it while one runs. When a build fails on
  a locked file, ask the user before you stop anything: the hosts may be theirs.

## Rules

- `schemas/` is generated from the config classes, and a test fails until it matches. After changing them, run
  `dotnet run --project src/OriHosts -- config schema --out schemas/orihosts.schema.json` and the same with
  `--user --out schemas/orihosts.user.schema.json`.
- A new command or option goes into `docs/guide/commands.md` and the README. If an agent needs it, add it to
  `src/OriHosts/Agent/guide.md` too: a test checks every command line there against the real command tree and
  keeps the guide within 150 lines of 112 columns.
- Names in code, tests, fixtures, samples and docs are made up (`shop`, `Shop.Web`, `Acme`): a test checks
  committed files against a private deny-list. Never read from or copy `legacy/`; it holds real names.
- Keep a file's line endings as they are, and never mix LF and CRLF in one file.
- Commits are Conventional Commits with a lower-case summary: `type(optional scope): summary` (see
  CONTRIBUTING.md).

<!-- orihosts:begin sha=4d77f6a7 -->
## Running the .NET apps

This repository's .NET apps are run with orihosts, which starts, stops and checks them in the background and
keeps each one's log. Run `orihosts agent` once before you start, stop or check an app here, and use orihosts
in place of `dotnet run` and `dotnet watch`. Most used:

- `orihosts start <name> --json --healthy` starts an app and waits until it answers.
- `orihosts logs <name> --since start` shows its output since it started.
- `orihosts stop <name> --json` stops it.
<!-- orihosts:end -->

In this repository the apps to run are the samples: run orihosts from `samples/`, whose `orihosts.json` names
`web` and `worker`.
