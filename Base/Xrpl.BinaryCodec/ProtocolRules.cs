using System;
using System.Collections.Generic;

namespace Xrpl.BinaryCodec
{
    /// <summary>
    /// The rules of a network that no definitions file contains. An instance does not change after it is created.
    /// </summary>
    public sealed class ProtocolRules
    {
        /// <summary>Creates the rules of one network.</summary>
        /// <param name="nativeCurrencyCode">Three character code of the native currency, such as <c>XAH</c>.</param>
        /// <param name="decimalUInt64Fields">Names of the UInt64 fields whose JSON form is a base ten string. All others are hexadecimal.</param>
        /// <param name="namedPermissions">Whether <c>PermissionValue</c> has a name as its JSON form.</param>
        /// <exception cref="ArgumentNullException">An argument or a field name is <c>null</c>.</exception>
        /// <exception cref="ArgumentException">The currency code is not three characters long, or a field name is empty.</exception>
        public ProtocolRules(string nativeCurrencyCode, IEnumerable<string> decimalUInt64Fields, bool namedPermissions)
        {
            if (nativeCurrencyCode == null)
                throw new ArgumentNullException(nameof(nativeCurrencyCode));
            if (nativeCurrencyCode.Length != 3)
                throw new ArgumentException($"A currency code has three characters, got '{nativeCurrencyCode}'.", nameof(nativeCurrencyCode));
            if (decimalUInt64Fields == null)
                throw new ArgumentNullException(nameof(decimalUInt64Fields));

            var fields = new HashSet<string>(StringComparer.Ordinal);
            foreach (string name in decimalUInt64Fields)
            {
                if (string.IsNullOrEmpty(name))
                    throw new ArgumentException("A field name is empty.", nameof(decimalUInt64Fields));
                fields.Add(name);
            }

            NativeCurrencyCode = nativeCurrencyCode;
            DecimalUInt64Fields = fields;
            NamedPermissions = namedPermissions;
        }

        internal string NativeCurrencyCode { get; }

        internal HashSet<string> DecimalUInt64Fields { get; }

        internal bool NamedPermissions { get; }
    }
}
