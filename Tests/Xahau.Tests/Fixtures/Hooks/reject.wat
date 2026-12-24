;; Refuses every transaction with the text "refused by test hook".
;;
;; This is the hook with the text "Hook Rejected" of xahaud 2026.12.7-release+4453,
;; src/test/app/SetHook_wasm.h, written as WebAssembly text and with another text. Unlike there,
;; the length leaves out the zero byte at the end. The licence of the original:
;;
;; ISC License
;;
;; Copyright (c) 2011, Arthur Britto, David Schwartz, Jed McCaleb, Vinnie Falco, Bob Way, Eric Lombrozo, Nikolaos D. Bougalis, Howard Hinnant.
;; Copyright (c) 2012-2020, the XRP Ledger developers.
;; Copyright (c) 2020-2024, XRPL Labs.
;;
;; Permission to use, copy, modify, and distribute this software for any
;; purpose with or without fee is hereby granted, provided that the above
;; copyright notice and this permission notice appear in all copies.
;;
;; THE SOFTWARE IS PROVIDED "AS IS" AND THE AUTHOR DISCLAIMS ALL WARRANTIES
;; WITH REGARD TO THIS SOFTWARE INCLUDING ALL IMPLIED WARRANTIES OF
;; MERCHANTABILITY AND FITNESS. IN NO EVENT SHALL THE AUTHOR BE LIABLE FOR
;; ANY SPECIAL, DIRECT, INDIRECT, OR CONSEQUENTIAL DAMAGES OR ANY DAMAGES
;; WHATSOEVER RESULTING FROM LOSS OF USE, DATA OR PROFITS, WHETHER IN AN
;; ACTION OF CONTRACT, NEGLIGENCE OR OTHER TORTIOUS ACTION, ARISING OUT OF
;; OR IN CONNECTION WITH THE USE OR PERFORMANCE OF THIS SOFTWARE.
;;
;; The hooks in that file are generated from SetHook_test.cpp next to it, which has a notice of its own:
;;
;; Copyright (c) 2012-2016 Ripple Labs Inc.
;;
;; Permission to use, copy, modify, and/or distribute this software for any
;; purpose  with  or without fee is hereby granted, provided that the above
;; copyright notice and this permission notice appear in all copies.
;;
;; THE  SOFTWARE IS PROVIDED "AS IS" AND THE AUTHOR DISCLAIMS ALL WARRANTIES
;; WITH  REGARD  TO  THIS  SOFTWARE  INCLUDING  ALL  IMPLIED  WARRANTIES  OF
;; MERCHANTABILITY  AND  FITNESS. IN NO EVENT SHALL THE AUTHOR BE LIABLE FOR
;; ANY  SPECIAL ,  DIRECT, INDIRECT, OR CONSEQUENTIAL DAMAGES OR ANY DAMAGES
;; WHATSOEVER  RESULTING  FROM  LOSS  OF USE, DATA OR PROFITS, WHETHER IN AN
;; ACTION  OF  CONTRACT, NEGLIGENCE OR OTHER TORTIOUS ACTION, ARISING OUT OF
;; OR IN CONNECTION WITH THE USE OR PERFORMANCE OF THIS SOFTWARE.
(module
  (import "env" "_g" (func $_g (param i32 i32) (result i32)))
  (import "env" "rollback" (func $rollback (param i32 i32 i64) (result i64)))
  (memory 1)
  ;; Not at 0: the node takes a text at address 0 for no text.
  (data (i32.const 32) "refused by test hook")
  (func (export "hook") (param $reserved i32) (result i64)
    (drop (call $_g (i32.const 1) (i32.const 1)))
    (call $rollback (i32.const 32) (i32.const 20) (i64.const 0))))
