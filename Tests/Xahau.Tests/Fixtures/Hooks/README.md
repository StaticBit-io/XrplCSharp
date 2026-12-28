# Test hooks

Small hooks for the integration tests. `HookFixtures` installs them.

| Hook | Source | What it does |
|------|--------|--------------|
| `accept.wasm` | `accept.c` | Accepts every transaction. |
| `reject.wasm` | `reject.wat` | Refuses every transaction with the text `refused by test hook`. |
| `state.wasm` | `state.wat` | Writes one state entry per transaction. The key is the value of the transaction's hook parameter `K`, 1 to 32 bytes, and the entry holds the same bytes. A transaction without a usable `K` is refused. |
| `count.wasm` | `count.wat` | Writes a new state entry for each transaction, under the id of that transaction. It reads no parameter, so it also writes where it runs after the engine. |
| `emit.wasm` | `emit.wat` | Emits the transaction of the parameter `T`: its type and fields, to which `prepare` adds the rest. |
| `foreign.wasm` | `foreign.wat` | Writes a state entry into the namespace of the account in the parameter `A`, which needs a grant. |
| `big.wasm` | `big.wat` | Writes a state entry of as many bytes as the parameter `L` says. |
| `sto.wasm` | `sto.wat` | Ends with what `sto_validate` says about the parameter `V`. |
| `divide.wasm` | `divide.wat` | Divides 2 by the parameter `D` with `float_divide`. |
| `dice.wasm` | `dice.wat` | Calls `dice`. |
| `silent.wasm` | `silent.wat` | Returns without `accept` or `rollback`. |
| `nested32.wasm`, `nested33.wasm` | `.wat` of the same name | Accept from inside 32 and 33 nested blocks. |

A transaction without the parameter of `emit`, `foreign`, `big`, `sto` or `divide` passes.

## Where the bytes come from

`accept.wasm` was not built here. Its bytes and its source are copied from `src/test/app/SetHook_wasm.h` of `xahaud` `2026.12.7-release+4453`, commit `22678ca`, where they are one entry; `SetHook_test.cpp` calls it `accept_wasm`. According to `build_test_hooks.sh` in the same folder, the Xahau project builds that file with `wasmcc` and `hook-cleaner`.

`reject.wat` is the hook with the text `Hook Rejected` from the same file, `rollback_wasm`, rewritten as WebAssembly text with the new message. `state.wat` and the other `.wat` files were written for this repository. All are built with `wat2wasm` 1.0.34 from the Ubuntu 24.04 package `wabt`. From the root of the repository:

```bash
docker run --rm -v "$PWD/Tests/Xahau.Tests/Fixtures/Hooks:/hooks" -w /hooks ubuntu:24.04 sh -ec '
  apt-get update && apt-get install -y wabt
  for hook in reject state count emit foreign big sto divide dice silent nested32 nested33; do
    wat2wasm $hook.wat -o $hook.wasm
  done'
```

The SHA-256 of the files:

```text
0e9b5af6e691fd29473e74112a18a18cc53f4a893aa8ce4e3f3da1d3b60625c6  accept.wasm
bd2b2f012f7e2aba6d7fc3e0aafd32cffd4ef2b54f33592669ca4a3868d8b7ff  reject.wasm
3cbd54b05fb3d7ac9bbacfc1cebb949d6b865946a62da574413bfcb86e5d86d2  state.wasm
40f7e9cb236f0fc42bc4f13dc6856edb550f33a31ac36252a45dbde0c30a32cc  count.wasm
d86fba5c090f4c93b6fabb865036cf01a2730fcb4cf6d38ede4e0618ec39ef5d  emit.wasm
1ed4df5edfbb0cb27a336884406894a3fdc06cef37b4b7438fff093549ac9da7  foreign.wasm
478ba7191a6359130e354595ea6b39b2aaf9631cfca511ecfb5ac8cfa4a604be  big.wasm
e3325def6de1f7caf92c06dbce1ea32488604ca0441968747234a80868571170  sto.wasm
25d4516b1f9c834f9a26d808f0a6a6cb0a66de9e408edbe83c7e564e881777c2  divide.wasm
861e19bedfbc72ce7de3a499853659fc58d31e01d20801ecd89faccfbb0a5833  dice.wasm
3559893d8a63ddf0e8f3e42e31a7ddb01719a00288dc2cdd603e7b1c848486c3  silent.wasm
b69535a0c47b8ce5e0cb7d3e2e723dcefdbe40a93b7a6602aa7da3c0a99ae79a  nested32.wasm
efd28e7a9ebbf8611ae2cfede4d874e93499d8df128bd107fbff99a0ec0abd57  nested33.wasm
```

After a change, build the hook again, commit it together with its source and update this list.

`accept.c` and `reject.wat` contain the two licence notices of the code they are taken from.
