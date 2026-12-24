using System;
using System.Collections.Generic;

using Xahau.Models.Transactions;

namespace Xahau.Json;

/// <summary>
/// The classes that transactions are read into. A class is added with one line here, and nowhere else.
/// </summary>
/// <remarks>
/// <para>
/// A class has the name of the type and <c>Response</c>. A property has the name of the field, except that an <c>ID</c> in it
/// is written <c>Id</c>; the name of the network then goes into <c>[JsonPropertyName]</c>.
/// </para>
/// <para>
/// <c>TestUTransactionModels</c> fails for a class that is missing here, and for a type of the definitions that is
/// neither here nor in its list of types that are read as unknown. It also reads every vector of the types that are here
/// in strict mode, writes it back and encodes it to its bytes.
/// </para>
/// </remarks>
internal static class TransactionModels
{
    internal static IReadOnlyDictionary<XahauTransactionType, Type> All { get; } =
        new Dictionary<XahauTransactionType, Type>
        {
            // In the order of XahauTransactionType: { XahauTransactionType.Payment, typeof(PaymentResponse) },
        };
}
