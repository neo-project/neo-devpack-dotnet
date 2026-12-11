// Copyright (C) 2015-2026 The Neo Project.
//
// Contract_Nep11NewTokenId.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.SmartContract.Framework.Attributes;

namespace Neo.SmartContract.Framework.UnitTests.TestClasses
{
    /// <summary>
    /// Exposes the protected <see cref="Nep11Token{TokenState}.NewTokenId()"/> overloads of the framework,
    /// so the token id generation can be tested and its GAS measured in isolation.
    /// </summary>
    public class Contract_Nep11NewTokenId : Nep11Token<Nep11TokenState>
    {
        public override string Symbol { [Safe] get => "NTID"; }

        public static ByteString GenerateTokenId()
        {
            return NewTokenId();
        }

        public static ByteString GenerateTokenIdWithSalt(ByteString salt)
        {
            return NewTokenId(salt);
        }
    }
}
