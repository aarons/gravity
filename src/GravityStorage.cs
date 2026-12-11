using Godot;
using MegaCrit.Sts2.Core.Modding;

namespace Gravity;

internal static class GravityStorage
{
    private static Func<string, bool>? exists;
    private static Func<string, string?>? read;
    private static Func<string, string, bool>? write;

    internal static void Initialize()
    {
        // Bind once so the same DLL can load on game versions predating ModStorage.
        var type = typeof(ModManager).Assembly.GetType("MegaCrit.Sts2.Core.Modding.ModStorage");
        if (type == null) return;
        var store = type.GetMethod("For", [typeof(string)])!.Invoke(null, [MainFile.ModId]);
        exists = type.GetMethod("Exists")!.CreateDelegate<Func<string, bool>>(store);
        read = type.GetMethod("ReadText")!.CreateDelegate<Func<string, string?>>(store);
        write = type.GetMethod("WriteText")!.CreateDelegate<Func<string, string, bool>>(store);
    }

    private static string LegacyPath(string name) => ProjectSettings.GlobalizePath("user://" + name);

    internal static string? Read(string name)
    {
        if (exists?.Invoke(name) == true)
            return read!(name) ?? throw new IOException($"Could not read {name}.");
        var path = LegacyPath(name);
        if (!File.Exists(path)) return null;
        var text = File.ReadAllText(path);
        if (write?.Invoke(name, text) == false)
            GD.PushWarning($"[Gravity] Could not migrate {name} to mod storage.");
        return text;
    }

    internal static void Write(string name, string text)
    {
        if (write == null) File.WriteAllText(LegacyPath(name), text);
        else if (!write(name, text)) throw new IOException($"Could not write {name}.");
    }

    internal static Error LoadConfig(ConfigFile config, string name)
    {
        try
        {
            var text = Read(name);
            return text == null ? Error.FileNotFound : config.Parse(text);
        }
        catch (Exception error)
        {
            GD.PushWarning($"[Gravity] Could not load {name}: {error.Message}");
            return Error.FileCantRead;
        }
    }

    internal static Error SaveConfig(ConfigFile config, string name)
    {
        try
        {
            Write(name, config.EncodeToText());
            return Error.Ok;
        }
        catch (Exception error)
        {
            GD.PushWarning($"[Gravity] Could not save {name}: {error.Message}");
            return Error.FileCantWrite;
        }
    }
}
