using Xahau.Protocol;
using Xahau.Quotes;

using Xrpl.Amounts;

namespace Xahau.Engine;

/// <summary>The result codes of the engine as Xahau names them.</summary>
internal static class EngineCodes
{
    private const string Internal = "tecINTERNAL";

    /// <summary>The result of an offer, with what made it <c>tecINTERNAL</c> when it is one.</summary>
    /// <exception cref="XahauQuoteUnsupportedException">The result is no forecast.</exception>
    internal static string Of(OfferCrossingResult result) => Of(result.EngineResult, result.FailedCheck);

    /// <summary>The result of a payment, as that of an offer.</summary>
    /// <exception cref="XahauQuoteUnsupportedException">The result is no forecast.</exception>
    internal static string Of(PaymentFlowResult result) => Of(result.EngineResult, result.FailedCheck);

    /// <summary>The name of a code of the engine on Xahau.</summary>
    /// <param name="code">The code, as the files that Xrpl and Xahau share give it.</param>
    /// <param name="check">Which check of the node made it <c>tecINTERNAL</c>.</param>
    /// <exception cref="XahauQuoteUnsupportedException">
    /// The code is <c>tecINTERNAL</c>, which says that something could not be computed or would not pass the node, or
    /// Xahau has no such code.
    /// </exception>
    internal static string Of(string code, LedgerCheck check = LedgerCheck.None)
    {
        string name = code switch
        {
            Internal => throw new XahauQuoteUnsupportedException(WhyInternal(check)),
            "tecNO_DST_INSUF_XRP" => "tecNO_DST_INSUF_NATIVE",
            "temBAD_SEND_XRP_LIMIT" => "temBAD_SEND_NATIVE_LIMIT",
            "temBAD_SEND_XRP_MAX" => "temBAD_SEND_NATIVE_MAX",
            "temBAD_SEND_XRP_NO_DIRECT" => "temBAD_SEND_NATIVE_NO_DIRECT",
            "temBAD_SEND_XRP_PARTIAL" => "temBAD_SEND_NATIVE_PARTIAL",
            "temBAD_SEND_XRP_PATHS" => "temBAD_SEND_NATIVE_PATHS",
            _ => code,
        };

        return XahauProtocol.Definitions.TryGetTransactionResult(name, out _)
            ? name
            : throw new XahauQuoteUnsupportedException($"This cannot be quoted: Xahau has no result {name}.");
    }

    private static string WhyInternal(LedgerCheck check) => check switch
    {
        LedgerCheck.LockedBalance =>
            $"This cannot be quoted ({Internal}): the transaction leaves less on a trust line than is locked on it. When "
            + "all that is free is sold or sent, sell slightly less.",
        LedgerCheck.FrozenFunds =>
            $"This cannot be quoted ({Internal}): the transaction moves frozen funds, which the node checks for after it.",
        _ => $"This cannot be quoted ({Internal}): something in it could not be computed.",
    };
}
