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

    /// <exception cref="InvalidDataException">The file holds no whole record.</exception>
    internal PendingRecord Read()
    {
        PendingRecord? record = null;
        Exception? problem = null;
        try
        {
            record = JsonSerializer.Deserialize<PendingRecord>(File.ReadAllText(Path));
        }
        catch (JsonException error)
        {
            problem = error;
        }
        return record is { Pending: { Hash.Length: 64, Account: not null } }
            ? record
            : throw new InvalidDataException(
                $"{Path} is damaged. A transaction may have been sent: look at the account with 'history', and remove the file "
                + "only when you know what became of it.",
                problem);
    }

    /// <summary>Keeps other processes of the wallet away from the record until the result is disposed.</summary>
    /// <returns><c>null</c> when another one has it.</returns>
    internal FileStream? TryLock()
    {
        try
        {
            // The file stays: removing it would let two processes each lock a file of their own.
            return new FileStream($"{Path}.lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException)
        {
            return null;
        }
    }

    /// <summary>Writes a new record. Fails when there is one.</summary>
    internal void Create(PendingRecord record) => Write(record, replace: false);

    /// <exception cref="InvalidDataException">The record on the disk is of another transaction.</exception>
    internal void Update(PendingRecord record)
    {
        if (Exists && Read().Pending.Hash != record.Pending.Hash)
            throw new InvalidDataException($"{Path} holds another transaction and is left as it is.");
        Write(record, replace: true);
    }

    /// <returns><c>false</c> when the record is of another transaction: it stays.</returns>
    internal bool Remove(string hash)
    {
        if (Exists && Read().Pending.Hash != hash)
            return false;
        File.Delete(Path);
        return true;
    }

    // Through a second file that is on the disk before it gets the name: neither a crash nor a loss of power leaves half a record.
    private void Write(PendingRecord record, bool replace)
    {
        string draft = $"{Path}.{Environment.ProcessId}.tmp";
        try
        {
            using (FileStream file = new(draft, FileMode.Create, FileAccess.Write))
            {
                file.Write(JsonSerializer.SerializeToUtf8Bytes(record, Indented));
                file.Flush(flushToDisk: true);
            }
            File.Move(draft, Path, overwrite: replace);
        }
        finally
        {
            File.Delete(draft);
        }
    }
}
