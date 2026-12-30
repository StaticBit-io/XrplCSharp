;; Divides 2 by the number in the hook parameter D of the originating transaction, one byte, with
;; float_divide, and accepts with the quotient times 1,000,000 as its code. An error of float_divide
;; rolls back with it. A transaction without D passes.
(module
  (import "env" "_g" (func $_g (param i32 i32) (result i32)))
  (import "env" "accept" (func $accept (param i32 i32 i64) (result i64)))
  (import "env" "rollback" (func $rollback (param i32 i32 i64) (result i64)))
  (import "env" "otxn_param" (func $otxn_param (param i32 i32 i32 i32) (result i64)))
  (import "env" "float_set" (func $float_set (param i32 i64) (result i64)))
  (import "env" "float_divide" (func $float_divide (param i64 i64) (result i64)))
  (import "env" "float_int" (func $float_int (param i64 i32 i32) (result i64)))
  (memory 1)
  (data (i32.const 16) "D")
  (func (export "hook") (param $reserved i32) (result i64)
    (local $quotient i64)
    (drop (call $_g (i32.const 1) (i32.const 1)))
    (if (i64.ne (call $otxn_param (i32.const 0) (i32.const 1) (i32.const 16) (i32.const 1)) (i64.const 1))
      (then
        (drop (call $accept (i32.const 0) (i32.const 0) (i64.const 0)))))
    (local.set $quotient
      (call $float_divide
        (call $float_set (i32.const 0) (i64.const 2))
        (call $float_set (i32.const 0) (i64.load8_u (i32.const 0)))))
    (if (i64.lt_s (local.get $quotient) (i64.const 0))
      (then
        (drop (call $rollback (i32.const 0) (i32.const 0) (local.get $quotient)))))
    (call $accept (i32.const 0) (i32.const 0)
      (call $float_int (local.get $quotient) (i32.const 6) (i32.const 0)))))
