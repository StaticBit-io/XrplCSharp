using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

using Xahau.Client;
using Xahau.Json;
using Xahau.Models.Methods;
using Xahau.Models.Transactions;

namespace Xahau.Examples.Explorer;

/// <summary>Reads the ledgers one after another in strict mode.</summary>
internal sealed class Explorer
{
    private readonly Options _options;
    private readonly NodeReader _node;
    private readonly Findings _findings;
    private readonly Summary _summary;
    private readonly BinaryCheck _binary;

    // Strict mode: the options report every member that the classes do not have. The client reads with the lenient
    // ones, so it is asked for the result as raw JSON, which is then read here.
    private readonly List<string> _reports = new();
    private readonly JsonSerializerOptions _strict;

    internal Explorer(Options options, IXahauClient client)
    {
        _options = options;
        _node = new NodeReader(client, options.Delay);
        _findings = new Findings();
        _summary = new Summary(options.Quiet, _findings);
        _binary = new BinaryCheck(_findings);
        _strict = XahauJsonOptions.CreateStrict(_reports);
    }

    internal bool HasFindings => _findings.Any;

    internal async Task RunAsync(CancellationToken cancellationToken)
    {
        bool interrupted = false;
        try
        {
            (uint from, uint step, uint last) = await PlanAsync(cancellationToken);
            for (uint i = 0; i < _options.Count; i++)
            {
                ulong index = from + (ulong)i * step;
                if (index > last)
                {
                    Console.WriteLine($"Ledger {index} is not validated yet: stopping.");
                    break;
                }
                await ReadAsync((uint)index, step, cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            interrupted = true;
        }
        finally
        {
            _summary.Print(_options, _node, _binary, interrupted);
        }
    }

    /// <summary>Which ledgers to read, and the newest there is.</summary>
    private async Task<(uint From, uint Step, uint Last)> PlanAsync(CancellationToken cancellationToken)
    {
        XahauRawJson? answer = await _node.ReadAsync(new ServerInfoRequest(), cancellationToken);
        _reports.Clear();
        ServerInfoResponse server = JsonSerializer.Deserialize<ServerInfoResponse>(answer!.Value.Utf8.Span, _strict)!;
        _findings.AddStrict(_reports, "server_info", answer.Value.ToJsonElement());

        // Such as "32570-28061690", or several ranges with commas between them.
        string complete = server.Info?.CompleteLedgers ?? "";
        uint[] bounds = complete.Split(new[] { ',', '-' }, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(text => uint.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out uint index) ? index : 0)
            .Where(index => index > 0)
            .ToArray();
        if (bounds.Length == 0)
            throw new InvalidOperationException($"The node has no history: complete_ledgers is '{complete}'.");
        uint first = bounds.Min();
        uint last = bounds.Max();
        Console.WriteLine($"{_options.Server}, network {_options.Network}, complete ledgers {complete}");

        uint count = _options.Count;
        if (_options.Spread)
            return (first, count == 1 ? 1 : Math.Max(1, (last - first) / (count - 1)), last);
        ulong span = (ulong)(count - 1) * _options.Step;
        uint from = _options.From ?? (span < last - first ? last - (uint)span : first);
        return (from, _options.Step, last);
    }

    private async Task ReadAsync(uint index, uint step, CancellationToken cancellationToken)
    {
        try
        {
            if (await FetchAsync(index, binary: false, cancellationToken) is not { } json
                || json.Ledger.Ledger is not { } header)
            {
                _summary.Gap(index, step);
                return;
            }
            if (json.Ledger.Validated != true)
                _findings.Add("not validated", "validated", $"ledger {index}");
            IReadOnlyList<XahauTransactionResponse> transactions = header.Transactions ?? [];
            IReadOnlyList<XahauTransactionResponse> shown = transactions;

            if (_options.Binary)
            {
                if (await FetchAsync(index, binary: true, cancellationToken) is not { } bytes)
                {
                    _findings.Add("JSON and bytes", "ledger", $"ledger {index}: there as JSON and not as bytes");
                }
                else
                {
                    // What --binary prints is what was read from the bytes.
                    shown = bytes.Ledger.Ledger?.Transactions ?? [];
                    _binary.Compare(index, json.Answer, transactions, bytes.Answer, shown);
                }
            }

            _summary.Ledger(index, header, json.Ledger.LedgerHash ?? header.LedgerHash ?? "(no hash)");
            foreach (XahauTransactionResponse transaction in shown.OrderBy(t => t.Meta?.TransactionIndex))
                _summary.Transaction(index, transaction);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            // One ledger that cannot be read must not hide what is in the others.
            Console.Error.WriteLine($"ledger {index}: {error}");
            _findings.Add("exception", error.GetType().Name, $"ledger {index}: {error.Message}");
        }
    }

    private async Task<(LedgerResponse Ledger, JsonElement Answer)?> FetchAsync(
        uint index, bool binary, CancellationToken cancellationToken)
    {
        LedgerRequest request = new()
        {
            Ledger = XahauLedgerSpecifier.Index(index),
            Transactions = true,
            Expand = true,
            Binary = binary,
        };
        if (await _node.ReadAsync(request, cancellationToken) is not { } raw)
            return null;

        _reports.Clear();
        LedgerResponse ledger = JsonSerializer.Deserialize<LedgerResponse>(raw.Utf8.Span, _strict)!;
        JsonElement answer = raw.ToJsonElement();
        _findings.AddStrict(_reports, binary ? $"ledger {index} (binary)" : $"ledger {index}", answer);
        return (ledger, answer);
    }
}
