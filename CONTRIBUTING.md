# Contributing to orihosts

Thanks for helping. Bug reports, ideas and pull requests are all welcome.

## Reporting a bug or asking for a feature

Open an issue. For a bug, say what you ran, what you expected and what happened, and include:

- the output of `orihosts --version` and `dotnet --info`;
- your operating system;
- the `orihosts.json` involved, if any, with secrets and real names removed.

## Making a change

1. Fork the repository and create a branch from `main`.
2. Build and test:

   ```
   dotnet build
   dotnet test
   ```

3. Try your change against the sample apps:

   ```
   cd samples
   dotnet run --project ../src/OriHosts -- up
   dotnet run --project ../src/OriHosts -- list
   dotnet run --project ../src/OriHosts -- down
   ```

   Run `down` before you rebuild. A started host runs under the tool's own `orihosts.exe`, which keeps the build
   output locked while it runs.

4. Open a pull request that says what changed and why. Link the issue if there is one.

For a large change, open an issue first so we can agree on the approach before you put in the work.

Working with a coding agent? [CLAUDE.md](CLAUDE.md) tells it how to build, test and run this repository.

## Rules the build and the review check

- **Warnings are errors**, formatting included (`.editorconfig`, Roslynator.Formatting.Analyzers). `dotnet format`
  fixes most of it.
- **Tests come with the change.** `src/OriHosts.Core` logic is tested in `tests/OriHosts.Core.Tests`; the command
  line and the dashboard in `tests/OriHosts.IntegrationTests`.
- **Schemas are generated.** After changing the config classes, run

  ```
  orihosts config schema --out schemas/orihosts.schema.json
  orihosts config schema --user --out schemas/orihosts.user.schema.json
  ```

  A test fails until you do.
- **Made-up names only** in fixtures, samples, docs and screenshots: no real projects, paths, people or secrets.
- **Docs follow the code.** A new command or option goes in the README and in `docs/guide/`.
- **The dashboard loads nothing from elsewhere.** Its page allows only its own files, so no inline scripts, no CDN
  and no `eval`.

## Releasing

A release is built by GitHub Actions, never on a developer's machine: a package built locally carries that machine's
paths.

1. Set `<Version>` in `Directory.Build.props` and commit it.
2. Tag that commit `v<version>`, for example `v0.2.0`, and push the tag.
3. The `release` workflow builds, tests and packs the tagged commit, publishes the package to nuget.org and makes
   a GitHub release with generated notes.

The workflow signs in to nuget.org with trusted publishing, so no API key is stored. It needs, once: a trusted
publishing policy on nuget.org for this repository, the workflow file `release.yml` and the environment `nuget`;
the repository secret `NUGET_USER` holding the nuget.org user name; and an environment named `nuget` in the
repository's settings, where a required reviewer can be set.

## Commit messages

Use [Conventional Commits](https://www.conventionalcommits.org/): `type(optional scope): lower-case summary`, for
example `fix(dashboard): keep the filter when the list refreshes`.

- Types: `feat`, `fix`, `docs`, `refactor`, `test`, `chore`, `build`, `ci`.
- A breaking change gets `!` after the type (`feat!: ...`) or a `BREAKING CHANGE:` footer.
- When a commit mixes kinds, use the type of its main change.

## License

orihosts is under the [MIT License](LICENSE). By sending a contribution you agree that it is licensed under the same
terms.
