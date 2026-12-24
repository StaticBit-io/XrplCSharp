using System.Text.Json.Nodes;
using Xrpl.BinaryCodec.Binary;
using Xrpl.BinaryCodec.Hashing;
using Xrpl.BinaryCodec.Types;

namespace Xrpl.BinaryCodec.ShaMapTree
{
    public class TransactionResult : IShaMapItem<TransactionResult>
    {
        public readonly StObject Tx;
        public readonly StObject Meta;
        public readonly uint LedgerIndex;

        /// <exception cref="ProtocolMismatchException">The transaction and the metadata are of different networks.</exception>
        public TransactionResult(StObject tx, StObject meta, uint ledgerIndex=0)
        {
            if (tx != null && meta != null && !ReferenceEquals(tx.Definitions, meta.Definitions))
            {
                throw new ProtocolMismatchException(
                    $"The transaction was made with the {tx.Definitions.NativeCurrencyCode} definitions, "
                    + $"and its metadata with other {meta.Definitions.NativeCurrencyCode} definitions.");
            }

            Tx = tx;
            Meta = meta;
            LedgerIndex = ledgerIndex;
        }

        public void ToBytes(IBytesSink sink)
        {
            var ser = new BinarySerializer(sink);
            ser.AddLengthEncoded(Tx);
            ser.AddLengthEncoded(Meta);
        }

        public IShaMapItem<TransactionResult> Copy()
        {
            return this;
        }

        public TransactionResult Value()
        {
            return this;
        }

        public HashPrefix Prefix()
        {
            return HashPrefix.Transaction;
        }

        [XrplFacade]
        public static TransactionResult FromJson(JsonNode obj) => FromJson(obj, ProtocolDefinitions.Xrpl);

        internal static TransactionResult FromJson(JsonNode obj, ProtocolDefinitions definitions)
        {
            return new TransactionResult(
                StObject.FromJson(obj, definitions, false),
                StObject.FromJson(obj["meta"], definitions, false));
        }

        public Hash256 Hash()
        {
            return (Hash256)Tx.Fields[Tx.Definitions.HashField];
        }
    }

    public static class TransactionResultReader
    {
        public static TransactionResult ReadTransactionResult(this StReader reader, uint ledgerIndex=0)
        {
            var hash = reader.ReadHash256();
            var txn = reader.ReadVlStObject();
            var meta = reader.ReadVlStObject();
            txn.Fields[txn.Definitions.HashField] = hash;
            return new TransactionResult(txn, meta, ledgerIndex);
        }
    }

}
