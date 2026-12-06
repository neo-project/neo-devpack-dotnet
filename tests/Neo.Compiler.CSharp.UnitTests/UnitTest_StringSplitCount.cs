// Copyright (C) 2015-2026 The Neo Project.
//
// UnitTest_StringSplitCount.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.

using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Neo.Compiler.CSharp.UnitTests;

[TestClass]
public class UnitTest_StringSplitCount
{
    [TestMethod]
    public void NonDefaultCountIsRejected()
    {
        Syntax.Helper.AssertCompilationFails("_ = \"a,b,c\".Split(new[] { ',' }, 2);",
            "A non-default split count must not be silently ignored.");
    }
}
