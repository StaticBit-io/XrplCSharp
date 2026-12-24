using System;
using System.Collections.Generic;
using System.Globalization;

using Xrpl.BinaryCodec.Types;

namespace Xrpl.BinaryCodec.Enums
{
    /// <summary>
    /// The names of the <c>PermissionValue</c> numbers of one definitions set. See <see cref="DelegatablePermissions"/>
    /// for what they are made of.
    /// </summary>
    internal sealed class PermissionNames
    {
        private readonly Lazy<Dictionary<string, uint>> _byName;
        private readonly Lazy<Dictionary<uint, string>> _byValue;

        /// <param name="transactionTypes">The transaction types of the set, read when a name is first looked up.</param>
        public PermissionNames(IEnumerable<TransactionType> transactionTypes)
        {
            _byName = new Lazy<Dictionary<string, uint>>(() => BuildByName(transactionTypes));
            _byValue = new Lazy<Dictionary<uint, string>>(BuildByValue);
        }

        private static Dictionary<string, uint> BuildByName(IEnumerable<TransactionType> transactionTypes)
        {
            Dictionary<string, uint> byName = new(StringComparer.Ordinal);

            // Enum.GetValues<T>() is .NET 5+, and this package targets netstandard2.0.
            foreach (GranularPermission permission in (GranularPermission[])Enum.GetValues(typeof(GranularPermission)))
                byName[permission.ToString()] = (uint)permission;

            foreach (TransactionType transactionType in transactionTypes)
            {
                // Invalid is defined with ordinal -1 and has no permission value.
                if (transactionType.Ordinal < 0)
                    continue;

                byName[transactionType.Name] = (uint)transactionType.Ordinal + 1;
            }

            return byName;
        }

        private Dictionary<uint, string> BuildByValue()
        {
            Dictionary<uint, string> byValue = new();

            foreach (KeyValuePair<string, uint> entry in _byName.Value)
                byValue[entry.Value] = entry.Key;

            return byValue;
        }

        public bool TryGetValue(string name, out uint value)
        {
            if (name is not null && _byName.Value.TryGetValue(name, out value))
                return true;

            value = DelegatablePermissions.UnknownPermissionValue;
            return false;
        }

        public bool TryGetName(uint value, out string name)
        {
            if (value == DelegatablePermissions.UnknownPermissionValue)
            {
                name = null;
                return false;
            }

            return _byValue.Value.TryGetValue(value, out name);
        }

        public bool TryParse(string token, out uint value)
        {
            if (uint.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out value))
                return true;

            return TryGetValue(token, out value);
        }
    }
}
