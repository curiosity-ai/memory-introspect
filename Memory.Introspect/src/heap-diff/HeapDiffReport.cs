using System;
using System.Globalization;
using System.IO;
using System.Linq;

namespace Memory.Introspect.HeapAnalysis
{
    /// <summary>Writes a <see cref="HeapDiffResult"/> as markdown: the snapshots, the largest growth, the steady risers and what retains them.</summary>
    public static class HeapDiffReport
    {
        /// <param name="top">Types listed per table.</param>
        /// <param name="headingLevel">The level of the report's own heading; its sections are one deeper.</param>
        public static void WriteMarkdown(TextWriter output, HeapDiffResult result, int top = 40, int headingLevel = 2)
        {
            if (output is null) throw new ArgumentNullException(nameof(output));
            if (result is null) throw new ArgumentNullException(nameof(result));

            var h1     = new string('#', headingLevel);
            var h2     = h1 + "#";
            var h3     = h2 + "#";
            var labels = result.Snapshots.Select((s, i) => s.Label ?? $"#{i}").ToArray();

            output.WriteLine($"{h1} Heap diff {string.Join(" → ", labels)}");
            output.WriteLine();
            output.WriteLine("| | " + string.Join(" | ", labels) + " |");
            output.WriteLine("|---|" + string.Concat(labels.Select(_ => "---:|")));
            output.WriteLine("| heap MB | " + string.Join(" | ", result.Snapshots.Select(s => MB(s.HeapBytes))) + " |");
            output.WriteLine("| objects | " + string.Join(" | ", result.Snapshots.Select(s => N(s.Objects))) + " |");
            output.WriteLine("| references | " + string.Join(" | ", result.Snapshots.Select(s => N(s.References))) + " |");

            if (result.Snapshots.Any(s => s.Sampled))
            {
                output.WriteLine();
                output.WriteLine("**Some snapshots are sampled** (more objects than the dump's node limit): their counts are estimates.");
            }

            output.WriteLine();
            output.WriteLine($"{h2} Largest growth in bytes, {labels[0]} → {labels[^1]}");
            Table(output, result.Changes.Take(top), labels);

            output.WriteLine();
            output.WriteLine($"{h2} Steady risers: {result.SteadyRisers.Count}");
            Table(output, result.SteadyRisers.Take(top), labels);

            if (result.SteadyRisersByCount.Count > 0)
            {
                output.WriteLine();
                output.WriteLine($"{h2} Steady risers by count: {result.SteadyRisersByCount.Count}");
                Table(output, result.SteadyRisersByCount.Take(top), labels);
            }

            if (result.RetentionLast.Count == 0) return;

            output.WriteLine();
            output.WriteLine($"{h2} What retains the steady risers ({labels[0]} and {labels[^1]})");

            foreach (var change in result.SteadyRisers.Concat(result.SteadyRisersByCount))
            {
                if (!result.RetentionLast.TryGetValue(change.Type, out var last)) continue;

                result.RetentionFirst.TryGetValue(change.Type, out var first);

                output.WriteLine();
                output.WriteLine($"{h3} `{Clip(change.Type)}`: {N(first?.Totals.Count ?? 0)} → {N(last.Totals.Count)} objects, {MB(first?.Totals.Bytes ?? 0)} → {MB(last.Totals.Bytes)} MB");
                output.WriteLine();
                output.WriteLine("Referenced from (references in the last snapshot, the first in brackets): " +
                                 string.Join(", ", last.Referrers.Select(r => $"`{Clip(r.Type, 90)}` {N(r.References)} ({N(first?.Referrers.FirstOrDefault(x => x.Type == r.Type).References ?? 0)})")));
                output.WriteLine();
                output.WriteLine($"| {labels[0]} | {labels[^1]} | shortest path from a root |");
                output.WriteLine("|---:|---:|---|");

                foreach (var path in last.Paths)
                {
                    var before = first?.Paths.FirstOrDefault(p => p.Display == path.Display)?.Totals.Count ?? 0;

                    output.WriteLine($"| {N(before)} | {N(path.Totals.Count)} | {path.Display.Replace("|", "\\|").Replace("`", "'")} |");
                }
            }
        }

        private static void Table(TextWriter output, System.Collections.Generic.IEnumerable<HeapTypeChange> rows, string[] labels)
        {
            output.WriteLine();
            output.WriteLine("| Δ MB | Δ count | rose | " + string.Join(" | ", labels.Select(l => l + " MB / count")) + " | type |");
            output.WriteLine("|---:|---:|---:|" + string.Concat(labels.Select(_ => "---:|")) + "---|");

            foreach (var row in rows)
            {
                var cells = string.Join(" | ", row.Series.Select(s => $"{MB(s.Bytes)} / {N(s.Count)}"));

                output.WriteLine($"| {MB(row.DeltaBytes)} | {row.DeltaCount.ToString("+#,0;-#,0;0", CultureInfo.InvariantCulture)} | {row.RisingShare.ToString("P0", CultureInfo.InvariantCulture)} | {cells} | `{Clip(row.Type)}` |");
            }
        }

        private static string MB(long bytes) => (bytes / 1048576.0).ToString("#,0.0", CultureInfo.InvariantCulture);

        private static string N(long value) => value.ToString("N0", CultureInfo.InvariantCulture);

        private static string Clip(string name, int length = 140) => name.Length <= length ? name : name.Substring(0, length) + "…";
    }
}
