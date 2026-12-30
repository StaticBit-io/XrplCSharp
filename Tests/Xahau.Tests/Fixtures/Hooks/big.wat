;; Writes one state entry under the key "big" whose size in bytes is the hook parameter L of the
;; originating transaction, two bytes, the higher first. The data are zeros. A size that the state
;; scale of the account does not allow rolls back with the error code of state_set. A transaction
;; without L passes.
(module
  (import "env" "_g" (func $_g (param i32 i32) (result i32)))
  (import "env" "accept" (func $accept (param i32 i32 i64) (result i64)))
  (import "env" "rollback" (func $rollback (param i32 i32 i64) (result i64)))
  (import "env" "otxn_param" (func $otxn_param (param i32 i32 i32 i32) (result i64)))
  (import "env" "state_set" (func $state_set (param i32 i32 i32 i32) (result i64)))
  (memory 1)
  ;; 0 and 1 hold the size once it is read; 1024 on stays zero and is the data.
  (data (i32.const 16) "L")
  (data (i32.const 32) "big")
  (data (i32.const 48) "state not written")
  (func (export "hook") (param $reserved i32) (result i64)
    (local $size i32)
    (local $result i64)
    (drop (call $_g (i32.const 1) (i32.const 1)))
    (if (i64.ne (call $otxn_param (i32.const 0) (i32.const 2) (i32.const 16) (i32.const 1)) (i64.const 2))
      (then
        (drop (call $accept (i32.const 0) (i32.const 0) (i64.const 0)))))
    (local.set $size
      (i32.or
        (i32.shl (i32.load8_u (i32.const 0)) (i32.const 8))
        (i32.load8_u (i32.const 1))))
    (local.set $result
      (call $state_set (i32.const 1024) (local.get $size) (i32.const 32) (i32.const 3)))
    (if (i64.lt_s (local.get $result) (i64.const 0))
      (then
        (drop (call $rollback (i32.const 48) (i32.const 17) (local.get $result)))))
    (call $accept (i32.const 0) (i32.const 0) (i64.const 0))))
