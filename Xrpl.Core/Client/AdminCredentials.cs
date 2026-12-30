namespace Xrpl.Client
{
    /// <summary>
    /// rippled's <c>admin_user</c>/<c>admin_password</c> port-stanza credentials. They are carried
    /// inside the JSON body of each request, which is the only mechanism rippled accepts for
    /// admin commands over ws/wss.
    /// </summary>
    public sealed record AdminCredentials(string User, string Password);
}
