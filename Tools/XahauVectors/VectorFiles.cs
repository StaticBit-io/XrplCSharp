using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace XahauVectorsTool;

/// <summary>The three files of vectors, which belong to one run and are replaced together.</summary>
internal static class VectorFiles
{
    /// <summary>
    /// Reads everything first and replaces the files only then, so that a run that fails changes none of them. Each
    /// file is written beside the old one and moved over it, so that none is left half written.
    /// </summary>
    internal static async Task WriteAsync(Collector collector, string folder, CancellationToken cancellationToken)
    {
        (string Name, IReadOnlyList<Vector> Vectors)[] files =
        {
            ("tx.json", collector.Transactions()),
            ("meta.json", collector.Metadata()),
            ("entry.json", await collector.EntriesAsync(cancellationToken)),
        };

        Directory.CreateDirectory(folder);
        try
        {
            foreach ((string name, IReadOnlyList<Vector> vectors) in files)
                await File.WriteAllTextAsync(Temporary(folder, name), Vector.ToFile(vectors), cancellationToken);
            foreach ((string name, IReadOnlyList<Vector> vectors) in files)
            {
                File.Move(Temporary(folder, name), Path.Combine(folder, name), overwrite: true);
                Console.WriteLine($"{name}: {vectors.Count} vectors of {vectors.Select(v => v.Type).Distinct().Count()} types.");
            }
        }
        finally
        {
            foreach ((string name, _) in files)
                File.Delete(Temporary(folder, name));
        }
    }

    private static string Temporary(string folder, string name) => Path.Combine(folder, name + ".tmp");
}
