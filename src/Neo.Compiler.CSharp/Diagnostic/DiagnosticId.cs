// Copyright (C) 2015-2026 The Neo Project.
//
// DiagnosticId.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

namespace Neo.Compiler
{
    static class DiagnosticId
    {
        public const string NoEntryPoint = "NC1001";
        public const string ExternMethod = "NC1002";
        public const string NoParameterlessConstructor = "NC1003";
        public const string MultipleContracts = "NC1004";
        public const string SyntaxNotSupported = "NC2001";
        public const string EventReturns = "NC2002";
        public const string NonStaticDelegate = "NC2003";
        public const string FloatingPointNumber = "NC2004";
        public const string MultiplyThrows = "NC2005";
        public const string MultiplyCatches = "NC2006";
        public const string CatchFilter = "NC2007";
        public const string MultidimensionalArray = "NC2008";
        public const string InterfaceCall = "NC2009";
        public const string ArrayRange = "NC2010";
        public const string InvalidToStringType = "NC2011";
        public const string AlignmentClause = "NC2012";
        public const string FormatClause = "NC2013";
        public const string StaticSlotLimit = "NC2014";
        public const string CrossActivationCapture = "NC2015";
        public const string TypedCatch = "NC2016";
        public const string InvalidInitialValueType = "NC3001";
        public const string InvalidMethodName = "NC3002";
        public const string MethodNameConflict = "NC3003";
        public const string EventNameConflict = "NC3004";
        public const string InvalidInitialValue = "NC3005";
        public const string IncorrectNEPStandard = "NC3006";
        public const string CapturedStaticFieldNotFound = "NC3007";
        public const string InvalidType = "NC3008";
        public const string InvalidArgument = "NC3009";
        public const string SafeSetter = "NC3010";
        public const string SafeMethodStateMutation = "NC3011";
        public const string SafeMethodWriteCapableCall = "NC3012";
        public const string BigIntegerCreation = "NC4008";
        public const string FileOperationFailed = "NC4001";
        public const string UnexpectedCompilerError = "NC5001";
        public const string IrVerificationFailed = "NC5002";
    }
}
