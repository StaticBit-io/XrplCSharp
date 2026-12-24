namespace Xrpl.BinaryCodec.Enums
{
    /// <summary>
    /// Maps a Delegate permission between the name rippled reports and the number it serializes.
    /// </summary>
    /// <remarks>
    /// A permission is either a granular one - <see cref="GranularPermission"/>, values above
    /// <see cref="ushort.MaxValue"/> - or a transaction type, whose permission value is the
    /// transaction type code plus one. rippled's <c>STUInt32::getJson</c> emits the name whenever
    /// it can resolve one and the number otherwise, and its parser accepts both forms, so the
    /// codec has to understand both as well.
    /// <para>
    /// The equivalent in xrpl.js is the <c>delegatablePermissions</c> lookup that
    /// <c>XrplDefinitionsBase</c> associates with the PermissionValue field.
    /// </para>
    /// <para>These are the names of the XRP Ledger.</para>
    /// </remarks>
    [XrplFacade]
    public static class DelegatablePermissions
    {
        /// <summary>
        /// The value rippled treats as no permission at all, and therefore the one a name this
        /// version cannot map is reported as.
        /// </summary>
        public const uint UnknownPermissionValue = 0;

        /// <summary>
        /// Maps a permission name to its numeric value.
        /// </summary>
        /// <param name="name">A granular permission name or a transaction type name.</param>
        /// <param name="value">The numeric value, when the name is known to this version.</param>
        /// <returns>True when the name was mapped.</returns>
        public static bool TryGetValue(string name, out uint value)
            => ProtocolDefinitions.Xrpl.Permissions.TryGetValue(name, out value);

        /// <summary>
        /// Maps a numeric permission value back to the name rippled uses for it.
        /// </summary>
        /// <param name="value">The numeric permission value.</param>
        /// <param name="name">The permission name, when the value is known to this version.</param>
        /// <returns>True when the value was mapped.</returns>
        public static bool TryGetName(uint value, out string name)
            => ProtocolDefinitions.Xrpl.Permissions.TryGetName(value, out name);

        /// <summary>
        /// Reads a PermissionValue token in either of the forms rippled accepts: a name, a number,
        /// or a number written as a string.
        /// </summary>
        /// <param name="token">The token as it appears in JSON.</param>
        /// <param name="value">The numeric value the token denotes.</param>
        /// <returns>False when the token is a name this version cannot map.</returns>
        public static bool TryParse(string token, out uint value)
            => ProtocolDefinitions.Xrpl.Permissions.TryParse(token, out value);
    }
}
