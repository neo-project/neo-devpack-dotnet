// Copyright (C) 2015-2026 The Neo Project.
//
// IGasTrackedTest.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

namespace Neo.SmartContract.Testing.TestingStandards;

/// <summary>
/// Marks a test class whose tests are tracked with <see cref="GasTrackingLifecycle"/>. The GAS baseline run
/// inventory only expects the tests of marked classes (it is what makes a partial run detectable in Verify mode),
/// so every class that starts a scope must implement it. <see cref="TestBaseWithGasTracking{T}"/> already does.
/// </summary>
public interface IGasTrackedTest
{
}
