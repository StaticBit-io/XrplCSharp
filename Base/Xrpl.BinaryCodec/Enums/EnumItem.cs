using System;

namespace Xrpl.BinaryCodec.Enums
{
    public class EnumItem : IComparable<EnumItem>
    {
        public readonly int Ordinal;
        public readonly string Name;
        public EnumItem(string name, int ordinal)
        {
            Ordinal = ordinal;
            Name = name;
        }

        private protected EnumItem(string name, int ordinal, bool isParsed) : this(name, ordinal)
        {
            IsParsed = isParsed;
        }

        /// <summary>
        /// Whether this entry was made by <see cref="ProtocolDefinitions.Parse"/>. Every other one means the XRP Ledger.
        /// </summary>
        internal bool IsParsed { get; }

        public int CompareTo(EnumItem other)
        {
            return Math.Sign(Ordinal - other.Ordinal);
        }
        public override string ToString()
        {
            return Name;
        }

        public static implicit operator int(EnumItem item)
        {
            return item.Ordinal;
        }

        public static implicit operator string(EnumItem item)
        {
            return item.Name;
        }

        public override int GetHashCode()
        {
            return Ordinal;
        }
    }
}
