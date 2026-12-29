using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.SmartContract.Testing;

namespace Neo.Compiler.CSharp.UnitTests;

[TestClass]
public class UnitTest_NullConditionalAssignment : DebugAndTestBase<Contract_NullConditional>
{
    [TestMethod]
    public void AssignChild_returns_one_when_receiver_exists()
    {
        Assert.AreEqual(1, Contract.AssignChild(true));
    }

    [TestMethod]
    public void AssignChild_returns_zero_when_receiver_null()
    {
        Assert.AreEqual(0, Contract.AssignChild(false));
    }

    [TestMethod]
    public void AssignSibling_handles_field_targets()
    {
        Assert.AreEqual(1, Contract.AssignSibling(true));
        Assert.AreEqual(0, Contract.AssignSibling(false));
    }

    [TestMethod]
    public void AssignStatic_handles_static_receivers()
    {
        Assert.AreEqual(1, Contract.AssignStatic(true));
        Assert.AreEqual(0, Contract.AssignStatic(false));
    }

    [TestMethod]
    public void AssignGrandChild_requires_deep_receiver()
    {
        Assert.AreEqual(1, Contract.AssignGrandChild(true, true));
        Assert.AreEqual(0, Contract.AssignGrandChild(true, false));
        Assert.AreEqual(0, Contract.AssignGrandChild(false, false));
    }

    [TestMethod]
    public void AssignSiblingFromOther_returns_value_when_both_receivers_exist()
    {
        Assert.AreEqual(1, Contract.AssignSiblingFromOther(true, true));
        Assert.AreEqual(0, Contract.AssignSiblingFromOther(true, false));
        Assert.AreEqual(0, Contract.AssignSiblingFromOther(false, true));
    }

    [TestMethod]
    public void AssignChildSideEffects_evaluates_right_side_only_when_receiver_exists()
    {
        Assert.AreEqual(1, Contract.AssignChildSideEffects(true));
        Assert.AreEqual(0, Contract.AssignChildSideEffects(false));
    }

    [TestMethod]
    public void AssignElement_sets_array_element_when_receiver_exists()
    {
        Assert.AreEqual(7, Contract.AssignElement(true));
        Assert.AreEqual(0, Contract.AssignElement(false));
    }

    [TestMethod]
    public void AssignElementSideEffects_evaluates_right_side_only_when_receiver_exists()
    {
        Assert.AreEqual(1, Contract.AssignElementSideEffects(true));
        Assert.AreEqual(0, Contract.AssignElementSideEffects(false));
    }

    [TestMethod]
    public void AssignElementIndexAndValueSideEffects_evaluates_only_after_receiver_exists()
    {
        Assert.AreEqual(27, Contract.AssignElementIndexAndValueSideEffects(true));
        Assert.AreEqual(0, Contract.AssignElementIndexAndValueSideEffects(false));
    }

    [TestMethod]
    public void AssignNestedElement_requires_all_receivers()
    {
        Assert.AreEqual(9, Contract.AssignNestedElement(true, true));
        Assert.AreEqual(0, Contract.AssignNestedElement(true, false));
        Assert.AreEqual(0, Contract.AssignNestedElement(false, true));
    }

    [TestMethod]
    public void AssignMatrixElement_supports_multidimensional_arrays()
    {
        Assert.AreEqual(5, Contract.AssignMatrixElement(true));
        Assert.AreEqual(0, Contract.AssignMatrixElement(false));
    }

    [TestMethod]
    public void AddChildValue_supports_field_compound_assignment()
    {
        Assert.AreEqual(7, Contract.AddChildValue(true));
        Assert.AreEqual(0, Contract.AddChildValue(false));
    }

    [TestMethod]
    public void AddChildCount_supports_property_compound_assignment()
    {
        Assert.AreEqual(7, Contract.AddChildCount(true));
        Assert.AreEqual(0, Contract.AddChildCount(false));
    }

    [TestMethod]
    public void AddElement_supports_element_compound_assignment()
    {
        Assert.AreEqual(7, Contract.AddElement(true));
        Assert.AreEqual(0, Contract.AddElement(false));
    }

    [TestMethod]
    public void AddElementSideEffects_evaluates_right_side_only_when_receiver_exists()
    {
        Assert.AreEqual(1, Contract.AddElementSideEffects(true));
        Assert.AreEqual(0, Contract.AddElementSideEffects(false));
    }

    [TestMethod]
    public void AddElementIndexAndValueSideEffects_evaluates_only_after_receiver_exists()
    {
        Assert.AreEqual(30, Contract.AddElementIndexAndValueSideEffects(true));
        Assert.AreEqual(0, Contract.AddElementIndexAndValueSideEffects(false));
    }

    [TestMethod]
    public void CoalesceChild_assigns_property_only_when_receiver_and_current_value_require_it()
    {
        Assert.AreEqual(11, Contract.CoalesceChild(true, false));
        Assert.AreEqual(1, Contract.CoalesceChild(true, true));
        Assert.AreEqual(0, Contract.CoalesceChild(false, false));
    }

    [TestMethod]
    public void CoalesceSibling_assigns_field_only_when_receiver_and_current_value_require_it()
    {
        Assert.AreEqual(11, Contract.CoalesceSibling(true, false));
        Assert.AreEqual(1, Contract.CoalesceSibling(true, true));
        Assert.AreEqual(0, Contract.CoalesceSibling(false, false));
    }

    [TestMethod]
    public void CoalesceCount_assigns_nullable_property_only_when_current_value_is_null()
    {
        Assert.AreEqual(17, Contract.CoalesceCount(true, false));
        Assert.AreEqual(3, Contract.CoalesceCount(true, true));
        Assert.AreEqual(0, Contract.CoalesceCount(false, false));
    }

    [TestMethod]
    public void CoalesceValue_assigns_nullable_field_only_when_current_value_is_null()
    {
        Assert.AreEqual(17, Contract.CoalesceValue(true, false));
        Assert.AreEqual(3, Contract.CoalesceValue(true, true));
        Assert.AreEqual(0, Contract.CoalesceValue(false, false));
    }

    [TestMethod]
    public void CoalesceElement_assigns_array_element_only_when_current_value_is_null()
    {
        Assert.AreEqual(17, Contract.CoalesceElement(true, false));
        Assert.AreEqual(3, Contract.CoalesceElement(true, true));
        Assert.AreEqual(0, Contract.CoalesceElement(false, false));
    }

    [TestMethod]
    public void CoalesceElementIndexAndValueSideEffects_evaluates_value_only_when_assignment_runs()
    {
        Assert.AreEqual(27, Contract.CoalesceElementIndexAndValueSideEffects(true, false));
        Assert.AreEqual(13, Contract.CoalesceElementIndexAndValueSideEffects(true, true));
        Assert.AreEqual(0, Contract.CoalesceElementIndexAndValueSideEffects(false, false));
    }

    [TestMethod]
    public void CoalesceNestedElement_requires_all_receivers_before_reading_or_assigning()
    {
        Assert.AreEqual(17, Contract.CoalesceNestedElement(true, true, false));
        Assert.AreEqual(3, Contract.CoalesceNestedElement(true, true, true));
        Assert.AreEqual(0, Contract.CoalesceNestedElement(true, false, false));
        Assert.AreEqual(0, Contract.CoalesceNestedElement(false, true, false));
    }

    [TestMethod]
    public void AssignIndexer_sets_indexer_when_receiver_exists()
    {
        Assert.AreEqual(7, Contract.AssignIndexer(true));
        Assert.AreEqual(0, Contract.AssignIndexer(false));
    }

    [TestMethod]
    public void AssignIndexerIndexSideEffects_evaluates_index_only_when_receiver_exists()
    {
        Assert.AreEqual(1, Contract.AssignIndexerIndexSideEffects(true));
        Assert.AreEqual(0, Contract.AssignIndexerIndexSideEffects(false));
    }

    [TestMethod]
    public void AddIndexer_supports_indexer_compound_assignment()
    {
        Assert.AreEqual(7, Contract.AddIndexer(true));
        Assert.AreEqual(0, Contract.AddIndexer(false));
    }

    [TestMethod]
    public void CoalesceIndexer_assigns_indexer_only_when_current_value_is_null()
    {
        Assert.AreEqual(17, Contract.CoalesceIndexer(true, false));
        Assert.AreEqual(3, Contract.CoalesceIndexer(true, true));
        Assert.AreEqual(0, Contract.CoalesceIndexer(false, false));
    }

    [TestMethod]
    public void NullConditionalAssignments_compile_through_lowering()
    {
        Syntax.Helper.AssertClassCompilationSucceeds("""
            private class Node
            {
                public Node? Child { get; set; }
                public Node? Sibling;
                public static Node? StaticChild { get; set; }
                public int Count { get; set; }
                public int Value;
                public int[]? Values;
                public Node? MaybeChild { get; set; }
                public Node? MaybeSibling;
                public int? MaybeCount { get; set; }
                public int? MaybeValue;
                public int?[]? MaybeValues;
            }

            private class IndexerBox
            {
                private readonly int[] _values = new[] { 3 };

                public int this[int index]
                {
                    get => _values[index];
                    set => _values[index] = value;
                }
            }

            private static int SideEffects;

            private static Node CreateNode()
            {
                SideEffects += 1;
                return new Node();
            }

            private static int CreateValue()
            {
                SideEffects += 1;
                return 7;
            }

            public static int CompileNullConditionalAssignments(bool createRoot, bool createChild)
            {
                SideEffects = 0;
                Node? node = createRoot
                    ? new Node
                    {
                        Child = createChild ? new Node { Values = new[] { 1 } } : null,
                        Values = new[] { 3 }
                    }
                    : null;

                var assignedChild = node?.Child = CreateNode();
                node?.Sibling = CreateNode();
                Node.StaticChild = node;
                Node.StaticChild?.Child = CreateNode();
                var assignedGrandChild = node?.Child?.Child = CreateNode();
                node?.Value += 4;
                node?.Count += 4;
                var assignedElement = node?.Values?[0] = CreateValue();
                node?.Values?[0] += CreateValue();
                var coalescedChild = node?.MaybeChild ??= CreateNode();
                node?.MaybeSibling ??= CreateNode();
                node?.MaybeCount ??= CreateValue();
                node?.MaybeValue ??= CreateValue();
                var coalescedElement = node?.MaybeValues?[0] ??= CreateValue();
                int[,]? matrix = createRoot ? new int[1, 1] : null;
                matrix?[0, 0] = 5;
                matrix?[0, 0] += CreateValue();
                IndexerBox? box = createRoot ? new IndexerBox() : null;
                var assignedIndexer = box?[0] = CreateValue();
                box?[0] += CreateValue();

                return SideEffects
                    + (assignedChild is null ? 0 : 1)
                    + (assignedGrandChild is null ? 0 : 1)
                    + (assignedElement is null ? 0 : 1)
                    + (coalescedChild is null ? 0 : 1)
                    + (coalescedElement is null ? 0 : 1)
                    + (assignedIndexer is null ? 0 : 1);
            }
            """,
            "Expected null-conditional assignment lowering forms to compile.");
    }
}
