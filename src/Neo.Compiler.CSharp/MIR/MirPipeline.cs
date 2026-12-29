// Copyright (C) 2015-2026 The Neo Project.
//
// MirPipeline.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.CodeAnalysis;
using System.Collections.Generic;

namespace Neo.Compiler.MIR;

/// <summary>
/// Orchestrates the Phase 2 Typed SSA MIR pipeline:
/// IOperation -> Pre-SSA MIR -> Inline -> SROA -> SSA Mem2Reg -> SCCP -> DCE -> Range -> Stackification &amp; Slot Coloring.
/// </summary>
internal static class MirPipeline
{
    public static bool TryConvert(MethodConvert method, SemanticModel model, CompilationContext context)
    {
        if (!MirBuilder.TryBuild(method, model, out MirFunction? mir, out List<IMethodSymbol>? directCallees) ||
            mir is null || directCallees is null)
            return false;

        if (!context.Options.NoInline)
            MirInliner.Run(mir, method.Symbol, model, directCallees);
        MirSroa.Run(mir);
        MirSsaBuilder.PromoteScalars(mir);
        MirSccp.Run(mir);
        MirDce.Run(mir);
        MirRangePass.Run(mir);

        Dictionary<IMethodSymbol, MethodConvert> convertedCallees = new(SymbolEqualityComparer.Default);
        foreach (IMethodSymbol calleeSym in directCallees)
        {
            MethodConvert? converted = context.ConvertMethod(model, calleeSym);
            if (converted is null)
                return false;
            convertedCallees[calleeSym] = converted;
        }

        if (!MirLowerer.TryLower(mir, method, convertedCallees))
            return false;

        if (context.Options.EmitMirDump)
            context.RecordMirDump(mir.Print());
        return true;
    }
}
