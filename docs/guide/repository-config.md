# Repository config: `orihosts.json`

A repository can describe its hosts in one `orihosts.json` file: which projects they are, how each starts, what it
needs first, and how to tell it is healthy. `orihosts init` writes a first version from the solution (see
[`init`](commands.md#init)).

## Where it is read

- The scan records every `orihosts.json` under your roots.
- A command run inside a repository also uses the nearest `orihosts.json` at or above the current folder, even when
  the repository is not under a root.
- The file is read again by every command, so an edit takes effect at once. Only the scan of the roots is cached.
- A .NET app that runs from a repository with an `orihosts.json` is listed by `orihosts list` wherever the
  repository is.

A host in the file adds settings to the project the scan found. It can also add a project the scan cannot see,
such as a worker with no `launchSettings.json`.

## Format

- JSON. Comments and trailing commas are allowed.
- Key names are case-sensitive and written as on this page.
- An unknown key is an error, and so is a value of the wrong type. The message gives the line and column.
- `orihosts config validate` checks the file. The schema file next to it gives completion and checking in Visual
  Studio, VS Code and Rider. `orihosts config schema --out orihosts.schema.json` writes the schema again.

## Example

```json
{
  "$schema": "./orihosts.schema.json",
  "version": 1,
  "defaults": {
    "env": { "DOTNET_ENVIRONMENT": "Development" },
    "health": { "timeoutMs": 3000 }
  },
  "hosts": {
    "api": {
      "project": "src/Shop.Api/Shop.Api.csproj",
      "profile": "https",
      "env": { "Shop__ApiKey": "${SHOP_API_KEY}" },
      "health": { "path": "/health" },
      "ef": {
        "context": "ShopDbContext",
        "migrationsProject": "src/Shop.Data/Shop.Data.csproj",
        "guard": { "database": "ShopDev", "requireFile": "C:\\Users\\you\\ShopDev.mdf" }
      }
    },
    "web": {
      "project": "src/Shop.Web",
      "watch": true,
      "dependsOn": [ "api" ]
    },
    "worker": {
      "project": "src/Shop.Worker/Shop.Worker.csproj",
      "health": { "type": "process" },
      "dependsOn": [ "api" ]
    }
  },
  "groups": {
    "backend": [ "api", "worker" ]
  }
}
```

With this file, in `C:\Code\shop`:

- `orihosts up` starts `api`, waits until it answers on `/health`, then starts `web` and `worker`.
- `orihosts up web` starts `api`, then `web`.
- `orihosts down backend` stops `worker`, then `api`, and leaves `web` running.
- `api` starts with `Shop__ApiKey` set to the value of `SHOP_API_KEY` in your environment.

## Top level

| Key | Type | Description |
|---|---|---|
| `$schema` | string | The JSON schema for this file, for completion and checking in the editor. |
| `version` | number | The format version of this file. Always `1`. A newer version is an error that asks you to upgrade `orihosts`. |
| `defaults` | object | Settings every host in this file starts from; a host's own settings win. |
| `hosts` | object | The hosts, by a short name of your choosing. |
| `groups` | object | Named sets of hosts to start or stop together with `orihosts up <group>` and `orihosts down <group>`. |

## `defaults`

| Key | Type | Description |
|---|---|---|
| `env` | object | Environment variables for every host. A value may use `${NAME}` to take a variable from the environment `orihosts` runs in. |
| `health` | object | How to tell a host is healthy, unless the host says otherwise. Same keys as a host's [`health`](#health). |

A host's `env` is added to `defaults.env`; where both set a variable, the host's value wins. Each key of `health`
(`type`, `path`, `timeoutMs`) falls back to `defaults.health` on its own.

## `hosts`

Each key is the host's short name. It may hold letters, digits, `.`, `_` and `-`, and must start with a letter or
a digit. Inside the repository the short name is enough (`orihosts start api`). Elsewhere the host goes by its
catalog name, such as `shop/api` (see [Names](commands.md#names)).

| Key | Type | Default | Description |
|---|---|---|---|
| `project` | string | (required) | The project file, or the folder holding it, relative to this file. |
| `profile` | string | the first profile | The launch profile to start with: the first profile in `launchSettings.json` that runs the project (`"commandName": "Project"`). |
| `watch` | boolean | `false` | Start with `dotnet watch` so the host rebuilds when its files change. |
| `env` | object | `{}` | Environment variables for this host, added to the defaults. |
| `health` | object | | How to tell this host is healthy. |
| `dependsOn` | array of strings | `[]` | Hosts in this file that must be up before this one starts. |
| `ef` | object | | Entity Framework Core settings for `orihosts ef`. |

`project` must be a path inside the repository: an absolute path, or one with a `..` part, is an error. When it
names a folder, the first project file in it by name is used.

The command line wins over the file: `--launch-profile` over `profile`, `--watch` over `watch`.

### `env` and `${NAME}`

A value may hold `${NAME}`, where `NAME` is letters, digits and `_`, not starting with a digit. When the host
starts, each `${NAME}` is replaced by the variable's value in the environment `orihosts` runs in. When a variable is
not set, the host does not start, and the message names every missing variable. Use this to keep secrets out of the
file.

`orihosts config show` and the dashboard mask an `env` value whose name looks like a secret, unless the value only
refers to a variable.

### `health`

| Key | Type | Default | Description |
|---|---|---|---|
| `type` | string | `"http"` | `"http"`: the host is healthy when it answers a request. `"process"`: it is healthy while its process runs; use this for workers that listen on no port. |
| `path` | string | `/` | The path to request, such as `/health`. It must start with `/` and be a path on the host itself. |
| `timeoutMs` | number | `health.timeoutMs` in the user config (1500) | Milliseconds to wait for the answer. From 1 to 60000. |

Any answer below 500 counts as healthy. See [Health](how-it-works.md#health).

### `dependsOn`

Names of other hosts in this file. A host may not depend on itself, and hosts may not depend on each other in a
circle. `orihosts up` starts a host's dependencies first, even when you did not name them, and starts the host
only once they are up. `orihosts down` stops a host before the hosts it depends on, and stops only what you named.

### `ef`

| Key | Type | Description |
|---|---|---|
| `context` | string | The DbContext class to use when the project has several. |
| `migrationsProject` | string | The project that holds the migrations, relative to this file, when it is not the host's own project. |
| `guard` | object | Checks that must pass before `orihosts ef <host> update` touches a database. |

`ef.guard`:

| Key | Type | Description |
|---|---|---|
| `database` | string | The only database name the update may run against. Without it, no update runs. |
| `server` | string | The server that database must be on, as `dotnet ef dbcontext info` reports its data source. Without it only the name is checked. |
| `requireFile` | string | A file that must already exist, such as the database's `.mdf`, so an update cannot create a database by accident. Relative to this file, or absolute. |

See [Entity Framework Core](entity-framework.md).

## `groups`

Each key is a group name; its value is a list of host names from this file. A group may not have the same name as
a host. `orihosts up backend` starts the group's hosts and what they depend on; `orihosts down backend` stops the
group's hosts.

## What the file may not hold

Settings that change how your machine is protected or scanned live in the [user config](user-config.md) only:
`roots`, `skipDirs`, `ignore`, `protected`, `instances`, `ports`, `dashboard`, `start`, `stop` and `doctor`. In
`orihosts.json` they are errors, so a cloned repository cannot change them.
