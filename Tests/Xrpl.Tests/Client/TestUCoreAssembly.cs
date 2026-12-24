using Microsoft.VisualStudio.TestTools.UnitTesting;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Xrpl.Tests.ClientLib
{
    /// <summary>
    /// Xrpl.Core is shared by the client libraries of two networks, so it can lean neither on the
    /// XRPL library nor on the codec, whose tables are those of one network.
    /// </summary>
    [TestClass]
    public class TestUCoreAssembly
    {
        /// <summary>
        /// Reads the dependency manifest, not the assembly: the compiler drops a reference nothing
        /// uses, while the package would still depend on it.
        /// </summary>
        [TestMethod]
        public void TestUCore_ReferencesNeitherTheCodecNorXrpl()
        {
            string manifest = Path.Combine(AppContext.BaseDirectory, "Xrpl.Tests.deps.json");
            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(manifest));
            Dictionary<string, JsonElement> libraries = document.RootElement.GetProperty("targets")
                .EnumerateObject().First().Value.EnumerateObject()
                .ToDictionary(library => library.Name.Split('/')[0], library => library.Value, StringComparer.Ordinal);

            HashSet<string> names = new HashSet<string>(StringComparer.Ordinal);
            Queue<string> queue = new Queue<string>();
            queue.Enqueue("Xrpl.Core");
            while (queue.Count > 0)
            {
                if (!libraries[queue.Dequeue()].TryGetProperty("dependencies", out JsonElement dependencies))
                    continue;

                foreach (JsonProperty dependency in dependencies.EnumerateObject())
                {
                    if (names.Add(dependency.Name))
                        queue.Enqueue(dependency.Name);
                }
            }

            // The walk has to have found something for the two absences to mean anything.
            CollectionAssert.Contains(names.ToList(), "Xrpl.Keypairs");
            CollectionAssert.DoesNotContain(names.ToList(), "Xrpl.BinaryCodec");
            CollectionAssert.DoesNotContain(names.ToList(), "Xrpl");
        }
    }
}
