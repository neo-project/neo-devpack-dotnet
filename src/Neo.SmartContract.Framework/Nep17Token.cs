// Copyright (C) 2015-2026 The Neo Project.
//
// Nep17Token.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Neo.SmartContract.Framework.Attributes;
using Neo.SmartContract.Framework.Interfaces;
using Neo.SmartContract.Framework.Native;
using Neo.SmartContract.Framework.Services;
using System;
using System.ComponentModel;
using System.Numerics;

namespace Neo.SmartContract.Framework
{
    [SupportedStandards(NepStandard.Nep17)]
    [ContractPermission(Permission.Any, Method.OnNEP17Payment)]
    public abstract class Nep17Token : TokenContract, INEP17
    {
        public delegate void OnTransferDelegate(UInt160? from, UInt160? to, BigInteger amount);

        [DisplayName("Transfer")]
        public static event OnTransferDelegate OnTransfer = null!;

        private static bool MoveBalance(UInt160 from, UInt160 to, BigInteger amount)
        {
            var key = BalanceKey(from);
            BigInteger balance = (BigInteger)Storage.Get(key)! - amount;
            if (balance < 0) return false;
            if (from == to) return true;

            if (balance.IsZero)
                Storage.Delete(key);
            else
                Storage.Put(key, balance);

            key = BalanceKey(to);
            balance = (BigInteger)Storage.Get(key)! + amount;
            // As with UpdateBalance, leave a negative result untouched.
            if (balance.IsZero)
                Storage.Delete(key);
            else if (balance > 0)
                Storage.Put(key, balance);
            return true;
        }

        public static bool Transfer(UInt160 from, UInt160 to, BigInteger amount, object? data = null)
        {
            if (!from.IsValid) throw new Exception("The argument \"from\" is invalid.");
            if (!to.IsValid) throw new Exception("The argument \"to\" is invalid.");
            if (amount < 0) throw new Exception("The amount cannot be negative.");

            if (!Runtime.CheckWitness(from)) return false;
            if (amount != 0)
            {
                if (!MoveBalance(from, to, amount))
                    return false;
            }
            PostTransfer(from, to, amount, data);
            return true;
        }

        protected static void Mint(UInt160 account, BigInteger amount)
        {
            if (amount.Sign < 0) throw new ArgumentOutOfRangeException(nameof(amount));
            if (amount.IsZero) return;
            UpdateBalance(account, +amount);
            TotalSupply += amount;
            PostTransfer(null, account, amount, null);
        }

        protected static void Burn(UInt160 account, BigInteger amount)
        {
            if (amount.Sign < 0) throw new ArgumentOutOfRangeException(nameof(amount));
            if (amount.IsZero) return;
            if (!UpdateBalance(account, -amount))
                throw new InvalidOperationException();
            TotalSupply -= amount;
            PostTransfer(account, null, amount, null);
        }

        protected static void PostTransfer(UInt160? from, UInt160? to, BigInteger amount, object? data)
        {
            OnTransfer(from, to, amount);
            if (to is not null && ContractManagement.IsContract(to))
                Contract.Call(to, Method.OnNEP17Payment, CallFlags.All, from, amount, data);
        }
    }
}
