using System.Reflection;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;
using static Gravity.MainFile;

namespace Gravity;

// Register after mod initialization without a compile-time dependency on RitsuLib.
internal static class GravityOptionalSettings
{
    private const string RitsuId = "STS2-RitsuLib";
    private static bool attempted;

    internal static void RegisterLoaded()
    {
        if (attempted || !ModManager.GetLoadedMods().Any(mod => mod.manifest?.id == RitsuId)) return;
        attempted = true;
        try
        {
            var assembly = AppDomain.CurrentDomain.GetAssemblies().First(a => a.GetName().Name == RitsuId);
            RegisterRitsuLib(assembly);
        }
        catch (Exception error)
        {
            GD.PushWarning($"[Gravity] Optional {RitsuId} settings integration unavailable: {error.GetBaseException().Message}");
        }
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
