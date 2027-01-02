// Copyright (C) 2015-2026 The Neo Project.
//
// MethodConvert.Mir.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Microsoft.CodeAnalysis;
using Neo.VM;
using System.Numerics;

namespace Neo.Compiler;

internal partial class MethodConvert
{
    internal bool InitialCheckedState => _checkedStack.Peek();

    private bool TryConvertViaMir(SemanticModel model)
    {
        if (_byRefCapturedSymbols.Count > 0 ||
            _lambdaCapturedSymbols.Count > 0 ||
            _instructions.Count > 0 ||
            _inline ||
            NeedInstanceConstructor(Symbol))
            return false;

        return MIR.MirPipeline.TryConvert(this, model, _context);
    }

    internal void PrepareMirOutput(int localSlotCount)
    {
        _instructions.Clear();
        _variableSymbols.Clear();
        _localVariables.Clear();
        _anonymousVariables.Clear();
        _permanentAnonymousVariables.Clear();
        _localsCount = localSlotCount;
        _initSlot = !_inline;
    }

    internal void RecordMirLocal(ILocalSymbol symbol, byte slot)
    {
        _variableSymbols.Add((symbol, slot));
    }

    internal Instruction EmitMirOp(OpCode opCode, LocationInformation? loc, byte[]? operand = null)
    {
        var ins = new Instruction
        {
            OpCode = opCode,
            Operand = operand,
            Location = loc,
        };
        _instructions.Add(ins);
        return ins;
    }

    internal Instruction EmitMirSlot(OpCode opCode, byte slot, LocationInformation? loc)
    {
        OpCode encoded = opCode;
        byte[]? operand = [slot];
        if (slot <= 6)
        {
            encoded = opCode switch
            {
                OpCode.LDLOC => (OpCode)((byte)OpCode.LDLOC0 + slot),
                OpCode.STLOC => (OpCode)((byte)OpCode.STLOC0 + slot),
                OpCode.LDARG => (OpCode)((byte)OpCode.LDARG0 + slot),
                OpCode.STARG => (OpCode)((byte)OpCode.STARG0 + slot),
                _ => opCode,
            };
            if (encoded != opCode)
                operand = null;
        }
        return EmitMirOp(encoded, loc, operand);
    }

    internal Instruction EmitMirPushInt(BigInteger value, LocationInformation? loc)
    {
        Instruction ins = Push(value);
        ins.Location = loc;
        return ins;
    }

    internal Instruction EmitMirPushString(string value, LocationInformation? loc, bool asByteString = false)
    {
        Instruction ins = asByteString ? PushByteString(value) : Push(value);
        ins.Location = loc;
        return ins;
    }

    internal Instruction EmitMirJump(OpCode opCode, JumpTarget target, LocationInformation? loc)
    {
        var ins = new Instruction
        {
            OpCode = opCode,
            Target = target,
            Location = loc,
        };
        _instructions.Add(ins);
        return ins;
    }

    internal Instruction EmitMirReturn(LocationInformation? loc) =>
        EmitMirJump(OpCode.JMP_L, _returnTarget, loc);

    internal void EmitCallDirect(MethodConvert target, LocationInformation? loc)
    {
        using var sequencePoint = new SequencePointInserter(_instructions, loc);
        EmitCall(target);
    }

    internal void EmitExternInline(MethodConvert target, LocationInformation? loc)
    {
        _callees.Add(target);
        foreach (MethodConvert delegateTarget in target._delegateTargets)
            _delegateTargets.Add(delegateTarget);
        for (int i = 0; i < target._instructions.Count - 1; i++)
        {
            Instruction source = target._instructions[i];
            Instruction cloned = source.Clone();
            cloned.Location ??= loc;
            _instructions.Add(cloned);
            if (target._virtualCallInstructions.TryGetValue(source, out var vcall))
                _virtualCallInstructions[cloned] = vcall;
            if (target._pushaTargets.TryGetValue(source, out var pushaTarget))
                _pushaTargets[cloned] = pushaTarget;
            if (target._directCallTargets.TryGetValue(source, out var directTarget))
                _directCallTargets[cloned] = directTarget;
            if (target._delegateCallSignatures.TryGetValue(source, out var delegateSig))
                _delegateCallSignatures[cloned] = delegateSig;
        }
    }
}
