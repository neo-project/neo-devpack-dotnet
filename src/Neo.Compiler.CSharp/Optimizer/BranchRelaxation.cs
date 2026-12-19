// Copyright (C) 2015-2026 The Neo Project.
//
// BranchRelaxation.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using System;
using System.Collections.Generic;

namespace Neo.Compiler.Optimizer;

/// <summary>
/// Computes the smallest valid encoding for a fixed instruction order.
/// Start with short branches. Widening can only increase the distance
/// between endpoints, so every promotion is necessary and permanent.
/// </summary>
internal static class BranchRelaxation
{
    internal readonly record struct Branch(int Source, int Target, int Second = -1)
    {
        public int ShortSize => Second < 0 ? 2 : 3;
        public int Growth => Second < 0 ? 3 : 6;
    }

    // Callers supply candidates in source order and the original instruction sizes.
    public static void Solve(int[] sizes, List<Branch> branches)
    {
        if (branches.Count == 0) return;
        foreach (var branch in branches) sizes[branch.Source] = branch.ShortSize;

        int[] offsets = new int[sizes.Length];
        for (int i = 1; i < sizes.Length; i++)
            offsets[i] = offsets[i - 1] + sizes[i - 1];

        var remaining = new (int First, int Second)[branches.Count];
        Queue<int> pending = new();
        for (int i = 0; i < branches.Count; i++)
        {
            var branch = branches[i];
            remaining[i] = (Slack(branch.Source, branch.Target),
                branch.Second < 0 ? int.MaxValue : Slack(branch.Source, branch.Second));
            PromoteIfNeeded(i);
        }

        // A still-short branch can only span instructions within 128 bytes
        // in the original short layout. Each widened site is processed once.
        while (pending.TryDequeue(out int index))
        {
            var widened = branches[index];
            int position = offsets[widened.Source];
            for (int i = index - 1; i >= 0 && position - offsets[branches[i].Source] <= 127; i--)
                Update(i, widened);
            for (int i = index + 1; i < branches.Count && offsets[branches[i].Source] - position <= 128; i++)
                Update(i, widened);
        }

        int Slack(int source, int target)
        {
            int distance = offsets[target] - offsets[source];
            return distance < 0 ? distance - sbyte.MinValue : sbyte.MaxValue - distance;
        }

        void Update(int index, Branch widened)
        {
            var branch = branches[index];
            if (sizes[branch.Source] != branch.ShortSize) return;
            if (Spans(branch.Source, branch.Target, widened.Source))
                remaining[index].First -= widened.Growth;
            if (branch.Second >= 0 && Spans(branch.Source, branch.Second, widened.Source))
                remaining[index].Second -= widened.Growth;
            PromoteIfNeeded(index);
        }

        void PromoteIfNeeded(int index)
        {
            if (remaining[index].First >= 0 && remaining[index].Second >= 0) return;
            var branch = branches[index];
            sizes[branch.Source] += branch.Growth;
            pending.Enqueue(index);
        }

        static bool Spans(int source, int target, int site) =>
            Math.Min(source, target) <= site && site < Math.Max(source, target);
    }
}
