using System;

namespace Xrpl.BinaryCodec
{
    /// <summary>
    /// Thrown when a field, a type, a result code or an object of one network is used with an object of another one, where
    /// its code means something else. The message names what was refused.
    /// </summary>
    public class ProtocolMismatchException : Exception
    {
        /// <summary>Creates the exception.</summary>
        /// <param name="message">What was refused and what its code means here.</param>
        public ProtocolMismatchException(string message) : base(message)
        {
        }
    }
}
