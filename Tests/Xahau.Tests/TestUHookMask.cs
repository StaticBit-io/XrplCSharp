using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Globalization;

using Microsoft.VisualStudio.TestTools.UnitTesting;

using Xahau.Hooks;
using Xahau.Models.Transactions;

namespace Xahau.Tests
{
    /// <summary>The mask of <c>HookOn</c> and <c>HookCanEmit</c>.</summary>
    [TestClass]
    public class TestUHookMask
    {
        private const string Nothing = "FFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFBFFFFF";

        private static readonly XahauTransactionType[] Types =
            Enum.GetValues<XahauTransactionType>().Where(type => type >= 0).ToArray();

        /// <summary><c>canHookTT</c>, <c>applyHook.cpp:796-805</c>, with numbers of any size.</summary>
        private static bool NodeRuns(string mask, XahauTransactionType type)
        {
            BigInteger all = (BigInteger.One << 256) - 1;
            BigInteger value = BigInteger.Parse("0" + mask, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            value ^= BigInteger.One << (int)XahauTransactionType.SetHook;
            return ((all ^ value) & (BigInteger.One << (int)type)) != 0;
        }

        [TestMethod]
        public void TestURunOn_WritesZeroForATypeAndOneForSetHook()
        {
            Assert.AreEqual(Nothing, HookMask.RunOn().ToString());
            Assert.AreEqual(Nothing[..58] + "BFFFFE", HookMask.RunOn(XahauTransactionType.Payment).ToString());
            Assert.AreEqual(new string('F', 64), HookMask.RunOn(XahauTransactionType.SetHook).ToString());
            // Invoke is 99: bit 99 is the fourth of the thirteenth byte from the end.
            Assert.AreEqual(
                Nothing[..38] + "F7" + Nothing[40..], HookMask.RunOn(XahauTransactionType.Invoke).ToString());
        }

        /// <summary>Toggling a bit twice, as <c>calculateHookOn</c> of <c>xahau.js</c> does, would take the type out again.</summary>
        [TestMethod]
        public void TestURunOn_TakesATypeNamedTwiceOnce()
        {
            foreach (XahauTransactionType type in Types)
                Assert.AreEqual(HookMask.RunOn(type), HookMask.RunOn(type, type), type.ToString());
        }

        [TestMethod]
        public void TestUTriggers_IsWhatTheNodeAsksForEveryType()
        {
            Assert.AreEqual(76, Types.Length);
            Random random = new(61);
            byte[] bytes = new byte[32];
            List<string> masks = new() { new string('0', 64), new string('F', 64), Nothing };
            masks.AddRange(Types.Select(type => HookMask.RunOn(type).ToString()));
            for (int i = 0; i < 50; i++)
            {
                random.NextBytes(bytes);
                masks.Add(Convert.ToHexString(bytes));
            }

            foreach (string hex in masks)
            {
                HookMask mask = HookMask.Parse(hex);
                Assert.AreEqual(hex, mask.ToString());
                foreach (XahauTransactionType type in Types)
                    Assert.AreEqual(NodeRuns(hex, type), mask.Triggers(type), $"{type} in {hex}");
            }
        }

        [TestMethod]
        public void TestURunOn_TriggersTheNamedTypesOnly()
        {
            foreach (XahauTransactionType named in Types)
            {
                HookMask mask = HookMask.RunOn(named);
                CollectionAssert.AreEqual(new[] { named }, Types.Where(mask.Triggers).ToArray(), named.ToString());
            }
            CollectionAssert.AreEqual(Types, Types.Where(HookMask.RunOn(Types).Triggers).ToArray());
            Assert.IsFalse(Types.Any(HookMask.RunOn().Triggers));
        }

        [TestMethod]
        public void TestUMayEmit_IsTheSameEncoding()
            => Assert.AreEqual(
                HookMask.RunOn(XahauTransactionType.Payment, XahauTransactionType.SetHook),
                HookMask.MayEmit(XahauTransactionType.SetHook, XahauTransactionType.Payment));

        [TestMethod]
        public void TestUParse_TakesEitherCaseAndRefusesAnythingButSixtyFourDigits()
        {
            Assert.AreEqual(HookMask.RunOn(), HookMask.Parse(Nothing.ToLowerInvariant()));
            Assert.AreEqual(HookMask.RunOn().GetHashCode(), HookMask.Parse(Nothing).GetHashCode());
            Assert.AreNotEqual(HookMask.RunOn(), HookMask.RunOn(XahauTransactionType.Payment));
            foreach (string wrong in new[] { "", "FF", Nothing + "00", Nothing[..63] + "G", "0x" + Nothing[..62] })
                Assert.ThrowsExactly<ArgumentException>(() => HookMask.Parse(wrong), wrong);
            Assert.ThrowsExactly<ArgumentNullException>(() => HookMask.Parse(null!));
        }

        [TestMethod]
        [DataRow(-1)]
        [DataRow(6)]
        [DataRow(200)]
        public void TestUWhatIsNoType_IsRefused(int number)
        {
            XahauTransactionType type = (XahauTransactionType)number;
            Assert.ThrowsExactly<ArgumentException>(() => HookMask.RunOn(type));
            Assert.ThrowsExactly<ArgumentException>(() => HookMask.RunOn().Triggers(type));
        }
    }
}
