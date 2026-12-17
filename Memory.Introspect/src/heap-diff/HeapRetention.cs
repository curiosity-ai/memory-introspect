using System;
using System.Collections.Generic;
using System.Linq;
using Graphs;

namespace Memory.Introspect.HeapAnalysis
{
    /// <summary>A type whose objects point at the objects of another, and how many such references there are.</summary>
    public readonly record struct HeapReferrer(string Type, long References);

    /// <summary>
    /// One path from a GC root to objects of a type, as the types of the objects along it (root end first, the type itself not
    /// included), and how many objects of the type are reached by it.
    /// </summary>
    public sealed record HeapRetentionPath(IReadOnlyList<string> Hops, HeapTypeTotals Totals)
    {
        private const int HEAD = 5; //Hops kept from the root end when a path is shortened for display
        private const int TAIL = 6; //Hops kept from the object end

        /// <summary>Root to object, repeated hops folded (<c>Node ×12</c>) and the middle of a long path elided.</summary>
        public string Display { get; } = Format(Hops);

        public override string ToString() => Display;

        private static string Format(IReadOnlyList<string> hops)
        {
            var folded = new List<string>();

            for (int i = 0; i < hops.Count;)
            {
                int j = i;

                while (j < hops.Count && hops[j] == hops[i]) j++;

                folded.Add(j - i > 1 ? $"{hops[i]} ×{j - i}" : hops[i]);
                i = j;
            }

            if (folded.Count > HEAD + TAIL)
            {
                folded = folded.Take(HEAD).Append($"… {folded.Count - HEAD - TAIL} more …").Concat(folded.Skip(folded.Count - TAIL)).ToList();
            }

            return string.Join(" → ", folded);
        }
    }

    /// <summary>What keeps the objects of one type alive in one snapshot.</summary>
    public sealed record HeapRetention(string Type, HeapTypeTotals Totals, IReadOnlyList<HeapReferrer> Referrers, IReadOnlyList<HeapRetentionPath> Paths);

    /// <summary>
    /// Finds what retains the objects of chosen types in a heap graph: every reference to them, counted by the referring
    /// object's type, and the shortest path from a GC root to each object, grouped by the types along it.
    /// </summary>
    /// <remarks>
    /// The paths come from one breadth-first walk of the graph in two passes - from the static fields and GC handles first,
    /// then from the stacks ([local vars]) - so an object that a running request happens to reach through a local is still
    /// shown under the long-lived owner that keeps it. A shortest path names an owner, not necessarily the only one: the
    /// referrers list shows every other way in. Objects no root reaches in the dump are grouped under
    /// <see cref="NO_ROOT_PATH"/>.
    /// </remarks>
    public static class HeapRetentionAnalyzer
    {
        public const string NO_ROOT_PATH = "(no path from a root in the dump)";

        public static IReadOnlyDictionary<string, HeapRetention> FromFile(string gcdumpPath, IEnumerable<string> types, int paths = 5, int referrers = 6)
            => Find(new GCHeapDump(gcdumpPath).MemoryGraph, types, paths, referrers);

        public static IReadOnlyDictionary<string, HeapRetention> Find(MemoryGraph graph, IEnumerable<string> types, int paths = 5, int referrers = 6)
        {
            if (graph is null) throw new ArgumentNullException(nameof(graph));
            if (types is null) throw new ArgumentNullException(nameof(types));

            var node      = graph.AllocNodeStorage();
            var typeNode  = graph.AllocTypeNodeStorage();
            var count     = (int)graph.NodeIndexLimit;
            var names     = new string[(int)graph.NodeTypeIndexLimit];
            var wantedSet = new HashSet<string>(types, StringComparer.Ordinal);
            var typeOf    = new int[count];
            var sizeOf    = new int[count];
            var parent    = new int[count];
            var queue     = new int[count];

            for (NodeIndex i = 0; i < graph.NodeIndexLimit; i++)
            {
                graph.GetNode(i, node);

                typeOf[(int)i] = (int)node.TypeIndex;
                sizeOf[(int)i] = node.Size;
                names[(int)node.TypeIndex] ??= graph.GetType(node.TypeIndex, typeNode).Name;
            }

            var wanted      = new HashSet<int>(Enumerable.Range(0, names.Length).Where(t => names[t] is object && wantedSet.Contains(names[t])));
            var referrerMap = wanted.ToDictionary(t => t, _ => new Dictionary<int, long>());
            var root        = (int)graph.RootIndex;
            int head = 0, tail = 0;

            Array.Fill(parent, -1);
            parent[root] = root;

            graph.GetNode(graph.RootIndex, node);

            var groups = new List<int>();

            for (var c = node.GetFirstChildIndex(); c != NodeIndex.Invalid; c = node.GetNextChildIndex()) groups.Add((int)c);

            var stacks = groups.Where(g => names[typeOf[g]].StartsWith("[local", StringComparison.Ordinal)).ToHashSet();

            foreach (var pass in new[] { groups.Where(g => !stacks.Contains(g)).ToList(), groups.Where(stacks.Contains).ToList() })
            {
                foreach (var group in pass)
                {
                    if (parent[group] != -1) continue;

                    parent[group] = root;
                    queue[tail++] = group;
                }

                while (head < tail)
                {
                    var current = queue[head++];

                    graph.GetNode((NodeIndex)current, node);

                    for (var c = node.GetFirstChildIndex(); c != NodeIndex.Invalid; c = node.GetNextChildIndex())
                    {
                        var ci = (int)c;

                        if (referrerMap.TryGetValue(typeOf[ci], out var byReferrer))
                        {
                            byReferrer.TryGetValue(typeOf[current], out var n);
                            byReferrer[typeOf[current]] = n + 1;
                        }

                        if (parent[ci] != -1) continue;

                        parent[ci]    = current;
                        queue[tail++] = ci;
                    }
                }
            }

            var byPath = wanted.ToDictionary(t => t, _ => new Dictionary<string, (List<string> Hops, long Count, long Bytes)>(StringComparer.Ordinal));
            var totals = wanted.ToDictionary(t => t, _ => default(HeapTypeTotals));

            for (int i = 0; i < count; i++)
            {
                var t = typeOf[i];

                if (!wanted.Contains(t)) continue;

                totals[t] = new HeapTypeTotals(totals[t].Count + 1, totals[t].Bytes + sizeOf[i]);

                var hops = new List<string>();

                if (parent[i] == -1)
                {
                    hops.Add(NO_ROOT_PATH);
                }
                else
                {
                    for (int at = parent[i]; at != root; at = parent[at]) hops.Add(names[typeOf[at]]);

                    hops.Reverse();
                }

                var key = string.Join("\u0001", hops);

                byPath[t][key] = byPath[t].TryGetValue(key, out var p) ? (p.Hops, p.Count + 1, p.Bytes + sizeOf[i]) : (hops, 1, sizeOf[i]);
            }

            var result = new Dictionary<string, HeapRetention>(StringComparer.Ordinal);

            foreach (var t in wanted)
            {
                result[names[t]] = new HeapRetention(
                    names[t],
                    totals[t],
                    referrerMap[t].OrderByDescending(kv => kv.Value).Take(referrers).Select(kv => new HeapReferrer(names[kv.Key], kv.Value)).ToList(),
                    byPath[t].Values.OrderByDescending(p => p.Count).Take(paths).Select(p => new HeapRetentionPath(p.Hops, new HeapTypeTotals(p.Count, p.Bytes))).ToList());
            }

            return result;
        }
    }
}
