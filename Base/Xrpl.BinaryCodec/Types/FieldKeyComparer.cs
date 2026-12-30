using System;
using System.Collections.Generic;

using Xrpl.BinaryCodec.Enums;

namespace Xrpl.BinaryCodec.Types
{
    /// <summary>
    /// Orders the fields of an object by their code, and refuses to take a field of one network for the field of another
    /// one that has the same code.
    /// </summary>
    /// <remarks>
    /// <see cref="StObject.Fields"/> is public, so its users pass by the checks of <see cref="StObject"/> itself. Two
    /// fields of the static tables keep comparing by code alone, as they always did.
    /// </remarks>
    internal sealed class FieldKeyComparer : IComparer<Field>
    {
        public static readonly FieldKeyComparer Instance = new FieldKeyComparer();

        private FieldKeyComparer()
        {
        }

        public int Compare(Field x, Field y)
        {
            if (ReferenceEquals(x, y))
                return 0;

            int order = x.CompareTo(y);
            if (order == 0 && (x.IsParsed || y.IsParsed) && !string.Equals(x.Name, y.Name, StringComparison.Ordinal))
            {
                throw new ProtocolMismatchException(
                    $"The fields '{x.Name}' and '{y.Name}' have the same code on different networks and are not the same field.");
            }

            return order;
        }
    }
}
