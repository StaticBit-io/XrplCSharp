using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Client;
using Xahau.Models.Common;
using Xahau.Models.Methods;

using static Xahau.Tests.Integration.RpcStand;

namespace Xahau.Tests.Integration
{
    /// <summary>The methods about the server against the stand, one test for each.</summary>
    [TestClass]
    public class TestIXahauRpcServer
    {
        [TestMethod]
        public async Task TestIServerInfo()
        {
            await XahauStand.FundAsync(10_000_000);
            await using XahauClient client = await ConnectAsync();

            ServerInfoResponse info = (await CallAsync<ServerInfoResponse>(client, new ServerInfoRequest { Counters = false })).Result;

            Assert.AreEqual("XAH", info.NativeCurrencyCode);
            Assert.AreEqual(21337u, info.Info!.NetworkId);
            Assert.AreEqual(1m, info.Info.ValidatedLedger!.ReserveBaseXah);
        }

        [TestMethod]
        public async Task TestIServerState()
        {
            await XahauStand.FundAsync(10_000_000);
            await using XahauClient client = await ConnectAsync();

            ServerStateResponse state = (await CallAsync<ServerStateResponse>(client, new ServerStateRequest())).Result;

            Assert.AreEqual(1_000_000ul, state.State!.ValidatedLedger!.ReserveBaseDrops);
        }

        [TestMethod]
        public async Task TestIServerDefinitions()
        {
            await using XahauClient client = await ConnectAsync();

            ServerDefinitionsResponse all = (await CallAsync<ServerDefinitionsResponse>(client, new ServerDefinitionsRequest())).Result;
            ServerDefinitionsResponse same = (await CallAsync<ServerDefinitionsResponse>(
                client, new ServerDefinitionsRequest { Hash = all.Hash })).Result;

            Assert.AreEqual("XAH", all.NativeCurrencyCode);
            Assert.AreEqual(0, all.TransactionTypes!["Payment"]);
            Assert.AreEqual(all.Hash, same.Hash);
            Assert.IsNull(same.Fields);
        }

        [TestMethod]
        public async Task TestIFee()
        {
            TestAccount[] accounts = await Task.WhenAll(XahauStand.FundAsync(50_000_000), XahauStand.FundAsync(50_000_000));
            await HookFixtures.InstallAsync(accounts[1].Address, accounts[1].Secret, HookFixture.Accept);
            JsonObject signed = await XahauStand.CallAsync("sign", new JsonObject
            {
                ["secret"] = accounts[0].Secret,
                ["tx_json"] = new JsonObject
                {
                    ["TransactionType"] = "Payment",
                    ["Account"] = accounts[0].Address,
                    ["Destination"] = accounts[1].Address,
                    ["Amount"] = "1",
                },
            });
            await using XahauClient client = await ConnectAsync();

            FeeResponse plain = (await CallAsync<FeeResponse>(client, new FeeRequest())).Result;
            FeeResponse hooked = (await CallAsync<FeeResponse>(
                client, new FeeRequest { TxBlob = signed["tx_blob"]!.GetValue<string>() })).Result;

            Assert.IsNull(plain.HookFeeDrops);
            Assert.AreEqual(plain.Drops!.BaseFee, plain.Drops.BaseFeeNoHooks);
            Assert.AreEqual(hooked.HookFeeDrops, hooked.Drops!.BaseFee);
            Assert.IsTrue(hooked.Drops.BaseFee!.TryGetDrops(out long withHook));
            Assert.IsTrue(hooked.Drops.BaseFeeNoHooks!.TryGetDrops(out long without));
            Assert.IsTrue(withHook > without, $"{withHook} is not more than {without}");
            // The levels of the queue, which the fee of a transaction is compared with.
            Assert.IsTrue(plain.Levels!.OpenLedgerLevel >= plain.Levels.ReferenceLevel);
            Assert.IsNotNull(plain.Drops.OpenLedgerFee);
            Assert.IsTrue(plain.ExpectedLedgerSize > 0);
            Assert.IsTrue(plain.MaxQueueSize > 0);
        }

        [TestMethod]
        public async Task TestIFeature()
        {
            await using XahauClient client = await ConnectAsync();

            ServerFeaturesResponse all = (await CallAsync<ServerFeaturesResponse>(client, new ServerFeaturesRequest())).Result;
            ServerFeaturesResponse hooks = (await CallAsync<ServerFeaturesResponse>(
                client, new ServerFeaturesRequest { Feature = "Hooks" })).Result;

            Assert.IsTrue(all.Features.Count > 10);
            Assert.AreEqual(true, hooks.Features.Single().Value.Enabled);
        }

        [TestMethod]
        public async Task TestIManifest()
        {
            await using XahauClient client = await ConnectAsync();
            string key = (await CallAsync<ServerInfoResponse>(client, new ServerInfoRequest())).Result.Info!.PubkeyNode!;

            ManifestResponse manifest = (await CallAsync<ManifestResponse>(client, new ManifestRequest { PublicKey = key })).Result;

            Assert.AreEqual(key, manifest.Requested);
            Assert.IsNull(manifest.Manifest);
        }

        [TestMethod]
        public async Task TestIPing()
        {
            await using XahauClient client = await ConnectAsync();

            PingResponse ping = (await CallAsync<PingResponse>(client, new PingRequest())).Result;

            Assert.AreEqual("admin", ping.Role);
        }

        [TestMethod]
        public async Task TestIVersion()
        {
            await using XahauClient client = await ConnectAsync();

            VersionResponse second = (await CallAsync<VersionResponse>(client, new VersionRequest())).Result;
            VersionResponse first = (await CallAsync<VersionResponse>(client, new VersionRequest { ApiVersion = null })).Result;

            Assert.AreEqual("2", second.Version!.Last);
            Assert.AreEqual("1.0.0", first.Version!.Good);
        }

        [TestMethod]
        public async Task TestIChannelVerify()
        {
            TestAccount[] accounts = await Task.WhenAll(XahauStand.FundAsync(50_000_000), XahauStand.FundAsync(50_000_000));
            string channel = await OpenChannelAsync(accounts[0], accounts[1]);
            JsonObject claim = await XahauStand.CallAsync("channel_authorize", new JsonObject
            {
                ["secret"] = accounts[0].Secret,
                ["channel_id"] = channel,
                ["amount"] = "500",
            });
            await using XahauClient client = await ConnectAsync();
            ChannelVerifyRequest request = new()
            {
                PublicKey = await PublicKeyAsync(accounts[0]),
                ChannelId = channel,
                Amount = XahauAmount.Native(500),
                Signature = claim["signature"]!.GetValue<string>(),
            };

            ChannelVerifyResponse right = (await CallAsync<ChannelVerifyResponse>(client, request)).Result;
            request.Amount = XahauAmount.Native(501);
            ChannelVerifyResponse wrong = (await CallAsync<ChannelVerifyResponse>(client, request)).Result;

            Assert.AreEqual(true, right.SignatureVerified);
            Assert.AreEqual(false, wrong.SignatureVerified);
        }

        [TestMethod]
        public async Task TestIGetAggregatePrice()
        {
            TestAccount oracle = await XahauStand.FundAsync(50_000_000);
            await SubmitAsync(oracle, "OracleSet", TestIXahauRpcLedger.OracleFields());
            await using XahauClient client = await ConnectAsync();

            GetAggregatePriceResponse price = (await CallAsync<GetAggregatePriceResponse>(client, new GetAggregatePriceRequest
            {
                BaseAsset = "XAH",
                QuoteAsset = "USD",
                Oracles = new[] { new OracleIdentifier { Account = oracle.Address, OracleDocumentId = 1 } },
                Trim = 20,
                Ledger = XahauLedgerSpecifier.Validated,
            })).Result;

            Assert.AreEqual("74", price.Median);
            Assert.AreEqual(1u, price.EntireSet!.Size);
            Assert.IsNotNull(price.TrimmedSet);
        }
    }
}
