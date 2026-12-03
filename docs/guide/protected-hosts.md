# Protected hosts and guards

Some hosts must not be stopped or restarted by accident: a local copy of a live site, or a service other people on
your team are using. List them under `protected` in the [user config](user-config.md#protected). A repository's
`orihosts.json` cannot add or remove one.

```json
"protected": [
  {
    "name": "shop-copy",
    "path": "C:\\Sites\\ShopCopy",
    "ports": [ 8443 ],
    "urls": [ "https://localhost:8443" ],
    "start": { "exe": "Shop.Web.exe", "env": { "ASPNETCORE_ENVIRONMENT": "Staging" } },
    "guards": [ { "type": "orchard-tenants", "database": "ShopCopy" } ],
    "note": "Local copy of the live site. Ask before restarting."
  }
]
```

## How a protected host is recognised

A running .NET app is the protected host when its program is under `path`, or when it listens on one of `ports`.
It is then listed under the protected host's name, with kind `protected`, even outside your roots and even when it
matches an `ignore` pattern. A catalog project whose folder is under `path` counts as protected too.

## What protection does

Without `--force`:

| Command | What happens |
|---|---|
| `stop`, `down`, `killall` | The host is skipped with a warning and its `note`. `stop` and `down` then exit with `3`; `killall` names the hosts it keeps. |
| `restart` | Refused, exit code `3`. |
| `start`, `up` | Refused, exit code `3`, whether you name the protected host or a project inside its folder. |
| `clean` | A folder inside `path` is refused, exit code `3`. When you clean a folder above it, the protected folder is left out. |
| `scan` | Never enters `path`, with or without `--force`. |
| `ef ... update`, `ef ... migrations remove` | Refused for a project inside `path`. `orihosts ef` has no `--force`. |
| `dashboard` | Start, Stop and Restart are refused unless `dashboard.allowForce` is `true`. See [Dashboard](dashboard.md#protected-hosts). |

`orihosts doctor` reports a protected host that is not running as a problem, and one that runs but does not answer
as a warning.

## Starting a protected host

```text
orihosts start shop-copy --force
```

A protected host starts from its recipe in the config, not from a project: the tool runs `start.exe` from inside
`path`, with the variables in `start.env`. Both `path` and `start.exe` must be set, and the program must exist. The
host's `ports` must be free. Its output is captured like any other host's.

Before it starts, every guard must pass. `--force` lifts the protection, never a guard.

## Guards

A guard is a check that must pass before a protected host starts. There is one type so far.

### `orchard-tenants`

```json
"guards": [ { "type": "orchard-tenants", "database": "ShopCopy" } ]
```

For an Orchard Core app. The guard reads every tenant's `App_Data\Sites\<tenant>\appsettings.json` under `path`,
takes the database name from its connection string (`Database=` or `Initial Catalog=`), and requires every tenant
to be on the named database, ignoring case. When a tenant is on another database, the start is refused and the
message lists the databases found. When no tenant settings are found, the start is refused too: the app would set
itself up afresh.

The guard reads only the database name. The connection string goes no further than the check, so a password in it
is never shown.

`orihosts info` shows the tenants' databases for an Orchard Core app, and `orihosts logs --app` reads its newest log
in `App_Data\logs`.
