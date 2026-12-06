# CLAUDE.md

This file guides Claude Code and contributors working in this repository. [README.md](README.md) introduces the
libraries, [CONTRIBUTING.md](CONTRIBUTING.md) covers building, tests, pull requests and releases, and
[docs/](docs/README.md) holds the architecture and operations guides.

## What this repository is

The Reeve workloads library: the `Reeve.Workloads.*` NuGet packages that deploy and supervise workloads (the engine,
the Docker, Kubernetes and manual providers, the EF Core store and the test helpers). A host such as the Reeve
platform composes them; providers of your own are described in [writing a provider](docs/writing-a-provider.md). A
cross-repository problem is fixed by releasing a package or raising a minimum version, never by pointing at a sibling
checkout.

## Build and test

```bash
dotnet build Reeve.Workloads.slnx -c Release
dotnet test tests/Reeve.Workloads.Core.Tests -c Release --filter "FullyQualifiedName~SomeClass"
```

Integration projects that need Docker or a cluster skip when none is reachable and still exit 0, so read the skip
count. Run the tests your change can reach rather than every project;
[CONTRIBUTING.md](CONTRIBUTING.md#testing) lists the projects and what each needs.

## Rules to read before changing code

`contracts/api-surface.txt` records the public .NET surface of every package and `contracts/wire-shape.json` the shape
of every wire contract. Regenerate the one a change touches in the same pull request, and treat an unintended break
of either as a defect. Their checks in [CONTRIBUTING.md](CONTRIBUTING.md#local-checks) are not CI jobs, so run them
before opening a pull request.

The library owns its `workloads` schema and its migrations. Never edit a merged migration; a schema change is a new
one. See [the database and upgrades](docs/operations/database-and-upgrades.md).

Every desired-spec property is either hashed by `SpecHasher` or listed on a `spec-hash-excluded` marker line, which is a
tool directive and stays; the spec-hash check verifies both agree. Code in `src` awaits with `ConfigureAwait(false)`.

## Packages and versions

Package versions are central in `Directory.Packages.props`; [CONTRIBUTING.md](CONTRIBUTING.md#packages-and-versions)
explains `VersionOverride` floors. `Directory.Build.props` holds exactly one `<Version>` line, set to the version
being released, and a stable version is published to nuget.org once.

## Engineering principles

Refuse rare cases instead of building mechanisms for them. The code does not have to survive every misuse: whoever
sets out to break an installation will manage it, and what matters is that the damage is noticed early and named in
plain words. Before adding a fallback, recovery path, retry, second check, compatibility shim or tolerant reader, ask
how often the case really occurs. If it is extremely rare, or only hand-crafted input reaches it, detect it, refuse it
with a clear error that says what the operator can do, and document the refusal. Stopping is a valid outcome; the
system does not have to recover from everything. When the choice is between a cheap detection with a refusal and heavy
machinery or a hopeful rescue, choose the refusal.

Source code carries no comments. Do not add any, including the explanatory comments a generated change tends to
carry: names, types and tests carry the meaning, and the documentation carries what code cannot show. The exceptions
are tool and compiler directives, doc comments on the public API of published packages, and licence headers of
vendored files.

When review finds a serious defect, fix its cause and every other place that relies on the same assumption, not only
the line that showed it. When a plan disagrees with the code, the code wins.

Never claim a build or a test passed without the output that shows it. If you could not run something, say so.

## Tests

A test proves behaviour, never a value: assert what the code does, not that a constant holds its literal or that a file
contains a line. Never write a test that reads source or project files and matches a pattern. No fixed sleeps and no
wall-clock assertions; use fake time or an awaited signal. Behaviour that depends on PostgreSQL runs against PostgreSQL
in a container, and the provider integration tests against a real Docker daemon or Kubernetes cluster. The test stack
is xUnit v3 with AwesomeAssertions; the rest is in [CONTRIBUTING.md](CONTRIBUTING.md#testing).

## Documentation

Update the documentation a change affects in the same pull request. Describe the system as it is now, without
history. Use no internal hostnames, private addresses, home paths or credentials, in docs or anywhere else in a diff.
Do not commit plans, task lists, notes or scratch files.

## Pull requests

Open a pull request against `main` when the branch is finished and its tests pass. Push follow-up commits rather than
force-pushing during review. Leave the Claude Code session link out of pull request descriptions, comments and
reviews, and end a description written by Claude with:

`🤖 Generated with [Claude Code](https://claude.com/claude-code)`
