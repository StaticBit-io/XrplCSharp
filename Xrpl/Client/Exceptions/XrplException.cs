using System;
using System.Text.RegularExpressions;

using Xrpl.Models.Subscriptions;

namespace Xrpl.Client.Exceptions
{
    public class RippleException : Exception
    {
        public RippleException() { }

        public RippleException(string message) : base(message) { }
        public RippleException(string message, Exception? InnerException) : base(message, InnerException) { }
    }

    /// <summary>
    /// Exception thrown when rippled responds with an Exception.
    /// </summary>
    public class RippledException : XrplException
    {
        public ErrorResponse Response { get; }

        public RippledException(string message, ErrorResponse response) : base(message)
        {
            Response = response;
        }
    }

    public static class RippledErrorParser
    {
        private static readonly Regex RippledLineRegex =
            new(@"^RippledError:\s*(?<msg>[^\r\n]+)",
                RegexOptions.Multiline | RegexOptions.Compiled);

        public static string? TryExtractRippledError(string errorMessage)
        {
            if (string.IsNullOrWhiteSpace(errorMessage))
                return null;

            var m = RippledLineRegex.Match(errorMessage);
            return m.Success ? m.Groups["msg"].Value.Trim() : errorMessage;
        }
    }

    /// <summary>
    /// Exception thrown when xrpl.js cannot specify Exception type.
    /// </summary>
    public class UnexpectedException : XrplException { }
    /// <summary>
    /// Exception thrown when rippled is not initialized.
    /// </summary>
    public class RippledNotInitializedException : XrplException { }
    /// <summary>
    /// Exception thrown when a client cannot generate a wallet from the testnet/devnet
    /// faucets, or when the client cannot infer the faucet URL(i.e.when the Client
    /// is connected to mainnet).
    /// </summary>
    public class XRPLFaucetException : XrplException
    {
        public XRPLFaucetException(string message = null) : base(message)
        {
        }

        /// <summary>
        /// Keeps the failure that caused this one. A faucet call fails through the network, the
        /// JSON or the node, and without the cause the caller is left with a sentence.
        /// </summary>
        public XRPLFaucetException(string message, Exception? InnerException) : base(message, InnerException)
        {
        }
    }
    /// <summary>
    /// Exception thrown when xrpl.js cannot retrieve a transaction, ledger, account, etc.
    /// From rippled.
    /// </summary>
    public class NotFoundException : XrplException
    {
        public NotFoundException(string message = "Not Found") : base(message) { }
    }
}