---
name: heap-diff
description: Compare .gcdump heap snapshots with Memory.Introspect's HeapDiff to find a memory leak - per-type growth across a series, steady risers, and what retains them (referring types and the shortest paths from a GC root), as a library call or the `memory-introspect diff` command. Use when checking whether memory grows over time, in a soak or regression test, or when a leak suspect needs an owner.
---

# Heap diff: which types grow, and what holds them

One `.gcdump` says what is big. A **series** of them, taken at the same point of a workload, says
what *grows* - and for each type that grows, what keeps it alive. That is the leak question, and
`Memory.Introspect.HeapAnalysis` answers it without PerfView.

## The three steps

```csharp
using Memory.Introspect;
using Memory.Introspect.HeapAnalysis;

var introspector = MemoryIntrospector.Create(new MemoryIntrospectorOptions { Timeout = TimeSpan.FromMinutes(5) });
var dumps        = new List<string>();

for (int i = 0; i < 4; i++)
{
    await RunTheWorkloadForAWhileAsync();

    var graph = await introspector.CollectMemoryGraphAsync(pid);
    if (!graph.Success) throw new InvalidOperationException("gcdump failed", graph.Exception);

    var file = $"snapshot-{i}.gcdump";
    graph.SaveToDisk(file);
    dumps.Add(file);
}

var diff = HeapDiff.CompareFiles(dumps);              // retention looked up for the top steady risers

using var report = new StreamWriter("heap-diff.md");
HeapDiffReport.WriteMarkdown(report, diff);
```

Or from a shell, on dumps you already have:

```bash
memory-introspect diff h0.gcdump h1.gcdump h2.gcdump h3.gcdump --out heap-diff.md
memory-introspect diff --help
```

## What the result holds

| Member | What it is |
| --- | --- |
| `Snapshots` | One `HeapSummary` per dump: heap bytes, objects, references, `Sampled`, and `Types` (`HeapTypeTotals` = count, bytes, by type name). |
| `Changes` | Every type in any dump, as a `HeapTypeChange`: its `Series`, `DeltaBytes`, `DeltaCount`, `RisingShare` (share of the steps its count rose in) and `Steady`. Largest growth in bytes first. |
| `SteadyRisers` | `Steady` types that grew by at least `MinDeltaBytes` (256 KB). The leak suspects. |
| `SteadyRisersByCount` | `Steady` types under that, grown by at least `MinDeltaCount` (1,000) objects: a leak of small objects - closures, event registrations, timers - barely moves the bytes. |
| `RetentionFirst` / `RetentionLast` | For the top steady risers, a `HeapRetention` per type in the first and the last dump: `Referrers` (every reference to the type, counted by the referring type) and `Paths` (`HeapRetentionPath`: the types from a root to the objects, and how many objects each path reaches). |

`Steady` means the count rose in at least `HeapDiffOptions.SteadyShare` (0.75) of the steps and
ended above where it started.

## Reading it

- **A steady riser is a suspect, not a verdict.** A cache filling up to its bound rises too. Give
  the series enough snapshots for a bounded cache to flatten, and compare a snapshot taken after
  the load stops: a leak keeps what it took, a cache under pressure gives it back or holds still.
- **Compare like with like.** Take every snapshot at the same logical point - same phase of the
  workload, same number of open sessions. Force a compacting collection first when you control the
  process (`GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true)` with
  `GCSettings.LargeObjectHeapCompactionMode = CompactOnce`); collecting a `.gcdump` induces a full
  GC, but not a compacting one.
- **The path names an owner; the referrers name every way in.** Paths are shortest paths from the
  GC roots, walked from static fields and handles first and from the stacks (`[local vars]`) last,
  so an object a running request happens to reach is still shown under the long-lived owner that
  keeps it. When an object is reachable two ways, the referrers list shows the other.
- **Static roots are named by the field's type and name**, not by the class declaring it:
  `[static var System.Collections.Generic.List<MyApp.Entry>.Records]`. Search the code for the
  field name.
- **Repeated hops are folded** (`Node ×12`) and a long path is shortened in the middle
  (`… 4 more …`) in `HeapRetentionPath.Display`; `Hops` has the whole path.
- **Array types keep their size bucket** (`System.Byte[] (Bytes > 1K)`), so growth in big
  arrays is told apart from growth in small ones.
- `(no path from a root in the dump)` groups objects the dump holds but no root reaches - usually
  objects kept by a handle kind the dump does not record, or already dead when it was taken.

## Long series

Reading a `.gcdump` builds its whole graph, which for millions of objects takes seconds and a
few hundred MB. For a series that is compared again as it grows (an hourly soak), keep the totals:

```csharp
var summaries = files.Select(f => HeapSummary.FromFileCached(f)).ToList();   // <name>.summary.json beside each dump
var diff      = HeapDiff.Compare(summaries);                                  // no retention: summaries only

var wanted    = diff.SteadyRisers.Take(10).Select(c => c.Type).ToList();
var retention = HeapRetentionAnalyzer.FromFile(files[^1], wanted);            // only the dump you need the paths of
```

`HeapDiff.CompareFiles(files, options, cacheSummaries: true)` does the same in one call, reading
in full only the first and last dump (for retention) and any dump without a summary.
`HeapSummary.FromGraph(result.Graph)` summarises a capture straight away, without writing it.

## Options

| `HeapDiffOptions` | Default | |
| --- | --- | --- |
| `SteadyShare` | 0.75 | Share of the steps a type's count must rise in. Lower it for a noisy workload, raise it to 1 for a strict "rose every time". |
| `MinDeltaBytes` | 256 KB | Below this, a steady riser is listed by count instead. |
| `MinDeltaCount` | 1,000 | Count growth a small steady riser needs. |
| `RetainedTypes` | 12 | Steady risers by bytes whose retention is looked up. 0 skips retention. |
| `RetainedTypesByCount` | 3 | Steady risers by count looked up as well. |
| `PathsPerType` / `ReferrersPerType` | 5 / 6 | How much retention is kept per type. |

## Related

- `gc-dump.md` - capturing the `.gcdump` files
- `allocation-tracing.md` - what is *allocated*, which a heap diff does not show
- `ci-and-tests.md` - running captures in a pipeline
