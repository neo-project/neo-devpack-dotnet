// Copyright (C) 2015-2026 The Neo Project.
//
// PassMeasurement.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using System;

namespace Neo.Optimizer;

/// <summary>Script sizes at pass boundaries, including any pending NOP padding.</summary>
public sealed record PassMeasurement(OptimizationPass Pass, int InputBytes, int OutputBytes, TimeSpan Elapsed);
