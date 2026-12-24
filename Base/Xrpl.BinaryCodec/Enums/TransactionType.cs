using Xrpl.BinaryCodec.Enums;

namespace Xrpl.BinaryCodec.Types
{
    public partial class TransactionType : SerializedEnumItem<ushort>
    {
        public class Enumeration : SerializedEnumeration<TransactionType, ushort> { }
        public static Enumeration Values = new Enumeration();
        private TransactionType(string reference, int ordinal, bool isParsed = false) : base(reference, ordinal, isParsed) { }

        /// <summary>A type of a parsed definitions set, absent from <see cref="Values"/>.</summary>
        internal static TransactionType CreateUnregistered(string name, int ordinal) => new TransactionType(name, ordinal, isParsed: true);

        /// <summary>A type of a parsed definitions set, absent from <see cref="Values"/>.</summary>
        internal static TransactionType CreateUnregistered(string name, int ordinal) => new TransactionType(name, ordinal);

        private static TransactionType Add(string name, int ordinal)
        {
            return Values.AddEnum(new TransactionType(name, ordinal));
        }
    }
}
