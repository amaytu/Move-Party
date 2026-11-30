using System; using System.Linq; using System.Reflection; using NUnit.Framework;
static class Runner {
    public static int RunTests() {
        int fail = 0, pass = 0;
        foreach (Type t in typeof(Runner).Assembly.GetTypes().Where(t => t.Namespace == "Imitacoes.Tests"))
            foreach (MethodInfo m in t.GetMethods().Where(m => m.GetCustomAttribute<TestAttribute>() != null)) {
                object o = Activator.CreateInstance(t);
                try {
                    t.GetMethods().FirstOrDefault(x => x.GetCustomAttribute<SetUpAttribute>() != null)?.Invoke(o, null);
                    m.Invoke(o, null);
                    t.GetMethods().FirstOrDefault(x => x.GetCustomAttribute<TearDownAttribute>() != null)?.Invoke(o, null);
                    pass++; Console.WriteLine($"  OK    {t.Name}.{m.Name}");
                } catch (TargetInvocationException e) { fail++; Console.WriteLine($"  FALHA {t.Name}.{m.Name}: {e.InnerException.Message}"); }
            }
        Console.WriteLine($"Testes: {pass} ok, {fail} falhas");
        return fail;
    }
}
