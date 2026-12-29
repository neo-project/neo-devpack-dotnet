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
/// IOperation -> Pre-SSA MIR -> Inline -> SROA -> SSA -> SCCP -> GVN -> DCE -> Range -> LICM -> GVN -> DCE -> Lower.
/// </summary>
internal static class MirPipeline
{
    public static bool TryConvert(MethodConvert method, SemanticModel model, CompilationContext context)
    {
        if (!MirBuilder.TryBuild(method, model, out MirFunction? mir, out List<IMethodSymbol>? directCallees, out List<IMethodSymbol>? externCallees) ||
            mir is null || directCallees is null || externCallees is null)
            return false;

        if (!context.Options.NoInline && !MirInliner.Run(mir, method.Symbol, model, directCallees, externCallees))
            return false;
        MirSroa.Run(mir);
        MirSsaBuilder.PromoteScalars(mir);
        MirSccp.Run(mir);
        if (MirGvn.Run(mir) > 0)
            MirSccp.Run(mir);
        MirDce.Run(mir);
        MirRangePass.Run(mir);
        MirLicm.Run(mir);
        if (MirGvn.Run(mir) > 0)
            MirSccp.Run(mir);
        MirDce.Run(mir);

        Dictionary<IMethodSymbol, MethodConvert> convertedCallees = new(SymbolEqualityComparer.Default);
        foreach (IMethodSymbol calleeSym in directCallees)
        {
            MethodConvert? converted = context.ConvertMethod(model, calleeSym);
            if (converted is null)
                return false;
            convertedCallees[calleeSym] = converted;
        }

        Dictionary<IMethodSymbol, MethodConvert> convertedExterns = new(SymbolEqualityComparer.Default);
        foreach (IMethodSymbol extSym in externCallees)
        {
            MethodConvert? converted = context.ConvertMethod(model, extSym);
            if (converted is null)
                return false;
            convertedExterns[extSym] = converted;
        }

        if (!MirLowerer.TryLower(mir, method, convertedCallees, convertedExterns))
            return false;

        if (context.Options.EmitMirDump)
            context.RecordMirDump(mir.Print());
        return true;
    }
}
