;; Asks sto_validate about the hook parameter V of the originating transaction and ends with the
;; answer as its code: 1 is accepted, anything else rolls back with it.
(module
  (import "env" "_g" (func $_g (param i32 i32) (result i32)))
  (import "env" "accept" (func $accept (param i32 i32 i64) (result i64)))
  (import "env" "rollback" (func $rollback (param i32 i32 i64) (result i64)))
  (import "env" "otxn_param" (func $otxn_param (param i32 i32 i32 i32) (result i64)))
  (import "env" "sto_validate" (func $sto_validate (param i32 i32) (result i64)))
  (memory 1)
  (data (i32.const 300) "V")
  (func (export "hook") (param $reserved i32) (result i64)
    (local $length i64)
    (local $result i64)
    (drop (call $_g (i32.const 1) (i32.const 1)))
    (local.set $length
      (call $otxn_param (i32.const 0) (i32.const 256) (i32.const 300) (i32.const 1)))
    (if (i64.le_s (local.get $length) (i64.const 0))
      (then
        (drop (call $accept (i32.const 0) (i32.const 0) (i64.const 0)))))
    (local.set $result
      (call $sto_validate (i32.const 0) (i32.wrap_i64 (local.get $length))))
    (if (i64.ne (local.get $result) (i64.const 1))
      (then
        (drop (call $rollback (i32.const 0) (i32.const 0) (local.get $result)))))
    (call $accept (i32.const 0) (i32.const 0) (local.get $result))))
