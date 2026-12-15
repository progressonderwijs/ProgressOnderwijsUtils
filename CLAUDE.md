# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Overview

A set of mostly unrelated utilities extracted from Progress Onderwijs' commercial applications, published as several NuGet packages (one per project under `src/`):

- `ProgressOnderwijsUtils`: the core library (collections, `Maybe`, HTML DSL, SQL access, SSO, misc helpers).
- `ProgressOnderwijsUtils.Analyzers`: Roslyn analyzers and code fixes for consumers of the core library (e.g. must-use-expression-result, redundant `AssertNotNull`, `if (!false)`).
- `ProgressOnderwijsUtils.AspNetCore`: ASP.NET Core helpers (security headers middleware, model binders/filters).
- `ProgressOnderwijsUtils.Metrics`: an in-process metrics collector (HTTP request durations, SqlClient pool/command metrics, thread pool), stored per second in lock-free ring buffers; it has no persistence of its own. See `src/ProgressOnderwijsUtils.Metrics/readme.md`.
- `ProgressOnderwijsUtils.SeleniumWebDriverPool`: Selenium helpers for tests.

The core library and Metrics target `net11.0-windows`, AspNetCore and SeleniumWebDriverPool `net11.0`, and the Analyzers `netstandard2.0` (as Roslyn requires). All projects use C# 15, have nullable reference types enabled and use `<Features>strict</Features>` (see `src/Common.props`). The solution file is `ProgressOnderwijsUtils.slnx`.

## Commands

```sh
dotnet build                                   # whole solution
dotnet run --project test/ProgressOnderwijsUtils.Tests            # core + Metrics tests
dotnet run --project test/ProgressOnderwijsUtils.Analyzers.Tests  # analyzer tests
```

Test projects are xunit.v3 executables (`OutputType=Exe`), so CI runs them with `dotnet run`. To run a subset, pass xunit v3 filter options after `--`, e.g.:

```sh
dotnet run --project test/ProgressOnderwijsUtils.Tests -- -class "ProgressOnderwijsUtils.Tests.MaybeTests"
dotnet run --project test/ProgressOnderwijsUtils.Tests -- -method "*SomeTestName*"
```

Database tests use `TransactedLocalConnection` (`test/ProgressOnderwijsUtils.Tests/Data/`), which connects to `CONNECTION_STRING` or else falls back to `(localdb)\MSSQLLocalDB`, and rolls back its transaction on dispose. They need a reachable SQL Server.

## Conventions

- Line endings are LF everywhere (except `.cmd`/`.bat`); keep them LF so diffs stay small (see `.editorconfig`).
- Name `CancellationToken` parameters `cancel`, not `cancellationToken`.
- Each package's version lives in its own `.csproj` (`<Version>`, plus `<PackageReleaseNotes>`). Bump it when changing a package: GitHub Actions (`.github/workflows/publish.yml`) builds, tests, packs and pushes to NuGet on every push to `master`, and NuGet rejects an existing version.
- The test project has global usings (`ProgressOnderwijsUtilsTestsAssembly.cs`) including `static ProgressOnderwijsUtils.Html.Tags` and `static ProgressOnderwijsUtils.SafeSql`, so tests write `SQL($"...")` and HTML tags like `_div` directly.

## Architecture notes

- **SQL (`src/ProgressOnderwijsUtils/Data/`)**: `ParameterizedSql` is built from interpolated strings via `SafeSql.SQL($"...")`. Interpolated values become SQL parameters (including table-valued parameters for collections), never string concatenation. Execution goes through `ParameterizedSqlObjectMapper` (sync/async) to map rows onto POCOs (`Pocos/`). The connection's `Site` (`SqlConnectionContext`) carries the command tracer and timeout settings. `SchemaReflection/` reads SQL Server catalog metadata (tables, columns, foreign keys) and is used by e.g. `CascadedDelete`.
- **HTML DSL (`src/ProgressOnderwijsUtils/Html/`)**: a typed, immutable HTML fragment model (`HtmlFragment`, tags such as `_div`, attribute builders), with serialization (`HtmlToStringExtensions`), conversion back to C# (`HtmlToCSharp`) and sanitizing. The `*.Generated.cs` files are generated from the WHATWG HTML spec by the `HtmlDslGenerator.RegenerateHtmlTagCSharp` test in the test project (it is skipped on CI). Regenerate them with that test; don't edit them by hand.
- **Approval tests**: `ApprovalTest` (in the core library) compares output against a `<TestFile>.<Member>.approved.txt` file next to the test source, and overwrites that file when the output differs (the test still fails). After an intended change, rerun the test and review and commit the updated `.approved.txt` diff.
- `tools/` holds benchmarks (BenchmarkDotNet project in the solution), LINQPad scripts and a standalone `QueryBuilderConverter`. None of these ship.
