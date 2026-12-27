using Xahau.Models.Common;

namespace Xahau.Quotes;

/// <summary>
/// What the loaded part of a ledger gives, when not enough of it was loaded. It is <b>not</b> the result of the
/// transaction, which can be anything else.
/// </summary>
/// <param name="EngineResult">The code that the loaded part gives.</param>
/// <param name="Spent">What would leave the sender on the loaded part; null when that code is not <c>tesSUCCESS</c>.</param>
/// <param name="Received">What would arrive on the loaded part; null when that code is not <c>tesSUCCESS</c>.</param>
public sealed record XahauLoadedPart(string EngineResult, XahauAmount? Spent, XahauAmount? Received);
