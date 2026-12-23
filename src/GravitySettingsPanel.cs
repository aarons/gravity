using System.Globalization;
using Godot;
using static Gravity.MainFile;
using static Gravity.GravitySettingsMenu;

namespace Gravity;

// Shared by the native Mods screen and RitsuLib.
internal sealed class GravitySettingsPanel
{
    public VBoxContainer Content { get; } = new() { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
    public Control[] FocusControls { get; }
    private readonly Action _commit;
    private readonly Godot.Timer _saveTimer = new() { OneShot = true, WaitTime = 0.35 };
    private readonly Label _error;
    private bool _dirty;

    public GravitySettingsPanel(bool showTitle = true)
    {
        var content = Content;
        content.Theme = GravitySettingsPopup.CreateTheme();
        content.AddThemeConstantOverride("separation", 12);
        content.AddChild(_saveTimer);
        if (showTitle)
        {
            var title = Label(Localize("settings.title"), 32);
            title.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            content.AddChild(title);
        }
        var guidance = Label(Localize("settings.next_run"), 20, "C4CCD1");
        guidance.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        content.AddChild(guidance);
        CheckBox Option(string text, bool independent = false)
        {
            var optionRow = new HBoxContainer();
            // Custom zero and None describe the same rule and can both be checked.
            var option = new CheckBox { CustomMinimumSize = new Vector2(48, 48) };
            StyleButton(option);
            optionRow.AddChild(option);
            var caption = Label(text, 22);
            caption.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            caption.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            caption.MouseFilter = Control.MouseFilterEnum.Stop;
            caption.MouseDefaultCursorShape = Control.CursorShape.PointingHand;
            caption.GuiInput += input =>
            {
                if (!option.Disabled && input is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left })
                {
                    option.GrabFocus();
                    if (independent) option.ButtonPressed = !option.ButtonPressed;
                    else option.EmitSignal(BaseButton.SignalName.Pressed);
                    caption.AcceptEvent();
                }
            };
            optionRow.AddChild(caption);
            content.AddChild(optionRow);
            return option;
        }
        var enabled = Option(Localize("settings.enabled"), independent: true);
        var heading = Label(Localize("settings.encounters"), 26);
        heading.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        content.AddChild(heading);
        var none = Option(Localize("settings.encounters_none"));
        var normal = Option(Localize("settings.encounters_default"));
        var all = Option(Localize("settings.encounters_all"));
        var custom = Option(Localize("settings.encounters_custom"));
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 12);
        content.AddChild(row);
        var minus = new Button { Text = "−", CustomMinimumSize = new Vector2(48, 48) };
        var plus = new Button { Text = "+", CustomMinimumSize = new Vector2(48, 48) };
        StyleButton(minus);
        StyleButton(plus);
        var number = new LineEdit
        {
            CustomMinimumSize = new Vector2(140, 48), Alignment = HorizontalAlignment.Center,
            MaxLength = 4, SelectAllOnFocus = true, VirtualKeyboardType = LineEdit.VirtualKeyboardTypeEnum.Number,
        };
        number.AddThemeStyleboxOverride("normal", Box("131F29", "647079", 1));
        number.AddThemeStyleboxOverride("focus", Box("131F29", "EAC477", 2));
        row.AddChild(minus);
        row.AddChild(number);
        row.AddChild(plus);
        row.AddChild(Label(Localize("settings.custom_range"), 20, "C4CCD1"));
        var customHint = Label(Localize("settings.custom_hint"), 20, "C4CCD1");
        customHint.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        var hintMargin = new MarginContainer();
        hintMargin.AddThemeConstantOverride("margin_left", 48);
        hintMargin.AddChild(customHint);
        content.AddChild(hintMargin);
        var lockEncounters = Option(Localize("settings.lock_encounters"), independent: true);
        var editing = false;
        Action? refreshCustomFocus = null;
        void Refresh()
        {
            enabled.SetPressedNoSignal(GravitySettings.Enabled);
            number.Text = GravitySettings.CustomEncounterCount.ToString(CultureInfo.InvariantCulture);
            editing = false;
            none.SetPressedNoSignal(GravitySettings.NextRunRequirement == 0);
            normal.SetPressedNoSignal(GravitySettings.Mode == GravitySettings.EncounterMode.Default);
            all.SetPressedNoSignal(GravitySettings.Mode == GravitySettings.EncounterMode.All);
            custom.SetPressedNoSignal(GravitySettings.Mode == GravitySettings.EncounterMode.Custom);
            if (!custom.ButtonPressed && (number.HasFocus() || minus.HasFocus() || plus.HasFocus()))
                none.GrabFocus();
            row.Visible = hintMargin.Visible = custom.ButtonPressed;
            lockEncounters.SetPressedNoSignal(GravitySettings.LockEncountersAfterBossUnlock);
            lockEncounters.Disabled = GravitySettings.NextRunRequirement == 0;
            if (lockEncounters.Disabled && lockEncounters.HasFocus()) none.GrabFocus();
            lockEncounters.FocusMode = lockEncounters.Disabled ? Control.FocusModeEnum.None : Control.FocusModeEnum.All;
            lockEncounters.GetParent<Control>().Modulate = new Color(1f, 1f, 1f, lockEncounters.Disabled ? 0.45f : 1f);
            refreshCustomFocus?.Invoke();
        }
        void SetNumber(int value)
        {
            GravitySettings.CustomEncounterCount = value;
            GravitySettings.Mode = GravitySettings.EncounterMode.Custom;
            Refresh();
            Changed();
        }
        void Commit()
        {
            if (!editing) return;
            if (int.TryParse(number.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var value)) SetNumber(value);
            else Refresh();
        }
        void Select(GravitySettings.EncounterMode mode)
        {
            Commit();
            // Selecting the already-equivalent None option should keep the zero control open.
            if (!(mode == GravitySettings.EncounterMode.None
                && GravitySettings.Mode == GravitySettings.EncounterMode.Custom
                && GravitySettings.CustomEncounterCount == 0))
                GravitySettings.Mode = mode;
            Refresh();
            Changed();
        }
        enabled.Toggled += selected =>
        {
            GravitySettings.Enabled = selected;
            Changed();
        };
        // Refresh restores the checked state even when an active choice is pressed again.
        none.Pressed += () => Select(GravitySettings.EncounterMode.None);
        normal.Pressed += () => Select(GravitySettings.EncounterMode.Default);
        all.Pressed += () => Select(GravitySettings.EncounterMode.All);
        custom.Pressed += () => Select(GravitySettings.EncounterMode.Custom);
        lockEncounters.Toggled += selected =>
        {
            GravitySettings.LockEncountersAfterBossUnlock = selected;
            Changed();
        };
        number.TextChanged += _ => editing = true;
        number.TextSubmitted += _ => Commit();
        number.FocusExited += Commit;
        _commit = Commit;
        minus.Pressed += () => { Commit(); SetNumber(GravitySettings.CustomEncounterCount - 1); };
        plus.Pressed += () => { Commit(); SetNumber(GravitySettings.CustomEncounterCount + 1); };
        Refresh();
        _error = Label("", 20, "FFAE94");
        _error.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _error.Hide();
        content.AddChild(_error);
        _saveTimer.Timeout += Save;
        content.TreeExiting += Flush;
        content.VisibilityChanged += () =>
        {
            if (!content.IsVisibleInTree()) { Flush(); return; }
            Refresh();
        };
        FocusControls = [enabled, none, normal, all, custom, minus, number, plus, lockEncounters];
        // Skip hidden custom controls while preserving host links at the panel edges.
        // Godot skips the lock checkbox when its FocusMode is None.
        void LinkCustomFocus()
        {
            Control beforeLock = custom.ButtonPressed ? plus : custom;
            custom.FocusNext = custom.FocusNeighborBottom = custom.GetPathTo(custom.ButtonPressed ? minus : lockEncounters);
            lockEncounters.FocusPrevious = lockEncounters.FocusNeighborTop = lockEncounters.GetPathTo(beforeLock);
        }
        // Paths can only be assigned once this panel is attached to its host.
        content.Ready += () =>
        {
            GravitySettingsPopup.LinkFocus(FocusControls);
            refreshCustomFocus = LinkCustomFocus;
            LinkCustomFocus();
            minus.FocusNeighborRight = minus.GetPathTo(number);
            number.FocusNeighborLeft = number.GetPathTo(minus);
            number.FocusNeighborRight = number.GetPathTo(plus);
            plus.FocusNeighborLeft = plus.GetPathTo(number);
        };
    }

    private void Changed()
    {
        _dirty = true;
        if (Content.IsInsideTree()) _saveTimer.Start();
    }

    private void Save()
    {
        _saveTimer.Stop();
        if (!_dirty) return;
        _dirty = GravitySettings.Save() != Error.Ok;
        _error.Text = _dirty ? Localize("settings.save_error") : "";
        _error.Visible = _dirty;
    }

    public void Flush()
    {
        _commit();
        Save();
    }
}
