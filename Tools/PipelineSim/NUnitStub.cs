using System; using System.Collections; using System.Linq;
namespace NUnit.Framework
{
    [AttributeUsage(AttributeTargets.Method)] public class TestAttribute : Attribute {}
    [AttributeUsage(AttributeTargets.Method)] public class SetUpAttribute : Attribute {}
    [AttributeUsage(AttributeTargets.Method)] public class TearDownAttribute : Attribute {}
    public class AssertionException : Exception { public AssertionException(string m) : base(m) {} }
    public static class TestContext { public static void WriteLine(string s) => Console.WriteLine("    " + s); }
    public static class Assert {
        static void F(string m) => throw new AssertionException(m);
        public static void AreEqual(float e, float a, string m = null) { if (MathF.Abs(e-a) > 1e-4f) F($"esperado {e}, veio {a}. {m}"); }
        public static void AreEqual(int e, int a, string m = null) { if (e != a) F($"esperado {e}, veio {a}. {m}"); }
        public static void AreEqual(string e, string a, string m = null) { if (e != a) F($"esperado {e}, veio {a}. {m}"); }
        public static void AreSame(object e, object a, string m = null) { if (!ReferenceEquals(e,a)) F($"objetos diferentes. {m}"); }
        public static void GreaterOrEqual(float a, float b, string m = null) { if (!(a >= b)) F($"{a} < {b}. {m}"); }
        public static void LessOrEqual(float a, float b, string m = null) { if (!(a <= b)) F($"{a} > {b}. {m}"); }
        public static void Greater(float a, float b, string m = null) { if (!(a > b)) F($"{a} <= {b}. {m}"); }
        public static void IsTrue(bool c, string m = null) { if (!c) F("esperado true. " + m); }
        public static void IsFalse(bool c, string m = null) { if (c) F("esperado false. " + m); }
        public static void IsNull(object o, string m = null) { if (o != null) F("esperado null. " + m); }
        public static T Throws<T>(Action a) where T : Exception { try { a(); } catch (T e) { return e; } F($"esperava {typeof(T).Name}"); return null; }
    }
    public static class CollectionAssert { public static void AreEqual(IEnumerable e, IEnumerable a) { if (!e.Cast<object>().SequenceEqual(a.Cast<object>())) throw new AssertionException("coleções diferentes"); } }
}
