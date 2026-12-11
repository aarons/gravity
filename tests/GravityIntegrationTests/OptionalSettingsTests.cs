using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using Godot;
using HarmonyLib;
using Gravity;

internal static class OptionalSettingsTests
{
    public static void Run()
    {
        var references = typeof(MainFile).Assembly.GetReferencedAssemblies();
        Check(!references.Any(a => a.Name is "BaseLib" or "STS2-RitsuLib"),
            "Optional libraries must not become assembly dependencies");
        CheckAdapter(typeof(TestModConfig));
        foreach (var (variable, name) in new[] { ("GRAVITY_BASELIB_DLL", "BaseLib"), ("GRAVITY_RITSULIB_DLL", "STS2-RitsuLib") })
        {
            var path = System.Environment.GetEnvironmentVariable(variable);
            if (string.IsNullOrEmpty(path)) continue;
            var directories = new List<string>();
            var directory = new DirectoryInfo(Path.GetDirectoryName(Path.GetFullPath(path))!);
            for (var depth = 0; directory != null && depth < 3; depth++, directory = directory.Parent)
            {
                directories.Add(directory.FullName);
                directories.Add(Path.Combine(directory.FullName, "shared"));
            }
            AssemblyLoadContext.Default.Resolving += (context, dependency) =>
            {
                var candidate = directories.Select(d => Path.Combine(d, dependency.Name + ".dll")).FirstOrDefault(File.Exists);
                return candidate == null ? null : context.LoadFromAssemblyPath(candidate);
            };
            var assembly = Assembly.LoadFrom(Path.GetFullPath(path));
            Check(assembly.GetName().Name == name, "Unexpected optional library assembly name");
            if (name == "BaseLib")
            {
                var type = assembly.GetType("BaseLib.Config.ModConfig", true)!;
                CheckAdapter(assembly.GetType("BaseLib.Config.SimpleModConfig", true)!);
                Check(assembly.GetType("BaseLib.Config.ModConfigRegistry", true)!
                    .GetMethod("Register", [typeof(string), type]) != null, "Missing BaseLib registration API");
            }
            else
            {
                Check(assembly.GetType("STS2RitsuLib.RitsuLibFramework", true)!.GetMethods()
                    .Any(m => m.Name == "RegisterModSettings" && m.GetParameters().Length == 3),
                    "Missing RitsuLib registration API");
                var builderType = assembly.GetType("STS2RitsuLib.Settings.ModSettingsPageBuilder", true)!;
                var builder = Activator.CreateInstance(builderType, "Gravity", null)!;
                GravityOptionalSettings.ConfigureRitsuPage(builder);
                var sections = ((IEnumerable)builderType.GetField("_sections", BindingFlags.NonPublic | BindingFlags.Instance)!
                    .GetValue(builder)!).Cast<object>().ToArray();
                Check(sections.Length == 1, "Expected one Gravity section");
                var entries = ((IEnumerable)sections[0].GetType().GetProperty("Entries")!.GetValue(sections[0])!)
                    .Cast<object>().ToArray();
                Check(entries.Length == 1 && entries[0].GetType().Name == "CustomModSettingsEntryDefinition",
                    "RitsuLib must host the shared custom panel");
                Check(entries[0].GetType().GetProperty("ControlFactory")!.GetValue(entries[0]) is Delegate,
                    "Custom panel factory was not bound");
            }
            Console.WriteLine($"Passed optional settings API checks against {name}: {path}");
        }
        Console.WriteLine("Passed settings adapter dispatch and optional assembly dependency checks.");
    }

    private static void CheckAdapter(Type baseType)
    {
        var harmony = new Harmony("Gravity.BaseLibFixture");
        var config = RuntimeHelpers.GetUninitializedObject(baseType);
        try
        {
            GravityOptionalSettings.PatchBaseLibConfig(config, harmony);
            Check((bool)baseType.GetMethod("VisibleInModList")!.Invoke(config, null)!,
                "Gravity must appear in BaseLib's list");
            if (baseType == typeof(TestModConfig))
            {
                var other = new TestModConfig();
                other.SetupConfigUI(null!);
                Check(!other.VisibleInModList() && other.SetupCalled, "Other settings pages must keep their own behavior");
            }
        }
        finally { harmony.UnpatchAll(harmony.Id); }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }
}

public class TestModConfig
{
    public bool SetupCalled;
    [MethodImpl(MethodImplOptions.NoInlining)]
    public virtual void SetupConfigUI(Control host) => SetupCalled = true;
    [MethodImpl(MethodImplOptions.NoInlining)]
    public virtual bool VisibleInModList() => false;
}
