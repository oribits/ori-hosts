# Dashboard

```text
orihosts dashboard [--port 7390] [--no-open]
```

`orihosts dashboard` serves a web page over the same services the commands use. It prints a link and opens it in
your default browser. `--no-open` prints the link only: paste it into another browser to use that one, since the
link opens the dashboard once. It runs for as long as the command does: Ctrl+C ends it, and the hosts keep running. The port is `dashboard.port` in the [user config](user-config.md#dashboard), 7390 by default.

![The Hosts page: three running hosts with health, one of them protected, and the repository's up and down buttons](../images/dashboard-hosts.png)

## Pages

| Page | What it shows |
|---|---|
| Hosts | Counts of the hosts running, healthy and needing attention, and the memory they use. The running hosts with pid, health, address, uptime, memory and kind, each with Restart and Stop; a search by name, pid or port; and Stop all. A protected host is marked. Below them, every repository with an `orihosts.json`, with Up, Down and Build for all its hosts and for each group, and the dashboard's recent activity. |
| A host | Opened from its name: its address, pid, kind and profile, start time, what started it, memory and threads, project, program and masked command line, with Restart, Stop and End now. Below, its output: the last 400 lines, then new lines as they are written. When the host has them, a switch shows its error stream or the app's own log instead. |
| Catalog | The projects that can be started, with a search by name or path, Start for each (and a button beside it to pick the launch profile or watch for changes), and Scan again. |
| A project | Opened from its name in the catalog, as `orihosts info` tells it: project, framework, repository with branch and last commit, ports, its `orihosts.json`, launch profiles, databases and log files. |
| Ports | Every port that something listens on, with the process and the host it belongs to, and a search. A port open on every network interface is marked. Above them, the next free block of ports, as `orihosts newport` finds it, with its `applicationUrl` line to copy. |
| Doctor | The [`doctor`](troubleshooting.md#doctor) report, problems first, with counts and the time it last checked. A command a finding suggests is set apart, and where the dashboard can do it there is a button beside the finding (Tidy, Scan again). Tidy and Check again are also at the top. Check again looks at hosts, ports and tools again; it does not rescan the catalog. |
| Config | The user config and each `orihosts.json` in effect, read-only, with values that look like secrets masked, and any problems found in them. A file without problems is marked Valid. Go to, at the top, lists the files by their repository's folder and scrolls to the one chosen. |

Press `/` to search the page you are on (on a page without a search, it opens the catalog's), and Esc to clear it.

If the dashboard stops while a page is open, or the page holds the link of an earlier run, the page says so and
how to get back: run `orihosts dashboard` again and open the link it prints.

![A host's page: its details and its output, streaming](../images/dashboard-host.png)

The catalog lists the projects that can be started, with the ports and launch profiles of each:

![The Catalog page: three projects with their framework, ports and launch profiles](../images/dashboard-catalog.png)

The Doctor page is the `doctor` report for the whole machine. Here it points out `dotnet run` and `dotnet watch`
processes that have no app behind them:

![The Doctor page: the checks that passed, and warnings about a dotnet run with no app behind it](../images/dashboard-doctor.png)

## Themes

The dashboard has a light and a dark theme. By default it follows your system's setting. The switch at the top
right picks System, Light or Dark, and the browser remembers the choice for the next run.

![The Hosts page in the dark theme](../images/dashboard-hosts-dark.png)

## Live pages

The Hosts, Catalog and host pages update by themselves: the page receives the whole state every three seconds. The
config files are read again each time, so edits show without a restart.

## Buttons

What the buttons do:

- Start uses the launch profile and watch setting from `orihosts.json`, as `orihosts start` with no options does.
  It returns at once, without waiting for the host to answer; the host list shows it when it runs. The activity
  list then says how it went, as `orihosts start` would: up at its address, running, still starting after
  `start.timeoutSec`, or stopped without starting, with the reason its log gives (an error, a missing .NET SDK, an
  unhandled exception) and the exit code. Show the log, under that line, opens the log's last lines.
- Start with options (the button beside Start) asks for the launch profile and whether to watch for changes, as
  `--launch-profile` and `--watch` do.
- Stop asks the host to finish, as `orihosts stop` does: Ctrl+C for a host orihosts started, then, after
  `stop.graceSec` (10 seconds), it ends whatever is left.
- End now ends the host at once, without asking, as `orihosts stop --now` does. It asks for confirmation first,
  since work under way is cut off.
- Stop all stops every running host but the protected ones, as `orihosts killall` does, after a confirmation that
  lists them.
- A protected host's buttons are off unless the user config has `"dashboard": { "allowForce": true }`. With it,
  the action asks for confirmation in a side panel first.
- Restart stops the host and starts it again with the same profile and watch setting, and the activity list says
  how it went, as for Start. Like `orihosts restart`, it works for hosts started from a catalog project and for
  protected hosts.
- Up starts the repository's hosts in dependency order, each once the one before is up. It stops at the first host
  that does not come up, and the activity list says which hosts were not started.
- Down stops the repository's hosts that run from a catalog project, dependants first.
- Build runs `dotnet build` for the repository's hosts, one after another, as `orihosts build` does. The activity
  list says when each is built, or the first error. A host that runs holds its files, so stop it before building.
- Tidy shuts down idle build servers and forgets hosts that are gone, as `orihosts tidy` does. If a build is
  running it keeps the build servers rather than break it.

The output on a host's page is masked the same way `orihosts logs` masks it. The dashboard has no way to show it
unmasked.

## Security model

The dashboard can start and stop processes, so it is built for the person who started it, on this machine.

- It listens on the loopback address `127.0.0.1` only. Other machines cannot reach it.
- It answers only requests addressed to this machine: the `Host` header must be `localhost`, `127.0.0.1` or
  `[::1]` with the dashboard's port. Anything else gets `400`. This stops a web page that points its own domain
  name at `127.0.0.1` from using the dashboard.
- Each run makes a new random token (32 bytes) and puts it in the link it prints. Opening the link swaps the token
  for a cookie and removes it from the address. The link works once, and the cookie holds a different secret, so a
  link that stays in the browser's history, in the terminal or on a command line opens nothing afterwards. To open
  the dashboard in a second browser, run the command again. The cookie is `HttpOnly`, so scripts cannot read it,
  and `SameSite=Strict`, so other sites cannot send it. A request without the cookie gets `401`. A link from an
  earlier run is refused. A page served from another port of this machine counts as the same site, so the browser does send
  the cookie with its requests; such a page still cannot read the answers, and cannot change anything because of
  the next rule.
- Any request that changes something must be a `POST` from the dashboard's own page: its `Origin` must be the
  dashboard's own address, and it must carry a header (`X-OriHosts: 1`) that a plain HTML form cannot send.
  Anything else gets `403`.
- Every answer carries a content security policy that allows only the dashboard's own files
  (`default-src 'self'`), forbids framing, `<base>` and form posts, plus `X-Content-Type-Options: nosniff`,
  `Referrer-Policy: no-referrer` and `Cache-Control: no-store`.
- The page, its script and its style are inside the tool. It loads nothing from the internet. The tool has no
  telemetry and no update check.
- The web server reads no `appsettings.json` and no environment variables from the folder you start it in.
- It sends requests only to the hosts' own health addresses on `localhost`.

### Protected hosts

The dashboard leaves [protected hosts](protected-hosts.md) alone. Their Start, Stop and Restart buttons are
disabled, and the server refuses such requests with `409`. It also answers `409` when the process behind a Stop or
Restart is no longer the host the page showed. To allow them, set this in the user config:

```json
"dashboard": { "allowForce": true }
```

The page then asks you to confirm each action on a protected host. Up and Down on a repository never act on a host
inside a protected folder, even with `allowForce`: start or stop that host by itself.

The command line is not affected by this setting: `--force` works there either way.
