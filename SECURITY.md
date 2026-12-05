# Security

## Reporting a problem

Please do not open a public issue for a security problem. Use **Report a vulnerability** on the repository's
[Security tab](https://github.com/oribits/ori-hosts/security/advisories/new), which sends the report privately to
the maintainers. Say which version you ran (`orihosts --version`), what you did and what happened.

You should get an answer within a week. A fix is released as a new version of the `orihosts` package; only the
latest version is supported.

## What the tool is meant to withstand

`orihosts` starts and stops processes for the person who runs it, on that person's machine. It is built with these
in mind:

- **A repository you cloned.** An `orihosts.json` can name projects inside its own repository, set environment
  variables and say which host needs which. It cannot set machine-wide keys, name a project outside the repository
  or make the tool run a program other than `dotnet`. Starting a host still builds and runs that repository's code,
  as `dotnet run` would: only start what you would run yourself.
- **A web page open in your browser while the dashboard runs.** The dashboard listens on `127.0.0.1` only, checks
  the `Host` header, needs a per-run token, and accepts a change only as a `POST` from its own page. See
  [the dashboard's security model](docs/guide/dashboard.md#security-model).
- **Secrets on screen.** Command lines and log lines are shown with values that look like secrets masked. This is
  a best effort by pattern, not a guarantee: `logs --raw` and the log files themselves hold what the host wrote.

It does not defend against another program running as you, or against an administrator of the machine: either can
already do what the tool does.

The tool has no telemetry and no update check, and loads nothing from the internet.
