using Memory.Introspect.HeapAnalysis;

namespace Memory.Introspect.Tool;

/// <summary>
/// <c>memory-introspect diff</c>: compares .gcdump files without the terminal UI, so it runs in a script or a CI job and its
/// report can be redirected.
/// </summary>
internal static class DiffCommand
{
    public const string USAGE = """
        memory-introspect diff - compare .gcdump heap snapshots

        Usage:
          memory-introspect diff <first.gcdump> <second.gcdump> [<more.gcdump> ...] [options]

        Give the dumps oldest first, each taken at the same point of the workload. Writes a markdown report:
        the growth per type, the steady risers (count up in most of the steps) and, for the largest of them,
        what retains them in the first and the last dump - the referring types and the shortest paths from a
        GC root.

        Options:
          -o, --out <file>        Write the report here instead of to the console.
          -t, --top <n>           Types listed per table. Default: 40.
          -r, --retained <n>      Steady risers whose retention is looked up. Default: 12. 0 skips it.
          -s, --steady <share>    Share of the steps a type must rise in to be a steady riser. Default: 0.75.
          -c, --cache             Keep each dump's per-type totals beside it (<name>.summary.json) and reuse them.
          -h, --help              Print this help.
        """;

    public static int Run(string[] args)
    {
        var    files    = new List<string>();
        var    options  = new HeapDiffOptions();
        string? output  = null;
        var    top      = 40;
        var    cache    = false;

        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "-h": case "--help": case "-?":
                    Console.WriteLine(USAGE);
                    return 0;

                case "-o": case "--out":
                    if (!TryNext(args, ref i, out output)) return Fail("--out needs a file.");
                    break;

                case "-t": case "--top":
                    if (!TryNext(args, ref i, out var t) || !int.TryParse(t, out top) || top < 1) return Fail("--top needs a positive number.");
                    break;

                case "-r": case "--retained":
                    if (!TryNext(args, ref i, out var r) || !int.TryParse(r, out var retained) || retained < 0) return Fail("--retained needs a number.");
                    options.RetainedTypes        = retained;
                    options.RetainedTypesByCount = retained == 0 ? 0 : options.RetainedTypesByCount;
                    break;

                case "-s": case "--steady":
                    if (!TryNext(args, ref i, out var s) || !double.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var share) || share <= 0 || share > 1)
                    {
                        return Fail("--steady needs a share between 0 and 1.");
                    }

                    options.SteadyShare = share;
                    break;

                case "-c": case "--cache":
                    cache = true;
                    break;

                default:
                    if (args[i].StartsWith('-')) return Fail($"Unknown option '{args[i]}'.");
                    if (!File.Exists(args[i])) return Fail($"No such file: {args[i]}");

                    files.Add(args[i]);
                    break;
            }
        }

        if (files.Count < 2) return Fail("Give two or more .gcdump files.");

        var result = HeapDiff.CompareFiles(files, options, cache);

        if (output is null)
        {
            HeapDiffReport.WriteMarkdown(Console.Out, result, top);
        }
        else
        {
            using (var writer = new StreamWriter(output)) HeapDiffReport.WriteMarkdown(writer, result, top);

            Console.WriteLine($"{output}: {result.SteadyRisers.Count} steady risers, {result.SteadyRisersByCount.Count} more by count");
        }

        return 0;
    }

    private static bool TryNext(string[] args, ref int i, out string value)
    {
        value = i + 1 < args.Length ? args[++i] : "";

        return value.Length > 0;
    }

    private static int Fail(string message)
    {
        Console.Error.WriteLine($"{message}\n\n{USAGE}");

        return 2;
    }
}
