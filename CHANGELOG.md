# Changelog

All notable changes to Neo DevPack for .NET are documented in this file.

The project follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and versions use [Semantic Versioning](https://semver.org/).

## [Unreleased]

## [3.11.6] - 2026-12-28

### Added

- Added `System.Storage.FindWithStart` and `System.Storage.Local.FindWithStart` to the framework storage API.
- Added compiler support for C# 8 range operators on general arrays, C# 10 extended property patterns, C# 11 file-local types, C# 11 unsigned right shift (`>>>` / `>>>=`), C# 15 labeled `break` / `continue`, `ref readonly` parameters, collection-expression spread elements, global `using` directives, non-capturing local functions, UTF-8 string literals, list patterns on arrays, `Array.Reverse` on typed arrays, and nullable interpolation for `int?`, `bool?`, and `char?`.
- Added `GetHashCode` support for `bool`, `char`, enums, and fixed-width integers.
- Added `HasValue`, `Value`, and `GetValueOrDefault` support for any `Nullable<T>`.
- Added `Equals` support for enums, `ValueTuple`, and contract structs when the argument has the same type.
- Added `BitOperations.IsPow2` overload mapping.
- Introduced the NeoIR typed CFG, verifier, Stack-SSA dataflow, optimizer, and lowerer. Optimized builds still use the existing pipeline by default.
- Added C# 15 analyzers and additional compiler diagnostics, including `NC2015` for captured delegates returned to callers or stored in tuples and non-local lists, `NC1002` for virtual `System.Type` members, and compile-time reporting of invalid global `using` directives.

### Changed

- Raised the package target framework from `net10.0` to `net11.0`. Contract projects, unit tests, and `nccs` now require the .NET 11 SDK.
- Updated Neo to `v3.11.6` and Neo.VM to `v3.11.5`. The VM now preserves pending exceptions when a `finally` block catches a second exception.
- Reduced opcodes and GAS across string, `StringBuilder`, storage, NEP-11, coalesce-assignment, index/range, and related lowerings.
- Expanded optimizer coverage with NeoIR parity work, additional peephole strategies, scalar inlining, and ABI opcode-price reporting.
- Tightened `[Safe]` read-only checks across virtual and delegate `CALLA` targets, and improved `CheckWitness` branch tracking in the security analyzer.

### Fixed

- Corrected argument evaluation order for properties, conversions, named arguments, user-defined operators, and `string(char, int)`.
- Preserved by-ref static field writes for virtual methods, delegates, and `TryParse`, and restored forwarded `ref` / `out` instance field writes.
- Initialized static field defaults before explicit initializers, including forward-referenced static fields.
- Treated a null replacement as an empty string in `string.Replace`.
- Converted `StringBuilder.ToString()` results to `ByteString`, and evaluated `byte[]` operands during string conversion.
- Fixed object casts of storage `ByteString` values and integer casts of `Storage.Find` `ValuesOnly` results.
- Fixed `byte.ToByteArray()` for values 128-255.
- Fixed `NEO.UnregisterCandidate` so it calls the native method that exists on chain.
- Packed `Framework.List<T>` collection initializers as NeoVM arrays.
- Ensured `ModifierAttribute.Exit` runs when methods throw.
- Kept try handlers when a try block never leaves normally, and unwound nested catch/finally scopes in coverage instrumentation.
- Rejected explicitly empty contract permission methods.
- Fixed lambda captures in generic methods, recursive captured lambdas, and casts of lambdas or method groups to delegate types.
- Fixed generic field initializer defaults, nested generic calls, `typeof` / default / object-cast specialization, and default elements of `new T[n]` in constructed generic methods.

## [3.11.3] - 2026-12-02

### Changed

- See the canonical [v3.11.3 release notes](https://github.com/neo-project/neo-devpack-dotnet/releases/tag/v3.11.3).

## [3.10.2] - 2026-11-04

### Changed

- See the canonical [v3.10.2 release notes](https://github.com/neo-project/neo-devpack-dotnet/releases/tag/v3.10.2).

## [3.10.1] - 2026-07-23

### Added

- Added the `nccs` artifact diff command.
- Added a divisible NEP-11 example.
- Added `LastGasPerVote` support to `NeoAccountState`.

### Changed

- Updated the Neo dependency to `v3.10.0`.
- Mapped `BitOperations.RotateLeft`, `RotateRight`, and `LeadingZeroCount`.
- Improved numeric promotions in checked shift handling.

### Fixed

- Corrected boolean bitwise operation results.
- Corrected `Exception.ToString` and string compound assignment behavior.
- Preserved consistent behavior between compound and simple arithmetic operators.
- Fixed generated ABI source names and Dockerfile source copying.

## [3.10.0] - 2026-06-12

### Added

- Added char and enum system-call support.
- Added parsing validation helpers and documentation.
- Added additional native framework APIs, including cryptographic helpers.
- Added notary coverage to the test suite.

### Changed

- Modernized system-call implementations and expanded XML documentation.
- Added property support for `SafeAttribute`.
- Improved published `nccs` framework reference resolution.

## [3.9.1] - 2026-01-28

### Changed

- See the canonical [v3.9.1 release notes](https://github.com/neo-project/neo-devpack-dotnet/releases/tag/v3.9.1).

## [3.9.0] - 2026-01-28

### Changed

- See the canonical [v3.9.0 release notes](https://github.com/neo-project/neo-devpack-dotnet/releases/tag/v3.9.0).

## [3.8.1] - 2025-05-12

### Changed

- See the canonical [v3.8.1 release](https://github.com/neo-project/neo-devpack-dotnet/releases/tag/v3.8.1).

[Unreleased]: https://github.com/neo-project/neo-devpack-dotnet/compare/v3.11.6...master-n3
[3.11.6]: https://github.com/neo-project/neo-devpack-dotnet/compare/v3.11.3...v3.11.6
[3.11.3]: https://github.com/neo-project/neo-devpack-dotnet/releases/tag/v3.11.3
[3.10.2]: https://github.com/neo-project/neo-devpack-dotnet/releases/tag/v3.10.2
[3.10.1]: https://github.com/neo-project/neo-devpack-dotnet/releases/tag/v3.10.1
[3.10.0]: https://github.com/neo-project/neo-devpack-dotnet/releases/tag/v3.10.0
[3.9.1]: https://github.com/neo-project/neo-devpack-dotnet/releases/tag/v3.9.1
[3.9.0]: https://github.com/neo-project/neo-devpack-dotnet/releases/tag/v3.9.0
[3.8.1]: https://github.com/neo-project/neo-devpack-dotnet/releases/tag/v3.8.1
