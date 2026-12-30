# Contributing

Changes should preserve the library's narrow purpose: readable Boolean domain
rules, structured explanations, and infrastructure translation without query
leakage.

Before opening a pull request:

1. Restore dependencies with `dotnet restore FluentSpecifications.slnx` and
   `npm ci`.
2. Add or update executable examples before changing implementation behavior.
3. Regenerate documentation extracts with `npm run snippets:sync`.
4. Run the .NET Release suite and `npm test`.
5. Confirm that a focused provider test is not being presented as broad
   production-provider proof.

Documentation examples must be real C# declarations from the repository. Put
the declaration's canonical Roslyn documentation ID in the code fence's
`symbol` metadata; the generator owns the fence body. Run the documentation
tool in `list` mode when the exact ID is unclear.

The GitHub Pages workflow validates pull requests. Deployments occur only from
`main` and publish the generated `docs/` directory beneath `gh-pages:/docs`.

The EF Core tests run on SQLite. To run the tenant isolation tests on PostgreSQL as
well, set `FLUENT_SPECIFICATIONS_POSTGRES` to a connection string for a disposable
database, which the tests delete and recreate. Without it those tests are reported as
skipped.

## Scripts

Script logic lives in bash: `eng/Assert-NextPackageVersion.sh`,
`eng/Pack-PackageSuite.sh`, `eng/Publish-PackageSuite.sh`, and `publish.sh`. Each has a PowerShell wrapper with
the same name that maps its parameters and forwards to bash through
`eng/Invoke-BashScript.ps1`. Change behaviour in the `.sh` file only.

The wrappers report failure by exit code and do not throw, so
`$ErrorActionPreference = 'Stop'` and `try`/`catch` do not notice a failed script.
Check `$LASTEXITCODE` after each call. The scripts return 0 on success, 2 for
incorrect usage where they check it, and another non-zero code for other failures.

The scripts target bash 3.2 (the version macOS ships) and also run under Git Bash
on Windows. They need the .NET SDK, Node.js, git, and curl, depending on the
script; publishing also needs unzip. Workflows and tests call the bash scripts directly. PowerShell is needed
only to run the wrappers, and their tests are reported as skipped when `pwsh` is
not on `PATH`.

## Publishing packages

The `publish-nuget` workflow releases the suite. If it stops part way, correct the
cause and run it again for the same version: `Publish-PackageSuite.sh` pushes only
the missing packages. A 403 usually means that the nuget.org trusted-publishing
policy does not cover the package ID. If the run reports that a package was pushed
without its symbol package, push that `.snupkg` by hand, because a later run skips
the package.

`publish.sh` commits, pushes `main`, and force-pushes `gh-pages`.
