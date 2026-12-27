using System;
using System.Linq;
using System.Reflection;
using BepInEx.Configuration;
using Footlong;
using Footlong.VendOS.UI;
using HarmonyLib;
using TMPro;
using UnityEngine;
using ConfigPage = Footlong.VendOS.ConfiguR.ConfiguR;

// Each bit turns one feature off, so zero is the mod's normal behaviour.
internal static class Toggles
{
    internal const int Route = 1, Difficulty = 2, Loot = 4, GunRooms = 8, Blueprints = 16, KeepTaking = 32;

    // RETUBED Co-op supplies the host's choices, because every PC builds the
    // level itself. A negative value means to use the local settings.
    internal static Func<int> Shared = null;
    internal static int Local() => FacilityShuffle.LocalToggles();

    internal static int Current()
    {
        if (Shared != null)
        {
            int shared = Shared();
            return shared >= 0 ? shared : Local();
        }
        // An older co-op build shares sizes but not these choices. Differing
        // choices would give each PC its own level, so use none of them.
        return StageSize.Shared != null ? 0 : Local();
    }
}

public sealed partial class FacilityShuffle
{
    sealed class ToggleControl
    {
        internal int bit;
        internal string label;
        internal ConfigEntry<bool> setting;
        internal VendOSToggle row;
    }
    static ToggleControl[] toggles = new ToggleControl[0];

    // Fixed when a level starts, so a change never applies halfway through one.
    static int off;
    static bool Off(int bit) => (off & bit) != 0;

    // The whole mod. Off is the game as it comes.
    const int Everything = Toggles.Route | Toggles.Difficulty | Toggles.Loot | Toggles.GunRooms | Toggles.Blueprints | Toggles.KeepTaking;
    static ConfigEntry<bool> power;
    static bool On => power == null || power.Value;

    internal static int LocalToggles() => On ? toggles.Where(t => !t.setting.Value).Sum(t => t.bit) : Everything;

    void BindToggles()
    {
        ToggleControl Add(int bit, string key, string label, string help) =>
            new ToggleControl { bit = bit, label = label, setting = Config.Bind("Options", key, true, help) };
        power = Config.Bind("Options", "On", true, "Off gives the game's own facilities, whatever the other settings say. Applies to the next level, and the map order to the next run.");
        toggles = new[] {
            new ToggleControl { label = "Facility Shuffle", setting = power },
            Add(Toggles.Route, "Shuffle map order", "Shuffle map order",
                "Off keeps the game's own facility order. Applies to the next run you start."),
            Add(Toggles.Difficulty, "Difficulty follows progress", "Difficulty follows progress",
                "In a shuffled run, off lets each map keep its own enemies, so a late map can appear first at full strength."),
            // Saved under its first name, so nobody's choice is lost.
            Add(Toggles.Loot, "Tiered loot", "Better loot chances",
                "Called Better loot chances in the game. Off uses the loot the game gives each map."),
            Add(Toggles.GunRooms, "Gun rooms", "Gun rooms",
                "Off stops adding gun rooms and leaves the game's own ones with normal loot."),
            Add(Toggles.Blueprints, "Only new blueprints", "Only new blueprints",
                "Off lets field machines offer blueprints you already have, as in the original game."),
            Add(Toggles.KeepTaking, "Keep taking blueprints", "Keep taking blueprints",
                "Off locks a field machine after you take one chip, as in the original game.")
        };
    }

    void AddTogglePage(ConfigPage page)
    {
        const string name = "Shuffle: Options";
        string key = Id + "." + name;
        if (page.PortTabs.ContainsKey(key)) return;
        page.PortAddPage(key, name);
        foreach (var control in toggles)
        {
            var row = page.PortAddRow(key, page.PortTogglePrefab);
            control.row = row;
            Show(control);
            row.OnChange.AddListener(on => {
                control.setting.Value = on;
                saveAt = Time.unscaledTime + .5f;
            });
        }
        AddSlider(page, key, multiplier);
        var reset = page.PortAddRow(key, page.PortSettingButtonPrefab);
        reset.GetComponentInChildren<TMP_Text>(true).text = "Reset to defaults";
        reset.onClick.AddListener(() => {
            foreach (var control in toggles) { control.setting.Value = true; Show(control); }
            multiplier.setting.Value = multiplier.initial;
            Show(multiplier);
            saveAt = Time.unscaledTime + .5f;
        });
        log.LogInfo($"{name} settings page added.");
    }

    static void Show(ToggleControl control)
    {
        if (control.row) control.row.SetValues(control.label, "Off", "On", () => control.setting.Value ? 1 : 0);
    }

    static readonly FieldInfo chipSockets = AccessTools.Field(typeof(Vendo), "_chipSockets");
}
