# Contract opcode costs

Use `Neo.Optimizer.ContractCost.Analyze(nef, manifest)` on a compiled contract before and after optimization. The analysis is read-only and runs only when requested.

```csharp
var report = ContractCost.Analyze(nef, manifest);
foreach (var method in report.Methods)
{
    var range = method.Limit == CostLimit.None
        ? $"{method.Minimum}..{method.Maximum}"
        : method.Limit.ToString();
    Console.WriteLine($"{method.Name} at {method.Offset}   {range}");
}
```

- `ScriptBytes` and `InstructionCount` describe the encoded script. `StaticPrice` adds the VM's base opcode prices once per encoded instruction, including unreachable code. A synthetic return at the end contributes nothing.
- `Minimum` and `Maximum` are structural sums of base opcode prices along normal control-flow paths starting at the indicated ABI offset. They include the selected branches, each direct call and the caller's continuation. A shared callee can contribute more than once. Both arms of a conditional are considered, even when a particular input would exclude one.
- Both bounds are absent when execution can reach a cycle, an indirect or token call, interop, explicit exception flow, an invalid target or an overflowing sum. `Limit` identifies a blocking condition. The input must be decodable bytecode.

The analysis processes each instruction and edge once using a queue. It shares suffix costs across entry points and avoids recursion. It does not simulate runtime faults, contract initialization outside the entry path, storage charges, fee factors or hardfork-specific pricing. Use execution measurements with the intended network settings to determine actual GAS consumption.
