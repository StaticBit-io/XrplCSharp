// Excerpt of xahaud's LedgerHandler.h (ISC license), for TestURpcMethodExtractor.
#include <xrpld/rpc/Role.h>

namespace Json {
class Object;
}

namespace ripple {
namespace RPC {

class LedgerHandler
{
public:
    explicit LedgerHandler(JsonContext&);

    static constexpr char name[] = "ledger";

    static constexpr Role role = Role::USER;

    static constexpr Condition condition = NO_CONDITION;
};

}  // namespace RPC
}  // namespace ripple
