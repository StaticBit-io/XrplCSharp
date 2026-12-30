using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;

using Xahau.Client;
using Xahau.Models.Common;
using Xahau.Protocol;
using Xahau.Utils;

using Xrpl.AddressCodec;
using Xrpl.BinaryCodec.Enums;

namespace Xahau.Wallet;

/// <summary>
/// The fields a transaction may have and the form of their values, by the table of the release, and the one spelling in which
/// each value is signed: equal transactions become equal JSON.
/// </summary>
internal sealed class TransactionShape
{
    /// <summary>
    /// What stands in each array. The definitions name only the array; the node checks the elements in the code of the
    /// transaction.
    /// </summary>
    internal static IReadOnlyDictionary<string, string> Elements { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Memos"] = "Memo",                         // STTx.cpp:533
        ["Signers"] = "Signer",                     // InnerObjectFormats.cpp
        ["HookParameters"] = "HookParameter",       // STTx.cpp:488, SetHook.cpp:135
        ["SignerEntries"] = "SignerEntry",          // SignerEntries.cpp:53
        ["Hooks"] = "Hook",                         // SetHook.cpp:813
        ["HookGrants"] = "HookGrant",               // SetHook.cpp:78
        ["Remarks"] = "Remark",                     // SetRemarks.cpp:47
        ["Amounts"] = "AmountEntry",                // Remit.cpp:110
        ["PriceDataSeries"] = "PriceData",          // InnerObjectFormats.cpp, SetOracle.cpp
        ["AuthorizeCredentials"] = "Credential",    // InnerObjectFormats.cpp, CredentialHelpers.cpp:241
        ["UnauthorizeCredentials"] = "Credential",
    };

    /// <summary>Fields the table has and a signed transaction cannot have on any network, with the reason.</summary>
    internal static IReadOnlyDictionary<string, string> Refused { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        // Transactor.cpp:232-257: telNON_LOCAL_EMITTED_TXN.
        ["EmitDetails"] = "Only the node gives it, to a transaction that a hook emits. The node refuses one from outside.",
        // Transactor.cpp:758.
        ["FirstLedgerSequence"] = "Only a transaction that a hook emits has it. The node refuses it from outside.",
        // apply.cpp:59-73: the signature is then checked against a text and never against the bytes this library signs.
        ["JsonTxDelta"] = "It belongs to transactions that are signed as text, which this library does not do.",
    };

    /// <summary>
    /// Fields that wait for an amendment on the main network, with its name. They are refused for that network only: other
    /// networks have amendments of their own, and there the node decides.
    /// </summary>
    internal static IReadOnlyDictionary<string, string> Awaited { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        // Transactor.cpp:260, SetHook.cpp:842.
        ["HookName"] = "NamedHooks",
        // Transactor.cpp:184-187.
        ["Time"] = "JsonTx",
        // Payment.cpp:69, PayChan.cpp:624, Escrow.cpp:408.
        ["CredentialIDs"] = Credentials,
        // DepositPreauth.cpp:41.
        ["AuthorizeCredentials"] = Credentials,
        ["UnauthorizeCredentials"] = Credentials,
    };

    /// <summary>The amendments whose absence is why something is refused here. A test looks them up in <c>source.json</c>.</summary>
    internal static IReadOnlyList<string> AwaitedAmendments { get; } =
        Awaited.Values.Append(MultiPurposeTokens).Append(DeletableAccounts).Append(NonFungibleTokens).Distinct().ToArray();

    private const string Credentials = "Credentials";
    private const string MultiPurposeTokens = "MPTokensV1";
    private const string DeletableAccounts = "DeletableAccounts";
    internal const string NonFungibleTokens = "NonFungibleTokensV1";

    /// <summary><c>MaxPathSize</c> and <c>MaxPathLength</c>, <c>Payment.h:32-36</c>.</summary>
    private const int MaxPaths = 6;
    private const int MaxSteps = 8;

    /// <summary>The fields that an X-address of an account carries the tag for.</summary>
    private static readonly Dictionary<string, string> TagFields = new(StringComparer.Ordinal)
    {
        ["Account"] = "SourceTag",
        ["Destination"] = "DestinationTag",
    };

    private static readonly Dictionary<string, XahauField> MemoFields = Named(new[]
    {
        // InnerObjectFormats.cpp has no format of a memo; STTx.cpp:543 names the fields.
        new XahauField("MemoType", XahauPresence.Optional),
        new XahauField("MemoData", XahauPresence.Optional),
        new XahauField("MemoFormat", XahauPresence.Optional),
    });

    private readonly XahauNetwork? _network;
    private readonly bool _isMainnet;
    private readonly List<(string Name, uint? Tag)> _tags = new();

    private TransactionShape(XahauNetwork? network, bool isMainnet)
    {
        _network = network;
        _isMainnet = isMainnet;
    }

    /// <summary>
    /// The type of a transaction, which has to be one that a user signs. Its name is written into the transaction where the
    /// number was.
    /// </summary>
    /// <exception cref="XahauTransactionException">There is no type, or nobody can send a transaction of it.</exception>
    internal static XahauTransactionFormat SendableType(JsonObject transaction)
    {
        const string member = "TransactionType";
        if (transaction[member] is not JsonValue given)
            throw XahauTransactionException.Field(member, "The type of the transaction is missing or is no text.");

        XahauTransactionTable table = XahauTransactionTable.Current;
        XahauTransactionFormat? type = given.TryGetValue(out string? name)
            ? table.ByName.GetValueOrDefault(name)
            : given.TryGetValue(out long code) ? table.Types.FirstOrDefault(known => known.Code == code) : null;
        if (type is null)
        {
            throw XahauTransactionException.At(
                XahauRefusalReason.TypeCannotBeSent, member, "There is no such type of transaction. Names are written as the node does.");
        }

        string? reason = type.Category switch
        {
            XahauCategory.Signable => null,
            XahauCategory.Relayed =>
                $"{type.Name} is signed with the keys of a validator and not with those of an account. It is sent as it was made.",
            // DeleteAccount.cpp:43.
            XahauCategory.Readable when type.Name == "AccountDelete" =>
                "AccountDelete is not possible on Xahau: " + Waits(DeletableAccounts),
            XahauCategory.Readable => $"{type.Name} is made by the node itself, which refuses it from outside.",
            _ => $"{type.Name} cannot be sent: " + Waits(type.Amendment!),
        };
        if (reason is not null)
            throw XahauTransactionException.At(XahauRefusalReason.TypeCannotBeSent, member, reason);

        transaction[member] = type.Name;
        return type;
    }

    /// <summary>Checks the fields and values of a transaction and writes each value in its one spelling.</summary>
    /// <param name="transaction">The transaction, from <see cref="TransactionInput.Copy"/>.</param>
    /// <param name="type">Its type.</param>
    /// <param name="network">
    /// The network it is for. Null for a transaction decoded from bytes: that holds no X-address, and its numbers and currencies
    /// are written as the codec writes them, not as somebody has to give them. What a value means is checked in the same way.
    /// </param>
    /// <param name="isMainnet">Whether to refuse what waits for an amendment on the main network.</param>
    /// <returns>A new object.</returns>
    /// <exception cref="XahauTransactionException">A field or a value is not taken. The message has the path.</exception>
    internal static JsonObject Canonical(JsonObject transaction, XahauTransactionFormat type, XahauNetwork? network, bool isMainnet)
    {
        Dictionary<string, XahauField> fields = Named(XahauTransactionTable.Current.CommonFields.Concat(type.Fields));
        TransactionShape shape = new(network, isMainnet);
        JsonObject result = shape.Members(transaction, fields, type.Name, string.Empty);
        shape.ApplyTags(result, fields, type.Name);
        return result;
    }

    private static string Waits(string amendment) => $"The amendment {amendment} is not enabled, so the node refuses it.";

    private static Dictionary<string, XahauField> Named(IEnumerable<XahauField> fields)
        => fields.ToDictionary(field => field.Name, StringComparer.Ordinal);

    private JsonObject Members(
        JsonObject source, IReadOnlyDictionary<string, XahauField> fields, string owner, string path)
    {
        JsonObject result = new();
        foreach ((string name, JsonNode? value) in source)
        {
            string place = TransactionInput.Join(path, name);
            if (!fields.TryGetValue(name, out XahauField? field))
            {
                throw XahauTransactionException.Field(place, XahauProtocol.Definitions.TryGetField(name, out _)
                    ? $"{owner} has no such field."
                    : "The field is unknown. Names are written with the case the node uses.");
            }
            if (Refused.TryGetValue(name, out string? reason))
                throw XahauTransactionException.Field(place, reason);
            if (_isMainnet && Awaited.TryGetValue(name, out string? amendment))
                throw XahauTransactionException.Field(place, Waits(amendment));

            JsonNode written = Value(field, value!, place, isTopLevel: path.Length == 0);
            // STObject.cpp:160: "may not be explicitly set to default".
            if (field.Presence == XahauPresence.Default && IsDefault(written))
                throw XahauTransactionException.Field(place, "The node refuses the default value here. Leave the field out.");
            result[name] = written;
        }

        foreach (XahauField field in fields.Values)
        {
            // STObject.cpp:171.
            if (field.Presence == XahauPresence.Required && !result.ContainsKey(field.Name))
                throw XahauTransactionException.Field(TransactionInput.Join(path, field.Name), $"{owner} needs this field.");
        }
        return result;
    }

    private static bool IsDefault(JsonNode value)
        => value is JsonArray { Count: 0 } || (value is JsonValue scalar && scalar.TryGetValue(out long number) && number == 0);

    private JsonNode Value(XahauField format, JsonNode value, string path, bool isTopLevel)
    {
        string name = format.Name;
        if (isTopLevel && name == "TransactionType")
            return value.DeepClone();
        if (!XahauProtocol.Definitions.TryGetField(name, out Field field))
            throw new InvalidOperationException($"The definitions do not have {name} of the table.");

        FieldType type = field.Type;
        if (type == FieldType.Uint8)
            return Whole(value, path, byte.MaxValue);
        if (type == FieldType.Uint16)
            return Whole(value, path, ushort.MaxValue);
        if (type == FieldType.Uint32)
            return Whole(value, path, uint.MaxValue);
        if (type == FieldType.Uint64)
            return HexNumber(value, path);
        if (type == FieldType.Hash128)
            return Hex(value, path, 16);
        if (type == FieldType.Hash256)
            return Hex(value, path, 32);
        if (type == FieldType.Blob)
            return Hex(value, path, null);
        if (type == FieldType.AccountId)
            return Account(value, path, isTopLevel ? name : null);
        if (type == FieldType.Amount)
            return Amount(value, path, format.Mpt);
        if (type == FieldType.Currency)
            return Currency(value, path);
        if (type == FieldType.Issue)
            return Issue(value, path);
        if (type == FieldType.PathSet)
            return Paths(value, path);
        if (type == FieldType.Vector256)
            return Each(value, path, (hash, place) => Hex(hash, place, 32));
        if (type == FieldType.StArray)
            return Each(value, path, (element, place) => Element(name, element, place));
        if (type == FieldType.StObject)
            return Inner(name, Object(value, path), path);
        throw XahauTransactionException.Field(path, $"This version of the library cannot write a field of the type {type}.");
    }

    private JsonNode Element(string array, JsonNode element, string path)
    {
        string wrapper = Elements.TryGetValue(array, out string? listed)
            ? listed
            : throw new InvalidOperationException($"What stands in {array} is not listed.");
        JsonObject holder = Object(element, path);
        if (holder.Count != 1 || holder[wrapper] is not JsonNode content)
        {
            throw XahauTransactionException.Value(
                holder.Select(member => member.Key).FirstOrDefault(name => name != wrapper) is string other
                    ? TransactionInput.Join(path, other)
                    : path,
                $"An element of {array} is an object with the one member {wrapper}.");
        }
        string place = TransactionInput.Join(path, wrapper);
        return new JsonObject { [wrapper] = Inner(wrapper, Object(content, place), place) };
    }

    private JsonObject Inner(string name, JsonObject source, string path)
        => Members(
            source,
            name == "Memo" ? MemoFields : Named(XahauInnerObjectTable.Current.ByName[name].Fields),
            name,
            path);

    private static JsonArray Each(JsonNode value, string path, Func<JsonNode, string, JsonNode> write)
    {
        if (value is not JsonArray items)
            throw XahauTransactionException.Value(path, "The value has to be a list.");
        JsonArray result = new();
        foreach (JsonNode? item in items)
            result.Add(write(item!, $"{path}[{result.Count}]"));
        return result;
    }

    private static JsonObject Object(JsonNode value, string path)
        => value as JsonObject ?? throw XahauTransactionException.Value(path, "The value has to be an object.");

    /// <summary>The value is left out of the message: somebody may have put a secret into the wrong field.</summary>
    private static string Text(JsonNode value, string path)
        => value is JsonValue scalar && scalar.TryGetValue(out string? text)
            ? text
            : throw XahauTransactionException.Value(path, "The value has to be a text.");

    private static JsonValue Whole(JsonNode value, string path, uint largest)
        => value is JsonValue scalar && scalar.TryGetValue(out long number) && number >= 0 && number <= largest
            ? JsonValue.Create(number)
            : throw XahauTransactionException.Value(path, $"The value has to be a whole number from 0 to {largest}, not a text.");

    private static JsonValue HexNumber(JsonNode value, string path)
    {
        ulong number;
        if (value is JsonValue scalar && scalar.TryGetValue(out long small) && small >= 0)
            number = (ulong)small;
        else if (value is JsonValue large && large.TryGetValue(out ulong unsigned))
            number = unsigned;
        else if (value is not JsonValue text
            || !text.TryGetValue(out string? digits)
            || digits.Length is 0 or > 16
            // The parser takes zero characters at the end as well.
            || !digits.All(char.IsAsciiHexDigit)
            || !ulong.TryParse(digits, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out number))
        {
            throw XahauTransactionException.Value(
                path, "The value has to be a whole number, or a text of at most 16 hex digits.");
        }
        return JsonValue.Create(number.ToString("X16", CultureInfo.InvariantCulture))!;
    }

    private static JsonValue Hex(JsonNode value, string path, int? length)
    {
        string text = Text(value, path);
        if (HexText.Bytes(text) is not byte[] bytes || (length is not null && bytes.Length != length))
        {
            throw XahauTransactionException.Value(
                path, length is null ? "The value has to be whole bytes in hex." : $"The value has to be {length} bytes in hex.");
        }
        return JsonValue.Create(Convert.ToHexString(bytes))!;
    }

    /// <param name="value">The address.</param>
    /// <param name="path">Its place.</param>
    /// <param name="field">The name of a field of the transaction itself, which may have a field for the tag; else null.</param>
    private JsonValue Account(JsonNode value, string path, string? field)
    {
        string address = Text(value, path);
        // Decoding takes time with the square of the length, and no address comes near this.
        if (address.Length > 64)
            throw XahauTransactionException.Value(path, "The value is not the address of an account.");
        if (address.StartsWith('r') && XrplCodec.IsValidClassicAddress(address))
            return JsonValue.Create(address)!;

        XrplAddressCodec.CodecAddress extended;
        try
        {
            extended = XrplAddressCodec.XAddressToClassicAddress(address);
        }
        catch (Exception e) when (e is AddressCodecException or FormatException)
        {
            // Without the cause, whose text may repeat the value.
            throw XahauTransactionException.Value(path, "The value is not the address of an account.");
        }

        // Decoding ignores four bytes that are zero in every address; one that has them would lose them here.
        if (XrplAddressCodec.ClassicAddressToXAddress(extended.ClassicAddress, extended.Tag, extended.Test) != address)
            throw XahauTransactionException.Value(path, "The value is not the address of an account.");
        if (_network is null)
            throw XahauTransactionException.Value(path, "The value is not a classic address.");
        if (extended.Test != _network.IsTest)
        {
            throw XahauTransactionException.At(
                XahauRefusalReason.OtherNetwork,
                path,
                $"The X-address is for {(extended.Test ? "a test network" : "a main network")}, the wallet for {_network}.");
        }

        if (field is not null && TagFields.ContainsKey(field))
            _tags.Add((field, extended.Tag));
        else if (extended.Tag is not null)
            throw XahauTransactionException.Value(path, "The X-address has a tag, and there is no field for one here.");
        return JsonValue.Create(extended.ClassicAddress)!;
    }

    private void ApplyTags(JsonObject result, IReadOnlyDictionary<string, XahauField> fields, string owner)
    {
        foreach ((string name, uint? tag) in _tags)
        {
            string tagField = TagFields[name];
            if (result[tagField] is JsonNode given)
            {
                // An X-address without a tag says that none is needed, so a tag beside it contradicts it too.
                if (tag is null || given.GetValue<long>() != tag)
                {
                    throw XahauTransactionException.Rule(
                        tagField, $"The X-address in {name} has {(tag is null ? "no tag" : "another tag")}.");
                }
            }
            else if (tag is uint value)
            {
                if (!fields.ContainsKey(tagField))
                    throw XahauTransactionException.Value(name, $"The X-address has a tag, and {owner} has no field for one.");
                result[tagField] = JsonValue.Create((long)value);
            }
        }
    }

    /// <summary>
    /// The limits are those of an open ledger (<c>Payment.cpp:315-326</c>, <c>telBAD_PATH_COUNT</c>), which is where a node
    /// puts what it is sent. An empty path has no place in the bytes (<c>STPathSet.cpp</c>).
    /// </summary>
    private JsonArray Paths(JsonNode value, string path)
    {
        JsonArray paths = Each(value, path, (steps, place) =>
        {
            JsonArray written = Each(steps, place, PathStep);
            return written.Count is > 0 and <= MaxSteps
                ? written
                : throw XahauTransactionException.Rule(place, $"A path has from 1 to {MaxSteps} steps.");
        });
        if (paths.Count > MaxPaths)
            throw XahauTransactionException.Rule(path, $"There are at most {MaxPaths} paths.");
        return paths;
    }

    /// <param name="value">The amount.</param>
    /// <param name="path">Its place.</param>
    /// <param name="takesMpt">Whether the table lets the field hold a multi-purpose token.</param>
    private JsonNode Amount(JsonNode value, string path, bool takesMpt)
    {
        if (value is JsonValue)
        {
            const string problem = "An amount of XAH is a text with the whole number of drops, and there are at most 100 billion XAH.";
            return JsonValue.Create(Refusing(
                path, problem, () => XahauAmount.Native(Digits(value, path, problem)).Value))!;
        }

        JsonObject members = Object(value, path);
        if (members.ContainsKey("mpt_issuance_id"))
            return MptAmount(members, path, takesMpt);

        RequireMembers(members, path, "currency", "issuer", "value");
        (string currency, string issuer) = Token(members, path);
        string place = TransactionInput.Join(path, "value");
        string number = Text(members["value"]!, place);
        LedgerNumber read = Refusing(
            place,
            "The value has to be a number with at most 16 digits in the range of a token, written as the node reads it.",
            () =>
            {
                if (_network is not null)
                    LedgerText.CheckNodeValue(number);
                return LedgerText.ParseIssued(number);
            });
        return new JsonObject { ["currency"] = currency, ["issuer"] = issuer, ["value"] = Number(read) };
    }

    private JsonObject MptAmount(JsonObject members, string path, bool takesMpt)
    {
        if (_isMainnet)
            throw XahauTransactionException.Value(path, "An amount cannot be of a multi-purpose token. " + Waits(MultiPurposeTokens));
        // STTx.cpp:615-655: "Amount can not be MPT."
        if (!takesMpt)
            throw XahauTransactionException.Value(path, "This field does not hold a multi-purpose token.");
        RequireMembers(members, path, "mpt_issuance_id", "value");
        return new JsonObject
        {
            ["mpt_issuance_id"] = Hex(members["mpt_issuance_id"]!, TransactionInput.Join(path, "mpt_issuance_id"), 24),
            ["value"] = Digits(members["value"]!, TransactionInput.Join(path, "value"), "The value has to be a text with a whole number.")
                .ToString(CultureInfo.InvariantCulture),
        };
    }

    /// <summary>
    /// A whole number as text, in its one spelling. <c>STAmount.cpp</c> reads "1e3" and "+5" too, and the codec does not take
    /// all of them.
    /// </summary>
    private static long Digits(JsonNode value, string path, string problem)
    {
        string text = Text(value, path);
        return long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long number)
            && number.ToString(CultureInfo.InvariantCulture) == text
                ? number
                : throw XahauTransactionException.Value(path, problem);
    }

    /// <summary>The currency in hex and the issuer of a token. A transaction cannot name XAH with an issuer.</summary>
    private (string Currency, string Issuer) Token(JsonObject members, string path)
    {
        string place = TransactionInput.Join(path, "currency");
        string currency = CurrencyBytes(Text(members["currency"]!, place), place);
        if (LedgerText.IsNativeCurrency(currency))
            throw XahauTransactionException.Value(place, "XAH is the native currency and has no issuer.");

        place = TransactionInput.Join(path, "issuer");
        string issuer = Account(members["issuer"]!, place, null).GetValue<string>();
        // Zero: STAmount.cpp:149-155. ACCOUNT_ONE: SetTrust.cpp:118; elsewhere the node takes it and finds no such issuer, so
        // this is stricter on purpose.
        Refusing(place, "This account issues nothing.", () =>
        {
            LedgerText.CheckCreatedIssuer(issuer);
            return issuer;
        });
        return (currency, issuer);
    }

    private string CurrencyBytes(string currency, string path)
        => Refusing(
            path,
            "The value is not a currency code that the node takes: three characters or 40 hex digits.",
            () => LedgerText.CreatedCurrencyBytes(Written(currency)));

    /// <summary>
    /// A currency code as somebody can give it. The codec writes some bytes as characters that the node does not read as text;
    /// in hex it takes them.
    /// </summary>
    private string Written(string currency) => _network is null ? LedgerText.CurrencyBytes(currency) : currency;

    /// <summary>
    /// The number without an exponent, however many zeros that takes. The codec reads the sign of an exponent by the rules of
    /// the current culture, and some cultures have another minus sign.
    /// </summary>
    private static string Number(LedgerNumber number)
    {
        if (number.Mantissa == 0)
            return "0";
        string digits = number.Mantissa.ToString(CultureInfo.InvariantCulture);
        if (number.Exponent >= 0)
        {
            digits += new string('0', number.Exponent);
        }
        else
        {
            digits = digits.PadLeft(1 - number.Exponent, '0');
            digits = digits.Insert(digits.Length + number.Exponent, ".");
        }
        return number.Negative ? "-" + digits : digits;
    }

    private JsonNode Issue(JsonNode value, string path)
    {
        JsonObject members = Object(value, path);
        // Only ClaimCurrency is an issue, and it is never one of a multi-purpose token (ClaimReward.cpp:75-81).
        if (members.ContainsKey("mpt_issuance_id"))
            throw XahauTransactionException.Value(path, "It cannot be a multi-purpose token.");
        if (members.Count == 1 && members["currency"] is JsonNode native
            && Text(native, TransactionInput.Join(path, "currency")) == LedgerText.NativeCode)
        {
            return new JsonObject { ["currency"] = LedgerText.NativeCode };
        }

        RequireMembers(members, path, "currency", "issuer");
        (string currency, string issuer) = Token(members, path);
        // Issue.cpp:114.
        if (LedgerText.IsNoCurrency(currency))
            throw XahauTransactionException.Value(TransactionInput.Join(path, "currency"), "The node takes no issue of this currency.");
        return new JsonObject { ["currency"] = currency, ["issuer"] = issuer };
    }

    private JsonNode Currency(JsonNode value, string path)
    {
        // "1" is what a node prints for 0x00..01.
        string bytes = CurrencyBytes(LedgerText.ReadableCurrency(Text(value, path)), path);
        return JsonValue.Create(LedgerText.IsNativeCurrency(bytes) ? LedgerText.NativeCode : bytes)!;
    }

    private JsonNode PathStep(JsonNode value, string path)
    {
        JsonObject members = Object(value, path);
        string? account = null;
        string? currency = null;
        string? issuer = null;
        long? type = null;
        foreach ((string name, JsonNode? member) in members)
        {
            string place = TransactionInput.Join(path, name);
            if (name == "account")
                account = Account(member!, place, null).GetValue<string>();
            else if (name == "currency")
                currency = Text(member!, place);
            else if (name == "issuer")
                issuer = Account(member!, place, null).GetValue<string>();
            else if (name == "type")
                type = Whole(member!, place, byte.MaxValue).GetValue<long>();
            else
                throw XahauTransactionException.Field(place, "A step of a path has no such member.");
        }

        const string problem =
            "A step goes through an account, or changes to a currency, an issuer or both, that a payment can use.";
        XahauPathStep step = Refusing(
            path, problem, () => XahauPathStep.Create(account, currency is null ? null : Written(currency), issuer));
        if (type is not null && type != step.Type)
            throw XahauTransactionException.Rule(path, "The type contradicts the members.");

        JsonObject result = new();
        if (account is not null)
            result["account"] = account;
        if (currency is not null)
        {
            string bytes = LedgerText.CurrencyBytes(currency);
            result["currency"] = LedgerText.IsNativeCurrency(bytes) ? LedgerText.NativeCode : bytes;
        }
        if (issuer is not null)
            result["issuer"] = issuer;
        return result;
    }

    private static void RequireMembers(JsonObject members, string path, params string[] names)
    {
        foreach ((string name, _) in members)
        {
            if (!names.Contains(name))
                throw XahauTransactionException.Field(TransactionInput.Join(path, name), "There is no such member here.");
        }
        foreach (string name in names)
        {
            if (!members.ContainsKey(name))
                throw XahauTransactionException.Field(TransactionInput.Join(path, name), "The member is missing.");
        }
    }

    /// <summary>
    /// Gives what a value type refuses the place it stands at. Its own message is left out, because it repeats the value.
    /// </summary>
    private static T Refusing<T>(string path, string problem, Func<T> make)
    {
        try
        {
            return make();
        }
        catch (ArgumentException)
        {
            throw XahauTransactionException.Value(path, problem);
        }
    }
}
