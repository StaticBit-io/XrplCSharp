;; Writes a state entry into the namespace of another account, which that account has to allow with a
;; grant on its hook. The account is the hook parameter A of the originating transaction, 20 bytes.
;; The key and the data are the text "granted", the namespace is that of the test hooks. A
;; transaction without A passes. A write that is refused rolls back with the error code.
(module
  (import "env" "_g" (func $_g (param i32 i32) (result i32)))
  (import "env" "accept" (func $accept (param i32 i32 i64) (result i64)))
  (import "env" "rollback" (func $rollback (param i32 i32 i64) (result i64)))
  (import "env" "otxn_param" (func $otxn_param (param i32 i32 i32 i32) (result i64)))
  (import "env" "state_foreign_set"
    (func $state_foreign_set (param i32 i32 i32 i32 i32 i32 i32 i32) (result i64)))
  (memory 1)
  ;; 0 to 19 hold the account once it is read, 32 to 63 the namespace.
  (data (i32.const 32) "\7e\57\00\00\00\00\00\00\00\00\00\00\00\00\00\00\00\00\00\00\00\00\00\00\00\00\00\00\00\00\00\01")
  (data (i32.const 64) "A")
  (data (i32.const 80) "granted")
  (data (i32.const 96) "state not written")
  (func (export "hook") (param $reserved i32) (result i64)
    (local $result i64)
    (drop (call $_g (i32.const 1) (i32.const 1)))
    (if (i64.ne (call $otxn_param (i32.const 0) (i32.const 20) (i32.const 64) (i32.const 1)) (i64.const 20))
      (then
        (drop (call $accept (i32.const 0) (i32.const 0) (i64.const 0)))))
    (local.set $result
      (call $state_foreign_set
        (i32.const 80) (i32.const 7)
        (i32.const 80) (i32.const 7)
        (i32.const 32) (i32.const 32)
        (i32.const 0) (i32.const 20)))
    (if (i64.lt_s (local.get $result) (i64.const 0))
      (then
        (drop (call $rollback (i32.const 96) (i32.const 17) (local.get $result)))))
    (call $accept (i32.const 0) (i32.const 0) (i64.const 0))))
