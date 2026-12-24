using Microsoft.VisualStudio.TestTools.UnitTesting;

using System;
using System.Text;
using System.Text.Json;

using Xrpl.Client.Exceptions;
using Xrpl.Core;

namespace Xrpl.Tests.ClientLib
{
    /// <summary>
    /// The default reader of the transport. <c>RequestManager</c> overrides it, so nothing else in
    /// this library runs it.
    /// </summary>
    [TestClass]
    public class TestUResponseEnvelope
    {
        private const string Id = "0b9a3e9c-7d0a-4c52-9a55-0c2a5f3f7b11";

        private static ResponseEnvelope Read(string json) => ResponseEnvelope.Read(Encoding.UTF8.GetBytes(json));

        [TestMethod]
        [DataRow("{ \"a\" : [ 1 , { \"b\" : \"}\" } ] }")]
        [DataRow("[]")]
        [DataRow("null")]
        [DataRow("-1.5e3")]
        [DataRow("\"text\"")]
        public void TestUResult_IsLocatedToTheByte(string result)
        {
            // The two-byte characters before it tell a position in bytes from one in characters.
            string json = $"{{\"note\":\"жж\",\"id\":\"{Id}\",\"result\" : {result} ,\"status\":\"success\",\"type\":\"response\"}}";
            byte[] frame = Encoding.UTF8.GetBytes(json);

            ResponseEnvelope envelope = ResponseEnvelope.Read(frame);

            Assert.AreEqual(result, Encoding.UTF8.GetString(frame, envelope.ResultOffset, envelope.ResultLength));
            Assert.AreEqual(new Guid(Id), envelope.Id);
            Assert.AreEqual("success", envelope.Status);
            Assert.AreEqual("response", envelope.Type);
            Assert.IsFalse(envelope.HasError);
            Assert.IsFalse(envelope.HasWarnings);
            Assert.IsNull(envelope.Document);
        }

        [TestMethod]
        public void TestUMissingMembers()
        {
            ResponseEnvelope envelope = Read("{}");

            Assert.IsNull(envelope.Id);
            Assert.IsNull(envelope.Type);
            Assert.IsNull(envelope.Status);
            Assert.IsNull(envelope.Error);
            Assert.AreEqual(0, envelope.ResultLength);
        }

        [TestMethod]
        [DataRow("5")]
        [DataRow("null")]
        [DataRow("\"x\"")]
        [DataRow("{\"id\":\"" + Id + "\"}")]
        [DataRow("\"" + Id + " \"")]
        public void TestUIdThatIsNoGuid_IsNull(string id)
        {
            Assert.IsNull(Read($"{{\"id\":{id},\"status\":\"success\"}}").Id);
        }

        [TestMethod]
        [DataRow("\"error\":\"e\"", true, "e")]
        [DataRow("\"error_message\":\"m\"", true, null)]
        [DataRow("\"error_exception\":\"x\"", true, null)]
        [DataRow("\"error\":null,\"error_message\":null,\"error_exception\":null", false, null)]
        [DataRow("\"error_code\":4", false, null)]
        public void TestUError(string members, bool hasError, string error)
        {
            ResponseEnvelope envelope = Read($"{{{members}}}");

            Assert.AreEqual(hasError, envelope.HasError);
            Assert.AreEqual(error, envelope.Error);
        }

        [TestMethod]
        [DataRow("\"warning\":\"load\"", true)]
        [DataRow("\"warning\":null", false)]
        [DataRow("\"warnings\":[]", false)]
        [DataRow("\"warnings\":[ ]", false)]
        [DataRow("\"warnings\":null", false)]
        [DataRow("\"warnings\":[{\"id\":1,\"details\":{\"a\":[1,2]}},{\"id\":2}]", true)]
        public void TestUWarnings(string members, bool hasWarnings)
        {
            // A member after it shows that the reader stands where it should.
            ResponseEnvelope envelope = Read($"{{{members},\"status\":\"success\"}}");

            Assert.AreEqual(hasWarnings, envelope.HasWarnings);
            Assert.AreEqual("success", envelope.Status);
        }

        [TestMethod]
        [DataRow("")]
        [DataRow("5")]
        [DataRow("[]")]
        [DataRow("{\"status\":")]
        [DataRow("{\"result\":{}")]
        [DataRow("{}{}")]
        [DataRow("{\"status\":5}")]
        [DataRow("{\"warnings\":[1")]
        public void TestUFrameThatIsNoResponse_IsRefused(string json)
        {
            // Not ThrowsExactly: the reader throws a type of its own that derives from JsonException.
            Assert.Throws<JsonException>(() => Read(json));
        }

        [TestMethod]
        public void TestUNullFrame_IsRefusedAsByRequestManager()
        {
            byte[] frame = Encoding.UTF8.GetBytes("null");

            XrplException own = Assert.ThrowsExactly<XrplException>(() => ResponseEnvelope.Read(frame));
            XrplException library = Assert.ThrowsExactly<XrplException>(() => new Xrpl.Client.RequestManager().HandleResponse(frame));

            Assert.AreEqual(library.Message, own.Message);
        }
    }
}
