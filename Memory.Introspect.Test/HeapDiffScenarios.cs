using Memory.Introspect.HeapAnalysis;
using Microsoft.Extensions.Logging;

namespace Memory.Introspect.Test;

/// <summary>
/// The heap diff against a live child process that leaks on purpose (<see cref="LeakRegistry"/>): three .gcdump files a few
/// seconds apart must show <see cref="LeakedRecord"/> as a steady riser, retained through the static field that holds it.
/// </summary>
internal static class HeapDiffScenarios
{
    private const string LEAKED_TYPE = "Memory.Introspect.Test.LeakedRecord";
    private const string STATIC_ROOT = "[static var System.Collections.Generic.List<Memory.Introspect.Test.LeakedRecord>.Records]";

    public static async Task RunAllAsync(MemoryIntrospector introspector, int pid, string outputDirectory, ILogger logger)
    {
        Directory.CreateDirectory(outputDirectory);

        logger.LogInformation("==== heap diff ====");

        var dumps = new List<string>();

        for (int i = 0; i < 3; i++)
        {
            if (i > 0) await Task.Delay(TimeSpan.FromSeconds(4));

            var result = await introspector.CollectMemoryGraphAsync(pid);

            Assert(result.Success, $"gcdump {i} failed: {result.Exception?.Message}");

            var file = Path.Combine(outputDirectory, $"leak-{i}.gcdump");
            result.SaveToDisk(file);
            dumps.Add(file);

            //A summary straight from the captured graph agrees with the one read back from the file
            if (i == 0)
            {
                var fromGraph = HeapSummary.FromGraph(result.Graph);
                var fromFile  = HeapSummary.FromFile(file);

                Assert(fromGraph.Types[LEAKED_TYPE].Count == fromFile.Types[LEAKED_TYPE].Count, "a summary of the graph and of its file disagree");
                Assert(fromFile.References > 0, "the summary counted no references");
            }
        }

        var diff = HeapDiff.CompareFiles(dumps, new HeapDiffOptions { RetainedTypes = 5, RetainedTypesByCount = 5 }, cacheSummaries: true);

        var leaked = diff.Changes.Single(c => c.Type == LEAKED_TYPE);

        Assert(leaked.Steady, $"{LEAKED_TYPE} rose in {leaked.RisingShare:P0} of the steps; expected a steady riser");
        Assert(leaked.DeltaCount >= 2000, $"{LEAKED_TYPE} grew by {leaked.DeltaCount}; expected ~4,000");
        Assert(diff.SteadyRisers.Concat(diff.SteadyRisersByCount).Any(c => c.Type == LEAKED_TYPE), $"{LEAKED_TYPE} is not listed among the steady risers");

        Assert(diff.RetentionLast.TryGetValue(LEAKED_TYPE, out var retention), $"no retention looked up for {LEAKED_TYPE}");
        //A gcdump names a static root by the field's type and name, not by the class that declares it
        Assert(retention.Paths.Count > 0 && retention.Paths[0].Hops.Any(h => h == STATIC_ROOT),
               $"expected the leak to be retained through {STATIC_ROOT}, got: {retention.Paths.FirstOrDefault()?.Display}");
        Assert(retention.Referrers.Any(r => r.Type.StartsWith("Memory.Introspect.Test.LeakedRecord[]", StringComparison.Ordinal)),
               $"expected LeakedRecord[] among the referrers, got: {string.Join(", ", retention.Referrers.Select(r => r.Type))}");

        Assert(File.Exists(Path.ChangeExtension(dumps[0], ".summary.json")), "cacheSummaries did not write the summary beside the dump");

        var report = Path.Combine(outputDirectory, "heap-diff.md");

        using (var writer = new StreamWriter(report)) HeapDiffReport.WriteMarkdown(writer, diff);

        Assert(File.ReadAllText(report).Contains(STATIC_ROOT), "the report does not show the retention path");

        logger.LogInformation("heap diff: {0} +{1:N0} objects, retained through {2}; report {3}", LEAKED_TYPE, leaked.DeltaCount, retention.Paths[0].Display, report);
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException($"ASSERTION FAILED: {message}");
    }
}
