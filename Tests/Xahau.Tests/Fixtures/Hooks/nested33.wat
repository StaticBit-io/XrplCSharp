;; Accepts every transaction from inside 33 nested blocks, for the limit of the guard check.
(module
  (import "env" "_g" (func $_g (param i32 i32) (result i32)))
  (import "env" "accept" (func $accept (param i32 i32 i64) (result i64)))
  (memory 1)
  (func (export "hook") (param $reserved i32) (result i64)
    (drop (call $_g (i32.const 1) (i32.const 1)))
    (block (block (block (block (block (block (block (block (block (block (block (block (block (block (block (block (block (block (block (block (block (block (block (block (block (block (block (block (block (block (block (block (block (br 0))))))))))))))))))))))))))))))))))
    (call $accept (i32.const 0) (i32.const 0) (i64.const 0))))
