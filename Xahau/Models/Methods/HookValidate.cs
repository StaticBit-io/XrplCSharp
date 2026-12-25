using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Xahau.Models.Methods;

/// <summary>
/// <c>hook_validate</c>: checks the code of a hook as <c>SetHook</c> would, without installing it. The answer is a
/// <see cref="HookValidateResponse"/>.
/// </summary>
/// <remarks>
/// <para>
/// A node has this method only if it is configured to: by default a standalone one has it and any other answers
/// <c>notSupported</c>. The code is checked under the rules of the open ledger of that node.
/// </para>
/// <para>Code that is empty, of an odd number of digits, not hex or larger than a hook may be is an error.</para>
/// </remarks>
public sealed class HookValidateRequest : XahauApiRequest
{
    /// <summary>Creates the request.</summary>
    public HookValidateRequest()
        : base("hook_validate")
    {
    }

    /// <summary>The WebAssembly module in hex.</summary>
    [JsonPropertyName("code")]
    public string? Code { get; set; }
}

/// <summary>The answer to <c>hook_validate</c>.</summary>
public sealed class HookValidateResponse
{
    /// <summary>
    /// Whether the code passed both checks: that of its guards and imports, and that of the virtual machine.
    /// </summary>
    [JsonPropertyName("valid")]
    public bool? Valid { get; init; }

    /// <summary>
    /// The most instructions that the guards let the hook execute; <c>null</c> when the check of the guards failed.
    /// </summary>
    [JsonPropertyName("instruction_count_hook")]
    [JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)]
    public ulong? InstructionCountHook { get; init; }

    /// <summary>The same for the callback; 0 when there is none.</summary>
    [JsonPropertyName("instruction_count_cbak")]
    [JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)]
    public ulong? InstructionCountCallback { get; init; }

    /// <summary>Why the virtual machine refused code that passed the check of the guards.</summary>
    [JsonPropertyName("vm_error")]
    public string? VmError { get; init; }

    /// <summary>The lines of the check, in their order; they say what is wrong with code that fails.</summary>
    [JsonPropertyName("log")]
    public IReadOnlyList<string>? Log { get; init; }
}
