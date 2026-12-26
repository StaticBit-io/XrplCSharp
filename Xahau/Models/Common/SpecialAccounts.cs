using System;
using System.Collections.Generic;
using System.Linq;

using Xrpl.AddressCodec;

namespace Xahau.Models.Common;

/// <summary>The accounts that the protocol sets apart.</summary>
internal static class SpecialAccounts
{
    /// <summary>The account of 20 zero bytes.</summary>
    internal const string Zero = "rrrrrrrrrrrrrrrrrrrrrhoLvTp";

    /// <summary>ACCOUNT_ONE, which the ledger uses where an issuer stands for no account.</summary>
    internal const string One = "rrrrrrrrrrrrrrrrrrrrBZbvji";

    /// <summary>
    /// The accounts of the numbers 0, 1 and 2, which nobody holds a key of, so none of them can sign. A regular key is given
    /// to one of them so that nobody holds it (<c>Import.cpp:974-985</c>).
    /// </summary>
    internal static readonly IReadOnlySet<string> Nobodys = Enumerable.Range(0, 3)
        .Select(number => XrplCodec.EncodeAccountID([.. new byte[19], (byte)number]))
        .ToHashSet(StringComparer.Ordinal);
}
