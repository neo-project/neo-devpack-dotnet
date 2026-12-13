// Copyright (C) 2015-2026 The Neo Project.
//
// GasTrackingLifecycle.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Linq;

namespace Neo.SmartContract.Testing.TestingStandards;

/// <summary>
/// Per-test GAS tracking lifecycle shared by <see cref="TestBaseWithGasTracking{T}"/> and by test classes that
/// derive from another standard base (for example <c>Nep17Tests&lt;T&gt;</c>) and opt in explicitly:
/// <code>
/// public class MyTests : Nep17Tests&lt;MyContract&gt;, IGasTrackedTest
/// {
///     private readonly GasTrackingLifecycle _gasTracking = new();
///
///     [TestInitialize]
///     public void BeginGasTracking() => _gasTracking.Begin(this, TestContext);
///
///     [TestCleanup]
///     public void CompleteGasTracking() => _gasTracking.Complete(this, TestContext);
/// }
/// </code>
/// Tracking is never started unless <see cref="Begin"/> is called, so the standard bases stay opt-out by default.
/// </summary>
public sealed class GasTrackingLifecycle
{
    private GasExecutionScope? _scope;

    /// <summary>
    /// Whether a GAS tracking scope is currently active
    /// </summary>
    public bool IsActive => _scope is not null;

    /// <summary>
    /// Starts the scope of the current test. Does nothing without a test context or when a scope is already active.
    /// </summary>
    /// <param name="test">Test class instance</param>
    /// <param name="testContext">MSTest context of the test</param>
    public void Begin(object test, TestContext? testContext)
    {
        ArgumentNullException.ThrowIfNull(test);
        if (testContext is null || _scope is not null) return;

        var type = test.GetType();
        var name = testContext.TestName ?? string.Empty;
        var display = testContext.TestDisplayName;
        var caseId = !string.IsNullOrEmpty(display) && display != name && display.StartsWith(name, StringComparison.Ordinal)
            ? display.Substring(name.Length).Trim().TrimStart('(').TrimEnd(')')
            : null;

        _scope = GasTrackingSession.Begin(
            type.Assembly,
            GasExecutionTracker.CreateTestId(type.FullName ?? type.Name, name, caseId));
    }

    /// <summary>
    /// Completes the scope of the current test. GAS is only asserted for tests that otherwise passed.
    /// </summary>
    /// <param name="test">Test class instance</param>
    /// <param name="testContext">MSTest context of the test</param>
    public void Complete(object test, TestContext? testContext)
    {
        ArgumentNullException.ThrowIfNull(test);

        var scope = _scope;
        if (scope is null) return;
        _scope = null;

        var passed = testContext?.CurrentTestOutcome == UnitTestOutcome.Passed;
        var report = GasTrackingSession.Complete(test.GetType().Assembly, scope, passed);

        // Functional failures keep their own diagnostics; GAS is only asserted for otherwise passing tests.
        if (passed && report is not null && report.HasFailures)
        {
            var failures = string.Join(Environment.NewLine, report.Changes.Where(c => c.IsFailure)
                .Select(c => $"{c.Name}: {c.Status} (baseline={c.Baseline?.ToString() ?? "none"}, current={c.Current?.ToString() ?? "none"})"));
            Assert.Fail("GAS regression detected:" + Environment.NewLine + failures);
        }
    }
}
