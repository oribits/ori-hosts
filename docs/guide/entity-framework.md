# Entity Framework Core

```text
orihosts ef api migrations add AddOrders
orihosts ef api migrations list
orihosts ef api migrations remove
orihosts ef api update
orihosts ef api update AddOrders
orihosts ef api migrations add AddOrders -- --output-dir Data/Migrations
```

`orihosts ef <host> ...` runs Entity Framework Core's own tool, `dotnet ef`, for a host. Install that tool first:

```text
dotnet tool install --global dotnet-ef
```

## What it runs

| You type | It runs |
|---|---|
| `migrations add <name>` | `dotnet ef migrations add <name>` |
| `migrations list` | `dotnet ef migrations list` |
| `migrations remove` | `dotnet ef migrations remove` |
| `update [migration]` | `dotnet ef database update [migration]` |

Other commands are refused with the list above. To each call it adds, from the host's entry in
[`orihosts.json`](repository-config.md#ef):

- `--startup-project` with the host's project;
- `--project` with `ef.migrationsProject` when it is set, else the host's project;
- `--context` with `ef.context` when it is set.

Options for `dotnet ef` go after `--` and are passed on as they are, after the three above. The command runs in the project's folder,
attached to your terminal, and its exit code decides the result: `0` stays `0`, anything else becomes `1`.

`--dry-run` prints the `dotnet ef` command and runs nothing.

The host can be named as anywhere else: its short name inside the repository, its catalog name, or the path of its
project. A project that is not in any `orihosts.json` gets no settings from it, so `update` is refused for it.

## The database guard

`update` and `migrations remove` can change a database (`migrations remove` looks at the database, and with
`--force` reverts the migration there). Before either runs, `orihosts` checks, in this order:

1. The project is not inside a [protected host's](protected-hosts.md) folder. A protected host's database is never
   changed.
2. The host's `orihosts.json` names a database in `ef.guard.database`.
3. When `ef.guard.requireFile` is set, that file already exists. The path is relative to `orihosts.json`, or
   absolute.
4. `dotnet ef dbcontext info --json` succeeds for the host, with the host's project as both startup project and
   project, and with `ef.context` when it is set.
   This is how EF itself says which database the context points at. Like any `dotnet ef` command, it builds the
   project.
5. The database name EF reports is the one in `ef.guard.database`, ignoring case.
6. Nothing after `--` points the command somewhere else. `--connection`, `--context` (`-c`), `--project` (`-p`),
   `--startup-project` (`-s`) and a second `--` are refused, because the check in step 4 would have looked at one
   database and the command would have changed another.

If any step fails, nothing runs and the exit code is `3`. No name configured, a different database, a failed
`dbcontext info`, or an answer that does not name a database all mean no. The message says which step failed.

```json
"api": {
  "project": "src/Shop.Api/Shop.Api.csproj",
  "ef": {
    "context": "ShopDbContext",
    "guard": { "database": "ShopDev" }
  }
}
```

`orihosts init` fills in `ef.context` when it finds exactly one `DbContext` in an EF Core project, and prints a note
asking you to add the guard.

The guard narrows what an update can reach. It cannot prove what EF will do. Read a migration before you apply it.

To check the server as well, add `server` to the guard. It is compared, ignoring case, with the data source
`dotnet ef dbcontext info` reports:

```json
"guard": { "database": "ShopDev", "server": "(localdb)\\MSSQLLocalDB" }
```

Without `server` the guard compares the database's name only: two servers that each hold a database with that name
look the same to it.

## SQL Server LocalDB

`orihosts` never creates a database, and `ef.guard.requireFile` makes sure an update cannot create one either. With
SQL Server LocalDB, a database created without a file name gets its files in LocalDB's default folder, your user
profile (`%USERPROFILE%`):

```sql
CREATE DATABASE ShopDev;
```

```text
Server=(localdb)\MSSQLLocalDB;Database=ShopDev;Trusted_Connection=True
```

```json
"ef": {
  "context": "ShopDbContext",
  "guard": { "database": "ShopDev", "requireFile": "C:\\Users\\you\\ShopDev.mdf" }
}
```

`requireFile` takes no environment variables: write the full path, or one relative to the folder of `orihosts.json`.

With `requireFile` set, `orihosts ef api update` refuses to run until `ShopDev.mdf` exists.
