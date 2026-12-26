;; Draws a die of six sides and accepts with the throw as its code. An error of dice, such as too
;; little entropy, rolls back with it.
(module
  (import "env" "_g" (func $_g (param i32 i32) (result i32)))
  (import "env" "accept" (func $accept (param i32 i32 i64) (result i64)))
  (import "env" "rollback" (func $rollback (param i32 i32 i64) (result i64)))
  (import "env" "dice" (func $dice (param i32) (result i64)))
  (memory 1)
  (func (export "hook") (param $reserved i32) (result i64)
    (local $throw i64)
    (drop (call $_g (i32.const 1) (i32.const 1)))
    (local.set $throw (call $dice (i32.const 6)))
    (if (i64.lt_s (local.get $throw) (i64.const 0))
      (then
        (drop (call $rollback (i32.const 0) (i32.const 0) (local.get $throw)))))
    (call $accept (i32.const 0) (i32.const 0) (local.get $throw))))
