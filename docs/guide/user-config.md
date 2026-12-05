# User config

The user config holds the settings for your machine: where your repositories are, which hosts to protect, which
ports to hand out, and the timeouts. A repository's `orihosts.json` cannot set any of them.

## Where the files are

| What | Where |
|---|---|
| User config | `%APPDATA%\orihosts\config.json` |
| Its schema | `%APPDATA%\orihosts\orihosts.user.schema.json`, written by `orihosts init --global` |
| Records of started hosts | `%LOCALAPPDATA%\orihosts\state\` |
| Captured output of started hosts | `%LOCALAPPDATA%\orihosts\logs\` |
| Catalog cache | `%LOCALAPPDATA%\orihosts\cache\catalog.json` |

When the environment variable `ORIHOSTS_HOME` is set, all of them move under that one folder: the config to
`config\config.json`, and the rest to `state\`, `logs\` and `cache\`. Use it to keep a separate set of settings,
for example to try the tool without touching your own.

`orihosts config path` prints the files in use. `orihosts config show --user` prints the settings in effect.

## Writing it

- `orihosts init --global --root C:\Code` writes it with your roots and the defaults below.
- Edit it by hand, then run `orihosts config validate`.

Without the file, every setting has its default and there are no roots, so nothing is scanned.

The format rules are those of `orihosts.json`: comments and trailing commas are allowed, key names are
case-sensitive, and an unknown key is an error.

## Example

```json
{
  "$schema": "./orihosts.user.schema.json",
  "version": 1,
  "roots": [ "C:\\Code", "D:\\Work" ],
  "skipDirs": [ "bin", "obj", "node_modules", "packages", "wwwroot", "App_Data", "TestResults", "archive" ],
  "ignore": [ "Shop\\.Benchmarks" ],
  "ports": { "from": 7400, "blockSize": 10, "httpOffset": 1, "httpsOffset": 2 },
  "health": { "timeoutMs": 1500 },
  "start": { "timeoutSec": 240, "environment": "user" },
  "stop": { "graceSec": 10 },
  "doctor": { "longRunningDays": 3, "buildServerMemoryMb": 1500, "catalogMaxAgeDays": 7 },
  "dashboard": { "port": 7390, "allowForce": false },
  "protected": [
    {
      "name": "shop-copy",
      "path": "C:\\Sites\\ShopCopy",
      "ports": [ 8443 ],
      "urls": [ "https://localhost:8443" ],
      "start": {
        "exe": "Shop.Web.exe",
        "env": { "ASPNETCORE_ENVIRONMENT": "Staging" }
      },
      "guards": [ { "type": "orchard-tenants", "database": "ShopCopy" } ],
      "note": "Local copy of the live site. Ask before restarting."
    }
  ],
  "instances": [
    {
      "name": "shop-demo",
      "project": "C:\\Code\\shop\\src\\Shop.Web",
      "ports": [ 7451 ],
      "note": "Second copy of the web app, for demos."
    }
  ]
}
```

## Keys

| Key | Type | Default | Description |
|---|---|---|---|
| `$schema` | string | | The JSON schema for this file, for completion and checking in the editor. |
| `version` | number | `1` | The format version of this file. Always `1`. |
| `roots` | array of strings | `[]` | The folders that hold your repositories. `orihosts scan` looks for projects under them. |
| `skipDirs` | array of strings | `bin`, `obj`, `node_modules`, `packages`, `wwwroot`, `App_Data`, `TestResults` | Folder names the scan never enters. Setting the key replaces the whole list. |
| `ignore` | array of strings | `[]` | Regular expressions: a process whose command line or program path matches one is not listed as a host. Case is ignored. Protected hosts are always listed. |
| `ports` | object | | How `orihosts newport` hands out blocks of ports. |
| `health` | object | | How hosts are asked whether they are healthy. |
| `start` | object | | How hosts are started. |
| `stop` | object | | How hosts are stopped. |
| `doctor` | object | | When `orihosts doctor` speaks up. |
| `dashboard` | object | | The local web dashboard. |
| `protected` | array | `[]` | Hosts that are not stopped, started or cleaned without `--force`. |
| `instances` | array | `[]` | Named copies of a project, recognised by the port they listen on. |

The scan also never enters folders whose name starts with a dot.

### `ports`

| Key | Default | Description |
|---|---|---|
| `from` | `7400` | The first port to hand out. |
| `blockSize` | `10` | How many ports each project gets. |
| `httpOffset` | `1` | Which port of a block is for http. |
| `httpsOffset` | `2` | Which port of a block is for https. |

With the defaults, the first block is 7400 to 7409, with http on 7401 and https on 7402. `ports.from` must be a
port number and `ports.blockSize` at least 1.

### `health`

| Key | Default | Description |
|---|---|---|
| `timeoutMs` | `1500` | Milliseconds to wait for a host's answer before calling it slow. A host's `health.timeoutMs` in `orihosts.json` wins. |

### `start`

| Key | Default | Description |
|---|---|---|
| `timeoutSec` | `240` | Seconds `orihosts start` waits for a host to answer. `--timeout` wins. |
| `environment` | `"user"` | `"user"`: a host starts with the signed-in user's environment. `"inherit"`: with that of the terminal that started it. |

With `"user"`, a host gets the environment a new terminal would get, whoever starts it: a terminal, a script or the
dashboard. A variable you set only in the current terminal does not reach the host. Pass it through the host's
`env` in `orihosts.json` with `${NAME}`, which is always read from the terminal `orihosts` runs in. Any value other
than `"inherit"` acts as `"user"`.

### `stop`

| Key | Default | Description |
|---|---|---|
| `graceSec` | `10` | Seconds a host gets to finish after being asked to stop, before it is ended. |

### `doctor`

| Key | Default | Description |
|---|---|---|
| `longRunningDays` | `3` | A host up for this many days is pointed out. |
| `buildServerMemoryMb` | `1500` | Build servers holding more memory than this, in MB, are pointed out. |
| `catalogMaxAgeDays` | `7` | A catalog older than this many days is pointed out. |

### `dashboard`

| Key | Default | Description |
|---|---|---|
| `port` | `7390` | The port the dashboard listens on, on this machine only. `--port` wins. |
| `allowForce` | `false` | Whether the dashboard may stop and start protected hosts. Off unless you turn it on. |

### `protected`

Each entry describes one host that `orihosts` leaves alone unless you add `--force`. See
[Protected hosts](protected-hosts.md).

| Key | Type | Description |
|---|---|---|
| `name` | string | The name to show and to type. Required, and unique among protected hosts and instances. |
| `path` | string | The folder the host runs from. Everything under it is protected, and the scan leaves it alone. |
| `ports` | array of numbers | The ports it listens on; a process on one of them is this host. |
| `urls` | array of strings | Its addresses on this machine, to show and to check. Each must be a `localhost` address. |
| `start` | object | How `orihosts start <name> --force` starts it. |
| `start.exe` | string | The program to run, inside the host's folder. |
| `start.env` | object | Environment variables to start it with. |
| `guards` | array | Checks that must pass before it starts. `--force` never lifts them. |
| `guards[].type` | string | The kind of check. `"orchard-tenants"`: every Orchard Core tenant must be on the named database. It is the only type. |
| `guards[].database` | string | The database name the check expects. Required for `orchard-tenants`. |
| `guards[].server` | string | The server that database must be on, as the connection string writes it. Without it only the name is checked. |
| `note` | string | A line shown whenever the tool refuses to touch it. |

A protected host needs a `path` or at least one port, so it can be recognised.

### `instances`

An instance is a named copy of a project, told apart from other copies by the port it listens on. `orihosts list`
shows it under its own name, with kind `instance`.

| Key | Type | Description |
|---|---|---|
| `name` | string | The name to show and to type. Required, and unique among protected hosts and instances. |
| `project` | string | The project folder the copy runs from. When set, only an app under this folder matches. |
| `ports` | array of numbers | The ports that tell this copy apart. At least one. |
| `note` | string | A note about the copy. It is kept in the file; no command shows it yet. |
