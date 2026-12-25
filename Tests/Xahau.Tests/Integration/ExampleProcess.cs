using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Xahau.Tests.Integration
{
    /// <summary>
    /// An example program run as a process of its own, as a developer runs it. What it prints goes into the file that
    /// <c>XAHAU_EXAMPLES_LOG</c> names too, which the CI job shows.
    /// </summary>
    internal sealed class ExampleProcess : IDisposable
    {
        private static readonly TimeSpan Limit = TimeSpan.FromMinutes(2);
        private static readonly object LogLock = new();

        private readonly Process _process;
        private readonly StringBuilder _output = new();
        private readonly string _command;
        private readonly string? _seed;

        private ExampleProcess(string example, string? seed, string[] arguments, Action<ProcessStartInfo>? configure = null)
        {
            // One test gives a seed as an argument, to see it refused.
            _command = $"{example} {string.Join(' ', arguments.Select(a => a.Length > 25 && a[0] == 's' ? "<seed>" : a))}";
            _seed = seed;
            ProcessStartInfo start = new("dotnet")
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, $"Xahau.Examples.{example}.dll"));
            foreach (string argument in arguments)
                start.ArgumentList.Add(argument);
            start.Environment["XAHAU_SEED"] = seed ?? string.Empty;
            configure?.Invoke(start);
            _process = new Process { StartInfo = start };
            _process.OutputDataReceived += (_, line) => Append(line.Data);
            _process.ErrorDataReceived += (_, line) => Append(line.Data);
            _process.Start();
            _process.BeginOutputReadLine();
            _process.BeginErrorReadLine();
        }

        internal string Output
        {
            get
            {
                lock (_output)
                    return _output.ToString();
            }
        }

        /// <param name="example">Wallet or Bot.</param>
        /// <param name="seed">What <c>XAHAU_SEED</c> holds; null for nothing.</param>
        /// <param name="arguments">Its command line.</param>
        internal static ExampleProcess Start(string example, string? seed, params string[] arguments)
            => new(example, seed, arguments);

        /// <summary>The same in a folder of its own, with another place for what programs keep for their user.</summary>
        internal static ExampleProcess StartIn(string folder, string data, string example, string? seed, params string[] arguments)
            => new(example, seed, arguments, start =>
            {
                start.WorkingDirectory = folder;
                // Where LocalApplicationData is on Linux. Windows asks the system and not the environment.
                start.Environment["XDG_DATA_HOME"] = data;
            });

        /// <summary>Runs to the end and compares the exit code.</summary>
        internal static async Task<string> RunAsync(string example, string? seed, int exit, string? input, params string[] arguments)
        {
            using ExampleProcess process = Start(example, seed, arguments);
            if (input is not null)
                await process.AnswerAsync(input);
            else
                process._process.StandardInput.Close();
            await process.EndAsync(exit);
            return process.Output;
        }

        /// <summary>Types a line, such as the answer to a question.</summary>
        internal async Task AnswerAsync(string line)
        {
            try
            {
                await _process.StandardInput.WriteLineAsync(line);
                _process.StandardInput.Close();
            }
            catch (IOException)
            {
                // It has ended without reading.
            }
        }

        internal async Task EndAsync(int exit)
        {
            using CancellationTokenSource limit = new(Limit);
            try
            {
                // It also waits until both pipes are read to their ends.
                await _process.WaitForExitAsync(limit.Token);
            }
            catch (OperationCanceledException)
            {
                Assert.Fail($"{_command} did not end:\n{Output}");
            }
            Assert.AreEqual(exit, _process.ExitCode, $"{_command}:\n{Output}");
        }

        internal async Task WaitForAsync(string text)
        {
            DateTimeOffset deadline = DateTimeOffset.UtcNow + Limit;
            while (!Output.Contains(text, StringComparison.Ordinal))
            {
                Assert.IsFalse(_process.HasExited, $"{_command} ended before it said '{text}':\n{Output}");
                Assert.IsTrue(DateTimeOffset.UtcNow < deadline, $"{_command} did not say '{text}':\n{Output}");
                await Task.Delay(100);
            }
        }

        /// <summary>Ends the process at once, as a crash does.</summary>
        internal void Kill()
        {
            _process.Kill(entireProcessTree: true);
            _process.WaitForExit();
        }

        /// <summary>Ctrl+C where a signal can be sent; on Windows the process is ended, and nothing is asserted.</summary>
        internal async Task InterruptAsync()
        {
            if (OperatingSystem.IsWindows())
            {
                Kill();
                return;
            }
            using Process signal = Process.Start("kill", ["-INT", _process.Id.ToString()]);
            await signal.WaitForExitAsync();
            await EndAsync(0);
            StringAssert.Contains(Output, "stopped");
        }

        public void Dispose()
        {
            if (!_process.HasExited)
                Kill();
            _process.Dispose();
            if (_seed is not null)
                Assert.IsFalse(Output.Contains(_seed, StringComparison.Ordinal), $"{_command} printed its seed.");
            if (Environment.GetEnvironmentVariable("XAHAU_EXAMPLES_LOG") is { Length: > 0 } log)
            {
                lock (LogLock)
                    File.AppendAllText(log, $"$ {_command}\n{Output}\n");
            }
        }

        private void Append(string? line)
        {
            if (line is null)
                return;
            lock (_output)
                _output.AppendLine(line);
        }
    }

    /// <summary>Stands between a program and the node, so that a test can take the connection away.</summary>
    internal sealed class CuttableProxy : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly List<TcpClient> _open = new();
        private readonly Uri _target;
        private bool _cut;

        internal CuttableProxy(Uri target)
        {
            _target = target;
            _listener.Start();
            Url = $"ws://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}";
            _ = AcceptAsync();
        }

        internal string Url { get; }

        /// <summary>Closes every connection and refuses new ones.</summary>
        internal void Cut()
        {
            lock (_open)
            {
                _cut = true;
                _open.ForEach(connection => connection.Dispose());
                _open.Clear();
            }
        }

        internal void Restore()
        {
            lock (_open)
                _cut = false;
        }

        public void Dispose()
        {
            _listener.Stop();
            Cut();
        }

        private async Task AcceptAsync()
        {
            try
            {
                while (true)
                    _ = ForwardAsync(await _listener.AcceptTcpClientAsync());
            }
            catch (Exception e) when (e is SocketException or ObjectDisposedException)
            {
                // The listener is stopped.
            }
        }

        private async Task ForwardAsync(TcpClient client)
        {
            TcpClient node = new();
            try
            {
                await node.ConnectAsync(_target.Host, _target.Port);
                lock (_open)
                {
                    if (_cut)
                        return;
                    _open.AddRange([client, node]);
                }
                await Task.WhenAny(
                    client.GetStream().CopyToAsync(node.GetStream()), node.GetStream().CopyToAsync(client.GetStream()));
            }
            catch (Exception e) when (e is SocketException or IOException or ObjectDisposedException or InvalidOperationException)
            {
                // A connection that was cut.
            }
            finally
            {
                client.Dispose();
                node.Dispose();
            }
        }
    }
}
