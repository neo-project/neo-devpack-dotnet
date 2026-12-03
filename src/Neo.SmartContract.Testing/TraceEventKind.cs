// Copyright (C) 2015-2026 The Neo Project.
//
// TraceEventKind.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms, with or without
// modifications, are permitted.

using System;

namespace Neo.SmartContract.Testing
{
    /// <summary>
    /// Kinds of lines written by the execution tracer of <see cref="TestEngine"/>.
    /// </summary>
    public enum TraceEventKind
    {
        /// <summary>An execution started (<see cref="TestEngine.Execute(VM.Script, int, Action{ApplicationEngine}?)"/>).</summary>
        ExecutionStart,

        /// <summary>An execution ended with <see cref="VM.VMState.HALT"/>.</summary>
        ExecutionEnd,

        /// <summary>An execution ended with a state other than <see cref="VM.VMState.HALT"/>.</summary>
        ExecutionFault,

        /// <summary>The executing context changed to another contract.</summary>
        Call,

        /// <summary>The executing context returned to a previously traced contract.</summary>
        Return,

        /// <summary>A single instruction is about to execute.</summary>
        Instruction,

        /// <summary>A storage read syscall is about to execute.</summary>
        StorageRead,

        /// <summary>A storage write syscall is about to execute.</summary>
        StorageWrite,

        /// <summary>A storage delete syscall is about to execute.</summary>
        StorageDelete,

        /// <summary>A contract emitted a log.</summary>
        Log,

        /// <summary>A contract emitted a notification.</summary>
        Event,
    }
}
