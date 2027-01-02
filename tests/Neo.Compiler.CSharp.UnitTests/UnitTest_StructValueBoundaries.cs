// Copyright (C) 2015-2026 The Neo Project.
// Distributed under the MIT license; see LICENSE in the project root.

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.SmartContract.Testing;
using System;
using System.ComponentModel;
using System.Numerics;

namespace Neo.Compiler.CSharp.UnitTests;

[TestClass]
public class UnitTest_StructValueBoundaries
{
    [TestMethod]
    [DataRow("var p = new Point { X = 7 }; object boxed = (object)p; p.X = 99; return ((Point)boxed).X * 1000 + p.X;", 7099)]
    [DataRow("var p = new Point { X = 7 }; var frame = new Frame { Origin = p }; var copy = frame with { Scale = 4 }; copy.Origin.X = 99; return frame.Origin.X * 1000 + copy.Origin.X;", 7099)]
    [DataRow("var items = new (Point, int)[] { (new Point { X = 7 }, 3) }; int sum = 0; foreach (var (point, count) in items) { items[0].Item1.X = 99; sum += point.X + count; } return sum;", 10)]
    [DataRow("var p = new Point { X = 7 }; Point? copy = p; p.X = 99; return ((Point)copy).X * 1000 + p.X;", 7099)]
    [DataRow("var values = new int[] { 7 }; var p = new References { Values = values }; object boxed = (object)p; values[0] = 99; return ((References)boxed).Values[0];", 99)]
    [DataRow("Shared = new Point { X = 7 }; object boxed = BoxShared(); Shared.X = 99; return ((Point)boxed).X * 1000 + Shared.X;", 7099)]
    [DataRow("Shared = new Point { X = 7 }; object boxed = BoxSharedExpression(); Shared.X = 99; return ((Point)boxed).X * 1000 + Shared.X;", 7099)]
    [DataRow("Point? value = null; Point? copy = value; return copy == null ? 0 : 1;", 0)]
    [DataRow("Point? value = new Point { X = 7 }; object boxed = value; value = new Point { X = 99 }; return ((Point)boxed).X;", 7)]
    [DataRow("Shared = new Point { X = 7 }; object boxed = BoxSharedProperty; Shared.X = 99; return ((Point)boxed).X * 1000 + Shared.X;", 7099)]
    [DataRow("Shared = new Point { X = 7 }; object boxed = BoxSharedAccessor; Shared.X = 99; return ((Point)boxed).X * 1000 + Shared.X;", 7099)]
    [DataRow("Shared = new Point { X = 7 }; object boxed = BoxSharedInline(); Shared.X = 99; return ((Point)boxed).X * 1000 + Shared.X;", 7099)]
    [DataRow("Shared = new Point { X = 7 }; object boxed = BoxSharedInlineBlock(); Shared.X = 99; return ((Point)boxed).X * 1000 + Shared.X;", 7099)]
    [DataRow("Shared = new Point { X = 7 }; object boxed = BoxSharedLambda(); Shared.X = 99; return ((Point)boxed).X * 1000 + Shared.X;", 7099)]
    [DataRow("Shared = new Point { X = 7 }; object boxed = BoxSharedBlockLambda(); Shared.X = 99; return ((Point)boxed).X * 1000 + Shared.X;", 7099)]
    [DataRow("Shared = new Point { X = 7 }; var copy = GetSharedPoint(); copy.X = 99; return Shared.X * 1000 + copy.X;", 7099)]
    [DataRow("Shared = new Point { X = 7 }; GetSharedPoint().SetX(99); return Shared.X;", 7)]
    [DataRow("var p = new Point { X = 7 }; Point[] items = [p]; p.X = 99; return items[0].X * 1000 + p.X;", 7099)]
    [DataRow("var items = new Point[1]; return items[0].X;", 0)]
    [DataRow("var items = new Point[2]; items[0].X = 7; return items[1].X * 1000 + items[0].X;", 7)]
    [DataRow("var p = new Point { X = 7 }; int changed = Change(p); return changed * 1000 + p.X;", 99007)]
    [DataRow("var items = new Point[1, 1] { { new Point { X = 7 } } }; foreach (var p in items) { items[0, 0].X = 99; return p.X; } return -1;", 7)]
    [DataRow("Amount a = new Amount { Value = 7 }; int value = a; return value;", 7)]
    [DataRow("Amount a = new Amount { Value = 7 }; int value = 0; value = a; return value;", 7)]
    [DataRow("Amount a = new Amount { Value = 7 }; return ReadInt(a);", 7)]
    [DataRow("return ReturnInt();", 7)]
    [DataRow("return ReturnIntExpression();", 7)]
    [DataRow("Amount a = new Amount { Value = 7 }; Pair value = a; return value.First * 100 + value.Second;", 708)]
    [DataRow("Amount a = new Amount { Value = 7 }; Pair value = default; value = a; return value.First * 100 + value.Second;", 708)]
    [DataRow("Amount a = new Amount { Value = 7 }; return ReadPair(a);", 708)]
    [DataRow("Pair value = ReturnPair(); return value.First * 100 + value.Second;", 708)]
    [DataRow("Pair value = ReturnPairExpression(); return value.First * 100 + value.Second;", 708)]
    [DataRow("var items = new Point[1, 1]; return items[0, 0].X;", 0)]
    [DataRow("var items = new Frame[2, 2]; items[0, 0].Origin.X = 7; return items[1, 1].Origin.X * 1000 + items[0, 0].Origin.X;", 7)]
    [DataRow("var items = new Point[1, 1, 2]; items[0, 0, 0].X = 7; return items[0, 0, 1].X * 1000 + items[0, 0, 0].X;", 7)]
    [DataRow("var items = new Point[1, 0]; int count = 0; foreach (var item in items) count++; return count;", 0)]
    [DataRow("Amount a = new Amount { Value = 7 }; int value = (a); return value;", 7)]
    [DataRow("Amount a = new Amount { Value = 7 }; int value = (int)a; return value;", 7)]
    [DataRow("Amount? a = null; Pair? value = a; return value == null ? 0 : 1;", 0)]
    [DataRow("Amount? a = new Amount { Value = 7 }; Pair? value = a; return ((Pair)value).Second;", 8)]
    [DataRow("Conversions = 0; Amount a = new Amount { Value = 7 }; Pair value = a; return Conversions * 1000 + value.Second;", 1008)]
    [DataRow("Amount a = new Amount { Value = 7 }; Pair value = (Pair)a; return value.First * 100 + value.Second;", 708)]
    [DataRow("Amount a = new Amount { Value = 7 }; object boxed = a; a.Value = 99; return ((Amount)boxed).Value;", 7)]
    [DataRow("MutatingAmount a = new MutatingAmount { Value = 7 }; int result = a; return a.Value * 1000 + result;", 7007)]
    [DataRow("MutatingAmount a = new MutatingAmount { Value = 7 }; int result = (int)a; return a.Value * 1000 + result;", 7007)]
    [DataRow("MutatingAmount? a = new MutatingAmount { Value = 7 }; int? result = a; return ((MutatingAmount)a).Value * 1000 + (int)result;", 7007)]
    [DataRow("var p = new Point { X = 7 }; var copy = (Point?)p; p.X = 99; return ((Point)copy).X * 1000 + p.X;", 7099)]
    [DataRow("Point? value = null; Point? copy = (Point?)value; return copy == null ? 0 : 1;", 0)]
    [DataRow("object boxed = new Point { X = 7 }; ((Point)boxed).SetX(99); return ((Point)boxed).X;", 7)]
    [DataRow("object boxed = new Point { X = 7 }; Point? copy = (Point?)boxed; ((Point)copy).SetX(99); return ((Point)boxed).X;", 7)]
    [DataRow("Point? value = null; object boxed = value; return boxed == null ? 0 : 1;", 0)]
    [DataRow("Point? value = null; object boxed = (object)value; return boxed == null ? 0 : 1;", 0)]
    [DataRow("Point? value = null; object boxed = 1; boxed = value; return boxed == null ? 0 : 1;", 0)]
    [DataRow("Point? value = null; return IsNull(value);", 0)]
    [DataRow("return BoxNullable(null) == null ? 0 : 1;", 0)]
    [DataRow("Point? value = new Point { X = 7 }; return ((Point)BoxNullable(value)).X;", 7)]
    [DataRow("var p = new Pair { First = 2, Second = 3 }; int t = p.First += (p = new Pair { First = 4, Second = 7 }).Second; return t * 100 + p.First * 10 + p.Second;", 997)]
    [DataRow("var p = (2, 3); int t = p.Item1 = (p = (4, 7)).Item2; return t * 100 + p.Item1 * 10 + p.Item2;", 777)]
    [DataRow("return AssignPair(new Pair { First = 2, Second = 3 });", 77)]
    [DataRow("return AddTuple((2, 3));", 97)]
    [DataRow("var p = (2, 3); p.Item1 += Replace(ref p); return p.Item1 * 10 + p.Item2;", 97)]
    [DataRow("var p = (2, 3); ref var alias = ref p; p.Item1 += (alias = (4, 7)).Item2; return p.Item1 * 10 + p.Item2;", 97)]
    [DataRow("var p = (2, 3); System.Func<int> set = () => (p = (4, 7)).Item2; p.Item1 += set(); return p.Item1 * 10 + p.Item2;", 97)]
    [DataRow("var p = new Box { X = 2 }; var old = p; p.X += (p = new Box { X = 4 }).X; return old.X * 10 + p.X;", 64)]
    [DataRow("var p = ((string)null, \"old\"); string t = p.Item1 ??= (p = (\"B\", \"R\")).Item2; return p.Item1 == t && t == \"R\" ? 1 : 0;", 1)]
    [DataRow("var p = ((string)null, \"old\"); p.Item1 ??= (p = (\"B\", \"R\")).Item2; return p.Item1 == \"R\" ? 1 : 0;", 1)]
    [DataRow("var p = (\"X\", \"old\"); string t = p.Item1 ??= (p = (\"B\", \"R\")).Item2; return t == \"X\" && p.Item2 == \"old\" ? 1 : 0;", 1)]
    [DataRow("var p = (2, 3); (p.Item1, _) = ((p = (4, 7)).Item2, 9); return p.Item1 * 10 + p.Item2;", 77)]
    [DataRow("var p = (2, 3); (p, p.Item1) = ((4, 7), 9); return p.Item1 * 10 + p.Item2;", 97)]
    [DataRow("var p = (2, 3); (p.Item1, p.Item2) = (p.Item2, p.Item1); return p.Item1 * 10 + p.Item2;", 32)]
    [DataRow("var p = (1, 2); var q = (3, 4); (p, p.Item1) = (q, q.Item2 = 9); return p.Item1 * 1000 + p.Item2 * 100 + q.Item1 * 10 + q.Item2;", 9439)]
    [DataRow("var p = (1, 2); var r = ((p, p.Item1) = ((4, 7), 9)); return r.Item1.Item1 * 1000 + r.Item1.Item2 * 100 + p.Item1 * 10 + p.Item2;", 4797)]
    [DataRow("var t = ((1, 2), 3); (var a, var b) = t; a.Item1 = 8; return t.Item1.Item1 * 100 + a.Item1 * 10 + b;", 183)]
    [DataRow("var w = ((1, 2), 3); (w.Item1, w.Item1.Item2) = ((4, 7), 8); return w.Item1.Item1 * 10 + w.Item1.Item2;", 48)]
    [DataRow("var w = ((1, 2), 3); (w.Item1.Item2, w.Item1) = (8, (4, 7)); return w.Item1.Item1 * 10 + w.Item1.Item2;", 47)]
    [DataRow("var w = ((1, 2), 3); w.Item1.Item2 += (w.Item1 = (4, 7)).Item1; return w.Item1.Item1 * 10 + w.Item1.Item2;", 46)]
    [DataRow("var t = (new Point { X = 1 }, 3); (Shared, _) = t; Shared.X = 8; return t.Item1.X * 10 + Shared.X;", 18)]
    [DataRow("var t = (new Point { X = 1 }, 3); (Contract.Shared, _) = t; Shared.X = 8; return t.Item1.X * 10 + Shared.X;", 18)]
    [DataRow("((int X, int Y) A, (int X, int Y) B) t = ((1, 2), (3, 4)); (t.B, t.Item2.Y) = (t.A, 9); return t.B.X * 10 + t.B.Y;", 19)]
    [DataRow("var h = new Holder(); var old = h; (h, h.P, h.P.X) = (new Holder(), new Point { X = 2 }, 9); return old.P.X * 10 + h.P.X;", 90)]
    [DataRow("var h = new Holder(); int n = 0; (Next(h, ref n).P, Next(h, ref n).P.X) = (new Point { X = 2 }, 9); return n * 10 + h.P.X;", 29)]
    [DataRow("Shared = new Point { X = 1 }; (Shared, Shared.X) = (Shared, 9); return Shared.X;", 9)]
    [DataRow("Shared = new Point { X = 1 }; (Contract.Shared, Contract.Shared.X) = (new Point { X = 2 }, 9); return Shared.X;", 9)]
    [DataRow("var p = (1, 2); ref var alias = ref p; (p, alias.Item1) = (p, 9); return p.Item1 * 10 + p.Item2;", 92)]
    [DataRow("var p = (1, 2); ref var alias = ref p; (alias, p.Item1) = (p, 9); return p.Item1 * 10 + p.Item2;", 92)]
    [DataRow("var p = new Point { X = 1 }; (p, p.Value) = (new Point { X = 2 }, 9); return p.X;", 9)]
    [DataRow("var t = (new Amount { Value = 7 }, 0); Pair p; (p, _) = t; return Conversions * 100 + p.Second;", 108)]
    [DataRow("var t = (new Amount { Value = 7 }, 0); Pair p; var r = ((p, _) = t); p.First = 4; return Conversions * 100 + r.Item1.First * 10 + p.First;", 174)]
    [DataRow("Pair p; (p, _) = (new Amount { Value = 7 }, 0); return Conversions * 100 + p.Second;", 108)]
    [DataRow("var t = (9, new Point { X = 3 }); Point p; (t.Item2.X, p) = t; return t.Item2.X * 10 + p.X;", 93)]
    [DataRow("var t = (9, (3, 4)); (int, int) p; (t.Item2.Item1, p) = t; return p.Item1;", 3)]
    [DataRow("Holder h = null; int n = 0; try { (h.P.X, _) = (++n, Fail()); } catch { } return n;", 0)]
    [DataRow("var h = new Holder(); int n = 0; try { (h.P.X, _) = (++n, Fail()); } catch { } return n;", 1)]
    [DataRow("Shared = new Point { X = 2 }; Shared.X += (Shared = new Point { X = 7 }).X; return Shared.X;", 9)]
    [DataRow("var h = new Holder { P = new Point { X = 2 } }; int n = 0; Next(h, ref n).P.X += (h.P = new Point { X = 7 }).X; return n * 100 + h.P.X;", 109)]
    [DataRow("var a = new Point[] { new Point { X = 2 } }; int i = 0; a[i++].X += (a[0] = new Point { X = 7 }).X; return i * 100 + a[0].X;", 109)]
    [DataRow("var a = new Point[] { new Point { X = 2 } }; int i = 0; (a[i++].X, _) = ((a[0] = new Point { X = 7 }).X + 1, 0); return i * 100 + a[0].X;", 108)]
    [DataRow("var h = new Holder(); int n = 0; Next(h, ref n).P.X = (h.P = new Point { X = 7 }).X + 1; return n * 100 + h.P.X;", 108)]
    [DataRow("var t = (1, 2); Stamp p, q; (p, q) = t; return Conversions;", 12)]
    [DataRow("Stamp p, q; (p, q) = (1, 2); return Conversions;", 12)]
    [DataRow("Origin = (new Point { X = 1 }, new Point { X = 2 }); (Stamp, Stamp) p; (p, _) = (Origin, 0); return Conversions;", 12)]
    [DataRow("Origin = (new Point { X = 1 }, new Point { X = 2 }); Stamp p, q; (p, q) = Origin; return Conversions;", 12)]
    [DataRow("Origin = (new Point { X = 1 }, new Point { X = 2 }); Stamp p, q; (p, q) = (Origin.Item1, Origin.Item2); return Conversions;", 109)]
    [DataRow("var a = new (string, string)[] { (null, \"old\") }; int i = 0; a[i++].Item1 ??= (a[0] = (\"new\", \"changed\")).Item2; return i * 10 + (a[0].Item1 == \"changed\" ? 1 : 0);", 11)]
    [DataRow("var a = new (string, string)[] { (\"keep\", \"old\") }; int i = 0; a[i++].Item1 ??= (a[0] = (\"new\", \"changed\")).Item2; return i * 10 + (a[0].Item2 == \"old\" ? 1 : 0);", 11)]
    [DataRow("var h = new Holder(); var t = (new Point { X = 3 }, 0); var r = ((h.Target, _) = t); return r.Item1.X * 10 + t.Item1.X;", 33)]
    [DataRow("var h = new Holder(); var r = ((h.Target, _) = (new Point { X = 3 }, 0)); return r.Item1.X;", 3)]
    [DataRow("var r = ((Target, _) = (new Point { X = 3 }, 0)); return r.Item1.X;", 3)]
    [DataRow("var w = new Nest(); (w.Reset, w.P.X) = (2, 9); return w.P.X;", 9)]
    [DataRow("var o = new Nest(); (o.Target, o.P.X) = (new Point { X = 2 }, 9); return o.P.X;", 9)]
    [DataRow("var w = new Nest(); (w.P.X, w.Reset) = (9, 2); return w.P.X;", 2)]
    public void StructCopiesRemainIndependentAcrossBoundaries(string body, int expected)
    {
        foreach (var optimization in new[] { CompilationOptions.OptimizationType.None, CompilationOptions.OptimizationType.Basic, CompilationOptions.OptimizationType.All })
        {
            var source = $$"""
                using Neo.SmartContract.Framework;
                using System.ComponentModel;
                public class Contract : SmartContract
                {
                    public struct Point { public int X; public int Value { set { X = value; } } public void SetX(int value) { X = value; } }
                    public struct References { public int[] Values; }
                    public record struct Frame { public Point Origin; public int Scale; }
                    public struct Amount
                    {
                        public int Value;
                        public static implicit operator int(Amount value) => value.Value;
                        public static implicit operator Pair(Amount value) { Conversions++; return new Pair { First = value.Value, Second = value.Value + 1 }; }
                    }
                    public struct MutatingAmount
                    {
                        public int Value;
                        public static implicit operator int(MutatingAmount value) { int result = value.Value; value.Value = 99; return result; }
                    }
                    public struct Pair { public int First; public int Second; }
                    public class Box { public int X; }
                    public class Holder { public Point P; public Point Target { set { value.X = 99; } } }
                    public struct Nest { public Point P; public int Reset { set { P = new Point { X = value }; } } public Point Target { set { P = value; } } }
                    private static Point Target { set { value.X = 99; } }
                    private static Holder Next(Holder h, ref int count) { count++; return h; }
                    private static int AssignPair(Pair p) { p.First = (p = new Pair { First = 4, Second = 7 }).Second; return p.First * 10 + p.Second; }
                    private static int AddTuple((int, int) p) { p.Item1 += (p = (4, 7)).Item2; return p.Item1 * 10 + p.Item2; }
                    private static int Replace(ref (int, int) p) { p = (4, 7); return p.Item2; }
                    private static int IsNull(object value) => value == null ? 0 : 1;
                    private static object BoxNullable(Point? value) => value;
                    private static int ReadInt(int value) => value;
                    private static int ReadPair(Pair value) => value.First * 100 + value.Second;
                    private static int ReturnInt() { Amount a = new Amount { Value = 7 }; return a; }
                    private static int ReturnIntExpression() => new Amount { Value = 7 };
                    private static Pair ReturnPair() { Amount a = new Amount { Value = 7 }; return a; }
                    private static Pair ReturnPairExpression() => new Amount { Value = 7 };
                    private static int Fail() { throw new System.Exception(); }
                    private static int Conversions;
                    private static (Point, Point) Origin;
                    public struct Stamp
                    {
                        public int Value;
                        public static implicit operator Stamp(int value) { Conversions = Conversions * 10 + value; return new Stamp { Value = value }; }
                        public static implicit operator Stamp(Point value) { Origin.Item2.X = 99; return value.X; }
                    }
                    private static Point Shared;
                    private static object BoxShared() { return Shared; }
                    private static object BoxSharedExpression() => Shared;
                    private static object BoxSharedProperty => Shared;
                    private static object BoxSharedAccessor { get { return Shared; } }
                    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
                    private static object BoxSharedInline() => Shared;
                    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
                    private static object BoxSharedInlineBlock() { return Shared; }
                    private static object BoxSharedLambda() { System.Func<object> f = () => Shared; return f(); }
                    private static object BoxSharedBlockLambda() { System.Func<object> f = () => { return Shared; }; return f(); }
                    private static Point GetSharedPoint() => Shared;
                    private static int Change(params Point[] points) { points[0].X = 99; return points[0].X; }
                    [DisplayName("run")]
                    public static int Run() { {{body}} }
                }
                """;
            var options = TestHelper.CreateDefaultOptions();
            options.Optimize = optimization;
            var context = TestHelper.CompileSingleContract(source, options);
            Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));
            var engine = new TestEngine(true);
            var contract = engine.Deploy<BoundaryContract>(context.CreateExecutable(), context.CreateManifest());
            Assert.AreEqual(new BigInteger(expected), contract.Run(), body + " / " + optimization);
        }
    }

    [TestMethod]
    [DataRow("var holder = new Contract { Value = point }; point.X = 99; return holder.Value.X * 1000 + point.X;")]
    [DataRow("var holder = new Contract(); holder[0] = point; point.X = 99; return holder[0].X * 1000 + point.X;")]
    [DataRow("var holder = new Contract(); var result = holder[0] = point; result.X = 42; point.X = 99; return holder[0].X * 1000 + point.X;")]
    public void StructCopiesComposeWithReceiverlessSetters(string body)
    {
        foreach (var optimization in new[] { CompilationOptions.OptimizationType.None, CompilationOptions.OptimizationType.Basic, CompilationOptions.OptimizationType.All })
            foreach (bool explicitConstructor in new[] { false, true })
            {
                var source = $$"""
                using Neo.SmartContract.Framework;
                using System.ComponentModel;
                public class Contract : SmartContract
                {
                    public struct Point { public int X; }
                    {{(explicitConstructor ? "public Contract() { }" : "")}}
                    private static Point _value;
                    private Point Value { get => _value; set => _value = value; }
                    public Point this[int index] { get => _value; set => _value = value; }
                    [DisplayName("run")]
                    public static int Run() { var point = new Point { X = 7 }; {{body}} }
                }
                """;
                var options = TestHelper.CreateDefaultOptions();
                options.Optimize = optimization;
                var context = TestHelper.CompileSingleContract(source, options);
                Assert.IsTrue(context.Success, string.Join(Environment.NewLine, context.Diagnostics));
                var engine = new TestEngine(true);
                var contract = engine.Deploy<BoundaryContract>(context.CreateExecutable(), context.CreateManifest());
                Assert.AreEqual(new BigInteger(7099), contract.Run(), $"{body} / {optimization} / constructor: {explicitConstructor}");
            }
    }

    public abstract class BoundaryContract(SmartContractInitialize initialize) : SmartContract.Testing.SmartContract(initialize)
    {
        [DisplayName("run")] public abstract BigInteger? Run();
    }
}
