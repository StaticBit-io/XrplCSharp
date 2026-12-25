using System;
using System.IO;
using System.Text.Json;

using Xahau.Client;

namespace Xahau.Examples.Wallet;

/// <summary>A transaction whose outcome is not known yet.</summary>
/// <param name="Pending">What <see cref="XahauSubmit.WaitForOutcome"/> needs, as the library gave it before it sent anything.</param>
/// <param name="What">What it does, for the person who reads the file.</param>
internal sealed record PendingRecord(XahauPendingTransaction Pending, string What);

/// <summary>
/// One file per network and account. It is written before the transaction is sent, so that it is there also when the program
/// dies while it waits, and it is removed only when the outcome is certain. It holds no secret.
/// </summary>
internal sealed class PendingStore
{
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    private readonly string _directory;
    private readonly XahauNetwork _network;
    private readonly string _account;

    internal PendingStore(string directory, XahauNetwork network, string account)
    {
        (_directory, _network, _account) = (directory, network, account);
        Path = System.IO.Path.GetFullPath(
            System.IO.Path.Combine(directory, $"xahau-wallet-{network.Id}-{account}.pending.json"));
    }

    internal string Path { get; }

    internal bool Exists => File.Exists(Path);

    /// <summary>
    /// The hash of the record that this process has written, which it does the moment before the transaction is sent; <c>null</c> for
    /// none.
    /// </summary>
    internal string? Created { get; private set; }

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
    internal FileStream Lock() => Cli.Lock(_directory, _network, _account);

    /// <summary>Writes a new record. Fails when there is one.</summary>
    internal void Create(PendingRecord record)
    {
        Write(record, replace: false);
        Created = record.Pending.Hash;
    }

    /// <summary>Removes the record that this process has written: its transaction was not submitted.</summary>
    internal void RemoveCreated()
    {
        if (Created is not null)
            Remove(Created);
        Created = null;
    }

    /// <exception cref="InvalidDataException">The record on the disk is of another transaction.</exception>
    internal void Update(XahauPendingTransaction pending)
    {
        PendingRecord record = Read();
        if (record.Pending.Hash != pending.Hash)
            throw new InvalidDataException($"{Path} holds another transaction and is left as it is.");
        Write(record with { Pending = pending }, replace: true);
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
