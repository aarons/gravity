using System.Reflection;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;
using MegaCrit.Sts2.Core.Nodes.Screens.CharacterSelect;
using MegaCrit.Sts2.Core.Nodes.Screens.CustomRun;
using static Gravity.MainFile;

namespace Gravity;

// The setup screens are reused between lobbies; refresh from preferences each
// time it opens. Clients leave the choice to the host, like ascension.
internal static class GravityRunToggle
{
    internal static IEnumerable<MethodBase> ScreenMethods(string name) =>
        new[] { typeof(NCharacterSelectScreen), typeof(NCustomRunScreen) }
            .Select(type => AccessTools.DeclaredMethod(type, name));

    internal static void Refresh(Control screen, Control portraits)
    {
        try { RefreshToggle(screen, portraits); }
        catch (Exception error)
        {
            // NSubmenuStack shows the screen only after OnSubmenuOpened returns.
            // An optional control must never leave the entire setup screen hidden.
            Console.WriteLine($"[Gravity] Could not refresh run toggle: {error}");
        }
    }

    private static void RefreshToggle(Control screen, Control portraits)
    {
        var lobby = screen is NCustomRunScreen custom ? custom.Lobby : ((NCharacterSelectScreen)screen).Lobby;
        var toggle = screen.GetNodeOrNull<CheckButton>("GravityRunToggle");
        if (toggle == null)
        {
            toggle = new CheckButton
            {
                Name = "GravityRunToggle",
                Text = Localize("run.enabled"),
                Theme = GravitySettingsPopup.CreateTheme(),
                CustomMinimumSize = new Vector2(204, 60),
                AnchorTop = 1, AnchorBottom = 1,
            };
            StyleToggle(toggle);
            screen.AddChild(toggle);

            TrackLayout(screen, portraits, toggle);
            toggle.Toggled += enabled =>
            {
                GravitySettings.Enabled = enabled;
                GravitySettings.Save();
            };
        }
        toggle.Visible = lobby.NetService.Type != NetGameType.Client;
        toggle.Disabled = false;
        toggle.SetPressedNoSignal(GravitySettings.Enabled);
        LinkFocus(portraits, toggle);
    }

    private static void TrackLayout(Control screen, Control portraits, CheckButton toggle)
    {
        // Recheck after containers finish layout. Multiple changes in one frame
        // (e.g. a mod adding several buttons) only need one placement pass.
        var pending = false;
        var place = Callable.From(() =>
        {
            pending = false;
            if (!GodotObject.IsInstanceValid(toggle) || !toggle.IsVisibleInTree()) return;
            Place(screen, portraits, toggle);
            LinkFocus(portraits, toggle);
        });
        void SchedulePlacement()
        {
            if (pending) return;
            pending = true;
            place.CallDeferred();
        }

        screen.Resized += SchedulePlacement;
        screen.ChildOrderChanged += SchedulePlacement;
        toggle.VisibilityChanged += SchedulePlacement;
        if (GodotObject.IsInstanceValid(portraits))
        {
            // Reparenting changes the relative focus paths. Scrolling inside
            // the viewport doesn't affect placement or focus.
            portraits.TreeEntered += SchedulePlacement;
            portraits.VisibilityChanged += SchedulePlacement;
            portraits.Resized += SchedulePlacement;
            portraits.ChildOrderChanged += SchedulePlacement;
            if (portraits is Container container)
                container.SortChildren += SchedulePlacement;
        }
        SchedulePlacement();
    }

    private static void LinkFocus(Control portraits, CheckButton toggle)
    {
        if (!GodotObject.IsInstanceValid(portraits) || !portraits.IsInsideTree()) return;
        var characters = portraits.GetChildren().OfType<NCharacterSelectButton>()
            .Where(button => button.Visible && !button.IsLocked).ToArray();
        foreach (var character in characters)
            character.FocusNeighborBottom = character.GetPathTo(toggle.Visible ? toggle : character);
        if (toggle.Visible && characters.Length > 0)
        {
            toggle.FocusNeighborTop = toggle.FocusNeighborRight = toggle.FocusNext =
                toggle.FocusPrevious = toggle.GetPathTo(characters[0]);
            toggle.FocusNeighborBottom = toggle.GetPath();
        }
    }

    private static void Place(Control screen, Control portraits, CheckButton toggle)
    {
        const float gap = 12;
        var toScreen = screen.GetGlobalTransform().AffineInverse();
        Rect2 Bounds(Control control) =>
            toScreen * control.GetGlobalTransform() * new Rect2(Vector2.Zero, control.Size);

        // BaseLib scrolls the portraits inside a stationary clipping control.
        // Use its bounds and ignore any portraits outside the visible portion.
        Control? clip = null;
        var row = GodotObject.IsInstanceValid(portraits) && portraits.IsVisibleInTree() ? portraits : null;
        for (var parent = row?.GetParent(); parent != screen && parent != null; parent = parent.GetParent())
            if (parent is Control { ClipContents: true } viewport) { clip = viewport; break; }

        var size = toggle.GetCombinedMinimumSize();
        var bottom = screen.Size.Y - size.Y - 18;
        var preferred = new Vector2(48, screen.Size.Y - 132 - size.Y / 2);
        var above = preferred.Y - size.Y - gap;
        var occupied = new List<Rect2>();
        if ((clip ?? row) is { } visibleRow)
        {
            var strip = Bounds(visibleRow);
            occupied.Add(strip.Grow(gap));
            above = strip.Position.Y - size.Y - gap;
            preferred = screen is NCustomRunScreen
                ? new Vector2(strip.Position.X, strip.End.Y + gap)
                : new Vector2(preferred.X, strip.GetCenter().Y - size.Y / 2);
        }
        // Keep the preferred spot below Back even when a mod moves the portraits.
        preferred.X = Mathf.Clamp(preferred.X, 32, screen.Size.X / 4);
        preferred.Y = Mathf.Clamp(preferred.Y, screen.Size.Y - 176, bottom);

        if (screen.GetNodeOrNull<Control>("Disclaimer") is { } label && label.IsVisibleInTree())
            occupied.Add(Bounds(label));
        foreach (var control in screen.FindChildren("*", "Control", owned: false).OfType<Control>())
        {
            if (control is not (BaseButton or NClickableControl) && control.FocusMode != Control.FocusModeEnum.All) continue;
            if (control == toggle || !control.IsVisibleInTree() || clip?.IsAncestorOf(control) == true) continue;
            occupied.Add(Bounds(control).Grow(gap));
        }
        occupied.Sort((a, b) => a.Position.X.CompareTo(b.Position.X));

        // Slide right past obstacles, keeping to the left half of the screen.
        // A full-width portrait strip can leave space beside Back instead.
        foreach (var start in new[] { preferred, new Vector2(32, bottom), new Vector2(208, above) })
        {
            if (start.Y < screen.Size.Y / 2 || start.Y > bottom) continue;
            var slot = new Rect2(start, size);
            foreach (var rect in occupied)
                if (slot.Intersects(rect)) slot.Position = new Vector2(rect.End.X, start.Y);
            if (slot.End.X > screen.Size.X / 2) continue;
            preferred = slot.Position;
            break;
        }
        toggle.Size = size;
        toggle.Position = preferred.Round();
    }

    private static void StyleToggle(CheckButton toggle)
    {
        toggle.MouseDefaultCursorShape = Control.CursorShape.PointingHand;
        toggle.AddThemeFontSizeOverride("font_size", 26);
        toggle.AddThemeConstantOverride("h_separation", 16);
        toggle.AddThemeConstantOverride("outline_size", 4);
        toggle.AddThemeColorOverride("font_outline_color", new Color("211A16"));
        // Match the dark, translucent backing and gold titles on character select.
        foreach (var state in new[] { "normal", "hover", "pressed", "hover_pressed", "disabled" })
        {
            var hover = state.StartsWith("hover");
            var background = new StyleBoxFlat
            {
                BgColor = new Color(hover ? "12100DCC" : "00000088"),
                ContentMarginLeft = 20, ContentMarginRight = 20,
                ContentMarginTop = 10, ContentMarginBottom = 10,
            };
            background.SetCornerRadiusAll(10);
            toggle.AddThemeStyleboxOverride(state, background);
            toggle.AddThemeColorOverride($"font_{(state == "normal" ? "" : state + "_")}color",
                new Color(state == "disabled" ? "8C8478" : hover ? "FFF0D2" : state == "pressed" ? "F6CE55" : "E7E2D8"));
        }
        toggle.AddThemeColorOverride("font_focus_color", new Color("FFF0D2"));
        var focus = new StyleBoxFlat { DrawCenter = false, BorderColor = new Color("EAC477") };
        focus.SetCornerRadiusAll(10);
        focus.SetBorderWidthAll(2);
        toggle.AddThemeStyleboxOverride("focus", focus);
        foreach (var enabled in new[] { false, true })
        foreach (var disabled in new[] { false, true })
        {
            var texture = SwitchTexture(enabled, disabled);
            var name = enabled ? "checked" : "unchecked";
            toggle.AddThemeIconOverride(name + (disabled ? "_disabled" : ""), texture);
            toggle.AddThemeIconOverride(name + (disabled ? "_disabled" : "") + "_mirrored", texture);
        }
    }

    private static Texture2D SwitchTexture(bool enabled, bool disabled)
    {
        // A substantial thumb, warm metal rim, and inset track echo the game's
        // controls. Position and a check mark communicate state without color.
        var thumbX = enabled ? 40 : 14;
        var svg = $"""
            <svg xmlns="http://www.w3.org/2000/svg" width="54" height="28" viewBox="0 0 54 28">
              <g opacity="{(disabled ? "0.45" : "1")}">
                <rect x="1" y="1" width="52" height="26" rx="13" fill="#211D19" stroke="{(enabled ? "#C3A260" : "#827665")}" stroke-width="2"/>
                <rect x="4" y="4" width="46" height="20" rx="10" fill="{(enabled ? "#806332" : "#38332D")}"/>
                <circle cx="{thumbX}" cy="14" r="10" fill="{(enabled ? "#F0DEAE" : "#B3A793")}" stroke="#30271C" stroke-width="1.5"/>
                {(enabled ? "<path d=\"M35 14 L39 18 L45 10\" fill=\"none\" stroke=\"#514024\" stroke-width=\"2\" stroke-linecap=\"round\" stroke-linejoin=\"round\"/>" : "")}
              </g>
            </svg>
            """;
        using var image = new Image();
        image.LoadSvgFromString(svg);
        return ImageTexture.CreateFromImage(image);
    }
}

[HarmonyPatch]
internal static class ShowGravityRunTogglePatch
{
    private static IEnumerable<MethodBase> TargetMethods() => GravityRunToggle.ScreenMethods("OnSubmenuOpened");
    // Both screens retain this reference even when another mod reparents it.
    private static void Postfix(Control __instance, Control ____charButtonContainer) =>
        GravityRunToggle.Refresh(__instance, ____charButtonContainer);
}

[HarmonyPatch]
internal static class LockGravityRunTogglePatch
{
    private static IEnumerable<MethodBase> TargetMethods() => GravityRunToggle.ScreenMethods("OnEmbarkPressed");
    private static void Postfix(Control __instance)
    {
        if (__instance.GetNodeOrNull<CheckButton>("GravityRunToggle") is { } toggle)
            toggle.Disabled = true;
    }
}

[HarmonyPatch]
internal static class UnlockGravityRunTogglePatch
{
    private static IEnumerable<MethodBase> TargetMethods() => GravityRunToggle.ScreenMethods("OnUnreadyPressed");
    private static void Postfix(Control __instance, Control ____charButtonContainer) =>
        GravityRunToggle.Refresh(__instance, ____charButtonContainer);
}
