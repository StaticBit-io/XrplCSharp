using Microsoft.VisualStudio.TestTools.UnitTesting;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

using Xrpl.Core;

namespace Xrpl.Tests.ClientLib
{
    /// <summary>
    /// Xrpl.Core is shared by the client libraries of two networks, so it can lean neither on the
    /// XRPL library nor on the codec, whose tables are those of one network.
    /// </summary>
    [TestClass]
    public class TestUCoreAssembly
    {
        [TestMethod]
        public void TestUCore_ReferencesNeitherTheCodecNorXrpl()
        {
            Assembly core = typeof(LedgerConnection).Assembly;
            Assert.AreEqual("Xrpl.Core", core.GetName().Name);

            HashSet<string> names = new HashSet<string>(StringComparer.Ordinal);
            Queue<Assembly> queue = new Queue<Assembly>();
            queue.Enqueue(core);
            while (queue.Count > 0)
            {
                foreach (AssemblyName reference in queue.Dequeue().GetReferencedAssemblies())
                {
                    // Only this repository's assemblies can lead back to one of the two.
                    if (names.Add(reference.Name) && reference.Name.StartsWith("Xrpl", StringComparison.Ordinal))
                        queue.Enqueue(Assembly.Load(reference));
                }
            }

            // The walk has to have found something for the two absences to mean anything.
            CollectionAssert.Contains(names.ToList(), "Xrpl.Keypairs");
            CollectionAssert.DoesNotContain(names.ToList(), "Xrpl.BinaryCodec");
            CollectionAssert.DoesNotContain(names.ToList(), "Xrpl");
        }
    }
}
