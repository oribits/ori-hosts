# How it works

## No background service

`orihosts` has no daemon and no service. Each command looks at the machine when it runs and ends. What runs is read
from the process table and the list of listening ports each time, so the answer is right however a host was
started: by `orihosts`, by Visual Studio, or by `dotnet run` in a terminal.

The only processes `orihosts` leaves behind are the supervisors of the hosts it started, one per host, and a running
`orihosts dashboard`.

## Finding the running hosts

A process is a .NET app when it is `dotnet` given an app's `.dll`, or a program with a `.runtimeconfig.json` beside
it. The SDK's own tools (MSBuild, `dotnet watch`, the compiler server) run from the SDK's folder and are not
counted, and neither is `orihosts` itself.

Of those, `orihosts list` shows the apps that:

- run from under one of your `roots`;
- run from a repository that has an `orihosts.json`, wherever it is;
- run from a project `orihosts` started, wherever it is;
- are protected hosts.

With `--all`, every other .NET app that listens on a port is shown too. Apps matching an `ignore` pattern are left
out, unless they are protected.

Each app gets a name and a kind:

| Kind | When | Name |
|---|---|---|
| `dev` | It runs from a catalog project's folder (the deepest one, when folders nest). | The catalog name. |
| `worktree` | It runs from a worktree copy of a repository. | `name@tree` |
| `instance` | It listens on a port of an entry in `instances`. | The instance's name. |
| `protected` | Its program is under a protected host's `path`, or it listens on one of its `ports`. | The protected host's name. |
| `published` | Anything else. | The program's file name. |

When more than one applies, `protected` wins over `instance`, and `instance` over `dev` or `worktree`.

Its address comes from the launch profile whose ports it listens on, https first. Its launcher is the outermost
`dotnet run` or `dotnet watch` above it; stopping a host also ends that launcher, so `dotnet watch` does not start
it again.

A worktree is a copy of a repository that a coding agent works in, at `<repository>\.claude\worktrees\<tree>\`.
An app that runs from one is a `worktree` host, even when the project sits at the repository's root and the copy is
therefore inside the main project's folder. It is a host of its own: its project file and launch settings are the
copy's, its name is the main checkout's name for that project plus `@tree` (`shop@fix-cart`), and its record, log
and stop pipe go by that name, apart from the main checkout's. Its health settings and environment come from the
main checkout's `orihosts.json`, unless the copy has an `orihosts.json` of its own. The scan never enters a
worktree (it skips folders whose name starts with a dot); when a command runs inside one, the copies of that
repository's projects are added to the catalog for that command only, and nothing about them is written to the
cache. A host started before worktree hosts had names of their own keeps the name it was started by until it
stops.

A host `orihosts` started is listed before there is an app to find: while it builds, after its first build failed
under watch, and while `dotnet watch` waits for a file to change after the app ended. It is found through its
record, whose supervisor and `dotnet run` or `dotnet watch` both still run, the second under the first, with no
.NET app under them. Such a host is pending: its pid is the `dotnet run` or `dotnet watch`, it has no address or
ports, it is not asked for its health, and its status is `building`, `build failed` or `waiting`. It can be stopped
and restarted like any host. `clean` keeps its `bin` and `obj` folders, and `watch` does not report it as stopped
and started again when its app appears.

## The catalog

The catalog is the list of projects that can be started. `orihosts scan` builds it by walking your `roots`:

- A folder counts when it holds `Properties\launchSettings.json` and a `.csproj`, `.fsproj` or `.vbproj` file.
- Only launch profiles with `"commandName": "Project"` are kept; IIS Express and other kinds are left out.
- The walk skips folders named in `skipDirs`, folders whose name starts with a dot, links, and protected paths.
- Every `orihosts.json` it passes is recorded.

The result is saved in the cache folder, because walking the roots can take seconds. Commands use the saved catalog
and scan only when there is none. Each `orihosts.json` is read fresh by every command and laid over the saved scan,
so edits to it take effect at once, and a host it names is added even when the scan did not find its project.

## Health

`orihosts` asks each host one HTTP `GET`, all hosts at once:

- The request goes to `localhost` on the host's own port, whatever address the host was given. It never goes
  through a proxy and never follows a redirect.
- The scheme is the one from the host's known address. When the address is not known, it tries https on the first
  port, then http.
- The path is `health.path` from `orihosts.json`, else the address's own path, usually `/`.
- The certificate is not checked: local development certificates are self-signed, and the request stays on this
  machine.
- Any answer below 500 means the host serves. 500 and above is an error. No answer within `health.timeoutMs` (1500
  ms by default, or the host's own value in `orihosts.json`, 60000 at most) is `slow`.
- A host whose `orihosts.json` says `"health": { "type": "process" }` is not asked: it is healthy while it runs.

## Starting a host

`orihosts start` works out a plan: the program (`dotnet run` or `dotnet watch run`), its arguments, the folder, the
environment and the log files. It writes the plan to the state folder and starts `orihosts` again, hidden, as the
host's supervisor. Then it waits for the host to answer.

The plan file holds the environment with each `${NAME}` already filled in. The supervisor deletes it as soon as it
has read it, so those values do not stay on disk. The host's record, which stays until the host stops, holds no
environment.

The supervisor:

- runs outside the terminal's job and has its own hidden console, so closing the terminal does not stop the host,
  and a Ctrl+C sent to the host reaches nothing else;
- starts with the signed-in user's environment, or with the terminal's when `start.environment` is `"inherit"`, plus
  the host's `env` from `orihosts.json`;
- starts the host and writes its output to the log files, each line with its time;
- puts the host in a Windows job that ends every process in it when the supervisor ends, so nothing is left behind;
- records the host's state: name, project, profile, watch, pids and log files, first before it starts the host so
  that a host that is building can be found;
- under watch, records what `dotnet watch` last said (see below);
- listens on a named pipe, open to the current user only, for a request to stop.

Under watch, the supervisor reads `dotnet watch`'s own lines and keeps a phase in the record:

| Phase | After `dotnet watch` said |
|---|---|
| `building` | Nothing yet, or a rebuild began after a change. |
| `running` | Its changes were applied, or there were none to apply. |
| `build-failed` | The build failed, and it waits for a fix. No app runs. |
| `waiting` | The app ended, and it waits for a file to change. |

When a change does not compile while the app runs, `dotnet watch` keeps the app with the code from before the
change. The phase stays `running` and the record says the last change did not build, until a later change builds.
`dotnet watch` prints nothing when the app first comes up, so an app that started after the phase was last set
counts as `running`. A record written by an older `orihosts` has no phase and reads as `building`. The record also
keeps when the last rebuild began, the time of its `orihosts: rebuild` mark (see [Logs](#logs)).

`start` and `wait` use the phase: a build that failed ends the wait at once with `build-failed` and the build
errors since the last rebuild, instead of waiting out the timeout while `dotnet watch` waits for a fix; and while
a change is built or applied, an app that still answers with the code from before it is not ready. They also
compare the files of the project (and of the projects it references) with the time of the last rebuild: a file
saved after it is a change `dotnet watch` has not taken in yet, and the wait holds until it has, or for at most 3
seconds when it does not react (see [`wait`](commands.md#wait)). The look skips `bin`, `obj`, `node_modules` and
dot-folders and stops at the first newer file. These depend on the wording of `dotnet watch`'s messages, which a
later SDK may change; a message that is not recognised leaves the phase as it was.

Because the supervisor is `orihosts` itself, run from the tool's folder, `dotnet tool update` cannot replace the
tool's files while a host it started is running. Run `orihosts killall` first, stop any protected host the tool
started with `--force`, and close any running dashboard.

## Logs

The captured output of a host is in the logs folder (`%LOCALAPPDATA%\orihosts\logs` by default):

- `<name>.log` holds everything the host wrote, standard output and errors together.
- `<name>.err.log` holds what it wrote to its error stream only.

The file name is the host's name with `\ / : * ? " < > | @` and spaces replaced by `_`, so `shop/api` writes
`shop_api.log`. When the host starts again, the previous run's files become `<name>.previous.log` and
`<name>.err.previous.log`. A log that grows past 20 MB is moved to the `.previous` name too, and a new one begins.

The supervisor puts the time each line came before it, in UTC and always as wide: `2026-12-05T14:30:01.250Z `,
then the line as the host wrote it. It also writes two lines of its own into `<name>.log`, stamped the same way, so
that a reader can find where something began:

- `orihosts: start <name>` just before it starts the host;
- `orihosts: rebuild` when `dotnet watch` begins again after a change: before its line that says a file changed or
  the app restarts, or before the first line of the build that follows when it was waiting for a fix or for a file
  to change.

`orihosts logs` and the dashboard leave the times out unless asked for them (`--timestamps`), and use them for
`--since`. A log captured by an older `orihosts` has no times; its lines are shown as they are.

`orihosts logs --app` reads the app's own newest `*.log` file in `App_Data\logs` under the project folder instead.

## Stopping a host

For a host `orihosts` started, `stop` asks its supervisor over the named pipe. The supervisor sends Ctrl+C to its
hidden console and gives the host `stop.graceSec` seconds (10 by default) to finish. If it is still running then,
the supervisor ends its process tree. The supervisor records the exit code and ends.

For any other host, or with `--now`, `stop` ends the process tree at once: the supervisor if there is one, the
`dotnet run` or `dotnet watch` above the host, and the host itself.

Records of hosts whose supervisor has ended are removed when a host is started or stopped, and by `orihosts tidy`.

## Masking secrets

Command lines and log lines are masked before they reach the screen, the JSON output or the dashboard. The masked
part is replaced by `***`. What counts as a secret:

- the password in an address such as `scheme://user:password@host`;
- a JSON web token;
- the value after `Bearer` or `Basic`;
- the value of an option whose name holds `password`, `passwd`, `pwd`, `secret`, `token`, `apikey`, `accesskey`,
  `connection` or `credential`, such as `--api-key value` or `/p:Password=value` (a short `-p value` is left
  alone);
- `Password=`, `Pwd=`, `AccountKey=`, `SharedAccessKey=`, `SharedAccessSignature=`, `ClientSecret=`, `ApiKey=`,
  `Secret=` and `Token=` pairs inside connection strings;
- `NAME=value` where the name holds `secret`, `token`, `password`, `apikey`, `accesskey` or `private_key`, such as
  `Shop__ApiKey=value`.

`orihosts logs --raw` shows log lines as written. Nothing else turns masking off.

Masking works on patterns. It can miss a secret in an unusual form, and it can mask a value that is not one.

## What goes over the network

- Health requests, to `localhost` only.
- The dashboard, on `127.0.0.1` only. See [Dashboard](dashboard.md#security-model).
- `orihosts open` and `--open` open only addresses on this machine.

The tool has no telemetry and no update check. The `dotnet` commands it runs for you (`run`, `watch`, `build`,
`ef`, `msbuild`, `sln list`, `build-server shutdown`, `dev-certs`) do what they always do.
