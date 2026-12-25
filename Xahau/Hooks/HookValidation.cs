using System;
using System.Threading;
using System.Threading.Tasks;

using Xahau.Client;
using Xahau.Models.Methods;

namespace Xahau.Hooks;

/// <summary>Checking the code of a hook before it is sent.</summary>
public static class HookValidation
{
    /// <summary>
    /// Asks the node whether it would take the code in a <c>SetHook</c> (<c>hook_validate</c>): the check of guards and
    /// imports and that of the virtual machine. The library has no such check of its own, and a <c>SetHook</c> with bad code
    /// costs no fee but only says <c>temMALFORMED</c>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Only a node that is configured for it has the method; public servers answer <c>notSupported</c>. Use a node of your
    /// own. The answer is that node's, under the rules of its open ledger.
    /// </para>
    /// <para>A valid module can still refuse every transaction: try it on the test network.</para>
    /// </remarks>
    /// <param name="client">The client.</param>
    /// <param name="code">The WebAssembly module.</param>
    /// <param name="cancellationToken">Cancels the request.</param>
    /// <returns>The node's answer; see <see cref="HookValidateResponse.Valid"/> and <see cref="HookValidateResponse.Log"/>.</returns>
    /// <exception cref="ArgumentNullException">An argument is <c>null</c>.</exception>
    /// <exception cref="XahauNodeException">The node refused the request.</exception>
    public static async Task<HookValidateResponse> ValidateHookAsync(
        this IXahauClient client, byte[] code, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(code);
        XahauResponse<HookValidateResponse> answer = await client.Request<HookValidateResponse>(
            new HookValidateRequest { Code = Convert.ToHexString(code) }, cancellationToken).ConfigureAwait(false);
        return answer.Result;
    }
}
