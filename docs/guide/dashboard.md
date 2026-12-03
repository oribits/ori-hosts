# Dashboard

```text
orihosts dashboard [--port 7390] [--no-open]
```

`orihosts dashboard` serves a web page over the same services the commands use. It prints a link and opens it in
your browser (`--no-open` prints the link only). It runs for as long as the command does: Ctrl+C ends it, and the
hosts keep running. The port is `dashboard.port` in the [user config](user-config.md#dashboard), 7390 by default.

![The Hosts page: two running hosts with health, and the repository's up and down buttons](../images/dashboard-hosts.png)

## Pages

| Page | What it shows |
|---|---|
| Hosts | Counts of the hosts running, healthy and needing attention, and the memory they use. The running hosts with health, address, pid, uptime, memory and kind, each with Restart and Stop. Below them, every repository with an `orihosts.json`, with Up and Down buttons for all its hosts and for each group, and the dashboard's recent activity. |
| A host | Opened from its name: its address, pid, kind and profile, start time, what started it, memory and threads, project, program and masked command line. Below, its captured output: the last 400 lines, then new lines as they are written. |
| Catalog | The projects that can be started, with a filter by name or path, a Start button for each, and Scan again. Press `/` on any page to filter, Esc to clear. |
| Ports | Every port that something listens on, with the process and the host it belongs to. A port open on every network interface is marked. |
| Doctor | The [`doctor`](troubleshooting.md#doctor) report, problems first, with counts, the time it last checked, and Check again. Check again looks at hosts, ports and tools again; it does not rescan the catalog (Scan again on the Catalog page does). |
| Config | The user config and each `orihosts.json` in effect, read-only, with values that look like secrets masked, and any problems found in them. |

![A host's page: its details and its output, streaming](../images/dashboard-host.png)

## Themes

The dashboard has a light and a dark theme. By default it follows your system's setting. The switch at the top
right picks System, Light or Dark, and the browser remembers the choice for the next run.

## Live pages

The Hosts, Catalog and host pages update by themselves: the page receives the whole state every three seconds. The
config files are read again each time, so edits show without a restart.

## Buttons

What the buttons do:

- Start uses the launch profile and watch setting from `orihosts.json`, as `orihosts start` with no options does.
  It returns at once, without waiting for the host to answer; the host list shows it when it runs.
- Stop asks the host to finish, as `orihosts stop` does.
- A protected host's buttons are off unless the user config has `"dashboard": { "allowForce": true }`. With it,
  the action asks for confirmation in a side panel first.
- Restart stops the host and starts it again with the same profile and watch setting. Like `orihosts restart`, it
  works for hosts started from a catalog project and for protected hosts.
- Up starts the repository's hosts in dependency order, each once the one before is up. It stops at the first host
  that does not come up, and the activity list says which hosts were not started.
- Down stops the repository's hosts that run from a catalog project, dependants first.

The output on a host's page is masked the same way `orihosts logs` masks it. The dashboard has no way to show it
unmasked.

## Security model

The dashboard can start and stop processes, so it is built for the person who started it, on this machine.

- It listens on the loopback address `127.0.0.1` only. Other machines cannot reach it.
- It answers only requests addressed to this machine: the `Host` header must be `localhost`, `127.0.0.1` or
  `[::1]` with the dashboard's port. Anything else gets `400`. This stops a web page that points its own domain
  name at `127.0.0.1` from using the dashboard.
- Each run makes a new random token (32 bytes) and puts it in the link it prints. Opening the link swaps the token
  for a cookie and removes it from the address. The cookie is `HttpOnly`, so scripts cannot read it, and
  `SameSite=Strict`, so other sites cannot send it. A request without the cookie gets `401`. A link from an earlier
  run is refused.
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
disabled, and the server refuses such requests with `409`. To allow them, set this in the user config:

```json
"dashboard": { "allowForce": true }
```

The page then asks you to confirm each action on a protected host. Up and Down on a repository never act on a host
inside a protected folder, even with `allowForce`: start or stop that host by itself.

The command line is not affected by this setting: `--force` works there either way.
