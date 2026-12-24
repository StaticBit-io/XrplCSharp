# Test hooks

Three small hooks for the integration tests. `HookFixtures` installs them.

| Hook | Source | What it does |
|------|--------|--------------|
| `accept.wasm` | `accept.c` | Accepts every transaction. |
| `reject.wasm` | `reject.wat` | Refuses every transaction with the text `refused by test hook`. |
| `state.wasm` | `state.wat` | Writes one state entry per transaction. The key is the value of the transaction's hook parameter `K`, 1 to 32 bytes, and the entry holds the same bytes. A transaction without a usable `K` is refused. |

## Where the bytes come from

`accept.wasm` was not built here. Its bytes and its source are copied from `src/test/app/SetHook_wasm.h` of `xahaud` `2026.12.7-release+4453`, commit `22678ca`, where they are one entry; `SetHook_test.cpp` calls it `accept_wasm`. According to `build_test_hooks.sh` in the same folder, the Xahau project builds that file with `wasmcc` and `hook-cleaner`.

`reject.wat` is the hook with the text `Hook Rejected` from the same file, `rollback_wasm`, rewritten as WebAssembly text with the new message. `state.wat` was written for this repository. Both are built with `wat2wasm` 1.0.34 from the Ubuntu 24.04 package `wabt`. From the root of the repository:

```bash
docker run --rm -v "$PWD/Tests/Xahau.Tests/Fixtures/Hooks:/hooks" -w /hooks ubuntu:24.04 sh -ec '
  apt-get update && apt-get install -y wabt
  for hook in reject state; do wat2wasm $hook.wat -o $hook.wasm; done'
```

The SHA-256 of the files:

```text
0e9b5af6e691fd29473e74112a18a18cc53f4a893aa8ce4e3f3da1d3b60625c6  accept.wasm
bd2b2f012f7e2aba6d7fc3e0aafd32cffd4ef2b54f33592669ca4a3868d8b7ff  reject.wasm
3cbd54b05fb3d7ac9bbacfc1cebb949d6b865946a62da574413bfcb86e5d86d2  state.wasm
```

After a change, build the hook again, commit it together with its source and update this list.

`accept.c` and `reject.wat` contain the two licence notices of the code they are taken from.
