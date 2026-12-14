// Copyright (C) 2015-2026 The Neo Project.
//
// OptimizationReport.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.Json;
using Neo.SmartContract;
using Neo.SmartContract.Manifest;
using System.Collections.Generic;

namespace Neo.Optimizer;

/// <summary>Optimized copies and the measurements for the passes that actually ran.</summary>
public sealed record OptimizationReport(NefFile Nef, ContractManifest Manifest, JObject? DebugInfo,
    IReadOnlyList<PassMeasurement> Measurements);
