namespace Xrpl.BinaryCodec.Enums
{
    public partial class EngineResult : SerializedEnumItem<byte>
    {
        public class EngineResultValues : SerializedEnumeration<EngineResult, byte>{}
        public static EngineResultValues Values = new EngineResultValues();
        private readonly string _description;
        public EngineResult(string name, int ordinal, string description = "") : base(name, ordinal)
        {
            _description = description;
        }
        /// <summary>A result code of a parsed definitions set, absent from <see cref="Values"/>.</summary>
        internal static EngineResult CreateUnregistered(string name, int ordinal) => new EngineResult(name, ordinal);

        private static EngineResult Add(string name, int ordinal, string description = "")
        {
            return Values.AddEnum(new EngineResult(name, ordinal, description));
        }

        public bool ShouldClaimFee()
        {
            return Ordinal >= 0;
        }
    }
}
