using Godot;
using Gravity;
using HarmonyLib;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;
using MegaCrit.Sts2.Core.Nodes.Screens.CharacterSelect;
using MegaCrit.Sts2.Core.Nodes.Screens.CustomRun;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;
using MegaCrit.Sts2.Core.Nodes.Screens.ModdingScreen;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;

// Run only in a disposable game copy/profile; this starts and saves a custom run.
[ModInitializer(nameof(Init))]
public static class RunSetupTests
{
    private static bool started;

    public static void Init() => new Harmony("Gravity.RunSetupTests").Patch(
        AccessTools.Method(typeof(NMainMenu), "_Ready"),
        postfix: new HarmonyMethod(typeof(RunSetupTests), nameof(Ready)));

    private static void Ready(NMainMenu __instance)
    {
        if (started) return;
        started = true;
        _ = Run(__instance);
    }

    private static async Task Frames(SceneTree tree, int count = 15)
    {
        for (var i = 0; i < count; i++) await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
    }

    private static async Task Run(NMainMenu menu)
    {
        var tree = menu.GetTree();
        try
        {
            await Frames(tree);
            if (System.Environment.GetEnvironmentVariable("GRAVITY_SETUP_RESUME") == "1")
            {
                GravitySettings.Enabled = true;
                var saved = SaveManager.Instance.LoadRunSave().SaveData ?? throw new Exception("No run to resume");
                var resumed = RunState.FromSerializable(saved);
                Require(GravityRunSettings.GetSnapshot(resumed).Disabled, "Process restart enabled Gravity");
                Require(!GravityRules.Applies(resumed), "Process restart changed map rules");
                Require(GravityRunSettingsCache.Read(1, "STORAGE_TEST") == new GravitySettingsSnapshot(7, true),
                    "Process restart lost remembered co-op settings");
                GD.Print("RUN SETUP TEST PASS disabled disk restore and remembered co-op settings after process restart");
                tree.Quit();
                return;
            }
            if (System.Environment.GetEnvironmentVariable("GRAVITY_TEST_BASELIB_PANEL") == "1")
                await CheckBaseLibMenu(menu);
            GravitySettings.Enabled = false;
            await CheckModSettings(menu);
            await CheckStandard(menu);
            if (System.Environment.GetEnvironmentVariable("GRAVITY_TEST_RITSULIB_PANEL") == "1")
                await CheckRitsuLibMenu(menu);
            else
                await CheckModSettings(menu);
            var screen = menu.SubmenuStack.GetSubmenuType<NCustomRunScreen>();
            var portraits = (Control)AccessTools.Field(typeof(NCustomRunScreen), "_charButtonContainer").GetValue(screen)!;
            foreach (var scrolling in new[] { false, true })
            {
                if (scrolling && !portraits.GetParent<Control>().ClipContents) ReparentPortraits(portraits);
                screen.InitializeSingleplayer();
                menu.SubmenuStack.Push(screen);
                await Frames(tree);
                var toggle = CheckScreen(screen, portraits);
                if (!scrolling)
                {
                    Require(toggle.ButtonPressed, "Custom run ignored the settings panel");
                    await Capture(screen, "-custom");
                }
                else
                {
                    var viewport = portraits.GetParent<Control>().GetGlobalRect();
                    var rect = toggle.GetGlobalRect();
                    Require(Mathf.Abs(viewport.Position.X - rect.Position.X) < 1 && rect.Position.Y >= viewport.End.Y,
                        "Custom toggle not aligned below the scrolling viewport");
                }
                toggle.ButtonPressed = false;
                menu.SubmenuStack.Pop();
                await Frames(tree);
                screen.InitializeSingleplayer();
                menu.SubmenuStack.Push(screen);
                await Frames(tree);
                toggle = CheckScreen(screen, portraits);
                Require(!toggle.ButtonPressed && !GravitySettings.Enabled, "Reopening lost disabled choice");
                if (!scrolling) menu.SubmenuStack.Pop();
            }

            await Capture(screen, "");

            // Exercise the real screen, run initialization and disk save path.
            AccessTools.Method(typeof(NCustomRunScreen), "OnEmbarkPressed").Invoke(screen, [null]);
            await Frames(tree, 240);
            var manager = RunManager.Instance;
            var run = manager.DebugOnlyGetState() ?? throw new Exception("Custom run did not start");
            Require(GravityRunSettings.GetSnapshot(run).Disabled, "New custom run enabled Gravity");
            Require(!GravityRules.Applies(run), "Disabled run changed map rules");
            await SaveManager.Instance.SaveRun(null);
            var save = SaveManager.Instance.LoadRunSave().SaveData ?? throw new Exception("No run saved");

            // Also cover save rewrites before RunState.FromSerializable is called.
            var rewritten = JsonSerializationUtility.FromJson<SerializableRun>(JsonSerializationUtility.ToJson(save)).SaveData!;
            GravitySettings.Enabled = true;
            var restored = RunState.FromSerializable(rewritten);
            Require(GravityRunSettings.GetSnapshot(restored).Disabled, "Disk resume enabled Gravity");
            Require(!GravityRules.Applies(restored), "Resumed run changed map rules");
            GravityRunSettingsCache.Store(1, "STORAGE_TEST", new GravitySettingsSnapshot(7, true));
            GD.Print("RUN SETUP TEST PASS mod settings, standard and custom screens, scrolling portraits, disabled startup and disk restore");
            tree.Quit();
        }
        catch (Exception error)
        {
            GD.PrintErr("RUN SETUP TEST FAIL " + error);
            tree.Quit(1);
        }
    }

    private static async Task Capture(Control screen, string suffix)
    {
        if (System.Environment.GetEnvironmentVariable("GRAVITY_SETUP_SCREENSHOT") is not { } screenshot) return;
        await Frames(screen.GetTree(), 30);
        await screen.ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        screen.GetViewport().GetTexture().GetImage().SavePng(
            System.IO.Path.ChangeExtension(screenshot, null) + suffix + ".png");
    }

    private static async Task CheckModSettings(NMainMenu menu)
    {
        var stack = menu.SubmenuStack;
        var mods = stack.GetSubmenuType<NModdingScreen>();
        stack.Push(mods);
        await Frames(menu.GetTree());
        var row = mods.FindChildren("*", owned: false).OfType<NModMenuRow>()
            .Single(r => r.Mod?.manifest?.id == MainFile.ModId);
        mods.OnRowSelected(row);
        await Frames(menu.GetTree());
        var enabled = row.GetNode<CheckBox>(row.FocusNeighborRight);
        Require(enabled.IsVisibleInTree() && !enabled.ButtonPressed, "Mods did not show the disabled preference");
        Require(enabled.GetNode(enabled.FocusNeighborTop) == row, "Missing focus link back to mod list");
        var requirement = GravitySettings.NextRunRequirement;
        enabled.ButtonPressed = true;
        Require(GravitySettings.Enabled && requirement == GravitySettings.NextRunRequirement,
            "Enable checkbox changed the wrong preference");
        await Capture(mods, "-settings");
        stack.Pop();
        await Frames(menu.GetTree());
        GravitySettings.Enabled = false;
        GravitySettings.Load();
        Require(GravitySettings.Enabled, "Mods did not save the preference");
    }

    private static async Task CheckStandard(NMainMenu menu)
    {
        var stack = menu.SubmenuStack;
        var screen = stack.GetSubmenuType<NCharacterSelectScreen>();
        screen.InitializeSingleplayer();
        stack.Push(screen);
        await Frames(menu.GetTree());
        var portraits = (Control)AccessTools.Field(typeof(NCharacterSelectScreen), "_charButtonContainer").GetValue(screen)!;
        var toggle = CheckScreen(screen, portraits);
        Require(toggle.ButtonPressed, "Character select ignored the settings panel");
        await Capture(screen, "-standard");

        // A mod adding a button in the same corner should leave both controls usable.
        var original = toggle.Position;
        var blocker = new Button { Position = original, Size = toggle.Size };
        screen.AddChild(blocker);
        await Frames(menu.GetTree());
        CheckScreen(screen, portraits);
        Require(!toggle.GetGlobalRect().Intersects(blocker.GetGlobalRect()), "Toggle overlaps added button");
        blocker.QueueFree();
        await Frames(menu.GetTree());
        Require(toggle.Position.IsEqualApprox(original), "Toggle did not return to its preferred position");

        ReparentPortraits(portraits);
        var clip = portraits.GetParent<Control>();
        clip.Position = new Vector2(0, screen.Size.Y - 210);
        clip.Size = new Vector2(screen.Size.X, 210);
        await Frames(menu.GetTree());
        CheckScreen(screen, portraits);
        Require(!toggle.GetGlobalRect().Intersects(clip.GetGlobalRect()), "Toggle overlaps full-width portraits");
        var position = toggle.Position;
        portraits.Position -= new Vector2(120, 0);
        await Frames(menu.GetTree());
        Require(toggle.Position.IsEqualApprox(position), "Toggle moved as portraits scrolled");
        toggle.ButtonPressed = false;
        Require(!GravitySettings.Enabled, "Character select did not update the preference");
        stack.Pop();
        await Frames(menu.GetTree());
    }

    private static async Task CheckRitsuLibMenu(NMainMenu menu)
    {
        var library = AppDomain.CurrentDomain.GetAssemblies().Single(a => a.GetName().Name == "STS2-RitsuLib.Settings");
        var type = library.GetType("STS2RitsuLib.Settings.RitsuModSettingsSubmenu", true)!;
        var screen = menu.SubmenuStack.PushSubmenuType(type);
        await Frames(menu.GetTree());
        AccessTools.Method(type, "SelectMod").Invoke(screen, [MainFile.ModId, null]);
        await Frames(menu.GetTree(), 45);
        var caption = screen.FindChildren("*", owned: false).OfType<Label>()
            .Single(c => c.IsVisibleInTree() && c.Text == MainFile.Localize("settings.enabled"));
        var enabled = caption.GetParent().GetChild<CheckBox>(0);
        Require(!enabled.ButtonPressed, "RitsuLib did not show the disabled preference");
        enabled.ButtonPressed = true;
        Require(GravitySettings.Enabled, "RitsuLib did not enable Gravity");
        await Capture(screen, "-ritsu");
        menu.SubmenuStack.Pop();
        await Frames(menu.GetTree());
        GD.Print("RITSULIB PANEL TEST PASS");
    }

    private static async Task CheckBaseLibMenu(NMainMenu menu)
    {
        var library = AppDomain.CurrentDomain.GetAssemblies().Single(a => a.GetName().Name == "BaseLib");
        var submenuType = library.GetType("BaseLib.Config.UI.NModConfigSubmenu", true)!;
        var buttonType = library.GetType("BaseLib.Config.UI.NModListButton", true)!;
        var title = buttonType.GetProperty("ModName")!;
        var tree = menu.GetTree();
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var screen = menu.SubmenuStack.PushSubmenuType(submenuType);
            await Frames(tree);
            var entries = screen.FindChildren("*", owned: false).OfType<NClickableControl>()
                .Where(buttonType.IsInstanceOfType).ToArray();
            // RitsuLib may add a shortcut here. Only a native BaseLib entry has a Config.
            var shortcut = entries.SingleOrDefault(b => (string?)title.GetValue(b) == MainFile.ModId);
            if (shortcut != null)
            {
                Require(buttonType.GetProperty("Config")!.GetValue(shortcut) == null,
                    "Unexpected BaseLib config for Gravity");
                shortcut.ForceClick();
                await Frames(tree, 45);
                var overlay = tree.Root.FindChildren("*", owned: false).OfType<Control>()
                    .Single(c => c.IsVisibleInTree() && c.GetType().Name == "RitsuModSettingsSubmenu");
                Require(overlay.FindChildren("*", owned: false).OfType<Label>()
                    .Any(c => c.IsVisibleInTree() && c.Text == MainFile.Localize("settings.enabled")),
                    "Missing enable option in RitsuLib shortcut");
                overlay.GetNode<NClickableControl>("BackButton").ForceClick();
                await Frames(tree);
                Require(menu.SubmenuStack.Peek() == screen, "Closing RitsuLib did not return to BaseLib");
            }
            var entry = entries.Single(b => (string?)title.GetValue(b) == "BaseLib");
            Require(entry.IsEnabled && entry.IsVisibleInTree(), "Missing enabled BaseLib list entry");
            entry.ForceClick();
            await Frames(tree);
            Require(screen.FindChildren("*", owned: false).OfType<Control>()
                .Any(c => c.GetType().Name == "NConfigTickbox" && c.IsVisibleInTree()), "BaseLib settings did not open");
            menu.SubmenuStack.Pop();
            await Frames(tree);
        }
        GD.Print("BASELIB PANEL TEST PASS open and reopen without a native Gravity config");
    }

    private static CheckButton CheckScreen(Control screen, Control portraits)
    {
        var toggle = screen.GetNode<CheckButton>("GravityRunToggle");
        Require(screen.IsVisibleInTree(), "Setup screen is blank");
        Require(toggle.IsVisibleInTree() && !toggle.Disabled, "Toggle unavailable");
        Require(screen.GetGlobalRect().Encloses(toggle.GetGlobalRect()), "Toggle is off-screen");
        Require(toggle.Position.Y > screen.Size.Y / 2 && toggle.GetRect().End.X < screen.Size.X / 2,
            "Toggle is outside the bottom-left quadrant");
        Require(!toggle.GetGlobalRect().Intersects(screen.GetNode<Control>("BackButton").GetGlobalRect()),
            "Toggle overlaps Back");
        if (screen is NCustomRunScreen)
        {
            Require(screen.GetNode<Control>("%ModifiersList").IsVisibleInTree(), "Modifiers hidden");
            Require(screen.GetNode<Control>("%SeedInput").IsVisibleInTree(), "Seed input hidden");
            Require(!toggle.GetGlobalRect().Intersects(screen.GetNode<Control>("Disclaimer").GetGlobalRect()),
                "Toggle covers custom run disclaimer");
        }
        Require(screen.GetChildren().Count(n => n.Name == "GravityRunToggle") == 1, "Duplicate toggle");
        foreach (var portrait in portraits.GetChildren().OfType<NCharacterSelectButton>().Where(p => p.Visible))
        {
            Require(!toggle.GetGlobalRect().Intersects(portrait.GetGlobalRect()), "Toggle overlaps portraits");
            if (!portrait.IsLocked)
                Require(portrait.GetNode(portrait.FocusNeighborBottom) == toggle, "Controller cannot reach toggle");
        }
        return toggle;
    }

    private static void ReparentPortraits(Control portraits)
    {
        // Reproduce BaseLib's scrolling portrait layout without depending
        // on BaseLib or a particular character mod. The game's field stays valid;
        // the original node path no longer exists.
        var clip = new Control
        {
            Name = "ButtonScrollContainer", ClipContents = true,
            AnchorLeft = .5f, AnchorRight = .5f, AnchorTop = .5f, AnchorBottom = .5f,
            OffsetLeft = -330, OffsetRight = 330, OffsetTop = -177, OffsetBottom = -10,
        };
        portraits.GetParent().AddChild(clip);
        portraits.Reparent(clip, false);
        portraits.AnchorLeft = portraits.AnchorRight = portraits.AnchorTop = portraits.AnchorBottom = 0;
        portraits.Position = Vector2.Zero;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }
}
