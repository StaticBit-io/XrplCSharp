using System;

namespace Xrpl.BinaryCodec
{
    /// <summary>
    /// Thrown when a definitions file cannot be turned into protocol tables. The message names the entry that was refused.
    /// </summary>
    public class ProtocolDefinitionsException : Exception
    {
        /// <summary>Creates the exception.</summary>
        /// <param name="message">What is wrong and in which entry.</param>
        public ProtocolDefinitionsException(string message) : base(message)
        {
        }

        /// <summary>Creates the exception.</summary>
        /// <param name="message">What is wrong and in which entry.</param>
        /// <param name="innerException">The error that stopped the reading.</param>
        public ProtocolDefinitionsException(string message, Exception innerException) : base(message, innerException)
        {
        }
    }
}
