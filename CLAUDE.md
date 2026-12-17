# CLAUDE.md

Instructions for Claude Code working in this repository.

## What this is

`Memory.Introspect` is a .NET library that captures diagnostic artefacts from a running process **from inside code**: the
in-process port of `dotnet-trace`, `dotnet-gcdump` and `dotnet-dump`, plus what those tools do not have - a GC pause
monitor and a heap diff. `Memory.Introspect.Tool` puts all of it in a terminal UI (`memory-introspect`), with a
non-interactive `diff` verb. Both are published to nuget.org.

| Project | What |
|---|---|
| `Memory.Introspect` | The library. Targets `net6.0` … `net10.0`; every public API has to compile on all five. |
| `Memory.Introspect.Tool` | The `memory-introspect` dotnet tool (Terminal.Gui), `net10.0;net11.0`. `Program.cs` parses arguments; `DiffCommand.cs` is the one verb that runs without the UI. |
| `Memory.Introspect.Test` | Not a unit-test project: an executable that starts itself as a child workload and runs every capture against it, throwing `ASSERTION FAILED` on the first failure. |
| `Memory.Introspect.GcPauseRepro` | A standalone repro for the GC pause monitor (see its README). |

## Layout of the library (`Memory.Introspect/src/`)

- **Vendored upstream code**: `dotnet-gcdump-src/`, `dotnet-trace-src/`, `dotnet-dump-src/`,
  `Microsoft.Diagnostics.NETCore.Client/`, `Microsoft.Diagnostics.Monitoring.EventPipe/` come from dotnet/diagnostics and
  PerfView and keep their MIT `.NET Foundation` headers and upstream style. Change them only where the library needs it, and
  keep such changes small: they are what has to be re-applied when upstream is pulled in again.
- **Our own code** has no file header and lives in a folder per feature: `MemoryIntrospector.cs` (the entry point),
  `gc-pauses/` (`Memory.Introspect.GcPauses`), `heap-diff/` (`Memory.Introspect.HeapAnalysis`).
- **Don't name a type after its namespace.** Code in `Memory.Introspect.*` resolves an enclosing namespace before a `using`,
  so a class `Foo` in namespace `Memory.Introspect.Foo` has to be written `Foo.Foo` there. That is why the heap diff's
  namespace is `HeapAnalysis` and its entry type `HeapDiff`.
- **A failed capture returns a result, it does not throw.** Results carry `Success`, `Cancelled` and `Exception`; keep that
  for anything new that captures.
- `GCHeapDump` and `Graphs.MemoryGraph` (vendored) are public: they are how a `.gcdump` is read back. A graph read from a
  file does not carry `Graph.TotalNumberOfReferences`; count children when you need it (`HeapSummary.FromGraph` does).

## Building and testing

```bash
dotnet build Memory.Introspect.sln

# The scenario suite: builds net10.0. On a machine with only a newer runtime, roll forward.
DOTNET_ROLL_FORWARD=Major dotnet Memory.Introspect.Test/bin/Debug/net10.0/Memory.Introspect.Test.dll
```

The suite runs for a few minutes and writes its artefacts (traces, dumps, reports) into the current folder, so run it from
a scratch directory. Exit code 0 and the line `All dotnet-trace scenarios passed` mean it passed. Linux needs nothing extra;
the target and the tracer have to be the same user.

**A new capture or analysis gets a scenario.** Add the behaviour it needs to the child workload (`Workload.cs` - the
deliberate leak in `LeakRegistry` is what `HeapDiffScenarios` finds) and a `*Scenarios.cs` class called from `Program.cs`
that asserts on real output, not just on `Success`.

## The skill ships in the package - keep it in step

`Memory.Introspect/skills/` (a `SKILL.md` and `references/`, one page per capture type) is packed into the NuGet package and
installed into every consuming solution's `.claude/skills/memory-introspect/` by
`buildTransitive/Memory.Introspect.targets`. Consumers' Claude sessions write code from it, so **a change to the public API
updates the skill in the same PR**:

- the page of the feature (`references/<feature>.md`), and a new page for a new feature;
- `references/api-reference.md` (the namespace table and the signatures);
- the decision table and the reference index in `SKILL.md`;
- the README: its section for the feature, and the tree of shipped skill files under "Claude skills for consuming projects".

The skill is versioned by the package version (`_WriteSkillsVersion` stamps `skills/.skills-version`); there is no stamp to
bump by hand.

Everything in `buildTransitive/Memory.Introspect.targets` is prefixed (`_MI…`, `_InstallMemoryIntrospectClaudeSkills`):
consumers also import Tesserae's targets, which ship the same mechanism, and MSBuild resolves a duplicate target or property
name by last-import-wins, silently. Keep new names prefixed. Consumers call `_InstallMemoryIntrospectClaudeSkills` by name
(curiosity-ai/mosaik's SessionStart hook does), so do not rename it.

## Versions and releases

`.devops/build-nuget.yml` builds and pushes both packages on every merge to `main`, with a CalVer version
(`yy.M.<build id>`) passed as `/p:Version`; the `<Version>` in the csproj files is only a local default. To try a change in
another repository before it is published, pack it with a version of your own and add the folder as a NuGet source:

```bash
dotnet pack Memory.Introspect/Memory.Introspect.csproj -c Release -p:Version=26.12.9001-mychange -o ~/local-nuget
dotnet nuget add source ~/local-nuget --name local-memory-introspect
```

Do not commit a reference to such a version in the consuming repository: bump it to the published version once the pipeline
has pushed it.

## Pull requests

Short and technical: what changed, where to look, what was run. Say which scenarios you ran and on which runtime, and
which skill pages you updated (or that none cover the change).
