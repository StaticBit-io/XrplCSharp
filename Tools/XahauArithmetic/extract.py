# Cuts the arithmetic out of the sources of the node, unchanged, so that it compiles without the rest of the node.
#
#   python3 extract.py <xahaud sources> <out.cpp>
#
# The sources of xahaud are under the ISC License: Xahau/Protocol/xahaud/LICENSE.md. They are read, not kept here.
#
# Every function body comes from the sources. What the bodies need around them - the declaration of STAmount without
# serialization and ledger objects - is in stubs/, and main.inc calls them.
import sys

src, out = sys.argv[1], sys.argv[2]


def read(path):
    with open(src + '/' + path, encoding='utf-8') as f:
        return f.read()


st = read('src/libxrpl/protocol/STAmount.cpp')
q = read('src/libxrpl/protocol/Quality.cpp')
x = read('include/xrpl/protocol/XRPAmount.h')


def cut(s, a, b):
    """From a up to b; to the end of the file without b."""
    i = s.index(a)
    return s[i:s.index(b, i + 1)] if b else s[i:]


def fn(s, a):
    """One function: from its first line to the first closing brace at the start of a line."""
    i = s.index(a)
    return s[i:s.index('\n}\n', i) + 3]


parts = [
    '#include <xrpl/protocol/STAmount.h>\nnamespace ripple {\n'
    'bool getSTAmountCanonicalizeSwitchover() { return true; }\n'
    'static std::uint64_t const maxMPTokenAmount = 0x7FFFFFFFFFFFFFFFull;\n',
    cut(st, 'static const std::uint64_t tenTo14 ', 'STAmount::STAmount(SerialIter'),
    cut(st, 'XRPAmount\nSTAmount::xrp() const', '//------'),
    cut(st, 'STAmount\noperator+(STAmount const& v1', '//------'),
    fn(st, 'std::uint64_t\ngetRate('),
    fn(st, 'void\nSTAmount::canonicalize()'),
    fn(st, 'void\nSTAmount::set(std::int64_t v)'),
    fn(st, 'STAmount\namountFromQuality('),
    fn(st, 'bool\noperator==(STAmount const& lhs'),
    fn(st, 'bool\noperator<(STAmount const& lhs'),
    cut(st, 'STAmount\noperator-(STAmount const& value)', None).rsplit('}  // namespace ripple', 1)[0],
    cut(q, 'template <STAmount (\n    *DivRoundFunc)', 'Quality\nQuality::round'),
    fn(q, 'Quality\nQuality::round'),
    fn(x, 'inline XRPAmount\nmulRatio('),
    '#include "main.inc"\n}\nint main(int c, char** v) { return ripple::run(c > 1 ? std::atoi(v[1]) : 2000); }\n',
]
with open(out, 'w', encoding='utf-8', newline='\n') as f:
    f.write('\n'.join(parts))
