using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Graphs;

namespace Memory.Introspect.HeapAnalysis
{
    /// <summary>How many objects of one type a heap snapshot holds, and how many bytes they take.</summary>
    public readonly record struct HeapTypeTotals(long Count, long Bytes);

    /// <summary>
    /// The per-type totals of one heap snapshot: what <see cref="HeapDiff.Compare"/> compares. Reading a <c>.gcdump</c> builds
    /// the whole object graph, so a series that is analysed more than once keeps these with <see cref="Save"/> /
    /// <see cref="Load"/> (or <see cref="FromFileCached"/>) instead of reading the dumps again.
    /// </summary>
    public sealed class HeapSummary
    {
        /// <summary>The name the snapshot goes by in a report, by default the dump's file name without its extension.</summary>
        public string Label { get; set; }

        /// <summary>The bytes of every object in the snapshot.</summary>
        public long HeapBytes { get; set; }

        /// <summary>The objects in the snapshot (sampled dumps: the objects walked, not the estimate).</summary>
        public long Objects { get; set; }

        /// <summary>The references between them.</summary>
        public long References { get; set; }

        /// <summary>
        /// True when the heap had more objects than the dump's node limit (<see cref="MemoryIntrospectorOptions.MaxNodeCount"/>)
        /// and was sampled: the counts are then scaled estimates, and small changes are noise.
        /// </summary>
        public bool Sampled { get; set; }

        /// <summary>By type name, as the dump names it (array size buckets such as <c>System.Byte[] (Bytes &gt; 1K)</c> are kept apart).</summary>
        public Dictionary<string, HeapTypeTotals> Types { get; set; } = new(StringComparer.Ordinal);

        /// <summary>Reads a <c>.gcdump</c> file and adds up its objects by type.</summary>
        public static HeapSummary FromFile(string gcdumpPath, string label = null)
        {
            var dump = new GCHeapDump(gcdumpPath);

            return FromGraph(dump.MemoryGraph, dump.CountMultipliersByType, label ?? Path.GetFileNameWithoutExtension(gcdumpPath));
        }

        /// <summary>
        /// <see cref="FromFile"/>, kept in <paramref name="cachePath"/> (default: beside the dump, <c>&lt;name&gt;.summary.json</c>)
        /// and read from there when the cache is newer than the dump.
        /// </summary>
        public static HeapSummary FromFileCached(string gcdumpPath, string label = null, string cachePath = null)
        {
            cachePath ??= Path.ChangeExtension(gcdumpPath, ".summary.json");

            if (File.Exists(cachePath) && File.GetLastWriteTimeUtc(cachePath) >= File.GetLastWriteTimeUtc(gcdumpPath))
            {
                var cached = Load(cachePath);

                cached.Label = label ?? Path.GetFileNameWithoutExtension(gcdumpPath);

                return cached;
            }

            var summary = FromFile(gcdumpPath, label);

            summary.Save(cachePath);

            return summary;
        }

        /// <summary>
        /// Adds up the objects of a graph by type, such as <see cref="MemoryGraphResult.Graph"/> straight after a capture.
        /// <paramref name="countMultipliersByType"/> scales a sampled dump's counts (<see cref="GCHeapDump.CountMultipliersByType"/>).
        /// </summary>
        public static HeapSummary FromGraph(MemoryGraph graph, float[] countMultipliersByType = null, string label = null)
        {
            if (graph is null) throw new ArgumentNullException(nameof(graph));

            var node    = graph.AllocNodeStorage();
            var type    = graph.AllocTypeNodeStorage();
            var names   = new string[(int)graph.NodeTypeIndexLimit];
            //Counted here: a graph read back from a file does not carry Graph.TotalNumberOfReferences
            var summary = new HeapSummary { Label = label };

            for (NodeIndex i = 0; i < graph.NodeIndexLimit; i++)
            {
                graph.GetNode(i, node);

                for (var c = node.GetFirstChildIndex(); c != NodeIndex.Invalid; c = node.GetNextChildIndex()) summary.References++;

                if (node.Size == 0) continue; //The synthetic root and its groups ([static vars], [local vars], ...)

                var t        = (int)node.TypeIndex;
                var name     = names[t] ??= graph.GetType(node.TypeIndex, type).Name;
                var multiply = countMultipliersByType is object && t < countMultipliersByType.Length && countMultipliersByType[t] > 0 ? countMultipliersByType[t] : 1f;

                if (multiply > 1) summary.Sampled = true;

                summary.Types.TryGetValue(name, out var totals);
                summary.Types[name] = new HeapTypeTotals(totals.Count + (long)Math.Round(multiply), totals.Bytes + (long)Math.Round(node.Size * multiply));

                summary.Objects++;
                summary.HeapBytes += node.Size;
            }

            return summary;
        }

        public void Save(string path) => File.WriteAllText(path, JsonSerializer.Serialize(this));

        public static HeapSummary Load(string path) => JsonSerializer.Deserialize<HeapSummary>(File.ReadAllText(path));
    }
}
