;; Returns without calling accept or rollback.
(module
  (import "env" "_g" (func $_g (param i32 i32) (result i32)))
  (memory 1)
  (func (export "hook") (param $reserved i32) (result i64)
    (drop (call $_g (i32.const 1) (i32.const 1)))
    (i64.const 0)))
