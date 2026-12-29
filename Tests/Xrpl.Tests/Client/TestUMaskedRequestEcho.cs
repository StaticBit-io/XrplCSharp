#nullable enable
using Microsoft.VisualStudio.TestTools.UnitTesting;

using System;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

using Xrpl.Client;
using Xrpl.Client.Exceptions;
using Xrpl.Models.Methods;
using Xrpl.Tests;

namespace XrplTests.Xrpl.ClientLib;

/// <summary>
/// rippled repeats the request beside an error, <c>admin_password</c> included. The texts that end up in logs have it masked.
/// </summary>
[TestClass]
public class TestUMaskedRequestEcho
{
    private const string Password = "hunter2-admin-password";

    private const string Warnings = "\"warning\":\"load\",\"warnings\":[{\"id\":2001,\"message\":\"busy\"}]";

    private static string Echo(string id) =>
        $"{{\"id\":\"{id}\",\"status\":\"error\",\"type\":\"response\",\"error\":\"actNotFound\",{Warnings},"
        + $"\"request\":{{\"command\":\"account_info\",\"admin_user\":\"op\",\"admin_password\":\"{Password}\",\"note\":\"admin_password stays a word\"}}}}";

    private static async Task<(XrplClient Client, Observed<string> Texts, Observed<string> Server)> ConnectedAsync(ScriptedNode node)
    {
        XrplClient client = new XrplClient(node.Url, new XrplClient.ClientOptions { AdminUser = "op", AdminPassword = Password });
        Observed<string> texts = new Observed<string>();
        Observed<string> server = new Observed<string>();
        client.OnWarning += (_, message) =>
        {
            texts.Add(message);
            return Task.CompletedTask;
        };
        client.OnServerWarning += (_, message) =>
        {
            server.Add(message);
            return Task.CompletedTask;
        };
        await client.Connect();
        return (client, texts, server);
    }

    private static void AssertMasked(string text)
    {
        Assert.DoesNotContain(Password, text);
        JsonElement request = JsonDocument.Parse(text).RootElement.GetProperty("request");
        Assert.AreEqual("<masked>", request.GetProperty("admin_password").GetString());
        // Nothing else of the text changes.
        Assert.AreEqual("op", request.GetProperty("admin_user").GetString());
        Assert.AreEqual("admin_password stays a word", request.GetProperty("note").GetString());
    }

    [TestMethod]
    public async Task TheWarningsOfAnErrorAnswerAndItsExceptionHaveNoPassword()
    {
        using ScriptedNode node = new ScriptedNode((session, request) =>
            request.Command == "account_info" ? session.SendAsync(Echo(request.Id)) : session.AnswerAsync(request));
        (XrplClient client, Observed<string> texts, Observed<string> server) = await ConnectedAsync(node);

        RippledException error = await Assert.ThrowsExactlyAsync<RippledException>(
            () => client.AccountInfo(new AccountInfoRequest("rHb9CJAWyB4rj91VRWn96DkukG4bwdtyTh")).Typed());

        AssertMasked(await texts.WaitAsync(_ => true));
        AssertMasked(await server.WaitAsync(_ => true));
        Assert.DoesNotContain(Password, error.ToString());
        // The text of the node itself is what it is documented to be.
        Assert.Contains(Password, error.Response.RawRequest.ToString());
        await client.Disconnect();
    }

    /// <summary>A node that cannot read a message answers with the whole text of it, in one string.</summary>
    [TestMethod]
    public void AStringThatQuotesThePasswordIsMasked()
    {
        string quoted = JsonSerializer.Serialize($"{{\"admin_password\":\"{Password}\"");
        byte[] frame = Encoding.UTF8.GetBytes($"{{\"error\":\"invalidParams\",\"request\":[{quoted}],\"note\":\"stays\"}}");

        string text = RequestEcho.Text(frame);

        Assert.AreEqual("{\"error\":\"invalidParams\",\"request\":[\"<masked>\"],\"note\":\"stays\"}", text);
    }

    /// <summary>What cannot be read cannot be masked, so none of it is shown.</summary>
    [TestMethod]
    public void AFrameThatCannotBeReadIsWithheld()
    {
        byte[] frame = Encoding.UTF8.GetBytes($"{{\"admin_password\":\"{Password}");

        string text = RequestEcho.Text(frame);

        Assert.DoesNotContain(Password, text);
        Assert.StartsWith("<withheld", text);
    }

    /// <summary>An answer that nobody waits for any more goes the way of a stream message.</summary>
    [TestMethod]
    public async Task TheWarningsOfAnErrorThatNobodyWaitsForHaveNoPassword()
    {
        using ScriptedNode node = new ScriptedNode((session, request) => session.AnswerAsync(request));
        (XrplClient client, Observed<string> texts, Observed<string> server) = await ConnectedAsync(node);

        await (await node.SessionAsync(0)).SendAsync(Echo("00000000-0000-0000-0000-000000000001"));

        AssertMasked(await texts.WaitAsync(_ => true));
        AssertMasked(await server.WaitAsync(_ => true));
        await client.Disconnect();
    }
}
