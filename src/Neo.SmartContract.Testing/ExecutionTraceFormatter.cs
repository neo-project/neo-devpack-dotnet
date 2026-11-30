// Copyright (C) 2015-2026 The Neo Project.
//
// ExecutionTraceFormatter.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms, with or without
// modifications, are permitted.

using System;
using System.Text;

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

    /// <summary>
    /// Formats execution trace lines: the event name in a fixed-width column, details
    /// aligned behind it and indentation by call depth, so that the output of nested
    /// contract calls can be read as a tree. Optionally the event names are wrapped in
    /// ANSI colors.
    /// </summary>
    public static class ExecutionTraceFormatter
    {
        /// <summary>
        /// Spaces per call-depth level. Depth 1 (the entry script) is not indented.
        /// </summary>
        public const int IndentWidth = 2;

        /// <summary>
        /// Width of the event name column; details always start right after it.
        /// </summary>
        public const int EventWidth = 16;

        /// <summary>
        /// ANSI reset sequence, ends the color of an event name.
        /// </summary>
        public const string ResetColor = "\x1b[0m";

        /// <summary>
        /// Indentation of a line at the given call depth (depth 1 is the entry script).
        /// </summary>
        public static string Indent(int depth) => new(' ', Math.Max(depth - 1, 0) * IndentWidth);

        /// <summary>
        /// Event name written in the first column.
        /// </summary>
        public static string NameOf(TraceEventKind kind) => kind switch
        {
            TraceEventKind.ExecutionStart => "EXECUTION START",
            TraceEventKind.ExecutionEnd or TraceEventKind.ExecutionFault => "EXECUTION END",
            TraceEventKind.Call => "CALL",
            TraceEventKind.Return => "RETURN",
            TraceEventKind.Instruction => "INSTRUCTION",
            TraceEventKind.StorageRead => "STORAGE READ",
            TraceEventKind.StorageWrite => "STORAGE WRITE",
            TraceEventKind.StorageDelete => "STORAGE DELETE",
            TraceEventKind.Log => "LOG",
            TraceEventKind.Event => "EVENT",
            _ => kind.ToString(),
        };

        /// <summary>
        /// ANSI color sequence of an event name (without the reset).
        /// </summary>
        public static string ColorOf(TraceEventKind kind) => kind switch
        {
            TraceEventKind.ExecutionStart or TraceEventKind.ExecutionEnd => "\x1b[1m",      // bold
            TraceEventKind.ExecutionFault => "\x1b[1;31m",                                 // bold red
            TraceEventKind.Call => "\x1b[36m",                                             // cyan
            TraceEventKind.Return => "\x1b[35m",                                           // magenta
            TraceEventKind.Instruction or TraceEventKind.StorageRead => "\x1b[90m",       // bright black
            TraceEventKind.StorageWrite => "\x1b[33m",                                    // yellow
            TraceEventKind.StorageDelete => "\x1b[31m",                                   // red
            TraceEventKind.Log or TraceEventKind.Event => "\x1b[32m",                     // green
            _ => string.Empty,
        };

        /// <summary>
        /// Formats one trace line.
        /// </summary>
        /// <param name="kind">Event kind, decides the name and color.</param>
        /// <param name="depth">Call depth (1 is the entry script).</param>
        /// <param name="detail">Details written behind the event name.</param>
        /// <param name="colors">Whether to wrap the event name in ANSI colors.</param>
        public static string Format(TraceEventKind kind, int depth, string detail, bool colors = false)
        {
            var builder = new StringBuilder(Indent(depth).Length + EventWidth + detail.Length + 16);
            builder.Append(Indent(depth));
            if (colors)
            {
                builder.Append(ColorOf(kind));
                builder.Append(NameOf(kind).PadRight(EventWidth));
                builder.Append(ResetColor);
            }
            else
            {
                builder.Append(NameOf(kind).PadRight(EventWidth));
            }
            builder.Append(detail);
            return builder.ToString();
        }
    }
}
