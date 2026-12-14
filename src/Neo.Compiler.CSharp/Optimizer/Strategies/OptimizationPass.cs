// Copyright (C) 2015-2026 The Neo Project.
//
// OptimizationPass.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using System;

namespace Neo.Optimizer;

/// <summary>Selectable post-codegen passes, listed in execution order.</summary>
[Flags]
public enum OptimizationPass
{
    None = 0,
    Peephole = 1,
    StaticFields = 2,
    ConstantFolding = 4,
    ControlFlow = 8,
    All = Peephole | StaticFields | ConstantFolding | ControlFlow
}
