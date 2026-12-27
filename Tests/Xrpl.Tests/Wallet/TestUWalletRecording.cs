using Microsoft.VisualStudio.TestTools.UnitTesting;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;

using Xrpl.Client.Json;
using Xrpl.Wallet;

namespace Xrpl.Tests.Wallet.Tests.Recording
{
    /// <summary>
    /// What <see cref="XrplWallet"/> gives for every way of making one, wrong input included, as
    /// recorded before key derivation moved to Xrpl.Core. Funds depend on these values: a line that
    /// changes is a wallet somebody can no longer open. Never update a line to make the test pass.
    /// <para>
    /// Changed on purpose, with the release that refuses two keys that do not belong together: the lines
    /// <c>pair that does not match</c>, <c>pair short public key</c> and <c>sign pair that does not match</c>.
    /// Neither pair could sign a transaction that a node takes.
    /// And with the release that refuses an RFC 1751 phrase of 7 to 11 words: <c>rfc1751 11 words</c>. The line
    /// after it has the values that line had, for the same words with the word <c>A</c>.
    /// </para>
    /// </summary>
    [TestClass]
    public class TestUWalletRecording
    {
        private const string Seed = "ssL9dv2W5RK8L3tuzQxYY6EaZhSxW";
        private const string EdSeed = "sEdVaw4m9W3H3ou3VnyvDwvPAP5BEz1";
        private const string Master = "rUAi7pipxGpYfPNg3LtPcf2ApiS8aw9A93";
        private const string Bip39 = "assault rare scout seed design extend noble drink talk control guitar quote";
        private const string Rfc1751 = "CAB BETH HANK BIRD MEND SIGN GILD ANY KERN HYDE CHAT STUB";
        private const string Numbers = "556863 404730 402495 038856 113360 465825 112585 283320";
        private const string PublicKey = "030E58CDD076E798C84755590AAF6237CA8FAE821070A59F648B517A30DC6F589D";
        private const string PrivateKey = "00141BA006D3363D2FB2785E8DF4E44D3A49908780CB4FB51F6D217C08C021429F";
        private const string EdPublicKey = "ED1A7C082846CFF58FF9A892BA4BA2593151CCF1DBA59F37714CC9ED39824AF85F";
        private const string EdPrivateKey = "ED0B6CBAC838DFE7F47EA1BD0DF00EC282FDF45510C92161072CCFB84035390C4D";
        private const string ScalarBelowOrder = "FFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFEBAAEDCE6AF48A03BBFD25E8CD0364140";
        private const string CurveOrder = "FFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFEBAAEDCE6AF48A03BBFD25E8CD0364141";

        private const string Expected = """
            seed secp256k1 => 030E58CDD076E798C84755590AAF6237CA8FAE821070A59F648B517A30DC6F589D | 00141BA006D3363D2FB2785E8DF4E44D3A49908780CB4FB51F6D217C08C021429F | ssL9dv2W5RK8L3tuzQxYY6EaZhSxW | rhvh5SrgBL5V8oeV9EpDuVszeJSSCEkbPc
            seed ed25519 => ED06C6F0F497E32601F4040392D8DD31A1AD00068B0F194A241E2FAD5D921F9D8A | ED8496440B88FE5F12A5903228DB662064498E5A7A34855A411EDF89675AAC8CCD | sEdVaw4m9W3H3ou3VnyvDwvPAP5BEz1 | rD1eBFG6zousm9EZjQrW5F8B1vmXiK39Y4
            seed secp256k1 as ed25519 => ED16FD02F7A7E52B6ACB35F8A4D7013DC94755951629DB6611483590AC0E9FC6D5 | ED713A8C3171A3D8F69FE9526D9243834B3A30BF893B1EBC1824B1D96F18B44DCF | ssL9dv2W5RK8L3tuzQxYY6EaZhSxW | rPxLJ2GumwfLk3z9njmmpo8nAX7sfZYptV
            seed ed25519 as secp256k1 => 02BB73505EE4D8A703ED8D695550C50714C218B7F929F644CB381F96E5C5F55086 | 00C24D5CC216FE952022837C343317173F5909DA244F0B63D5770979D481501984 | sEdVaw4m9W3H3ou3VnyvDwvPAP5BEz1 | rBqdsG2HEcCGgeyc6FzzfwY2Vw9yBbZKKE
            seed unknown algorithm => 02BB73505EE4D8A703ED8D695550C50714C218B7F929F644CB381F96E5C5F55086 | 00C24D5CC216FE952022837C343317173F5909DA244F0B63D5770979D481501984 | sEdVaw4m9W3H3ou3VnyvDwvPAP5BEz1 | rBqdsG2HEcCGgeyc6FzzfwY2Vw9yBbZKKE
            seed algorithm in upper case => 02BB73505EE4D8A703ED8D695550C50714C218B7F929F644CB381F96E5C5F55086 | 00C24D5CC216FE952022837C343317173F5909DA244F0B63D5770979D481501984 | sEdVaw4m9W3H3ou3VnyvDwvPAP5BEz1 | rBqdsG2HEcCGgeyc6FzzfwY2Vw9yBbZKKE
            seed empty algorithm => 02BB73505EE4D8A703ED8D695550C50714C218B7F929F644CB381F96E5C5F55086 | 00C24D5CC216FE952022837C343317173F5909DA244F0B63D5770979D481501984 | sEdVaw4m9W3H3ou3VnyvDwvPAP5BEz1 | rBqdsG2HEcCGgeyc6FzzfwY2Vw9yBbZKKE
            seed master => 030E58CDD076E798C84755590AAF6237CA8FAE821070A59F648B517A30DC6F589D | 00141BA006D3363D2FB2785E8DF4E44D3A49908780CB4FB51F6D217C08C021429F | ssL9dv2W5RK8L3tuzQxYY6EaZhSxW | rUAi7pipxGpYfPNg3LtPcf2ApiS8aw9A93
            seed null => System.NullReferenceException: Object reference not set to an instance of an object.
            seed empty => Xrpl.AddressCodec.EncodingFormatException: Input too short
            seed too short => Xrpl.AddressCodec.EncodingFormatException: Input too short
            seed bad checksum => Xrpl.AddressCodec.EncodingFormatException: Checksum does not validate
            seed illegal character => Xrpl.AddressCodec.EncodingFormatException: Illegal base58 character at index 28
            seed trailing space => Xrpl.AddressCodec.EncodingFormatException: Illegal base58 character at index 29
            seed is an address => Xrpl.AddressCodec.EncodingFormatException: No version matched amongst ed25519, secp256k1
            private key secp256k1 => 030E58CDD076E798C84755590AAF6237CA8FAE821070A59F648B517A30DC6F589D | 00141BA006D3363D2FB2785E8DF4E44D3A49908780CB4FB51F6D217C08C021429F | (null) | rhvh5SrgBL5V8oeV9EpDuVszeJSSCEkbPc
            private key ed25519 => ED1A7C082846CFF58FF9A892BA4BA2593151CCF1DBA59F37714CC9ED39824AF85F | ED0B6CBAC838DFE7F47EA1BD0DF00EC282FDF45510C92161072CCFB84035390C4D | (null) | r9zRhGr7b6xPekLvT6wP4qNdWMryaumZS7
            private key without prefix => 030E58CDD076E798C84755590AAF6237CA8FAE821070A59F648B517A30DC6F589D | 141BA006D3363D2FB2785E8DF4E44D3A49908780CB4FB51F6D217C08C021429F | (null) | rhvh5SrgBL5V8oeV9EpDuVszeJSSCEkbPc
            private key lower case => 030E58CDD076E798C84755590AAF6237CA8FAE821070A59F648B517A30DC6F589D | 00141ba006d3363d2fb2785e8df4e44d3a49908780cb4fb51f6d217c08c021429f | (null) | rhvh5SrgBL5V8oeV9EpDuVszeJSSCEkbPc
            private key ed25519 lower case => ED1A7C082846CFF58FF9A892BA4BA2593151CCF1DBA59F37714CC9ED39824AF85F | ed0b6cbac838dfe7f47ea1bd0df00ec282fdf45510c92161072ccfb84035390c4d | (null) | r9zRhGr7b6xPekLvT6wP4qNdWMryaumZS7
            private key with spaces => 030E58CDD076E798C84755590AAF6237CA8FAE821070A59F648B517A30DC6F589D |  00141BA006 D3363D2FB2785E8DF4E44D3A49908780CB4FB51F6D217C08C021429F\n | (null) | rhvh5SrgBL5V8oeV9EpDuVszeJSSCEkbPc
            private key 34 bytes with leading zeros => 030E58CDD076E798C84755590AAF6237CA8FAE821070A59F648B517A30DC6F589D | 0000141BA006D3363D2FB2785E8DF4E44D3A49908780CB4FB51F6D217C08C021429F | (null) | rhvh5SrgBL5V8oeV9EpDuVszeJSSCEkbPc
            private key 32 bytes that start with ED => 03E1719784E7741E865FDD48D710BB1AD474D55B113387A6136AB8921B723263FE | ED0B6CBAC838DFE7F47EA1BD0DF00EC282FDF45510C92161072CCFB84035390C | (null) | r9LA9g6RA1kFbpRHaKnEmYmsxQxrACnBCS
            private key one byte => 025CBDF0646E5DB4EAA398F365F2EA7A0E3D419B7E0330E39CE92BDDEDCAC4F9BC | 07 | (null) | r9ZeAH3KkrPDbS4dJ9fEPhN5UjTR2ZMZQw
            private key highest scalar => 0379BE667EF9DCBBAC55A06295CE870B07029BFCDB2DCE28D959F2815B16F81798 | 00FFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFEBAAEDCE6AF48A03BBFD25E8CD0364140 | (null) | rGiLUmVQXoyJX2PJQdq114qAxv62re7opN
            private key master => 030E58CDD076E798C84755590AAF6237CA8FAE821070A59F648B517A30DC6F589D | 00141BA006D3363D2FB2785E8DF4E44D3A49908780CB4FB51F6D217C08C021429F | (null) | rUAi7pipxGpYfPNg3LtPcf2ApiS8aw9A93
            private key null => System.ArgumentNullException: Value cannot be null. (Parameter 'hex')
            private key empty => System.ArgumentException: The secp256k1 private key is not a valid scalar: zero, or not below the curve order. (Parameter 'privateKey')
            private key not hex => System.FormatException: Not a hex string: the character at index 2 is not a hex digit.
            private key odd digits => System.FormatException: Not a hex string: 65 hex digits, an odd number.
            private key zero => System.ArgumentException: The secp256k1 private key is not a valid scalar: zero, or not below the curve order. (Parameter 'privateKey')
            private key curve order => System.ArgumentException: The secp256k1 private key is not a valid scalar: zero, or not below the curve order. (Parameter 'privateKey')
            private key unknown prefix => System.ArgumentException: The secp256k1 private key is not a valid scalar: zero, or not below the curve order. (Parameter 'privateKey')
            private key ed25519 too long => System.ArgumentException: The secp256k1 private key is not a valid scalar: zero, or not below the curve order. (Parameter 'privateKey')
            private key is a seed => System.FormatException: Not a hex string: the character at index 0 is not a hex digit.
            entropy default => EDC0E9091484CF49C0DA316D23E0F0AB90EDE279272A18B54B663CB4726CF4E392 | ED4D5C17FF809546CE23E6BB8A4DB04922C807EBA2704F4D3DED92AB28A9470384 | sEdSPzn2wAY7fq7uEd788r8sMZ7S35t | rLRPKri7jRHiRKwiMbkjoqUESnePGHVhTC
            entropy zero => ED1A7C082846CFF58FF9A892BA4BA2593151CCF1DBA59F37714CC9ED39824AF85F | ED0B6CBAC838DFE7F47EA1BD0DF00EC282FDF45510C92161072CCFB84035390C4D | sEdSJHS4oiAdz7w2X2ni1gFiqtbJHqE | r9zRhGr7b6xPekLvT6wP4qNdWMryaumZS7
            entropy ed25519 => EDC0E9091484CF49C0DA316D23E0F0AB90EDE279272A18B54B663CB4726CF4E392 | ED4D5C17FF809546CE23E6BB8A4DB04922C807EBA2704F4D3DED92AB28A9470384 | sEdSPzn2wAY7fq7uEd788r8sMZ7S35t | rLRPKri7jRHiRKwiMbkjoqUESnePGHVhTC
            entropy secp256k1 => 03779888E2EE1AE320947C7FF3DAB3DDE278160BBE9E6009B8CA9ABC18AEFAD018 | 00AEDC89EC6650F7337352EE2E00EED7BE07EE814661E40BB989E6DC7DF6CABA7B | spornC7AyppY31WQZdV8qWqUHwvF8 | rU6Q8MoBHeNHbNRf8HxJAiF8zD2DHSY11c
            entropy master => EDC0E9091484CF49C0DA316D23E0F0AB90EDE279272A18B54B663CB4726CF4E392 | ED4D5C17FF809546CE23E6BB8A4DB04922C807EBA2704F4D3DED92AB28A9470384 | sEdSPzn2wAY7fq7uEd788r8sMZ7S35t | rUAi7pipxGpYfPNg3LtPcf2ApiS8aw9A93
            entropy unknown algorithm => System.InvalidOperationException: Can't find version with name foo
            entropy 15 bytes => Xrpl.AddressCodec.EncodingFormatException: version has expected length of 16 bytes are 15
            entropy 17 bytes => Xrpl.AddressCodec.EncodingFormatException: version has expected length of 16 bytes are 17
            entropy empty => Xrpl.AddressCodec.EncodingFormatException: version has expected length of 16 bytes are 0
            entropy 15 bytes and unknown algorithm => System.InvalidOperationException: Can't find version with name foo
            bip39 => 035953FCD81D001CF634EB44A87940F3F98ADF2483D09C914BAED0539BE50F385D | 0013FC461CA5799F1357C8130AF703CBA7E9C28E072C6CA8F7DEF8601CDE98F394 | (null) | rJUr92pXcNtH6PtFfbRhHCo469XmPrbTJU
            bip39 24 words => 03543B859FF40BF433302D20A322DB4EAD92D112F6C20F52864468262E083DC9EE | 00B6F3C1AAF5C005A2838B864C73FB00DE0432A1EBB8E1C0E696F95C11C0FC6457 | (null) | rKxpJQ6hLWYbo7p1oo7WHjrcrRFv1TUQeC
            bip39 encoding bip39 => 035953FCD81D001CF634EB44A87940F3F98ADF2483D09C914BAED0539BE50F385D | 0013FC461CA5799F1357C8130AF703CBA7E9C28E072C6CA8F7DEF8601CDE98F394 | (null) | rJUr92pXcNtH6PtFfbRhHCo469XmPrbTJU
            bip39 unknown encoding => 035953FCD81D001CF634EB44A87940F3F98ADF2483D09C914BAED0539BE50F385D | 0013FC461CA5799F1357C8130AF703CBA7E9C28E072C6CA8F7DEF8601CDE98F394 | (null) | rJUr92pXcNtH6PtFfbRhHCo469XmPrbTJU
            bip39 ed25519 => 035953FCD81D001CF634EB44A87940F3F98ADF2483D09C914BAED0539BE50F385D | 0013FC461CA5799F1357C8130AF703CBA7E9C28E072C6CA8F7DEF8601CDE98F394 | (null) | rJUr92pXcNtH6PtFfbRhHCo469XmPrbTJU
            bip39 unknown algorithm => 035953FCD81D001CF634EB44A87940F3F98ADF2483D09C914BAED0539BE50F385D | 0013FC461CA5799F1357C8130AF703CBA7E9C28E072C6CA8F7DEF8601CDE98F394 | (null) | rJUr92pXcNtH6PtFfbRhHCo469XmPrbTJU
            bip39 path => 0209C74B1EE6B718377178C1B5D01F1224B6DE85FB3BCEAE98D9F261815793A4CA | 0073777DEAED5C2CAF8FF02C328B7460535F217F2A0244261E5780908C066D0C12 | (null) | rGsSFSfkKddvSMwqDt9syLKXs8nMuWs2qX
            bip39 passphrase => 02E729952E494CE545D8971F1C76526552326FB5CCBDB1947672EAEDAB0699058D | 00A75A928EA01634AB847A86178CFF50192387E6C022CADE8F75C4FE01484FA98A | (null) | rE5WeW9DH9ihwkHLq7J387WH9BzaP5wZjv
            bip39 empty passphrase => 035953FCD81D001CF634EB44A87940F3F98ADF2483D09C914BAED0539BE50F385D | 0013FC461CA5799F1357C8130AF703CBA7E9C28E072C6CA8F7DEF8601CDE98F394 | (null) | rJUr92pXcNtH6PtFfbRhHCo469XmPrbTJU
            bip39 master => 035953FCD81D001CF634EB44A87940F3F98ADF2483D09C914BAED0539BE50F385D | 0013FC461CA5799F1357C8130AF703CBA7E9C28E072C6CA8F7DEF8601CDE98F394 | (null) | rUAi7pipxGpYfPNg3LtPcf2ApiS8aw9A93
            bip39 upper case => Xrpl.Client.Exceptions.ValidationException: Unable to parse the given mnemonic using bip39 encoding
            bip39 extra spaces => 035953FCD81D001CF634EB44A87940F3F98ADF2483D09C914BAED0539BE50F385D | 0013FC461CA5799F1357C8130AF703CBA7E9C28E072C6CA8F7DEF8601CDE98F394 | (null) | rJUr92pXcNtH6PtFfbRhHCo469XmPrbTJU
            bip39 spanish => 0391629550301434C172282A378A02AC66D956E92F9C382892C84E56B4CBFF5820 | 007173124B6F211F06142EDF6244F8B862026B70EFF9E4435AB0F673BDE3B0BECD | (null) | rfgano6SWezqJw3uHWwBTm8dK6GXkSz64B
            bip39 null => Xrpl.Client.Exceptions.ValidationException: Unable to parse the given mnemonic using bip39 encoding
            bip39 empty => Xrpl.Client.Exceptions.ValidationException: Unable to parse the given mnemonic using bip39 encoding
            bip39 11 words => Xrpl.Client.Exceptions.ValidationException: Unable to parse the given mnemonic using bip39 encoding
            bip39 13 words => Xrpl.Client.Exceptions.ValidationException: Unable to parse the given mnemonic using bip39 encoding
            bip39 bad checksum => Xrpl.Client.Exceptions.ValidationException: Unable to parse the given mnemonic using bip39 encoding
            bip39 unknown word => Xrpl.Client.Exceptions.ValidationException: Unable to parse the given mnemonic using bip39 encoding
            bip39 bad path => System.FormatException: KeyPath uncorrectly formatted
            bip39 empty path => 03DF0085CC7C8D17CCD33FD451C8E9A1D85E119611FECE7A3AE8A7FE5724FA855F | 007ED744E213D51A18F6B57FEC01125DD19468BE0FF5CDA579478120BCD7A2DB5C | (null) | rfThoZFmmJjcthizNXk1i2eAZ1hizxBHKw
            rfc1751 default => 02BB73505EE4D8A703ED8D695550C50714C218B7F929F644CB381F96E5C5F55086 | 00C24D5CC216FE952022837C343317173F5909DA244F0B63D5770979D481501984 | snVB4iTWYqsWZaj1hkvAy1QzqNbAg | rBqdsG2HEcCGgeyc6FzzfwY2Vw9yBbZKKE
            rfc1751 ed25519 => ED06C6F0F497E32601F4040392D8DD31A1AD00068B0F194A241E2FAD5D921F9D8A | ED8496440B88FE5F12A5903228DB662064498E5A7A34855A411EDF89675AAC8CCD | sEdVaw4m9W3H3ou3VnyvDwvPAP5BEz1 | rD1eBFG6zousm9EZjQrW5F8B1vmXiK39Y4
            rfc1751 secp256k1 => 02BB73505EE4D8A703ED8D695550C50714C218B7F929F644CB381F96E5C5F55086 | 00C24D5CC216FE952022837C343317173F5909DA244F0B63D5770979D481501984 | snVB4iTWYqsWZaj1hkvAy1QzqNbAg | rBqdsG2HEcCGgeyc6FzzfwY2Vw9yBbZKKE
            rfc1751 unknown algorithm => 02BB73505EE4D8A703ED8D695550C50714C218B7F929F644CB381F96E5C5F55086 | 00C24D5CC216FE952022837C343317173F5909DA244F0B63D5770979D481501984 | snVB4iTWYqsWZaj1hkvAy1QzqNbAg | rBqdsG2HEcCGgeyc6FzzfwY2Vw9yBbZKKE
            rfc1751 lower case => 02BB73505EE4D8A703ED8D695550C50714C218B7F929F644CB381F96E5C5F55086 | 00C24D5CC216FE952022837C343317173F5909DA244F0B63D5770979D481501984 | snVB4iTWYqsWZaj1hkvAy1QzqNbAg | rBqdsG2HEcCGgeyc6FzzfwY2Vw9yBbZKKE
            rfc1751 path and passphrase => 02BB73505EE4D8A703ED8D695550C50714C218B7F929F644CB381F96E5C5F55086 | 00C24D5CC216FE952022837C343317173F5909DA244F0B63D5770979D481501984 | snVB4iTWYqsWZaj1hkvAy1QzqNbAg | rBqdsG2HEcCGgeyc6FzzfwY2Vw9yBbZKKE
            rfc1751 master => 02BB73505EE4D8A703ED8D695550C50714C218B7F929F644CB381F96E5C5F55086 | 00C24D5CC216FE952022837C343317173F5909DA244F0B63D5770979D481501984 | snVB4iTWYqsWZaj1hkvAy1QzqNbAg | rUAi7pipxGpYfPNg3LtPcf2ApiS8aw9A93
            rfc1751 encoding in upper case => Xrpl.Client.Exceptions.ValidationException: Unable to parse the given mnemonic using bip39 encoding
            rfc1751 null => System.NullReferenceException: Object reference not set to an instance of an object.
            rfc1751 empty => System.ArgumentException: Word 1 is not an RFC1751 word.
            rfc1751 6 words => Xrpl.AddressCodec.EncodingFormatException: version has expected length of 16 bytes are 8
            rfc1751 11 words => System.ArgumentException: An RFC 1751 phrase has 12 words, not 11. A word may be missing. A wallet that an earlier version of this library made of such a shorter phrase is reached with the same phrase: append the word A for each missing word. (Parameter 'mnemonic')
            rfc1751 11 words and the word A => 02D663D56A8847C1A4D6FD36AACDCE787171A6BF6862CCB40E5B62F3DF86A3796B | 00F2724CB89E78FA5C029B68A1498ACB5BE118163D1AF135993A227A3F7F819593 | sp6Zxce2g6X26y4teYHME1qBGxzEP | rP1dpsFuJEwzm8kvEtiXMq66F6wFBNoGRM
            rfc1751 18 words => Xrpl.AddressCodec.EncodingFormatException: version has expected length of 16 bytes are 24
            rfc1751 parity => System.Exception: Parity error in words 1-6.
            rfc1751 unknown word => System.ArgumentException: Word 12 is not an RFC1751 word.
            numbers default => 02D6AC8DFB430234AB9E6B03C47BE1F8A63DB4096A51E52CF37CC8CAB424E7797C | 00FC5D3ACE7236F40683947E68575316959D07C2425EE12F41E534EA4295BABFAA | snjnsXBywtRUzVQagnjfXHwo97x1E | rNUhe55ffGjezrVwTQfpL73aP5qKdofZMy
            numbers ed25519 => ED1A9E93C25A18B1B5400C4048F26E6D639FF37448DBAF7ED7BE77A4F0D694024B | ED7DE02DF169C47EFEEE293ABD5CB8F28FE361233754A615413965965B9D874B83 | sEdVLhsR1xkLWWLX9KbErLTo6EEaHFi | rJP8D3Mpntnp7T1YZyz51xwtdeYKcz5hpR
            numbers null algorithm => ED1A9E93C25A18B1B5400C4048F26E6D639FF37448DBAF7ED7BE77A4F0D694024B | ED7DE02DF169C47EFEEE293ABD5CB8F28FE361233754A615413965965B9D874B83 | sEdVLhsR1xkLWWLX9KbErLTo6EEaHFi | rJP8D3Mpntnp7T1YZyz51xwtdeYKcz5hpR
            numbers unknown algorithm => System.InvalidOperationException: Can't find version with name foo
            numbers master => 02D6AC8DFB430234AB9E6B03C47BE1F8A63DB4096A51E52CF37CC8CAB424E7797C | 00FC5D3ACE7236F40683947E68575316959D07C2425EE12F41E534EA4295BABFAA | snjnsXBywtRUzVQagnjfXHwo97x1E | rUAi7pipxGpYfPNg3LtPcf2ApiS8aw9A93
            numbers null => System.ArgumentException: Secret numbers must be an array of 8 strings (Parameter 'numbers')
            numbers 7 => System.ArgumentException: Secret numbers must be an array of 8 strings (Parameter 'numbers')
            numbers bad checksum => System.ArgumentException: Invalid secret numbers or checksum mismatch
            numbers null element => System.ArgumentException: Invalid secret numbers or checksum mismatch
            numbers value above 65535 => System.ArgumentException: Invalid secret numbers or checksum mismatch
            secret string default => 02D6AC8DFB430234AB9E6B03C47BE1F8A63DB4096A51E52CF37CC8CAB424E7797C | 00FC5D3ACE7236F40683947E68575316959D07C2425EE12F41E534EA4295BABFAA | snjnsXBywtRUzVQagnjfXHwo97x1E | rNUhe55ffGjezrVwTQfpL73aP5qKdofZMy
            secret string ed25519 => ED1A9E93C25A18B1B5400C4048F26E6D639FF37448DBAF7ED7BE77A4F0D694024B | ED7DE02DF169C47EFEEE293ABD5CB8F28FE361233754A615413965965B9D874B83 | sEdVLhsR1xkLWWLX9KbErLTo6EEaHFi | rJP8D3Mpntnp7T1YZyz51xwtdeYKcz5hpR
            secret string null algorithm => ED1A9E93C25A18B1B5400C4048F26E6D639FF37448DBAF7ED7BE77A4F0D694024B | ED7DE02DF169C47EFEEE293ABD5CB8F28FE361233754A615413965965B9D874B83 | sEdVLhsR1xkLWWLX9KbErLTo6EEaHFi | rJP8D3Mpntnp7T1YZyz51xwtdeYKcz5hpR
            secret string whitespace => 02D6AC8DFB430234AB9E6B03C47BE1F8A63DB4096A51E52CF37CC8CAB424E7797C | 00FC5D3ACE7236F40683947E68575316959D07C2425EE12F41E534EA4295BABFAA | snjnsXBywtRUzVQagnjfXHwo97x1E | rNUhe55ffGjezrVwTQfpL73aP5qKdofZMy
            secret string null => System.ArgumentException: Secret string cannot be empty (Parameter 'secretString')
            secret string empty => System.ArgumentException: Secret string cannot be empty (Parameter 'secretString')
            secret string 7 => System.ArgumentException: Secret string must contain exactly 8 numbers separated by spaces
            secret string bad checksum => System.ArgumentException: Invalid secret numbers or checksum mismatch
            text Sha256 => ED95B5E11099759B8A1868133139E83F57043B0CAA9FB0776CABF9DC08B6AF11B0 | ED858400F6EBB02986CD62B9CA656799A733B17D80786FC8DEB19A0C467C9FF397 | sEd7zszfZqZcokPprmDzbE5WRxJSrHs | rNddvUFkFRsYgGpzSEZ8iwuBDaiTA9yA5w
            text Sha256 salt => ED803E7AD91C420D267C15B460C59364880B36ACFF1B6D44920689E4ED6571E7E3 | EDCD9C834BF8BC5F2077D6E67F7CE10569CCA795D50F8C196836411309EFB92DF7 | sEd7MHEJCQ6RPVJG3yjXGfwmW5H6Vqg | rfRhJhtgaadQ6rZY8QSZwFAy8NXTLzJDMd
            text Sha256 blank salt => ED95B5E11099759B8A1868133139E83F57043B0CAA9FB0776CABF9DC08B6AF11B0 | ED858400F6EBB02986CD62B9CA656799A733B17D80786FC8DEB19A0C467C9FF397 | sEd7zszfZqZcokPprmDzbE5WRxJSrHs | rNddvUFkFRsYgGpzSEZ8iwuBDaiTA9yA5w
            text Sha256 case sensitive => ED67C66C5C08959BE7F5C91234917756E933FD499D32187CF455A40357E9EBB3DF | EDD2C4F5FC29C9329F44AC62AB602700D13C99290AF932DDC0AE3A666C22B4AA13 | sEdV5JVx4yNA1amTq2hFr5fcbecXVFA | rJAAMUNnMDv2dsmJ4Ttm8AvK1smsDqTUUP
            text Sha256 secp256k1 => 039B4C8A775B65C1DAF00492BF4BA1F07F62FB74DA8561CAF05FD70620193512E2 | 00DC84BA18E681F6A4D3A3867458B713FE7250678A9C8B1B827349E0E253DBF1AA | shr1qvxEqiEUp5FwNJntMup2RhUyS | rwsXKjJ6iaU4jJBjai6DsUGYBe1e6T1vk1
            text Sha256 ed25519 master => ED3FA16B1438AC7B4EA6021831F8BE518776D8A0A8E5E7258463F5D64376CBD2A3 | ED832FC1FBAB7FBC66A1ADC3892F8DA59479270C226CE366AB4DD33E5F3497E6D0 | sEdTciqqeERJLV4kZP9T4fJRYzpCcpF | rUAi7pipxGpYfPNg3LtPcf2ApiS8aw9A93
            text Sha256 empty => ED9733AE31323185B5E0BCBF51DA0092A7B44BB41E16D833A575BB4468476EE791 | EDFB0E003812B31BC50385E9534C6C61AA2C172E4E008A23BACD82479DF87A3A18 | sEdV7GRMWCYVPZ7ojWBqSG4tHeX9QxH | rfCvQhsXsiXux8FEBsBkS9JbQsLDZmbHKG
            text Pbkdf2 => ED0F3264266780E10275787021F4D817B531C49EDB326176360952D866796BD500 | ED3D6D2D5E2C42CC5C899759E83A273EAF0B01BB3DDDDA11309C158BE67EA98085 | sEd7UFMpm6owqjGcA8Kea3Rguy51Xep | rP5fmHmTBfbgRAHJjKSivbPugnbNPowShY
            text Pbkdf2 salt => ED9DB5EB3A9998488D3855FA2C6D63B7FF22206A0AB537943E2CBA97B256D384D0 | ED0C6D80114713C60C8E666C5169AA8A978E71BD31A15728C4043C849513E9EC0F | sEdVBB77v3kQfoFrwozrcPmFgV4yNQg | rhv5WNhbrMk25WsgCt6Uo3zo64WQnNSR2q
            text Pbkdf2 blank salt => ED0F3264266780E10275787021F4D817B531C49EDB326176360952D866796BD500 | ED3D6D2D5E2C42CC5C899759E83A273EAF0B01BB3DDDDA11309C158BE67EA98085 | sEd7UFMpm6owqjGcA8Kea3Rguy51Xep | rP5fmHmTBfbgRAHJjKSivbPugnbNPowShY
            text Pbkdf2 case sensitive => EDFC63F7FBC44F1A1000ACE85B603F663AC2F97BE084A70A3605EB59DCD70B8FF5 | ED9134F3C3EA09EADF4B307E825B0667D46D19B39A97D5CBAEA31E399852D1EBF0 | sEdS2UA5Vpqqcamt3JLR6Ra6VvU8h5W | rnxCckptDTUvrHTsw415C2URM13JVhr4vp
            text Pbkdf2 secp256k1 => 027531396FBA3C92BF5E76B1B019B3A0C63E7F78E94B8A083825E77E50551584F1 | 00E0F33CA13C3F8DF78D12D64787093ED9F72C701C824DBAEA533D0475D2CDBEB3 | shyeqHtgV6NBStKoN4bhXanp8UAzm | rwoNkQucNqyHGKJfn67uH8FNtSNnGRwDXb
            text Pbkdf2 ed25519 master => ED4297FA6C564E7134AA9524DB64FE5449D09B9FA68ADA4688097F2BCC44690724 | EDE54B0CA65556AA90846318EEB3B6BCDE739DF36F9AE3335530DC8E7296785DD9 | sEd72dqU2gn9K78vnp9X1HTcbLtCwiM | rUAi7pipxGpYfPNg3LtPcf2ApiS8aw9A93
            text Pbkdf2 empty => EDBC0BB72E566723B82E662D2E6AA27DDDA074F46D31A9F53B4C6F3D6326BB5482 | EDBD601276B5FBAE97A92D1A546EAFBCFF95DD62B0781F6C58DA1DCCB48C57FCC1 | sEdT6ct4uxrY1D19QZGrFxtY793EfB1 | rMjDBZ18xjoqnqcWmoHRrVUobS9gZgwPQT
            text null => System.NullReferenceException: Object reference not set to an instance of an object.
            text unknown algorithm => System.InvalidOperationException: Can't find version with name foo
            text unknown kdf => System.ArgumentOutOfRangeException: Unsupported KDF (Parameter 'kdf')\nActual value was 7.
            text null and unknown kdf => System.NullReferenceException: Object reference not set to an instance of an object.
            pair => 030E58CDD076E798C84755590AAF6237CA8FAE821070A59F648B517A30DC6F589D | 00141BA006D3363D2FB2785E8DF4E44D3A49908780CB4FB51F6D217C08C021429F | (null) | rhvh5SrgBL5V8oeV9EpDuVszeJSSCEkbPc
            pair seed => 030E58CDD076E798C84755590AAF6237CA8FAE821070A59F648B517A30DC6F589D | 00141BA006D3363D2FB2785E8DF4E44D3A49908780CB4FB51F6D217C08C021429F | ssL9dv2W5RK8L3tuzQxYY6EaZhSxW | rhvh5SrgBL5V8oeV9EpDuVszeJSSCEkbPc
            pair that does not match => System.ArgumentException: The public key and the private key do not belong together. (Parameter 'publicKey')
            pair without private key => 030E58CDD076E798C84755590AAF6237CA8FAE821070A59F648B517A30DC6F589D | (null) | (null) | rhvh5SrgBL5V8oeV9EpDuVszeJSSCEkbPc
            pair lower case => 030e58cdd076e798c84755590aaf6237ca8fae821070a59f648b517a30dc6f589d | 00141ba006d3363d2fb2785e8df4e44d3a49908780cb4fb51f6d217c08c021429f | (null) | rhvh5SrgBL5V8oeV9EpDuVszeJSSCEkbPc
            pair private key not hex => 030E58CDD076E798C84755590AAF6237CA8FAE821070A59F648B517A30DC6F589D | foo | (null) | rhvh5SrgBL5V8oeV9EpDuVszeJSSCEkbPc
            pair public key not hex => System.FormatException: Not a hex string: the character at index 1 is not a hex digit.
            pair public key not hex, master => foo | bar | (null) | rUAi7pipxGpYfPNg3LtPcf2ApiS8aw9A93
            pair short public key => System.ArgumentException: The public key and the private key do not belong together. (Parameter 'publicKey')
            pair null public key => System.ArgumentNullException: Value cannot be null. (Parameter 'hex')
            sign => 120000240000000161400000000000000168400000000000000C7321030E58CDD076E798C84755590AAF6237CA8FAE821070A59F648B517A30DC6F589D744630440220358A7910384115B0C601CCC46D142EF456DF96A1979B07F54E4C2B95C9BC77CD022049BDE439BB5CE2FD78BF098335C91F77C363FAF8DAE519E23E3E8A18F2A854D48114830923439D307E642CED308FD91EF701A7BAA74783140000000000000000000000000000000000000001
            sign ed25519 => 120000240000000161400000000000000168400000000000000C7321ED1A7C082846CFF58FF9A892BA4BA2593151CCF1DBA59F37714CC9ED39824AF85F74401A59733B7647A4268BAF9E0C3D976EA6EFED85D5C9DBB1734E92A34DA90C1C8A0BC2647FD7DF9EBB7CED4050B5DAEB6E71D7D00763724E706599F211C16707068114830923439D307E642CED308FD91EF701A7BAA74783140000000000000000000000000000000000000001
            sign pair that does not match => System.ArgumentException: The public key and the private key do not belong together. (Parameter 'publicKey')
            sign without private key => System.ArgumentNullException: Value cannot be null. (Parameter 'hex')
            sign private key not hex => System.FormatException: Not a hex string: the character at index 1 is not a hex digit.
            json System.Text.Json => {}
            json System.Text.Json fields => {"PublicKey":"030E58CDD076E798C84755590AAF6237CA8FAE821070A59F648B517A30DC6F589D","PrivateKey":"00141BA006D3363D2FB2785E8DF4E44D3A49908780CB4FB51F6D217C08C021429F","ClassicAddress":"rhvh5SrgBL5V8oeV9EpDuVszeJSSCEkbPc","Seed":"ssL9dv2W5RK8L3tuzQxYY6EaZhSxW"}
            json XrplJsonOptions => {}
            json Newtonsoft.Json => {"PublicKey":"030E58CDD076E798C84755590AAF6237CA8FAE821070A59F648B517A30DC6F589D","PrivateKey":"00141BA006D3363D2FB2785E8DF4E44D3A49908780CB4FB51F6D217C08C021429F","ClassicAddress":"rhvh5SrgBL5V8oeV9EpDuVszeJSSCEkbPc","Seed":"ssL9dv2W5RK8L3tuzQxYY6EaZhSxW"}
            json Newtonsoft.Json without private key => {"PublicKey":"030E58CDD076E798C84755590AAF6237CA8FAE821070A59F648B517A30DC6F589D","PrivateKey":null,"ClassicAddress":"rhvh5SrgBL5V8oeV9EpDuVszeJSSCEkbPc","Seed":null}
            ToString => Xrpl.Wallet.XrplWallet
            """;

        private const string ExpectedWithSecp256k1AsDefault = """
            entropy => 03779888E2EE1AE320947C7FF3DAB3DDE278160BBE9E6009B8CA9ABC18AEFAD018 | 00AEDC89EC6650F7337352EE2E00EED7BE07EE814661E40BB989E6DC7DF6CABA7B | spornC7AyppY31WQZdV8qWqUHwvF8 | rU6Q8MoBHeNHbNRf8HxJAiF8zD2DHSY11c
            entropy ed25519 => EDC0E9091484CF49C0DA316D23E0F0AB90EDE279272A18B54B663CB4726CF4E392 | ED4D5C17FF809546CE23E6BB8A4DB04922C807EBA2704F4D3DED92AB28A9470384 | sEdSPzn2wAY7fq7uEd788r8sMZ7S35t | rLRPKri7jRHiRKwiMbkjoqUESnePGHVhTC
            text => 0387CBDC8CB1E7D0AFEF3E8531A3AE2C9431833A98A911690DAFFF30D747001EF7 | 008C8C95DFACEE6C08AC9FA1887416DA61FEF34DCC9F7E911C0DDB10C51E695BF6 | shFGTsBMM6b6VHj4GsDoR5r2vCqk6 | r4msVFZiYvTeYeS8uXkEjtPDGTudYQY6mq
            text ed25519 => ED606AB06B28F07E271D74C5FFA9B155B4C6EB89F6E0229AC137FF40EA3F3B59DA | ED05AF5E30A75D3B8603ABDC21EEA885E33997F11C9700FE2CC526AEDD42B418B7 | sEd7RESA1LA9gzqK7bBUWp4NXzvTd83 | rHwGrwWiKP9C4Gx2r21BdvphRheAGzzEJV
            numbers null algorithm => 02D6AC8DFB430234AB9E6B03C47BE1F8A63DB4096A51E52CF37CC8CAB424E7797C | 00FC5D3ACE7236F40683947E68575316959D07C2425EE12F41E534EA4295BABFAA | snjnsXBywtRUzVQagnjfXHwo97x1E | rNUhe55ffGjezrVwTQfpL73aP5qKdofZMy
            seed => ED06C6F0F497E32601F4040392D8DD31A1AD00068B0F194A241E2FAD5D921F9D8A | ED8496440B88FE5F12A5903228DB662064498E5A7A34855A411EDF89675AAC8CCD | sEdVaw4m9W3H3ou3VnyvDwvPAP5BEz1 | rD1eBFG6zousm9EZjQrW5F8B1vmXiK39Y4
            generate => ED ED sEd
            null entropy => secp256k1 00 s
            unknown default, entropy => System.InvalidOperationException: Can't find version with name foo
            unknown default, text => System.InvalidOperationException: Can't find version with name foo
            null default, entropy => System.InvalidOperationException: Can't find version with name
            """;

        [TestMethod]
        public void TestURecording_IsWhatThePublishedWalletGives()
        {
            List<string> actual = new List<string>();
            void Record(string name, Func<XrplWallet> make) => actual.Add($"{name} => {Describe(() => Show(make()))}");
            void RecordText(string name, Func<string> make) => actual.Add($"{name} => {Describe(make)}");

            Record("seed secp256k1", () => XrplWallet.FromSeed(Seed));
            Record("seed ed25519", () => XrplWallet.FromSeed(EdSeed));
            Record("seed secp256k1 as ed25519", () => XrplWallet.FromSeed(Seed, null, "ed25519"));
            Record("seed ed25519 as secp256k1", () => XrplWallet.FromSeed(EdSeed, null, "secp256k1"));
            Record("seed unknown algorithm", () => XrplWallet.FromSeed(EdSeed, null, "foo"));
            Record("seed algorithm in upper case", () => XrplWallet.FromSeed(EdSeed, null, "ED25519"));
            Record("seed empty algorithm", () => XrplWallet.FromSeed(EdSeed, null, ""));
            Record("seed master", () => XrplWallet.FromSeed(Seed, Master));
            Record("seed null", () => XrplWallet.FromSeed(null));
            Record("seed empty", () => XrplWallet.FromSeed(""));
            Record("seed too short", () => XrplWallet.FromSeed("ssL"));
            Record("seed bad checksum", () => XrplWallet.FromSeed("ssL9dv2W5RK8L3tuzQxYY6EaZhSxX"));
            Record("seed illegal character", () => XrplWallet.FromSeed("ssL9dv2W5RK8L3tuzQxYY6EaZhSx0"));
            Record("seed trailing space", () => XrplWallet.FromSeed(Seed + " "));
            Record("seed is an address", () => XrplWallet.FromSeed(Master));

            Record("private key secp256k1", () => XrplWallet.FromPrivateKey(PrivateKey));
            Record("private key ed25519", () => XrplWallet.FromPrivateKey(EdPrivateKey));
            Record("private key without prefix", () => XrplWallet.FromPrivateKey(PrivateKey[2..]));
            Record("private key lower case", () => XrplWallet.FromPrivateKey(PrivateKey.ToLowerInvariant()));
            Record("private key ed25519 lower case", () => XrplWallet.FromPrivateKey(EdPrivateKey.ToLowerInvariant()));
            Record("private key with spaces", () => XrplWallet.FromPrivateKey(" " + PrivateKey.Insert(10, " ") + "\n"));
            Record("private key 34 bytes with leading zeros", () => XrplWallet.FromPrivateKey("00" + PrivateKey));
            Record("private key 32 bytes that start with ED", () => XrplWallet.FromPrivateKey(EdPrivateKey[..64]));
            Record("private key one byte", () => XrplWallet.FromPrivateKey("07"));
            Record("private key highest scalar", () => XrplWallet.FromPrivateKey("00" + ScalarBelowOrder));
            Record("private key master", () => XrplWallet.FromPrivateKey(PrivateKey, Master));
            Record("private key null", () => XrplWallet.FromPrivateKey(null));
            Record("private key empty", () => XrplWallet.FromPrivateKey(""));
            Record("private key not hex", () => XrplWallet.FromPrivateKey("00zz"));
            Record("private key odd digits", () => XrplWallet.FromPrivateKey(PrivateKey[1..]));
            Record("private key zero", () => XrplWallet.FromPrivateKey(new string('0', 66)));
            Record("private key curve order", () => XrplWallet.FromPrivateKey("00" + CurveOrder));
            Record("private key unknown prefix", () => XrplWallet.FromPrivateKey("01" + PrivateKey[2..]));
            Record("private key ed25519 too long", () => XrplWallet.FromPrivateKey(EdPrivateKey + "00"));
            Record("private key is a seed", () => XrplWallet.FromPrivateKey(Seed));

            Record("entropy default", () => XrplWallet.FromEntropy(Entropy(16)));
            Record("entropy zero", () => XrplWallet.FromEntropy(new byte[16]));
            Record("entropy ed25519", () => XrplWallet.FromEntropy(Entropy(16), null, "ed25519"));
            Record("entropy secp256k1", () => XrplWallet.FromEntropy(Entropy(16), null, "secp256k1"));
            Record("entropy master", () => XrplWallet.FromEntropy(Entropy(16), Master));
            Record("entropy unknown algorithm", () => XrplWallet.FromEntropy(Entropy(16), null, "foo"));
            Record("entropy 15 bytes", () => XrplWallet.FromEntropy(Entropy(15)));
            Record("entropy 17 bytes", () => XrplWallet.FromEntropy(Entropy(17), null, "secp256k1"));
            Record("entropy empty", () => XrplWallet.FromEntropy(Array.Empty<byte>()));
            Record("entropy 15 bytes and unknown algorithm", () => XrplWallet.FromEntropy(Entropy(15), null, "foo"));

            Record("bip39", () => XrplWallet.FromMnemonic(Bip39));
            Record("bip39 24 words", () => XrplWallet.FromMnemonic(string.Join(" ", Enumerable.Repeat("abandon", 23)) + " art"));
            Record("bip39 encoding bip39", () => XrplWallet.FromMnemonic(Bip39, encoding: "bip39"));
            Record("bip39 unknown encoding", () => XrplWallet.FromMnemonic(Bip39, encoding: "foo"));
            Record("bip39 ed25519", () => XrplWallet.FromMnemonic(Bip39, algorithm: "ed25519"));
            Record("bip39 unknown algorithm", () => XrplWallet.FromMnemonic(Bip39, algorithm: "foo"));
            Record("bip39 path", () => XrplWallet.FromMnemonic(Bip39, derivationPath: "m/44'/144'/1'/0/7"));
            Record("bip39 passphrase", () => XrplWallet.FromMnemonic(Bip39, passphrase: "p\u00e4ss phrase"));
            Record("bip39 empty passphrase", () => XrplWallet.FromMnemonic(Bip39, passphrase: ""));
            Record("bip39 master", () => XrplWallet.FromMnemonic(Bip39, Master));
            Record("bip39 upper case", () => XrplWallet.FromMnemonic(Bip39.ToUpperInvariant()));
            Record("bip39 extra spaces", () => XrplWallet.FromMnemonic("  " + Bip39.Replace(" ", "  ") + " "));
            Record("bip39 spanish", () => XrplWallet.FromMnemonic(string.Join(" ", Enumerable.Repeat("\u00e1baco", 11)) + " abierto"));
            Record("bip39 null", () => XrplWallet.FromMnemonic(null));
            Record("bip39 empty", () => XrplWallet.FromMnemonic(""));
            Record("bip39 11 words", () => XrplWallet.FromMnemonic(Bip39[..Bip39.LastIndexOf(' ')]));
            Record("bip39 13 words", () => XrplWallet.FromMnemonic(Bip39 + " quote"));
            Record("bip39 bad checksum", () => XrplWallet.FromMnemonic(Bip39.Replace("quote", "abandon")));
            Record("bip39 unknown word", () => XrplWallet.FromMnemonic(Bip39.Replace("quote", "notaword")));
            Record("bip39 bad path", () => XrplWallet.FromMnemonic(Bip39, derivationPath: "m/foo"));
            Record("bip39 empty path", () => XrplWallet.FromMnemonic(Bip39, derivationPath: ""));

            Record("rfc1751 default", () => XrplWallet.FromMnemonic(Rfc1751, encoding: "rfc1751"));
            Record("rfc1751 ed25519", () => XrplWallet.FromMnemonic(Rfc1751, encoding: "rfc1751", algorithm: "ed25519"));
            Record("rfc1751 secp256k1", () => XrplWallet.FromMnemonic(Rfc1751, encoding: "rfc1751", algorithm: "secp256k1"));
            Record("rfc1751 unknown algorithm", () => XrplWallet.FromMnemonic(Rfc1751, encoding: "rfc1751", algorithm: "foo"));
            Record("rfc1751 lower case", () => XrplWallet.FromMnemonic(Rfc1751.ToLowerInvariant(), encoding: "rfc1751"));
            Record("rfc1751 path and passphrase", () => XrplWallet.FromMnemonic(Rfc1751, null, "m/foo", "rfc1751", null, "x"));
            Record("rfc1751 master", () => XrplWallet.FromMnemonic(Rfc1751, Master, encoding: "rfc1751"));
            Record("rfc1751 encoding in upper case", () => XrplWallet.FromMnemonic(Rfc1751, encoding: "RFC1751"));
            Record("rfc1751 null", () => XrplWallet.FromMnemonic(null, encoding: "rfc1751"));
            Record("rfc1751 empty", () => XrplWallet.FromMnemonic("", encoding: "rfc1751"));
            Record("rfc1751 6 words", () => XrplWallet.FromMnemonic("CAB BETH HANK BIRD MEND SIGN", encoding: "rfc1751"));
            Record("rfc1751 11 words", () => XrplWallet.FromMnemonic(Rfc1751[..Rfc1751.LastIndexOf(' ')], encoding: "rfc1751"));
            Record("rfc1751 11 words and the word A", () => XrplWallet.FromMnemonic(Rfc1751[..Rfc1751.LastIndexOf(' ')] + " A", encoding: "rfc1751"));
            Record("rfc1751 18 words", () => XrplWallet.FromMnemonic(Rfc1751 + " CAB BETH HANK BIRD MEND SIGN", encoding: "rfc1751"));
            Record("rfc1751 parity", () => XrplWallet.FromMnemonic(Rfc1751.Replace("SIGN", "SILK"), encoding: "rfc1751"));
            Record("rfc1751 unknown word", () => XrplWallet.FromMnemonic(Rfc1751.Replace("STUB", "NOTAWORD"), encoding: "rfc1751"));

            Record("numbers default", () => XrplWallet.FromXummNumbers(Numbers.Split(' ')));
            Record("numbers ed25519", () => XrplWallet.FromXummNumbers(Numbers.Split(' '), "ed25519"));
            Record("numbers null algorithm", () => XrplWallet.FromXummNumbers(Numbers.Split(' '), null));
            Record("numbers unknown algorithm", () => XrplWallet.FromXummNumbers(Numbers.Split(' '), "foo"));
            Record("numbers master", () => XrplWallet.FromXummNumbers(Numbers.Split(' '), "secp256k1", Master));
            Record("numbers null", () => XrplWallet.FromXummNumbers(null));
            Record("numbers 7", () => XrplWallet.FromXummNumbers(Numbers.Split(' ')[1..]));
            Record("numbers bad checksum", () => XrplWallet.FromXummNumbers(Numbers.Replace("556863", "556862").Split(' ')));
            Record("numbers null element", () => XrplWallet.FromXummNumbers(new string[8]));
            Record("numbers value above 65535", () => XrplWallet.FromXummNumbers(Numbers.Replace("556863", "655360").Split(' ')));

            Record("secret string default", () => XrplWallet.FromSecretString(Numbers));
            Record("secret string ed25519", () => XrplWallet.FromSecretString(Numbers, "ed25519"));
            Record("secret string null algorithm", () => XrplWallet.FromSecretString(Numbers, null));
            Record("secret string whitespace", () => XrplWallet.FromSecretString("\t" + Numbers.Replace(" ", " \r\n") + " "));
            Record("secret string null", () => XrplWallet.FromSecretString(null));
            Record("secret string empty", () => XrplWallet.FromSecretString(""));
            Record("secret string 7", () => XrplWallet.FromSecretString(Numbers[7..]));
            Record("secret string bad checksum", () => XrplWallet.FromSecretString(Numbers.Replace("556863", "556862")));

            const string text = "  Random TEXT\r\nfor \t a\rnew\u00a0w\u00c4llet \u00df ";
            foreach (TextWalletKdf kdf in new[] { TextWalletKdf.Sha256, TextWalletKdf.Pbkdf2 })
            {
                Record($"text {kdf}", () => XrplWallet.FromNormalizedText(text, kdf: kdf));
                Record($"text {kdf} salt", () => XrplWallet.FromNormalizedText(text, " s\u00c4lt ", kdf: kdf));
                Record($"text {kdf} blank salt", () => XrplWallet.FromNormalizedText(text, "  ", kdf: kdf));
                Record($"text {kdf} case sensitive", () => XrplWallet.FromNormalizedText(text, "salt", false, kdf: kdf));
                Record($"text {kdf} secp256k1", () => XrplWallet.FromNormalizedText(text, "salt", true, "secp256k1", kdf: kdf));
                Record($"text {kdf} ed25519 master", () => XrplWallet.FromNormalizedText(text, "salt", true, "ed25519", Master, kdf));
                Record($"text {kdf} empty", () => XrplWallet.FromNormalizedText("", kdf: kdf));
            }
            Record("text null", () => XrplWallet.FromNormalizedText(null));
            Record("text unknown algorithm", () => XrplWallet.FromNormalizedText(text, algorithm: "foo"));
            Record("text unknown kdf", () => XrplWallet.FromNormalizedText(text, kdf: (TextWalletKdf)7));
            Record("text null and unknown kdf", () => XrplWallet.FromNormalizedText(null, kdf: (TextWalletKdf)7));

            Record("pair", () => new XrplWallet(PublicKey, PrivateKey));
            Record("pair seed", () => new XrplWallet(PublicKey, PrivateKey, null, Seed));
            Record("pair that does not match", () => new XrplWallet(PublicKey, EdPrivateKey));
            Record("pair without private key", () => new XrplWallet(PublicKey, null));
            Record("pair lower case", () => new XrplWallet(PublicKey.ToLowerInvariant(), PrivateKey.ToLowerInvariant()));
            Record("pair private key not hex", () => new XrplWallet(PublicKey, "foo"));
            Record("pair public key not hex", () => new XrplWallet("foo", PrivateKey));
            Record("pair public key not hex, master", () => new XrplWallet("foo", "bar", Master));
            Record("pair short public key", () => new XrplWallet("0102", PrivateKey));
            Record("pair null public key", () => new XrplWallet(null, PrivateKey));

            RecordText("sign", () => Sign(new XrplWallet(PublicKey, PrivateKey)));
            RecordText("sign ed25519", () => Sign(new XrplWallet(EdPublicKey, EdPrivateKey)));
            RecordText("sign pair that does not match", () => Sign(new XrplWallet(PublicKey, EdPrivateKey)));
            RecordText("sign without private key", () => Sign(new XrplWallet(PublicKey, null)));
            RecordText("sign private key not hex", () => Sign(new XrplWallet(PublicKey, "foo")));

            XrplWallet wallet = XrplWallet.FromSeed(Seed);
            RecordText("json System.Text.Json", () => JsonSerializer.Serialize(wallet));
            RecordText("json System.Text.Json fields", () => JsonSerializer.Serialize(wallet, new JsonSerializerOptions { IncludeFields = true }));
            RecordText("json XrplJsonOptions", () => JsonSerializer.Serialize(wallet, XrplJsonOptions.Default));
            RecordText("json Newtonsoft.Json", () => Newtonsoft.Json.JsonConvert.SerializeObject(wallet));
            RecordText("json Newtonsoft.Json without private key", () => Newtonsoft.Json.JsonConvert.SerializeObject(new XrplWallet(PublicKey, null)));
            RecordText("ToString", () => wallet.ToString());

            Compare(Expected, actual);
        }

        [TestMethod]
        [DoNotParallelize]
        public void TestURecording_WithAnotherDefaultAlgorithm()
        {
            List<string> actual = new List<string>();
            void Record(string name, Func<XrplWallet> make) => actual.Add($"{name} => {Describe(() => Show(make()))}");

            string saved = XrplWallet.DEFAULT_ALGORITHM;
            try
            {
                XrplWallet.DEFAULT_ALGORITHM = "secp256k1";
                Record("entropy", () => XrplWallet.FromEntropy(Entropy(16)));
                Record("entropy ed25519", () => XrplWallet.FromEntropy(Entropy(16), null, "ed25519"));
                Record("text", () => XrplWallet.FromNormalizedText("text"));
                Record("text ed25519", () => XrplWallet.FromNormalizedText("text", algorithm: "ed25519"));
                Record("numbers null algorithm", () => XrplWallet.FromXummNumbers(Numbers.Split(' '), null));
                Record("seed", () => XrplWallet.FromSeed(EdSeed));
                actual.Add($"generate => {Kind(XrplWallet.Generate())}");
                actual.Add($"null entropy => {Kind(XrplWallet.FromEntropy(null))}");

                XrplWallet.DEFAULT_ALGORITHM = "foo";
                Record("unknown default, entropy", () => XrplWallet.FromEntropy(Entropy(16)));
                Record("unknown default, text", () => XrplWallet.FromNormalizedText("text"));

                XrplWallet.DEFAULT_ALGORITHM = null;
                Record("null default, entropy", () => XrplWallet.FromEntropy(Entropy(16)));
            }
            finally
            {
                XrplWallet.DEFAULT_ALGORITHM = saved;
            }

            Compare(ExpectedWithSecp256k1AsDefault, actual);
        }

        [TestMethod]
        public void TestURecording_GeneratedWallets()
        {
            Assert.AreEqual("ED ED sEd", Kind(XrplWallet.Generate()));
            Assert.AreEqual("ED ED sEd", Kind(XrplWallet.Generate("ed25519")));
            Assert.AreEqual("secp256k1 00 s", Kind(XrplWallet.Generate("secp256k1")));
            Assert.AreEqual("secp256k1 00 s", Kind(XrplWallet.FromEntropy(null, null, "secp256k1")));
            Assert.AreNotEqual(XrplWallet.Generate().Seed, XrplWallet.Generate().Seed);
        }

        private static byte[] Entropy(int length) => Enumerable.Range(1, length).Select(i => (byte)(i * 7)).ToArray();

        private static string Sign(XrplWallet wallet) =>
            wallet.Sign(new Dictionary<string, object>
            {
                ["TransactionType"] = "Payment",
                ["Account"] = Master,
                ["Destination"] = "rrrrrrrrrrrrrrrrrrrrBZbvji",
                ["Amount"] = "1",
                ["Fee"] = "12",
                ["Sequence"] = 1u,
            }).TxBlob;

        private static string Show(XrplWallet wallet) =>
            string.Join(" | ", Text(wallet.PublicKey), Text(wallet.PrivateKey), Text(wallet.Seed), Text(wallet.ClassicAddress));

        private static string Kind(XrplWallet wallet) =>
            $"{(wallet.PublicKey.StartsWith("ED", StringComparison.Ordinal) ? "ED" : "secp256k1")} {wallet.PrivateKey[..2]} {(wallet.Seed.StartsWith("sEd", StringComparison.Ordinal) ? "sEd" : "s")}";

        private static string Text(string value) => value ?? "(null)";

        private static string Describe(Func<string> make)
        {
            string result;
            try
            {
                result = make();
            }
            catch (Exception e)
            {
                result = $"{e.GetType().FullName}: {e.Message}";
                for (Exception inner = e.InnerException; inner != null; inner = inner.InnerException)
                {
                    result += $" <- {inner.GetType().FullName}: {inner.Message}";
                }
            }

            // Messages of the runtime hold the line break of the operating system, and editors strip a
            // space at the end of a line in this file.
            return result.Replace("\r\n", "\n").Replace("\n", "\\n").TrimEnd();
        }

        private static void Compare(string expected, List<string> actual)
        {
            string[] lines = expected.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries);
            StringBuilder differences = new StringBuilder();
            for (int i = 0; i < Math.Max(lines.Length, actual.Count); i++)
            {
                string was = i < lines.Length ? lines[i] : "(no line)";
                string now = i < actual.Count ? actual[i] : "(no line)";
                if (!string.Equals(was, now, StringComparison.Ordinal))
                {
                    differences.Append("\nwas: ").Append(was).Append("\nnow: ").Append(now);
                }
            }

            if (differences.Length > 0)
            {
                Assert.Fail(differences.ToString());
            }
        }
    }
}
