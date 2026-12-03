// Copyright (C) 2015-2026 The Neo Project.
//
// ExecutionTraceFormatterTests.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms, with or without
// modifications, are permitted.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Linq;

namespace Neo.SmartContract.Testing.UnitTests
{
    [TestClass]
    public class ExecutionTraceFormatterTests
    {
        [TestMethod]
        public void IndentGrowsTwoSpacesPerDepthAndNeverNegative()
        {
            Assert.AreEqual(string.Empty, ExecutionTraceFormatter.Indent(0));
            Assert.AreEqual(string.Empty, ExecutionTraceFormatter.Indent(1));
            Assert.AreEqual("  ", ExecutionTraceFormatter.Indent(2));
            Assert.AreEqual("    ", ExecutionTraceFormatter.Indent(3));
            Assert.AreEqual(string.Empty, ExecutionTraceFormatter.Indent(-5));
        }

        [TestMethod]
        public void EventNamesFitTheColumnAndDetailsStartRightAfterIt()
        {
            foreach (TraceEventKind kind in Enum.GetValues<TraceEventKind>())
            {
                var name = ExecutionTraceFormatter.NameOf(kind);
                Assert.IsTrue(name.Length <= ExecutionTraceFormatter.EventWidth, name);
                Assert.AreEqual(name, name.Trim(), "Names are padded, not trimmed.");

                var line = ExecutionTraceFormatter.Format(kind, 3, "detail");
                Assert.AreEqual(ExecutionTraceFormatter.Indent(3).Length + ExecutionTraceFormatter.EventWidth, line.IndexOf("detail", StringComparison.Ordinal), line);
                Assert.AreEqual(name, line.TrimStart()[..name.Length], line);
            }
        }

        [TestMethod]
        public void ExecutionEndAndFaultShareTheirNameButNotTheirColor()
        {
            Assert.AreEqual(
                ExecutionTraceFormatter.NameOf(TraceEventKind.ExecutionEnd),
                ExecutionTraceFormatter.NameOf(TraceEventKind.ExecutionFault));
            Assert.AreNotEqual(
                ExecutionTraceFormatter.ColorOf(TraceEventKind.ExecutionEnd),
                ExecutionTraceFormatter.ColorOf(TraceEventKind.ExecutionFault));
        }

        [TestMethod]
        public void ColorsWrapTheNameOnly()
        {
            var line = ExecutionTraceFormatter.Format(TraceEventKind.StorageWrite, 2, "key=k", colors: true);

            Assert.AreEqual(
                "  " + ExecutionTraceFormatter.ColorOf(TraceEventKind.StorageWrite)
                    + "STORAGE WRITE   " + ExecutionTraceFormatter.ResetColor + "key=k",
                line);
        }

        [TestMethod]
        public void EveryKindHasAnAnsiColor()
        {
            foreach (TraceEventKind kind in Enum.GetValues<TraceEventKind>())
            {
                var color = ExecutionTraceFormatter.ColorOf(kind);
                Assert.IsTrue(color.StartsWith("\x1b[", StringComparison.Ordinal), kind.ToString());
                Assert.IsTrue(color.EndsWith('m'), kind.ToString());
            }
        }
    }
}
