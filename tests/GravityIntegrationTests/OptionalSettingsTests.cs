using System.Collections;
using System.Reflection;
using System.Runtime.Loader;
using Godot;
using Gravity;

internal static class OptionalSettingsTests
{
    public static void Run()
    {
        var references = typeof(MainFile).Assembly.GetReferencedAssemblies();
        Check(!references.Any(a => a.Name is "BaseLib" or "STS2-RitsuLib"),
            "Optional libraries must not become assembly dependencies");
        var path = System.Environment.GetEnvironmentVariable("GRAVITY_RITSULIB_DLL");
        if (!string.IsNullOrEmpty(path)) CheckRitsuLib(path);
        Console.WriteLine("Passed optional settings dependency checks.");
    }

    private static void CheckRitsuLib(string path)
    {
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
        Check(assembly.GetName().Name == "STS2-RitsuLib", "Unexpected optional library assembly name");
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
        Console.WriteLine($"Passed RitsuLib settings API checks against {path}");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }
}
