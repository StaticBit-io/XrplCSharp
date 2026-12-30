#nullable enable
using System;

namespace Xrpl.Client.Exceptions
{
    /// <summary>
    /// The library refused to use the node it reached, for good: nothing is sent to it and the client
    /// does not reconnect.
    /// </summary>
    /// <remarks>
    /// Every caller who waited for the connection and every later one gets the same exception object,
    /// until <c>Connect()</c> or <c>ChangeServer</c> is called. Trying the same server again changes
    /// nothing; another server may.
    /// </remarks>
    public class SessionRejectedException : NotConnectedException
    {
        /// <summary>Creates the exception, with the failure that caused it if there is one.</summary>
        public SessionRejectedException(string message, Exception? innerException = null) : base(message, innerException)
        {
        }
    }
}
