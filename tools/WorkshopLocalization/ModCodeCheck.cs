using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace WorkshopLocalization;

internal static class ModCodeCheck
{
    // Inspect references without loading the mod, the game, or optional dependencies.
    // Harmony patches are allowed. Direct runtime code generation violates Workshop rule 3.
    public static void Validate(string path)
    {
        using var stream = File.OpenRead(path);
        using var pe = new PEReader(stream);
        var metadata = pe.GetMetadataReader();
        var blocked = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var handle in metadata.TypeReferences)
        {
            var type = metadata.GetTypeReference(handle);
            var ns = metadata.GetString(type.Namespace);
            var name = metadata.GetString(type.Name);
            if ((ns == "System.Reflection.Emit" && name is "AssemblyBuilder" or "ModuleBuilder" or "TypeBuilder"
                    or "MethodBuilder" or "DynamicMethod" or "ILGenerator")
                || (ns == "MonoMod.Utils" && name == "DynamicMethodDefinition")
                || (ns.StartsWith("Microsoft.CodeAnalysis.", StringComparison.Ordinal)
                    && name is "CSharpCompilation" or "CSharpScript" or "VisualBasicCompilation"))
                blocked.Add($"{ns}.{name}");
        }
        if (blocked.Count != 0)
            throw new InvalidDataException($"{Path.GetFileName(path)} references runtime code generation APIs " +
                $"(Workshop rule 3): {string.Join(", ", blocked)}. See https://megacrit.com/sts2-mod-rules/");
    }
}
