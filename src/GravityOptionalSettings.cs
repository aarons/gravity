using System.Reflection;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;
using static Gravity.MainFile;

namespace Gravity;

// No references to library assemblies: Gravity must load with either library,
// both, or neither. Register after all mod initializers, on the game thread.
internal static class GravityOptionalSettings
{
    private static readonly HashSet<string> Attempted = [];

    internal static void RegisterLoaded()
    {
        foreach (var mod in ModManager.GetLoadedMods())
        {
            var id = mod.manifest?.id;
            if (id is not ("BaseLib" or "STS2-RitsuLib") || !Attempted.Add(id)) continue;
            try
            {
                var assembly = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == id);
                if (assembly == null) throw new InvalidOperationException("Loaded library assembly was not found.");
                if (id == "BaseLib") RegisterBaseLib(assembly);
                else RegisterRitsuLib(assembly);
            }
            catch (Exception error)
            {
                // An absent or incompatible optional API must never prevent playing.
                GD.PushWarning($"[Gravity] Optional {id} settings integration unavailable: {error.GetBaseException().Message}");
            }
        }
    }

    private static void RegisterBaseLib(Assembly assembly)
    {
        var configType = assembly.GetType("BaseLib.Config.ModConfig", true)!;
        var register = assembly.GetType("BaseLib.Config.ModConfigRegistry", true)!
            .GetMethod("Register", [typeof(string), configType])
            ?? throw new MissingMethodException("BaseLib.Config.ModConfigRegistry.Register");
        var simpleType = assembly.GetType("BaseLib.Config.SimpleModConfig", true)!;
        var config = Activator.CreateInstance(simpleType)!;
        PatchBaseLibConfig(config, new Harmony(ModId + ".BaseLib"));
        register.Invoke(null, [ModId, config]);
    }

    private static object? baseLibConfig;

    internal static void PatchBaseLibConfig(object config, Harmony harmony)
    {
        var type = config.GetType();
        var setup = type.GetMethod("SetupConfigUI", [typeof(Control)])
            ?? throw new MissingMethodException(type.FullName, "SetupConfigUI");
        var visible = type.GetMethod("VisibleInModList", Type.EmptyTypes)
            ?? throw new MissingMethodException(type.FullName, "VisibleInModList");
        harmony.Patch(setup, prefix: new HarmonyMethod(typeof(GravityOptionalSettings), nameof(ShowBaseLibPanel)));
        // Harmony requires the declaring type for an inherited method.
        var declaredVisible = AccessTools.DeclaredMethod(visible.DeclaringType, visible.Name, Type.EmptyTypes);
        harmony.Patch(declaredVisible, prefix: new HarmonyMethod(typeof(GravityOptionalSettings), nameof(ShowBaseLibEntry)));
        baseLibConfig = config;
    }

    private static bool ShowBaseLibPanel(object __instance, Control __0)
    {
        if (!ReferenceEquals(__instance, baseLibConfig)) return true;
        __0.AddChild(new GravitySettingsPanel().Content);
        return false;
    }

    private static bool ShowBaseLibEntry(object __instance, ref bool __result)
    {
        if (!ReferenceEquals(__instance, baseLibConfig)) return true;
        __result = true;
        return false;
    }

    private static void RegisterRitsuLib(Assembly assembly)
    {
        var framework = assembly.GetType("STS2RitsuLib.RitsuLibFramework", true)!;
        var register = framework.GetMethods().Single(m => m.Name == "RegisterModSettings"
            && m.GetParameters().Length == 3);
        register.Invoke(null, [ModId,
            AdaptAction(register.GetParameters()[1].ParameterType, ConfigureRitsuPage), null]);
    }

    internal static void ConfigureRitsuPage(object page)
    {
        // Newer RitsuLib releases split the API across companion assemblies.
        var withTitle = page.GetType().GetMethod("WithTitle")!;
        var text = withTitle.GetParameters()[0].ParameterType;
        var dynamicText = text.GetMethod("Dynamic", [typeof(Func<string>)])!;
        object Title() => dynamicText.Invoke(null, [(Func<string>)(() => Localize("settings.title"))])!;
        withTitle.Invoke(page, [Title()]);
        page.GetType().GetMethod("WithDescriptionHidden", [typeof(bool)])!.Invoke(page, [true]);
        page.GetType().GetMethod("WithModDisplayName")!.Invoke(page,
            [text.GetMethod("Literal")!.Invoke(null, [ModId])]);
        var section = page.GetType().GetMethod("AddSection")!;
        section.Invoke(page, ["settings", AdaptAction(section.GetParameters()[1].ParameterType, builder =>
        {
            var custom = builder.GetType().GetMethod("AddCustom")!;
            // Func<object, Control> is contravariant and accepts the library's UI host.
            Func<object, Control> create = _ => new GravitySettingsPanel(showTitle: false).Content;
            var factory = Delegate.CreateDelegate(custom.GetParameters()[2].ParameterType, create.Target, create.Method);
            InvokeWithDefaults(custom, builder, "gravity_settings", Title(), factory);
        })]);
    }

    private static Delegate AdaptAction(Type delegateType, Action<object> action) =>
        Delegate.CreateDelegate(delegateType, action.Target, action.Method);

    private static object? InvokeWithDefaults(MethodInfo method, object target, params object?[] arguments)
    {
        var parameters = method.GetParameters();
        return method.Invoke(target, parameters.Select((p, i) => i < arguments.Length ? arguments[i]
            : p.HasDefaultValue ? p.DefaultValue : throw new MissingMethodException(method.Name)).ToArray());
    }
}

[HarmonyPatch(typeof(NMainMenu), nameof(NMainMenu._Ready))]
internal static class GravityOptionalSettingsPatch
{
    [HarmonyPriority(Priority.First)]
    private static void Prefix() => GravityOptionalSettings.RegisterLoaded();
}
