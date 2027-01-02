// Copyright (C) 2015-2026 The Neo Project.
//
// MirBuilder.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

extern alias scfx;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;
using scfx::Neo.SmartContract.Framework.Attributes;
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Numerics;

namespace Neo.Compiler.MIR;

/// <summary>
/// Builds pre-SSA <see cref="MirFunction"/> from Roslyn <see cref="IOperation"/> trees.
/// Returns <see langword="false"/> for any unsupported construct so <see cref="MethodConvert"/> handles it cleanly.
/// </summary>
internal sealed class MirBuilder
{
    private readonly SemanticModel _model;
    private readonly MirFunction _fn;
    private readonly Dictionary<ILocalSymbol, int> _localIds = new(SymbolEqualityComparer.Default);
    private readonly Dictionary<IParameterSymbol, int> _paramLocalIds = new(SymbolEqualityComparer.Default);
    private readonly Stack<(ILabelSymbol BreakLabel, int BreakBlock, ILabelSymbol ContinueLabel, int ContinueBlock)> _loops = new();
    private readonly HashSet<IMethodSymbol> _directCallees = new(SymbolEqualityComparer.Default);
    private readonly HashSet<IMethodSymbol> _externCallees = new(SymbolEqualityComparer.Default);
    private MirBlock _current;

    private MirBuilder(SemanticModel model, MirFunction fn)
    {
        _model = model;
        _fn = fn;
        _current = fn.NewBlock();
    }

    public static bool TryBuild(
        MethodConvert method,
        SemanticModel model,
        out MirFunction? mir,
        out List<IMethodSymbol>? directCallees,
        out List<IMethodSymbol>? externCallees)
    {
        mir = null;
        directCallees = null;
        externCallees = null;
        if (method.SyntaxNode is not MethodDeclarationSyntax syntax)
            return false;
        return TryBuild(method.Symbol, syntax, model, method.InitialCheckedState, out mir, out directCallees, out externCallees);
    }

    internal static bool TryBuild(
        IMethodSymbol symbol,
        MethodDeclarationSyntax syntax,
        SemanticModel model,
        bool initialChecked,
        out MirFunction? mir,
        out List<IMethodSymbol>? directCallees,
        out List<IMethodSymbol>? externCallees)
    {
        mir = null;
        directCallees = null;
        externCallees = null;

        if (symbol.MethodKind != MethodKind.Ordinary ||
            !symbol.IsStatic ||
            symbol.IsExtern ||
            symbol.IsAbstract ||
            symbol.IsVirtual ||
            symbol.IsOverride ||
            symbol.IsGenericMethod ||
            !symbol.ContainingType.TypeArguments.IsEmpty)
            return false;

        if (symbol.GetAttributesWithInherited().Any(static a =>
                a.AttributeClass?.IsSubclassOf(nameof(ModifierAttribute)) == true))
            return false;

        if (symbol.Parameters.Any(static p =>
                p.RefKind != RefKind.None ||
                p.IsParams))
            return false;

        if (!MirType.TryFromRoslyn(symbol.ReturnType, out MirType retType))
            return false;

        MirType[] paramTypes = new MirType[symbol.Parameters.Length];
        string[] paramNames = new string[symbol.Parameters.Length];
        for (int i = 0; i < symbol.Parameters.Length; i++)
        {
            IParameterSymbol p = symbol.Parameters[i];
            if (!MirType.TryFromRoslyn(p.Type, out MirType pt) || pt.Kind == MirTypeKind.Void)
                return false;
            paramTypes[i] = pt;
            paramNames[i] = p.Name;
        }

        SyntaxNode? rootNode = (SyntaxNode?)syntax.Body ?? syntax.ExpressionBody?.Expression;
        while (rootNode is CheckedExpressionSyntax or ParenthesizedExpressionSyntax)
            rootNode = rootNode is CheckedExpressionSyntax ce ? ce.Expression : ((ParenthesizedExpressionSyntax)rootNode).Expression;
        if (rootNode is null)
            return false;

        IOperation? rootOp = model.GetOperation(rootNode);
        if (rootOp is null)
            return false;

        MirFunction fn = new(symbol.Name, retType, paramTypes, paramNames)
        {
            IsCheckedDefault = initialChecked,
        };
        MirBuilder builder = new(model, fn);

        // Copy incoming parameters into entry locals so parameter reassignment enters SSA uniformly.
        for (int i = 0; i < symbol.Parameters.Length; i++)
        {
            IParameterSymbol p = symbol.Parameters[i];
            int pv = builder.Emit(new MirInst
            {
                Op = MirOp.Param,
                Result = fn.NewValue(),
                Type = paramTypes[i],
                ParamIndex = i,
            });
            MirLocal pl = fn.NewLocal(p.Name, paramTypes[i]);
            builder._paramLocalIds[p] = pl.Id;
            if (!SymbolEqualityComparer.Default.Equals(p, p.OriginalDefinition))
                builder._paramLocalIds[p.OriginalDefinition] = pl.Id;

            if (paramTypes[i].IsAggregate)
            {
                int copy = builder.Emit(new MirInst
                {
                    Op = MirOp.CopyAggregate,
                    Result = fn.NewValue(),
                    Type = paramTypes[i],
                    Args = { pv },
                });
                builder.Emit(new MirInst
                {
                    Op = MirOp.StoreLocal,
                    Type = MirType.Void,
                    LocalId = pl.Id,
                    Args = { copy },
                });
            }
            else
            {
                builder.Emit(new MirInst
                {
                    Op = MirOp.StoreLocal,
                    Type = MirType.Void,
                    LocalId = pl.Id,
                    Args = { pv },
                });
            }
        }

        bool ok;
        if (syntax.Body is not null)
        {
            ok = builder.VisitStmt(rootOp);
        }
        else if (rootOp is IBlockOperation exprBlock && exprBlock.Operations.Length == 1 &&
                 exprBlock.Operations[0] is IReturnOperation exprRet)
        {
            ok = builder.VisitReturn(exprRet);
        }
        else if (syntax.ExpressionBody is not null && rootOp is { } exprOp)
        {
            Conversion retConv = model.GetConversion(syntax.ExpressionBody.Expression);
            if ((retConv.IsUserDefined && retConv.MethodSymbol is null) || !IsBuiltinOrBigIntegerOp(retConv.MethodSymbol))
                return false;

            if (symbol.ReturnsVoid)
            {
                ok = builder.TryVisitExpr(exprOp, out _, discardResult: true);
            }
            else
            {
                ok = builder.VisitReturnValue(exprOp, exprOp.Syntax);
            }
        }
        else
        {
            ok = false;
        }

        if (!ok)
            return false;

        if (builder._current.Terminator is null)
        {
            if (retType.Kind == MirTypeKind.Void)
            {
                builder.Emit(new MirInst { Op = MirOp.Ret, Type = MirType.Void, Location = Loc(syntax) });
            }
            else
            {
                int def = builder.EmitConst(MirConst.DefaultFor(retType), syntax);
                builder.Emit(new MirInst { Op = MirOp.Ret, Type = MirType.Void, Args = { def }, Location = Loc(syntax) });
            }
        }

        fn.RebuildCfgEdges();
        mir = fn;
        directCallees = builder._directCallees.ToList();
        externCallees = builder._externCallees.ToList();
        return true;
    }

    private static LocationInformation Loc(SyntaxNode node) => new(node.GetLocation(), null);

    private int Emit(MirInst ins)
    {
        _current.Insts.Add(ins);
        return ins.Result;
    }

    private int EmitConst(MirConst cst, SyntaxNode node) => Emit(new MirInst
    {
        Op = MirOp.Const,
        Result = _fn.NewValue(),
        Type = cst.Type,
        ConstValue = cst,
        Location = Loc(node),
    });

    private int EmitDefault(MirType type, SyntaxNode node)
    {
        if (!type.IsAggregate)
            return EmitConst(MirConst.DefaultFor(type), node);

        MirInst alloc = new()
        {
            Op = MirOp.AllocAggregate,
            Result = _fn.NewValue(),
            Type = type,
            Location = Loc(node),
        };
        foreach (MirType field in type.Fields)
            alloc.Args.Add(EmitConst(MirConst.DefaultFor(field), node));
        return Emit(alloc);
    }

    private void SwitchBlock(MirBlock next) => _current = next;

    private bool VisitStmt(IOperation op)
    {
        if (_current.Terminator is not null)
            return true;

        switch (op)
        {
            case IBlockOperation block:
                foreach (ILocalSymbol local in block.Locals)
                {
                    if (local.IsConst)
                        continue;
                    if (local.IsRef || !MirType.TryFromRoslyn(local.Type, out MirType lt) || lt.Kind == MirTypeKind.Void)
                        return false;
                    EnsureLocal(local, lt);
                }
                foreach (IOperation stmt in block.Operations)
                {
                    if (_current.Terminator is not null)
                        break;
                    if (!VisitStmt(stmt))
                        return false;
                }
                return true;

            case IEmptyOperation:
                return true;

            case IVariableDeclarationGroupOperation group:
                foreach (IVariableDeclarationOperation decl in group.Declarations)
                {
                    if (!VisitStmt(decl))
                        return false;
                }
                return true;

            case IVariableDeclarationOperation decl:
                foreach (IVariableDeclaratorOperation declarator in decl.Declarators)
                {
                    ILocalSymbol local = declarator.Symbol;
                    if (local.IsConst)
                        continue;
                    if (local.IsRef || !MirType.TryFromRoslyn(local.Type, out MirType lt) || lt.Kind == MirTypeKind.Void)
                        return false;
                    int lId = EnsureLocal(local, lt);
                    IOperation? initVal = declarator.Initializer?.Value ?? decl.Initializer?.Value;
                    if (initVal is not null)
                    {
                        if (!TryVisitExpr(initVal, out int val, discardResult: false))
                            return false;
                        val = MaybeCopyAggregate(initVal, val, lt);
                        Emit(new MirInst
                        {
                            Op = MirOp.StoreLocal,
                            Type = MirType.Void,
                            LocalId = lId,
                            Args = { val },
                            Location = Loc(declarator.Syntax),
                        });
                    }
                    else if (lt.IsAggregate)
                    {
                        // Field assignments need a backing struct if the local escapes scalar replacement.
                        int def = EmitDefault(lt, declarator.Syntax);
                        Emit(new MirInst
                        {
                            Op = MirOp.StoreLocal,
                            Type = MirType.Void,
                            LocalId = lId,
                            Args = { def },
                            Location = Loc(declarator.Syntax),
                        });
                    }
                }
                return true;

            case IExpressionStatementOperation exprStmt:
                return TryVisitExpr(exprStmt.Operation, out _, discardResult: true);

            case IReturnOperation ret:
                return VisitReturn(ret);

            case IThrowOperation:
                return false;

            case IConditionalOperation cond:
                return VisitConditionalStmt(cond);

            case IWhileLoopOperation whileLoop:
                return VisitWhileLoop(whileLoop);

            case IForLoopOperation forLoop:
                return VisitForLoop(forLoop);

            case IBranchOperation branch:
                return VisitBranch(branch);

            case ISwitchOperation sw:
                return VisitSwitch(sw);

            default:
                return false;
        }
    }

    private bool VisitReturn(IReturnOperation ret)
    {
        if (ret.ReturnedValue is null)
        {
            Emit(new MirInst { Op = MirOp.Ret, Type = MirType.Void, Location = Loc(ret.Syntax) });
            return true;
        }

        return VisitReturnValue(ret.ReturnedValue, ret.Syntax);
    }

    private bool VisitReturnValue(IOperation valueOp, SyntaxNode locSyntax)
    {
        while (valueOp is IParenthesizedOperation paren)
            valueOp = paren.Operand;

        if (valueOp is IConditionalOperation { WhenFalse: not null } cond &&
            MirType.TryFromRoslyn(cond.Type, out MirType condType) &&
            condType.Equals(_fn.ReturnType))
        {
            MirBlock thenBlock = _fn.NewBlock();
            MirBlock elseBlock = _fn.NewBlock();
            if (!EmitCondBranch(cond.Condition, thenBlock.Id, elseBlock.Id))
                return false;
            SwitchBlock(thenBlock);
            if (!VisitReturnValue(cond.WhenTrue, cond.WhenTrue.Syntax))
                return false;
            SwitchBlock(elseBlock);
            return VisitReturnValue(cond.WhenFalse, cond.WhenFalse.Syntax);
        }

        if (valueOp.ConstantValue is { HasValue: true, Value: null } &&
            _fn.ReturnType.Kind is MirTypeKind.String or MirTypeKind.Bytes)
        {
            int nullVal = EmitConst(MirConst.Null, locSyntax);
            Emit(new MirInst
            {
                Op = MirOp.Ret,
                Type = MirType.Void,
                Args = { nullVal },
                Location = Loc(locSyntax),
            });
            return true;
        }

        if (!MirType.TryFromRoslyn(valueOp.Type, out MirType exprType) ||
            !TryVisitExpr(valueOp, out int val, discardResult: false))
            return false;

        if (!exprType.Equals(_fn.ReturnType))
        {
            if (exprType.Kind == MirTypeKind.Int && _fn.ReturnType.Kind == MirTypeKind.Int)
            {
                bool widening = MirType.IsWideningInt(exprType.IntWidth, _fn.ReturnType.IntWidth);
                val = Emit(new MirInst
                {
                    Op = MirOp.Convert,
                    Result = _fn.NewValue(),
                    Type = _fn.ReturnType,
                    CastWidth = _fn.ReturnType.IntWidth,
                    Args = { val },
                    IsChecked = !widening && (exprType.IntWidth == MirIntWidth.BigInt || IsInCheckedContext(locSyntax)),
                    SkipRangeCheck = widening,
                    Location = Loc(locSyntax),
                });
            }
            else
            {
                return false;
            }
        }
        else
        {
            val = MaybeCopyAggregate(valueOp, val, _fn.ReturnType);
        }

        Emit(new MirInst
        {
            Op = MirOp.Ret,
            Type = MirType.Void,
            Args = { val },
            Location = Loc(locSyntax),
        });
        return true;
    }

    private bool VisitConditionalStmt(IConditionalOperation cond)
    {
        MirBlock thenBlock = _fn.NewBlock();
        MirBlock mergeBlock = _fn.NewBlock();
        MirBlock elseBlock = cond.WhenFalse is not null ? _fn.NewBlock() : mergeBlock;

        if (!EmitCondBranch(cond.Condition, thenBlock.Id, elseBlock.Id))
            return false;

        SwitchBlock(thenBlock);
        if (!VisitStmt(cond.WhenTrue))
            return false;
        if (_current.Terminator is null)
            Emit(new MirInst { Op = MirOp.Br, Type = MirType.Void, TrueBlock = mergeBlock.Id });

        if (cond.WhenFalse is not null)
        {
            SwitchBlock(elseBlock);
            if (!VisitStmt(cond.WhenFalse))
                return false;
            if (_current.Terminator is null)
                Emit(new MirInst { Op = MirOp.Br, Type = MirType.Void, TrueBlock = mergeBlock.Id });
        }

        SwitchBlock(mergeBlock);
        return true;
    }

    private bool VisitWhileLoop(IWhileLoopOperation loop)
    {
        if (loop.IgnoredCondition is not null || loop.Condition is null)
            return false;

        MirBlock condBlock = _fn.NewBlock();
        MirBlock bodyBlock = _fn.NewBlock();
        MirBlock exitBlock = _fn.NewBlock();

        if (loop.ConditionIsTop)
        {
            Emit(new MirInst { Op = MirOp.Br, Type = MirType.Void, TrueBlock = condBlock.Id });
        }
        else
        {
            Emit(new MirInst { Op = MirOp.Br, Type = MirType.Void, TrueBlock = bodyBlock.Id });
        }

        _loops.Push((loop.ExitLabel, exitBlock.Id, loop.ContinueLabel, condBlock.Id));

        if (loop.ConditionIsTop)
        {
            SwitchBlock(condBlock);
            int trueId = loop.ConditionIsUntil ? exitBlock.Id : bodyBlock.Id;
            int falseId = loop.ConditionIsUntil ? bodyBlock.Id : exitBlock.Id;
            if (!EmitCondBranch(loop.Condition, trueId, falseId))
                return false;

            SwitchBlock(bodyBlock);
            if (!VisitStmt(loop.Body))
                return false;
            if (_current.Terminator is null)
                Emit(new MirInst { Op = MirOp.Br, Type = MirType.Void, TrueBlock = condBlock.Id });
        }
        else
        {
            SwitchBlock(bodyBlock);
            if (!VisitStmt(loop.Body))
                return false;
            if (_current.Terminator is null)
                Emit(new MirInst { Op = MirOp.Br, Type = MirType.Void, TrueBlock = condBlock.Id });

            SwitchBlock(condBlock);
            int trueId = loop.ConditionIsUntil ? exitBlock.Id : bodyBlock.Id;
            int falseId = loop.ConditionIsUntil ? bodyBlock.Id : exitBlock.Id;
            if (!EmitCondBranch(loop.Condition, trueId, falseId))
                return false;
        }

        _loops.Pop();
        SwitchBlock(exitBlock);
        return true;
    }

    private bool VisitForLoop(IForLoopOperation loop)
    {
        foreach (ILocalSymbol local in loop.Locals)
        {
            if (local.IsConst)
                continue;
            if (local.IsRef || !MirType.TryFromRoslyn(local.Type, out MirType lt) || lt.Kind == MirTypeKind.Void)
                return false;
            EnsureLocal(local, lt);
        }

        foreach (IOperation before in loop.Before)
        {
            if (!VisitStmt(before))
                return false;
        }

        MirBlock condBlock = _fn.NewBlock();
        MirBlock bodyBlock = _fn.NewBlock();
        MirBlock stepBlock = _fn.NewBlock();
        MirBlock exitBlock = _fn.NewBlock();

        Emit(new MirInst { Op = MirOp.Br, Type = MirType.Void, TrueBlock = condBlock.Id });

        SwitchBlock(condBlock);
        if (loop.Condition is not null)
        {
            if (!EmitCondBranch(loop.Condition, bodyBlock.Id, exitBlock.Id))
                return false;
        }
        else
        {
            Emit(new MirInst { Op = MirOp.Br, Type = MirType.Void, TrueBlock = bodyBlock.Id });
        }

        _loops.Push((loop.ExitLabel, exitBlock.Id, loop.ContinueLabel, stepBlock.Id));
        SwitchBlock(bodyBlock);
        if (!VisitStmt(loop.Body))
            return false;
        if (_current.Terminator is null)
            Emit(new MirInst { Op = MirOp.Br, Type = MirType.Void, TrueBlock = stepBlock.Id });
        _loops.Pop();

        SwitchBlock(stepBlock);
        foreach (IOperation atEnd in loop.AtLoopBottom)
        {
            if (!VisitStmt(atEnd))
                return false;
        }
        if (_current.Terminator is null)
            Emit(new MirInst { Op = MirOp.Br, Type = MirType.Void, TrueBlock = condBlock.Id });

        SwitchBlock(exitBlock);
        return true;
    }

    private bool VisitBranch(IBranchOperation branch)
    {
        if (branch.BranchKind is not (BranchKind.Break or BranchKind.Continue))
            return false;

        foreach (var loop in _loops)
        {
            if (branch.BranchKind == BranchKind.Break && SymbolEqualityComparer.Default.Equals(branch.Target, loop.BreakLabel))
            {
                Emit(new MirInst { Op = MirOp.Br, Type = MirType.Void, TrueBlock = loop.BreakBlock, Location = Loc(branch.Syntax) });
                return true;
            }
            if (branch.BranchKind == BranchKind.Continue && SymbolEqualityComparer.Default.Equals(branch.Target, loop.ContinueLabel))
            {
                Emit(new MirInst { Op = MirOp.Br, Type = MirType.Void, TrueBlock = loop.ContinueBlock, Location = Loc(branch.Syntax) });
                return true;
            }
        }
        return false;
    }

    private bool VisitSwitch(ISwitchOperation sw)
    {
        if (!MirType.TryFromRoslyn(sw.Value.Type, out MirType switchType) || !switchType.IsScalar || switchType.Kind == MirTypeKind.Bytes)
            return false;

        List<(ISwitchCaseOperation Case, List<MirConst> Values, bool IsDefault)> parsed = [];
        bool seenDefault = false;
        foreach (ISwitchCaseOperation sc in sw.Cases)
        {
            if (sc.Locals.Length > 0)
                return false;
            List<MirConst> vals = [];
            bool isDef = false;
            foreach (ICaseClauseOperation clause in sc.Clauses)
            {
                if (clause is IDefaultCaseClauseOperation)
                {
                    isDef = true;
                    seenDefault = true;
                }
                else if (clause is ISingleValueCaseClauseOperation single &&
                    TryExtractConst(single.Value, switchType, out MirConst cst))
                {
                    vals.Add(cst);
                }
                else
                {
                    return false;
                }
            }
            parsed.Add((sc, vals, isDef));
        }

        if (!TryVisitExpr(sw.Value, out int keyVal, discardResult: false))
            return false;

        MirBlock exitBlock = _fn.NewBlock();
        MirBlock defaultBlock = seenDefault ? _fn.NewBlock() : exitBlock;
        List<(ISwitchCaseOperation Case, MirBlock Block)> caseBlocks = [];
        MirBlock? pendingDefaultCaseBlock = null;

        // Push exit label onto a temporary switch break target using a sentinel continue label.
        _loops.Push((sw.ExitLabel, exitBlock.Id, sw.ExitLabel, exitBlock.Id));

        List<(BigInteger Value, MirBlock Body)> intCases = [];
        bool useBinaryTree = switchType.Kind == MirTypeKind.Int;

        foreach (var (sc, vals, isDef) in parsed)
        {
            MirBlock bodyBlock = isDef ? defaultBlock : _fn.NewBlock();
            if (isDef)
                pendingDefaultCaseBlock = bodyBlock;
            caseBlocks.Add((sc, bodyBlock));

            if (useBinaryTree)
            {
                foreach (MirConst cst in vals)
                {
                    if (cst.Value is BigInteger bi)
                        intCases.Add((bi, bodyBlock));
                    else
                        useBinaryTree = false;
                }
            }
        }

        if (useBinaryTree && intCases.Count >= 8)
        {
            intCases.Sort(static (a, b) => a.Value.CompareTo(b.Value));
            EmitSwitchTree(0, intCases.Count);
        }
        else
        {
            for (int ci = 0; ci < parsed.Count; ci++)
            {
                MirBlock bodyBlock = caseBlocks[ci].Block;
                foreach (MirConst cst in parsed[ci].Values)
                {
                    int rhs = EmitConst(cst, sw.Value.Syntax);
                    int eq = Emit(new MirInst
                    {
                        Op = MirOp.Eq,
                        Result = _fn.NewValue(),
                        Type = MirType.Bool,
                        Args = { keyVal, rhs },
                        Location = Loc(sw.Value.Syntax),
                    });
                    MirBlock nextTest = _fn.NewBlock();
                    Emit(new MirInst
                    {
                        Op = MirOp.BrIf,
                        Type = MirType.Void,
                        Args = { eq },
                        TrueBlock = bodyBlock.Id,
                        FalseBlock = nextTest.Id,
                    });
                    SwitchBlock(nextTest);
                }
            }
            Emit(new MirInst { Op = MirOp.Br, Type = MirType.Void, TrueBlock = defaultBlock.Id });
        }

        void EmitSwitchTree(int lo, int hi)
        {
            int count = hi - lo;
            if (count <= 0)
            {
                Emit(new MirInst { Op = MirOp.Br, Type = MirType.Void, TrueBlock = defaultBlock.Id });
                return;
            }
            if (count <= 4)
            {
                for (int i = lo; i < hi; i++)
                {
                    int rhs = EmitConst(MirConst.FromInt(intCases[i].Value, switchType.IntWidth), sw.Value.Syntax);
                    int eq = Emit(new MirInst
                    {
                        Op = MirOp.Eq,
                        Result = _fn.NewValue(),
                        Type = MirType.Bool,
                        Args = { keyVal, rhs },
                        Location = Loc(sw.Value.Syntax),
                    });
                    MirBlock nextTest = i + 1 < hi ? _fn.NewBlock() : defaultBlock;
                    Emit(new MirInst
                    {
                        Op = MirOp.BrIf,
                        Type = MirType.Void,
                        Args = { eq },
                        TrueBlock = intCases[i].Body.Id,
                        FalseBlock = nextTest.Id,
                    });
                    if (i + 1 < hi)
                        SwitchBlock(nextTest);
                }
                return;
            }

            int mid = lo + count / 2;
            int pivotLt = EmitConst(MirConst.FromInt(intCases[mid].Value, switchType.IntWidth), sw.Value.Syntax);
            int ltMid = Emit(new MirInst
            {
                Op = MirOp.Lt,
                Result = _fn.NewValue(),
                Type = MirType.Bool,
                Args = { keyVal, pivotLt },
                Location = Loc(sw.Value.Syntax),
            });
            MirBlock leftBlock = _fn.NewBlock();
            MirBlock rightBlock = _fn.NewBlock();
            Emit(new MirInst
            {
                Op = MirOp.BrIf,
                Type = MirType.Void,
                Args = { ltMid },
                TrueBlock = leftBlock.Id,
                FalseBlock = rightBlock.Id,
            });
            SwitchBlock(leftBlock);
            EmitSwitchTree(lo, mid);
            SwitchBlock(rightBlock);
            EmitSwitchTree(mid, hi);
        }

        foreach (var (sc, bodyBlock) in caseBlocks)
        {
            SwitchBlock(bodyBlock);
            foreach (IOperation stmt in sc.Body)
            {
                if (_current.Terminator is not null)
                    break;
                if (!VisitStmt(stmt))
                {
                    _loops.Pop();
                    return false;
                }
            }
            if (_current.Terminator is null)
                Emit(new MirInst { Op = MirOp.Br, Type = MirType.Void, TrueBlock = exitBlock.Id });
        }

        _ = pendingDefaultCaseBlock;
        _loops.Pop();
        SwitchBlock(exitBlock);
        return true;
    }

    private bool TryVisitExpr(IOperation op, out int result, bool discardResult)
    {
        result = -1;
        switch (op)
        {
            case ILiteralOperation lit:
                if (!MirType.TryFromRoslyn(lit.Type, out MirType litType))
                {
                    if (lit.ConstantValue is { HasValue: true, Value: null })
                    {
                        result = EmitConst(MirConst.Null, lit.Syntax);
                        return true;
                    }
                    return false;
                }
                if (!TryConvertConstValue(lit.ConstantValue.Value, litType, out MirConst cst))
                    return false;
                result = EmitConst(cst, lit.Syntax);
                return true;

            case IDefaultValueOperation def:
                if (!MirType.TryFromRoslyn(def.Type, out MirType defType))
                    return false;
                result = EmitDefault(defType, def.Syntax);
                return true;

            case IParameterReferenceOperation pr:
                if (!_paramLocalIds.TryGetValue(pr.Parameter, out int pLocal))
                    return false;
                result = Emit(new MirInst
                {
                    Op = MirOp.LoadLocal,
                    Result = _fn.NewValue(),
                    Type = _fn.Locals[pLocal].Type,
                    LocalId = pLocal,
                    Location = Loc(pr.Syntax),
                });
                return true;

            case ILocalReferenceOperation lr:
                if (lr.Local.IsConst)
                {
                    if (!MirType.TryFromRoslyn(lr.Type, out MirType cType) ||
                        !TryConvertConstValue(lr.Local.ConstantValue, cType, out MirConst lCst))
                        return false;
                    result = EmitConst(lCst, lr.Syntax);
                    return true;
                }
                if (!_localIds.TryGetValue(lr.Local, out int lId))
                    return false;
                result = Emit(new MirInst
                {
                    Op = MirOp.LoadLocal,
                    Result = _fn.NewValue(),
                    Type = _fn.Locals[lId].Type,
                    LocalId = lId,
                    Location = Loc(lr.Syntax),
                });
                return true;

            case IParenthesizedOperation paren:
                return TryVisitExpr(paren.Operand, out result, discardResult);

            case IBinaryOperation bin:
                return TryVisitBinary(bin, out result);

            case IUnaryOperation un:
                return TryVisitUnary(un, out result);

            case IConversionOperation conv:
                return TryVisitConversion(conv, out result);

            case IConditionalOperation cond:
                return TryVisitConditionalExpr(cond, out result);

            case ISimpleAssignmentOperation assign:
                return TryVisitSimpleAssignment(assign, out result);

            case ICompoundAssignmentOperation compound:
                return TryVisitCompoundAssignment(compound, out result);

            case IIncrementOrDecrementOperation incDec:
                return TryVisitIncDec(incDec, out result);

            case IObjectCreationOperation objCreate:
                return TryVisitStructCreate(objCreate, out result);

            case ITupleOperation tuple:
                return TryVisitTuple(tuple, out result);

            case IFieldReferenceOperation fieldRef:
                return TryVisitFieldGet(fieldRef, out result);

            case IPropertyReferenceOperation propRef:
                return TryVisitPropertyGet(propRef, out result);

            case IArrayElementReferenceOperation elemRef:
                return TryVisitElemGet(elemRef, out result);

            case IInvocationOperation call:
                return TryVisitCall(call, out result, discardResult);

            default:
                return false;
        }
    }

    private bool IsInCheckedContext(SyntaxNode node)
    {
        for (SyntaxNode? cur = node; cur is not null; cur = cur.Parent)
        {
            if (cur is CheckedExpressionSyntax ce)
                return ce.Keyword.IsKind(SyntaxKind.CheckedKeyword);
            if (cur is CheckedStatementSyntax cs)
                return cs.Keyword.IsKind(SyntaxKind.CheckedKeyword);
            if (cur is BaseMethodDeclarationSyntax or AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax)
                break;
        }
        return _fn.IsCheckedDefault;
    }

    private static bool IsBuiltinOrBigIntegerOp(IMethodSymbol? method) =>
        method is null ||
        (method.ContainingType is { Name: "BigInteger" } ct &&
         ct.ContainingNamespace?.ToDisplayString() == "System.Numerics");

    private bool TryVisitBinary(IBinaryOperation bin, out int result)
    {
        result = -1;
        if (!IsBuiltinOrBigIntegerOp(bin.OperatorMethod))
            return false;

        if (bin.OperatorKind == BinaryOperatorKind.ConditionalAnd)
            return TryVisitShortCircuit(bin, isAnd: true, out result);
        if (bin.OperatorKind == BinaryOperatorKind.ConditionalOr)
            return TryVisitShortCircuit(bin, isAnd: false, out result);

        if (!MirType.TryFromRoslyn(bin.Type, out MirType resType))
            return false;

        // A C# constant is evaluated before VM overflow checks and string encoding.
        // Values discovered later by SCCP must still obey the runtime rules.
        if (TryExtractConst(bin, resType, out MirConst constant))
        {
            result = EmitConst(constant, bin.Syntax);
            return true;
        }

        MirOp? op = bin.OperatorKind switch
        {
            BinaryOperatorKind.Add => MirOp.Add,
            BinaryOperatorKind.Subtract => MirOp.Sub,
            BinaryOperatorKind.Multiply => MirOp.Mul,
            BinaryOperatorKind.Divide => MirOp.Div,
            BinaryOperatorKind.Remainder => MirOp.Mod,
            BinaryOperatorKind.And => MirOp.And,
            BinaryOperatorKind.Or => MirOp.Or,
            BinaryOperatorKind.ExclusiveOr => MirOp.Xor,
            BinaryOperatorKind.LeftShift => MirOp.Shl,
            BinaryOperatorKind.RightShift => MirOp.Shr,
            BinaryOperatorKind.UnsignedRightShift => MirOp.UShr,
            BinaryOperatorKind.Equals => MirOp.Eq,
            BinaryOperatorKind.NotEquals => MirOp.Ne,
            BinaryOperatorKind.LessThan => MirOp.Lt,
            BinaryOperatorKind.LessThanOrEqual => MirOp.Le,
            BinaryOperatorKind.GreaterThan => MirOp.Gt,
            BinaryOperatorKind.GreaterThanOrEqual => MirOp.Ge,
            _ => null,
        };
        if (op is null)
            return false;

        if (!TryVisitExpr(bin.LeftOperand, out int lv, discardResult: false) ||
            !TryVisitExpr(bin.RightOperand, out int rv, discardResult: false))
            return false;

        // Only allow supported operand type combos.
        bool isStringConcat = op == MirOp.Add && resType.Kind == MirTypeKind.String;
        if (isStringConcat)
        {
            if (bin.LeftOperand.Type?.SpecialType != SpecialType.System_String ||
                bin.RightOperand.Type?.SpecialType != SpecialType.System_String)
                return false;
        }
        else if (op is MirOp.Eq or MirOp.Ne)
        {
            if (!MirType.TryFromRoslyn(bin.LeftOperand.Type, out MirType lt) || !lt.IsScalar ||
                !MirType.TryFromRoslyn(bin.RightOperand.Type, out MirType rt) || !rt.IsScalar)
                return false;
        }
        else if (resType.Kind is not (MirTypeKind.Int or MirTypeKind.Bool))
        {
            return false;
        }

        if (op == MirOp.UShr && resType.IntWidth == MirIntWidth.BigInt)
            return false;
        if (op == MirOp.Shl && resType.IntWidth == MirIntWidth.BigInt && IsInCheckedContext(bin.Syntax))
            return false;

        bool skipDivOverflow = false;
        if (op is MirOp.Div or MirOp.Mod)
        {
            IOperation divLeft = bin.LeftOperand;
            while (divLeft is IParenthesizedOperation p)
                divLeft = p.Operand;
            if (divLeft is IConversionOperation c && !c.Conversion.IsUserDefined && c.Operand.Type is not null)
                divLeft = c.Operand;
            skipDivOverflow =
                MirType.TryFromRoslyn(divLeft.Type, out MirType leftDivType) &&
                leftDivType.IntWidth is MirIntWidth.SByte or MirIntWidth.Byte or MirIntWidth.Int16 or MirIntWidth.UInt16 or MirIntWidth.Char;
        }

        result = Emit(new MirInst
        {
            Op = op.Value,
            Result = _fn.NewValue(),
            Type = resType,
            Args = { lv, rv },
            IsChecked = IsInCheckedContext(bin.Syntax) && op is MirOp.Add or MirOp.Sub or MirOp.Mul or MirOp.Div or MirOp.Mod,
            SkipDivOverflow = skipDivOverflow,
            Location = Loc(bin.Syntax),
        });
        return true;
    }

    private bool TryVisitShortCircuit(IBinaryOperation bin, bool isAnd, out int result)
    {
        result = -1;
        if (!TryVisitExpr(bin.LeftOperand, out int lv, discardResult: false))
            return false;

        MirLocal temp = _fn.NewLocal("$sc", MirType.Bool);
        MirBlock rhsBlock = _fn.NewBlock();
        MirBlock shortBlock = _fn.NewBlock();
        MirBlock mergeBlock = _fn.NewBlock();

        Emit(new MirInst
        {
            Op = MirOp.BrIf,
            Type = MirType.Void,
            Args = { lv },
            TrueBlock = isAnd ? rhsBlock.Id : shortBlock.Id,
            FalseBlock = isAnd ? shortBlock.Id : rhsBlock.Id,
            Location = Loc(bin.Syntax),
        });

        SwitchBlock(shortBlock);
        int shortVal = EmitConst(MirConst.FromBool(!isAnd), bin.Syntax);
        Emit(new MirInst { Op = MirOp.StoreLocal, Type = MirType.Void, LocalId = temp.Id, Args = { shortVal } });
        Emit(new MirInst { Op = MirOp.Br, Type = MirType.Void, TrueBlock = mergeBlock.Id });

        SwitchBlock(rhsBlock);
        if (!TryVisitExpr(bin.RightOperand, out int rv, discardResult: false))
            return false;
        Emit(new MirInst { Op = MirOp.StoreLocal, Type = MirType.Void, LocalId = temp.Id, Args = { rv } });
        Emit(new MirInst { Op = MirOp.Br, Type = MirType.Void, TrueBlock = mergeBlock.Id });

        SwitchBlock(mergeBlock);
        result = Emit(new MirInst
        {
            Op = MirOp.LoadLocal,
            Result = _fn.NewValue(),
            Type = MirType.Bool,
            LocalId = temp.Id,
            Location = Loc(bin.Syntax),
        });
        return true;
    }

    private bool TryVisitUnary(IUnaryOperation un, out int result)
    {
        result = -1;
        if (!IsBuiltinOrBigIntegerOp(un.OperatorMethod))
            return false;
        if (!MirType.TryFromRoslyn(un.Type, out MirType resType))
            return false;

        if (!TryVisitExpr(un.Operand, out int operand, discardResult: false))
            return false;

        switch (un.OperatorKind)
        {
            case UnaryOperatorKind.Plus:
                result = operand;
                return true;
            case UnaryOperatorKind.Minus when resType.Kind == MirTypeKind.Int:
                {
                    IOperation opUn = un.Operand;
                    while (opUn is IParenthesizedOperation p)
                        opUn = p.Operand;
                    while (opUn is IConversionOperation c && !c.Conversion.IsUserDefined && c.Operand.Type is not null &&
                        MirType.TryFromRoslyn(c.Type, out MirType ct) &&
                        MirType.TryFromRoslyn(c.Operand.Type, out MirType ot) &&
                        ct.Kind == MirTypeKind.Int && ot.Kind == MirTypeKind.Int &&
                        MirType.IsWideningInt(ot.IntWidth, ct.IntWidth))
                    {
                        opUn = c.Operand;
                    }
                    bool skipNegRange = false;
                    if (MirType.TryFromRoslyn(opUn.Type, out MirType opType) && opType.Kind == MirTypeKind.Int)
                    {
                        skipNegRange =
                            (resType.IntWidth == MirIntWidth.Int32 &&
                             opType.IntWidth is MirIntWidth.SByte or MirIntWidth.Byte or MirIntWidth.Int16 or MirIntWidth.UInt16 or MirIntWidth.Char) ||
                            (resType.IntWidth == MirIntWidth.Int64 &&
                             opType.IntWidth is MirIntWidth.SByte or MirIntWidth.Byte or MirIntWidth.Int16 or MirIntWidth.UInt16 or MirIntWidth.Char or MirIntWidth.Int32 or MirIntWidth.UInt32);
                    }
                    result = Emit(new MirInst
                    {
                        Op = MirOp.Neg,
                        Result = _fn.NewValue(),
                        Type = resType,
                        Args = { operand },
                        IsChecked = IsInCheckedContext(un.Syntax),
                        SkipRangeCheck = skipNegRange,
                        Location = Loc(un.Syntax),
                    });
                    return true;
                }
            case UnaryOperatorKind.Not when resType.Kind == MirTypeKind.Bool:
                result = EmitNot(operand, un.Syntax);
                return true;
            case UnaryOperatorKind.BitwiseNegation when resType.Kind == MirTypeKind.Int:
                result = Emit(new MirInst
                {
                    Op = MirOp.BitNot,
                    Result = _fn.NewValue(),
                    Type = resType,
                    Args = { operand },
                    Location = Loc(un.Syntax),
                });
                return true;
            default:
                return false;
        }
    }

    private int EmitNot(int value, SyntaxNode node) => Emit(new MirInst
    {
        Op = MirOp.Not,
        Result = _fn.NewValue(),
        Type = MirType.Bool,
        Args = { value },
        Location = Loc(node),
    });

    private bool TryVisitConversion(IConversionOperation conv, out int result)
    {
        result = -1;
        if (!MirType.TryFromRoslyn(conv.Type, out MirType targetType))
            return false;

        if (conv.Conversion.IsUserDefined)
        {
            if (conv.OperatorMethod is { } opMethod && HasDeclarativeExtern(opMethod))
            {
                // ByteString's string conversion is a NOP at runtime. Only constants
                // converted directly to ByteString use the framework's literal encoding.
                if (targetType.Kind == MirTypeKind.ByteString && conv.Type?.Name == "ByteString" &&
                    TryExtractConst(conv.Operand, MirType.String, out MirConst literal) && literal.Value is string text)
                {
                    result = EmitConst(MirConst.FromByteString(text), conv.Syntax);
                    return true;
                }
                if (!TryVisitArgument(conv.Operand, opMethod.Parameters[0], out int opSrc))
                    return false;
                _externCallees.Add(opMethod);
                result = Emit(new MirInst
                {
                    Op = MirOp.CallExtern,
                    Result = _fn.NewValue(),
                    Type = targetType,
                    CalleeSymbol = opMethod,
                    Args = { opSrc },
                    Location = Loc(conv.Syntax),
                });
                return true;
            }
            if (conv.OperatorMethod is null || !IsBuiltinOrBigIntegerOp(conv.OperatorMethod))
                return false;
        }
        else if (!IsBuiltinOrBigIntegerOp(conv.OperatorMethod))
        {
            return false;
        }

        if (conv.Operand.ConstantValue is { HasValue: true, Value: null } &&
            targetType.Kind is MirTypeKind.String or MirTypeKind.Bytes or MirTypeKind.ByteString or MirTypeKind.Array or MirTypeKind.Unknown)
        {
            result = EmitConst(MirConst.Null, conv.Syntax);
            return true;
        }

        if (!TryVisitExpr(conv.Operand, out int srcVal, discardResult: false))
            return false;

        if (!MirType.TryFromRoslyn(conv.Operand.Type, out MirType srcType))
            return false;

        if (srcType.Equals(targetType))
        {
            if (srcType.Kind is MirTypeKind.ByteString or MirTypeKind.Array or MirTypeKind.Unknown &&
                !conv.Conversion.IsImplicit &&
                !SymbolEqualityComparer.Default.Equals(conv.Operand.Type, conv.Type))
            {
                return false;
            }
            result = srcVal;
            return true;
        }

        if (srcType.Kind == MirTypeKind.Unknown && targetType.Kind != MirTypeKind.Unknown)
            return false;

        if (targetType.Kind == MirTypeKind.Unknown)
        {
            if (conv.Type?.SpecialType != SpecialType.System_Object || !srcType.IsScalar)
                return false;
            result = srcVal;
            return true;
        }

        if (srcType.Kind == MirTypeKind.Int && targetType.Kind == MirTypeKind.Int)
        {
            bool widening = MirType.IsWideningInt(srcType.IntWidth, targetType.IntWidth);
            result = Emit(new MirInst
            {
                Op = MirOp.Convert,
                Result = _fn.NewValue(),
                Type = targetType,
                CastWidth = targetType.IntWidth,
                Args = { srcVal },
                // BigInteger's explicit conversions check the range even in unchecked code.
                IsChecked = !widening && (srcType.IntWidth == MirIntWidth.BigInt || IsInCheckedContext(conv.Syntax)),
                SkipRangeCheck = widening,
                Location = Loc(conv.Syntax),
            });
            return true;
        }

        if (srcType.Kind == MirTypeKind.Null &&
            targetType.Kind is MirTypeKind.String or MirTypeKind.Bytes or MirTypeKind.ByteString or MirTypeKind.Array or MirTypeKind.Unknown)
        {
            result = srcVal;
            return true;
        }

        return false;
    }

    private bool EmitCondBranch(IOperation cond, int trueBlockId, int falseBlockId)
    {
        while (cond is IParenthesizedOperation paren)
            cond = paren.Operand;

        if (cond is IUnaryOperation { OperatorKind: UnaryOperatorKind.Not, OperatorMethod: null } un &&
            un.Type?.SpecialType == SpecialType.System_Boolean &&
            un.Operand.Type?.SpecialType == SpecialType.System_Boolean)
        {
            return EmitCondBranch(un.Operand, falseBlockId, trueBlockId);
        }

        if (cond is IBinaryOperation { OperatorMethod: null } bin &&
            bin.Type?.SpecialType == SpecialType.System_Boolean &&
            bin.OperatorKind is BinaryOperatorKind.ConditionalAnd or BinaryOperatorKind.ConditionalOr)
        {
            MirBlock rhsBlock = _fn.NewBlock();
            bool isAnd = bin.OperatorKind == BinaryOperatorKind.ConditionalAnd;
            if (!EmitCondBranch(bin.LeftOperand, isAnd ? rhsBlock.Id : trueBlockId, isAnd ? falseBlockId : rhsBlock.Id))
                return false;
            SwitchBlock(rhsBlock);
            return EmitCondBranch(bin.RightOperand, trueBlockId, falseBlockId);
        }

        if (!TryVisitExpr(cond, out int condVal, discardResult: false))
            return false;

        Emit(new MirInst
        {
            Op = MirOp.BrIf,
            Type = MirType.Void,
            Args = { condVal },
            TrueBlock = trueBlockId,
            FalseBlock = falseBlockId,
            Location = Loc(cond.Syntax),
        });
        return true;
    }

    private bool TryVisitConditionalExpr(IConditionalOperation cond, out int result)
    {
        result = -1;
        if (cond.WhenFalse is null || !MirType.TryFromRoslyn(cond.Type, out MirType resType))
            return false;

        MirLocal temp = _fn.NewLocal("$cond", resType);
        MirBlock thenBlock = _fn.NewBlock();
        MirBlock elseBlock = _fn.NewBlock();
        MirBlock mergeBlock = _fn.NewBlock();

        if (!EmitCondBranch(cond.Condition, thenBlock.Id, elseBlock.Id))
            return false;

        SwitchBlock(thenBlock);
        if (!TryVisitExpr(cond.WhenTrue, out int tv, discardResult: false))
            return false;
        tv = MaybeCopyAggregate(cond.WhenTrue, tv, resType);
        Emit(new MirInst { Op = MirOp.StoreLocal, Type = MirType.Void, LocalId = temp.Id, Args = { tv } });
        Emit(new MirInst { Op = MirOp.Br, Type = MirType.Void, TrueBlock = mergeBlock.Id });

        SwitchBlock(elseBlock);
        if (!TryVisitExpr(cond.WhenFalse, out int fv, discardResult: false))
            return false;
        fv = MaybeCopyAggregate(cond.WhenFalse, fv, resType);
        Emit(new MirInst { Op = MirOp.StoreLocal, Type = MirType.Void, LocalId = temp.Id, Args = { fv } });
        Emit(new MirInst { Op = MirOp.Br, Type = MirType.Void, TrueBlock = mergeBlock.Id });

        SwitchBlock(mergeBlock);
        result = Emit(new MirInst
        {
            Op = MirOp.LoadLocal,
            Result = _fn.NewValue(),
            Type = resType,
            LocalId = temp.Id,
            Location = Loc(cond.Syntax),
        });
        return true;
    }

    private bool TryVisitSimpleAssignment(ISimpleAssignmentOperation assign, out int result)
    {
        result = -1;
        if (assign.Target is IArrayElementReferenceOperation elemRef &&
            elemRef.Indices.Length == 1 &&
            MirType.TryFromRoslyn(elemRef.ArrayReference.Type, out MirType arrType) &&
            arrType.Kind is MirTypeKind.Bytes or MirTypeKind.Array)
        {
            if (!TryVisitExpr(elemRef.ArrayReference, out int arrVal, discardResult: false) ||
                !TryVisitExpr(elemRef.Indices[0], out int idxVal, discardResult: false) ||
                !TryVisitExpr(assign.Value, out int elemRhs, discardResult: false))
                return false;
            Emit(new MirInst
            {
                Op = MirOp.ElemSet,
                Type = MirType.Void,
                Args = { arrVal, idxVal, elemRhs },
                Location = Loc(assign.Syntax),
            });
            result = elemRhs;
            return true;
        }

        if (!TryVisitExpr(assign.Value, out int rhs, discardResult: false))
            return false;

        if (TryResolveLocalTarget(assign.Target, out int localId))
        {
            MirType targetType = _fn.Locals[localId].Type;
            rhs = MaybeCopyAggregate(assign.Value, rhs, targetType);
            Emit(new MirInst
            {
                Op = MirOp.StoreLocal,
                Type = MirType.Void,
                LocalId = localId,
                Args = { rhs },
                Location = Loc(assign.Syntax),
            });
            result = rhs;
            return true;
        }

        if (assign.Target is IFieldReferenceOperation fieldRef &&
            !fieldRef.Field.IsStatic &&
            fieldRef.Instance is not null &&
            TryResolveLocalTarget(fieldRef.Instance, out int aggLocalId) &&
            _fn.Locals[aggLocalId].IsAggregate)
        {
            int fieldIndex = MethodConvert.GetFieldIndex(fieldRef.Instance.Type, fieldRef.Field);
            int objVal = Emit(new MirInst
            {
                Op = MirOp.LoadLocal,
                Result = _fn.NewValue(),
                Type = _fn.Locals[aggLocalId].Type,
                LocalId = aggLocalId,
                Location = Loc(fieldRef.Syntax),
            });
            Emit(new MirInst
            {
                Op = MirOp.FieldSet,
                Type = MirType.Void,
                FieldIndex = fieldIndex,
                Args = { objVal, rhs },
                Location = Loc(assign.Syntax),
            });
            result = rhs;
            return true;
        }

        return false;
    }

    private bool TryVisitCompoundAssignment(ICompoundAssignmentOperation compound, out int result)
    {
        result = -1;
        // The operator itself can be built in while either conversion calls user code.
        if (!IsBuiltinOrBigIntegerOp(compound.OperatorMethod) ||
            compound.InConversion.IsUserDefined || compound.OutConversion.IsUserDefined)
            return false;
        if (!MirType.TryFromRoslyn(compound.Type, out MirType resType))
            return false;

        MirOp? op = compound.OperatorKind switch
        {
            BinaryOperatorKind.Add => MirOp.Add,
            BinaryOperatorKind.Subtract => MirOp.Sub,
            BinaryOperatorKind.Multiply => MirOp.Mul,
            BinaryOperatorKind.Divide => MirOp.Div,
            BinaryOperatorKind.Remainder => MirOp.Mod,
            BinaryOperatorKind.And => MirOp.And,
            BinaryOperatorKind.Or => MirOp.Or,
            BinaryOperatorKind.ExclusiveOr => MirOp.Xor,
            BinaryOperatorKind.LeftShift => MirOp.Shl,
            BinaryOperatorKind.RightShift => MirOp.Shr,
            BinaryOperatorKind.UnsignedRightShift => MirOp.UShr,
            _ => null,
        };
        if (op is null)
            return false;

        if (!TryVisitReadWriteTarget(compound.Target, out Func<int>? read, out Action<int>? write, out MirType targetType))
            return false;
        // ByteString += uses implicit string conversions, not integer addition.
        if (op == MirOp.Add && targetType.Kind is not (MirTypeKind.Int or MirTypeKind.String))
            return false;
        if (op == MirOp.Add && targetType.Kind == MirTypeKind.String && compound.Value.Type?.SpecialType != SpecialType.System_String)
            return false;
        if (op == MirOp.UShr && targetType.IntWidth == MirIntWidth.BigInt)
            return false;
        if (op == MirOp.Shl && targetType.IntWidth == MirIntWidth.BigInt && IsInCheckedContext(compound.Syntax))
            return false;

        int cur = read!();
        if (!TryVisitExpr(compound.Value, out int rhs, discardResult: false))
            return false;
        // Signed small dividends are promoted to int. MinValue / -1 fits in int,
        // but the conversion back to sbyte or short must still wrap or throw.
        bool isSmallDivision = op == MirOp.Div && targetType.IntWidth is MirIntWidth.SByte or MirIntWidth.Int16;
        bool needsNarrowing = isSmallDivision || (op is MirOp.Shl or MirOp.Shr or MirOp.UShr &&
            targetType.IntWidth is MirIntWidth.SByte or MirIntWidth.Byte or MirIntWidth.Int16 or MirIntWidth.UInt16 or MirIntWidth.Char);
        int updated = Emit(new MirInst
        {
            Op = op.Value,
            Result = _fn.NewValue(),
            Type = needsNarrowing ? MirType.Int32 : targetType,
            Args = { cur, rhs },
            SkipDivOverflow = isSmallDivision,
            IsChecked = IsInCheckedContext(compound.Syntax) && op is MirOp.Add or MirOp.Sub or MirOp.Mul or MirOp.Div or MirOp.Mod,
            Location = Loc(compound.Syntax),
        });
        if (needsNarrowing)
        {
            updated = Emit(new MirInst
            {
                Op = MirOp.Convert,
                Result = _fn.NewValue(),
                Type = targetType,
                CastWidth = targetType.IntWidth,
                Args = { updated },
                IsChecked = IsInCheckedContext(compound.Syntax),
                Location = Loc(compound.Syntax),
            });
        }
        write!(updated);
        result = updated;
        return true;
    }

    private bool TryVisitIncDec(IIncrementOrDecrementOperation incDec, out int result)
    {
        result = -1;
        if (!IsBuiltinOrBigIntegerOp(incDec.OperatorMethod))
            return false;
        if (!TryVisitReadWriteTarget(incDec.Target, out Func<int>? read, out Action<int>? write, out MirType targetType) ||
            targetType.Kind != MirTypeKind.Int)
            return false;

        int oldVal = read!();
        int one = EmitConst(MirConst.FromInt(BigInteger.One, targetType.IntWidth), incDec.Syntax);
        int newVal = Emit(new MirInst
        {
            Op = incDec.Kind == OperationKind.Increment ? MirOp.Add : MirOp.Sub,
            Result = _fn.NewValue(),
            Type = targetType,
            Args = { oldVal, one },
            IsChecked = IsInCheckedContext(incDec.Syntax),
            Location = Loc(incDec.Syntax),
        });
        write!(newVal);
        result = incDec.IsPostfix ? oldVal : newVal;
        return true;
    }

    private bool TryVisitReadWriteTarget(
        IOperation target,
        out Func<int>? read,
        out Action<int>? write,
        out MirType targetType)
    {
        read = null;
        write = null;
        targetType = MirType.Unknown;

        if (TryResolveLocalTarget(target, out int localId))
        {
            targetType = _fn.Locals[localId].Type;
            MirType lt = targetType;
            read = () => Emit(new MirInst
            {
                Op = MirOp.LoadLocal,
                Result = _fn.NewValue(),
                Type = lt,
                LocalId = localId,
                Location = Loc(target.Syntax),
            });
            write = val => Emit(new MirInst
            {
                Op = MirOp.StoreLocal,
                Type = MirType.Void,
                LocalId = localId,
                Args = { val },
                Location = Loc(target.Syntax),
            });
            return true;
        }

        if (target is IFieldReferenceOperation fieldRef &&
            !fieldRef.Field.IsStatic &&
            fieldRef.Instance is not null &&
            TryResolveLocalTarget(fieldRef.Instance, out int aggLocalId) &&
            _fn.Locals[aggLocalId].IsAggregate &&
            MirType.TryFromRoslyn(fieldRef.Type, out targetType))
        {
            int fieldIndex = MethodConvert.GetFieldIndex(fieldRef.Instance.Type, fieldRef.Field);
            MirType aggType = _fn.Locals[aggLocalId].Type;
            MirType ft = targetType;
            read = () =>
            {
                int obj = Emit(new MirInst
                {
                    Op = MirOp.LoadLocal,
                    Result = _fn.NewValue(),
                    Type = aggType,
                    LocalId = aggLocalId,
                    Location = Loc(fieldRef.Syntax),
                });
                return Emit(new MirInst
                {
                    Op = MirOp.FieldGet,
                    Result = _fn.NewValue(),
                    Type = ft,
                    FieldIndex = fieldIndex,
                    Args = { obj },
                    Location = Loc(fieldRef.Syntax),
                });
            };
            write = val =>
            {
                int obj = Emit(new MirInst
                {
                    Op = MirOp.LoadLocal,
                    Result = _fn.NewValue(),
                    Type = aggType,
                    LocalId = aggLocalId,
                    Location = Loc(fieldRef.Syntax),
                });
                Emit(new MirInst
                {
                    Op = MirOp.FieldSet,
                    Type = MirType.Void,
                    FieldIndex = fieldIndex,
                    Args = { obj, val },
                    Location = Loc(fieldRef.Syntax),
                });
            };
            return true;
        }

        return false;
    }

    private bool TryVisitStructCreate(IObjectCreationOperation create, out int result)
    {
        result = -1;
        if (create.Type is not INamedTypeSymbol { IsValueType: true, TypeKind: TypeKind.Struct, IsTupleType: false } type)
            return false;
        if (create.Arguments.Length != 0 || (create.Constructor is not null && !create.Constructor.IsImplicitlyDeclared))
            return false;
        if (type.DeclaringSyntaxReferences.IsEmpty)
            return false;
        if (!MirType.TryFromRoslyn(type, out MirType aggType) || !aggType.IsAggregate)
            return false;

        IFieldSymbol[] fields = type.GetFields();
        foreach (IFieldSymbol f in fields)
        {
            if (HasCustomFieldInitializer(f))
                return false;
        }

        int[] fieldVals = new int[fields.Length];
        for (int i = 0; i < fields.Length; i++)
            fieldVals[i] = EmitConst(MirConst.DefaultFor(aggType.Fields[i]), create.Syntax);

        if (create.Initializer is not null)
        {
            foreach (IOperation init in create.Initializer.Initializers)
            {
                if (init is not ISimpleAssignmentOperation assign ||
                    assign.Target is not IFieldReferenceOperation fieldRef ||
                    fieldRef.Field.IsStatic)
                    return false;
                int idx = MethodConvert.GetFieldIndex(type, fieldRef.Field);
                if ((uint)idx >= (uint)fieldVals.Length)
                    return false;
                if (!TryVisitExpr(assign.Value, out int val, discardResult: false))
                    return false;
                fieldVals[idx] = val;
            }
        }

        MirInst alloc = new()
        {
            Op = MirOp.AllocAggregate,
            Result = _fn.NewValue(),
            Type = aggType,
            Location = Loc(create.Syntax),
        };
        alloc.Args.AddRange(fieldVals);
        result = Emit(alloc);
        return true;
    }

    private static bool HasCustomFieldInitializer(IFieldSymbol field)
    {
        if (field.GetAttributes().Any(static a => a.AttributeClass?.Name == "InitialValueAttribute"))
            return true;
        foreach (SyntaxReference sr in field.DeclaringSyntaxReferences)
        {
            if (sr.GetSyntax() is VariableDeclaratorSyntax { Initializer: not null })
                return true;
        }
        return false;
    }

    private bool TryVisitTuple(ITupleOperation tuple, out int result)
    {
        result = -1;
        if (!MirType.TryFromRoslyn(tuple.Type, out MirType aggType) || !aggType.IsAggregate)
            return false;
        if (tuple.Elements.Length != aggType.Fields.Count)
            return false;

        int[] vals = new int[tuple.Elements.Length];
        for (int i = 0; i < tuple.Elements.Length; i++)
        {
            if (!TryVisitExpr(tuple.Elements[i], out int v, discardResult: false))
                return false;
            vals[i] = v;
        }

        MirInst alloc = new()
        {
            Op = MirOp.AllocAggregate,
            Result = _fn.NewValue(),
            Type = aggType,
            Location = Loc(tuple.Syntax),
        };
        alloc.Args.AddRange(vals);
        result = Emit(alloc);
        return true;
    }

    private bool TryVisitFieldGet(IFieldReferenceOperation fieldRef, out int result)
    {
        result = -1;
        if (fieldRef.Field.IsStatic || fieldRef.Instance is null)
            return false;
        if (!MirType.TryFromRoslyn(fieldRef.Instance.Type, out MirType aggType) || !aggType.IsAggregate)
            return false;
        if (!MirType.TryFromRoslyn(fieldRef.Type, out MirType fieldType) || !fieldType.IsScalar)
            return false;

        int fieldIndex = MethodConvert.GetFieldIndex(fieldRef.Instance.Type, fieldRef.Field);
        if (!TryVisitExpr(fieldRef.Instance, out int objVal, discardResult: false))
            return false;

        result = Emit(new MirInst
        {
            Op = MirOp.FieldGet,
            Result = _fn.NewValue(),
            Type = fieldType,
            FieldIndex = fieldIndex,
            Args = { objVal },
            Location = Loc(fieldRef.Syntax),
        });
        return true;
    }

    private static bool HasDeclarativeExtern(IMethodSymbol target)
    {
        if (!target.IsExtern ||
            target.IsGenericMethod ||
            !target.ContainingType.TypeArguments.IsEmpty ||
            target.Parameters.Any(static p => p.RefKind != RefKind.None || p.IsParams))
            return false;

        if (target.GetAttributes().Any(static a =>
                a.AttributeClass?.Name is nameof(SyscallAttribute) or nameof(OpCodeAttribute)))
            return true;

        return target.ContainingType.GetAttributes().Any(static a =>
            a.AttributeClass?.Name == nameof(ContractAttribute));
    }

    private bool TryVisitPropertyGet(IPropertyReferenceOperation propRef, out int result)
    {
        result = -1;
        if (propRef.Instance is not null &&
            propRef.Arguments.IsEmpty &&
            propRef.Property.Name == "Length" &&
            MirType.TryFromRoslyn(propRef.Instance.Type, out MirType recvType) &&
            recvType.Kind is MirTypeKind.String or MirTypeKind.Bytes or MirTypeKind.ByteString or MirTypeKind.Array)
        {
            if (!TryVisitExpr(propRef.Instance, out int recvVal, discardResult: false))
                return false;
            result = Emit(new MirInst
            {
                Op = MirOp.Len,
                Result = _fn.NewValue(),
                Type = MirType.Int32,
                Args = { recvVal },
                Location = Loc(propRef.Syntax),
            });
            return true;
        }

        if (propRef.Property.GetMethod is { } getter && HasDeclarativeExtern(getter))
        {
            if (!MirType.TryFromRoslyn(getter.ReturnType, out MirType retType) || retType.Kind == MirTypeKind.Void)
                return false;
            MirInst callInst = new()
            {
                Op = MirOp.CallExtern,
                Result = _fn.NewValue(),
                Type = retType,
                CalleeSymbol = getter,
                Location = Loc(propRef.Syntax),
            };
            if (!getter.IsStatic)
            {
                if (propRef.Instance is null || !TryVisitExpr(propRef.Instance, out int recvVal, discardResult: false))
                    return false;
                callInst.Args.Add(recvVal);
            }
            if (!TryVisitArguments(propRef.Arguments, getter, out var argVals))
                return false;
            callInst.Args.AddRange(argVals);
            _externCallees.Add(getter);
            result = Emit(callInst);
            return true;
        }

        return false;
    }

    private bool TryVisitElemGet(IArrayElementReferenceOperation elemRef, out int result)
    {
        result = -1;
        if (elemRef.Indices.Length != 1 ||
            !MirType.TryFromRoslyn(elemRef.ArrayReference.Type, out MirType arrType))
            return false;

        MirType elemType;
        if (arrType.Kind == MirTypeKind.Bytes)
            elemType = MirType.Byte;
        else if (arrType.Kind == MirTypeKind.Array && arrType.ElementType is not null)
            elemType = arrType.ElementType;
        else
            return false;

        if (!TryVisitExpr(elemRef.ArrayReference, out int arrVal, discardResult: false) ||
            !TryVisitExpr(elemRef.Indices[0], out int idxVal, discardResult: false))
            return false;

        result = Emit(new MirInst
        {
            Op = MirOp.ElemGet,
            Result = _fn.NewValue(),
            Type = elemType,
            Args = { arrVal, idxVal },
            Location = Loc(elemRef.Syntax),
        });
        return true;
    }

    private bool TryVisitCall(IInvocationOperation call, out int result, bool discardResult)
    {
        result = -1;
        IMethodSymbol target = call.TargetMethod;
        if (target.Name == "Parse" &&
            target.ContainingType.Name is "UInt160" or "UInt256" or "ECPoint" &&
            target.ContainingType.ContainingNamespace?.ToDisplayString() == "Neo.SmartContract.Framework")
            return false;
        if (HasDeclarativeExtern(target))
        {
            if (!MirType.TryFromRoslyn(target.ReturnType, out MirType extRetType))
                return false;
            MirInst extInst = new()
            {
                Op = MirOp.CallExtern,
                Result = extRetType.Kind == MirTypeKind.Void ? -1 : _fn.NewValue(),
                Type = extRetType,
                CalleeSymbol = target,
                Location = Loc(call.Syntax),
            };
            if (!target.IsStatic)
            {
                if (call.Instance is null || !TryVisitExpr(call.Instance, out int recvVal, discardResult: false))
                    return false;
                extInst.Args.Add(recvVal);
            }
            if (!TryVisitArguments(call.Arguments, target, out var extArgs))
                return false;
            extInst.Args.AddRange(extArgs);
            _externCallees.Add(target);
            result = Emit(extInst);
            _ = discardResult;
            return true;
        }

        if (!target.IsStatic ||
            target.IsExtern ||
            target.IsVirtual ||
            target.IsAbstract ||
            target.IsGenericMethod ||
            target.ContainingType.DeclaringSyntaxReferences.IsEmpty ||
            !target.ContainingType.TypeArguments.IsEmpty ||
            target.Parameters.Any(static p => p.RefKind != RefKind.None || p.IsParams))
            return false;

        if (!MirType.TryFromRoslyn(target.ReturnType, out MirType retType) ||
            !TryVisitArguments(call.Arguments, target, out var argVals))
            return false;

        _directCallees.Add(target);
        MirInst callInst = new()
        {
            Op = MirOp.CallDirect,
            Result = retType.Kind == MirTypeKind.Void ? -1 : _fn.NewValue(),
            Type = retType,
            CalleeSymbol = target,
            Location = Loc(call.Syntax),
        };
        callInst.Args.AddRange(argVals);
        result = Emit(callInst);
        _ = discardResult;
        return true;
    }

    private bool TryVisitArguments(ImmutableArray<IArgumentOperation> arguments, IMethodSymbol target, out int[] values)
    {
        // Evaluate and copy in source order, then pass the values in parameter order.
        values = new int[target.Parameters.Length];
        foreach (var arg in arguments)
        {
            if (arg.Parameter is null || !TryVisitArgument(arg.Value, arg.Parameter, out int value))
                return false;
            values[arg.Parameter.Ordinal] = value;
        }
        return true;
    }

    private bool TryVisitArgument(IOperation argument, IParameterSymbol parameter, out int value)
    {
        if (!TryVisitExpr(argument, out value, discardResult: false))
            return false;
        if (MirType.TryFromRoslyn(parameter.Type, out MirType type))
            value = MaybeCopyAggregate(argument, value, type);
        return true;
    }

    private int MaybeCopyAggregate(IOperation srcOp, int val, MirType targetType)
    {
        if (!targetType.IsAggregate)
            return val;
        while (srcOp is IParenthesizedOperation paren)
            srcOp = paren.Operand;
        if (srcOp is IConversionOperation conv && conv.Type is not null && conv.Operand.Type is not null &&
            MirType.TryFromRoslyn(conv.Type, out MirType ct) &&
            MirType.TryFromRoslyn(conv.Operand.Type, out MirType ot) &&
            ct.Equals(ot))
        {
            srcOp = conv.Operand;
        }
        if (srcOp is IObjectCreationOperation or ITupleOperation or IDefaultValueOperation)
            return val;
        return Emit(new MirInst
        {
            Op = MirOp.CopyAggregate,
            Result = _fn.NewValue(),
            Type = targetType,
            Args = { val },
            Location = Loc(srcOp.Syntax),
        });
    }

    private bool TryResolveLocalTarget(IOperation target, out int localId)
    {
        localId = -1;
        if (target is ILocalReferenceOperation lr && !lr.Local.IsConst && _localIds.TryGetValue(lr.Local, out localId))
            return true;
        if (target is IParameterReferenceOperation pr && _paramLocalIds.TryGetValue(pr.Parameter, out localId))
            return true;
        return false;
    }

    private int EnsureLocal(ILocalSymbol local, MirType type)
    {
        if (_localIds.TryGetValue(local, out int existing))
            return existing;
        MirLocal created = _fn.NewLocal(local.Name, type, local);
        _localIds[local] = created.Id;
        return created.Id;
    }

    private static bool TryExtractConst(IOperation op, MirType targetType, out MirConst cst)
    {
        cst = default;
        // Folding must not hide diagnostics for unsupported defaults such as default(double).
        if (!op.ConstantValue.HasValue || op.DescendantsAndSelf().Any(static part =>
            part is IDefaultValueOperation && !MirType.TryFromRoslyn(part.Type, out _)))
            return false;
        return TryConvertConstValue(op.ConstantValue.Value, targetType, out cst);
    }

    private static bool TryConvertConstValue(object? raw, MirType type, out MirConst cst)
    {
        cst = default;
        if (raw is null)
        {
            cst = MirConst.Null;
            return true;
        }
        if (type.Kind == MirTypeKind.Bool && raw is bool b)
        {
            cst = MirConst.FromBool(b);
            return true;
        }
        if (type.Kind == MirTypeKind.String && raw is string s)
        {
            cst = MirConst.FromString(s);
            return true;
        }
        if (type.Kind == MirTypeKind.Int)
        {
            BigInteger bi;
            switch (raw)
            {
                case sbyte v: bi = v; break;
                case byte v: bi = v; break;
                case short v: bi = v; break;
                case ushort v: bi = v; break;
                case char v: bi = v; break;
                case int v: bi = v; break;
                case uint v: bi = v; break;
                case long v: bi = v; break;
                case ulong v: bi = v; break;
                case BigInteger v: bi = v; break;
                default: return false;
            }
            cst = MirConst.FromInt(bi, type.IntWidth);
            return true;
        }
        return false;
    }
}
