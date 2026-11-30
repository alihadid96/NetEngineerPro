using System.Collections;
using System.Reflection;

namespace Xunit
{
    [AttributeUsage(AttributeTargets.Method)] public sealed class FactAttribute : Attribute { }
    public sealed class AssertException : Exception { public AssertException(string m) : base(m) { } }
    public static class Assert
    {
        static void Fail(string m) => throw new AssertException(m);
        public static void True(bool c, string? m = null) { if (!c) Fail("Expected true. " + m); }
        public static void True(bool? c, string? m = null) { if (c != true) Fail("Expected true. " + m); }
        public static void False(bool c, string? m = null) { if (c) Fail("Expected false. " + m); }
        public static void Null(object? o) { if (o != null) Fail($"Expected null but was {o}"); }
        public static void NotNull(object? o) { if (o == null) Fail("Expected not null"); }
        public static void Equal<T>(T expected, T actual)
        {
            if (expected is IEnumerable ee && actual is IEnumerable ae && expected is not string)
            { var a = ee.Cast<object>().ToList(); var b = ae.Cast<object>().ToList(); if (!a.SequenceEqual(b)) Fail($"Sequences differ: [{string.Join(",", a)}] vs [{string.Join(",", b)}]"); return; }
            if (!EqualityComparer<T>.Default.Equals(expected, actual)) Fail($"Expected {expected} but was {actual}");
        }
        public static void Equal(double expected, double actual, int precision) { if (Math.Round(expected - actual, precision) != 0) Fail($"Expected {expected} but was {actual}"); }
        public static void Equal(double? expected, double? actual) { if (expected != actual) Fail($"Expected {expected} but was {actual}"); }
        public static void NotEqual<T>(T a, T b) { if (EqualityComparer<T>.Default.Equals(a, b)) Fail($"Expected not {a}"); }
        public static void Contains(string sub, string? s) { if (s == null || !s.Contains(sub)) Fail($"'{s}' does not contain '{sub}'"); }
        public static void DoesNotContain(string sub, string? s) { if (s != null && s.Contains(sub)) Fail($"'{s}' contains '{sub}'"); }
        public static void Contains<T>(IEnumerable<T> c, Predicate<T> p) { if (!c.Any(x => p(x))) Fail("No matching item in collection"); }
        public static void Contains<T>(T item, IEnumerable<T> c) { if (!c.Contains(item)) Fail($"{item} not in collection"); }
        public static void DoesNotContain<T>(IEnumerable<T> c, Predicate<T> p) { var m = c.FirstOrDefault(x => p(x)); if (c.Any(x => p(x))) Fail($"Unexpected matching item: {m}"); }
        public static T Single<T>(IEnumerable<T> c) { var l = c.ToList(); if (l.Count != 1) Fail($"Expected single item but found {l.Count}"); return l[0]; }
        public static void Empty(IEnumerable c) { if (c.Cast<object>().Any()) Fail($"Expected empty: {string.Join(" | ", c.Cast<object>())}"); }
        public static void NotEmpty(IEnumerable c) { if (!c.Cast<object>().Any()) Fail("Expected not empty"); }
        public static void All<T>(IEnumerable<T> c, Action<T> a) { foreach (var x in c) a(x); }
        public static T ThrowsAny<T>(Action a) where T : Exception { try { a(); } catch (T e) { return e; } Fail($"Expected {typeof(T).Name}"); return null!; }
    }
}

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        if (args.FirstOrDefault() == "--dbg") { await DebugTools.Discovery(); return 0; }
        var filter = args.FirstOrDefault();
        int pass = 0, fail = 0;
        foreach (var t in typeof(NetEngineerPro.Tests.TestEnv).Assembly.GetTypes().Where(t => t.IsClass && t.IsPublic).OrderBy(t => t.Name))
            foreach (var m in t.GetMethods().Where(m => m.GetCustomAttribute<Xunit.FactAttribute>() != null))
            {
                if (filter != null && !m.Name.Contains(filter) && !t.Name.Contains(filter)) continue;
                var sw = System.Diagnostics.Stopwatch.StartNew();
                try
                {
                    var o = Activator.CreateInstance(t);
                    var r = m.Invoke(o, null);
                    if (r is Task task) await task;
                    pass++; Console.WriteLine($"PASS {t.Name}.{m.Name} ({sw.ElapsedMilliseconds} ms)");
                }
                catch (Exception e)
                {
                    var ex = e is TargetInvocationException tie ? tie.InnerException! : e;
                    fail++; Console.WriteLine($"FAIL {t.Name}.{m.Name}: {ex.GetType().Name}: {ex.Message}\n{ex.StackTrace?.Split('\n').FirstOrDefault(l => l.Contains("NetEngineerPro"))}");
                }
            }
        Console.WriteLine($"\n{pass} passed, {fail} failed");
        return fail == 0 ? 0 : 1;
    }
}
