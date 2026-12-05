// Minimal NUnit-attribute test runner used by Tools~/compile-check.sh. It runs the EditMode tests of this package
// outside the Unity editor (no licence needed) on the .NET runtime bundled in the GameCI image.
// Supports [Test], [TestCase(...)], [SetUp], [TearDown] and NUnit's Assert. Anything that needs the engine runtime
// (MonoBehaviours, Time, Debug.Log) cannot run here; keep codec/filter tests pure.
using System;
using System.IO;
using System.Linq;
using System.Reflection;

static class Runner {
    static int Main (string[] args) {
        if (args.Length < 1) { Console.Error.WriteLine ("usage: Runner <tests.dll> [probe dirs...]"); return 2; }
        var probe = args.Skip (1).Concat (new[] { Path.GetDirectoryName (Path.GetFullPath (args[0])) }).ToArray ();
        AppDomain.CurrentDomain.AssemblyResolve += (_, e) => {
            var name = new AssemblyName (e.Name).Name + ".dll";
            foreach (var dir in probe) {
                var path = Path.Combine (dir, name);
                if (File.Exists (path)) return Assembly.LoadFrom (path);
            }
            return null;
        };
        var asm = Assembly.LoadFrom (args[0]);
        int passed = 0, failed = 0;
        foreach (var type in asm.GetTypes ().Where (t => t.IsClass && !t.IsAbstract).OrderBy (t => t.FullName)) {
            var methods = type.GetMethods (BindingFlags.Instance | BindingFlags.Public);
            var setUp = methods.FirstOrDefault (m => Has (m, "SetUpAttribute"));
            var tearDown = methods.FirstOrDefault (m => Has (m, "TearDownAttribute"));
            foreach (var method in methods.OrderBy (m => m.Name)) {
                var cases = method.GetCustomAttributesData ().Where (a => a.AttributeType.Name == "TestCaseAttribute").ToList ();
                bool isTest = Has (method, "TestAttribute");
                if (!isTest && cases.Count == 0) continue;
                var runs = cases.Count == 0
                    ? new[] { new object[0] }
                    : cases.Select (c => Flatten (c, method)).ToArray ();
                foreach (var callArgs in runs) {
                    string label = $"{type.Name}.{method.Name}" + (callArgs.Length > 0 ? "(" + string.Join (", ", callArgs.Select (a => a == null ? "null" : a.ToString ())) + ")" : "");
                    try {
                        var instance = Activator.CreateInstance (type);
                        setUp?.Invoke (instance, null);
                        try { method.Invoke (instance, callArgs); } finally { tearDown?.Invoke (instance, null); }
                        passed++;
                        Console.WriteLine ($"  pass  {label}");
                    } catch (TargetInvocationException ex) {
                        failed++;
                        var inner = ex.InnerException ?? ex;
                        Console.WriteLine ($"  FAIL  {label}\n        {inner.GetType ().Name}: {inner.Message.Replace ("\n", "\n        ")}");
                    }
                }
            }
        }
        Console.WriteLine ($"{passed} passed, {failed} failed");
        return failed == 0 && passed > 0 ? 0 : 1;
    }

    static bool Has (MemberInfo m, string attribute) {
        return m.GetCustomAttributesData ().Any (a => a.AttributeType.Name == attribute);
    }

    // TestCase(params object[]) arrives as one array argument; TestCase(a), TestCase(a, b) as separate ones.
    static object[] Flatten (CustomAttributeData data, MethodInfo method) {
        var values = data.ConstructorArguments.SelectMany (a =>
            a.Value is System.Collections.ObjectModel.ReadOnlyCollection<CustomAttributeTypedArgument> list
                ? list.Select (x => x.Value)
                : new[] { a.Value }).ToArray ();
        var parameters = method.GetParameters ();
        for (int i = 0; i < values.Length && i < parameters.Length; i++) {
            var target = parameters[i].ParameterType;
            if (values[i] != null && !target.IsInstanceOfType (values[i]) && values[i] is IConvertible) {
                values[i] = target.IsEnum ? Enum.ToObject (target, values[i]) : Convert.ChangeType (values[i], target);
            }
        }
        return values;
    }
}
