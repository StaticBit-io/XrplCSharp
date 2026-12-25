using System;
using System.IO;
using System.Text.Json;

using Xahau.Client;

namespace Xahau.Examples.Wallet;

/// <summary>A transaction whose outcome is not known yet.</summary>
/// <param name="Pending">What <see cref="XahauSubmit.WaitForOutcome"/> needs.</param>
/// <param name="Blob">
/// The signed transaction. Submitting these very bytes again would be safe, another transaction for the same purpose would not.
/// This wallet does neither by itself.
/// </param>
/// <param name="What">What it does, for the person who reads the file.</param>
internal sealed record PendingRecord(XahauPendingTransaction Pending, string Blob, string What);

/// <summary>
/// One file per network and account. It is written before the transaction is sent, so that it is there also when the program
/// dies while it waits, and it is removed only when the outcome is certain. It holds no secret.
/// </summary>
internal sealed class PendingStore
{
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    internal PendingStore(string directory, XahauNetwork network, string account)
        => Path = System.IO.Path.GetFullPath(
            System.IO.Path.Combine(directory, $"xahau-wallet-{network.Id}-{account}.pending.json"));

    internal string Path { get; }

    internal bool Exists => File.Exists(Path);

    internal PendingRecord Read()
        => JsonSerializer.Deserialize<PendingRecord>(File.ReadAllText(Path))
            ?? throw new InvalidDataException($"{Path} holds no record.");

    /// <summary>Writes a new record. Fails when there is one, so that of two runs at the same time only one sends.</summary>
    internal void Create(PendingRecord record) => Write(record, replace: false);

    internal void Update(PendingRecord record) => Write(record, replace: true);

    internal FileStream? TryLock() => null;

    internal bool Remove(string hash)
    {
        File.Delete(Path);
        return true;
    }

    // Through a second file: a crash must not leave half a record.
    private void Write(PendingRecord record, bool replace)
    {
        string draft = $"{Path}.{Environment.ProcessId}.tmp";
        File.WriteAllText(draft, JsonSerializer.Serialize(record, Indented));
        File.Move(draft, Path, overwrite: replace);
    }
}
