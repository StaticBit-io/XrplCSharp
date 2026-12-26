;; Emits the transaction that the hook parameter T of the originating transaction describes: its
;; TransactionType and the fields of that type, serialized. prepare adds the Account of the hook,
;; the Fee, the sequence, the ledger window and the EmitDetails. A transaction without T passes,
;; which includes the emitted one when the hook runs on it. A transaction that emit refuses is
;; refused with the error code of emit.
(module
  (import "env" "_g" (func $_g (param i32 i32) (result i32)))
  (import "env" "accept" (func $accept (param i32 i32 i64) (result i64)))
  (import "env" "rollback" (func $rollback (param i32 i32 i64) (result i64)))
  (import "env" "otxn_param" (func $otxn_param (param i32 i32 i32 i32) (result i64)))
  (import "env" "etxn_reserve" (func $etxn_reserve (param i32) (result i64)))
  (import "env" "prepare" (func $prepare (param i32 i32 i32 i32) (result i64)))
  (import "env" "emit" (func $emit (param i32 i32 i32 i32) (result i64)))
  (memory 1)
  ;; 0 to 255 the template, 512 to 543 the hash of the emitted transaction, 1024 on the transaction.
  (data (i32.const 400) "T")
  (data (i32.const 416) "not prepared")
  (data (i32.const 448) "not emitted")
  (func (export "hook") (param $reserved i32) (result i64)
    (local $length i64)
    (local $size i64)
    (local $result i64)
    (drop (call $_g (i32.const 1) (i32.const 1)))
    (local.set $length
      (call $otxn_param (i32.const 0) (i32.const 256) (i32.const 400) (i32.const 1)))
    (if (i64.le_s (local.get $length) (i64.const 0))
      (then
        (drop (call $accept (i32.const 0) (i32.const 0) (i64.const 0)))))
    (drop (call $etxn_reserve (i32.const 1)))
    (local.set $size
      (call $prepare (i32.const 1024) (i32.const 1024) (i32.const 0) (i32.wrap_i64 (local.get $length))))
    (if (i64.lt_s (local.get $size) (i64.const 0))
      (then
        (drop (call $rollback (i32.const 416) (i32.const 12) (local.get $size)))))
    (local.set $result
      (call $emit (i32.const 512) (i32.const 32) (i32.const 1024) (i32.wrap_i64 (local.get $size))))
    (if (i64.lt_s (local.get $result) (i64.const 0))
      (then
        (drop (call $rollback (i32.const 448) (i32.const 11) (local.get $result)))))
    (call $accept (i32.const 0) (i32.const 0) (i64.const 0))))
