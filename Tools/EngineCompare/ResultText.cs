using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

using Xrpl.Amounts;
using Xrpl.BinaryCodec.Numbers;
using Xrpl.Models.Common;

using static Xrpl.Models.Common.Common;

namespace EngineCompare;

/// <summary>
/// A result as named fields. Every public property of it is written, the whole of
/// <c>SnapshotAfter</c> included. A field is left out when it holds what an absent one means: null, and
/// false or a zero number of a property that cannot be null. An empty text, an empty list (its count)
/// and a nullable zero are written, so that they are told apart from null. Elements of a list are named by what identifies them,
/// so that one entry more or less does not rename all that follow; the order is a field of its own.
/// </summary>
internal static class ResultText
{
    private static readonly ConcurrentDictionary<Type, PropertyInfo[]> Properties = new ConcurrentDictionary<Type, PropertyInfo[]>();

    /// <summary>The fields of <paramref name="value"/>, each as <c>path=text</c>.</summary>
    internal static void Write(string path, object value, DexSnapshot evaluated, List<string> fields)
    {
        switch (value)
        {
            case null:
                return;
            case bool flag:
                if (flag)
                    Add(fields, path, "true");
                return;
            case string text:
                Add(fields, path, text);
                return;
            case XrplAmount amount:
                Add(fields, path, Amount(amount));
                return;
            case XrplQuality quality:
                Add(fields, path, quality.Value.ToString("X16", CultureInfo.InvariantCulture));
                return;
            case XrplNumber number:
                Add(fields, path, Number(number));
                return;
            case IssuedCurrency asset:
                Add(fields, path, Asset(asset));
                return;
            case Enum named:
                Add(fields, path, named.ToString());
                return;
            case IFormattable formattable:
                string formatted = formattable.ToString(null, CultureInfo.InvariantCulture);
                if (formatted != "0")
                    Add(fields, path, formatted);
                return;
            case IEnumerable items:
                WriteList(path, items, evaluated, fields);
                return;
        }

        foreach (PropertyInfo property in PropertiesOf(value.GetType()))
        {
            string name = path.Length == 0 ? property.Name : path + "." + property.Name;
            object item;
            try
            {
                item = property.GetValue(value);
            }
            catch (TargetInvocationException error)
            {
                Add(fields, name, "throws " + Thrown(error.InnerException!));
                continue;
            }

            // A nullable false or zero is not the absence of a value.
            if (item != null && Nullable.GetUnderlyingType(property.PropertyType) != null)
            {
                if (item is bool present)
                {
                    Add(fields, name, present ? "true" : "false");
                    continue;
                }

                if (item is IFormattable number && number.ToString(null, CultureInfo.InvariantCulture) == "0")
                {
                    Add(fields, name, "0");
                    continue;
                }
            }

            if (item is DexSnapshot after)
            {
                // Without a snapshot to compare with, the result alone is wanted.
                if (evaluated == null)
                    continue;
                if (ReferenceEquals(after, evaluated))
                {
                    Add(fields, name, "the evaluated snapshot");
                    continue;
                }
            }

            Write(name, item, evaluated, fields);
        }
    }

    /// <summary>An exception as its type, with the parameter an <see cref="ArgumentException"/> names.</summary>
    internal static string Thrown(Exception error) =>
        error is ArgumentException { ParamName: { } parameter } ? error.GetType().FullName + " (" + parameter + ")" : error.GetType().FullName;

    /// <summary>Sign, mantissa and exponent, with the asset.</summary>
    internal static string Amount(XrplAmount amount) =>
        (amount.Asset == null ? "rate" : Asset(amount.Asset)) + " " + (amount.IsNegative && amount.IsZero ? "-" : "") + Number(amount.Value);

    internal static string Asset(IssuedCurrency asset) =>
        !string.IsNullOrEmpty(asset.MptIssuanceId) ? "mpt:" + asset.MptIssuanceId
        : string.IsNullOrEmpty(asset.Issuer) ? asset.Currency
        : asset.Currency + "/" + asset.Issuer;

    private static string Number(XrplNumber number) =>
        number.Mantissa.ToString(CultureInfo.InvariantCulture) + "e" + number.Exponent.ToString(CultureInfo.InvariantCulture);

    private static void Add(List<string> fields, string path, string text) => fields.Add(path + "=" + text);

    private static PropertyInfo[] PropertiesOf(Type type) => Properties.GetOrAdd(type, t => t
        .GetProperties(BindingFlags.Public | BindingFlags.Instance)
        .Where(p => p.GetIndexParameters().Length == 0)
        .OrderBy(p => p.Name, StringComparer.Ordinal)
        .ToArray());

    private static void WriteList(string path, IEnumerable items, DexSnapshot evaluated, List<string> fields)
    {
        List<string> keys = new List<string>();
        Dictionary<string, int> seen = new Dictionary<string, int>(StringComparer.Ordinal);
        bool named = false;
        int index = 0;
        foreach (object item in items)
        {
            string key = Key(item);
            named |= key != null;
            key ??= index.ToString(CultureInfo.InvariantCulture);
            if (seen.TryGetValue(key, out int count))
            {
                seen[key] = count + 1;
                key += "~" + (count + 1).ToString(CultureInfo.InvariantCulture);
            }
            else
            {
                seen[key] = 1;
            }

            keys.Add(key);
            Write(path + "[" + key + "]", item, evaluated, fields);
            index++;
        }

        Add(fields, path + ".count", keys.Count.ToString(CultureInfo.InvariantCulture));
        if (named && keys.Count > 1)
            Add(fields, path + ".order", Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join(",", keys))), 0, 8));
    }

    private static string Key(object item) => item switch
    {
        OfferChange offer => offer.Index,
        DexOffer offer => offer.Index,
        DexAccount account => account.Address,
        DexTrustLine line => line.Account + "~" + Asset(line.Balance.Asset),
        BalanceChange change => change.Account + "~" + Asset(change.Change.Asset),
        TrustLineChange line => line.Account + "~" + line.Peer + "~" + line.Currency,
        DexMptHolding holding => holding.Account + "~" + holding.MptIssuanceId,
        DexMptIssuance issuance => issuance.MptIssuanceId,
        MpTokenChange token => token.Account + "~" + token.MptIssuanceId,
        AmmPoolChange pool => pool.Account,
        DexAmmPool pool => pool.Account,
        _ => null,
    };
}
