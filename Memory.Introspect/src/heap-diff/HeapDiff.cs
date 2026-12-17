using System;
using System.Collections.Generic;
using System.Linq;

namespace Memory.Introspect.HeapAnalysis
{
    /// <summary>What decides which types <see cref="HeapDiff"/> calls steady risers, and how much retention it looks up for them.</summary>
    public sealed class HeapDiffOptions
    {
        /// <summary>Share of the steps between consecutive snapshots in which a type's count must rise. Default 0.75.</summary>
        public double SteadyShare { get; set; } = 0.75;

        /// <summary>Growth in bytes, first snapshot to last, below which a steady riser is not listed by bytes. Default 256 KB.</summary>
        public long MinDeltaBytes { get; set; } = 256 * 1024;

        /// <summary>
        /// Growth in count above which a steady riser under <see cref="MinDeltaBytes"/> is still listed: a leak of small objects
        /// (closures, event registrations, timers) barely moves the bytes. Default 1,000.
        /// </summary>
        public long MinDeltaCount { get; set; } = 1000;

        /// <summary>Steady risers by bytes whose retention is looked up in the first and the last snapshot (0: none). Default 12.</summary>
        public int RetainedTypes { get; set; } = 12;

        /// <summary>Steady risers by count whose retention is looked up as well. Default 3.</summary>
        public int RetainedTypesByCount { get; set; } = 3;

        /// <summary>Retention paths kept per type, the most common first. Default 5.</summary>
        public int PathsPerType { get; set; } = 5;

        /// <summary>Referring types kept per type, the most references first. Default 6.</summary>
        public int ReferrersPerType { get; set; } = 6;
    }

    /// <summary>One type across a series of snapshots.</summary>
    public sealed record HeapTypeChange(string Type, IReadOnlyList<HeapTypeTotals> Series, long DeltaBytes, long DeltaCount, double RisingShare, bool Steady)
    {
        public HeapTypeTotals First => Series[0];

        public HeapTypeTotals Last => Series[Series.Count - 1];
    }

    /// <summary>The comparison of a series of snapshots, oldest first.</summary>
    public sealed class HeapDiffResult
    {
        public IReadOnlyList<HeapSummary> Snapshots { get; init; }

        /// <summary>Every type seen in any snapshot, the largest growth in bytes first.</summary>
        public IReadOnlyList<HeapTypeChange> Changes { get; init; }

        /// <summary>Types whose count rose in at least <see cref="HeapDiffOptions.SteadyShare"/> of the steps and whose bytes grew by at least <see cref="HeapDiffOptions.MinDeltaBytes"/>, the largest growth first.</summary>
        public IReadOnlyList<HeapTypeChange> SteadyRisers { get; init; }

        /// <summary>Steady risers under <see cref="HeapDiffOptions.MinDeltaBytes"/> whose count grew by at least <see cref="HeapDiffOptions.MinDeltaCount"/>, the largest count growth first.</summary>
        public IReadOnlyList<HeapTypeChange> SteadyRisersByCount { get; init; }

        /// <summary>What retains the looked-up steady risers in the first snapshot, by type; empty when retention was not looked up.</summary>
        public IReadOnlyDictionary<string, HeapRetention> RetentionFirst { get; init; } = new Dictionary<string, HeapRetention>();

        /// <summary>The same in the last snapshot.</summary>
        public IReadOnlyDictionary<string, HeapRetention> RetentionLast { get; init; } = new Dictionary<string, HeapRetention>();
    }

    /// <summary>
    /// Compares heap snapshots taken at the same point of a workload, to find what grows. A type that rises steadily across the
    /// series is a leak suspect; its retention - the types that point at its objects and the paths from a GC root to them - says
    /// what keeps it. Take each snapshot after the same amount of work, and the more snapshots, the less a single noisy step
    /// counts: a cache filling to its bound rises too, and only flattens out over a long enough series.
    /// </summary>
    public static class HeapDiff
    {
        /// <summary>Compares summaries, oldest first. Retention needs the dumps themselves: see <see cref="CompareFiles"/>.</summary>
        public static HeapDiffResult Compare(IReadOnlyList<HeapSummary> snapshots, HeapDiffOptions options = null)
        {
            if (snapshots is null) throw new ArgumentNullException(nameof(snapshots));
            if (snapshots.Count < 2) throw new ArgumentException("Two or more snapshots are needed.", nameof(snapshots));

            options ??= new HeapDiffOptions();

            var changes = snapshots.SelectMany(s => s.Types.Keys).Distinct(StringComparer.Ordinal).Select(name =>
            {
                var series = snapshots.Select(s => s.Types.TryGetValue(name, out var v) ? v : default).ToArray();
                var rose   = 0;

                for (int i = 1; i < series.Length; i++)
                {
                    if (series[i].Count > series[i - 1].Count) rose++;
                }

                var share  = (double)rose / (series.Length - 1);
                var dCount = series[^1].Count - series[0].Count;

                return new HeapTypeChange(name, series, series[^1].Bytes - series[0].Bytes, dCount, share, dCount > 0 && share >= options.SteadyShare);
            }).OrderByDescending(c => c.DeltaBytes).ThenByDescending(c => c.DeltaCount).ThenBy(c => c.Type, StringComparer.Ordinal).ToList();

            return new HeapDiffResult
            {
                Snapshots           = snapshots,
                Changes             = changes,
                SteadyRisers        = changes.Where(c => c.Steady && c.DeltaBytes >= options.MinDeltaBytes).ToList(),
                SteadyRisersByCount = changes.Where(c => c.Steady && c.DeltaBytes < options.MinDeltaBytes && c.DeltaCount >= options.MinDeltaCount)
                                             .OrderByDescending(c => c.DeltaCount).ToList(),
            };
        }

        /// <summary>
        /// Compares <c>.gcdump</c> files, oldest first, and looks up what retains the largest steady risers in the first and the
        /// last of them. With <paramref name="cacheSummaries"/> each dump's totals are kept beside it
        /// (<see cref="HeapSummary.FromFileCached"/>), so comparing a growing series again reads only the new dump in full -
        /// and the first and last, when retention is looked up.
        /// </summary>
        public static HeapDiffResult CompareFiles(IReadOnlyList<string> gcdumpPaths, HeapDiffOptions options = null, bool cacheSummaries = false)
        {
            if (gcdumpPaths is null) throw new ArgumentNullException(nameof(gcdumpPaths));

            options ??= new HeapDiffOptions();

            var summaries = gcdumpPaths.Select(p => cacheSummaries ? HeapSummary.FromFileCached(p) : HeapSummary.FromFile(p)).ToList();
            var result    = Compare(summaries, options);
            var wanted    = result.SteadyRisers.Take(options.RetainedTypes)
                                  .Concat(result.SteadyRisersByCount.Take(options.RetainedTypesByCount))
                                  .Select(c => c.Type)
                                  .ToList();

            if (wanted.Count == 0) return result;

            return new HeapDiffResult
            {
                Snapshots           = result.Snapshots,
                Changes             = result.Changes,
                SteadyRisers        = result.SteadyRisers,
                SteadyRisersByCount = result.SteadyRisersByCount,
                RetentionFirst      = HeapRetentionAnalyzer.FromFile(gcdumpPaths[0], wanted, options.PathsPerType, options.ReferrersPerType),
                RetentionLast       = HeapRetentionAnalyzer.FromFile(gcdumpPaths[^1], wanted, options.PathsPerType, options.ReferrersPerType),
            };
        }
    }
}
