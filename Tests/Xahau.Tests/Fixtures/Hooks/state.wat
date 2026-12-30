;; Writes one state entry per transaction. The key is the value of the parameter K of that
;; transaction (HookParameterName 4B), 1 to 32 bytes, and the data of the entry are the same bytes.
;; The node pads a shorter key with zeros on the left. A transaction without a usable K is
;; refused, so that a test cannot take a missing entry for a written one.
(module
  (import "env" "_g" (func $_g (param i32 i32) (result i32)))
  (import "env" "accept" (func $accept (param i32 i32 i64) (result i64)))
  (import "env" "rollback" (func $rollback (param i32 i32 i64) (result i64)))
  (import "env" "otxn_param" (func $otxn_param (param i32 i32 i32 i32) (result i64)))
  (import "env" "state_set" (func $state_set (param i32 i32 i32 i32) (result i64)))
  (memory 1)
  ;; 0 to 31 hold the key once it is read.
  (data (i32.const 32) "K")
  (data (i32.const 48) "no usable parameter K")
  (data (i32.const 80) "state not written")
  (func (export "hook") (param $reserved i32) (result i64)
    (local $length i64)
    (drop (call $_g (i32.const 1) (i32.const 1)))
    ;; A negative result is an error code: no such parameter, or more than 32 bytes.
    (local.set $length
      (call $otxn_param (i32.const 0) (i32.const 32) (i32.const 32) (i32.const 1)))
    (if (i64.le_s (local.get $length) (i64.const 0))
      (then
        (drop (call $rollback (i32.const 48) (i32.const 21) (local.get $length)))))
    (if (i64.lt_s
          (call $state_set
            (i32.const 0) (i32.wrap_i64 (local.get $length))
            (i32.const 0) (i32.wrap_i64 (local.get $length)))
          (i64.const 0))
      (then
        (drop (call $rollback (i32.const 80) (i32.const 17) (i64.const 0)))))
    (call $accept (i32.const 0) (i32.const 0) (i64.const 0))))
