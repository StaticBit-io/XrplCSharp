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

        /// <summary>A zero bit for every number that is not named, so a type that the network gets later is in the set.</summary>
        [TestMethod]
        public void TestURunOnAllExcept_HasAZeroBitForEveryNumberThatIsNotNamed()
        {
            // SetHook alone is what 64 zeros say: its bit is the one that is the other way round.
            Assert.AreEqual(new string('0', 64), HookMask.RunOnAllExcept(XahauTransactionType.SetHook).ToString());
            // Payment is bit 0, Invoke is 99.
            Assert.AreEqual(
                new string('0', 38) + "08" + new string('0', 23) + "1",
                HookMask.RunOnAllExcept(
                    XahauTransactionType.SetHook, XahauTransactionType.Invoke, XahauTransactionType.Payment).ToString());
        }

        [TestMethod]
        public void TestURunOnAllExcept_TriggersEveryTypeButTheNamedOnes()
        {
            foreach (XahauTransactionType named in Types)
            {
                HookMask mask = HookMask.RunOnAllExcept(XahauTransactionType.SetHook, named);
                XahauTransactionType[] left = Types
                    .Where(type => type != named && type != XahauTransactionType.SetHook)
                    .ToArray();

                Assert.AreEqual(mask, HookMask.Parse(mask.ToString()));
                CollectionAssert.AreEqual(left, Types.Where(mask.Triggers).ToArray(), named.ToString());
                foreach (XahauTransactionType type in Types)
                    Assert.AreEqual(NodeRuns(mask.ToString(), type), mask.Triggers(type), $"{type} without {named}");
                Assert.AreEqual(mask, HookMask.RunOnAllExcept(named, XahauTransactionType.SetHook, named));
            }
        }

        /// <summary>For the types known today it is the mask of <c>RunOn</c> with all of them; they differ in the rest.</summary>
        [TestMethod]
        public void TestURunOnAllExcept_DiffersFromRunOnOnlyForNumbersWithoutAType()
        {
            HookMask allExcept = HookMask.RunOnAllExcept(XahauTransactionType.SetHook);
            HookMask named = HookMask.RunOn(Types.Where(type => type != XahauTransactionType.SetHook).ToArray());

            foreach (XahauTransactionType type in Types)
                Assert.AreEqual(named.Triggers(type), allExcept.Triggers(type), type.ToString());
            Assert.AreNotEqual(named, allExcept);
            // A number that the node may give a type later, 200: the first mask runs on it, the second does not.
            Assert.IsTrue(NodeRuns(allExcept.ToString(), (XahauTransactionType)200));
            Assert.IsFalse(NodeRuns(named.ToString(), (XahauTransactionType)200));
        }

        /// <summary>A hook that runs on <c>SetHook</c> can refuse its own removal, so the call has to say that it does not.</summary>
        [TestMethod]
        public void TestURunOnAllExcept_WithoutSetHookNamedIsRefused()
        {
            ArgumentException none = Assert.ThrowsExactly<ArgumentException>(() => HookMask.RunOnAllExcept());
            StringAssert.Contains(none.Message, nameof(XahauTransactionType.SetHook));
            Assert.ThrowsExactly<ArgumentException>(() => HookMask.RunOnAllExcept(XahauTransactionType.Payment));
            Assert.ThrowsExactly<ArgumentException>(() => HookMask.MayEmitAllExcept(XahauTransactionType.Payment));
            Assert.ThrowsExactly<ArgumentException>(
                () => HookMask.RunOnAllExcept(XahauTransactionType.SetHook, XahauTransactionType.Unknown));
            Assert.ThrowsExactly<ArgumentException>(
                () => HookMask.RunOnAllExcept(XahauTransactionType.SetHook, (XahauTransactionType)200));
            Assert.ThrowsExactly<ArgumentNullException>(() => HookMask.RunOnAllExcept(null!));
        }

        [TestMethod]
        public void TestUMayEmitAllExcept_IsTheSameEncoding()
            => Assert.AreEqual(
                HookMask.RunOnAllExcept(XahauTransactionType.SetHook, XahauTransactionType.Payment),
                HookMask.MayEmitAllExcept(XahauTransactionType.Payment, XahauTransactionType.SetHook));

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
