#!/usr/bin/env bash
set -euo pipefail
url="${1:-http://127.0.0.1:5105/}"
genesis=.ci-config/xahau-genesis.json
root=rHb9CJAWyB4rj91VRWn96DkukG4bwdtyTh
seed=snoPBrXtMeMyMHUVTgbuqAfg1SUTb
rpc() { curl -sf --max-time 20 "$url" -d "$1"; }
fail() { echo "FAIL: $*"; exit 1; }
seq_now() { rpc '{"method":"ledger","params":[{"ledger_index":"validated"}]}' | jq -r '.result.ledger_index // .result.ledger.ledger_index'; }
amendments() { rpc '{"method":"ledger_entry","params":[{"index":"7DB0788C020F02780A673DC74757F23823FA3014C1866E72CC4CD8B226CD6EF4","ledger_index":"validated"}]}' | jq -S '.result.node.Amendments|sort'; }
fees() { rpc '{"method":"ledger_entry","params":[{"index":"4BC50C9B0D8515D3EAAE1E74B29A95804346C491EE1A95BF25E4AAB854A6A651","ledger_index":"validated"}]}' | jq -c '.result.node'; }
account() { rpc "{\"method\":\"account_info\",\"params\":[{\"account\":\"$1\",\"ledger_index\":\"validated\"}]}" | jq -c '.result.account_data // .result.error'; }
for i in $(seq 1 60); do rpc '{"method":"server_info"}' >/dev/null 2>&1 && break; sleep 1; done
echo "== server_info after ${i}s"
rpc '{"method":"server_info"}' | tee si.json | jq -c '.result.info|{build_version,network_id,server_state,complete_ledgers,amendment_blocked,warnings,load:.load.threads}'; jq -c '.result.warnings' si.json
[ "$(jq .result.info.network_id si.json)" = 21337 ] || fail network_id
echo "== definitions"
rpc '{"method":"server_definitions"}' | jq '.result' > sd.json
jq -c '{native_currency_code,hash,keys:keys}' sd.json
[ "$(jq -r .native_currency_code sd.json)" = XAH ] || fail native
jq -S '. as $n|input|with_entries(.value=($n[.key]))' sd.json Tests/Xrpl.BinaryCodec.Test/Fixtures/XahauDefinitions.json > a.json
jq -S . Tests/Xrpl.BinaryCodec.Test/Fixtures/XahauDefinitions.json > b.json
cmp a.json b.json && echo "static definitions equal the fixture"
echo "== amendments"
amendments > am.json; jq length am.json
jq -S '.ledger.accountState[]|select(.LedgerEntryType=="Amendments").Amendments|sort' $genesis | cmp - am.json && echo "Amendments object equals genesis file"
rpc '{"method":"feature"}' | jq -c '[.result.features[]|select(.enabled and .supported!=true)]|"enabled but unsupported: \(length)"'
echo "== closing"
a=$(seq_now); sleep 13; b=$(seq_now); echo "validated $a -> $b"; [ "$b" -gt "$a" ] || fail "ledgers do not close"
fees; account $root
new() { rpc '{"method":"wallet_propose","params":[{"key_type":"secp256k1"}]}' | jq -r '.result|"\(.account_id) \(.master_seed)"'; }
pay() { # from seed to drops
  h=$(rpc "{\"method\":\"submit\",\"params\":[{\"secret\":\"$2\",\"tx_json\":{\"TransactionType\":\"Payment\",\"Account\":\"$1\",\"Destination\":\"$3\",\"Amount\":\"$4\"}}]}" | tee sub.json | jq -r .result.tx_json.hash)
  jq -c '.result|{engine_result,error,error_message,NetworkID:.tx_json.NetworkID,Fee:.tx_json.Fee,Sequence:.tx_json.Sequence}' sub.json
  for i in $(seq 1 15); do t=$(rpc "{\"method\":\"tx\",\"params\":[{\"transaction\":\"$h\"}]}"); [ "$(jq -r .result.validated <<<"$t")" = true ] && break; sleep 1; done
  jq -c '.result|{validated,ledger_index,result:.meta.TransactionResult,delivered:.meta.delivered_amount}' <<<"$t"
  [ "$(jq -r .result.meta.TransactionResult <<<"$t")" = tesSUCCESS ] || fail "payment $h"
}
echo "== payments"
read -r A As < <(new); read -r B Bs < <(new)
pay $root $seed $A 50000000
pay $A "$As" $B 10000000
account $A; account $B
echo "== past the flag ledger"
while [ "$(seq_now)" -lt 262 ]; do rpc '{"method":"ledger_accept"}' >/dev/null; done
seq_now; fees; account $root
amendments | cmp - am.json && echo "Amendments unchanged after the flag ledger"
fees | jq -e '(.ReserveBase // .ReserveBaseDrops|tonumber)==1000000 and (.ReserveIncrement // .ReserveIncrementDrops|tonumber)==200000' || fail "fees moved"
pay $root $seed $A 1000000
echo PROVEN
