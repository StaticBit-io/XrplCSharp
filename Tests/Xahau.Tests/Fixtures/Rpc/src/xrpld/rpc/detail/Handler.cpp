// Excerpt of src/xrpld/rpc/detail/Handler.cpp of xahaud 2026.12.7-release+4453 (ISC license,
// Copyright (c) 2012, 2013 Ripple Labs Inc.), cut down for TestURpcMethodExtractor.

#include <xrpld/rpc/detail/Handler.h>
#include <xrpld/rpc/detail/RPCHelpers.h>
#include <xrpld/rpc/handlers/Handlers.h>
#include <xrpld/rpc/handlers/Version.h>
#include <xrpl/basics/contract.h>

namespace ripple {
namespace RPC {
namespace {

template <typename HandlerImpl>
Handler
handlerFrom()
{
    return {
        HandlerImpl::name,
        &handle<Json::Value, HandlerImpl>,
        HandlerImpl::role,
        HandlerImpl::condition,
        HandlerImpl::minApiVer,
        HandlerImpl::maxApiVer};
}

Handler const handlerArray[]{
    // Some handlers not specified here are added to the table via addHandler()
    // Request-response methods
    {"account_info", byRef(&doAccountInfo), Role::USER, NO_CONDITION},
    {"account_currencies",
     byRef(&doAccountCurrencies),
     Role::USER,
     NO_CONDITION},
    {"hook_validate", byRef(&doHookValidate), Role::USER, NO_CONDITION},
    {"ledger_accept",
     byRef(&doLedgerAccept),
     Role::ADMIN,
     NEEDS_CURRENT_LEDGER},
    {"ledger_header", byRef(&doLedgerHeader), Role::USER, NO_CONDITION, 1, 1},
    //      {   "profile",              byRef (&doProfile), Role::USER,
    //      NEEDS_CURRENT_LEDGER  },
    {"ping", byRef(&doPing), Role::USER, NO_CONDITION},
    // Evented methods
    {"subscribe", byRef(&doSubscribe), Role::USER, NO_CONDITION},
};

class HandlerTable
{
private:
    using handler_table_t = std::multimap<std::string, Handler>;

    template <std::size_t N>
    explicit HandlerTable(const Handler (&entries)[N])
    {
        for (auto const& entry : entries)
        {
            table_.insert({entry.name_, entry});
        }

        // This is where the new-style handlers are added.
        addHandler<LedgerHandler>();
        addHandler<VersionHandler>();
    }

    handler_table_t table_;

    template <class HandlerImpl>
    void
    addHandler()
    {
        table_.insert({HandlerImpl::name, handlerFrom<HandlerImpl>()});
    }
};

}  // namespace
}  // namespace RPC
}  // namespace ripple
