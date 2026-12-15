// Copyright (C) 2015-2026 The Neo Project.
//
// MethodCost.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

namespace Neo.Optimizer;

/// <summary>Base opcode prices along normal paths from one ABI entry.</summary>
public sealed record MethodCost(string Name, int Offset, long? Minimum, long? Maximum, CostLimit Limit);
