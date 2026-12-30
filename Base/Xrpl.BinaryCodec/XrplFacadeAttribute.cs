using System;

namespace Xrpl.BinaryCodec
{
    /// <summary>
    /// Marks a member that means the XRP Ledger because its signature has no <see cref="ProtocolDefinitions"/>.
    /// </summary>
    /// <remarks>
    /// Such members exist for callers outside this library only. Called from inside, one of them would encode a
    /// transaction of another network with XRPL codes and report nothing, so a test reads the IL of the assembly and
    /// fails when a member without this attribute uses one that has it. On a class it covers every member.
    /// </remarks>
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Constructor | AttributeTargets.Method, Inherited = false)]
    internal sealed class XrplFacadeAttribute : Attribute
    {
    }
}
