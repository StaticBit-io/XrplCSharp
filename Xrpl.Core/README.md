# Xrpl.Core

The part of the XrplCSharp client libraries that does not depend on a network: the WebSocket transport with
its reconnection and sessions, the matching of requests and responses, the connection exceptions and small
hex, time and seed helpers. It targets .NET 10 and .NET 11.

This is a base package of the [`Xrpl`](https://www.nuget.org/packages/Xrpl) SDK, which already depends on it.
Applications use the client library of their network and do not install this package on its own.

The types that stood in `Xrpl` before keep their namespaces and are forwarded from there, so an application is
updated through its package or its `.deps.json`. New DLLs beside an old manifest fail with
`FileNotFoundException` for `Xrpl.Core`.

The lowest `Xrpl` version that can stand next to this package is 11.34.0. An earlier one declares the same types,
and code that uses one of them does not compile (`CS0433`, or `CS0121` for an
extension method).
