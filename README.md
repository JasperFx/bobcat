<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/public/bobcat-social-dark-1280x640.png">
    <source media="(prefers-color-scheme: light)" srcset="docs/public/bobcat-social-light-1280x640.png">
    <img alt="Bobcat — author, supervise, and run integration tests in .NET" src="docs/public/bobcat-social-light-1280x640.png" width="720">
  </picture>
</p>

# Bobcat

## Author, Supervise, and Run Integration Tests in .NET

[![Discord](https://img.shields.io/discord/1074998995086225460?color=blue&label=Chat%20on%20Discord)](https://discord.gg/WMxrvegf8H)
[![tests](https://github.com/JasperFx/bobcat/actions/workflows/tests.yml/badge.svg?branch=main)](https://github.com/JasperFx/bobcat/actions/workflows/tests.yml)
[![Nuget Package](https://badgen.net/nuget/v/bobcat)](https://www.nuget.org/packages/Bobcat/)
[![Nuget](https://img.shields.io/nuget/dt/bobcat)](https://www.nuget.org/packages/Bobcat/)

Bobcat is a spec-driven integration testing framework for .NET and the successor to
[Storyteller](https://storyteller.github.io). It is built for the hardest integration testing jobs:
systems with databases, message brokers, background processing, and many moving parts.

- **Author** specifications as ordinary xUnit.net, TUnit, NUnit or MSTest tests, and let Bobcat
  render them as readable specifications. A Roslyn source generator turns your step helpers and
  marker comments into recorded steps at compile time, with no runtime reflection.
- **Supervise** a large suite so its results can be trusted. It can split the suite across worker
  processes, isolate resources per lane, retry within budgets, and report flakiness honestly
  instead of burying it. A suite can also stay *resident*, running the specifications a run console
  asks for.
- **Specify** end to end. Executable specifications still read as requirements, and they can be
  scaffolded slice by slice from an Event Model. Bobcat has first-class support for the Critter
  Stack ([Wolverine](https://wolverinefx.net), [Marten](https://martendb.io), Polecat and Fisher)
  through `WolverineFx.Bobcat` ([Testing with Bobcat](https://wolverinefx.net/guide/testing-with-bobcat)), while Bobcat itself takes no JasperFx
  or Wolverine dependency.

Your specifications are your test framework's own tests, so they show up in `dotnet test`, your
IDE's Test Explorer, and CI like any other test.

Access the docs [here](https://bobcat.jasperfx.net). For any of your questions, including about
the rest of the Critter Stack, join our [Discord channel](https://discord.gg/WMxrvegf8H). It is the
best way to reach us quickly. You can also raise questions or report problems through
[GitHub Issues](https://github.com/JasperFx/bobcat/issues).

## Support Plans

<div align="center">
    <img src="https://www.jasperfx.net/logo.png" alt="JasperFx logo" width="70%">
</div>

While Bobcat is open source, [JasperFx Software offers paid support and consulting contracts](https://jasperfx.net/support-plans/) for Bobcat.

## Help us keep working on this project 💚

[Become a Sponsor on GitHub](https://github.com/sponsors/JasperFX) by sponsoring monthly or one time.

## Packages

| Package | What it is for |
|---------|----------------|
| [`Bobcat`](https://www.nuget.org/packages/Bobcat/) | The runtime: the projected specification engine, verification, rendering, the monitor wire and the resilience vocabulary. No JasperFx or Wolverine dependency; the Critter Stack vocabulary (`CritterStackScenario`) ships in `WolverineFx.Bobcat` from the Wolverine repository |
| [`Bobcat.Generators`](https://www.nuget.org/packages/Bobcat.Generators/) | The source generator: step interceptors, marker-comment steps, the Event Model fold and compile-time table checks |
| [`Bobcat.Supervisor`](https://www.nuget.org/packages/Bobcat.Supervisor/) | Drives any MTP test host as worker processes, with retry, isolation, and parallel lanes |
| [`WolverineFx.Bobcat`](https://www.nuget.org/packages/WolverineFx.Bobcat/) | Published from the Wolverine repository: Given/When/Then for Wolverine handlers and event-sourced slices, documented at [Testing with Bobcat](https://wolverinefx.net/guide/testing-with-bobcat). Replaces the retired `Bobcat.Wolverine` |
| [`Bobcat.Xunit`](https://www.nuget.org/packages/Bobcat.Xunit/) / [`Bobcat.TUnit`](https://www.nuget.org/packages/Bobcat.TUnit/) / [`Bobcat.NUnit`](https://www.nuget.org/packages/Bobcat.NUnit/) / [`Bobcat.MSTest`](https://www.nuget.org/packages/Bobcat.MSTest/) | Renders an existing xUnit.net v3, TUnit, NUnit or MSTest suite as specifications, without changing how it runs |
| [`Bobcat.EventModel`](https://www.nuget.org/packages/Bobcat.EventModel/) | Imports the Event Modeling platform's own format and writes it as C# stub types plus an `EventModelDefinition` |
| [`Bobcat.Ui`](https://www.nuget.org/packages/Bobcat.Ui/) | The run console as a library: the run board, the Event Model canvas and the endpoints runs publish to, for an ASP.NET Core host to compose. `bobcat ui` is the same console on its own |
| [`Bobcat.Console`](https://www.nuget.org/packages/Bobcat.Console/) | The `bobcat` global tool: reads, validates, and converts Event Model files, and keeps a suite Bobcat does not own available to a run console |

```bash
dotnet add package Bobcat
```

See [Getting Started](https://bobcat.jasperfx.net/getting-started) for wiring up a first spec project.

## Working with the Code

Before getting started you will need the following in your environment:

### 1. .NET SDK 11.0

Available [here](https://dotnet.microsoft.com/download). The repository builds with the .NET 11 SDK (the `net11.0` target needs it). Most
packages target net9.0, net10.0 and net11.0; `Bobcat.Generators` targets `netstandard2.0` because it
is a Roslyn analyzer.

### 2. Docker

A few integration tests need a real PostgreSQL database. The fastest way to get one
is the `docker-compose.yml` at the repository root:

```bash
docker compose up -d
```

or, through the build (see below), `./build.sh Docker`. Postgres is published on **5445**, so it
will not collide with one you may already run.

To use your own database instead, set `BOBCAT_POSTGRES` to its connection string. Without a
database, the tests that need one **skip locally** and say so. On CI they never skip, so a missing
database fails the build instead of passing silently.

### 3. Node.js (only for the documentation)

A current LTS release (the docs workflow uses Node 24), to run the VitePress documentation site
locally. See [Documentation](#documentation).

### The Solution

`bobcat.slnx` at the repository root is the solution for everything under `src/`. It is the only
solution file at the root, so `dotnet build` and `dotnet test` pick it up without being told.

- **`src/`** contains the packages, their test projects, and the sample hosts the tests drive
  (`Bobcat.Xunit.Samples`, `Bobcat.Supervisor.ProjectedWorker`).
- The sample applications moved to the [Wolverine repository](https://github.com/JasperFx/wolverine)
  with the Critter Stack vocabulary in 1.0.0-rc.2 (#744).
- **`spikes/`** contains throwaway research code, kept for reproducibility, with its own solution.
- **`build/`** is the Nuke build project described below.
- **`docs/`** is the documentation site.

Package versions are managed centrally with NuGet's
[Central Package Management](https://learn.microsoft.com/nuget/consume-packages/central-package-management):
`src/Directory.Packages.props` holds every version, and a `PackageReference` never carries its own
`Version`. Its header comment says which projects may reference JasperFx (only the tools).

### Tooling

* Tests use [xUnit.net v3](https://xunit.net), [Shouldly](https://github.com/shouldly/shouldly), and
  [NSubstitute](https://nsubstitute.github.io), and run on **Microsoft.Testing.Platform** rather
  than VSTest. Every test project is a self-executing test host.
* [Nuke](https://nuke.build) is used for build automation.
* [VitePress](https://vitepress.dev) builds the documentation site.

### Build Commands

The Nuke build is the single definition of what CI does. Every GitHub Actions workflow calls it, so
a green `./build.sh CI` on your machine means the same thing as a green push.

| Description | Windows Commandline | PowerShell | Linux / macOS Shell | DotNet CLI |
|-------------|---------------------|------------|---------------------|------------|
| Restore, build and test (the default) | `build.cmd` | `build.ps1` | `./build.sh` | `dotnet run --project build/Build.csproj` |
| Start the Docker services | `build.cmd docker` | `build.ps1 docker` | `./build.sh docker` | `dotnet run --project build/Build.csproj -- docker` |
| Everything the `tests` workflow runs | `build.cmd ci` | `build.ps1 ci` | `./build.sh ci` | `dotnet run --project build/Build.csproj -- ci` |
| The TUnit-hosted tests CI leaves out for now ([#521](https://github.com/JasperFx/bobcat/issues/521)) | `build.cmd tunittests` | `build.ps1 tunittests` | `./build.sh tunittests` | `dotnet run --project build/Build.csproj -- tunittests` |
| Pack every package to `artifacts/packages` | `build.cmd pack` | `build.ps1 pack` | `./build.sh pack` | `dotnet run --project build/Build.csproj -- pack` |
| List every target and parameter | `build.cmd --help` | `build.ps1 --help` | `./build.sh --help` | `dotnet run --project build/Build.csproj -- --help` |

Targets combine, so `./build.sh docker ci` starts the services and then runs the full CI build.
The build uses the Debug configuration locally and Release on a CI server. Override it with
`--configuration Release`.

You can also work with the solution directly using the dotnet CLI:

```bash
dotnet build
dotnet test

# Tests run on Microsoft.Testing.Platform; global.json puts `dotnet test` in its MTP mode, so the
# project is `--project` and test-host options go straight on the command line (no `--`)
dotnet test --project src/Bobcat.Tests/ --filter-class "*PipelineTests"
```

> Note: `./build.sh docker` starts the compose services. The Marten-backed tests and the samples
> that needed Postgres moved to the Wolverine repository (#744).

### Continuous Integration

CI is GitHub Actions only, and each workflow is a thin wrapper around the Nuke build:

| Workflow | Runs | When |
|----------|------|------|
| `tests.yml` | `./build.sh CI`, with a Postgres service: the suite, then the results schema checked against the last release's | every push |
| `ui-smoke.yml` | `./build.sh UiSmoke`: packs the `bobcat` tool with its UI, starts `bobcat ui` and checks it, Chromium included | pushes touching `src/` or `build/` |
| `ui-frontend.yml` | `./build.sh UiContracts`, then typecheck, Vitest and the Vite build of the `bobcat ui` page | pushes touching `src/Bobcat.Ui.FrontEnd/`, `src/Bobcat.Ui/Contracts/` or `build/` |
| `publish.yml` | `./build.sh CI Pack`, then pushes to nuget.org | `v*` tags, or manually |
| `docs.yml` | builds and deploys the documentation site | manually |

To change what CI does, change `build/Build.cs`, `build/UiSmoke.cs` or `build/Contracts.cs`, not the
workflows.

Two files are generated and never committed, so that parallel branches touching the wire do not
conflict on them: the frontend's TypeScript contracts (`src/Bobcat.Ui.FrontEnd/src/messages/monitor-events.ts`
and `relayRoutes.ts`) and the results file's JSON Schema. After one `dotnet build`, the frontend's
`npm ci`, `npm run dev`, `npm test` and `npm run build` generate the TypeScript themselves; so does
`./build.sh UiContracts`. `./build.sh Pack` generates both.

## Documentation

All the documentation is written in Markdown in the [`docs/`](docs) directory and published as a
static site at [bobcat.jasperfx.net](https://bobcat.jasperfx.net) using
[VitePress](https://vitepress.dev). The Markdown in `docs/` *is* the site. Navigation and sidebars
are defined in `docs/.vitepress/config.mjs`.

To run the docs locally, with auto-refresh on any changes:

```bash
npm install
npm run docs
```

To check a production build before publishing:

```bash
npm run docs:build     # builds to docs/.vitepress/dist
npm run docs:preview   # serves that build locally
```

The site is deployed by running the `docs.yml` workflow manually from the Actions tab. Nothing
deploys the documentation automatically on push.

## Brand

Project graphics and the "Ember on Ink" color tokens live in [`docs/public/`](docs/public)
and `docs/.vitepress/theme/style.css`.

## License

Copyright © Jeremy D. Miller and contributors.

Bobcat is provided as-is under the MIT license. For more information see [LICENSE](LICENSE).

## Code of Conduct

This project has adopted the code of conduct defined by the [Contributor Covenant](http://contributor-covenant.org/) to clarify expected behavior in our community.

<p align="center">
  <img src="docs/public/bobcat-avatar-dark-512.png" alt="" width="96">
</p>
