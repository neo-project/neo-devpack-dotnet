// Copyright (C) 2015-2027 The Neo Project.
//
// Statement.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Neo.VM;
using System.Collections.Generic;
using System.Linq;

namespace Neo.Compiler
{
    internal partial class MethodConvert
    {
        /// <summary>
        /// Store the contexts of goto, break, continue targets
        /// </summary>
        internal class StatementContext(StatementSyntax statementSyntax,
            JumpTarget? breakTarget = null, JumpTarget? continueTarget = null,
            ExceptionHandlingState? tryState = null,
            JumpTarget? catchTarget = null, JumpTarget? finallyTarget = null, JumpTarget? endFinallyTarget = null,
            Dictionary<ILabelSymbol, JumpTarget>? gotoLabels = null,
            Dictionary<SwitchLabelSyntax, JumpTarget>? switchLabels = null
            )
        {
            public readonly StatementSyntax StatementSyntax = statementSyntax;
            public readonly JumpTarget? BreakTarget = breakTarget;
            public readonly JumpTarget? ContinueTarget = continueTarget;
            public ExceptionHandlingState? TryState = tryState;
            public readonly JumpTarget? CatchTarget = catchTarget;
            public readonly JumpTarget? FinallyTarget = finallyTarget;
            public readonly JumpTarget? EndFinallyTarget = endFinallyTarget;
            public Dictionary<ILabelSymbol, JumpTarget>? GotoLabels = gotoLabels;
            public Dictionary<SwitchLabelSyntax, JumpTarget>? SwitchLabels = switchLabels;
            // handles `break`, `continue` and `goto` in multi-layered nested try with finally
            // key: target of this ENDTRY
            // value: this ENDTRY
            public Dictionary<JumpTarget, JumpTarget>? AdditionalEndTryTargetToInstruction { get; protected set; } = null;

            /// <param name="target">Jump target of this added ENDTRY</param>
            /// <returns>The added ENDTRY</returns>
            /// <exception cref="CompilationException"></exception>
            public JumpTarget AddEndTry(JumpTarget target)
            {
                if (StatementSyntax is not TryStatementSyntax)
                    throw CompilationException.UnsupportedSyntax(StatementSyntax, $"Can only append ENDTRY for TryStatement. Got {StatementSyntax.GetType().Name}. This is a compiler bug.");
                AdditionalEndTryTargetToInstruction ??= [];
                if (AdditionalEndTryTargetToInstruction.TryGetValue(target, out JumpTarget? existingEndTry))
                    return existingEndTry;
                Instruction i = new() { OpCode = OpCode.ENDTRY_L, Target = target };
                existingEndTry = new JumpTarget() { Instruction = i };
                AdditionalEndTryTargetToInstruction.Add(target, existingEndTry);
                return existingEndTry;
            }

            public bool AddLabel(ILabelSymbol label, JumpTarget target)
            {
                GotoLabels ??= [];
                return GotoLabels.TryAdd(label, target);
            }
            public bool TryGetLabel(ILabelSymbol label, out JumpTarget? target)
            {
                if (GotoLabels is null)
                {
                    target = null;
                    return false;
                }
                return GotoLabels.TryGetValue(label, out target);
            }
        }

        private readonly Stack<StatementContext> _generalStatementStack = new();

        private static StatementSyntax? GetLabeledJumpStatement(IdentifierNameSyntax label) =>
            label.Ancestors().OfType<LabeledStatementSyntax>()
                .FirstOrDefault(candidate => candidate.Identifier.ValueText == label.Identifier.ValueText)?.Statement;

        // Resolve the labeled statement in the syntax before walking the active try scopes.
        private JumpTarget? FindLabeledJumpTarget(IdentifierNameSyntax label, bool isContinue, List<StatementContext> visitedTry)
        {
            var target = GetLabeledJumpStatement(label);
            foreach (StatementContext context in _generalStatementStack)
            {
                if (context.StatementSyntax == target)
                    return isContinue ? context.ContinueTarget : context.BreakTarget;
                if (context.StatementSyntax is TryStatementSyntax)
                    visitedTry.Add(context);
            }
            return null;
        }

        private void ConvertStatement(SemanticModel model, StatementSyntax statement)
        {
            switch (statement)
            {
                // Converts a block statement, which is a series of statements enclosed in braces.
                // Example: { int x = 1; Console.WriteLine(x); }
                case BlockSyntax syntax:
                    ConvertBlockStatement(model, syntax);
                    break;
                // Converts a break statement, typically used within loops or switch cases.
                // Example: break;
                case BreakStatementSyntax syntax:
                    ConvertBreakStatement(syntax);
                    break;
                // Converts a checked statement, used for arithmetic operations with overflow checking.
                // Example: checked { int x = int.MaxValue; }
                case CheckedStatementSyntax syntax:
                    ConvertCheckedStatement(model, syntax);
                    break;
                // Converts a continue statement, used to skip the current iteration of a loop.
                // Example: continue;
                case ContinueStatementSyntax syntax:
                    ConvertContinueStatement(syntax);
                    break;
                // Converts a do-while loop statement.
                // Example: do { /* actions */ } while (condition);
                case DoStatementSyntax syntax:
                    ConvertDoStatement(model, syntax);
                    break;
                // Converts an empty statement, which is typically just a standalone semicolon.
                // Example: ;
                case EmptyStatementSyntax syntax:
                    ConvertEmptyStatement(syntax);
                    break;
                // Converts an expression statement, which is a statement consisting of a single expression.
                // Example: Console.WriteLine("Hello");
                case ExpressionStatementSyntax syntax:
                    ConvertExpressionStatement(model, syntax);
                    break;
                // Converts a foreach loop statement.
                // Example: foreach (var item in collection) { /* actions */ }
                case ForEachStatementSyntax syntax:
                    ConvertForEachStatement(model, syntax);
                    break;
                // Converts a foreach loop statement with variable declarations.
                // Example: foreach (var (key, value) in dictionary) { /* actions */ }
                case ForEachVariableStatementSyntax syntax:
                    ConvertForEachVariableStatement(model, syntax);
                    break;
                // Converts a for loop statement.
                // Example: for (int i = 0; i < 10; i++) { /* actions */ }
                case ForStatementSyntax syntax:
                    ConvertForStatement(model, syntax);
                    break;
                // Converts a goto statement, used for jumping to a labeled statement.
                // Example: goto myLabel;
                case GotoStatementSyntax syntax:
                    ConvertGotoStatement(model, syntax);
                    break;
                // Converts an if statement, including any else or else if branches.
                // Example: if (condition) { /* actions */ } else { /* actions */ }
                case IfStatementSyntax syntax:
                    ConvertIfStatement(model, syntax);
                    break;
                // Converts a labeled statement, used as a target for goto statements.
                // Example: myLabel: /* actions */
                case LabeledStatementSyntax syntax:
                    ConvertLabeledStatement(model, syntax);
                    break;
                // Converts a local variable declaration statement.
                // Example: int x = 5;
                case LocalDeclarationStatementSyntax syntax:
                    ConvertLocalDeclarationStatement(model, syntax);
                    break;
                // Non-capturing local functions are lowered on demand when invoked.
                case LocalFunctionStatementSyntax syntax:
                    ValidateLocalFunctionStatement(model, syntax);
                    break;
                // Converts a return statement, used to exit a method and optionally return a value.
                // Example: return x + y;
                case ReturnStatementSyntax syntax:
                    ConvertReturnStatement(model, syntax);
                    break;
                // Converts a switch statement, including its cases and default case.
                // Example: switch (variable) { case 1: /* actions */ break; default: /* actions */
                case SwitchStatementSyntax syntax:
                    ConvertSwitchStatement(model, syntax);
                    break;
                // Converts a throw statement, used for exception handling.
                // Example: throw new Exception("Error");
                case ThrowStatementSyntax syntax:
                    ConvertThrowStatement(model, syntax);
                    break;
                // Converts a try-catch-finally statement, used for exception handling.
                // Example: try { /* actions */ } catch (Exception e) { /* actions */ } finally { /* actions */ }
                case TryStatementSyntax syntax:
                    ConvertTryStatement(model, syntax);
                    break;
                // Converts a while loop statement.
                // Example: while (condition) { /* actions */ }
                case WhileStatementSyntax syntax:
                    ConvertWhileStatement(model, syntax);
                    break;
                default:
                    throw CompilationException.UnsupportedSyntax(statement, $"Unsupported statement type '{statement.GetType().Name}'. Use supported statements: if, while, for, try-catch, switch, return, or expression statements.");
            }
        }

        private static void ValidateLocalFunctionStatement(SemanticModel model, LocalFunctionStatementSyntax syntax)
        {
            if (syntax.Modifiers.Any(SyntaxKind.AsyncKeyword))
                throw CompilationException.UnsupportedSyntax(syntax, "Async local functions are not supported.");

            if (syntax.Modifiers.Any(SyntaxKind.ExternKeyword))
                throw CompilationException.UnsupportedSyntax(syntax, "Extern local functions are not supported.");

            if (syntax.TypeParameterList is not null)
                throw CompilationException.UnsupportedSyntax(syntax, "Generic local functions are not supported. Move the method to a class-level generic method.");

            IMethodSymbol methodSymbol = model.GetDeclaredSymbol(syntax)!;

            if (IsInGenericContext(methodSymbol))
                throw CompilationException.UnsupportedSyntax(syntax, "Local functions inside generic types or methods are not supported. Move the function to a non-generic class-level method.");

            if (methodSymbol.ReturnsByRef || methodSymbol.ReturnsByRefReadonly)
                throw CompilationException.UnsupportedSyntax(syntax, "Local functions returning by reference are not supported.");

            if (syntax.Modifiers.Any(SyntaxKind.StaticKeyword))
                return;

            SyntaxNode body = (SyntaxNode?)syntax.Body ?? syntax.ExpressionBody!.Expression;
            DataFlowAnalysis dataFlow = model.AnalyzeDataFlow(body);
            if (!dataFlow.Succeeded || CapturesEnclosingState(dataFlow, methodSymbol))
            {
                throw CompilationException.UnsupportedSyntax(syntax, "Local functions that capture enclosing variables, parameters, or 'this' are not supported. Mark the local function 'static' and pass values as parameters.");
            }
        }

        private static bool IsInGenericContext(IMethodSymbol localFunctionSymbol)
        {
            for (ISymbol? current = localFunctionSymbol.ContainingSymbol; current is not null; current = current.ContainingSymbol)
            {
                if (current is IMethodSymbol { IsGenericMethod: true } or INamedTypeSymbol { IsGenericType: true })
                    return true;
            }

            return false;
        }

        private static bool CapturesEnclosingState(DataFlowAnalysis dataFlow, IMethodSymbol localFunctionSymbol)
        {
            foreach (ISymbol symbol in dataFlow.ReadInside.Concat(dataFlow.WrittenInside).Concat(dataFlow.CapturedInside))
            {
                if (!IsDeclaredInLocalFunction(symbol, localFunctionSymbol))
                    return true;
            }

            return false;
        }

        private static bool IsDeclaredInLocalFunction(ISymbol symbol, IMethodSymbol localFunctionSymbol)
        {
            if (symbol is IParameterSymbol { IsThis: true })
                return false;

            for (ISymbol? current = symbol.ContainingSymbol;
                 current is IMethodSymbol { MethodKind: MethodKind.LocalFunction or MethodKind.AnonymousFunction };
                 current = current.ContainingSymbol)
            {
                if (SymbolEqualityComparer.Default.Equals(current, localFunctionSymbol))
                    return true;
            }

            return false;
        }
    }
}
