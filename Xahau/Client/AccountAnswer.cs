using System;
using System.Text.Json;

using Xahau.Models.Ledger;
using Xahau.Models.Methods;

namespace Xahau.Client;

/// <summary>
/// The answers to <c>account_info</c>. The <c>Sequence</c> of another account would make a payment that was applied look like one
/// that was not, so each answer has to name the account that was asked for.
/// </summary>
internal static class AccountAnswer
{
    /// <summary>The account of an answer.</summary>
    /// <param name="response">The answer.</param>
    /// <param name="account">The classic address that was asked for.</param>
    /// <exception cref="UnreadableResultException">The answer has no account, or another one.</exception>
    internal static AccountRootEntry Read(XahauResponse<AccountInfoResponse> response, string account)
        => response.Result.AccountData is AccountRootEntry root && string.Equals(root.Account, account, StringComparison.Ordinal)
            ? root
            : throw FeeEstimate.Missing(response, "account_info", "account_data.Account");

    /// <summary>
    /// Whether an error says that there is no such account. The node names the account beside it (<c>AccountInfo.cpp:473</c>).
    /// </summary>
    /// <param name="error">The error.</param>
    /// <param name="account">The classic address that was asked for.</param>
    /// <param name="mayBeUnnamed">Whether an error that names no account is enough. It is no proof.</param>
    internal static bool SaysMissing(XahauNodeException error, string account, bool mayBeUnnamed)
    {
        if (error.Error != "actNotFound")
            return false;
        JsonElement answer = error.Answer.ToJsonElement();
        return answer.ValueKind == JsonValueKind.Object && answer.TryGetProperty("account", out JsonElement named)
            ? named.ValueKind == JsonValueKind.String && named.ValueEquals(account)
            : mayBeUnnamed;
    }
}
