// Excerpt of xahaud's Version.h (ISC license), for TestURpcMethodExtractor.
#include <xrpld/rpc/detail/RPCHelpers.h>

namespace ripple {
namespace RPC {

class VersionHandler
{
public:
    explicit VersionHandler(JsonContext& c);

    static constexpr char const* name = "version";

    static constexpr Role role = Role::USER;
};

}  // namespace RPC
}  // namespace ripple
