# Neo DevPack for .NET

<p align="center">
  <a href="https://neo.org/">
    <img src="https://neo3.azureedge.net/images/logo%20files-dark.svg" width="250px" alt="neo-logo">
  </a>
</p>

<p align="center">
  <a href='https://coveralls.io/github/neo-project/neo-devpack-dotnet'>
    <img src='https://coveralls.io/repos/github/neo-project/neo-devpack-dotnet/badge.svg' alt='Coverage Status' />
  </a>
  <a href="https://github.com/neo-project/neo-devpack-dotnet/blob/master/LICENSE">
    <img src="https://img.shields.io/badge/license-MIT-blue.svg" alt="License">
  </a>
  <a href="https://www.nuget.org/packages/Neo.SmartContract.Framework">
    <img src="https://img.shields.io/nuget/v/Neo.SmartContract.Framework.svg" alt="NuGet Version">
  </a>
  <a href="https://www.nuget.org/packages/Neo.SmartContract.Framework">
    <img src="https://img.shields.io/nuget/dt/Neo.SmartContract.Framework.svg" alt="NuGet Downloads">
  </a>
  <a href="https://discord.gg/rvZFQ5382k">
    <img src="https://img.shields.io/discord/382937847893590016?logo=discord" alt="Discord">
  </a>
  <a href="https://twitter.com/neo_blockchain">
    <img src="https://img.shields.io/twitter/follow/neo_blockchain?style=social" alt="Twitter Follow">
  </a>
  <img src="https://img.shields.io/badge/.NET-11.0-512BD4" alt=".NET Version">
  <img src="https://img.shields.io/badge/C%23-14-512BD4?logo=csharp&logoColor=white" alt="C# 14 Support">
</p>

## Overview

Neo DevPack for .NET is a comprehensive suite of development tools for building smart contracts and decentralized applications (dApps) on the neo blockchain platform using .NET. This toolkit enables developers to write, compile, test, and deploy smart contracts using C# and other .NET languages.

See [CHANGELOG.md](CHANGELOG.md) for the release history.

## Components

The Neo DevPack for .NET consists of several key components:

### Neo.SmartContract.Framework

The framework provides the necessary libraries and APIs for writing neo smart contracts in C#. It includes:

- Base classes and interfaces for smart contract development
- Neo blockchain API wrappers
- Standard contract templates (NEP-17, NEP-11, etc.)
- Utilities for common blockchain operations

### Neo.Compiler.CSharp

A specialized compiler that translates C# code into neo Virtual Machine (NeoVM) bytecode. Features include:

- A partial C# language support for smart contract development
- Optimization for gas efficiency
- Debug information generation
- Source code generation for contract testing
- Contract interface generation

### Neo.SmartContract.Testing

A testing framework for neo smart contracts that allows:

- Unit testing of contracts without deployment
- Storage simulation
- Mock native contracts
- Blockchain state simulation
- Gas consumption tracking
- Code coverage analysis

### Neo.Disassembler.CSharp

A tool for disassembling NeoVM bytecode back to readable C# code.

### Neo.SmartContract.Analyzer

Code analyzers and linting tools to help write secure and efficient contracts.

### Neo.SmartContract.Template

Project templates for creating new neo smart contracts with the proper structure and configurations.

## Getting Started

### Prerequisites

- [.NET SDK](https://dotnet.microsoft.com/download) 11.0 or later
- [Visual Studio](https://visualstudio.microsoft.com/) or [Visual Studio Code](https://code.visualstudio.com/) (optional but recommended)

### Installation

Clone the repository with submodules:

```shell
git clone --recurse-submodules https://github.com/neo-project/neo-devpack-dotnet.git
cd neo-devpack-dotnet
```

### Build

```shell
dotnet build
```

### Run Tests

```shell
dotnet test
```

## Usage

### Creating a New Smart Contract

1. Create a new class library project targeting .NET 11.0 or later
2. Add a reference to the Neo.SmartContract.Framework package
3. Create a class that inherits from `SmartContract`
4. Implement your contract logic
5. Compile using the Neo.Compiler.CSharp

Example:

```csharp
using Neo.SmartContract.Framework;
using Neo.SmartContract.Framework.Attributes;
using Neo.SmartContract.Framework.Services;

public class HelloWorldContract : SmartContract
{
    [Safe]
    public static string SayHello(string name)
    {
        return $"Hello, {name}!";
    }
}
```

### Compiling a Smart Contract

The neo C# compiler (nccs) translates your C# smart contract into NeoVM bytecode, which can then be deployed to the neo blockchain. There are several ways to compile your contract:

#### Basic Compilation

```shell
dotnet run --project src/Neo.Compiler.CSharp/Neo.Compiler.CSharp.csproj -- path/to/your/contract.csproj
```

This command will compile your contract and generate the following files in the `bin/sc` directory of your project:
- `YourContract.nef`: The compiled bytecode file that is deployed to the blockchain
- `YourContract.manifest.json`: Contract manifest containing metadata and ABI information

#### Compilation Options

You can customize the compilation process with various options:

```shell
# For bash/zsh (macOS/Linux)
dotnet run --project src/Neo.Compiler.CSharp/Neo.Compiler.CSharp.csproj -- \
    path/to/your/contract.csproj \
    -o output/directory \
    --base-name MyContract \
    --debug \
    --assembly \
    --optimize=All \
    --generate-interface

# For Windows Command Prompt
dotnet run --project src/Neo.Compiler.CSharp/Neo.Compiler.CSharp.csproj -- ^
    path/to/your/contract.csproj ^
    -o output/directory ^
    --base-name MyContract ^
    --debug ^
    --assembly ^
    --optimize=All ^
    --generate-interface
```

#### Working with Single Files or Directories

The compiler can also process individual `.cs` files or entire directories:

```shell
# Compile a single file
dotnet run --project src/Neo.Compiler.CSharp/Neo.Compiler.CSharp.csproj -- path/to/Contract.cs

# Compile all contracts in a directory
dotnet run --project src/Neo.Compiler.CSharp/Neo.Compiler.CSharp.csproj -- path/to/contract/directory
```

#### Compiler Command Reference

The neo C# compiler supports the following options:

| Option | Description |
|--------|-------------|
| `-o, --output` | Specifies the output directory for compiled files |
| `--base-name` | Specifies the base name of the output files (overrides contract name) |
| `--debug` | Generates debug information (default is `Extended`) |
| `--assembly` | Generates a readable assembly (.asm) file |
| `--neoir` | One-click switch to the NeoIR pipeline (enables multi-pass IR optimization and `NC5002` stack verification) |
| `--ir` | Emits a Stack-SSA annotated NeoIR dump (.ir.txt) |
| `--verify-ir` | Runs compile-time NeoIR stack, slot, and exception-handler verification (`NC5002`) |
| `--optimize-ir` | Runs multi-pass NeoIR optimizations and lowers verified IR back to NEF |
| `--compare-ir` | Prints a side-by-side comparison report of `Basic`, `Basic+NeoIR`, `All`, and `All+NeoIR` |
| `--generate-artifacts` | Generates additional artifacts for contract interaction (Source, Library, or All) |
| `--generate-interface` | Generates a C# interface file for the contract (useful for type-safe interaction) |
| `--security-analysis` | Performs security analysis on the compiled contract |
| `--optimize` | Specifies the optimization level (None, Basic, Experimental, All, NeoIr; combinable flags, e.g. `--optimize=All,NeoIr`) |
| `--no-inline` | Disables method inlining during compilation |
| `--nullable` | Sets the nullable context options (Disable, Enable, Annotations, Warnings) |
| `--checked` | Enables overflow checking for arithmetic operations |
| `--address-version` | Sets the address version for script hash calculations |

#### Comparing Compiled Artifacts

Use `diff` before deployment or upgrade reviews to compare two compiled artifact sets:

```shell
dotnet run --project src/Neo.Compiler.CSharp/Neo.Compiler.CSharp.csproj -- diff \
    old/Contract.nef old/Contract.manifest.json \
    new/Contract.nef new/Contract.manifest.json
```

The report flags ABI removals and signature changes as breaking, highlights permission additions as warnings, and summarizes NEF checksum, script size, manifest, event, and supported-standard changes. Add `--fail-on-breaking` to return exit code `2` when breaking ABI changes are found.

### Testing a Smart Contract

The neo DevPack includes a comprehensive testing framework specifically designed for smart contracts. Here's how to create unit tests for your contracts:

```csharp
using Neo.SmartContract.Testing;
using Neo.SmartContract.Testing.TestingStandards;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Example.SmartContract.MyContract.UnitTests
{
    [TestClass]
    public class MyContractTests : TestBase<ArtifactMyContract>
    {
        [TestInitialize]
        public void TestSetup()
        {
            // Compile and generate testing artifacts
            var (nef, manifest) = TestCleanup.EnsureArtifactsUpToDateInternal();

            // Setup the test base with the compiled contract
            TestBaseSetup(nef, manifest);
        }

        [TestMethod]
        public void TestMethod()
        {
            // Access contract properties and methods through the Contract property
            var result = Contract.MyMethod("parameter");
            Assert.AreEqual("Expected result", result);

            // Test storage changes after operations
            var storedValue = Storage.Get(Contract.Hash, "myKey");
            Assert.AreEqual("Expected storage value", storedValue);

            // Verify emitted events
            var notifications = Notifications;
            Assert.AreEqual(1, notifications.Count);
            Assert.AreEqual("ExpectedEvent", notifications[0].EventName);
        }
    }
}
```

#### Key Testing Features

1. **TestBase<T> Class**: Provides a base class for contract testing with access to the contract, storage, and notifications.

2. **Automatic Artifact Generation**: The testing framework automatically compiles your contracts and generates testing artifacts.

3. **Direct Contract Interaction**: Access contract properties and methods directly through the strongly-typed `Contract` property.

4. **Storage Simulation**: Test persistent storage operations without deploying to a blockchain.

5. **Event Verification**: Validate that your contract emits the expected events.

6. **Gas Consumption Analysis**: Track and analyze GAS costs of operations:

```csharp
[TestMethod]
public void TestGasConsumption()
{
    // Record initial gas
    var initialGas = Engine.GasConsumed;

    // Execute contract operation
    Contract.ExpensiveOperation();

    // Check gas consumption
    var gasUsed = Engine.GasConsumed - initialGas;
    Console.WriteLine($"Gas used: {gasUsed}");
    Assert.IsTrue(gasUsed < 100_000_000, "Operation used too much gas");
}
```

7. **Fuzz Testing**: Run a test once per generated input (amounts, accounts, strings) with a seeded, replayable generator:

```csharp
// 30 rows with a random amount in [0, 1000000]; a failing row shows its value in the test name
[FuzzAmount(count: 30, seed: 0x5EED, Min = "0", Max = "1000000")]
public void Transfer_RandomAmount_MovesTheAmountOrNothing(BigInteger amount)
{
    Engine.SetTransactionSigners(Contract.Minter!); // minting requires the token's minter
    Contract.Mint(TestEngine.AliceAccount, 500_000);
    Engine.SetTransactionSigners(TestEngine.AliceAccount);
    bool? result = Contract.Transfer(TestEngine.AliceAccount, TestEngine.BobAccount, amount);
    Assert.AreEqual(amount <= 500_000, result);
}
```

See [docs/testing/fuzz-testing.md](docs/testing/fuzz-testing.md) for the attributes, the NEP-17 `Transfer`/`Mint`/`Burn` examples and the best-practices guide.

#### Setting Up the Test Project

1. Create a new test project for your contract
2. Add references to the Neo.SmartContract.Testing package and your contract project
3. Create a test class that inherits from TestBase<T>
4. Implement the TestSetup method to compile and initialize the contract
5. Write test methods for each contract feature or scenario

## Examples

The repository includes various example contracts that demonstrate different features and capabilities in the `examples` directory:

| Example | Description |
|---------|-------------|
| [HelloWorld](examples/Example.SmartContract.HelloWorld/) | Basic contract example |
| [NEP-17](examples/Example.SmartContract.NEP17/) | Token standard implementation |
| [NEP-11](examples/Example.SmartContract.NFT/) | NFT standard implementation |
| [Storage](examples/Example.SmartContract.Storage/) | Persistent storage example |
| [Events](examples/Example.SmartContract.Event/) | Event notification example |
| [Contract Calls](examples/Example.SmartContract.ContractCall/) | Inter-contract calls |
| [Exception](examples/Example.SmartContract.Exception/) | Error handling examples |
| [ZKP](examples/Example.SmartContract.ZKP/) | Zero-knowledge proof implementation examples |
| [Inscription](examples/Example.SmartContract.Inscription/) | Blockchain inscription examples |
| [Oracle](examples/Example.SmartContract.Oracle/) | Oracle service interaction examples |
| [Modifier](examples/Example.SmartContract.Modifier/) | Method modifier usage examples |
| [Transfer](examples/Example.SmartContract.Transfer/) | Asset transfer examples |
| [SampleRoyaltyNEP11Token](examples/Example.SmartContract.SampleRoyaltyNEP11Token/) | NFT with royalty feature implementation |

Each example comes with corresponding unit tests that demonstrate how to properly test the contract functionality.

## Documentation

For detailed documentation on neo smart contract development with .NET:

- [Neo Official Documentation](https://docs.neo.org/)
- [Neo Smart Contract Development Guide](https://docs.neo.org/docs/en-us/develop/write/basics.html)

## Contributing

Contributions are welcome! Please follow these steps:

1. Fork the repository
2. Create a feature branch (`git checkout -b feature/your-feature`)
3. Commit your changes (`git commit -am 'Add your feature'`)
4. Push to the branch (`git push origin feature/your-feature`)
5. Create a new Pull Request

Please ensure that your code follows the existing coding style and includes appropriate tests and documentation.

## License

This project is licensed under the MIT License - see the [LICENSE](LICENSE) file for details.

## Acknowledgments

- [Neo Project](https://neo.org/)
- [Neo Community](https://neo.org/community)
