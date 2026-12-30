;; Writes one new state entry per transaction, under the id of the transaction that it runs for. It reads no
;; parameter, so that it also runs after the engine, where an account collects and the transaction is of another one.
(module
  (import "env" "_g" (func $_g (param i32 i32) (result i32)))
  (import "env" "accept" (func $accept (param i32 i32 i64) (result i64)))
  (import "env" "rollback" (func $rollback (param i32 i32 i64) (result i64)))
  (import "env" "otxn_id" (func $otxn_id (param i32 i32 i32) (result i64)))
  (import "env" "state_set" (func $state_set (param i32 i32 i32 i32) (result i64)))
  (memory 1)
  ;; 0 to 31 hold the id, which is both the key and the data of the entry.
  (data (i32.const 48) "state not written")
  (func (export "hook") (param $reserved i32) (result i64)
    (drop (call $_g (i32.const 1) (i32.const 1)))
    (if (i64.ne (call $otxn_id (i32.const 0) (i32.const 32) (i32.const 0)) (i64.const 32))
      (then
        (drop (call $rollback (i32.const 48) (i32.const 17) (i64.const 0)))))
    (if (i64.lt_s
          (call $state_set (i32.const 0) (i32.const 32) (i32.const 0) (i32.const 32))
          (i64.const 0))
      (then
        (drop (call $rollback (i32.const 48) (i32.const 17) (i64.const 0)))))
    (call $accept (i32.const 0) (i32.const 0) (i64.const 0))))
